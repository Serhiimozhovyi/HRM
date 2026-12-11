using System.Text.Json;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.HrAdmin.Contracts.VeteransFeed;
using Hrm.Modules.Veterans.Contracts;
using Hrm.Modules.Veterans.Domain;
using Hrm.Platform.Configuration;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Veterans.Application;

/// <summary>Налаштування Veterans (Settings, ADR-0006): значення за замовчуванням у коді дублюються міграцією Settings.</summary>
public static class VeteransSettings
{
    public const string MeetingReminderDays = "veterans.meeting-reminder-days";
    public const int DefaultMeetingReminderDays = 2;
    public const string CaseRetentionDays = "veterans.case-retention-days";
    public const int DefaultCaseRetentionDays = 1095;
    public const string MilitaryLinkLookbackDays = "veterans.military-link.lookback-days";
    public const int DefaultMilitaryLinkLookbackDays = 30;

    /// <summary>Вікно перекриття стрічки: кожен запуск перечитує зміни від <c>момент курсора − N годин</c> (паралельні імпорти різних джерел).</summary>
    public const string MilitaryLinkOverlapHours = "veterans.military-link.overlap-hours";
    public const int DefaultMilitaryLinkOverlapHours = 24;
    public const string SuggestionRetentionDays = "veterans.suggestion-retention-days";
    public const int DefaultSuggestionRetentionDays = 90;

    // PR 3: моніторинг і дописи.
    public const string MonitoringTime = "veterans.monitoring-time";
    public static readonly TimeOnly DefaultMonitoringTime = new(7, 0);
    public const string MonitoringMaxItems = "veterans.monitoring.max-items";
    public const int DefaultMonitoringMaxItems = 30;
    public const string KnownUrlsMax = "veterans.monitoring.known-urls-max";
    public const int DefaultKnownUrlsMax = 2000;
    public const string DedupeDays = "veterans.dedupe-days";
    public const int DefaultDedupeDays = 365;
    public const string DistributionMaxRecipients = "veterans.distribution-max-recipients";
    public const int DefaultDistributionMaxRecipients = 1000;
    public const string RejectedPostRetentionDays = "veterans.rejected-post-retention-days";
    public const int DefaultRejectedPostRetentionDays = 180;
    public const string PostRetentionDays = "veterans.post-retention-days";
    public const int DefaultPostRetentionDays = 1095;

    /// <summary>Межа активних джерел (createVeteranSource, updateVeteranSource): не більша за межу <c>sources</c> у схемі результату моніторингу.</summary>
    public const string MaxActiveSourcesKey = "veterans.monitoring.max-active-sources";
    public const int DefaultMaxActiveSources = 50;
    public const int ActiveSourcesCap = 50;

    public static async Task<int> MaxActiveSources(ISettings settings, CancellationToken ct) =>
        Math.Clamp(await settings.Get(MaxActiveSourcesKey, DefaultMaxActiveSources, ct), 1, ActiveSourcesCap);

    /// <summary>
    /// Запуск у <c>queued</c>, чия AI-задача зникла або завершилась (подію могли не застосувати), чи запуск без задачі (збій між збереженням і постановкою) старший
    /// за стільки хвилин, позначається <c>failed</c> перед «Перевірити зараз» і в джобі моніторингу.
    /// </summary>
    public const int StaleRunMinutes = 5;
}

/// <summary>Календарні дні за Києвом.</summary>
public static class Kyiv
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public static DateOnly Today(TimeProvider time) => DateOf(time.GetUtcNow());

    public static DateOnly DateOf(DateTimeOffset moment) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, Zone).DateTime);
}

/// <summary>
/// Юридичні замки (Q-127): поза Local, CI і Testing <c>veterans.support</c> працює лише з <c>Veterans:PersonalSupport:Approval</c>, а
/// <c>veterans.military-link</c> — лише з окремим <c>Veterans:MilitaryLink:Approval</c> (нова мета обробки військових даних, ADR-0020) у перевіреній конфігурації
/// (JSON-файли в <c>Hrm.Configuration</c>, не змінні середовища). Рахується раз на процес.
/// </summary>
public sealed class VeteransApproval
{
    public const string ApprovalKey = "Veterans:PersonalSupport:Approval";
    public const string MilitaryLinkApprovalKey = "Veterans:MilitaryLink:Approval";
    public static readonly IReadOnlyList<string> StubEnvironments = ["Local", "CI", "Testing"];

