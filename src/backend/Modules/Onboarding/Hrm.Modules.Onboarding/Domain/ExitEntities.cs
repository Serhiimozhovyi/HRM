using System.Text.Json;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Onboarding.Domain;

public static class ExitSources
{
    public const string Manual = "manual";
    public const string Probation = "probation";

    /// <summary>Справа створена погодженим запитом керівника на звільнення (HR Admin, <c>hr-requests.dismissal-approved</c>).</summary>
    public const string HrAdmin = "hradmin";

    public static readonly IReadOnlyList<string> All = [Manual, Probation, HrAdmin];
}

/// <summary>Чому обліковий запис HRM не вимкнено автоматично: кадровик отримує вхідну дію «вимкніть доступ вручну».</summary>
public static class ExitAccountIssues
{
    /// <summary>Обліковий запис, вказаний у справі, в Access не знайдено.</summary>
    public const string UserNotFound = "user_not_found";
}

public static class ExitRehire
{
    public const string Yes = "yes";
    public const string No = "no";

    public static readonly IReadOnlyList<string> All = [Yes, No];
}

public static class ExitInterviewModes
{
    public const string SelfFilled = "self";
    public const string Conversation = "conversation";
    public const string Paper = "paper";

    public static readonly IReadOnlyList<string> All = [SelfFilled, Conversation, Paper];
}

public static class ExitFormCodes
{
    public const string Leaver = "exit-leaver";
    public const string Manager = "exit-manager";

    public static readonly IReadOnlyList<string> All = [Leaver, Manager];
}

/// <summary>Довідник підстав звільнення (статті КЗпП України); вибір необов'язковий («припущення — підтвердити», Q-66).</summary>
public static class ExitLegalBases
{
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>
    {
        ["kzpp-36-1"] = "ст. 36 п. 1 КЗпП — угода сторін",
        ["kzpp-36-2"] = "ст. 36 п. 2 КЗпП — закінчення строку трудового договору",
        ["kzpp-38"] = "ст. 38 КЗпП — розірвання договору з ініціативи працівника",
        ["kzpp-39"] = "ст. 39 КЗпП — розірвання строкового договору за вимогою працівника",
        ["kzpp-40-1"] = "ст. 40 п. 1 КЗпП — скорочення чисельності чи штату",
        ["kzpp-40-3"] = "ст. 40 п. 3 КЗпП — систематичне невиконання обов'язків",
        ["kzpp-41"] = "ст. 41 КЗпП — додаткові підстави для окремих категорій",
        ["kzpp-28"] = "ст. 28 КЗпП — невідповідність за результатами випробування"
    };
}

/// <summary>Довідник причин звільнення (міграцією, «припущення — підтвердити», Q-67). Причин «здоров'я», «сім'я», «мобілізація» немає навмисно.</summary>
public sealed class ReasonDefinition : Entity
{
    public string Code { get; private set; } = "";
    public string Category { get; private set; } = ExitReasonCategories.Other;
    public string Title { get; private set; } = "";
    public bool Active { get; private set; } = true;
    public int SortOrder { get; private set; }

    private ReasonDefinition() { }
}

/// <summary>
/// Справа звільнення (БВ-12): другий вид справи модуля. Статуси <c>in_progress</c> → <c>separated</c> → <c>closed</c> і <c>cancelled</c>.
/// Причина, рекомендація й коментарі — чутливі: не йдуть у журнал змін, події й повідомлення.
/// </summary>
public sealed class ExitCase : Entity, ITaskCase
{
    public string Source { get; private set; } = ExitSources.Manual;
    public Guid? OnboardingCaseId { get; private set; }

    /// <summary>Запит керівника до HR, з якого створено справу (<c>source = hradmin</c>); один запит — одна справа.</summary>
    public Guid? RequestId { get; private set; }

    /// <summary>Запит на звільнення, погоджений, коли справа вже була: кадровик бачить «справа звільнення вже є» до оформлення наказу.</summary>
    public Guid? LinkedRequestId { get; private set; }
    public string? LinkedRequestNumber { get; private set; }

    public Guid? PersonId { get; private set; }
    public Guid? EmploymentId { get; private set; }
    [Sensitive] public string LeaverName { get; private set; } = "";
    public Guid? LeaverUserId { get; private set; }

    public Guid DepartmentId { get; private set; }
    public string DepartmentName { get; private set; } = "";
    public Guid? PositionId { get; private set; }
    public string PositionName { get; private set; } = "";
    public Guid? ManagerUserId { get; private set; }
    public Guid TemplateId { get; private set; }

