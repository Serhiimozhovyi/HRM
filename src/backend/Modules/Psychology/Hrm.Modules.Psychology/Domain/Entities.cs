using Hrm.Platform.Domain;
using Hrm.Platform.Security;

namespace Hrm.Modules.Psychology.Domain;

/// <summary>Психолог служби. Рядок змінює лише роль hrm_psych: другий замок доступу поруч із дозволом Access (SDR-0001).</summary>
public sealed class Staff : Entity
{
    public Guid UserId { get; private set; }
    public string Kind { get; private set; } = StaffKinds.Psychologist;
    public string DisplayName { get; private set; } = "";
    public List<string> Formats { get; private set; } = [];
    public string? OfficeLocation { get; private set; }
    public string? About { get; private set; }
    public bool Active { get; private set; } = true;
    public Guid? AddedBy { get; private set; }
    public Guid? DeactivatedBy { get; private set; }
    public DateTimeOffset? DeactivatedAt { get; private set; }

    private Staff() { }

    public Staff(Guid userId, string kind, string displayName, Guid? addedBy)
    {
        UserId = userId;
        Kind = kind;
        DisplayName = displayName;
        AddedBy = addedBy;
        Formats = [Domain.Formats.InPerson, Domain.Formats.Online, Domain.Formats.Phone];
    }

    public bool IsLead => Kind == StaffKinds.Lead;

    public void UpdateProfile(string displayName, IEnumerable<string> formats, string? office, string? about)
    {
        DisplayName = displayName;
        Formats = formats.Distinct().ToList();
        OfficeLocation = office;
        About = about;
    }

    public void Deactivate(Guid by, DateTimeOffset now)
    {
        Active = false;
        DeactivatedBy = by;
        DeactivatedAt = now;
    }

    public void Activate(string kind)
    {
        Active = true;
        Kind = kind;
        DeactivatedBy = null;
        DeactivatedAt = null;
    }
}

/// <summary>
/// Клієнт служби. Відкрито лише <c>enterprise_id</c> (для агрегатів), категорію й версію згоди; решта — шифротекст ключа
/// Psychology (AAD <c>psych.client:{id}:{поле}</c>). Зв'язок з людиною — HMAC <c>user_hash</c>/<c>person_hash</c>.
/// </summary>
public sealed class Client : Entity
{
    public string? UserHash { get; private set; }
    public string? PersonHash { get; private set; }
    [Sensitive] public string IdentityProtected { get; private set; } = "";
    [Sensitive] public string NameProtected { get; private set; } = "";
    [Sensitive] public string OrgSnapshotProtected { get; private set; } = "";
    public Guid? EnterpriseId { get; private set; }
    public string Category { get; private set; } = ClientCategories.Employee;
    public int ConsentVersion { get; private set; }
    public DateTimeOffset ConsentAt { get; private set; }
    public string ConsentSource { get; private set; } = ConsentSources.SelfService;
    public DateTimeOffset? LastActivityAt { get; private set; }

    /// <summary>
    /// Код клієнта (показ <c>П-0042</c>): послідовність <c>psych.client_code</c>, ставить БД. Не несе ПД й не зв'язується з особою без
    /// ключа модуля; замінює ім'я в списках, коли ввімкнено <c>psych.names-on-demand</c>.
    /// </summary>
    public long Code { get; private set; }

    private Client() { }

    public Client(string? userHash, string? personHash, Guid? enterpriseId, string category, int consentVersion, DateTimeOffset consentAt, string consentSource)
    {
        UserHash = userHash;
        PersonHash = personHash;
        EnterpriseId = enterpriseId;
        Category = category;
        ConsentVersion = consentVersion;
        ConsentAt = consentAt;
        ConsentSource = consentSource;
    }

    public void SetProtected(string identity, string name, string orgSnapshot)
    {
        IdentityProtected = identity;
        NameProtected = name;
        OrgSnapshotProtected = orgSnapshot;
    }

    public void SetEnterprise(Guid? enterpriseId) => EnterpriseId = enterpriseId;

    /// <summary>Клієнт, якого раніше завів психолог за особою Org, сам записався: прив'язка до користувача HRM (HMAC і нова ідентичність).</summary>
    public void AttachUser(string userHash, string identityProtected)
    {
        UserHash = userHash;
        IdentityProtected = identityProtected;
    }

    public void AcceptConsent(int version, DateTimeOffset at, string source)
    {
        ConsentVersion = version;
        ConsentAt = at;
        ConsentSource = source;
    }

    public void Touch(DateTimeOffset now) => LastActivityAt = now;
}

