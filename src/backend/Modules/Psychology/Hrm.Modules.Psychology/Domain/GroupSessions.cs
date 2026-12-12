using Hrm.Platform.Domain;

namespace Hrm.Modules.Psychology.Domain;

/// <summary>
/// Групове заняття служби: сеанс БСТ, тренінг, вебінар, групова зустріч чи лекція (зріз 3, ADR-0026). Відкрито — вид, анонс (назва, опис,
/// мета), час, формат, місце, місткість, лічильники, аудиторія й <c>enterprise_id</c>; посилання на зустріч і підсумок ведучого — шифротекст
/// ключа Psychology (AAD <c>psych.group_session:{id}:{поле}</c>). Учасників тут немає: вони — <see cref="GroupRegistration"/> через клієнта.
/// </summary>
/// <remarks>
/// Лічильники <see cref="SeatsTaken"/> і <see cref="Waitlisted"/> змінюються лише умовним <c>ExecuteUpdate</c> у транзакції разом із реєстрацією
/// (<c>Infrastructure.GroupSeats</c>), ніколи через відстеження: так Postgres серіалізує зміни місць на блокуванні рядка.
/// </remarks>
public sealed class GroupSession : Entity
{
    /// <summary>Код заняття (показ <c>Г-0012</c>, лише психологам): послідовність <c>psych.group_session_code</c>, ставить БД.</summary>
    public long Code { get; private set; }
    public string Kind { get; private set; } = GroupKinds.Training;
    public string Title { get; private set; } = "";
    public string? Description { get; private set; }
    public string? Goal { get; private set; }

    /// <summary>Відповідальний психолог служби.</summary>
    public Guid StaffId { get; private set; }

    /// <summary>Ведучий — психолог служби; або <see cref="HostName"/> — зовнішній ведучий (лише ім'я текстом); обидва null — веде відповідальний.</summary>
    public Guid? HostStaffId { get; private set; }
    [Sensitive] public string? HostName { get; private set; }

    public DateTimeOffset StartsAt { get; private set; }
    public DateTimeOffset EndsAt { get; private set; }
    public string Format { get; private set; } = Formats.InPerson;
    public string? Location { get; private set; }
    [Sensitive] public string? MeetingLinkProtected { get; private set; }

    public int Capacity { get; private set; }
    public int SeatsTaken { get; private set; }
    public int Waitlisted { get; private set; }
    public bool WaitlistEnabled { get; private set; } = true;

    /// <summary>Підприємства цільової аудиторії; порожньо — усі працівники.</summary>
    public List<Guid> AudienceEnterpriseIds { get; private set; } = [];
    public bool InviteOnly { get; private set; }

    /// <summary>Підприємство проведення (відкрито, для звітів зрізу 4).</summary>
    public Guid? EnterpriseId { get; private set; }
    public bool FeedbackEnabled { get; private set; }

