using Hrm.Modules.Veterans.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Veterans.Domain;

/// <summary>
/// Картка супроводу ветерана (припущення, Q-109). Усі поля, крім id, версії й службових міток, <c>[Sensitive]</c>: у <c>audit.change_log</c> лише назви полів.
/// <c>Version</c> росте лише з дією користувача через API; джоби (підрозділ, кінець трудових відносин) версію не чіпають, тож відкрита картка не отримує хибного 409.
/// </summary>
public sealed class VeteranCase : Entity
{
    /// <summary>Код для інтерфейсу (<c>В-017</c>): послідовність БД, видається при вставці.</summary>
    [Sensitive] public long Code { get; private set; }
    [Sensitive] public Guid PersonId { get; private set; }
    [Sensitive] public Guid? DepartmentId { get; private set; }
    [Sensitive] public string Category { get; private set; } = VeteranCategories.Veteran;
    [Sensitive] public string Stage { get; private set; } = VeteranStages.Intake;
    [Sensitive] public Guid CoordinatorUserId { get; private set; }
    [Sensitive] public DateOnly OpenedOn { get; private set; }
    [Sensitive] public DateOnly? ClosedOn { get; private set; }
    [Sensitive] public string? CloseReason { get; private set; }
    [Sensitive] public DateOnly ConsentGivenOn { get; private set; }
    [Sensitive] public string PreferredContact { get; private set; } = VeteranContactChannels.InPerson;
    [Sensitive] public DateOnly? NextMeetingOn { get; private set; }
    [Sensitive] public bool SubscribePosts { get; private set; }

    /// <summary>
    /// Коли картку (востаннє) підписано на дописи (<see cref="StampSubscription"/>); null — не підписано. Повтор розсилки виконаної публікації не бере картки,
    /// підписані після неї.
    /// </summary>
    [Sensitive] public DateTimeOffset? PostsSubscribedAt { get; private set; }

    /// <summary>Email для розсилки: шифр (контекст <c>veterans.veteran_case:{id}:delivery_email</c>); порожньо — немає.</summary>
    [Sensitive] public string DeliveryEmail { get; private set; } = "";

    [Sensitive] public DateOnly? EmploymentEndedOn { get; private set; }
    [Sensitive] public string Source { get; private set; } = VeteranCaseSources.Manual;

    /// <summary>
    /// З якого дня координатор не має <c>veterans.case.write</c> в підрозділі картки (джоба синхронізації перенесла картку чи змінились ролі): вид вхідних
    /// <c>veterans.coordinator-out-of-scope</c> керівнику супроводу. Знімається передачею або наступною синхронізацією. Версію не змінює.
    /// </summary>
    [Sensitive] public DateOnly? CoordinatorOutOfScopeSince { get; private set; }

    public int Version { get; private set; } = 1;

    private VeteranCase() { }

    public bool IsClosed => Stage == VeteranStages.Closed;

    public static VeteranCase Create(Guid id, Guid personId, Guid? departmentId, string category, string stage, Guid coordinator, DateOnly openedOn, DateOnly consentGivenOn,
        string preferredContact, DateOnly? nextMeetingOn, bool subscribePosts, string cipherEmail, string source) =>
        new()
        {
            Id = id, PersonId = personId, DepartmentId = departmentId, Category = category, Stage = stage, CoordinatorUserId = coordinator, OpenedOn = openedOn,
            ConsentGivenOn = consentGivenOn, PreferredContact = preferredContact, NextMeetingOn = nextMeetingOn, SubscribePosts = subscribePosts, DeliveryEmail = cipherEmail,
            Source = source
        };

    /// <summary>Застаріла версія — 409 <c>veteran_case_version_conflict</c> з поточною версією й <c>changedAt</c>.</summary>
    public void EnsureVersion(int expected)
    {
        if (Version == expected) return;
        throw new AppException("veteran_case_version_conflict", "Картку вже змінили: оновіть її й повторіть дію.", 409,
            new Dictionary<string, object?> { ["version"] = Version, ["changedAt"] = UpdatedAt ?? CreatedAt });
    }

    public void EnsureOpen()
    {
        if (IsClosed) throw new AppException("veteran_case_closed", "Картку закрито.", 409);
    }

