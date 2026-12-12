using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.Extensions.Hosting;

namespace Hrm.Modules.HrAdmin.Application;

// ---- Кадрові події, PR 3: порти 1С і DocNet (ADR-0025, ADR-0011), адаптери manual і stub, пакет наказу ----
// Порти внутрішні для HR Admin (не в Contracts): інші модулі наказів не пишуть (архітектурний тест Hr_event_ports_are_internal_to_hr_admin).

/// <summary>Відповідь адаптера: <c>manual_required</c>, <c>accepted</c>, <c>registered</c>, <c>rejected</c>, <c>failed</c>.</summary>
public sealed record ExchangeResult(string Status, string? ExternalRef, string? Reference, DateOnly? ReferenceDate, string? ErrorCode)
{
    public static readonly ExchangeResult ManualRequired = new(ExchangeStatuses.ManualRequired, null, null, null, null);
}

public static class ExchangeStatuses
{
    public const string ManualRequired = "manual_required";
    public const string Accepted = "accepted";
    public const string Registered = "registered";
    public const string Rejected = "rejected";
    public const string Failed = "failed";
}

/// <summary>Спільна форма портів: назва адаптера, передача пакета (<see cref="Submit"/>) і опитування стану (<see cref="Poll"/>).</summary>
internal interface IHrEventAdapter
{
    /// <summary><c>manual</c>, <c>stub</c> або зарезервовані <c>onec</c> / <c>docnet</c>.</summary>
    string Name { get; }

    /// <summary>
    /// Передає пакет. <paramref name="idempotencyKey"/> — ключ спроби (<see cref="HrEventAdapterRules.SubmitKey"/>: подія, крок, момент активації, повтори):
    /// той самий ключ приходить, якщо попередній виклик пройшов, а збереження результату в HRM — ні. Адаптер зобов'язаний дедуплікувати за ним (повернути
    /// результат першої передачі, а не створити другий наказ) — ADR-0025, «Зміни після рев'ю PR 3».
    /// </summary>
    Task<ExchangeResult> Submit(HrOrderPackage package, string idempotencyKey, CancellationToken ct);

    Task<ExchangeResult> Poll(string externalRef, CancellationToken ct);
}

/// <summary>Запис наказу в 1С (ADR-0008, етап 2). Адаптери: <c>manual</c> (пакет + позначка), <c>stub</c> (лише Local, CI, Testing); <c>onec</c> зарезервовано.</summary>
internal interface IOneCWriter : IHrEventAdapter;

/// <summary>Картка документа в DocNet. Адаптери: <c>manual</c>, <c>stub</c>; <c>docnet</c> зарезервовано.</summary>
internal interface IDocNetGateway : IHrEventAdapter;

/// <summary>Ручний адаптер (за замовчуванням): пакет вивантажує кадровик, крок чекає ручної позначки.</summary>
internal sealed class ManualOneCWriter : IOneCWriter
{
    public string Name => HrEventAdapters.Manual;
    public Task<ExchangeResult> Submit(HrOrderPackage package, string idempotencyKey, CancellationToken ct) => Task.FromResult(ExchangeResult.ManualRequired);
    public Task<ExchangeResult> Poll(string externalRef, CancellationToken ct) => Task.FromResult(ExchangeResult.ManualRequired);
}

internal sealed class ManualDocNetGateway : IDocNetGateway
{
    public string Name => HrEventAdapters.Manual;
    public Task<ExchangeResult> Submit(HrOrderPackage package, string idempotencyKey, CancellationToken ct) => Task.FromResult(ExchangeResult.ManualRequired);
    public Task<ExchangeResult> Poll(string externalRef, CancellationToken ct) => Task.FromResult(ExchangeResult.ManualRequired);
}

