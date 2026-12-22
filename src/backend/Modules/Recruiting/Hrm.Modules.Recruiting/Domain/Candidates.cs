using Hrm.Platform.Domain;

namespace Hrm.Modules.Recruiting.Domain;

public sealed class Candidate : Entity
{
    [Sensitive] public string FullName { get; private set; } = "";
    [Sensitive] public string? Email { get; private set; }
    [Sensitive] public List<string> Phones { get; private set; } = [];
    public string? City { get; private set; }
    public Guid SourceId { get; private set; }

    /// <summary>Дата згоди кандидата на обробку ПД; хто вніс — у CreatedBy (SDR-0001).</summary>
    public DateOnly ConsentGivenOn { get; private set; }
    public Guid? MergedIntoId { get; private set; }

    /// <summary>Людський номер (<c>К-1042</c> у прототипі): послідовність <c>recruit.candidate_number</c>, ставить БД. В URL лишається id.</summary>
    public long Number { get; private set; }

    /// <summary>
    /// Кадровий резерв (Q-117): коли кандидата переведено в резерв; <c>null</c> — не в резерві. Історія входів і виходів —
    /// <see cref="ReserveEntry"/>. Резерв не закриває найми сам: це робить режим групової дії (<c>close_applications</c>).
    /// </summary>
    public DateTimeOffset? ReserveSince { get; private set; }

    private Candidate() { }

    public bool InReserve => ReserveSince is not null;

    /// <summary>Переводить у резерв; повторний виклик нічого не міняє (повертає <c>false</c>).</summary>
    public bool EnterReserve(DateTimeOffset now)
    {
        if (ReserveSince is not null) return false;
        ReserveSince = now;
        return true;
    }

    /// <summary>Виводить із резерву (Q-120); не в резерві — <c>false</c>, нічого не змінено.</summary>
    public bool LeaveReserve()
    {
        if (ReserveSince is null) return false;
        ReserveSince = null;
        return true;
    }

    public static Candidate Create(string fullName, string? email, IEnumerable<string> phones, string? city, Guid sourceId, DateOnly consentGivenOn) => new()
    {
        FullName = CleanName(fullName),
        Email = email,
        Phones = phones.ToList(),
        City = string.IsNullOrWhiteSpace(city) ? null : city.Trim(),
        SourceId = sourceId,
        ConsentGivenOn = consentGivenOn
    };