    /// <summary>Змінює редаговані поля; закриття й повторне відкриття — окремими діями. Версію піднімає викликач через <see cref="Bump"/>.</summary>
    public void Edit(string category, string stage, string preferredContact, DateOnly? nextMeetingOn, bool subscribePosts, string cipherEmail, DateOnly consentGivenOn)
    {
        EnsureOpen();
        Category = category;
        Stage = stage;
        PreferredContact = preferredContact;
        NextMeetingOn = nextMeetingOn;
        SubscribePosts = subscribePosts;
        DeliveryEmail = cipherEmail;
        ConsentGivenOn = consentGivenOn;
    }

    public void Bump() => Version++;

    /// <summary>Мітка підписки на дописи: ставиться під час підписки (якщо її ще немає) і знімається з відпискою.</summary>
    public void StampSubscription(DateTimeOffset now) => PostsSubscribedAt = SubscribePosts ? PostsSubscribedAt ?? now : null;

    /// <summary>
    /// Передача іншому координатору (одержувача перевірено в області картки) з підняттям версії; сповіщення одержувача — подією (id і версія картки).
    /// Позначка «координатор поза областю» знімається.
    /// </summary>
    public void HandOver(Guid toUserId)
    {
        EnsureOpen();
        var from = CoordinatorUserId;
        CoordinatorUserId = toUserId;
        CoordinatorOutOfScopeSince = null;
        Bump();
        Raise(new VeteranCaseHandedOver(Id, toUserId, from, Version));
    }

    public void Close(string reason, DateOnly today)
    {
        EnsureOpen();
        Stage = VeteranStages.Closed;
        CloseReason = reason;
        ClosedOn = today;
    }

    /// <summary>
    /// Повторне відкриття: картка повертається на етап «active», причина закриття стирається. Позначка кінця трудових відносин лишається: її знімає лише
    /// синхронізація з Org, коли людина знову працює (подія історії <c>employment_resumed</c>).
    /// </summary>
    public void Reopen()
    {
        if (!IsClosed) throw new AppException("veteran_case_not_closed", "Картку не закрито.", 409);
        Stage = VeteranStages.Active;
        ClosedOn = null;
        CloseReason = null;
    }

    /// <summary>Службова синхронізація з Org (джоба): без зміни версії. Події історії пише викликач.</summary>
    public void SyncPlacement(Guid? departmentId, DateOnly? employmentEndedOn)
    {
        DepartmentId = departmentId;
        EmploymentEndedOn = employmentEndedOn;
    }

    /// <summary>Позначка «координатор поза областю картки» (джоба синхронізації): без зміни версії.</summary>
    public void MarkCoordinatorScope(DateOnly? outOfScopeSince) => CoordinatorOutOfScopeSince = outOfScopeSince;
}

/// <summary>Запит ветерана з наступною дією: що зробити, хто виконує (користувач чи текстова роль) і до коли.</summary>
public sealed class SupportRequest : Entity
{
    [Sensitive] public Guid CaseId { get; private set; }
    [Sensitive] public long Number { get; private set; }
    [Sensitive] public string Topic { get; private set; } = "other";

    /// <summary>Шифр, контекст <c>veterans.support_request:{id}:title</c>.</summary>
    [Sensitive] public string Title { get; private set; } = "";

    [Sensitive] public string Status { get; private set; } = RequestStatuses.New;
    [Sensitive] public DateOnly OpenedOn { get; private set; }
    [Sensitive] public DateOnly? ClosedOn { get; private set; }
    [Sensitive] public string? Outcome { get; private set; }

    /// <summary>Шифр, контекст <c>…:next_action_text</c>; порожньо — наступної дії немає.</summary>
    [Sensitive] public string NextActionText { get; private set; } = "";

    [Sensitive] public Guid? NextActionAssigneeUserId { get; private set; }

    /// <summary>Шифр, контекст <c>…:next_action_assignee_label</c>; порожньо — виконавець користувач або дії немає.</summary>
    [Sensitive] public string NextActionAssigneeLabel { get; private set; } = "";

    [Sensitive] public DateOnly? NextActionDueOn { get; private set; }
    [Sensitive] public string? CreatedWithKey { get; private set; }
    public int Version { get; private set; } = 1;

