using System.Text.Json;
using Hrm.Modules.Engagement.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Analytics;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;

namespace Hrm.Modules.Engagement.Application;

public static class Kyiv
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public static DateOnly DateOf(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, Zone).DateTime);

    public static DateOnly Today(TimeProvider time) => DateOf(time.GetUtcNow());
}

/// <summary>Налаштування модуля (Settings, ADR-0006): значення за замовчуванням діють і без рядка в базі.</summary>
public static class EngagementSettings
{
    public const string KpiYellowFrom = "engagement.kpi-yellow-from";
    public const int DefaultKpiYellowFrom = 80;
    public const string EnpsRemindDays = "engagement.enps-remind-days";
    public const int DefaultEnpsRemindDays = 2;

    /// <summary>
    /// Поріг малих груп: спільний для платформи (не менше 5) плюс одна відповідь. Той, хто сам відповідав, віднімає від чисел себе, і решта все одно не
    /// менша за спільний поріг (як в ADR-0029).
    /// </summary>
    public static async Task<int> MinGroup(ISettings settings, CancellationToken ct) => await AnalyticsSettings.ReadMinGroup(settings, ct) + 1;
}

public sealed record EngagementDepartmentDto(Guid Id, string Name, int Depth);

/// <summary>Підрозділ області з його шляхом.</summary>
internal sealed record Area(IReadOnlyList<DepartmentNode> Tree)
{
    private readonly Dictionary<Guid, DepartmentNode> _byId = Tree.ToDictionary(d => d.Id);

    public bool Has(Guid id) => _byId.ContainsKey(id);

    public string Name(Guid id) => _byId.GetValueOrDefault(id)?.Name ?? "—";

    /// <summary>Підрозділ із дочірніми або вся область. Поза областю — 404, як і неіснуючий.</summary>
    public IReadOnlyList<Guid> Under(Guid? departmentId)
    {
        if (departmentId is not { } id) return Tree.Select(d => d.Id).ToList();
        var node = _byId.GetValueOrDefault(id) ?? throw EngagementAccess.DepartmentNotFound();
        return Tree.Where(d => d.Path.StartsWith(node.Path, StringComparison.Ordinal)).Select(d => d.Id).ToList();
    }
}

/// <summary>Область дозволів і власна особа користувача.</summary>
internal sealed class EngagementAccess(ICurrentUser user, IDataScope scope, IOrgOverview org, IEmployeeDirectory directory)
{
    public static NotFoundException DepartmentNotFound() => new("department_not_found", "Підрозділ не знайдено.");

    public Guid UserId => user.UserId ?? throw new ForbiddenException();

    public Task<DepartmentScope> Scope(string permission, CancellationToken ct) => scope.DepartmentIds(permission, ct);

    public async Task<Area> AreaOf(string permission, CancellationToken ct)
    {
        var allowed = await Scope(permission, ct);
        return new Area(allowed.Unrestricted ? await org.GetDepartmentTree(null, ct)
            : allowed.DepartmentIds.Count == 0 ? [] : await org.GetDepartmentTree(allowed.DepartmentIds, ct));
    }

    /// <summary>Підрозділи області для вибору у формах.</summary>
    public async Task<IReadOnlyList<EngagementDepartmentDto>> Departments(string permission, CancellationToken ct)
    {
        var tree = (await AreaOf(permission, ct)).Tree;
        return tree.Select(d => new EngagementDepartmentDto(d.Id, d.Name, tree.Count(p => p.Id != d.Id && d.Path.StartsWith(p.Path, StringComparison.Ordinal)))).ToList();
    }

    /// <summary>Особи, якими є користувач: зв'язана з обліковим записом або знайдена за підтвердженим email.</summary>
    public async Task<IReadOnlyList<Guid>> Selves(CancellationToken ct)
    {
        if (user.EmployeeId is { } me) return [me];
        if (user.VerifiedEmail is not { } email) return [];
        return (await directory.FindPersonsByEmail([email.Trim().ToLowerInvariant()], ct)).Select(p => p.PersonId).Distinct().ToList();
    }
}

/// <summary>Шифрування відповідей, коментарів і нотаток: контекст прив'язує шифротекст до рядка.</summary>
internal sealed class EngagementCrypto(IFieldProtector protector)
{
    internal sealed record Vote(Guid DepartmentId, int Score, string? Comment);

    /// <summary>Довжина відповіді однакова для всіх: інакше довжина шифротексту видавала б оцінку 10 чи наявність коментаря. Коментар до 2000 символів у JSON — до 12 000 байтів.</summary>
    internal const int VoteLength = 12_200;

    public string ProtectVote(Guid id, Vote vote) => protector.Protect(JsonSerializer.Serialize(vote).PadRight(VoteLength), $"engage.enps_vote:{id}");
    public Vote ReadVote(Guid id, string payload) => JsonSerializer.Deserialize<Vote>(protector.Unprotect(payload, $"engage.enps_vote:{id}"))!;

    public string ProtectComment(Guid id, string text) => protector.Protect(text, $"engage.enps_comment:{id}");
    public string ReadComment(Guid id, string body) => protector.Unprotect(body, $"engage.enps_comment:{id}");

    public string ProtectNotes(Guid id, string? text) => string.IsNullOrWhiteSpace(text) ? "" : protector.Protect(text.Trim(), $"engage.agenda_item:{id}:notes");
    public string ReadNotes(Guid id, string notes) => notes.Length == 0 ? "" : protector.Unprotect(notes, $"engage.agenda_item:{id}:notes");
}

internal static class Input
{
    public static AppException Invalid(string message) => new("validation", message);

    public static string Text(string? value, int max, string field)
    {
        var text = value?.Trim() ?? "";
        if (text.Length == 0) throw Invalid($"Заповніть поле «{field}».");
        return text.Length <= max ? text : throw Invalid($"Поле «{field}» — до {max} символів.");
    }

    public static string? Optional(string? value, int max, string field)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        return text.Length <= max ? text : throw Invalid($"Поле «{field}» — до {max} символів.");
    }
}