    /// <summary>Керівні символи й переноси рядків (журнали, листи, заголовки) стають пробілом; повторні пробіли згортаються.</summary>
    internal static string CleanName(string value) =>
        string.Join(' ', new string(value.Select(c => char.IsControl(c) ? ' ' : c).ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Прийняті пропозиції AI: змінюються лише передані поля (null — не чіпати).</summary>
    public void ApplyContacts(string? fullName, bool setEmail, string? email, IReadOnlyList<string>? phones, string? city)
    {
        if (fullName is not null) FullName = CleanName(fullName);
        if (setEmail) Email = email;
        if (phones is not null) Phones = phones.ToList();
        if (city is not null) City = string.IsNullOrWhiteSpace(city) ? null : city.Trim();
    }

    /// <summary>Об'єднання: цей запис лишається, джерело (<paramref name="source"/>) стає посиланням на нього.</summary>
    public void AbsorbDuplicate(Candidate source)
    {
        if (source.MergedIntoId is not null)
            throw new AppException("candidate_already_merged", "Кандидата вже об'єднано з іншим записом.", 409);
        Email ??= source.Email;
        City ??= source.City;
        Phones = Phones.Union(source.Phones).ToList();
        // Кадровий резерв переходить разом із людиною; лишається раніша дата.
        if (source.ReserveSince is { } since && (ReserveSince is not { } own || since < own)) ReserveSince = since;
        source.ReserveSince = null;
        source.MergedIntoId = Id;
    }
}

public static class IdentityKind
{
    public const string Email = "email";
    public const string Phone = "phone";
    public const string Name = "name";
}

/// <summary>Нормалізований ключ кандидата. Унікальний для email і телефону; для ПІБ — триграмний пошук.</summary>
public sealed class CandidateIdentity : Entity
{
    public Guid CandidateId { get; private set; }
    public string Kind { get; private set; } = "";
    [Sensitive] public string Value { get; private set; } = "";

    private CandidateIdentity() { }

    public CandidateIdentity(Guid candidateId, string kind, string value)
    {
        CandidateId = candidateId;
        Kind = kind;
        Value = value;
    }

    public void ReassignTo(Guid candidateId) => CandidateId = candidateId;

    public static IEnumerable<CandidateIdentity> For(Guid candidateId, string fullName, string? email, IEnumerable<string> phones)
    {
        foreach (var key in CandidateNormalizer.NameKeys(fullName)) yield return new(candidateId, IdentityKind.Name, key);
        if (CandidateNormalizer.Email(email) is { } e) yield return new(candidateId, IdentityKind.Email, e);
        foreach (var phone in phones.Select(CandidateNormalizer.Phone).Where(p => p is not null).Distinct())
            yield return new(candidateId, IdentityKind.Phone, phone!);
    }
}

public static class CandidateFileKind
{
    public const string Resume = "resume";
    public const string Other = "other";
}

public sealed class CandidateFile : Entity
{
    public Guid CandidateId { get; private set; }
    public Guid FileId { get; private set; }
    public string Kind { get; private set; } = "";

    private CandidateFile() { }

    public CandidateFile(Guid candidateId, Guid fileId, string kind)
    {
        CandidateId = candidateId;
        FileId = fileId;
        Kind = kind;
    }

    public void ReassignTo(Guid candidateId) => CandidateId = candidateId;
}

public static class ProfileSources
{
    public const string Manual = "manual";
    public const string Ai = "ai";
    public const string AiEdited = "ai_edited";
}

/// <summary>
/// Профіль кандидата (досвід, освіта, навички): заповнюється вручну чи прийнятою пропозицією AI (ADR-0011: ручний екран —
/// основний). Джерело й модель позначають «AI» в інтерфейсі.
/// </summary>
public sealed class CandidateProfile : Entity
{
    public Guid CandidateId { get; private set; }
    [Sensitive] public string? Summary { get; private set; }
    public decimal? TotalExperienceYears { get; private set; }
    public List<string> Skills { get; private set; } = [];
    public string LanguagesJson { get; private set; } = "[]";
    [Sensitive] public string ExperienceJson { get; private set; } = "[]";
    [Sensitive] public string EducationJson { get; private set; } = "[]";
    public string Source { get; private set; } = ProfileSources.Manual;
    public Guid? AiTaskId { get; private set; }
    public string? Model { get; private set; }

    private CandidateProfile() { }

    public CandidateProfile(Guid candidateId) => CandidateId = candidateId;

    public void Replace(
        string? summary, decimal? years, IEnumerable<string> skills, string languagesJson, string experienceJson, string educationJson,
        string source, Guid? aiTaskId, string? model)
    {
        Summary = string.IsNullOrWhiteSpace(summary) ? null : summary.Trim();
        TotalExperienceYears = years;
        Skills = skills.ToList();
        LanguagesJson = languagesJson;
        ExperienceJson = experienceJson;
        EducationJson = educationJson;
        Source = source;
        AiTaskId = aiTaskId;
        Model = model;
    }

    public void ReassignTo(Guid candidateId) => CandidateId = candidateId;

    public void SetSummary(string? value) => Summary = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    public void SetYears(decimal? value) => TotalExperienceYears = value;
    public void SetSkills(IEnumerable<string> value) => Skills = value.ToList();
    public void SetLanguages(string json) => LanguagesJson = json;
    public void SetExperience(string json) => ExperienceJson = json;
    public void SetEducation(string json) => EducationJson = json;

    public void MarkSource(string source, Guid? aiTaskId, string? model)
    {
        Source = source;
        AiTaskId = aiTaskId;
        Model = model;
    }
}

public static class ReserveActions
{
    public const string Added = "added";
    public const string ApplicationsClosed = "applications_closed";
    public const string Removed = "removed";
}

public static class ReserveModes
{
    /// <summary>Завершити всі активні найми кандидата (статус «знято», без листа).</summary>
    public const string CloseApplications = "close_applications";

    /// <summary>Лишити активні найми як є.</summary>
    public const string KeepApplications = "keep_applications";

    public static readonly IReadOnlyList<string> All = [CloseApplications, KeepApplications];
}

/// <summary>
/// Історія кадрового резерву: кожен вхід і завершення наймів (хто — <c>CreatedBy</c>, коли — <c>CreatedAt</c>), режим, скільки наймів завершено
/// й операція, у межах якої це зроблено. Вихід (<see cref="ReserveActions.Removed"/>) може мати причину: це вільний текст про людину, тож чутливий.
/// </summary>
public sealed class ReserveEntry : Entity
{
    public Guid CandidateId { get; private set; }
    public string Action { get; private set; } = ReserveActions.Added;
    public string? Mode { get; private set; }
    public int ClosedApplications { get; private set; }
    public Guid? BulkOperationId { get; private set; }

    public const int ReasonMax = 500;
    [Sensitive] public string? Reason { get; private set; }

    private ReserveEntry() { }

    public static ReserveEntry Leave(Guid candidateId, string? reason, Guid? bulkOperationId) =>
        new(candidateId, ReserveActions.Removed, null, 0, bulkOperationId) { Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim() };

    public ReserveEntry(Guid candidateId, string action, string? mode, int closedApplications, Guid? bulkOperationId)
    {
        CandidateId = candidateId;
        Action = action;
        Mode = mode;
        ClosedApplications = closedApplications;
        BulkOperationId = bulkOperationId;
    }

    public void ReassignTo(Guid candidateId) => CandidateId = candidateId;
}