    private SupportRequest() { }

    public bool IsOpen => VeteranRules.IsOpen(Status);
    public bool HasNextAction => NextActionText.Length > 0 && NextActionDueOn is not null;

    public static SupportRequest Create(Guid id, Guid caseId, string topic, string cipherTitle, DateOnly openedOn, string? createdWithKey) =>
        new() { Id = id, CaseId = caseId, Topic = topic, Title = cipherTitle, OpenedOn = openedOn, CreatedWithKey = createdWithKey };

    public void EnsureVersion(int expected)
    {
        if (Version == expected) return;
        throw new AppException("veteran_request_version_conflict", "Запит вже змінили: оновіть картку й повторіть дію.", 409,
            new Dictionary<string, object?> { ["version"] = Version, ["changedAt"] = UpdatedAt ?? CreatedAt });
    }

    public void EnsureOpen()
    {
        if (!IsOpen) throw new AppException("veteran_request_closed", "Запит завершено.", 409);
    }

    public void Bump() => Version++;

    public void Edit(string topic, string cipherTitle)
    {
        EnsureOpen();
        Topic = topic;
        Title = cipherTitle;
    }

    public void SetNextAction(string cipherText, Guid? assigneeUserId, string cipherLabel, DateOnly dueOn)
    {
        EnsureOpen();
        NextActionText = cipherText;
        NextActionAssigneeUserId = assigneeUserId;
        NextActionAssigneeLabel = cipherLabel;
        NextActionDueOn = dueOn;
    }

    public bool ClearNextAction()
    {
        var had = HasNextAction || NextActionText.Length > 0;
        NextActionText = "";
        NextActionAssigneeUserId = null;
        NextActionAssigneeLabel = "";
        NextActionDueOn = null;
        return had;
    }

    /// <summary>
    /// Зміна статусу: переходи за <see cref="VeteranRules.CanMove"/>; <c>done</c> вимагає підсумок; <c>done</c> і <c>cancelled</c> очищають наступну дію.
    /// Повертає true, якщо наступну дію очищено.
    /// </summary>
    public bool ChangeStatus(string to, string? outcome, DateOnly today)
    {
        EnsureOpen();
        if (!VeteranRules.CanMove(Status, to))
            throw new AppException("validation", "Такий перехід статусу запиту неможливий.", 422);
        var result = VeteranRules.OutcomeFor(to, outcome);
        Status = to;
        Outcome = result;
        if (VeteranRules.IsOpen(to)) return false;
        ClosedOn = today;
        return ClearNextAction();
    }

    /// <summary>Передача картки: дії виконавця-попередника переходять до нового координатора.</summary>
    public bool ReassignAssignee(Guid from, Guid to)
    {
        if (!IsOpen || NextActionAssigneeUserId != from) return false;
        NextActionAssigneeUserId = to;
        return true;
    }
}

/// <summary>Незмінна історія справи; <c>Data</c> — шифр JSON (було/стало кодів і дат, текст нотатки), контекст <c>veterans.case_event:{id}:data</c>.</summary>
public sealed class CaseEvent : Entity
{
    [Sensitive] public Guid CaseId { get; private set; }
    [Sensitive] public Guid? RequestId { get; private set; }
    [Sensitive] public DateTimeOffset At { get; private set; }

    /// <summary>Null — система (джоба).</summary>
    [Sensitive] public Guid? ActorUserId { get; private set; }

    [Sensitive] public string Kind { get; private set; } = "";
    [Sensitive] public string Data { get; private set; } = "";
    [Sensitive] public string? CreatedWithKey { get; private set; }

    private CaseEvent() { }

    public static CaseEvent Create(Guid id, Guid caseId, Guid? requestId, DateTimeOffset at, Guid? actor, string kind, string cipherData, string? createdWithKey = null) =>
        new() { Id = id, CaseId = caseId, RequestId = requestId, At = at, ActorUserId = actor, Kind = kind, Data = cipherData, CreatedWithKey = createdWithKey };
}