    public VeteransApproval(IConfiguration configuration, IHostEnvironment environment)
    {
        var stub = StubEnvironments.Contains(environment.EnvironmentName, StringComparer.OrdinalIgnoreCase);
        Approved = stub || !string.IsNullOrWhiteSpace(ReviewedConfiguration.Get(configuration, ApprovalKey));
        MilitaryLinkApproved = stub || !string.IsNullOrWhiteSpace(ReviewedConfiguration.Get(configuration, MilitaryLinkApprovalKey));
    }

    public bool Approved { get; }

    /// <summary>Висновок юриста щодо підказок з військового обліку (ADR-0020, п. 5).</summary>
    public bool MilitaryLinkApproved { get; }
}

/// <summary>
/// Адаптер Telegram (ADR-0011): <c>Veterans:Telegram:Adapter</c> — <c>manual</c> (за замовчуванням: HRM готує текст, координатор публікує й позначає
/// «Опубліковано») або <c>stub</c> (лише Local і Testing, одразу <c>done</c>; діє, коли ввімкнено <c>veterans.telegram-bot</c>). Адаптера бота немає (Q-126).
/// Інше значення чи <c>stub</c> поза Local і Testing — хост не стартує.
/// </summary>
public sealed class VeteransTelegramOptions
{
    public const string AdapterKey = "Veterans:Telegram:Adapter";
    public static readonly IReadOnlyList<string> StubEnvironments = ["Local", "Testing"];

    public VeteransTelegramOptions(IConfiguration configuration, IHostEnvironment environment)
    {
        Adapter = string.IsNullOrWhiteSpace(configuration[AdapterKey]) ? Domain.PublicationAdapters.Manual : configuration[AdapterKey]!.Trim().ToLowerInvariant();
        StubAllowed = StubEnvironments.Contains(environment.EnvironmentName, StringComparer.OrdinalIgnoreCase);
    }

    public string Adapter { get; }

    /// <summary>Середовище з вигаданими даними: заглушку Telegram і тогл бота дозволено.</summary>
    public bool StubAllowed { get; }

    /// <summary>Помилка конфігурації; null — гаразд.</summary>
    public string? Error => Adapter switch
    {
        Domain.PublicationAdapters.Manual => null,
        Domain.PublicationAdapters.Stub when StubAllowed => null,
        Domain.PublicationAdapters.Stub => $"{AdapterKey} = stub дозволено лише в Local і Testing.",
        _ => $"{AdapterKey}: дозволено лише manual або stub (адаптера бота немає, Q-126)."
    };
}

/// <summary>
/// Замок тоглу <c>veterans.telegram-bot</c> (PR 3): адаптера бота немає, тож тогл вмикається лише там, де дозволено заглушку (Local, Testing); інакше 409
/// <c>veterans_telegram_bot_unavailable</c>.
/// </summary>
public sealed class VeteransTelegramGuard(VeteransTelegramOptions telegram) : IFeatureGuard
{
    public Task EnsureCanEnable(string key, CancellationToken ct = default)
    {
        if (key == VeteransFeatureKeys.TelegramBot && !telegram.StubAllowed)
            throw new AppException("veterans_telegram_bot_unavailable",
                "Адаптера Telegram-бота немає: бота ще не погоджено (Q-126). Публікуйте в Telegram вручну; тогл вмикається лише в Local і Testing (заглушка).", 409);
        return Task.CompletedTask;
    }
}

