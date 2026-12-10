using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Hrm.Platform.Idempotency;

/// <summary>Метадані ендпоінта з <c>.WithIdempotency</c> (читають архітектурні тести).</summary>
public sealed record IdempotencyMetadata(bool Required);

public static class IdempotencyEndpointExtensions
{
    public const string HeaderName = "Idempotency-Key";
    public const string ReplayedHeader = "Idempotency-Replayed";

    /// <summary>
    /// Повтор POST з тим самим заголовком <c>Idempotency-Key</c> повертає збережену відповідь (ADR-0019). Викликати <b>останнім</b>
    /// після <c>RequireFeature</c> і <c>RequirePermission</c>: запит без прав чи з вимкненим тоглом не бронює ключ. Лише для
    /// <c>POST</c>, не для Psychology й не для ендпоінтів з файлами (перевіряє архітектурний тест). Ендпоінт мусить мати власний
    /// природний захист від повтору (унікальний ключ, версія, перевірка стану): обробник і <c>completed</c> комітяться окремо.
    /// </summary>
    public static TBuilder WithIdempotency<TBuilder>(this TBuilder builder, bool required)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.WithMetadata(new IdempotencyMetadata(required));
        var filter = new IdempotencyFilter(required);
        builder.AddEndpointFilter((ctx, next) => filter.InvokeAsync(ctx, next));
        return builder;
    }
}

public static class IdempotencyActor
{
    /// <summary>
    /// Простір ключів — виконавець: <c>user:&lt;id&gt;</c> або <c>agent:&lt;clientId&gt;:task:&lt;taskId&gt;</c>. Задача AI входить у
    /// простір агента: один клієнт виконує задачі різних користувачів, і однаковий ключ двох задач не повинен віддати чужу відповідь.
    /// </summary>
    public static string? Of(ICurrentActor current) => current switch
    {
        { AgentClientId: { } agent, AiTaskId: { } task } => $"agent:{agent}:task:{task}",
        { AgentClientId: { } agent } => $"agent:{agent}",
        { UserId: { } user } => $"user:{user}",
        _ => null
    };
}

internal sealed partial class IdempotencyFilter(bool required)
{
    /// <summary>Більшу відповідь не зберігаємо (бронь знімається): ліміт ADR-0019.</summary>
    public const int MaxStoredBytes = 256 * 1024;

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex ValidKey();

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        var header = http.Request.Headers[IdempotencyEndpointExtensions.HeaderName];
        if (header.Count == 0)
        {
            if (required)
                throw new AppException("idempotency_key_required", "Додайте заголовок Idempotency-Key: повторна відправка не повинна виконати дію вдруге.", 400);
            return await next(ctx);
        }
        var key = header.ToString();
        if (header.Count > 1 || !ValidKey().IsMatch(key))
            throw new AppException("idempotency_key_invalid", "Idempotency-Key має містити від 1 до 64 символів: літери, цифри, «-» і «_».", 400);

        var services = http.RequestServices;
        var actor = IdempotencyActor.Of(services.GetRequiredService<ICurrentActor>());
        if (actor is null) return await next(ctx);

