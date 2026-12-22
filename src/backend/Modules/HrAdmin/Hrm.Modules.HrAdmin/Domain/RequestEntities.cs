using System.Text.Json;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.HrAdmin.Domain;

public static class RequestVisibility
{
    /// <summary>Бачать керівник і HRBP області (<c>hradmin.request.read</c>), а також ті, хто вирішує чи виконує.</summary>
    public const string Scope = "scope";

    /// <summary>Лише ініціатор, ті, хто вирішує (<c>decide_permission</c>), і ті, хто виконує (<c>handle</c>); перегляд пишеться в журнал доступу.</summary>
    public const string Restricted = "restricted";
}

public static class RequestFulfilment
{
    public const string Manual = "manual";

    /// <summary>Погодження дає справу звільнення в Onboarding: запит одразу стає виконаним.</summary>
    public const string Offboarding = "offboarding";

    /// <summary>Погодження дає запис у Development (навчання): адміністратор навчання призначає курс, і запит стає виконаним.</summary>
    public const string Development = "development";
}

/// <summary>
/// Хто виконує погоджений запит (<see cref="HrRequest.Handover"/>): <c>development</c> — адміністратор навчання; <c>hr_event</c> — кадрова подія
/// (переведення, зміна окладу, TDD «hr-events-orders»). Це не вид виконання в типі запиту: передача залежить від тоглів у момент рішення.
/// </summary>
public static class RequestHandovers
{
    public const string Development = RequestFulfilment.Development;
    public const string HrEvent = "hr_event";
}

public static class RequestAwaiting
{
    public const string None = "none";
    public const string Initiator = "initiator";
    public const string Handler = "handler";
}

/// <summary>
/// Крок C&amp;B (БВ-2): переведення з новим окладом погоджується лише після перевірки окладу C&amp;B. null у запиті — перевірка не потрібна.
/// </summary>
public static class PayReviewStates
{
    public const string Pending = "pending";
    public const string Confirmed = "confirmed";

    /// <summary>C&amp;B не погодився з окладом: погодити запит не можна, поки він не змінить рішення; відхилити можна.</summary>
    public const string Declined = "declined";
}

public static class CommentKinds
{
    public const string Question = "question";
    public const string Answer = "answer";
    public const string Note = "note";

    public static readonly IReadOnlyList<string> All = [Question, Answer, Note];
}

public static class RequestFileKinds
{
    public const string Attachment = "attachment";
    public const string Fulfilment = "fulfilment";
}

public static class RequestEventKinds
{
    public const string Created = "created";
    public const string Updated = "updated";
    public const string Submitted = "submitted";
    public const string ProcessStarted = "process_started";
    public const string Claimed = "claimed";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Done = "done";
    public const string Cancelled = "cancelled";
    public const string Question = "question";
    public const string Answer = "answer";
    public const string Overdue = "overdue";
    public const string Purged = "purged";
    /// <summary>C&amp;B підтвердив новий оклад у запиті на переведення.</summary>
    public const string PayConfirmed = "pay_confirmed";

    /// <summary>C&amp;B не погодився з новим окладом (текст — лише в запиті, шифр).</summary>
    public const string PayDeclined = "pay_declined";

    public const string FileAdded = "file_added";
    public const string FileRemoved = "file_removed";
    public const string EngineChanged = "engine_changed";

    /// <summary>Справа звільнення за запитом є (підтвердив Onboarding через <c>IDismissalCaseLookup</c>).</summary>
    public const string HandedOver = "handed_over";

    /// <summary>Справи ще немає: подію <c>dismissal-approved</c> надіслано повторно.</summary>
    public const string HandoverRetry = "handover_retry";

    /// <summary>Погоджений запит на навчання передано в Development.</summary>
    public const string HandedToDevelopment = "handed_to_development";

    /// <summary>Погоджений запит передано в кадрову подію (дані: id події).</summary>
    public const string HandedToHrEvent = "handed_to_hr_event";

    /// <summary>Адміністратор навчання повернув запит кадровику (або передачу скасовано вимкненим тоглом).</summary>
    public const string HandoverReturned = "handover_returned";