    public DateOnly LastDay { get; private set; }
    public DateOnly? NoticeDate { get; private set; }

    /// <summary>Категорію бачать усі, хто бачить справу; код і коментар — лише з <c>offboarding.reason.read</c>.</summary>
    public string? ReasonCategory { get; private set; }
    [Sensitive] public string? ReasonCode { get; private set; }
    [Sensitive] public string? LegalBasis { get; private set; }
    [Sensitive] public string? ReasonComment { get; private set; }

    [Sensitive] public string? Rehire { get; private set; }
    [Sensitive] public string? RehireComment { get; private set; }
    public Guid? RehireBy { get; private set; }
    public DateTimeOffset? RehireAt { get; private set; }

    public Guid? ManagerConfirmedBy { get; private set; }
    public DateTimeOffset? ManagerConfirmedAt { get; private set; }
    public Guid? OrderAckBy { get; private set; }
    public DateTimeOffset? OrderAckAt { get; private set; }
    public Guid? SettlementAckBy { get; private set; }
    public DateTimeOffset? SettlementAckAt { get; private set; }

    /// <summary>Дата виплати й номер відомості зі слів кадровика (без сум): підтвердження ручне, зв'язку з 1С немає.</summary>
    public DateOnly? SettledOn { get; private set; }
    public string? SettlementRef { get; private set; }

    /// <summary>«Документи передано в особову справу» (БВ-10): хто, коли й реквізит (номер справи чи опису).</summary>
    public Guid? ArchiveAckBy { get; private set; }
    public DateTimeOffset? ArchiveAckAt { get; private set; }
    public string? ArchiveRef { get; private set; }

    public string Status { get; private set; } = ExitStatuses.InProgress;

    /// <summary>Коли вимкнено обліковий запис HRM; <see cref="AccountDeactivatedByCase"/> — вимкнула саме ця справа (лише тоді її можна ввімкнути назад).</summary>
    public DateTimeOffset? AccountDeactivatedAt { get; private set; }
    public bool AccountDeactivatedByCase { get; private set; }

    /// <summary>Автоматичне вимкнення неможливе (<see cref="ExitAccountIssues"/>); скидається, коли кадровик вказує інший обліковий запис.</summary>
    public string? AccountIssue { get; private set; }

    /// <summary>Знімок <c>org.employment.end_date</c> для звірки; HRM в Org не пише (ADR-0008).</summary>
    public DateOnly? OrgEndDate { get; private set; }

    /// <summary>
    /// Кадрова подія звільнення (HR Admin), що веде наказ і звірку дати з Org для цієї справи: ставить обробник <c>hr-events.opened</c>, знімає
    /// <c>hr-events.closed</c> зі статусом <c>cancelled</c>. Поки посилання є (і ввімкнено тогли подій), вхідні «Оформити наказ…» і «Дата звільнення в Org
    /// розходиться…» веде подія.
    /// </summary>
    public Guid? HrEventId { get; private set; }

    /// <summary>
    /// Коли подія <see cref="HrEventId"/> завершилась (<c>hr-events.closed</c> зі статусом <c>done</c>): посилання для картки лишається, але вхідні справи
    /// подія більше не приглушує (ревʼю PR 4: приглушення — лише поки подія жива).
    /// </summary>
    public DateTimeOffset? HrEventDoneAt { get; private set; }

    /// <summary>Подія справи жива: «Оформити наказ…» і «Дата в Org розходиться…» веде вона (за ввімкнених тоглів).</summary>
    public bool HrEventLive => HrEventId is not null && HrEventDoneAt is null;

    /// <summary>
    /// Подія, з якої прийшов «наказ оформлено» (<c>hr-events.order-registered</c>). Без <see cref="OrderAckAt"/> — наказ зареєстровано, але в справі немає
    /// категорії звільнення: позначка ставиться, щойно кадровик її вкаже.
    /// </summary>
    public Guid? OrderAckHrEventId { get; private set; }

    /// <summary>За яким останнім днем уже надіслано «завтра останній день» (змінили день — нагадування знову).</summary>
    public DateOnly? LastDayRemindedFor { get; private set; }

