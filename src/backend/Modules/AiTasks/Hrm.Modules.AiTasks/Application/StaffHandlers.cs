using System.Security.Cryptography;
using FluentValidation;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.AiTasks.Domain;
using Hrm.Modules.AiTasks.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Hrm.Modules.AiTasks.Application;

public sealed record AiTaskDto(
    Guid Id, string Type, string Status, string SubjectType, Guid SubjectId, int Attempts, int MaxAttempts, DateTimeOffset CreatedAt,
    DateTimeOffset? ClaimedAt, DateTimeOffset? FinishedAt, DateTimeOffset DeadlineAt, string? ErrorCode);

public sealed record AdminTaskDto(
    Guid Id, string Type, string Status, string SubjectType, Guid? DepartmentId, int Attempts, int MaxAttempts, DateTimeOffset CreatedAt,
    DateTimeOffset? ClaimedAt, DateTimeOffset? FinishedAt, DateTimeOffset DeadlineAt, string? ErrorCode);

public sealed record AgentClientDto(
    Guid Id, string Name, string TokenPrefix, IReadOnlyList<string> AllowedTypes, DateTimeOffset ExpiresAt, DateTimeOffset? RevokedAt,
    DateTimeOffset? LastUsedAt, string? WebhookUrl, bool HasWebhookSecret, DateTimeOffset CreatedAt);

/// <summary>Токен (і секрет вебхука, якщо його згенеровано) показується один раз: у БД лише хеш і шифротекст.</summary>
public sealed record CreatedAgentClientDto(AgentClientDto Client, string Token, string? WebhookSecret);

public sealed record ToolCallDto(
    Guid Id, Guid? TaskId, Guid? ClientId, string Endpoint, string Outcome, int DurationMs, string? Ip, DateTimeOffset At);

public sealed record LegalGateTypeDto(string Type, string FeatureKey);

public sealed record LegalGateDto(bool Required, bool Open, bool Approved, string? ApprovalRef, string? ApprovedOn, IReadOnlyList<LegalGateTypeDto> Types);

// ---- Задачі ----

public sealed record GetAiTaskQuery(Guid Id) : IQuery<AiTaskDto>;

internal sealed class GetAiTaskHandler(AccessToTask access) : IQueryHandler<GetAiTaskQuery, AiTaskDto>
{
    public async Task<AiTaskDto> Handle(GetAiTaskQuery query, CancellationToken ct) => Map(await access.Load(query.Id, ct));

    public static AiTaskDto Map(AiTask t) =>
        new(t.Id, t.Type, t.Status, t.SubjectType, t.SubjectId, t.Attempts, t.MaxAttempts, t.CreatedAt, t.ClaimedAt, t.FinishedAt, t.DeadlineAt, t.ErrorCode);
}

/// <summary>Задачу бачить її автор або той, кому тип дозволяє (CanView); чужа — 404.</summary>
internal sealed class AccessToTask(AiDbContext db, ICurrentUser user, AiAvailability availability)
{
    public async Task<AiTask> Load(Guid id, CancellationToken ct, bool track = false)
    {
        var query = track ? db.Tasks : db.Tasks.AsNoTracking();
        var task = await query.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (task is null || !await CanSee(task, ct)) throw new NotFoundException("ai_task_not_found", "AI-задачу не знайдено.");
        return task;
    }

    private async Task<bool> CanSee(AiTask task, CancellationToken ct)
    {
        if (user.UserId is { } me && task.RequestedBy == me) return true;
        return availability.Find(task.Type) is { } type && await type.CanView(AiTaskQueue.Ref(task), ct);
    }

