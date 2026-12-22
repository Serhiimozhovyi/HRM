using Hrm.Modules.CandidatePortal.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.CandidatePortal.Domain;

/// <summary>Анкета кандидата за заявкою на вакансію: одна на заявку. Зміст — у <see cref="DataJson"/> (jsonb за шаблоном).</summary>
public sealed class Questionnaire : Entity
{
    public Guid CandidateId { get; private set; }
    public Guid ApplicationId { get; private set; }
    public Guid VacancyId { get; private set; }

    /// <summary>Підрозділ вакансії: область видимості анкети (як у кандидата).</summary>
    public Guid DepartmentId { get; private set; }
    public string VacancyTitle { get; private set; } = "";
    public string DepartmentName { get; private set; } = "";
    public int TemplateVersion { get; private set; }
    public string Status { get; private set; } = QuestionnaireStatuses.Sent;

    /// <summary>Дані розділів; поля шаблону з Protected — шифротекст. Значення не потрапляє в аудит і логи.</summary>
    [Sensitive] public string DataJson { get; private set; } = "{}";

    /// <summary>Позначки «виправлено кадровиком»: [{ "path", "by", "at" }]; значень полів тут немає.</summary>
    public string CorrectionsJson { get; private set; } = "[]";

    public DateTimeOffset SentAt { get; private set; }
    public DateTimeOffset? OpenedAt { get; private set; }
    public DateTimeOffset? SubmittedAt { get; private set; }
    public DateTimeOffset? VerifiedAt { get; private set; }
    public Guid? VerifiedBy { get; private set; }
    public DateTimeOffset? TransferredAt { get; private set; }
    public Guid? TransferredBy { get; private set; }

    /// <summary>Коли заявку кандидата переведено на етап «Найм»; анкета найнятого під ретенцію не підпадає.</summary>
    public DateTimeOffset? HiredAt { get; private set; }

    /// <summary>
    /// Коли заявку закрито без найму (відмова або зняття з закритої вакансії). Строк зберігання рахується від цієї дати;
    /// анкета активної заявки (ClosedAt порожній) не видаляється.
    /// </summary>
    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>org.person «майбутнього працівника»: створюється один раз, коли анкету перевірено й кандидата найнято.</summary>
    public Guid? FuturePersonId { get; private set; }

    /// <summary>
    /// Org уже має особу з тим самим РНОКПП (blind index), але з іншого джерела: автоматично не зв'язуємо, кадровик
    /// бачить попередження й розбирається вручну.
    /// </summary>
    public bool FuturePersonConflict { get; private set; }

    /// <summary>Анкету знеособлено за строком зберігання.</summary>
    public DateTimeOffset? PurgedAt { get; private set; }

    private Questionnaire() { }

    public static Questionnaire Create(
        Guid candidateId, Guid applicationId, Guid vacancyId, Guid departmentId, string vacancyTitle, string departmentName,
        DateTimeOffset now, string initialDataJson) => new()
    {
        CandidateId = candidateId,
        ApplicationId = applicationId,
        VacancyId = vacancyId,
        DepartmentId = departmentId,
        VacancyTitle = vacancyTitle,
        DepartmentName = departmentName,
        TemplateVersion = QuestionnaireTemplate.CurrentVersion,
        DataJson = initialDataJson,
        SentAt = now
    };

    public bool IsEditableByCandidate => Status is QuestionnaireStatuses.Sent or QuestionnaireStatuses.Opened && PurgedAt is null;

    /// <summary>Кандидат ще не надіслав анкету: підпису й згоди немає, зміст і документи працівникам не показуємо (Q-319).</summary>
    public bool IsDraft => Status is QuestionnaireStatuses.Sent or QuestionnaireStatuses.Opened;

    public void MarkOpened(DateTimeOffset now)
    {
        if (Status != QuestionnaireStatuses.Sent) return;
        Status = QuestionnaireStatuses.Opened;
        OpenedAt = now;
    }

    public void SaveByCandidate(string dataJson)
    {
        if (!IsEditableByCandidate)
            throw new AppException("questionnaire_locked", "Анкету вже надіслано: змінити її не можна.", 409);
        DataJson = dataJson;
    }

    public void Submit(DateTimeOffset now)
    {
        if (!IsEditableByCandidate)
            throw new AppException("questionnaire_locked", "Анкету вже надіслано.", 409);
        Status = QuestionnaireStatuses.Submitted;
        SubmittedAt = now;
        Raise(new QuestionnaireSubmitted(Id, CandidateId, ApplicationId, VacancyId, DepartmentId));
    }