    /// <summary>Коли востаннє надіслано ручне нагадування виконавцям (ліміт частоти на справу).</summary>
    public DateTimeOffset? LastRemindedAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }
    [Sensitive] public string? CancelReason { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public DateTimeOffset? PurgedAt { get; private set; }

    private ExitCase() { }

    public static ExitCase Create(
        string source, Guid? onboardingCaseId, Guid? personId, Guid? employmentId, string leaverName, Guid? leaverUserId,
        Guid departmentId, string departmentName, Guid? positionId, string positionName, Guid? managerUserId, Guid templateId,
        DateOnly lastDay, DateOnly? noticeDate, string? reasonCategory)
    {
        var c = new ExitCase
        {
            Source = source, OnboardingCaseId = onboardingCaseId, PersonId = personId, EmploymentId = employmentId,
            LeaverName = leaverName.Trim(), LeaverUserId = leaverUserId, DepartmentId = departmentId, DepartmentName = departmentName,
            PositionId = positionId, PositionName = positionName, ManagerUserId = managerUserId, TemplateId = templateId, LastDay = lastDay,
            NoticeDate = noticeDate, ReasonCategory = reasonCategory
        };
        c.Raise(new OffboardingCaseCreated(c.Id, c.DepartmentId, c.LastDay));
        return c;
    }

    public bool IsActive => ExitStatuses.Active.Contains(Status);

    public void FromRequest(Guid requestId) => RequestId = requestId;

    public void LinkRequest(Guid requestId, string number)
    {
        LinkedRequestId = requestId;
        LinkedRequestNumber = number;
    }

    DateOnly? ITaskCase.AnchorDate => LastDay;

    public Guid? ResolveAssignee(string assigneeKind) => assigneeKind switch
    {
        AssigneeKinds.Manager => ManagerUserId,
        AssigneeKinds.Leaver => LeaverUserId,
        _ => null
    };

    public void EnsureActive()
    {
        if (!IsActive) throw new AppException("case_closed", "Справу закрито: зміни неможливі.", 409);
    }

    /// <summary>Повертає true, якщо змінився останній день (потрібен перерахунок строків).</summary>
    public bool SetLastDay(DateOnly day)
    {
        if (day == LastDay) return false;
        LastDay = day;
        LastDayRemindedFor = null;
        return true;
    }

    public void SetNoticeDate(DateOnly? date) => NoticeDate = date;
    public void SetManager(Guid? userId) => ManagerUserId = userId;
    /// <summary>Інший обліковий запис працівника: попередня проблема вимкнення вже не стосується справи.</summary>
    public void SetLeaverUser(Guid? userId)
    {
        if (userId == LeaverUserId) return;
        LeaverUserId = userId;
        AccountIssue = null;
    }
    public void SetTemplate(Guid templateId) => TemplateId = templateId;

    public void SetReason(string category, string? code, string? legalBasis, string? comment)
    {
        EnsureActive();
        ReasonCategory = category;
        ReasonCode = string.IsNullOrWhiteSpace(code) ? null : code.Trim();
        LegalBasis = string.IsNullOrWhiteSpace(legalBasis) ? null : legalBasis.Trim();
        ReasonComment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
    }

    /// <summary>Підтвердження керівника (крок 2) і рекомендація щодо повторного найму. Змінити можна до «наказ оформлено»; якщо
    /// керівник не встиг, уперше внести можна й після наказу, доки справу не закрито: інакше звільнення лишилося б без відповіді (БВ-9).</summary>
    public void ConfirmByManager(Guid by, string rehire, string? comment, DateTimeOffset now, bool commentRequiredOnNo)
    {
        EnsureActive();
        if (OrderAckAt is not null && ManagerConfirmedAt is not null) throw new AppException("exit_order_acked", "Наказ уже оформлено: змінити підтвердження не можна.", 409);
        if (!ExitRehire.All.Contains(rehire)) throw new AppException("validation", "Повторний найм: yes або no.");
        if (rehire == ExitRehire.No && commentRequiredOnNo && string.IsNullOrWhiteSpace(comment))
            throw new AppException("rehire_comment_required", "Для «повторний найм: ні» вкажіть коментар.");
        Rehire = rehire;
        RehireComment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        RehireBy = by;
        RehireAt = now;
        ManagerConfirmedBy = by;
        ManagerConfirmedAt = now;
    }

    public void AckOrder(Guid by, DateTimeOffset now)
    {
        EnsureActive();
        if (string.IsNullOrWhiteSpace(ReasonCategory))
            throw new AppException("reason_required", "Спершу вкажіть категорію звільнення.");
        if (OrderAckAt is not null) throw new AppException("exit_order_acked", "Наказ уже оформлено.", 409);
        OrderAckBy = by;
        OrderAckAt = now;
    }

    /// <summary>
    /// «Наказ оформлено» з кадрової події (<c>hr-events.order-registered</c>): ідемпотентно (позначка вже є — нічого), без виконавця. Закрита справа — нічого
    /// (не 409). Немає категорії звільнення — позначка чекає її (<see cref="OrderAckHrEventId"/> без <see cref="OrderAckAt"/>).
    /// </summary>
    public HrEventAckResult AckOrderFromHrEvent(Guid eventId, DateTimeOffset now)
    {
        if (!IsActive) return HrEventAckResult.CaseClosed;
        if (OrderAckAt is not null) return HrEventAckResult.AlreadyAcked;
        OrderAckHrEventId = eventId;
        if (string.IsNullOrWhiteSpace(ReasonCategory)) return HrEventAckResult.CategoryMissing;
        OrderAckBy = null;
        OrderAckAt = now;
        return HrEventAckResult.Acked;
    }

    /// <summary>Категорію вказано, а наказ з події вже зареєстровано: позначка «наказ оформлено» ставиться зараз (true).</summary>
    public bool ApplyPendingHrEventAck(DateTimeOffset now)
    {
        if (OrderAckHrEventId is null || OrderAckAt is not null || string.IsNullOrWhiteSpace(ReasonCategory) || !IsActive) return false;
        OrderAckBy = null;
        OrderAckAt = now;
        return true;
    }

    /// <summary>Наказ оформлено саме з кадрової події (а не вручну кадровиком).</summary>
    public bool OrderAckedByHrEvent => OrderAckAt is not null && OrderAckBy is null && OrderAckHrEventId is not null;

    public bool LinkHrEvent(Guid eventId)
    {
        if (HrEventId == eventId) return false;
        HrEventId = eventId;
        HrEventDoneAt = null;
        return true;
    }

    public bool UnlinkHrEvent(Guid eventId)
    {
        if (HrEventId != eventId) return false;
        HrEventId = null;
        HrEventDoneAt = null;
        return true;
    }

    /// <summary>Подію справи завершено (<c>done</c>): посилання лишається, приглушення вхідних знімається. Інша подія чи вже позначено — false.</summary>
    public bool MarkHrEventDone(Guid eventId, DateTimeOffset now)
    {
        if (HrEventId != eventId || HrEventDoneAt is not null) return false;
        HrEventDoneAt = now;
        return true;
    }

    public void AckSettlement(Guid by, DateTimeOffset now, DateOnly? settledOn = null, string? reference = null)
    {
        EnsureActive();
        if (SettlementAckAt is not null) throw new AppException("exit_settlement_acked", "Розрахунок уже проведено.", 409);
        SettlementAckBy = by;
        SettlementAckAt = now;
        SettledOn = settledOn;
        SettlementRef = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
    }

    /// <summary>
    /// Документи справи передано в особову справу: після останнього дня (зокрема в уже закритій справі) і лише коли жодного документа не бракує.
    /// Без цієї позначки не закрити лише справу з паперовими оригіналами (Q-326).
    /// </summary>
    public void AckArchive(Guid by, DateTimeOffset now, string? reference, int missingDocuments)
    {
        if (Status is not (ExitStatuses.Separated or ExitStatuses.Closed))
            throw new AppException("exit_not_separated", "Передати документи можна після останнього дня (статус «звільнено»).", 409);
        if (ArchiveAckAt is not null) throw new AppException("exit_archive_acked", "Документи вже передано в особову справу.", 409);
        if (missingDocuments > 0)
            throw new AppException("exit_documents_missing", $"У справі бракує документів: {missingDocuments}. Додайте файл або позначте паперовий оригінал.", 409);
        ArchiveAckBy = by;
        ArchiveAckAt = now;
        ArchiveRef = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
    }

    /// <summary>Наступного дня після останнього: <c>in_progress</c> → <c>separated</c>.</summary>
    public bool Separate(int openTasks)
    {
        if (Status != ExitStatuses.InProgress) return false;
        Status = ExitStatuses.Separated;
        Raise(new OffboardingSeparated(Id, PersonId, DepartmentId, LastDay, openTasks));
        return true;
    }

    /// <summary>Останній день змінили на майбутній (помилка введення): <c>separated</c> → <c>in_progress</c>.</summary>
    public bool Reopen()
    {
        if (Status != ExitStatuses.Separated) return false;
        Status = ExitStatuses.InProgress;
        // Працівник ще працює, тож передачу документів треба буде підтвердити знову.
        ArchiveAckBy = null;
        ArchiveAckAt = null;
        ArchiveRef = null;
        return true;
    }

    public void Close(DateTimeOffset now)
    {
        if (Status != ExitStatuses.Separated)
            throw new AppException("exit_not_separated", "Закрити можна справу після останнього дня (статус «звільнено»).", 409);
        // БВ-12: наказ → розрахунок → обхідний лист. Після закриття позначити розрахунок уже не можна.
        if (OrderAckAt is null) throw new AppException("exit_order_missing", "Спершу позначте, що наказ про звільнення оформлено.", 409);
        if (SettlementAckAt is null) throw new AppException("exit_settlement_missing", "Спершу позначте, що розрахунок проведено.", 409);
        Status = ExitStatuses.Closed;
        ClosedAt = now;
        Raise(new OffboardingCaseClosed(Id, DepartmentId));
    }

    public void Cancel(string reason, DateTimeOffset now)
    {
        if (Status != ExitStatuses.InProgress)
            throw new AppException("exit_not_cancellable", "Скасувати можна лише справу до останнього дня.", 409);
        Status = ExitStatuses.Cancelled;
        CancelReason = reason.Trim();
        CancelledAt = now;
        Raise(new OffboardingCaseCancelled(Id, DepartmentId));
    }

    public void MarkAccountDeactivated(DateTimeOffset now, bool byCase)
    {
        AccountDeactivatedAt = now;
        AccountDeactivatedByCase = byCase;
        AccountIssue = null;
    }

    public void MarkAccountIssue(string issue) => AccountIssue = issue;

    public void ClearAccountDeactivation()
    {
        AccountDeactivatedAt = null;
        AccountDeactivatedByCase = false;
    }

    public void SetOrgEndDate(DateOnly? date) => OrgEndDate = date;

    public void MarkLastDayReminded()
    {
        LastDayRemindedFor = LastDay;
        Raise(new OffboardingLastDayTomorrow(Id, DepartmentId));
    }

    /// <summary>Ручне нагадування виконавцям відкритих пунктів: фіксує час (ліміт частоти) і піднімає подію для Notifications.</summary>
    public void RemindAssignees(DateTimeOffset now, Guid reminderId, IReadOnlyList<OffboardingReminderTarget> targets)
    {
        EnsureActive();
        LastRemindedAt = now;
        Raise(new OffboardingAssigneesReminded(Id, DepartmentId, reminderId, targets));
    }

    public void RaiseInterviewInvited() => Raise(new OffboardingInterviewInvited(Id, DepartmentId));

    /// <summary>Скасовану справу знеособлено: ПІБ, причина, коментарі стираються; факт і дати лишаються.</summary>
    public void Purge(DateTimeOffset now, IReadOnlyList<Guid> taskIds)
    {
        LeaverName = "—";
        LeaverUserId = null;
        ReasonCode = null;
        LegalBasis = null;
        ReasonComment = null;
        Rehire = null;
        RehireComment = null;
        CancelReason = null;
        SettledOn = null;
        SettlementRef = null;
        ArchiveRef = null;
        PurgedAt = now;
        Raise(new OffboardingCasePurged(Id, taskIds));
    }
}