    /// <summary>Передача в розвиток не вдалася (подія не дійшла після всіх повторів або Development не прийняв запит): запит знову в кадровика.</summary>
    public const string HandoverFailed = "handover_failed";
}

/// <summary>Довідник видів запитів (сідиться міграцією, ADR-0006). Маршрут, видимість, SLA й тогл — тут; поля форм — у коді (<see cref="RequestForms"/>).</summary>
public sealed class RequestType
{
    public string Code { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string Description { get; private set; } = "";
    public string Category { get; private set; } = "";
    public string DecidePermission { get; private set; } = "";
    public string Visibility { get; private set; } = RequestVisibility.Scope;

    /// <summary><c>required</c> — працівник обов'язковий; <c>optional</c> — можна лише підрозділ (<c>hr_question</c>).</summary>
    public string Subject { get; private set; } = "required";

    public string Fulfilment { get; private set; } = RequestFulfilment.Manual;
    public string? FeatureKey { get; private set; }
    public int SlaDays { get; private set; }
    public int FormVersion { get; private set; } = 1;
    public int SortOrder { get; private set; }
    public bool Active { get; private set; } = true;

    private RequestType() { }

    public bool IsRestricted => Visibility == RequestVisibility.Restricted;
}

/// <summary>
/// Запит керівника до HR. Зміст форми — зашифрований <see cref="Payload"/> (SDR-0001): суми, коментарі, причини й примітки не потрапляють у
/// журнал змін, логи, події, повідомлення й payload процесу. Шифри тут зберігаються як є; шифрує й розшифровує сервіс застосунку з контекстом
/// <c>hradmin.hr_request:{id}:{поле}</c>.
/// </summary>
public sealed class HrRequest : Entity
{
    /// <summary>Номер з послідовності БД (показ <c>HR-000123</c>).</summary>
    public long Number { get; private set; }

    public string TypeCode { get; private set; } = "";
    public int FormVersion { get; private set; } = 1;
    public string Status { get; private set; } = HrRequestStatuses.Draft;
    public Guid InitiatorUserId { get; private set; }
    public Guid DepartmentId { get; private set; }
    public string DepartmentName { get; private set; } = "";

    public Guid? SubjectPersonId { get; private set; }
    public Guid? SubjectEmploymentId { get; private set; }
    public Guid? SubjectUserId { get; private set; }
    [Sensitive] public string SubjectName { get; private set; } = "";
    public string PositionName { get; private set; } = "";
    public DateOnly? EffectiveDate { get; private set; }

    [Sensitive] public string Payload { get; private set; } = "";

    public Guid? ProcessRunId { get; private set; }
    public string? Engine { get; private set; }
    public Guid? HandlerUserId { get; private set; }
    public string Awaiting { get; private set; } = RequestAwaiting.None;
    public DateTimeOffset? SubmittedAt { get; private set; }
    public DateOnly? DueOn { get; private set; }

    public string? Outcome { get; private set; }
    public Guid? DecidedByUserId { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }
    [Sensitive] public string DecisionComment { get; private set; } = "";

    public DateTimeOffset? DoneAt { get; private set; }
    public Guid? DoneBy { get; private set; }
    [Sensitive] public string DoneNote { get; private set; } = "";

    public DateTimeOffset? CancelledAt { get; private set; }
    public Guid? CancelledBy { get; private set; }
    [Sensitive] public string CancelReason { get; private set; } = "";

    public Guid? CopiedFromId { get; private set; }
    public DateTimeOffset? PurgedAt { get; private set; }

    /// <summary>
    /// Хто виконує погоджений запит (<see cref="RequestHandovers"/>): <c>development</c> — адміністратор навчання (запит не показується кадровику);
    /// <c>hr_event</c> — кадрова подія (закриває запит, коли подія виконана); null — кадровик.
    /// </summary>
    public string? Handover { get; private set; }

    public DateTimeOffset? HandoverAt { get; private set; }

    public int HandoverAttempts { get; private set; }

    /// <summary>Крок C&amp;B (<see cref="PayReviewStates"/>); null — новий оклад не вказано, вид без цього кроку або запит надіслано до його появи.</summary>
    public string? PayReview { get; private set; }

    public Guid? PayReviewBy { get; private set; }
    public DateTimeOffset? PayReviewAt { get; private set; }
    [Sensitive] public string PayReviewComment { get; private set; } = "";

