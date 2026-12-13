using Hrm.Platform.Domain;
using Hrm.Platform.Security;

namespace Hrm.Modules.Psychology.Domain;

/// <summary>Вид групового заходу психслужби (ADR-0026). Індивідуальний сеанс БСТ — консультація, не захід.</summary>
public static class GroupKinds
{
    public const string BstGroup = "bst_group";
    public const string Training = "training";
    public const string Webinar = "webinar";
    public const string Lecture = "lecture";
    public const string SupportGroup = "support_group";

    public static readonly IReadOnlyList<string> All = [BstGroup, Training, Webinar, Lecture, SupportGroup];
}

public static class GroupFormats
{
    public static readonly IReadOnlyList<string> All = [Formats.InPerson, Formats.Online];
}

public static class GroupStatuses
{
    public const string Draft = "draft";
    public const string Announced = "announced";
    public const string Held = "held";
    public const string Cancelled = "cancelled";

    public static readonly IReadOnlyList<string> All = [Draft, Announced, Held, Cancelled];
}

public static class GroupParticipantStatuses
{
    public const string Registered = "registered";
    public const string Waitlisted = "waitlisted";
    public const string Offered = "offered";
    public const string Cancelled = "cancelled";
    public const string Attended = "attended";
    public const string NoShow = "no_show";

    /// <summary>Статуси, що займають місце (лічильник <c>taken</c>).</summary>
    public static bool TakesSeat(string status) => status is Registered or Offered or Attended or NoShow;
}

public static class GroupParticipantSources
{
    public const string Self = "self";
    public const string Staff = "staff";
}

/// <summary>
/// Груповий захід психслужби (TDD «Психологія, зріз 3»). Анонс (назва, дата, формат, місткість) не чутливий; посилання на зустріч,
/// підсумок і причина скасування — шифротекст ключа Psychology. <c>CreatedBy</c> — id психолога-автора (<c>psych.staff.id</c>).
/// </summary>
public sealed class GroupEvent : Entity
{
    public string Kind { get; private set; } = GroupKinds.Training;
    public string Title { get; private set; } = "";
    public string? Description { get; private set; }
    public string? Goal { get; private set; }
    public Guid? HostStaffId { get; private set; }
    public string? HostExternal { get; private set; }
    public DateTimeOffset StartsAt { get; private set; }
    public DateTimeOffset EndsAt { get; private set; }
    public string Format { get; private set; } = Formats.InPerson;
    public string? Location { get; private set; }
    [Sensitive] public string? MeetingLinkProtected { get; private set; }
    public int? Capacity { get; private set; }
    public List<Guid> AudienceEnterpriseIds { get; private set; } = [];
    public bool SelfRegistration { get; private set; }
    public DateTimeOffset? RegistrationClosesAt { get; private set; }
    public string Status { get; private set; } = GroupStatuses.Draft;
    public int? HeldCount { get; private set; }
    [Sensitive] public string? SummaryProtected { get; private set; }
    [Sensitive] public string? CancelledReasonProtected { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }

    /// <summary>Зайняті місця; змінюється лише під <c>SELECT … FOR UPDATE</c> рядка.</summary>
    public int Taken { get; private set; }

    /// <summary>Наступний номер у листі очікування (PR 4).</summary>
    public int WaitlistNext { get; private set; } = 1;

    public int FeedbackCount { get; private set; }
    public decimal? FeedbackAvg { get; private set; }

    /// <summary>Кінець вікна опитування; null — вікно ще не відкривалось (PR 5).</summary>
    public DateTimeOffset? FeedbackClosesAt { get; private set; }

    /// <summary>Коли джоба закрила вікно й перенесла буфер; null — вікно не закрито.</summary>
    public DateTimeOffset? FeedbackClosedAt { get; private set; }

    private GroupEvent() { }

    public GroupEvent(string kind, string title) => Update(kind, title);

    private void Update(string kind, string title)
    {
        Kind = kind;
        Title = title;
    }

    public bool IsDraft => Status == GroupStatuses.Draft;
    public bool IsOpen => Status is GroupStatuses.Draft or GroupStatuses.Announced;

    public void EnsureOpen()
    {
        if (!IsOpen) throw new AppException("group_closed", "Захід проведено або скасовано: змінювати його не можна.", StatusCodes.Status409Conflict);
    }