/// <summary>Хост не стартує з недопустимим адаптером Telegram (<see cref="VeteransTelegramOptions.Error"/>).</summary>
internal sealed class VeteransConfigurationCheck(VeteransTelegramOptions telegram) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Збірка генерує OpenAPI, запускаючи хост без конфігурації середовища (GetDocument.Insider).
        if (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider") return Task.CompletedTask;
        if (telegram.Error is { } error) throw new InvalidOperationException(error);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Замок під час увімкнення тоглу: Settings викликає <see cref="IFeatureGuard"/>, і без висновку <c>veterans.support</c> не вмикається (409).</summary>
internal sealed class VeteransFeatureGuard(VeteransApproval approval) : IFeatureGuard
{
    public Task EnsureCanEnable(string key, CancellationToken ct = default)
    {
        if (key == VeteransFeatureKeys.Support && !approval.Approved)
            throw new AppException("veterans_support_not_approved",
                "Персональний супровід потребує висновку юриста: вкажіть Veterans:PersonalSupport:Approval у конфігурації середовища (Q-127).", 409);
        if (key == VeteransFeatureKeys.MilitaryLink && !approval.MilitaryLinkApproved)
            throw new AppException("veterans_military_link_not_approved",
                "Підказки з військового обліку потребують окремого висновку юриста: вкажіть Veterans:MilitaryLink:Approval у конфігурації середовища (ADR-0020, Q-127).", 409);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Замок під час роботи: тогл міг бути ввімкнений раніше (до зміни конфігурації чи прямим записом у БД), тож кожна перевірка «супровід увімкнено»
/// в ендпоінтах, вхідних і джобах іде через цей шлюз. Без висновку юриста супровід поводиться як вимкнений, а в журнал раз на процес іде попередження.
/// </summary>
internal sealed class VeteransGate(
    IFeatureToggles toggles, VeteransApproval approval, VeteransTelegramOptions telegram, IMilitaryServiceFeed feed, ILogger<VeteransGate> logger)
{
    /// <summary>Модуль увімкнено (дописи PR 3: публічний зміст, юридичного замка немає).</summary>
    public Task<bool> IsModuleOn(CancellationToken ct) => toggles.IsEnabled(VeteransFeatureKeys.Module, ct);

    /// <summary>AI-моніторинг (PR 3): модуль і <c>veterans.monitoring</c>. ПД немає, юридичного замка немає.</summary>
    public async Task<bool> IsMonitoringOn(CancellationToken ct) =>
        await toggles.IsEnabled(VeteransFeatureKeys.Module, ct) && await toggles.IsEnabled(VeteransFeatureKeys.Monitoring, ct);

    /// <summary>Розсилка email і в застосунку учасникам реєстру: супровід (з юридичним замком) і <c>veterans.distribution</c>.</summary>
    public async Task<bool> IsDistributionOn(CancellationToken ct) => await IsSupportOn(ct) && await toggles.IsEnabled(VeteransFeatureKeys.Distribution, ct);

    /// <summary>
    /// Адаптер Telegram для нової публікації: <c>stub</c> лише з конфігурацією <c>stub</c>, у Local чи Testing і з тоглом <c>veterans.telegram-bot</c>; інакше
    /// <c>manual</c>. Тогл, увімкнений поза Local і Testing (напр. прямим записом у БД), не діє.
    /// </summary>
    public async Task<string> TelegramAdapter(CancellationToken ct) =>
        telegram.Adapter == Domain.PublicationAdapters.Stub && telegram.StubAllowed && await toggles.IsEnabled(VeteransFeatureKeys.TelegramBot, ct)
            ? Domain.PublicationAdapters.Stub
            : Domain.PublicationAdapters.Manual;

    private static int _warned;
    private static int _warnedLink;

    public async Task<bool> IsSupportOn(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(VeteransFeatureKeys.Module, ct) || !await toggles.IsEnabled(VeteransFeatureKeys.Support, ct)) return false;
        if (approval.Approved) return true;
        if (Interlocked.Exchange(ref _warned, 1) == 0)
            logger.LogWarning("Тогл {Key} увімкнено без {Approval}: персональний супровід працює як вимкнений", VeteransFeatureKeys.Support, VeteransApproval.ApprovalKey);
        return false;
    }

    public async Task<bool> IsRemindersOn(CancellationToken ct) => await IsSupportOn(ct) && await toggles.IsEnabled(VeteransFeatureKeys.Reminders, ct);

    /// <summary>
    /// Підказки з військового обліку: супровід, тогл <c>veterans.military-link</c>, висновок <c>Veterans:MilitaryLink:Approval</c> і доступна стрічка HR Admin
    /// (<see cref="IMilitaryServiceFeed.IsAvailable"/>: тогл <c>hr-military</c> з його юридичним замком). Вимкнений військовий облік ховає й збережені підказки:
    /// список, особа, прийняття, відхилення, вхідні й джоба поводяться як вимкнені.
    /// </summary>
    public async Task<bool> IsMilitaryLinkOn(CancellationToken ct)
    {
        if (!await IsSupportOn(ct) || !await toggles.IsEnabled(VeteransFeatureKeys.MilitaryLink, ct)) return false;
        if (!approval.MilitaryLinkApproved)
        {
            if (Interlocked.Exchange(ref _warnedLink, 1) == 0)
                logger.LogWarning("Тогл {Key} увімкнено без {Approval}: підказки з військового обліку працюють як вимкнені", VeteransFeatureKeys.MilitaryLink,
                    VeteransApproval.MilitaryLinkApprovalKey);
            return false;
        }
        return await feed.IsAvailable(ct);
    }
}

/// <summary>
/// Шифрування вільного тексту (SDR-0001): контекст <c>veterans.{таблиця}:{id}:{поле}</c> прив'язує шифр до запису й поля; шифр, перенесений в інше місце,
/// не розшифровується. БД бачить лише <c>v1:…</c>.
/// </summary>
internal sealed class VeteranCrypto(IFieldProtector protector)
{
    public static string CaseContext(Guid id, string field) => $"veterans.veteran_case:{id}:{field}";
    public static string RequestContext(Guid id, string field) => $"veterans.support_request:{id}:{field}";
    public static string EventContext(Guid id) => $"veterans.case_event:{id}:data";

    private string Protect(string? text, string context) => string.IsNullOrWhiteSpace(text) ? "" : protector.Protect(text.Trim(), context);

    private string Unprotect(string cipher, string context) => string.IsNullOrEmpty(cipher) ? "" : protector.Unprotect(cipher, context);

    public string DeliveryEmail(Guid caseId, string? email) => Protect(email, CaseContext(caseId, "delivery_email"));
    public string DeliveryEmail(VeteranCase c) => Unprotect(c.DeliveryEmail, CaseContext(c.Id, "delivery_email"));

    public string Title(Guid requestId, string? title) => Protect(title, RequestContext(requestId, "title"));
    public string Title(SupportRequest r) => Unprotect(r.Title, RequestContext(r.Id, "title"));
    public string ActionText(Guid requestId, string? text) => Protect(text, RequestContext(requestId, "next_action_text"));
    public string ActionText(SupportRequest r) => Unprotect(r.NextActionText, RequestContext(r.Id, "next_action_text"));
    public string ActionLabel(Guid requestId, string? label) => Protect(label, RequestContext(requestId, "next_action_assignee_label"));
    public string ActionLabel(SupportRequest r) => Unprotect(r.NextActionAssigneeLabel, RequestContext(r.Id, "next_action_assignee_label"));

    public string SealEvent(Guid eventId, EventData data) => protector.Protect(JsonSerializer.Serialize(data, JsonSerializerOptions.Web), EventContext(eventId));

    public EventData OpenEvent(CaseEvent e) =>
        string.IsNullOrEmpty(e.Data) ? new EventData(null, null) : JsonSerializer.Deserialize<EventData>(protector.Unprotect(e.Data, EventContext(e.Id)), JsonSerializerOptions.Web) ?? new EventData(null, null);
}

/// <summary>Вміст зашифрованого поля <c>case_event.data</c>: було/стало кодів і дат та текст нотатки; назв і текстів запитів тут немає.</summary>
public sealed record EventData(IReadOnlyList<VeteranChangeDto>? Changes, string? Note);

/// <summary>Області користувача й типові 404; права перевіряються до перевірок стану.</summary>
internal sealed class VeteransAccess(IDataScope scope, ICurrentUser user)
{
    public static NotFoundException CaseNotFound() => new("veteran_case_not_found", "Картку не знайдено.");
    public static NotFoundException RequestNotFound() => new("veteran_request_not_found", "Запит не знайдено.");
    public static NotFoundException PersonNotFound() => new("veteran_person_not_found", "Особу не знайдено.");

    public Guid Me => user.UserId ?? throw new ForbiddenException();
    public bool Has(string permission) => user.Has(permission);

    public Task<DepartmentScope> Read(CancellationToken ct) => scope.DepartmentIds(VeteransPermissionCodes.CaseRead, ct);
    public Task<DepartmentScope> Write(CancellationToken ct) => scope.DepartmentIds(VeteransPermissionCodes.CaseWrite, ct);
    public Task<DepartmentScope> Reveal(CancellationToken ct) => scope.DepartmentIds(VeteransPermissionCodes.CaseReveal, ct);
    public Task<DepartmentScope> Assign(CancellationToken ct) => scope.DepartmentIds(VeteransPermissionCodes.CaseAssign, ct);
    public Task<DepartmentScope> Suggestions(CancellationToken ct) => scope.DepartmentIds(VeteransPermissionCodes.SuggestionHandle, ct);
    public static NotFoundException SuggestionNotFound() => new("veteran_suggestion_not_found", "Підказку не знайдено.");
    public static NotFoundException SourceNotFound() => new("veteran_source_not_found", "Джерело не знайдено.");
    public static NotFoundException PostNotFound() => new("veteran_post_not_found", "Допис не знайдено.");
    public static NotFoundException PublicationNotFound() => new("veteran_publication_not_found", "Публікацію не знайдено.");

    /// <summary>Перетин двох областей (напр. <c>case.write</c> ∩ <c>case.reveal</c> для пошуку за ПІБ).</summary>
    public static DepartmentScope Intersect(DepartmentScope a, DepartmentScope b) => (a.Unrestricted, b.Unrestricted) switch
    {
        (true, true) => a,
        (true, false) => b,
        (false, true) => a,
        _ => new DepartmentScope(false, a.DepartmentIds.Where(b.DepartmentIds.Contains).ToHashSet(), false)
    };
}

/// <summary>
/// Ключ природного захисту повтору (ADR-0019, п. 7) у <c>created_with_key</c>: SHA-256 від користувача й <c>Idempotency-Key</c>. Простір ключів — користувач,
/// як у платформного сховища (<c>user:&lt;id&gt;</c>): той самий ключ іншого користувача на тій самій картці не поверне чужу нотатку чи запит. Сирий ключ у БД не потрапляє.
/// </summary>
internal static class VeteranKeys
{
    public static string? Of(Guid userId, string? key) =>
        key is null ? null : Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"user:{userId:N}:{key}")));
}