/// <summary>
/// Відповіді анкети звільнення: окремо від відповідей точок адаптації, бо доступ суворіший (лише HRBP підрозділу, кожен перегляд — у
/// журнал доступу). Відмова фіксується як <see cref="Declined"/>; <c>answers</c> і <c>comment</c> стираються ретенцією.
/// </summary>
public sealed class ExitInterview : Entity
{
    public Guid CaseId { get; private set; }
    public string FormCode { get; private set; } = "";
    public int FormVersion { get; private set; }
    public string Respondent { get; private set; } = Respondents.Leaver;
    public Guid? AuthorUserId { get; private set; }
    public Guid? EnteredByUserId { get; private set; }
    public string Mode { get; private set; } = ExitInterviewModes.SelfFilled;
    public bool Declined { get; private set; }
    [Sensitive] public string AnswersJson { get; private set; } = "{}";
    [Sensitive] public string? Comment { get; private set; }
    public DateTimeOffset SubmittedAt { get; private set; }
    public DateTimeOffset? AnswersPurgedAt { get; private set; }

    private ExitInterview() { }

    public ExitInterview(
        Guid caseId, FormTemplate form, Guid? author, Guid? enteredBy, string mode, bool declined, string answersJson, string? comment,
        DateTimeOffset now)
    {
        CaseId = caseId;
        FormCode = form.Code;
        FormVersion = form.Version;
        Respondent = form.Respondent;
        AuthorUserId = author;
        EnteredByUserId = enteredBy;
        Replace(mode, declined, answersJson, comment, now);
    }

