using Hrm.Platform.Domain;
using Hrm.Platform.Security;

namespace Hrm.Modules.Development.Domain;

// ---- Зріз 2, PR 2: кадровий резерв (БВ-8). Лише id, коди, дати й зашифровані тексти: імен і посад у develop немає. ----

/// <summary>Готовність наступника: готовий зараз, через рік, понад рік.</summary>
public static class ReserveReadiness
{
    public const string ReadyNow = "ready_now";
    public const string OneYear = "one_year";
    public const string OverOneYear = "over_one_year";

    public static readonly IReadOnlyList<string> All = [ReadyNow, OneYear, OverOneYear];

    public static bool IsValid(string? value) => value is not null && All.Contains(value);

    /// <summary>Ранг для «найкращої готовності»: менше — краще.</summary>
    public static int Rank(string readiness) => readiness switch
    {
        ReadyNow => 0,
        OneYear => 1,
        _ => 2
    };

    /// <summary>Найкраща готовність серед наступників; немає наступників — null.</summary>
    public static string? Best(IEnumerable<string> readiness) => readiness.OrderBy(Rank).FirstOrDefault();
}

public static class KeyPositionStatuses
{
    public const string Active = "active";
    public const string Archived = "archived";
}

public static class NominationStatuses
{
    public const string Active = "active";
    public const string Appointed = "appointed";
    public const string Removed = "removed";
}

public static class NominationCloseReasons
{
    public const string ByHr = "by_hr";
    public const string EmploymentEnded = "employment_ended";
    public const string Appointed = "appointed";
    public const string KeyPositionArchived = "key_position_archived";
}

/// <summary>Джерело номінації: <c>hr_request</c> зарезервовано (Q-182).</summary>
public static class NominationSources
{
    public const string Manual = "manual";
    public const string HrRequest = "hr_request";
}

/// <summary>Покриття ключової посади: немає наступників, є, але жоден не готовий зараз, є готовий зараз.</summary>
public static class ReserveCoverage
{
    public const string None = "none";
    public const string NotReady = "not_ready";
    public const string Ready = "ready";

    public static readonly IReadOnlyList<string> All = [None, NotReady, Ready];

    public static string Of(IReadOnlyCollection<string> readiness) =>
        readiness.Count == 0 ? None : readiness.Contains(ReserveReadiness.ReadyNow) ? Ready : NotReady;
}

/// <summary>Рівень доступу глядача до номінації чи ключової посади: немає (404), читання без обґрунтування, ведення.</summary>
public enum ReserveAccessLevel
{
    None = 0,
    Read = 1,
    Manage = 2
}

/// <summary>
/// Хто дивиться: особа (<see cref="EmployeeId"/>; null — немає зв'язку з особою, Q-33), області <c>development.reserve.manage</c> і
/// <c>development.reserve.read</c> (null — дозволу немає), ключові посади, які глядач обіймає (<see cref="HeldKeyPositionIds"/>), і ключові посади, на які
/// глядач сам має активну номінацію (<see cref="NominatedKeyPositionIds"/>). Обидва набори приховують посаду цілком (<see cref="HiddenKeyPositionIds"/>): інакше
/// резервіст-HRBP дізнався б з ліміту, архіву чи версії посади про інших наступників і про власну номінацію.
/// </summary>
public sealed record ReserveViewer(Guid? EmployeeId, DepartmentScope? Manage, DepartmentScope? Read, IReadOnlySet<Guid> HeldKeyPositionIds,
    IReadOnlySet<Guid>? NominatedKeyPositionIds = null)
{
    /// <summary>Посади, яких глядач не бачить ніде (списки, картки, лічильники, вхідні, зміни): обіймає або сам номінований.</summary>
    public IReadOnlySet<Guid> HiddenKeyPositionIds { get; } =
        NominatedKeyPositionIds is { Count: > 0 } n ? HeldKeyPositionIds.Union(n).ToHashSet() : HeldKeyPositionIds;

    /// <summary>Читання за <c>reserve.read</c> — лише зі зв'язком з особою (fail-closed): без неї неможливо виключити себе й свої посади.</summary>
    public bool CanRead => Read is not null && EmployeeId is not null;

    public bool CanManage => Manage is not null;
}