/// <summary>
/// Рядок <c>view</c> картки в журналі доступу (fail-closed: збій — 503 <c>access_log_unavailable</c>), не більше одного на картку в межах запиту: фільтр перед
/// платформним повтором і сам обробник не пишуть два рядки.
/// </summary>
internal sealed class VeteranAccessJournal(IAccessLog log)
{
    public const string CaseEntity = "veteran_case";
    private readonly HashSet<Guid> _viewed = [];

    public async Task View(Guid caseId, CancellationToken ct)
    {
        if (_viewed.Contains(caseId)) return;
        await log.Record(CaseEntity, caseId, AccessActions.View, ct);
        _viewed.Add(caseId);
    }
}

internal static class VeteranScopeFilter
{
    /// <summary>
    /// Картка без підрозділу (людина звільнилась, Org не знає місця) видима лише області «все». <paramref name="coordinator"/> — поточний користувач:
    /// власну картку (він її координатор) він бачить і веде й тоді, коли джоба синхронізації перенесла її в підрозділ поза його областю (керівник
    /// супроводу отримує вид вхідних <c>veterans.coordinator-out-of-scope</c> і передає картку). Без нього — лише область.
    /// </summary>
    public static IQueryable<VeteranCase> InScope(this IQueryable<VeteranCase> q, DepartmentScope s, Guid? coordinator = null)
    {
        if (s.Unrestricted) return q;
        var ids = s.DepartmentIds.ToList();
        if (coordinator is { } me) return q.Where(c => c.CoordinatorUserId == me || (c.DepartmentId != null && ids.Contains(c.DepartmentId.Value)));
        return q.Where(c => c.DepartmentId != null && ids.Contains(c.DepartmentId.Value));
    }