    /// <summary>Технічне перезбереження тих самих даних (шифрування полів, що стали Protected); статус не змінюється.</summary>
    public void ReplaceStoredData(string dataJson) => DataJson = dataJson;

    /// <summary>Виправлення кадровиком очевидних помилок до перевірки; позначки лишаються в <see cref="CorrectionsJson"/>.</summary>
    public void CorrectByStaff(string dataJson, string correctionsJson)
    {
        if (Status != QuestionnaireStatuses.Submitted || PurgedAt is not null)
            throw new AppException("questionnaire_not_correctable", "Виправляти можна лише надіслану, ще не перевірену анкету.", 409);
        DataJson = dataJson;
        CorrectionsJson = correctionsJson;
    }

    public void Verify(DateTimeOffset now, Guid? by)
    {
        if (Status != QuestionnaireStatuses.Submitted || PurgedAt is not null)
            throw new AppException("questionnaire_not_submitted", "Перевірити можна лише надіслану анкету.", 409);
        Status = QuestionnaireStatuses.Verified;
        VerifiedAt = now;
        VerifiedBy = by;
        Raise(new QuestionnaireVerified(Id, CandidateId, ApplicationId, VacancyId, DepartmentId));
    }

    public void MarkTransferred(DateTimeOffset now, Guid? by)
    {
        if (Status != QuestionnaireStatuses.Verified)
            throw new AppException("questionnaire_not_verified", "У 1С можна внести лише перевірену анкету.", 409);
        Status = QuestionnaireStatuses.Transferred1C;
        TransferredAt = now;
        TransferredBy = by;
    }

    public void RegisterHired(DateTimeOffset now) => HiredAt ??= now;

    /// <summary>Заявку закрито без найму: від цієї дати рахується строк зберігання.</summary>
    public void RegisterClosed(DateTimeOffset now)
    {
        if (HiredAt is null) ClosedAt ??= now;
    }

    public bool ReadyForFutureEmployee =>
        HiredAt is not null && FuturePersonId is null && PurgedAt is null
        && Status is QuestionnaireStatuses.Verified or QuestionnaireStatuses.Transferred1C;

    public void SetFuturePerson(Guid personId)
    {
        FuturePersonId ??= personId;
        FuturePersonConflict = false;
    }

    /// <summary>Org знайшов особу з тим самим РНОКПП з іншого джерела: не зв'язуємо автоматично.</summary>
    public void FlagFuturePersonConflict() => FuturePersonConflict = true;

    public void Purge(DateTimeOffset now)
    {
        DataJson = "{}";
        CorrectionsJson = "[]";
        FuturePersonConflict = false;
        PurgedAt = now;
    }
}