/// <summary>
/// Заглушка (лише Local, CI, Testing і з <c>HrAdmin:HrEvents:AllowStub=true</c>): <c>Submit</c> → <c>accepted</c> з <c>STUB-{номер}</c>, перший <c>Poll</c> →
/// <c>registered</c> з вигаданим номером документа й датою «сьогодні»; id з префіксом <c>STUB-FAIL</c> — тимчасовий збій (<c>failed</c>), <c>STUB-WAIT</c> —
/// «ще обробляється» (<c>accepted</c>), невідомий id — відмова (<c>rejected</c>). Передачі дедуплікуються за ключем (<see cref="HrEventStubLedger"/>).
/// </summary>
internal abstract class StubHrEventAdapter(TimeProvider time, HrEventStubLedger ledger, string referencePattern) : IHrEventAdapter
{
    private const string Prefix = "STUB-";
    private const string FailPrefix = "STUB-FAIL";
    private const string WaitPrefix = "STUB-WAIT";

    public string Name => HrEventAdapters.Stub;

    public Task<ExchangeResult> Submit(HrOrderPackage package, string idempotencyKey, CancellationToken ct)
    {
        var item = package.Items.Single();
        return Task.FromResult(ledger.Submit(idempotencyKey, () => new ExchangeResult(ExchangeStatuses.Accepted, Prefix + Digits(item.Number), null, null, null)));
    }

    public Task<ExchangeResult> Poll(string externalRef, CancellationToken ct)
    {
        // Вигаданий «недоступний сервіс» для перевірки повторів: id з префіксом STUB-FAIL дає тимчасовий збій, STUB-WAIT — «ще обробляється».
        if (externalRef.StartsWith(FailPrefix, StringComparison.Ordinal))
            return Task.FromResult(new ExchangeResult(ExchangeStatuses.Failed, externalRef, null, null, "stub_unavailable"));
        if (externalRef.StartsWith(WaitPrefix, StringComparison.Ordinal))
            return Task.FromResult(new ExchangeResult(ExchangeStatuses.Accepted, externalRef, null, null, null));
        if (!externalRef.StartsWith(Prefix, StringComparison.Ordinal) || externalRef.Length == Prefix.Length)
            return Task.FromResult(new ExchangeResult(ExchangeStatuses.Rejected, externalRef, null, null, "stub_unknown_ref"));
        var number = externalRef[Prefix.Length..];
        return Task.FromResult(new ExchangeResult(ExchangeStatuses.Registered, externalRef, string.Format(System.Globalization.CultureInfo.InvariantCulture, referencePattern, number),
            Kyiv.Today(time), null));
    }

    private static string Digits(string number)
    {
        var digits = new string(number.Where(char.IsAsciiDigit).ToArray()).TrimStart('0');
        return digits.Length == 0 ? "0" : digits;
    }
}

internal sealed class StubOneCWriter(TimeProvider time, HrEventStubLedger ledger) : StubHrEventAdapter(time, ledger, "{0}-к"), IOneCWriter;

internal sealed class StubDocNetGateway(TimeProvider time, HrEventStubLedger ledger) : StubHrEventAdapter(time, ledger, "DN-{0}"), IDocNetGateway;

/// <summary>
/// Пам'ять передач заглушки (singleton процесу): той самий ключ ідемпотентності — той самий результат без другої «передачі». Так має поводитись і справжній
/// адаптер (на боці 1С/DocNet чи у власній таблиці), див. <see cref="IHrEventAdapter.Submit"/>.
/// </summary>
public sealed class HrEventStubLedger
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ExchangeResult> _submitted = new(StringComparer.Ordinal);
    private int _created;

    /// <summary>Скільки разів заглушка справді «передала» пакет (без повторів за ключем).</summary>
    public int Created => Volatile.Read(ref _created);

    public ExchangeResult Submit(string idempotencyKey, Func<ExchangeResult> create)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        return _submitted.GetOrAdd(idempotencyKey, _ =>
        {
            Interlocked.Increment(ref _created);
            return create();
        });
    }
}