    /// <summary>Те саме для однієї картки в пам'яті: власна картка координатора або підрозділ в області.</summary>
    public static bool Allows(this DepartmentScope s, VeteranCase c, Guid me) => c.CoordinatorUserId == me || s.Allows(c.DepartmentId);

    public static bool Allows(this DepartmentScope s, Guid? departmentId) => s.Unrestricted || (departmentId is { } d && s.DepartmentIds.Contains(d));
}

/// <summary>Захищені курсори (строк дії, непідробні, прив'язані до користувача).</summary>
internal sealed class VeteranCursor(IDataProtectionProvider provider, ICurrentUser user)
{
    private ITimeLimitedDataProtector? _p;

    private ITimeLimitedDataProtector P => _p ??= provider.CreateProtector("veterans.cursor", (user.UserId ?? Guid.Empty).ToString("N")).ToTimeLimitedDataProtector();

    public string Protect<T>(T value) => P.Protect(JsonSerializer.Serialize(value, JsonSerializerOptions.Web), TimeSpan.FromHours(2));

    public T? Unprotect<T>(string? cursor) where T : class
    {
        if (string.IsNullOrEmpty(cursor)) return null;
        try { return JsonSerializer.Deserialize<T>(P.Unprotect(cursor), JsonSerializerOptions.Web); }
        catch (Exception) { throw new AppException("invalid_cursor", "Курсор недійсний або застарів.", 400); }
    }
}