    private HrRequest() { }

    public static HrRequest NewDraft(RequestType type, Guid initiator, Guid departmentId, string departmentName, Guid? copiedFrom = null) =>
        new()
        {
            TypeCode = type.Code, FormVersion = type.FormVersion, InitiatorUserId = initiator, DepartmentId = departmentId, DepartmentName = departmentName,
            CopiedFromId = copiedFrom
        };

    public bool IsDraft => Status == HrRequestStatuses.Draft;
    public bool IsOpen => HrRequestStatuses.Open.Contains(Status);
    public bool IsClosed => HrRequestStatuses.Closed.Contains(Status);

    /// <summary>Коли запит закрито (для ретенції): рішення «відхилено», «виконано» чи «скасовано».</summary>
    public DateTimeOffset? ClosedAt => Status switch
    {
        HrRequestStatuses.Done => DoneAt,
        HrRequestStatuses.Rejected => DecidedAt,
        HrRequestStatuses.Cancelled => CancelledAt,
        _ => null
    };

    public void EnsureDraft()
    {
        if (!IsDraft) throw new AppException("not_a_draft", "Змінювати можна лише чернетку.", 409);
    }

    /// <summary>Чернетка: форма й суб'єкт (шифри вже створено з контекстом id запиту).</summary>
    public void SetContent(string cipherPayload, Guid departmentId, string departmentName, Guid? personId, Guid? employmentId, string cipherSubjectName,
        string positionName, DateOnly? effectiveDate)
    {
        EnsureDraft();
        Payload = cipherPayload;
        DepartmentId = departmentId;
        DepartmentName = departmentName;
        SubjectPersonId = personId;
        SubjectEmploymentId = employmentId;
        SubjectName = cipherSubjectName;
        PositionName = positionName;
        EffectiveDate = effectiveDate;
    }

    /// <summary>Надсилання: знімки суб'єкта й строк. Далі — запуск процесу (<see cref="ProcessStarted"/>).</summary>
    public void Submit(DateTimeOffset now, DateOnly dueOn, Guid? subjectUserId)
    {
        Transition(HrRequestStatuses.Submitted);
        SubmittedAt = now;
        DueOn = dueOn;
        SubjectUserId = subjectUserId;
    }

    /// <summary>Під час надсилання: запит чекає на перевірку нового окладу C&amp;B.</summary>
    public void RequirePayReview() => PayReview = PayReviewStates.Pending;

    /// <summary>Рішення C&amp;B щодо нового окладу; поки запит на погодженні, його можна змінити.</summary>
    public void ReviewPay(bool confirm, Guid by, DateTimeOffset now, string cipherComment)
    {
        if (Status != HrRequestStatuses.InApproval) throw new AppException("invalid_status", "Оклад перевіряють лише в запиті на погодженні.", 409);
        if (PayReview is null) throw new AppException("pay_review_not_needed", "У цьому запиті перевірка окладу не потрібна.", 409);
        PayReview = confirm ? PayReviewStates.Confirmed : PayReviewStates.Declined;
        PayReviewBy = by;
        PayReviewAt = now;
        PayReviewComment = cipherComment;
    }

    /// <summary>Чому запит ще не можна погодити (крок C&amp;B); null — перешкод немає. Відхилити можна завжди.</summary>
    public AppException? ApprovalProblem(Guid decider) => PayReview switch
    {
        PayReviewStates.Pending => new AppException("pay_review_required", "Спершу новий оклад має підтвердити C&B.", 409),
        PayReviewStates.Declined => new AppException("pay_review_declined", "C&B не погодив новий оклад. Відхиліть запит або домовтеся з C&B про інше рішення.", 409),
        PayReviewStates.Confirmed when PayReviewBy == decider =>
            new AppException("pay_review_same_person", "Оклад підтвердили ви. Погодити запит має інша людина.", 409),
        _ => null
    };

    public void ProcessStarted(Guid runId, string engine, string typeCode, string decidePermission)
    {
        ProcessRunId = runId;
        Engine = engine;
        if (Status == HrRequestStatuses.Submitted) Transition(HrRequestStatuses.InApproval);
        Raise(new HrRequestSubmitted(Id, typeCode, DepartmentId, decidePermission, engine));
    }