/// <summary>
/// Правила циклу адаптера (TDD «Порти 1С і DocNet», «Зміни після рев'ю PR 3»): ключ ідемпотентності передачі й розбір відповіді до змін події.
/// </summary>
public static class HrEventAdapterRules
{
    /// <summary>Прийнято без id у зовнішній системі: опитувати нічого — крок <c>failed</c>.</summary>
    public const string NoRef = "adapter_no_ref";

    /// <summary>Система довше за <c>hr-events.adapter-wait-days</c> відповідає «ще обробляється» — крок <c>failed</c>.</summary>
    public const string WaitTimeout = "adapter_wait_timeout";

    /// <summary>
    /// Ключ передачі: подія, крок, момент активації кроку (тіки UTC) і кількість повернень кроку з цієї активації. Повтор збереження після збою дає той
    /// самий ключ (адаптер поверне першу передачу); повернення кроку кадровиком (<c>retry</c>, <c>reopen</c>) — новий.
    /// </summary>
    public static string SubmitKey(Guid eventId, string step, DateTimeOffset activatedAt, int reopenedSinceActivation) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{eventId:N}:{step}:{activatedAt.UtcTicks}:{reopenedSinceActivation}");

    /// <summary>Що робити з відповіддю: <see cref="HrEventAdapterVerdict"/> (нічого, чекати, зареєстровано, збій — тимчасовий чи кінцевий).</summary>
    public static HrEventAdapterVerdict Classify(string operation, ExchangeResult result, DateTimeOffset? waitingSince, DateTimeOffset now, int waitDays)
    {
        switch (result.Status)
        {
            case ExchangeStatuses.ManualRequired:
                return HrEventAdapterVerdict.None;
            case ExchangeStatuses.Accepted when operation == HrEventExchangeOperations.Submit:
                return string.IsNullOrWhiteSpace(result.ExternalRef) ? HrEventAdapterVerdict.Fail(NoRef, true) : HrEventAdapterVerdict.Accept;
            case ExchangeStatuses.Accepted:
                // «Ще обробляється» — чекаємо, але не довше за межу: інакше крок висів би в waiting_adapter без вхідної дії.
                return waitingSince is { } since && now - since > TimeSpan.FromDays(waitDays) ? HrEventAdapterVerdict.Fail(WaitTimeout, true) : HrEventAdapterVerdict.Wait;
            case ExchangeStatuses.Registered:
                return HrEventAdapterVerdict.Register;
            case ExchangeStatuses.Rejected:
                return HrEventAdapterVerdict.Fail(result.ErrorCode ?? "rejected", true);
            default:
                return HrEventAdapterVerdict.Fail(result.ErrorCode ?? "failed", false);
        }
    }
}

/// <summary>Рішення щодо відповіді адаптера: <see cref="Kind"/> — <c>none</c>, <c>accept</c>, <c>wait</c>, <c>register</c>, <c>fail</c>.</summary>
public sealed record HrEventAdapterVerdict(string Kind, string? Error, bool Terminal)
{
    public static readonly HrEventAdapterVerdict None = new("none", null, false);
    public static readonly HrEventAdapterVerdict Accept = new("accept", null, false);
    public static readonly HrEventAdapterVerdict Wait = new("wait", null, false);
    public static readonly HrEventAdapterVerdict Register = new("register", null, false);
    public static HrEventAdapterVerdict Fail(string error, bool terminal) => new("fail", error, terminal);
}

/// <summary>Вибір адаптера (лише конфігурація: <c>HrAdmin:HrEvents:OneCAdapter</c>, <c>DocNetAdapter</c>; <c>manual</c> за замовчуванням) і його перевірка.</summary>
public static class HrEventAdapters
{
    public const string Manual = "manual";
    public const string Stub = "stub";

    /// <summary>Зарезервовані імена справжніх адаптерів: поки не реалізовано, хост із ними не стартує.</summary>
    public const string OneC = "onec";