    public void SetCard(string kind, string title, string? description, string? goal, Guid? hostStaffId, string? hostExternal,
        DateTimeOffset startsAt, DateTimeOffset endsAt, string format, string? location, int? capacity, IEnumerable<Guid> audience,
        bool selfRegistration, DateTimeOffset? registrationClosesAt)
    {
        EnsureOpen();
        if (capacity is { } c && c < Taken)
            throw new AppException("capacity_below_taken", $"Місткість не може бути меншою за кількість учасників ({Taken}).", StatusCodes.Status409Conflict,
                new Dictionary<string, object?> { ["taken"] = Taken });
        Update(kind, title);
        Description = description;
        Goal = goal;
        HostStaffId = hostStaffId;
        HostExternal = hostExternal;
        StartsAt = startsAt;
        EndsAt = endsAt;
        Format = format;
        Location = location;
        Capacity = capacity;
        AudienceEnterpriseIds = audience.Distinct().ToList();
        SelfRegistration = selfRegistration;
        RegistrationClosesAt = registrationClosesAt;
    }

    public void SetMeetingLink(string? protectedLink)
    {
        EnsureOpen();
        MeetingLinkProtected = protectedLink;
    }

    public void Announce()
    {
        if (!IsDraft) throw new AppException("group_not_draft", "Анонсувати можна лише чернетку.", StatusCodes.Status409Conflict);
        Status = GroupStatuses.Announced;
    }

    public void Cancel(string protectedReason, DateTimeOffset now)
    {
        EnsureOpen();
        Status = GroupStatuses.Cancelled;
        CancelledReasonProtected = protectedReason;
        CancelledAt = now;
    }

    public bool HasFreeSeat => Capacity is null || Taken < Capacity;

    /// <summary>Вільні місця (null — без обмеження).</summary>
    public int? FreeSeats => Capacity is { } c ? Math.Max(0, c - Taken) : null;

    /// <summary>
    /// Аудиторія за підприємством (TDD, «Аудиторія»): порожній перелік — усі; інакше підприємство основного місця роботи працівника.
    /// Працівник без підприємства в Org бачить лише заходи для всіх.
    /// </summary>
    public bool InAudience(Guid? enterpriseId) =>
        AudienceEnterpriseIds.Count == 0 || (enterpriseId is { } id && AudienceEnterpriseIds.Contains(id));

    /// <summary>Анонс видно працівникам: анонсований захід із самозаписом для його аудиторії.</summary>
    public bool VisibleToEmployee(Guid? enterpriseId) => Status == GroupStatuses.Announced && SelfRegistration && InAudience(enterpriseId);

    /// <summary>Самозапис відкритий до <c>registration_closes_at</c> (без нього — до початку).</summary>
    public bool RegistrationOpen(DateTimeOffset now) => now < StartsAt && (RegistrationClosesAt is not { } closes || now < closes);

    /// <summary>Займає місце; викликати лише під блокуванням рядка.</summary>
    public void TakeSeat()
    {
        EnsureOpen();
        if (!HasFreeSeat) throw new AppException("group_full", "Вільних місць немає.", StatusCodes.Status409Conflict);
        Taken++;
    }

    /// <summary>Наступний номер у листі очікування; викликати лише під блокуванням рядка.</summary>
    public int NextWaitlistSeq() => WaitlistNext++;

    /// <summary>
    /// Звільнене місце можна запропонувати з черги: захід відкритий і до початку більше за <paramref name="cancelMinHours"/>
    /// (пізніше місце лишається вільним для самозапису).
    /// </summary>
    public bool CanOfferSeat(DateTimeOffset now, int cancelMinHours) =>
        IsOpen && HasFreeSeat && now < StartsAt - TimeSpan.FromHours(cancelMinHours);

    public void ReleaseSeat()
    {
        if (Taken > 0) Taken--;
    }

    /// <summary>
    /// Відвідування збережено (PR 2): захід переходить у <c>held</c>. Повторне збереження — зміна підсумку того самого заходу; скасований
    /// захід — 409. <paramref name="heldCount"/> — фактична кількість присутніх (у т. ч. без списку, напр. вебінар).
    /// </summary>
    public void MarkHeld(int heldCount, string? summaryProtected)
    {
        if (Status == GroupStatuses.Cancelled)
            throw new AppException("group_closed", "Захід скасовано: підсумок не зберігається.", StatusCodes.Status409Conflict);
        Status = GroupStatuses.Held;
        HeldCount = heldCount;
        SummaryProtected = summaryProtected;
    }

    public bool FeedbackOpen(DateTimeOffset now) => FeedbackClosesAt is { } closes && FeedbackClosedAt is null && now < closes;

    /// <summary>Відкриває вікно опитування (джоба <c>psych-group-feedback</c>); подія — на рівні заходу, без адресатів.</summary>
    public void OpenFeedback(DateTimeOffset closesAt)
    {
        if (Status != GroupStatuses.Held || FeedbackClosesAt is not null) return;
        FeedbackClosesAt = closesAt;
        Raise(new GroupFeedbackOpened(Id));
    }

