using FluentValidation;
using Hrm.Platform.Domain;
using Hrm.Platform.Idempotency;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Serilog;

namespace Hrm.Platform.Web;

public static class HostingSetup
{
    public static void AddHrmLogging(this IHostApplicationBuilder builder)
    {
        // ReadFrom.Services: додаткові приймачі з DI (ILogEventSink) — так тести перевіряють, що секрети не потрапляють у журнал.
        builder.Services.AddSerilog((sp, lc) => lc
            .ReadFrom.Configuration(builder.Configuration)
            .ReadFrom.Services(sp)
            .Enrich.FromLogContext()
            .WriteTo.Console());
    }
}

public sealed class HrmExceptionHandler(IProblemDetailsService problems, ILogger<HrmExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext ctx, Exception exception, CancellationToken ct)
    {
        var problem = new ProblemDetails();
        switch (exception)
        {
            case ValidationException v:
                problem.Status = 400;
                problem.Title = "Дані не пройшли перевірку.";
                problem.Extensions["code"] = "validation";
                problem.Extensions["errors"] = v.Errors.GroupBy(e => e.PropertyName)
                    .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray());
                break;
            case AppException app:
                problem = ProblemFactory.From(app);
                if (app.RetryAfterSeconds is { } retry) ctx.Response.Headers.RetryAfter = retry.ToString(System.Globalization.CultureInfo.InvariantCulture);
                break;
            case DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg }:
                // Detail містить значення полів: у лог лише SqlState і ім'я обмеження.
                logger.LogWarning("Порушення унікальності {SqlState}, обмеження {Constraint}", pg.SqlState, pg.ConstraintName);
                problem.Status = 409;
                problem.Title = "Такий запис уже існує.";
                problem.Extensions["code"] = "conflict";
                break;
            case DbUpdateConcurrencyException:
                problem.Status = 409;
                problem.Title = "Запис змінено іншим користувачем. Оновіть сторінку й повторіть.";
                problem.Extensions["code"] = "concurrency";
                break;
            case BadHttpRequestException bad:
                problem.Status = bad.StatusCode is >= 400 and < 500 ? bad.StatusCode : 400;
                problem.Title = "Некоректний запит.";
                problem.Extensions["code"] = "bad_request";
                logger.LogDebug(bad, "Некоректний запит");
                break;
            default:
                if (exception is PostgresException or DbUpdateException { InnerException: PostgresException })
                {
                    var pg = exception as PostgresException ?? (PostgresException)exception.InnerException!;
                    logger.LogError("Помилка БД {SqlState}, обмеження {Constraint}, таблиця {Table}", pg.SqlState, pg.ConstraintName, pg.TableName);
                }
                else logger.LogError(exception, "Необроблена помилка");
                problem.Status = 500;
                problem.Title = "Внутрішня помилка сервера.";
                problem.Extensions["code"] = "internal";
                break;
        }
        ctx.Response.StatusCode = problem.Status!.Value;
        return await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = ctx, ProblemDetails = problem, Exception = exception });
    }
}