/// <summary>
/// Видимість резерву (TDD «Видимість і журнал доступу»). Чиста функція: юніт-тести матриці. Спільне для всіх ролей: себе не бачить ніхто; ключову
/// посаду, яку обіймає глядач, і її наступників не бачить ніхто; без зв'язку з особою — лише ролі <c>reserve.manage</c>.
/// </summary>
public static class ReserveVisibility
{
    /// <summary>Ключова посада: ведення — область <c>reserve.manage</c> за підрозділом посади; читання — область <c>reserve.read</c> (зі зв'язком з особою).</summary>
    public static ReserveAccessLevel KeyPosition(ReserveViewer v, Guid keyPositionId, Guid keyPositionDepartmentId)
    {
        if (v.HiddenKeyPositionIds.Contains(keyPositionId)) return ReserveAccessLevel.None;
        if (v.Manage is { } m && m.Allows(keyPositionDepartmentId)) return ReserveAccessLevel.Manage;
        if (v.CanRead && v.Read!.Allows(keyPositionDepartmentId)) return ReserveAccessLevel.Read;
        return ReserveAccessLevel.None;
    }

    /// <summary>
    /// Номінація: власна (резервіст — глядач), на посаду, яку обіймає глядач, і на посаду, куди номінований сам глядач, — ні для кого. Ведення — область <c>reserve.manage</c> за підрозділом
    /// ключової посади. Читання (керівник) — резервіст або ключова посада в області <c>reserve.read</c>, лише зі зв'язком з особою.
    /// </summary>
    public static ReserveAccessLevel Nomination(ReserveViewer v, Guid keyPositionId, Guid keyPositionDepartmentId, Guid nomineePersonId, Guid nomineeDepartmentId)
    {
        if (v.EmployeeId is { } me && me == nomineePersonId) return ReserveAccessLevel.None;
        if (v.HiddenKeyPositionIds.Contains(keyPositionId)) return ReserveAccessLevel.None;
        if (v.Manage is { } m && m.Allows(keyPositionDepartmentId)) return ReserveAccessLevel.Manage;
        if (v.CanRead && (v.Read!.Allows(nomineeDepartmentId) || v.Read.Allows(keyPositionDepartmentId))) return ReserveAccessLevel.Read;
        return ReserveAccessLevel.None;
    }
}

/// <summary>Правила номінації (TDD «Кадровий резерв»): перевірки резервіста, наставника, ліміту. Чисті функції.</summary>
public static class NominationRules
{
    public const int MaxJustification = 2000;
    public const int MaxComment = 2000;

    /// <summary>
    /// Резервіст: активний, не автор, не той, хто обіймає посаду, на підприємстві ключової посади. Повертає код помилки або null.
    /// </summary>
    public static string? CheckNominee(Guid personId, Guid? authorPersonId, bool active, bool holdsKeyPosition, bool sameEnterprise) =>
        authorPersonId == personId || !active || holdsKeyPosition || !sameEnterprise ? "reserve_person_invalid" : null;

    /// <summary>Наставник: активний працівник, не сам резервіст.</summary>
    public static string? CheckMentor(Guid mentorPersonId, Guid nomineePersonId, bool active) =>
        mentorPersonId == nomineePersonId || !active ? "reserve_mentor_invalid" : null;

    public static bool LimitReached(int activeSuccessors, int max) => activeSuccessors >= max;

    /// <summary>
    /// Автозакриття (<c>development-daily</c>): відносини закінчились → <c>employment_ended</c>; особа обіймає ключову посаду (знімок основного місця або
    /// чинні відносини Org, зокрема сумісництво, — <paramref name="holdsKeyPosition"/>) → <c>appointed</c>; посаду архівовано → <c>key_position_archived</c>;
    /// інакше null.
    /// </summary>
    public static string? AutoCloseReason(bool employmentActive, bool holdsKeyPosition, bool keyPositionArchived)
    {
        if (keyPositionArchived) return NominationCloseReasons.KeyPositionArchived;
        if (!employmentActive) return NominationCloseReasons.EmploymentEnded;
        if (holdsKeyPosition) return NominationCloseReasons.Appointed;
        return null;
    }

