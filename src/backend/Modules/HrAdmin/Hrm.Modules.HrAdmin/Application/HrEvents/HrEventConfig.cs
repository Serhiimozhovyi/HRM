using System.Text.Json;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Platform.Features;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Налаштування кадрових подій (Settings, ADR-0006; «припущення — підтвердити», Q-205). Значення за замовчуванням у коді дублюються міграцією Settings;
/// відсутній чи зіпсований ключ — значення з коду.
/// </summary>
public static class HrEventSettings
{
    public const string SlaDays = "hr-events.sla-days";
    public const string DefaultSlaDays = """{"prepare":2,"onec":3,"docnet":3,"confirm":14}""";
    public const string LeadDays = "hr-events.lead-days";
    public const string DefaultLeadDays = """{"prepare":5,"onec":3,"docnet":1}""";
    public const string DocNetKinds = "hr-events.docnet-kinds";
    public const string DefaultDocNetKinds = """["hire","transfer","salary_change","dismissal"]""";
    public const string ConfirmKinds = "hr-events.confirm-kinds";
    public const string DefaultConfirmKinds = """["hire","transfer","dismissal"]""";
    public const string BatchMax = "hr-events.batch-max";
    public const int DefaultBatchMax = 200;

    /// <summary>Невдалі спроби адаптера 1С/DocNet поспіль, після яких крок стає <c>failed</c> (PR 3).</summary>
    public const string AdapterMaxAttempts = "hr-events.adapter-max-attempts";
    public const int DefaultAdapterMaxAttempts = 5;

    /// <summary>
    /// Скільки календарних днів крок може чекати системи, що відповідає «ще обробляється» (<c>accepted</c> на опитування), від останньої передачі; далі —
    /// <c>failed</c> з <c>adapter_wait_timeout</c> і вхідною дією кадровику (рев'ю PR 3). Межі 1–60.
    /// </summary>
    public const string AdapterWaitDays = "hr-events.adapter-wait-days";
    public const int DefaultAdapterWaitDays = 5;

    /// <summary>Стрічка Onboarding: справи з датою, старшою за стільки днів, не відкривають подій (PR 4; ключ спільний з Onboarding).</summary>
    public const string SyncLookbackDays = HrEventFeedSettings.SyncLookbackDays;
    public const int DefaultSyncLookbackDays = HrEventFeedSettings.DefaultSyncLookbackDays;

    /// <summary>
    /// Ретенція (PR 4, «припущення — підтвердити», Q-208): закриті події, старші за стільки днів, знеособлюються; рядки журналу обмінів, старші за
    /// стільки днів, видаляються.
    /// </summary>
    public const string RetentionDays = "hr-events.retention-days";
    public const int DefaultRetentionDays = 1095;

    /// <summary>Скільки робочих днів має ІТ на зміну доступів після дати переведення (або реєстрації наказу, якщо вона пізніша).</summary>
    public const string AccessDays = "hr-events.access-days";
    public const int DefaultAccessDays = 1;

    /// <summary>Успішні опитування адаптера (<c>poll</c>, <c>ok</c>) — найчастіші рядки журналу обмінів — видаляються раніше: через 90 днів.</summary>
    public const int PollRetentionDays = 90;

    /// <summary>Вікно приєднання справи Onboarding до ручної події: та сама особа й вид з датою ±30 днів.</summary>
    public const int AttachWindowDays = 30;

    /// <summary>Джерело, старше за добу, дає подію наздоганяння (<c>backfilled</c>): без повідомлень про прострочення.</summary>
    public static readonly TimeSpan BackfillAge = TimeSpan.FromHours(24);

    /// <summary>«Оновити зараз» — не частіше ніж раз на 60 секунд.</summary>
    public const int ManualSyncPauseSeconds = 60;

    /// <summary>Вікно дубля ручної події: та сама особа й вид з датою ±30 днів.</summary>
    public const int DuplicateWindowDays = 30;

    /// <summary>Верхня межа днів у <c>sla-days</c> і <c>lead-days</c> (більші значення ігноруються як зіпсовані).</summary>
    public const int MaxDays = 120;