        var endpoint = http.GetEndpoint();
        var operation = endpoint?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName ?? endpoint?.DisplayName ?? http.Request.Path.Value ?? "";
        var template = (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? http.Request.Path.Value ?? "";
        var hash = IdempotencyFingerprint.Compute(
            services.GetRequiredService<IFieldProtector>(), http.Request.Method, template,
            http.Request.RouteValues.Select(r => new KeyValuePair<string, string?>(r.Key, Convert.ToString(r.Value, System.Globalization.CultureInfo.InvariantCulture))),
            http.Request.Query.SelectMany(q => q.Value.Select(v => new KeyValuePair<string, string?>(q.Key, v))),
            Body(ctx, endpoint, services));

        var store = services.GetRequiredService<IIdempotencyStore>();
        var reservation = await store.Reserve(actor, key, operation, hash, http.RequestAborted);
        switch (reservation.Outcome)
        {
            case ReservationOutcome.Reused:
                throw new AppException("idempotency_key_reused", "Цей Idempotency-Key уже використано для іншого запиту. Для нової дії створіть новий ключ.", 422);
            case ReservationOutcome.InProgress:
                throw new AppException("idempotency_in_progress", "Запит із цим Idempotency-Key ще виконується. Повторіть за секунду.", 409)
                {
                    RetryAfterSeconds = 1
                };
            case ReservationOutcome.Replay:
                return new ReplayResult(reservation.Stored!);
        }

        // Обрив з'єднання клієнтом не скасовує обробник: інакше коміт уже відбувся б, а побудова відповіді впала б, бронь знялася б,
        // і повтор з тим самим ключем отримав би 409 «уже існує» замість збереженої 201. Обробник доходить до кінця, відповідь
        // зберігається, повтор її віддає. Скасовує обробник лише зупинка застосунку.
        var aborted = http.RequestAborted;
        var handlerToken = services.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None;
        DetachFromClientAbort(ctx, handlerToken);
        try
        {
            var result = await next(ctx);
            return await Finish(http, store, reservation.Id, result, aborted);
        }
        catch (AppException app) when (app.Status is StatusCodes.Status409Conflict or StatusCodes.Status422UnprocessableEntity)
        {
            await StoreProblem(http, store, reservation.Id, app);
            throw;
        }
        catch (OperationCanceledException) when (aborted.IsCancellationRequested || handlerToken.IsCancellationRequested)
        {
            // Скасування (обрив з'єднання, якщо обробник усе ж читав його токен, чи зупинка процесу): обробник міг уже закомітити.
            // Бронь не знімаємо: після locked_until її забере повтор, а природний захист ендпоінта (ADR-0019, п. 7) не дасть дубля.
            throw;
        }
        catch
        {
            // 400, 404, 5xx й інші виключення: побічних ефектів не було або їх треба повторити.
            await store.Release(reservation.Id, CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// Замінює токен скасування в аргументах обробника (і <c>HttpContext.RequestAborted</c>) на токен, не пов'язаний з обривом
    /// з'єднання. Аргументи фільтра читає сам обробник мінімального API, тож заміна діє на весь його виклик.
    /// </summary>
    private static void DetachFromClientAbort(EndpointFilterInvocationContext ctx, CancellationToken token)
    {
        for (var i = 0; i < ctx.Arguments.Count; i++)
            if (ctx.Arguments[i] is CancellationToken) ctx.Arguments[i] = token;
        ctx.HttpContext.RequestAborted = token;
    }

    private static System.Text.Json.Nodes.JsonNode? Body(EndpointFilterInvocationContext ctx, Endpoint? endpoint, IServiceProvider services)
    {
        var bodyType = endpoint?.Metadata.GetMetadata<IAcceptsMetadata>()?.RequestType;
        if (bodyType is null) return null;
        var argument = ctx.Arguments.FirstOrDefault(a => a is not null && bodyType.IsInstanceOfType(a));
        if (argument is null) return null;
        var options = services.GetService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>()?.Value.SerializerOptions ?? JsonSerializerOptions.Web;
        return JsonSerializer.SerializeToNode(argument, argument.GetType(), options);
    }

    private static async Task<object?> Finish(HttpContext http, IIdempotencyStore store, Guid id, object? result, CancellationToken aborted)
    {
        IResult executable = result switch
        {
            IResult r => r,
            null => Results.Ok(),
            _ => Results.Json(result, http.RequestServices.GetService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>()?.Value.SerializerOptions)
        };
        // Виконуємо результат у буфер, щоб зберегти статус, Location і тіло; потім віддаємо клієнту ті самі байти.
        var original = http.Response.Body;
        using var buffer = new MemoryStream();
        http.Response.Body = buffer;
        try { await executable.ExecuteAsync(http); }
        catch
        {
            http.Response.Body = original;
            await store.Release(id, CancellationToken.None);
            throw;
        }
        http.Response.Body = original;

        var status = http.Response.StatusCode;
        if (status is >= 200 and < 300 && buffer.Length <= MaxStoredBytes)
            await store.Complete(id, status, http.Response.Headers.Location.ToString() is { Length: > 0 } l ? l : null,
                Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length), CancellationToken.None);
        else
            await store.Release(id, CancellationToken.None);

        // Відповідь уже збережено: обрив з'єднання тут нічого не змінює (повтор отримає збережене).
        http.RequestAborted = aborted;
        if (aborted.IsCancellationRequested) return Results.Empty;
        buffer.Position = 0;
        await buffer.CopyToAsync(original, aborted);
        return Results.Empty;
    }

    private static async Task StoreProblem(HttpContext http, IIdempotencyStore store, Guid id, AppException app)
    {
        // Тіло пише той самий IProblemDetailsService, що й обробник винятків: повтор віддає ті самі байти (type, traceId, кодування).
        var original = http.Response.Body;
        using var buffer = new MemoryStream();
        http.Response.Body = buffer;
        try
        {
            http.Response.StatusCode = app.Status;
            await http.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
            {
                HttpContext = http, ProblemDetails = ProblemFactory.From(app), Exception = app
            });
        }
        finally { http.Response.Body = original; }
        await store.Complete(id, app.Status, null, Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length), CancellationToken.None);
    }

    private sealed class ReplayResult(StoredResponse stored) : IResult
    {
        public async Task ExecuteAsync(HttpContext http)
        {
            http.Response.StatusCode = stored.Status;
            http.Response.Headers[IdempotencyEndpointExtensions.ReplayedHeader] = "true";
            if (!string.IsNullOrEmpty(stored.Location)) http.Response.Headers.Location = stored.Location;
            if (stored.Body.Length == 0) return;
            http.Response.ContentType = stored.Status >= 400 ? "application/problem+json; charset=utf-8" : "application/json; charset=utf-8";
            await http.Response.WriteAsync(stored.Body, Encoding.UTF8, http.RequestAborted);
        }
    }
}

/// <summary>Одна форма ProblemDetails для <c>AppException</c>: її пише обробник винятків і зберігає фільтр ідемпотентності.</summary>
public static class ProblemFactory
{
    public static ProblemDetails From(AppException app)
    {
        var problem = new ProblemDetails { Status = app.Status, Title = app.Message };
        problem.Extensions["code"] = app.Code;
        if (app.Extensions is not null)
            foreach (var (key, value) in app.Extensions) problem.Extensions[key] = value;
        return problem;
    }
}