    /// <summary>Скасувати може автор задачі або той, кому тип дозволяє (<see cref="IAiTaskType.CanCancel"/>); видима, але чужа без дозволу — 403 <c>forbidden</c>.</summary>
    public async Task EnsureCanCancel(AiTask task, CancellationToken ct)
    {
        if (user.UserId is { } me && task.RequestedBy == me) return;
        if (availability.Find(task.Type) is { } type && await type.CanCancel(AiTaskQueue.Ref(task), ct)) return;
        throw new ForbiddenException("Скасувати цю AI-задачу може лише її автор або той, хто керує цим видом задач.");
    }
}

public sealed record CancelAiTaskCommand(Guid Id) : ICommand<AiTaskDto>;

internal sealed class CancelAiTaskHandler(AiDbContext db, AccessToTask access, TaskTransitions transitions, TimeProvider time)
    : ICommandHandler<CancelAiTaskCommand, AiTaskDto>
{
    public async Task<AiTaskDto> Handle(CancelAiTaskCommand command, CancellationToken ct)
    {
        await access.EnsureCanCancel(await access.Load(command.Id, ct), ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var task = await transitions.Lock(command.Id, ct) ?? throw new NotFoundException("ai_task_not_found", "AI-задачу не знайдено.");
        task.Cancel(time.GetUtcNow());
        await transitions.RevokeTokens(task.Id, TokenRevokeReasons.Cancelled, ct);
        await db.SaveChangesAsync(ct);
        await transitions.Notify(task, ct);
        await tx.CommitAsync(ct);
        return GetAiTaskHandler.Map(task);
    }
}

public sealed record ListAdminTasksQuery(string? Status, string? Type, int Limit) : IQuery<IReadOnlyList<AdminTaskDto>>;

/// <summary>Черга для адміністратора: тип, стан, спроби, час; без входу й результату.</summary>
internal sealed class ListAdminTasksHandler(AiDbContext db) : IQueryHandler<ListAdminTasksQuery, IReadOnlyList<AdminTaskDto>>
{
    public async Task<IReadOnlyList<AdminTaskDto>> Handle(ListAdminTasksQuery query, CancellationToken ct)
    {
        var q = db.Tasks.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(query.Status)) q = q.Where(t => t.Status == query.Status);
        if (!string.IsNullOrWhiteSpace(query.Type)) q = q.Where(t => t.Type == query.Type);
        return (await q.OrderByDescending(t => t.CreatedAt).Take(Math.Clamp(query.Limit, 1, 200)).ToListAsync(ct))
            .Select(t => new AdminTaskDto(t.Id, t.Type, t.Status, t.SubjectType, t.DepartmentId, t.Attempts, t.MaxAttempts, t.CreatedAt,
                t.ClaimedAt, t.FinishedAt, t.DeadlineAt, t.ErrorCode)).ToList();
    }
}

// ---- Агенти ----

public sealed record ListAgentClientsQuery : IQuery<IReadOnlyList<AgentClientDto>>;

internal sealed class ListAgentClientsHandler(AiDbContext db) : IQueryHandler<ListAgentClientsQuery, IReadOnlyList<AgentClientDto>>
{
    public async Task<IReadOnlyList<AgentClientDto>> Handle(ListAgentClientsQuery query, CancellationToken ct) =>
        (await db.AgentClients.AsNoTracking().OrderByDescending(c => c.CreatedAt).ToListAsync(ct)).Select(Map).ToList();

    public static AgentClientDto Map(AgentClient c) =>
        new(c.Id, c.Name, c.TokenPrefix, c.AllowedTypes, c.ExpiresAt, c.RevokedAt, c.LastUsedAt, c.WebhookUrl, c.WebhookSecret is { Length: > 0 }, c.CreatedAt);
}

public sealed record CreateAgentClientCommand(
    string Name, IReadOnlyList<string> AllowedTypes, int? ExpiresInDays, string? WebhookUrl, string? WebhookSecret)
    : ICommand<CreatedAgentClientDto>;