    public void SetEngine(string engine) => Engine = engine;

    /// <summary>Запуск, створений для запиту, який паралельно скасували: прив'язка, щоб sync довів скасування запуску. Лише якщо запуску ще немає.</summary>
    public bool LinkRun(Guid runId, string engine)
    {
        if (ProcessRunId is not null) return false;
        ProcessRunId = runId;
        Engine ??= engine;
        return true;
    }

    /// <summary>Виконавець у запуску ручного рушія інший (взяття збереглося лише в Processes): звірка без події «узято».</summary>
    public bool SyncHandler(Guid assignee)
    {
        if (HandlerUserId == assignee || Status is not (HrRequestStatuses.InApproval or HrRequestStatuses.Submitted)) return false;
        HandlerUserId = assignee;
        return true;
    }

    /// <summary>Погоджене звільнення ще не стало справою (подія загубилася чи процес звільнення був вимкнений): повторна передача в Onboarding.</summary>
    public void RaiseDismissalHandover()
    {
        if (Status != HrRequestStatuses.Done || Outcome != HrRequestOutcomes.Approved || PurgedAt is not null) return;
        Raise(new HrDismissalApproved(Id, SubjectEmploymentId ?? Guid.Empty, DepartmentId,
            EffectiveDate ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DecidedAt ?? DoneAt ?? CreatedAt, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime), InitiatorUserId));
    }

    public void Claim(Guid user)
    {
        if (Status is not (HrRequestStatuses.InApproval or HrRequestStatuses.Approved))
            throw new AppException("invalid_status", "Узяти в роботу можна запит на погодженні чи погоджений до виконання.", 409);
        HandlerUserId = user;
        Raise(new HrRequestClaimed(Id, user));
    }

    /// <summary>
    /// Результат процесу (рішення ручного рушія чи подія BPMS). Ідемпотентно: повертає false, якщо результат уже застосовано.
    /// Для виду з <c>fulfilment = offboarding</c> погоджений запит одразу стає виконаним (передано у справу звільнення).
    /// </summary>
    public bool ApplyOutcome(
        string outcome, Guid? decidedBy, DateTimeOffset decidedAt, string cipherComment, bool dismissal, string cipherAutoNote, Guid? runId, bool toDevelopment = false,
        bool toHrEvent = false)
    {
        if (Status is not (HrRequestStatuses.Submitted or HrRequestStatuses.InApproval)) return false;
        var approved = outcome == HrRequestOutcomes.Approved;
        Transition(approved ? HrRequestStatuses.Approved : HrRequestStatuses.Rejected);
        ProcessRunId ??= runId;
        Outcome = outcome;
        DecidedByUserId = decidedBy;
        DecidedAt = decidedAt;
        DecisionComment = cipherComment;
        HandlerUserId = null;
        Awaiting = RequestAwaiting.None;
        Raise(new HrRequestDecided(Id, TypeCode, outcome));
        if (approved && dismissal)
        {
            Transition(HrRequestStatuses.Done);
            DoneAt = decidedAt;
            DoneNote = cipherAutoNote;
            Raise(new HrDismissalApproved(Id, SubjectEmploymentId ?? Guid.Empty, DepartmentId, EffectiveDate ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(decidedAt, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime), InitiatorUserId));
        }
        else if (approved && toDevelopment)
        {
            Handover = RequestFulfilment.Development;
            HandoverAt = decidedAt;
            Raise(new HrTrainingApproved(Id, DepartmentId));
        }
        else if (approved && toHrEvent)
        {
            // Подію відкриває викликач у тій самій транзакції (RequestWorkflow.Apply → HrEventOpener); власної події інтеграції тут немає.
            Handover = RequestHandovers.HrEvent;
            HandoverAt = decidedAt;
        }
        return true;
    }

    /// <summary>
    /// Наздоганяння (фаза <c>requests</c> джоби <c>hr-events-sync</c>): погоджений запит без передачі, погоджений до ввімкнення тоглу, передається в кадрову
    /// подію. Повертає false, якщо запит уже не погоджений чи вже переданий.
    /// </summary>
    public bool HandOverToHrEvent(DateTimeOffset now)
    {
        if (Status != HrRequestStatuses.Approved || Handover is not null || PurgedAt is not null) return false;
        Handover = RequestHandovers.HrEvent;
        HandoverAt = now;
        return true;
    }