/// <summary>Посилання на анкету: у БД лише SHA-256 токена (256 біт), строк, кількість відкриттів, відкликання.</summary>
public sealed class FormLink : Entity
{
    public Guid QuestionnaireId { get; private set; }
    [Sensitive] public string TokenHash { get; private set; } = "";
    public DateTimeOffset ExpiresAt { get; private set; }
    public int OpenCount { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>Невдалі спроби коду за весь час життя посилання (усі коди разом).</summary>
    public int FailedOtpAttempts { get; private set; }

    /// <summary>Після стільки невдалих спроб коду посилання відкликається; кадровик чи рекрутер надсилає нове.</summary>
    public const int MaxFailedOtpAttempts = 20;

    private FormLink() { }

    public FormLink(Guid questionnaireId, string tokenHash, DateTimeOffset expiresAt)
    {
        QuestionnaireId = questionnaireId;
        TokenHash = tokenHash;
        ExpiresAt = expiresAt;
    }

    public bool IsActive(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now;

    public void Revoke(DateTimeOffset now) => RevokedAt ??= now;

    public void RegisterOpen() => OpenCount++;

    /// <summary>Рахує невдалу спробу коду; true — ліміт вичерпано й посилання відкликано.</summary>
    public bool RegisterFailedOtp(DateTimeOffset now)
    {
        FailedOtpAttempts++;
        if (FailedOtpAttempts < MaxFailedOtpAttempts) return false;
        Revoke(now);
        return true;
    }
}

/// <summary>
/// Код підтвердження (6 цифр на email): діє 10 хв, 5 спроб. Службовий запис без аудиту; <see cref="Attempts"/> —
/// токен паралелізму, тож одночасні підбори коду не обходять ліміт.
/// </summary>
public sealed class Otp
{
    public const int Lifetime = 10;
    public const int MaxAttempts = 5;

    public Guid Id { get; private set; } = Guid.CreateVersion7();
    public Guid FormLinkId { get; private set; }
    public string CodeHash { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset? ConsumedAt { get; private set; }

    private Otp() { }

    public Otp(Guid id, Guid formLinkId, string codeHash, DateTimeOffset now)
    {
        Id = id;
        FormLinkId = formLinkId;
        CodeHash = codeHash;
        CreatedAt = now;
        ExpiresAt = now.AddMinutes(Lifetime);
    }

    public bool IsLive(DateTimeOffset now) => ConsumedAt is null && ExpiresAt > now;
    public bool IsLocked => Attempts >= MaxAttempts;

    public void RegisterAttempt() => Attempts++;
    public void Consume(DateTimeOffset now) => ConsumedAt = now;

    /// <summary>Новий код скасовує попередній.</summary>
    public void Invalidate(DateTimeOffset now)
    {
        if (ConsumedAt is null && ExpiresAt > now) ExpiresAt = now;
    }
}

/// <summary>Сесія анкети після підтвердження кодом: cookie з токеном, у БД хеш; 30 хв ковзного вікна.</summary>
public sealed class PortalSession
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(30);

    public Guid Id { get; private set; } = Guid.CreateVersion7();
    public Guid FormLinkId { get; private set; }
    public Guid QuestionnaireId { get; private set; }
    public string TokenHash { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset LastSeenAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }

    private PortalSession() { }

    public PortalSession(Guid formLinkId, Guid questionnaireId, string tokenHash, DateTimeOffset now)
    {
        FormLinkId = formLinkId;
        QuestionnaireId = questionnaireId;
        TokenHash = tokenHash;
        CreatedAt = LastSeenAt = now;
        ExpiresAt = now + Window;
    }

    public bool IsActive(DateTimeOffset now) => ExpiresAt > now;

    /// <summary>Ковзне вікно; запис оновлюється не частіше за раз на хвилину.</summary>
    public bool Slide(DateTimeOffset now)
    {
        if (now - LastSeenAt < TimeSpan.FromMinutes(1)) return false;
        LastSeenAt = now;
        ExpiresAt = now + Window;
        return true;
    }

    public void Close(DateTimeOffset now) => ExpiresAt = now;
}

public static class DocumentKinds
{
    public const string Passport = "passport";
    public const string IdCard = "id_card";
    public const string TaxId = "tax_id";
    public const string Photo = "photo";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [Passport, IdCard, TaxId, Photo, Other];
}

/// <summary>Прив'язка файлу Files (owner_type = questionnaire) до анкети й вид документа.</summary>
public sealed class QuestionnaireDocument : Entity
{
    public Guid QuestionnaireId { get; private set; }
    public Guid FileId { get; private set; }
    public string Kind { get; private set; } = "";

    private QuestionnaireDocument() { }

    public QuestionnaireDocument(Guid questionnaireId, Guid fileId, string kind)
    {
        QuestionnaireId = questionnaireId;
        FileId = fileId;
        Kind = kind;
    }
}

public static class OutgoingEmailKinds
{
    public const string Link = "link";
    public const string Otp = "otp";
}

/// <summary>
/// Лист кандидату, що чекає постановки в чергу: секрет (токен посилання або код) зашифрований до відправлення й
/// обнуляється після неї. Подія <see cref="PortalEmailRequested"/> несе лише id.
/// </summary>
public sealed class OutgoingEmail : Entity
{
    public string Kind { get; private set; } = "";
    public Guid FormLinkId { get; private set; }
    [Sensitive] public string? SecretProtected { get; private set; }
    public DateTimeOffset? QueuedAt { get; private set; }

    private OutgoingEmail() { }

    /// <summary><paramref name="protect"/> шифрує секрет із контекстом цього запису (<see cref="SecretContext"/>).</summary>
    public static OutgoingEmail Request(string kind, Guid formLinkId, string secret, Func<string, string, string> protect)
    {
        var email = new OutgoingEmail { Kind = kind, FormLinkId = formLinkId };
        email.SecretProtected = protect(secret, email.SecretContext);
        email.Raise(new PortalEmailRequested(email.Id));
        return email;
    }

    public void MarkQueued(DateTimeOffset now)
    {
        QueuedAt = now;
        SecretProtected = null;
    }

    /// <summary>Додаткові дані AEAD секрету: шифротекст не переноситься в інший лист.</summary>
    public string SecretContext => SecretContextFor(Id);

    public static string SecretContextFor(Guid id) => $"portal.outgoing_email:{id:N}:secret";

    /// <summary>Ключ дедуплікації листа в черзі Notifications (і для видалення листа з черги при ретенції).</summary>
    public string DedupeKey => $"portal.{Kind}:{Id}";

    public void DiscardSecret() => SecretProtected = null;
}