    /// <summary>Дата наступного перегляду: явна — від завтра до +36 міс., інакше сьогодні + <paramref name="months"/>.</summary>
    public static DateOnly? NextReview(DateOnly today, int months, DateOnly? requested) =>
        requested is { } r ? (r > today && r <= today.AddMonths(36) ? r : null) : today.AddMonths(months);
}

/// <summary>Ключова посада — пара (посада Org, підрозділ Org). Примітка — без персональних даних.</summary>
public sealed class KeyPosition : Entity
{
    public const int MaxNote = 500;

    public Guid PositionId { get; private set; }
    public Guid DepartmentId { get; private set; }
    public string Status { get; private set; } = KeyPositionStatuses.Active;
    public string? Note { get; private set; }
    public Guid CreatedByUserId { get; private set; }

    /// <summary>Хто й коли архівував (власний слід змін резерву: у <c>audit.change_log</c> резерв не пишеться).</summary>
    public Guid? ArchivedByUserId { get; private set; }

    public DateTimeOffset? ArchivedAt { get; private set; }

    private KeyPosition() { }

    public KeyPosition(Guid positionId, Guid departmentId, string? note, Guid by)
    {
        PositionId = positionId;
        DepartmentId = departmentId;
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        CreatedByUserId = by;
    }

    public bool IsActive => Status == KeyPositionStatuses.Active;

    public void Archive(Guid by, DateTimeOffset now)
    {
        if (!IsActive) throw new AppException("key_position_invalid", "Ключову посаду вже архівовано.");
        Status = KeyPositionStatuses.Archived;
        ArchivedByUserId = by;
        ArchivedAt = now;
    }
}

/// <summary>
/// Номінація наступника на ключову посаду. <see cref="DepartmentId"/> — знімок підрозділу резервіста (область керівника), нічна звірка його оновлює.
/// Жодних подій: номінація не надсилає нічого ні резервісту, ні наставнику (SDR-0001, Q-178).
/// </summary>
public sealed class Nomination : Entity
{
    public Guid KeyPositionId { get; private set; }
    public Guid PersonId { get; private set; }
    public Guid DepartmentId { get; private set; }
    public string Readiness { get; private set; } = ReserveReadiness.OverOneYear;
    public Guid? MentorPersonId { get; private set; }

    /// <summary>Обґрунтування (шифр <c>IFieldProtector</c>, контекст <c>develop.nomination:{id}:justification</c>).</summary>
    [Sensitive] public string Justification { get; private set; } = "";

    public string Source { get; private set; } = NominationSources.Manual;
    public string Status { get; private set; } = NominationStatuses.Active;
    public string? ClosedReason { get; private set; }

    /// <summary>Коментар ручного закриття (шифр, контекст <c>develop.nomination:{id}:close_comment</c>); порожньо — без коментаря.</summary>
    [Sensitive] public string CloseComment { get; private set; } = "";