    /// <summary>Правка (автором, до кінця останнього дня): новий режим, відмова чи відповіді.</summary>
    public void Replace(string mode, bool declined, string answersJson, string? comment, DateTimeOffset now)
    {
        Mode = mode;
        Declined = declined;
        AnswersJson = declined ? "{}" : answersJson;
        Comment = declined || string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        SubmittedAt = now;
    }

    public void Wipe(DateTimeOffset now)
    {
        AnswersJson = "{}";
        Comment = null;
        AnswersPurgedAt = now;
    }

    public JsonElement Answers()
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(AnswersJson) ? "{}" : AnswersJson);
        return doc.RootElement.Clone();
    }
}

/// <summary>Історія справи звільнення (БВ-10, частково): лише id, коди й дати; без причин, коментарів і відповідей.</summary>
public sealed class ExitCaseEvent : Entity
{
    public Guid CaseId { get; private set; }
    public string Kind { get; private set; } = "";
    public Guid? ActorUserId { get; private set; }
    public DateTimeOffset At { get; private set; }
    public string DataJson { get; private set; } = "{}";

    private ExitCaseEvent() { }

    public ExitCaseEvent(Guid caseId, string kind, Guid? actor, DateTimeOffset at, object? data = null)
    {
        CaseId = caseId;
        Kind = kind;
        ActorUserId = actor;
        At = at;
        DataJson = data is null ? "{}" : JsonSerializer.Serialize(data, JsonSerializerOptions.Web);
    }
}