    /// <summary>Закриває вікно: агрегати перераховуються з усіх перенесених відповідей.</summary>
    public void CloseFeedback(int count, decimal? avg, DateTimeOffset now)
    {
        FeedbackCount = count;
        FeedbackAvg = avg;
        FeedbackClosedAt = now;
    }

    /// <summary>
    /// Ретенція (<c>psych.groups.retention-years</c> після <c>ends_at</c>): лишаються вид, назва, дати, аудиторія, ведучий, <c>held_count</c>
    /// і агрегати опитування; нотатка, посилання, причина скасування, опис, мета, місце й ім'я зовнішнього ведучого — видаляються.
    /// </summary>
    public bool HasRetainedContent => SummaryProtected is not null || MeetingLinkProtected is not null || CancelledReasonProtected is not null
                                      || Description is not null || Goal is not null || Location is not null || HostExternal is not null;

    public void PurgeContent()
    {
        SummaryProtected = null;
        MeetingLinkProtected = null;
        CancelledReasonProtected = null;
        Description = null;
        Goal = null;
        Location = null;
        HostExternal = null;
    }

    /// <summary>Хто бачить і змінює учасників: ведучий, для зовнішнього ведучого — автор картки, і головний (ADR-0026).</summary>
    public bool ManagesParticipants(Staff staff) =>
        staff.IsLead || (HostStaffId is { } host ? host == staff.Id : CreatedBy == staff.Id);

    /// <summary>Хто змінює картку: ведучий, автор і головний.</summary>
    public bool CanEdit(Staff staff) => staff.IsLead || HostStaffId == staff.Id || CreatedBy == staff.Id;
}

/// <summary>Учасник заходу — клієнт служби (<c>psych.client</c>). Відкриті лише статуси й дати; ідентичність — у клієнті (шифротекст).</summary>
public sealed class GroupParticipant : Entity
{
    public Guid EventId { get; private set; }
    public Guid ClientId { get; private set; }
    public string Status { get; private set; } = GroupParticipantStatuses.Registered;
    public string Source { get; private set; } = GroupParticipantSources.Staff;
    public int? WaitlistSeq { get; private set; }
    public DateTimeOffset? OfferExpiresAt { get; private set; }
    public DateTimeOffset? RemindedDayAt { get; private set; }
    public DateTimeOffset? Reminded2hAt { get; private set; }
    public int ConsentVersion { get; private set; }
    public string ConsentSource { get; private set; } = ConsentSources.Psychologist;

    private GroupParticipant() { }

    public GroupParticipant(Guid eventId, Guid clientId, string source, int consentVersion, string consentSource)
    {
        EventId = eventId;
        ClientId = clientId;
        Source = source;
        ConsentVersion = consentVersion;
        ConsentSource = consentSource;
    }

    public bool TakesSeat => GroupParticipantStatuses.TakesSeat(Status);

    /// <summary>Повторне додавання того, хто раніше скасував участь (унікальний <c>(event_id, client_id)</c>).</summary>
    public void Reactivate(string source, int consentVersion, string consentSource)
    {
        Status = GroupParticipantStatuses.Registered;
        Source = source;
        ConsentVersion = consentVersion;
        ConsentSource = consentSource;
        WaitlistSeq = null;
        OfferExpiresAt = null;
        RemindedDayAt = null;
        Reminded2hAt = null;
    }

    public void Cancel()
    {
        Status = GroupParticipantStatuses.Cancelled;
        WaitlistSeq = null;
        OfferExpiresAt = null;
    }

    /// <summary>Запис у лист очікування (PR 4): місця не займає.</summary>
    public void JoinWaitlist(int seq, string source, int consentVersion, string consentSource)
    {
        Reactivate(source, consentVersion, consentSource);
        Status = GroupParticipantStatuses.Waitlisted;
        WaitlistSeq = seq;
    }

    /// <summary>Пропозиція звільненого місця до <paramref name="expiresAt"/>; місце утримується (<c>offered</c> займає місце).</summary>
    public void Offer(DateTimeOffset expiresAt)
    {
        Status = GroupParticipantStatuses.Offered;
        OfferExpiresAt = expiresAt;
        Raise(new GroupOffered(Id, Guid.NewGuid()));
    }

    /// <summary>Захід перенесено: строк виданої пропозиції не пізніше за <paramref name="latest"/> (<c>starts_at − cancel-min-hours</c>).</summary>
    public void ClampOffer(DateTimeOffset latest)
    {
        if (Status == GroupParticipantStatuses.Offered && OfferExpiresAt is { } until && until > latest) OfferExpiresAt = latest;
    }