public sealed class Slot : Entity
{
    public Guid StaffId { get; private set; }
    public DateTimeOffset StartsAt { get; private set; }
    public DateTimeOffset EndsAt { get; private set; }
    public List<string> Formats { get; private set; } = [];
    public string Status { get; private set; } = SlotStatuses.Open;

    private Slot() { }

    public Slot(Guid staffId, DateTimeOffset startsAt, DateTimeOffset endsAt, IEnumerable<string> formats)
    {
        StaffId = staffId;
        StartsAt = startsAt;
        EndsAt = endsAt;
        Formats = formats.Distinct().ToList();
    }

    public void Block() => Status = SlotStatuses.Blocked;
}

public sealed class Booking : Entity
{
    public Guid SlotId { get; private set; }
    public Guid StaffId { get; private set; }
    public Guid ClientId { get; private set; }
    public DateTimeOffset StartsAt { get; private set; }
    public string Format { get; private set; } = "";
    public string Status { get; private set; } = BookingStatuses.Booked;
    [Sensitive] public string? RequestProtected { get; private set; }
    [Sensitive] public string? MeetingLinkProtected { get; private set; }
    public Guid? RescheduledFromId { get; private set; }
    public DateTimeOffset? RemindedDayAt { get; private set; }
    public DateTimeOffset? Reminded2hAt { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }

    private Booking() { }

    /// <param name="request">Опис запиту (вже зашифрований із контекстом цього запису) — його задає <see cref="NewId"/>.</param>
    public static Booking Create(Slot slot, Guid clientId, string format, Guid? rescheduledFrom, Guid id, string by = "client")
    {
        var booking = new Booking
        {
            SlotId = slot.Id, StaffId = slot.StaffId, ClientId = clientId, StartsAt = slot.StartsAt, Format = format,
            RescheduledFromId = rescheduledFrom
        };
        booking.SetId(id);
        if (rescheduledFrom is { } from) booking.Raise(new BookingRescheduled(id, from, by));
        else booking.Raise(new BookingCreated(id));
        return booking;
    }

    private void SetId(Guid id) => Id = id;

    public void SetRequest(string? protectedRequest) => RequestProtected = protectedRequest;

    public void SetMeetingLink(string? protectedLink) => MeetingLinkProtected = protectedLink;

    public bool IsActive => Status == BookingStatuses.Booked;

    public void Cancel(string by, DateTimeOffset now)
    {
        if (!IsActive) throw new AppException("booking_not_active", "Запис уже не активний.", StatusCodes.Status409Conflict);
        Status = by == "client" ? BookingStatuses.CancelledByClient : BookingStatuses.CancelledByStaff;
        CancelledAt = now;
        Raise(new BookingCancelled(Id, by));
    }

    /// <summary>Перенесення психологом: старий запис знімається без окремого повідомлення, працівник отримає одне — про новий час.</summary>
    public void MoveAway(DateTimeOffset now)
    {
        if (!IsActive) throw new AppException("booking_not_active", "Запис уже не активний.", StatusCodes.Status409Conflict);
        if (StartsAt <= now) throw new AppException("booking_started", "Час запису вже настав: перенести його не можна.", StatusCodes.Status409Conflict);
        Status = BookingStatuses.CancelledByStaff;
        CancelledAt = now;
    }

    public void MarkNoShow()
    {
        if (!IsActive) throw new AppException("booking_not_active", "Запис уже не активний.", StatusCodes.Status409Conflict);
        Status = BookingStatuses.NoShow;
    }

    public void MarkHeld()
    {
        if (IsActive) Status = BookingStatuses.Held;
    }

    /// <summary>Позначка нагадування й подія в одній транзакції (один раз на запис і вид).</summary>
    public bool MarkReminded(string kind, DateTimeOffset now)
    {
        if (!IsActive) return false;
        if (kind == "day")
        {
            if (RemindedDayAt is not null) return false;
            RemindedDayAt = now;
        }
        else
        {
            if (Reminded2hAt is not null) return false;
            Reminded2hAt = now;
        }
        Raise(new ReminderDue(Id, kind));
        return true;
    }
}