    public const string DocNet = "docnet";

    public const string OneCKey = "HrAdmin:HrEvents:OneCAdapter";
    public const string DocNetKey = "HrAdmin:HrEvents:DocNetAdapter";
    public const string AllowStubKey = "HrAdmin:HrEvents:AllowStub";

    public static IReadOnlyList<string> StubEnvironments => MilitaryAdapters.StubEnvironments;

    public static string Configured(IConfiguration configuration, string system)
    {
        var value = (configuration[system == HrEventSystems.DocNet ? DocNetKey : OneCKey] ?? "").Trim().ToLowerInvariant();
        return value.Length == 0 ? Manual : value;
    }

    public static bool AllowStubFlag(IConfiguration configuration) =>
        string.Equals(configuration[AllowStubKey]?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Конфігурація адаптерів: <c>stub</c> поза Local/CI/Testing чи без <c>AllowStub=true</c> — помилка (вигадані номери наказів не повинні потрапити в робоче
    /// середовище); <c>onec</c> / <c>docnet</c> — «адаптер ще не реалізовано»; невідоме ім'я — помилка.
    /// </summary>
    public static void Validate(string oneC, string docNet, string environment, bool allowStubFlag)
    {
        Check(OneCKey, oneC, OneC, environment, allowStubFlag);
        Check(DocNetKey, docNet, DocNet, environment, allowStubFlag);
    }

    private static void Check(string key, string adapter, string reserved, string environment, bool allowStubFlag)
    {
        switch (adapter)
        {
            case Manual:
                return;
            case Stub:
                if (!allowStubFlag || !StubEnvironments.Contains(environment, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        $"{key}=stub дозволений лише в середовищах {string.Join(", ", StubEnvironments)} і з {AllowStubKey}=true (зараз: середовище «{environment}», {AllowStubKey}={(allowStubFlag ? "true" : "false")}): вигадані номери наказів не повинні потрапити в робоче середовище.");
                return;
            default:
                if (adapter == reserved || adapter is OneC or DocNet)
                    throw new InvalidOperationException($"{key}={adapter}: адаптер ще не реалізовано (Q-11, Q-206); лишається manual — пакет і ручна позначка.");
                throw new InvalidOperationException($"{key}: невідомий адаптер «{adapter}» (manual або stub).");
        }
    }
}

/// <summary>Перевірка старту (Web і Worker), як <see cref="MilitaryAdapterStartupCheck"/>: хост не стартує із забороненим чи нереалізованим адаптером.</summary>
public sealed class HrEventAdapterStartupCheck(IConfiguration configuration, IHostEnvironment environment) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        HrEventAdapters.Validate(HrEventAdapters.Configured(configuration, HrEventSystems.OneC), HrEventAdapters.Configured(configuration, HrEventSystems.DocNet),
            environment.EnvironmentName, HrEventAdapters.AllowStubFlag(configuration));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Замок під час увімкнення <c>hr-events</c> (Settings викликає <see cref="IFeatureGuard"/>): налаштований адаптер 1С чи DocNet має бути зареєстрований у
/// процесі, інакше 409 <c>hr_event_adapter_unavailable</c>.
/// </summary>
internal sealed class HrEventFeatureGuard(IEnumerable<IOneCWriter> writers, IEnumerable<IDocNetGateway> gateways, IConfiguration configuration) : IFeatureGuard
{
    public Task EnsureCanEnable(string key, CancellationToken ct = default)
    {
        if (key != HrEventFeatureKeys.Module) return Task.CompletedTask;
        var oneC = HrEventAdapters.Configured(configuration, HrEventSystems.OneC);
        var docNet = HrEventAdapters.Configured(configuration, HrEventSystems.DocNet);
        if (writers.All(w => w.Name != oneC))
            throw new AppException("hr_event_adapter_unavailable", $"Адаптер 1С «{oneC}» недоступний у цьому середовищі: кадрові події ввімкнути не можна.", 409);
        if (gateways.All(g => g.Name != docNet))
            throw new AppException("hr_event_adapter_unavailable", $"Адаптер DocNet «{docNet}» недоступний у цьому середовищі: кадрові події ввімкнути не можна.", 409);
        return Task.CompletedTask;
    }
}

/// <summary>Налаштовані адаптери 1С і DocNet цього процесу (за іменем з конфігурації).</summary>
internal sealed class HrEventAdapterSet(IEnumerable<IOneCWriter> writers, IEnumerable<IDocNetGateway> gateways, IConfiguration configuration)
{
    public string Name(string system) => HrEventAdapters.Configured(configuration, system);

    /// <summary>Адаптер системи; null — налаштований адаптер не зареєстровано (замок старту не дав би до цього дійти).</summary>
    public IHrEventAdapter? For(string system)
    {
        var name = Name(system);
        return system == HrEventSystems.DocNet ? gateways.FirstOrDefault(g => g.Name == name) : writers.FirstOrDefault(w => w.Name == name);
    }

    /// <summary>Системи, де працює не ручний адаптер (фаза <c>adapters</c> джоби <c>hr-events-sync</c>).</summary>
    public IReadOnlyList<string> Automated() => HrEventSystems.All.Where(s => Name(s) != HrEventAdapters.Manual).ToList();
}

// ---- Пакет наказу ----

/// <summary>
/// Пакет наказу для 1С чи картки DocNet (TDD «Пакет наказу»): той самий DTO для файлу й адаптерів. Колонки наші, назви близькі до реквізитів ЗУП
/// («припущення — підтвердити», Q-206). Оклад — лише з <c>hradmin.hr-event.pay</c>; без нього колонки немає (<see cref="SalaryHidden"/>).
/// </summary>
public sealed record HrOrderPackage(string System, DateTimeOffset ExportedAt, bool SalaryHidden, IReadOnlyList<HrOrderPackageItem> Items);

/// <summary>Рядок пакета: подія, особа (ключ 1С і ПІБ з Org), поточне й нове місце, наказ і (для переведення й зміни окладу) новий оклад.</summary>
public sealed record HrOrderPackageItem(
    Guid EventId, string Number, string Kind, string KindName, DateOnly EffectiveDate, DateOnly? TemporaryUntil, DateOnly? LastDay, Guid? PersonId,
    string? PersonSource, string? PersonExtRef, string? PersonName, bool PersonRegistered, Guid? EmploymentId, Guid DepartmentId, string? DepartmentName,
    string? PositionName, Guid? TargetDepartmentId, string? TargetDepartmentName, Guid? TargetPositionId, string? TargetPositionName, Guid? StaffingUnitId,
    string? OrderNumber, DateOnly? OrderDate, [property: Sensitive] decimal? NewSalary, bool SalaryHidden)
{
    // Автоматичний ToString запису надрукував би ПІБ і оклад.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("EventId = ").Append(EventId);
        return true;
    }
}

/// <summary>Файли пакета: <c>.json</c> і <c>.xlsx</c> (ClosedXML). Генеруються в пам'яті й не зберігаються (TDD «Безпека»).</summary>
public static class HrOrderPackageFiles
{
    public const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const string JsonContentType = "application/json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static string? Date(DateOnly? d) => d?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public static byte[] ToJson(HrOrderPackage p)
    {
        var items = new JsonArray();
        foreach (var i in p.Items)
        {
            var item = new JsonObject
            {
                ["event_id"] = i.EventId, ["number"] = i.Number, ["kind"] = i.Kind, ["kind_name"] = i.KindName, ["effective_date"] = Date(i.EffectiveDate),
                ["temporary_until"] = Date(i.TemporaryUntil), ["last_day"] = Date(i.LastDay),
                ["person"] = new JsonObject
                {
                    ["person_id"] = i.PersonId, ["source"] = i.PersonSource, ["ext_ref"] = i.PersonExtRef, ["full_name"] = i.PersonName,
                    ["person_registered"] = i.PersonRegistered
                },
                ["current"] = new JsonObject
                {
                    ["employment_id"] = i.EmploymentId, ["department_id"] = i.DepartmentId, ["department"] = i.DepartmentName, ["position"] = i.PositionName
                },
                ["target"] = new JsonObject
                {
                    ["department_id"] = i.TargetDepartmentId, ["department"] = i.TargetDepartmentName, ["position_id"] = i.TargetPositionId,
                    ["position"] = i.TargetPositionName, ["staffing_unit_id"] = i.StaffingUnitId
                },
                ["order"] = new JsonObject { ["number"] = i.OrderNumber, ["date"] = Date(i.OrderDate) }
            };
            if (!p.SalaryHidden)
            {
                item["new_salary"] = i.NewSalary;
                item["salary_hidden"] = i.SalaryHidden;
            }
            items.Add(item);
        }
        var root = new JsonObject
        {
            ["system"] = p.System, ["exported_at"] = p.ExportedAt, ["count"] = p.Items.Count, ["salary_hidden"] = p.SalaryHidden, ["items"] = items
        };
        return JsonSerializer.SerializeToUtf8Bytes(root, JsonOptions);
    }

    /// <summary>
    /// Назви колонок (порядок колонок файлу). «Оклад приховано» (так/ні) — завжди: «так», коли сума для рядка є, але файл чи рядок без дозволу pay.
    /// Колонка «Новий оклад» — лише без <see cref="HrOrderPackage.SalaryHidden"/>.
    /// </summary>
    public static IReadOnlyList<string> Headers(bool salaryHidden)
    {
        var headers = new List<string>
        {
            "Номер події", "Вид наказу", "Дата набрання чинності", "Тимчасово до", "Останній день роботи", "Джерело особи", "Код фізособи (1С)", "ПІБ",
            "Фізособа в 1С", "Поточний підрозділ", "Поточна посада", "Новий підрозділ", "Нова посада", "Штатна одиниця (HRM)", "Номер наказу", "Дата наказу",
            "Оклад приховано"
        };
        if (!salaryHidden) headers.Add("Новий оклад");
        return headers;
    }

    public static byte[] ToXlsx(HrOrderPackage p)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet(p.System == HrEventSystems.DocNet ? "DocNet" : "Накази 1С");
        var headers = Headers(p.SalaryHidden);
        for (var c = 0; c < headers.Count; c++) sheet.Cell(1, c + 1).Value = headers[c];
        var row = 2;
        foreach (var i in p.Items)
        {
            var values = new List<XLCellValue>
            {
                i.Number, i.KindName, Cell(i.EffectiveDate), Cell(i.TemporaryUntil), Cell(i.LastDay), i.PersonSource ?? "", i.PersonExtRef ?? "", i.PersonName ?? "",
                i.PersonRegistered ? "так" : "ні", i.DepartmentName ?? "", i.PositionName ?? "", i.TargetDepartmentName ?? "", i.TargetPositionName ?? "",
                i.StaffingUnitId?.ToString() ?? "", i.OrderNumber ?? "", Cell(i.OrderDate), i.SalaryHidden ? "так" : "ні"
            };
            // Рядки пишемо як значення (XLCellValue з string — текст), а не FormulaA1: ПІБ чи назва з «=», «+», «-», «@» на початку не стає формулою.
            if (!p.SalaryHidden) values.Add(i.NewSalary is { } salary ? salary : Blank.Value);
            for (var c = 0; c < values.Count; c++) sheet.Cell(row, c + 1).Value = values[c];
            row++;
        }
        sheet.Row(1).Style.Font.Bold = true;
        sheet.Columns().AdjustToContents();
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static XLCellValue Cell(DateOnly? d) => d is { } v ? v.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : Blank.Value;
}