internal sealed class CreateAgentClientValidator : AbstractValidator<CreateAgentClientCommand>
{
    public CreateAgentClientValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Вкажіть назву агента.").MaximumLength(200).WithMessage("Назва — до 200 символів.");
        RuleFor(x => x.AllowedTypes).NotEmpty().WithMessage("Вкажіть типи задач, які може брати агент.");
        RuleFor(x => x.ExpiresInDays).Must(d => d is null or > 0).WithMessage("Строк токена — додатне число днів.");
        RuleFor(x => x.WebhookUrl).Must(u => string.IsNullOrWhiteSpace(u)
                || (Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && string.IsNullOrEmpty(uri.UserInfo)))
            .WithMessage("Адреса вебхука має бути абсолютною https-адресою без облікових даних.")
            .MaximumLength(1000).WithMessage("Адреса вебхука — до 1000 символів.");
    }
}

internal sealed class CreateAgentClientHandler(
    AiDbContext db, AiAvailability availability, ISettings settings, IFieldProtector protector, IHostEnvironment env, TimeProvider time)
    : ICommandHandler<CreateAgentClientCommand, CreatedAgentClientDto>
{
    public async Task<CreatedAgentClientDto> Handle(CreateAgentClientCommand command, CancellationToken ct)
    {
        var known = availability.All.Select(t => t.Type).ToHashSet();
        if (command.AllowedTypes.Any(t => !known.Contains(t)))
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(command.AllowedTypes), "Невідомий тип AI-задачі.")]);
        var maxDays = await settings.Get(AiSettingKeys.ClientTokenMaxDays, AiSettingKeys.DefaultClientTokenMaxDays, ct);
        var days = command.ExpiresInDays ?? maxDays;
        if (days > maxDays)
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(command.ExpiresInDays), $"Токен агента діє не довше {maxDays} днів.")]);
        var webhook = string.IsNullOrWhiteSpace(command.WebhookUrl) ? null : command.WebhookUrl.Trim();
        if (webhook is not null && new Uri(webhook).Scheme != Uri.UriSchemeHttps && !AiEnvironments.IsRelaxed(env))
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(command.WebhookUrl), "Вебхук лише за https.")]);

        var token = AgentTokens.NewAgentToken();
        var client = new AgentClient(command.Name, AgentTokens.Hash(token), AgentTokens.PrefixOf(token), command.AllowedTypes,
            time.GetUtcNow().AddDays(days), webhook);
        string? secret = null;
        if (webhook is not null)
        {
            secret = string.IsNullOrWhiteSpace(command.WebhookSecret)
                ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) : command.WebhookSecret.Trim();
            client.SetWebhookSecret(protector.Protect(secret, client.WebhookContext));
        }
        db.AgentClients.Add(client);
        await db.SaveChangesAsync(ct);
        // Згенерований секрет (свого не передали або передали лише пробіли) показується один раз; переданий — ні.
        return new CreatedAgentClientDto(ListAgentClientsHandler.Map(client), token, string.IsNullOrWhiteSpace(command.WebhookSecret) ? secret : null);
    }
}

public sealed record RevokeAgentClientCommand(Guid Id) : ICommand<AgentClientDto>;

internal sealed class RevokeAgentClientHandler(AiDbContext db, TimeProvider time)
    : ICommandHandler<RevokeAgentClientCommand, AgentClientDto>
{
    public async Task<AgentClientDto> Handle(RevokeAgentClientCommand command, CancellationToken ct)
    {
        var client = await db.AgentClients.FirstOrDefaultAsync(c => c.Id == command.Id, ct)
            ?? throw new NotFoundException("agent_client_not_found", "Агента не знайдено.");
        var now = time.GetUtcNow();
        client.Revoke(now);
        foreach (var token in await db.TaskTokens.Where(t => t.ClientId == client.Id && t.RevokedAt == null).ToListAsync(ct))
            token.Revoke(now, TokenRevokeReasons.ClientRevoked);
        await db.SaveChangesAsync(ct);
        return ListAgentClientsHandler.Map(client);
    }
}