public enum HrEventAckResult
{
    Acked,
    AlreadyAcked,
    CategoryMissing,
    CaseClosed
}

/// <summary>
/// Стан справи для стрічки кадрових подій (TDD «hr-events-orders», «Статус джерела»): <c>extended</c> — активна, <c>completed</c>/<c>terminated</c> —
/// завершена (наказ лишається потрібним), лише <c>cancelled</c> — скасована.
/// </summary>
public static class HrEventSourceStatusMap
{
    public static string OfOnboarding(string status) => status switch
    {
        CaseStatuses.Preboarding or CaseStatuses.Probation or CaseStatuses.Extended => HrEventSourceStatuses.Active,
        CaseStatuses.Completed or CaseStatuses.Terminated => HrEventSourceStatuses.Finished,
        CaseStatuses.Cancelled => HrEventSourceStatuses.Cancelled,
        _ => HrEventSourceStatuses.Missing
    };

    public static string OfExit(string status) => status switch
    {
        ExitStatuses.InProgress or ExitStatuses.Separated => HrEventSourceStatuses.Active,
        ExitStatuses.Closed => HrEventSourceStatuses.Finished,
        ExitStatuses.Cancelled => HrEventSourceStatuses.Cancelled,
        _ => HrEventSourceStatuses.Missing
    };
}

/// <summary>Правила переходів за календарем Києва (чисті функції, перевіряються юніт-тестами).</summary>
public static class ExitRules
{
    /// <summary>
    /// Момент переходу <c>in_progress</c> → <c>separated</c>: наступна доба після останнього дня о <paramref name="deactivateAt"/> за Києвом.
    /// </summary>
    public static bool SeparationDue(DateOnly lastDay, TimeOnly deactivateAt, DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var due = lastDay.AddDays(1).ToDateTime(deactivateAt);
        return local >= due;
    }

    /// <summary>Чи розбіжна дата звільнення в 1С: дата є й не збігається з останнім днем.</summary>
    public static bool OrgDateDiffers(DateOnly? orgEndDate, DateOnly lastDay) => orgEndDate is { } d && d != lastDay;

    /// <summary>Допустимий останній день: від 90 днів тому до року вперед (помилки введення відсікаються).</summary>
    public static string? ValidateLastDay(DateOnly lastDay, DateOnly today)
    {
        if (lastDay < today.AddDays(-90)) return "Останній робочий день не може бути давнішим за 90 днів.";
        if (lastDay > today.AddDays(365)) return "Останній робочий день не може бути пізніше ніж через рік.";
        return null;
    }
}