/// <summary>Крок нагадування: унікальний <c>(subject_key, kind, due_on)</c> — «уже надіслано».</summary>
public sealed class ReminderStep : Entity
{
    [Sensitive] public string SubjectKey { get; private set; } = "";
    [Sensitive] public string Kind { get; private set; } = "";
    [Sensitive] public DateOnly DueOn { get; private set; }
    [Sensitive] public Guid RecipientUserId { get; private set; }
    [Sensitive] public DateTimeOffset At { get; private set; }

    private ReminderStep() { }

    public ReminderStep(string subjectKey, string kind, DateOnly dueOn, Guid recipientUserId, DateTimeOffset at)
    {
        SubjectKey = subjectKey;
        Kind = kind;
        DueOn = dueOn;
        RecipientUserId = recipientUserId;
        At = at;
    }
}

/// <summary>
/// Підказка з військового обліку (ADR-0020): особа, вид, зміна статусу служби й дата — більше нічого (ні ТЦК, ні бронювання, ні реквізитів). Картку не створює:
/// координатор приймає підказку за згодою людини або відхиляє. Усі поля, крім id і службових міток, <c>[Sensitive]</c>: навіть пара «особа + зміна» не виходить у
/// <c>audit.change_log</c>.
/// </summary>
public sealed class MilitarySuggestion : Entity
{
    /// <summary>Id зміни в журналі HR Admin: унікальний, повторний запуск джоби не дублює підказку.</summary>
    [Sensitive] public Guid FeedChangeId { get; private set; }

    [Sensitive] public Guid PersonId { get; private set; }
    [Sensitive] public string Kind { get; private set; } = SuggestionKinds.OfferSupport;
    [Sensitive] public string Change { get; private set; } = SuggestionChanges.Demobilized;
    [Sensitive] public DateOnly ChangedOn { get; private set; }

    /// <summary>Знімок основного місця роботи з Org на момент підказки: область.</summary>
    [Sensitive] public Guid? DepartmentId { get; private set; }

    /// <summary>Активна картка особи (<c>update_category</c>) або картка, створена прийняттям підказки.</summary>
    [Sensitive] public Guid? CaseId { get; private set; }

    [Sensitive] public string Status { get; private set; } = SuggestionStatuses.Open;
    [Sensitive] public string? DismissReason { get; private set; }

    /// <summary>Хто вирішив; null — система (стару відкриту підказку особи замінила нова).</summary>
    [Sensitive] public Guid? HandledBy { get; private set; }

    [Sensitive] public DateTimeOffset? HandledAt { get; private set; }

    private MilitarySuggestion() { }

    public static MilitarySuggestion Create(Guid feedChangeId, Guid personId, string kind, string change, DateOnly changedOn, Guid? departmentId, Guid? caseId) =>
        new() { FeedChangeId = feedChangeId, PersonId = personId, Kind = kind, Change = change, ChangedOn = changedOn, DepartmentId = departmentId, CaseId = caseId };

    public bool IsOpen => Status == SuggestionStatuses.Open;

    public void EnsureOpen()
    {
        if (!IsOpen) throw new AppException("veteran_suggestion_handled", "Підказку вже оброблено.", 409);
    }

    public void Accept(Guid caseId, Guid by, DateTimeOffset at)
    {
        EnsureOpen();
        Status = SuggestionStatuses.Accepted;
        CaseId = caseId;
        HandledBy = by;
        HandledAt = at;
    }

    public void Dismiss(string reason, Guid? by, DateTimeOffset at)
    {
        EnsureOpen();
        Status = SuggestionStatuses.Dismissed;
        DismissReason = reason;
        HandledBy = by;
        HandledAt = at;
    }
}

/// <summary>Курсор стрічки HR Admin (<c>key = 'military'</c>): зберігається в тій самій транзакції, що й підказки сторінки.</summary>
public sealed class FeedState : Entity
{
    public const string MilitaryKey = "military";

    [Sensitive] public string Key { get; private set; } = MilitaryKey;

    /// <summary>Непрозорий курсор <c>IMilitaryServiceFeed</c>.</summary>
    [Sensitive] public string Cursor { get; private set; } = "";

    private FeedState() { }

    public FeedState(string key, string cursor)
    {
        Key = key;
        Cursor = cursor;
    }

    public void MoveTo(string cursor) => Cursor = cursor;
}