// ---- Журнал викликів і замок ----

public sealed record ListToolCallsQuery(Guid? TaskId, Guid? ClientId, int Limit) : IQuery<IReadOnlyList<ToolCallDto>>;

internal sealed class ListToolCallsHandler(AiDbContext db) : IQueryHandler<ListToolCallsQuery, IReadOnlyList<ToolCallDto>>
{
    public async Task<IReadOnlyList<ToolCallDto>> Handle(ListToolCallsQuery query, CancellationToken ct)
    {
        var q = db.ToolCalls.AsNoTracking().AsQueryable();
        if (query.TaskId is { } task) q = q.Where(l => l.TaskId == task);
        if (query.ClientId is { } client) q = q.Where(l => l.ClientId == client);
        return (await q.OrderByDescending(l => l.At).Take(Math.Clamp(query.Limit, 1, 500)).ToListAsync(ct))
            .Select(l => new ToolCallDto(l.Id, l.TaskId, l.ClientId, l.Endpoint, l.Outcome, l.DurationMs, l.Ip, l.At)).ToList();
    }
}

public sealed record GetLegalGateQuery : IQuery<LegalGateDto>;

/// <summary>Для сторінки тоглів: «Потребує висновку юриста: не затверджено / затверджено &lt;ref&gt; &lt;дата&gt;».</summary>
internal sealed class GetLegalGateHandler(CandidateDataGate gate, AiAvailability availability) : IQueryHandler<GetLegalGateQuery, LegalGateDto>
{
    public Task<LegalGateDto> Handle(GetLegalGateQuery query, CancellationToken ct)
    {
        var o = gate.Options;
        return Task.FromResult(new LegalGateDto(gate.Required, gate.IsOpen, o.Approved, o.Approved ? o.ApprovalRef : null, o.Approved ? o.ApprovedOn : null,
            availability.All.Where(t => t.ContainsCandidatePersonalData).Select(t => new LegalGateTypeDto(t.Type, t.FeatureKey)).ToList()));
    }
}

/// <summary>Стан доступності типу задач: <c>available</c>, <c>disabled</c> (вимкнено тогл) чи <c>not_approved</c> (юридичний замок).</summary>
public sealed record AiTypeAvailabilityDto(string Type, string? SubjectType, string Status);

public sealed record AiAvailabilityDto(IReadOnlyList<AiTypeAvailabilityDto> Types);

public sealed record GetAiAvailabilityQuery : IQuery<AiAvailabilityDto>;

/// <summary>
/// Для UI: які типи задач зараз доступні (тогли + юридичний замок), щоб не показувати кнопки AI, які відповідять 404/409.
/// Лише стани, без прав: дозвіл на запуск перевіряє сам ендпоінт запуску.
/// </summary>
internal sealed class GetAiAvailabilityHandler(AiAvailability availability) : IQueryHandler<GetAiAvailabilityQuery, AiAvailabilityDto>
{
    /// <summary>
    /// Запис типу (subjectType = null) і по запису на кожен предмет типу (<see cref="IAiTaskType.SubjectTypes"/>): для питань до
    /// інтерв'ю вакансія (без ПД) і заявка (з ПД, під замком) мають різний стан.
    /// </summary>
    public async Task<AiAvailabilityDto> Handle(GetAiAvailabilityQuery query, CancellationToken ct)
    {
        var items = new List<AiTypeAvailabilityDto>();
        foreach (var type in availability.All)
        {
            items.Add(new(type.Type, null, Name(await availability.Check(type, null, ct))));
            foreach (var subject in type.SubjectTypes)
                items.Add(new(type.Type, subject, Name(await availability.Check(type, subject, ct))));
        }
        return new AiAvailabilityDto(items);
    }

    private static string Name(Availability a) => a switch
    {
        Availability.Available => "available",
        Availability.NotApproved => "not_approved",
        _ => "disabled"
    };
}