    public bool OfferActive(DateTimeOffset now) => Status == GroupParticipantStatuses.Offered && OfferExpiresAt is { } until && now < until;

    /// <summary>Пропозицію прийнято в строк: учасник зареєстрований, отримує підтвердження.</summary>
    public void AcceptOffer()
    {
        Status = GroupParticipantStatuses.Registered;
        WaitlistSeq = null;
        OfferExpiresAt = null;
        RaiseSelfRegistered();
    }

    /// <summary>Скасування заходу психологом: сповіщення учасникові з рознесенням доставки (статус участі не змінюється).</summary>
    public void RaiseEventCancelled(TimeSpan deliverAfter) => Raise(new GroupCancelled(Id, "event", deliverAfter));

    public bool MarkReminded(string kind, DateTimeOffset now)
    {
        if (Status != GroupParticipantStatuses.Registered) return false;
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
        Raise(new GroupReminderDue(Id, kind));
        return true;
    }

    /// <summary>Самозапис працівника: подія підтвердження (лише id; <paramref name="nonce"/> відрізняє повторну реєстрацію після скасування).</summary>
    public void RaiseSelfRegistered() => Raise(new GroupRegistered(Id, Guid.NewGuid()));

    /// <summary>Відвідування можна позначити учасникові з місцем (зареєстрований чи вже позначений), не з листа очікування.</summary>
    public bool CanMarkAttendance => Status is GroupParticipantStatuses.Registered or GroupParticipantStatuses.Attended or GroupParticipantStatuses.NoShow;

    /// <summary>«Був» / «не був»; обидва статуси займають місце, тож <c>taken</c> не змінюється.</summary>
    public void MarkAttendance(bool attended) => Status = attended ? GroupParticipantStatuses.Attended : GroupParticipantStatuses.NoShow;
}

/// <summary>
/// «Цей учасник уже відповів» (TDD «Психологія, зріз 3», PR 5; ADR-0026): лише HMAC <c>psych-feedback</c> від пари (клієнт, захід).
/// Простий клас, не <see cref="Entity"/>: без часу, автора й аудиту. Id — v4 (без часу), видаляється при закритті вікна.
/// </summary>
public sealed class GroupFeedbackToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EventId { get; set; }
    public string ClientHash { get; set; } = "";
}

/// <summary>
/// Накопичувач токенів (ADR-0027): токен «вже відповів» спершу пишеться сюди й переноситься в <see cref="GroupFeedbackToken"/> тією самою
/// транзакцією джоби, що й голоси (спільний xmin пакета). Унікальність хеша — по pending ∪ token під блокуванням рядка заходу.
/// </summary>
public sealed class GroupFeedbackTokenPending
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EventId { get; set; }
    public string ClientHash { get; set; } = "";
}

/// <summary>
/// Службовий стан перенесення накопичувачів заходу (ADR-0027): коли джоба вперше побачила непорожній накопичувач токенів. Окрема
/// таблиця поза <see cref="Entity"/> і аудитом, щоб у <c>change_log</c> не з'являлась хвилина першого голосу. Видаляється разом з накопичувачем.
/// </summary>
public sealed class GroupFeedbackFlushState
{
    public Guid EventId { get; set; }
    public DateTimeOffset SeenAt { get; set; }
}

/// <summary>
/// Черга-накопичувач (ADR-0027): голос записується сюди окремою транзакцією від токена. Джоба переносить чергу в буфер пакетами
/// (кілька голосів в одній транзакції, перемішано), щоб рядок буфера не мав ні xmin, ні порядку вставки голосу. Без людини й часу; id — v4.
/// </summary>
public sealed class GroupFeedbackQueueRow
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EventId { get; set; }
    public int Score { get; set; }
    [Sensitive] public string? CommentProtected { get; set; }
}

/// <summary>Відповідь до закриття вікна (після пакетного перенесення з черги): без людини, часу й аудиту; id — v4. Коментар — шифротекст із AAD рядка.</summary>
public sealed class GroupFeedbackBufferRow
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EventId { get; set; }
    public int Score { get; set; }
    [Sensitive] public string? CommentProtected { get; set; }
}

/// <summary>Відповідь після закриття вікна: рядки вставляє лише джоба, разом і в випадковому порядку, з новими v4 id.</summary>
public sealed class GroupFeedbackRow
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EventId { get; set; }
    public int Score { get; set; }
    [Sensitive] public string? CommentProtected { get; set; }
}