    public string Status { get; private set; } = GroupSessionStatuses.Draft;
    public DateTimeOffset? PublishedAt { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public DateTimeOffset? HeldAt { get; private set; }

    /// <summary>Учасники без реєстрації (заповнює завершення, PR 2).</summary>
    public int ExtraParticipants { get; private set; }
    [Sensitive] public string? SummaryProtected { get; private set; }

    private GroupSession() { }

    public GroupSession(string kind, Guid staffId, int capacity)
    {
        Kind = kind;
        StaffId = staffId;
        Capacity = capacity;
        FeedbackEnabled = GroupRules.DefaultFeedback(kind);
    }

    public bool IsEditable => Status is GroupSessionStatuses.Draft or GroupSessionStatuses.Published;

    /// <summary>Змінювати заняття можна лише в чернетці чи опублікованим (409 <c>session_cancelled</c> / <c>session_held</c>).</summary>
    public void EnsureEditable() => EnsureEditable(Status);

    /// <summary>Те саме для стану, прочитаного окремо (заняття скасували чи завершили між читанням і умовним оновленням лічильника).</summary>
    public static void EnsureEditable(string status)
    {
        if (status == GroupSessionStatuses.Cancelled)
            throw new AppException("session_cancelled", "Заняття скасовано: змінювати його не можна.", StatusCodes.Status409Conflict);
        if (status == GroupSessionStatuses.Held)
            throw new AppException("session_held", "Заняття вже відбулося: змінювати його не можна.", StatusCodes.Status409Conflict);
    }

    public void SetKind(string kind)
    {
        if (kind == Kind) return;
        if (Status != GroupSessionStatuses.Draft)
            throw new AppException("kind_locked", "Вид заняття змінюється лише в чернетці.", StatusCodes.Status409Conflict);
        Kind = kind;
    }

    public void SetAnnouncement(string title, string? description, string? goal)
    {
        Title = title;
        Description = description;
        Goal = goal;
    }

    public void SetHost(Guid? hostStaffId, string? hostName)
    {
        if (hostStaffId is not null && hostName is not null) throw new InvalidOperationException("Ведучий — або психолог служби, або зовнішній.");
        HostStaffId = hostStaffId;
        HostName = hostName;
    }

    public void SetTimeAndPlace(DateTimeOffset startsAt, DateTimeOffset endsAt, string format, string? location)
    {
        StartsAt = startsAt;
        EndsAt = endsAt;
        Format = format;
        Location = location;
    }

    public void SetMeetingLink(string? protectedLink) => MeetingLinkProtected = protectedLink;

    public void SetCapacity(int capacity)
    {
        GroupRules.EnsureCapacity(capacity, Status, SeatsTaken);
        Capacity = capacity;
    }

    public void SetOptions(bool waitlistEnabled, IEnumerable<Guid> audience, bool inviteOnly, Guid? enterpriseId, bool feedbackEnabled)
    {
        WaitlistEnabled = waitlistEnabled;
        AudienceEnterpriseIds = audience.Distinct().ToList();
        InviteOnly = inviteOnly;
        EnterpriseId = enterpriseId;
        FeedbackEnabled = feedbackEnabled;
    }

    /// <summary>Опублікувати можна лише чернетку (409 <c>session_not_draft</c>).</summary>
    public void Publish(DateTimeOffset now)
    {
        EnsureEditable();
        if (Status != GroupSessionStatuses.Draft)
            throw new AppException("session_not_draft", "Заняття вже опубліковано.", StatusCodes.Status409Conflict);
        if (StartsAt <= now) throw new AppException("validation", "Опублікувати можна лише заняття, що ще не почалося.");
        Status = GroupSessionStatuses.Published;
        PublishedAt = now;
    }

    /// <summary>
    /// Скасування чернетки чи опублікованого заняття до його кінця. Реєстрації переводить викликач (<see cref="GroupRegistration.SessionCancelled"/>),
    /// лічильники обнуляє <c>GroupSeats</c> у тій самій транзакції.
    /// </summary>
    public void Cancel(DateTimeOffset now)
    {
        EnsureEditable();
        if (EndsAt <= now) throw new AppException("too_late_to_change", "Заняття вже закінчилося: скасувати його не можна.");
        Status = GroupSessionStatuses.Cancelled;
        CancelledAt = now;
        Raise(new GroupSessionCancelled(Id));
    }

    /// <summary>Подія перенесення для учасників і листа очікування (обробник — PR 4).</summary>
    public void RaiseRescheduled() => Raise(new GroupSessionRescheduled(Id, StartsAt));

    /// <summary>Видалити можна лише чернетку (409 <c>session_not_draft</c>); активні реєстрації перевіряє викликач.</summary>
    public void EnsureDeletable()
    {
        if (Status != GroupSessionStatuses.Draft)
            throw new AppException("session_not_draft", "Видалити можна лише чернетку; опубліковане заняття скасовують.", StatusCodes.Status409Conflict);
    }

    /// <summary>Змінює заняття відповідальний, ведучий-психолог служби і головний.</summary>
    public bool CanEdit(Staff staff) => staff.IsLead || StaffId == staff.Id || HostStaffId == staff.Id;
}

/// <summary>
/// Учасник групового заняття: зв'язок з людиною — лише через <see cref="Client"/> (HMAC, шифровані ім'я й ідентичність). Відкрито — статус,
/// джерело, моменти переходів.
/// </summary>
public sealed class GroupRegistration : Entity
{
    public Guid SessionId { get; private set; }
    public Guid ClientId { get; private set; }
    public string Status { get; private set; } = GroupRegistrationStatuses.Registered;

    /// <summary>Порядок листа очікування (послідовність <c>psych.group_waitlist_seq</c>, PR 4); працівнику не віддається.</summary>
    public long? WaitlistSeq { get; private set; }
    public string Source { get; private set; } = GroupRegistrationSources.Staff;
    public DateTimeOffset? PromotedAt { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public DateTimeOffset? RemindedDayAt { get; private set; }
    public DateTimeOffset? Reminded2hAt { get; private set; }

    private GroupRegistration() { }

    /// <summary>Учасник, якого додав психолог (місце вже взято умовним оновленням лічильника в цій транзакції).</summary>
    public static GroupRegistration ByStaff(Guid sessionId, Guid clientId)
    {
        var registration = new GroupRegistration
        {
            SessionId = sessionId, ClientId = clientId, Status = GroupRegistrationStatuses.Registered, Source = GroupRegistrationSources.Staff
        };
        registration.Raise(new GroupRegistered(registration.Id));
        return registration;
    }

    public bool IsActive => Status is GroupRegistrationStatuses.Registered or GroupRegistrationStatuses.Waitlisted;

    /// <summary>Скасування психологом; повертає попередній статус (місце чи лист очікування звільняє викликач).</summary>
    public string CancelByStaff(DateTimeOffset now)
    {
        if (!IsActive) throw new AppException("registration_not_active", "Реєстрація вже не активна.", StatusCodes.Status409Conflict);
        var previous = Status;
        Status = GroupRegistrationStatuses.CancelledByStaff;
        CancelledAt = now;
        Raise(new GroupRegistrationCancelled(Id, "staff"));
        return previous;
    }

    /// <summary>Заняття скасовано: повідомлення розгортає обробник події заняття, окремої події на реєстрацію немає.</summary>
    public void SessionCancelled(DateTimeOffset now)
    {
        if (!IsActive) return;
        Status = GroupRegistrationStatuses.SessionCancelled;
        CancelledAt = now;
    }

    /// <summary>Перенесення заняття: нагадування надсилаються наново відносно нового часу.</summary>
    public void ResetReminders()
    {
        RemindedDayAt = null;
        Reminded2hAt = null;
    }
}