    /// <summary>
    /// Кадрову подію виконано: запит стає виконаним від імені системи (<c>DoneBy = null</c>, примітки немає), ініціатор отримує звичайне
    /// <c>hr-requests.done</c>. Лише для погодженого запиту, переданого в подію; уже виконаний чи скасований — false без змін.
    /// </summary>
    public bool CompleteByHrEvent(DateTimeOffset now)
    {
        if (Status != HrRequestStatuses.Approved || Handover != RequestHandovers.HrEvent) return false;
        Transition(HrRequestStatuses.Done);
        DoneAt = now;
        DoneBy = null;
        DoneNote = "";
        Awaiting = RequestAwaiting.None;
        Raise(new HrRequestDone(Id));
        return true;
    }

    /// <summary>Подія передачі не дійшла: повтор (HR Admin лічить спроби й паузу).</summary>
    public void RetryTrainingHandover(DateTimeOffset now)
    {
        if (Status != HrRequestStatuses.Approved || Handover != RequestHandovers.Development) return;
        HandoverAttempts++;
        HandoverAt = now;
        Raise(new HrTrainingApproved(Id, DepartmentId));
    }

    /// <summary>Повертає кадровику запит, переданий у розвиток. Повертає false, якщо запит уже закрито чи не передано в розвиток.</summary>
    public bool ReturnHandover()
    {
        if (Status != HrRequestStatuses.Approved || Handover != RequestHandovers.Development) return false;
        Handover = null;
        HandoverAt = null;
        HandoverAttempts = 0;
        return true;
    }

    /// <summary>
    /// Виконано через призначення курсу: ініціатор отримує звичайне <c>hr-requests.done</c>. Лише для запиту, який зараз передано в розвиток: запит, повернутий
    /// кадровику (тогл, збій передачі, «Повернути кадровику»), Development не закриває поверх ручної роботи HR (false, без змін).
    /// </summary>
    public bool CompleteByDevelopment(DateTimeOffset now, Guid by)
    {
        if (Status != HrRequestStatuses.Approved || Handover != RequestHandovers.Development) return false;
        Transition(HrRequestStatuses.Done);
        DoneAt = now;
        DoneBy = by;
        DoneNote = "";
        Awaiting = RequestAwaiting.None;
        Raise(new HrRequestDone(Id));
        return true;
    }

    public void MarkDone(Guid by, DateTimeOffset now, string cipherNote)
    {
        Transition(HrRequestStatuses.Done);
        DoneAt = now;
        DoneBy = by;
        DoneNote = cipherNote;
        Awaiting = RequestAwaiting.None;
        Raise(new HrRequestDone(Id));
    }

    public void Cancel(Guid by, DateTimeOffset now, bool byInitiator, string cipherReason)
    {
        Transition(HrRequestStatuses.Cancelled);
        CancelledAt = now;
        CancelledBy = by;
        CancelReason = cipherReason;
        Awaiting = RequestAwaiting.None;
        Raise(new HrRequestCancelled(Id, byInitiator));
    }

    /// <summary>Питання HR ставить «очікує відповіді ініціатора», відповідь ініціатора — «очікує виконавця». Нотатка позначки не змінює.</summary>
    public void Commented(string kind)
    {
        if (!IsOpen) throw new AppException("invalid_status", "Закритий запит не коментується.", 409);
        if (kind == CommentKinds.Question)
        {
            Awaiting = RequestAwaiting.Initiator;
            Raise(new HrRequestCommentAdded(Id, true));
        }
        else if (kind == CommentKinds.Answer)
        {
            if (Awaiting != RequestAwaiting.Initiator)
                throw new AppException("not_awaiting_answer", "Відповісти можна, коли HR поставив питання.", 409);
            Awaiting = RequestAwaiting.Handler;
            Raise(new HrRequestCommentAdded(Id, false));
        }
    }

    public void RaiseOverdue() => Raise(new HrRequestOverdue(Id, DepartmentId));