    /// <summary>Усі налаштування кадрових подій (PR 1, PR 3, PR 4): ключ → значення за замовчуванням (для міграції Settings і тестів сіду).</summary>
    public static IReadOnlyDictionary<string, string> Defaults() => new Dictionary<string, string>
    {
        [SlaDays] = DefaultSlaDays, [LeadDays] = DefaultLeadDays, [DocNetKinds] = DefaultDocNetKinds, [ConfirmKinds] = DefaultConfirmKinds,
        [BatchMax] = DefaultBatchMax.ToString(System.Globalization.CultureInfo.InvariantCulture),
        [AdapterMaxAttempts] = DefaultAdapterMaxAttempts.ToString(System.Globalization.CultureInfo.InvariantCulture),
        [AdapterWaitDays] = DefaultAdapterWaitDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
        [SyncLookbackDays] = DefaultSyncLookbackDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
        [RetentionDays] = DefaultRetentionDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
        [AccessDays] = DefaultAccessDays.ToString(System.Globalization.CultureInfo.InvariantCulture)
    };

    /// <summary>JSON «крок → робочі дні»: невідомі кроки й значення поза 0..<see cref="MaxDays"/> ігноруються, бракує ключа — значення з коду.</summary>
    public static IReadOnlyDictionary<string, int> ParseDays(string? json, IReadOnlyDictionary<string, int> fallback)
    {
        var result = new Dictionary<string, int>(fallback);
        try
        {
            if (string.IsNullOrWhiteSpace(json) || JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json) is not { } parsed) return result;
            foreach (var (key, value) in parsed)
                if (fallback.ContainsKey(key) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var days) && days is >= 0 and <= MaxDays)
                    result[key] = days;
        }
        catch (JsonException) { /* зіпсований ключ — значення з коду */ }
        return result;
    }

    /// <summary>JSON-масив видів: лише відомі види; зіпсований — значення з коду.</summary>
    public static IReadOnlyList<string> ParseKinds(string? json, IReadOnlyList<string> fallback)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json) || JsonSerializer.Deserialize<List<string>>(json) is not { } parsed) return fallback;
            return parsed.Where(HrEventKinds.All.Contains).Distinct().ToList();
        }
        catch (JsonException) { return fallback; }
    }
}

/// <summary>Знімок налаштувань на дію чи запуск джоби.</summary>
public sealed record HrEventConfig(HrEventTerms Terms, IReadOnlyList<string> DocNetKinds, IReadOnlyList<string> ConfirmKinds, int BatchMax)
{
    public static readonly HrEventConfig Default = new(HrEventTerms.Default, HrEventCatalog.DefaultDocNetKinds, HrEventCatalog.DefaultConfirmKinds, HrEventSettings.DefaultBatchMax);

    public IReadOnlyList<string> StepsFor(string kind) => HrEventCatalog.StepsFor(kind, DocNetKinds, ConfirmKinds);

    public static async Task<HrEventConfig> Load(ISettings settings, CancellationToken ct)
    {
        var sla = HrEventSettings.ParseDays(await settings.Get(HrEventSettings.SlaDays, HrEventSettings.DefaultSlaDays, ct), HrEventTerms.DefaultSla);
        var lead = HrEventSettings.ParseDays(await settings.Get(HrEventSettings.LeadDays, HrEventSettings.DefaultLeadDays, ct), HrEventTerms.DefaultLead);
        var docnet = HrEventSettings.ParseKinds(await settings.Get(HrEventSettings.DocNetKinds, HrEventSettings.DefaultDocNetKinds, ct), HrEventCatalog.DefaultDocNetKinds);
        var confirm = HrEventSettings.ParseKinds(await settings.Get(HrEventSettings.ConfirmKinds, HrEventSettings.DefaultConfirmKinds, ct), HrEventCatalog.DefaultConfirmKinds);
        var batch = Math.Clamp(await settings.Get(HrEventSettings.BatchMax, HrEventSettings.DefaultBatchMax, ct), 1, 1000);
        var access = Math.Clamp(await settings.Get(HrEventSettings.AccessDays, HrEventSettings.DefaultAccessDays, ct), 0, HrEventSettings.MaxDays);
        return new HrEventConfig(new HrEventTerms(sla, lead) { AccessDays = access }, docnet, confirm, batch);
    }
}