    public Guid NominatedByUserId { get; private set; }
    public DateTimeOffset NominatedAt { get; private set; }
    public DateOnly LastReviewOn { get; private set; }
    public DateOnly NextReviewOn { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>Хто закрив; null — автоматично (<c>development-daily</c>, архів посади — той, хто архівував). Власний слід змін резерву замість <c>audit.change_log</c>.</summary>
    public Guid? ClosedByUserId { get; private set; }

    /// <summary>Хто й коли востаннє змінив наставника (власний слід змін; null — не змінювали після номінації або стерто ретенцією чи звільненням).</summary>
    public Guid? MentorSetByUserId { get; private set; }

    public DateTimeOffset? MentorSetAt { get; private set; }

    private Nomination() { }

    public Nomination(Guid id, Guid keyPositionId, Guid personId, Guid departmentId, string readiness, Guid? mentorPersonId, string protectedJustification, Guid by,
        DateTimeOffset now, DateOnly today, DateOnly nextReviewOn)
    {
        Id = id;
        KeyPositionId = keyPositionId;
        PersonId = personId;
        DepartmentId = departmentId;
        Readiness = readiness;
        MentorPersonId = mentorPersonId;
        Justification = protectedJustification;
        NominatedByUserId = by;
        NominatedAt = now;
        LastReviewOn = today;
        NextReviewOn = nextReviewOn;
    }

    public bool IsActive => Status == NominationStatuses.Active;

    private void EnsureActive()
    {
        if (!IsActive) throw new AppException("nomination_closed", "Номінацію закрито.", 409);
    }

    public void SetMentor(Guid? mentorPersonId, Guid by, DateTimeOffset now)
    {
        EnsureActive();
        MentorPersonId = mentorPersonId;
        MentorSetByUserId = by;
        MentorSetAt = now;
    }

    public void Review(string readiness, DateOnly today, DateOnly nextReviewOn)
    {
        EnsureActive();
        Readiness = readiness;
        LastReviewOn = today;
        NextReviewOn = nextReviewOn;
    }

    /// <summary>Закриття: <c>appointed</c> — статус «призначено», решта причин — «вилучено».</summary>
    public void Close(string reason, DateTimeOffset now, Guid? by = null, string protectedComment = "")
    {
        EnsureActive();
        Status = reason == NominationCloseReasons.Appointed ? NominationStatuses.Appointed : NominationStatuses.Removed;
        ClosedReason = reason;
        ClosedAt = now;
        ClosedByUserId = by;
        CloseComment = protectedComment;
    }

    public void SetDepartment(Guid departmentId) => DepartmentId = departmentId;

    /// <summary>Наставник звільнився (<c>development-daily</c>) або ретенція — запис про наставника стирається.</summary>
    public void ForgetMentor() => MentorPersonId = null;
}

/// <summary>Перегляд готовності (перший пише номінація). Коментар — шифр, контекст <c>develop.nomination_review:{id}:comment</c>.</summary>
public sealed class NominationReview : Entity
{
    public Guid NominationId { get; private set; }
    public DateOnly ReviewedOn { get; private set; }
    public string Readiness { get; private set; } = ReserveReadiness.OverOneYear;
    [Sensitive] public string Comment { get; private set; } = "";
    public Guid ByUserId { get; private set; }

    private NominationReview() { }

    public NominationReview(Guid id, Guid nominationId, DateOnly reviewedOn, string readiness, string protectedComment, Guid by)
    {
        Id = id;
        NominationId = nominationId;
        ReviewedOn = reviewedOn;
        Readiness = readiness;
        Comment = protectedComment;
        ByUserId = by;
    }
}

public static class ReserveProposalDecisions
{
    public const string Accepted = "accepted";
    public const string Dismissed = "dismissed";
}

/// <summary>
/// Рішення координатора щодо пропозиції навчання за правилом <c>reserve</c> чи <c>mentor</c>. Самі пропозиції не зберігаються. Посилання на створене призначення
/// немає навмисно: із призначення не видно, що його причина — резерв.
/// </summary>
public sealed class ReserveProposalDecision : Entity
{
    public Guid RuleId { get; private set; }
    public Guid NominationId { get; private set; }
    public Guid PersonId { get; private set; }
    public string Decision { get; private set; } = ReserveProposalDecisions.Dismissed;
    public Guid ByUserId { get; private set; }
    public DateTimeOffset DecidedAt { get; private set; }

    private ReserveProposalDecision() { }

    public ReserveProposalDecision(Guid ruleId, Guid nominationId, Guid personId, string decision, Guid by, DateTimeOffset now)
    {
        RuleId = ruleId;
        NominationId = nominationId;
        PersonId = personId;
        Decision = decision;
        ByUserId = by;
        DecidedAt = now;
    }
}

public static class ReserveProposalRules
{
    /// <summary>Кого стосується правило за цією номінацією і відколи; наставника немає — null.</summary>
    public static (Guid PersonId, DateTimeOffset Since)? Subject(string trigger, Nomination n) => trigger switch
    {
        LearningTriggers.Reserve => (n.PersonId, n.NominatedAt),
        LearningTriggers.Mentor when n.MentorPersonId is { } mentor => (mentor, n.MentorSetAt ?? n.NominatedAt),
        _ => null
    };
}