    /// <summary>Ретенція: стирає зміст, лишає вид, підрозділ, дати, статуси й історію.</summary>
    public void Purge(DateTimeOffset now)
    {
        if (PurgedAt is not null) return;
        Payload = "";
        SubjectName = "";
        DecisionComment = "";
        DoneNote = "";
        CancelReason = "";
        PayReviewComment = "";
        PurgedAt = now;
        Raise(new HrRequestPurged(Id));
    }

    private void Transition(string to)
    {
        if (!RequestStatusRules.CanMove(Status, to))
            throw new AppException("invalid_status", $"Перехід «{Status}» → «{to}» неможливий.", 409);
        Status = to;
    }
}

/// <summary>Таблиця дозволених переходів статусів запиту (перевіряється юніт-тестами повністю).</summary>
public static class RequestStatusRules
{
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        [HrRequestStatuses.Draft] = [HrRequestStatuses.Submitted],
        // Submitted → Approved/Rejected: результат може прийти раніше, ніж запит записав запуск і став «на погодженні».
        [HrRequestStatuses.Submitted] = [HrRequestStatuses.InApproval, HrRequestStatuses.Approved, HrRequestStatuses.Rejected, HrRequestStatuses.Cancelled],
        [HrRequestStatuses.InApproval] = [HrRequestStatuses.Approved, HrRequestStatuses.Rejected, HrRequestStatuses.Cancelled],
        [HrRequestStatuses.Approved] = [HrRequestStatuses.Done, HrRequestStatuses.Cancelled],
        [HrRequestStatuses.Rejected] = [],
        [HrRequestStatuses.Done] = [],
        [HrRequestStatuses.Cancelled] = []
    };

    public static bool CanMove(string from, string to) => Allowed.TryGetValue(from, out var next) && next.Contains(to);

    public static IReadOnlyList<string> All => Allowed.Keys.ToList();
}

public sealed class HrRequestEvent : Entity
{
    public Guid RequestId { get; private set; }
    public string Kind { get; private set; } = "";
    public string? FromStatus { get; private set; }
    public string? ToStatus { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public DateTimeOffset At { get; private set; }

    /// <summary>Лише коди й id: без сум і текстів.</summary>
    public string DataJson { get; private set; } = "{}";

    private HrRequestEvent() { }

    public HrRequestEvent(Guid requestId, string kind, string? from, string? to, Guid? actor, DateTimeOffset at, object? data = null)
    {
        RequestId = requestId;
        Kind = kind;
        FromStatus = from;
        ToStatus = to;
        ActorUserId = actor;
        At = at;
        DataJson = data is null ? "{}" : JsonSerializer.Serialize(data, JsonSerializerOptions.Web);
    }
}

public sealed class HrRequestComment : Entity
{
    public Guid RequestId { get; private set; }
    public Guid AuthorUserId { get; private set; }
    public string Kind { get; private set; } = CommentKinds.Note;

    /// <summary>Внутрішня нотатка: бачать лише ті, хто вирішує чи виконує (ніколи ініціатор).</summary>
    public bool Internal { get; private set; }

    [Sensitive] public string Body { get; private set; } = "";

    private HrRequestComment() { }

    public HrRequestComment(Guid id, Guid requestId, Guid author, string kind, bool isInternal, string cipherBody)
    {
        Id = id;
        RequestId = requestId;
        AuthorUserId = author;
        Kind = kind;
        Internal = isInternal;
        Body = cipherBody;
    }
}

public sealed class HrRequestFile : Entity
{
    /// <summary>Файл, зазначений у «Виконано», стає файлом виконання (наказ тощо).</summary>
    public void MarkFulfilment() => Kind = RequestFileKinds.Fulfilment;

    public Guid RequestId { get; private set; }
    public Guid FileId { get; private set; }
    public string Kind { get; private set; } = RequestFileKinds.Attachment;
    public Guid AddedBy { get; private set; }
    public DateTimeOffset AddedAt { get; private set; }

    private HrRequestFile() { }

    public HrRequestFile(Guid requestId, Guid fileId, string kind, Guid addedBy, DateTimeOffset addedAt)
    {
        RequestId = requestId;
        FileId = fileId;
        Kind = kind;
        AddedBy = addedBy;
        AddedAt = addedAt;
    }
}