public sealed class Consultation : Entity
{
    public Guid? BookingId { get; private set; }
    public Guid ClientId { get; private set; }
    public Guid StaffId { get; private set; }
    public DateOnly HeldOn { get; private set; }
    public DateTimeOffset StartsAt { get; private set; }
    public string Format { get; private set; } = Domain.Formats.InPerson;
    public string VisitType { get; private set; } = VisitTypes.Primary;
    public string Category { get; private set; } = ClientCategories.Employee;
    /// <summary>Перша тема картки — колонка першої фази міграції (TDD R-PS, PR 1): пишеться разом із <see cref="Topics"/>, читається з таблиці.</summary>
    public string? TopicCode { get; private set; }
    private readonly List<ConsultationTopic> _topics = [];
    /// <summary>Теми картки (psych.consultation_topic), до <see cref="MaxTopics"/>.</summary>
    public IReadOnlyList<ConsultationTopic> Topics => _topics;
    public string? VeteranStage { get; private set; }
    public int? DurationMin { get; private set; }
    [Sensitive] public string? NotesProtected { get; private set; }
    public string Status { get; private set; } = ConsultationStatuses.Draft;
    public Guid? EnterpriseId { get; private set; }

    private Consultation() { }

    public Consultation(Guid? bookingId, Guid clientId, Guid staffId, DateOnly heldOn, DateTimeOffset startsAt, string format,
        string visitType, string category, Guid? enterpriseId)
    {
        BookingId = bookingId;
        ClientId = clientId;
        StaffId = staffId;
        HeldOn = heldOn;
        StartsAt = startsAt;
        Format = format;
        VisitType = visitType;
        Category = category;
        EnterpriseId = enterpriseId;
    }

    /// <summary>Ліміт тем на картку (Q-312, рішення Сергія, 2026-12-14).</summary>
    public const int MaxTopics = 5;

    public bool IsFinal => Status == ConsultationStatuses.Final;

    /// <summary>Заміна набору тем; коди вже перевірені за класифікатором. <see cref="TopicCode"/> — перша тема (перехідна колонка). Повертає, чи змінився набір.</summary>
    public bool SetTopics(IReadOnlyList<string> codes)
    {
        EnsureDraft();
        if (_topics.Count == codes.Count && _topics.All(t => codes.Contains(t.TopicCode))) return false;
        _topics.RemoveAll(t => !codes.Contains(t.TopicCode));
        foreach (var code in codes.Where(code => _topics.All(t => t.TopicCode != code)))
            _topics.Add(new ConsultationTopic(Id, code));
        TopicCode = codes.Count > 0 ? codes[0] : null;
        return true;
    }

    public void EnsureDraft()
    {
        if (IsFinal) throw new AppException("consultation_final", "Картку завершено: змінювати її не можна.", StatusCodes.Status409Conflict);
    }

    public void UpdateMeta(DateOnly heldOn, DateTimeOffset startsAt, string format, string visitType, string category,
        string? veteranStage, int? durationMin)
    {
        EnsureDraft();
        HeldOn = heldOn;
        StartsAt = startsAt;
        Format = format;
        VisitType = visitType;
        Category = category;
        VeteranStage = veteranStage;
        DurationMin = durationMin;
    }

    public void SetNotes(string? protectedNotes)
    {
        EnsureDraft();
        NotesProtected = protectedNotes;
    }

    public void Complete()
    {
        EnsureDraft();
        Status = ConsultationStatuses.Final;
    }
}

/// <summary>Рядок psych.consultation_topic: тема картки з класифікатора (БВ-17). Не <see cref="Entity"/>: зміна тем — update картки.</summary>
public sealed class ConsultationTopic
{
    public Guid ConsultationId { get; private set; }
    public string TopicCode { get; private set; } = "";

    private ConsultationTopic() { }

    public ConsultationTopic(Guid consultationId, string topicCode)
    {
        ConsultationId = consultationId;
        TopicCode = topicCode;
    }
}

public sealed class Topic : Entity
{
    public string Code { get; private set; } = "";
    public string Title { get; private set; } = "";
    public bool Active { get; private set; } = true;
    public int Sort { get; private set; }

    private Topic() { }
}

/// <summary>Рядок psych.access_log (лише вставка; не <see cref="Entity"/>: у change_log не потрапляє).</summary>
public sealed class PsychAccessLogEntry
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>Психолог (UserId); для дій клієнта й системи — null (див. <see cref="SubjectHash"/>).</summary>
    public Guid? UserId { get; set; }

    /// <summary>HMAC <c>psych-user</c> працівника-клієнта (дії самозапису) або <c>psych-subject</c> sub з конфігурації (bootstrap).</summary>
    public string? SubjectHash { get; set; }
    public string StaffKind { get; set; } = "";
    public string Action { get; set; } = "";
    public string EntityType { get; set; } = "";
    public Guid[] EntityIds { get; set; } = [];
    public string? Reason { get; set; }
    public string? Ip { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}
