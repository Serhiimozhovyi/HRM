using System.Globalization;
using System.Text;
using Hrm.Modules.HrAdmin.Domain;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Рядок знімка військового обліку від адаптера (TDD «Порт IMilitarySource»). Звання, ВОС, номери військово-облікових документів і категорію
/// придатності не імпортуємо (мінімізація, SDR-0001). <c>Deferred = null</c> — джерело про відстрочку не каже: записане лишається. Номер рядка (0 для адаптерів без рядків) лише для помилок у звіті.
/// </summary>
public sealed record MilitaryRow(
    string ExtRef, string PersonExtRef, string RegistrationStatus, string ServiceStatus, bool Reserved, DateOnly? ReservedFrom, DateOnly? ReservedUntil,
    DateOnly? MobilizedOn, DateOnly? DemobilizedOn, string? Tcc, string? ReservationRef, bool? Deferred = null, DateOnly? DeferredUntil = null)
{
    public int Row { get; init; }
}

/// <summary>Помилка рядка: номер, ext_ref і код. Значень полів немає (звіт, журнал імпорту й логи їх не містять).</summary>
public sealed record MilitaryError(int Row, string ExtRef, string Code);

/// <summary>Повний знімок джерела. <see cref="ParseErrors"/> — помилки розбору (дата, перелік, булеве), рядки з ними в знімок не входять, але їхні ext_ref не знімаються.</summary>
public sealed record MilitaryBatch(IReadOnlyList<MilitaryRow> Rows, IReadOnlyList<MilitaryError>? ParseErrors = null)
{
    public IReadOnlyList<MilitaryError> Errors => ParseErrors ?? [];
}

/// <summary>
/// Порт джерела військового обліку (ADR-0017, ADR-0011): файл, заглушка й 1С віддають <see cref="MilitaryBatch"/>, а записує його один
/// <c>MilitaryBatchApplier</c>. Внутрішній порт HR Admin: у Contracts його немає.
/// </summary>
internal interface IMilitarySource
{
    /// <summary>Ім'я адаптера в конфігурації <c>HrAdmin:Military:Adapter</c> (<c>stub</c>, <c>onec</c>).</summary>
    string Name { get; }

    /// <summary>Джерело осіб Org (<c>org.person.source</c>), до яких належать записи.</summary>
    string Source { get; }

    Task<MilitaryBatch> Fetch(CancellationToken ct);
}

public static class MilitaryErrorCodes
{
    public const string MissingExtRef = "missing_ext_ref";
    public const string DuplicateExtRef = "duplicate_ext_ref";
    public const string BadRegistrationStatus = "bad_registration_status";
    public const string BadServiceStatus = "bad_service_status";
    public const string BadReserved = "bad_reserved";
    public const string BadDeferred = "bad_deferred";
    public const string BadDate = "bad_date";
    public const string ReservedUntilRequired = "reserved_until_required";
    public const string DemobilizedBeforeMobilized = "demobilized_before_mobilized";
    public const string PersonNotFound = "person_not_found";
    public const string MissingPerson = "missing_person_ext_ref";
}

/// <summary>Перевірка рядка знімка за переліками й датами (без звернення до БД). Повертає код першої помилки або null.</summary>
public static class MilitaryRowValidator
{
    public static string? Validate(MilitaryRow row)
    {
        if (row.ExtRef.Length == 0) return MilitaryErrorCodes.MissingExtRef;
        if (row.PersonExtRef.Length == 0) return MilitaryErrorCodes.MissingPerson;
        if (!RegistrationStatuses.All.Contains(row.RegistrationStatus)) return MilitaryErrorCodes.BadRegistrationStatus;
        if (!ServiceStatuses.All.Contains(row.ServiceStatus)) return MilitaryErrorCodes.BadServiceStatus;
        if (row.Reserved && row.ReservedUntil is null) return MilitaryErrorCodes.ReservedUntilRequired;
        if (row.MobilizedOn is { } m && row.DemobilizedOn is { } d && d < m) return MilitaryErrorCodes.DemobilizedBeforeMobilized;
        return null;
    }

    /// <summary>Булеве поле файлу: «так»/«ні» (і yes/no, true/false, 1/0); порожнє — «ні».</summary>
    public static bool TryYesNo(string? text, out bool value)
    {
        switch ((text ?? "").Trim().ToLowerInvariant())
        {
            case "так" or "yes" or "true" or "1" or "y": value = true; return true;
            case "" or "ні" or "no" or "false" or "0" or "n": value = false; return true;
            default: value = false; return false;
        }
    }

    public static bool TryDate(string? text, out DateOnly? value)
    {
        value = null;
        var t = (text ?? "").Trim();
        if (t.Length == 0) return true;
        string[] formats = ["yyyy-MM-dd", "dd.MM.yyyy", "yyyy-MM-ddTHH:mm:ss"];
        if (!DateTime.TryParseExact(t, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return false;
        value = DateOnly.FromDateTime(parsed);
        return true;
    }
}

/// <summary>Імена адаптерів і середовища, у яких дозволена заглушка (логіка та сама, що в <c>AbsenceAdapters</c>).</summary>
public static class MilitaryAdapters
{
    public const string Stub = "stub";
    public const string OneC = "onec";
    public const string File = "file";

    public static readonly IReadOnlyList<string> StubEnvironments = ["Local", "CI", "Testing"];

    public static bool AllowStubFlag(IConfiguration configuration) =>
        string.Equals(configuration["HrAdmin:Military:AllowStub"]?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    public static bool StubAllowed(string environment, bool allowStubFlag = false) =>
        allowStubFlag && StubEnvironments.Contains(environment, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Перевірка конфігурації. Заглушка поза Local/CI/Testing чи без <c>HrAdmin:Military:AllowStub=true</c> — помилка (вигадані дані не повинні
    /// потрапити в робоче середовище); невідомий адаптер — помилка; <c>onec</c> поки не реалізовано (помилка, якщо синхронізацію ввімкнено).
    /// </summary>
    public static void Validate(string? adapter, string environment, bool syncEnabled, bool allowStubFlag = false)
    {
        if (string.IsNullOrWhiteSpace(adapter)) return;
        switch (adapter.Trim().ToLowerInvariant())
        {
            case Stub:
                if (!StubAllowed(environment, allowStubFlag))
                    throw new InvalidOperationException(
                        $"HrAdmin:Military:Adapter=stub дозволений лише в середовищах {string.Join(", ", StubEnvironments)} і з HrAdmin:Military:AllowStub=true (є лише в конфігурації Local і Testing), а не в «{environment}»: вигадані дані не повинні потрапити в робоче середовище.");
                break;
            case OneC:
                if (syncEnabled)
                    throw new InvalidOperationException("HrAdmin:Military:Adapter=onec: адаптер 1С ще не реалізовано (Q-11, Q-93); вимкніть тогл hr-military.sync.");
                break;
            default:
                throw new InvalidOperationException($"HrAdmin:Military:Adapter: невідомий адаптер «{adapter}» (stub або onec).");
        }
    }
}

/// <summary>Вигаданий запис для заглушки: особа джерела (лише ключі) і її основне місце роботи — для детермінованого розподілу.</summary>
public sealed record StubPerson(string ExtRef, bool Active, DateOnly? FirstStart);

/// <summary>
/// Детермінований генератор вигаданих записів для Local і CI (TDD «Заглушка»): FNV-1a від ext_ref. Приблизно 60 % — <c>liable</c>, з них
/// половина заброньовані з <c>reserved_until</c> у точках 5, 12, 25, 45, 58 і 90 днів від сьогодні; двоє мобілізованих, один демобілізований,
/// одна прострочена бронь, один новоприйнятий без запису. Реквізитів і ПІБ немає: ТЦК — «ТЦК-<число>», рішення — «Р-<число>».
/// </summary>
public static class StubMilitaryData
{
    public static readonly int[] ReservationPoints = [5, 12, 25, 45, 58, 90];

    public static uint Hash(string text)
    {
        var hash = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(text)) hash = (hash ^ b) * 16777619u;
        return hash;
    }

    public static MilitaryBatch Generate(IReadOnlyCollection<StubPerson> people, DateOnly today)
    {
        var ordered = people.OrderBy(p => p.ExtRef, StringComparer.Ordinal).ToList();
        var rows = new List<MilitaryRow>();
        // Особливі випадки закріплено за першими особами за ключем (детерміновано); новоприйнятого — без запису взагалі.
        var newHire = ordered.Where(p => p.Active).OrderByDescending(p => p.FirstStart).ThenBy(p => p.ExtRef, StringComparer.Ordinal).FirstOrDefault()?.ExtRef;
        var specials = ordered.Where(p => p.Active && p.ExtRef != newHire).Select(p => p.ExtRef).Take(5).ToList();
        string? Special(int index) => specials.Count > index ? specials[index] : null;
        var mobilized = new[] { Special(0), Special(1) };
        var demobilized = Special(2);
        var expired = Special(3);
        var counter = 0;
        foreach (var p in ordered)
        {
            if (p.ExtRef == newHire) continue;
            var h = Hash(p.ExtRef);
            var ext = $"stub-mil-{p.ExtRef}";
            string registration = RegistrationStatuses.NotRegistered, service = ServiceStatuses.None;
            var reserved = false;
            DateOnly? from = null, until = null, mobilizedOn = null, demobilizedOn = null, deferredUntil = null;
            if (mobilized.Contains(p.ExtRef))
            {
                registration = RegistrationStatuses.Liable;
                service = ServiceStatuses.Mobilized;
                mobilizedOn = today.AddDays(-30 - (int)(h % 200));
            }
            else if (p.ExtRef == demobilized)
            {
                registration = RegistrationStatuses.Liable;
                service = ServiceStatuses.Demobilized;
                mobilizedOn = today.AddDays(-400);
                demobilizedOn = today.AddDays(-10);
            }
            else if (p.ExtRef == expired)
            {
                registration = RegistrationStatuses.Liable;
                reserved = true;
                from = today.AddDays(-200);
                until = today.AddDays(-2);
            }
            else if (h % 100 < 60)
            {
                registration = h % 7 == 0 ? RegistrationStatuses.Reservist : RegistrationStatuses.Liable;
                if ((h / 100) % 2 == 0)
                {
                    reserved = true;
                    from = today.AddDays(-120);
                    until = today.AddDays(ReservationPoints[counter++ % ReservationPoints.Length]);
                }
                // Кожен четвертий без броні — з відстрочкою, строк якої закінчується за 20–110 днів.
                else if (h % 4 == 0) deferredUntil = today.AddDays(20 + (int)(h % 91));
            }
            rows.Add(new MilitaryRow(ext, p.ExtRef, registration, service, reserved, from, until, mobilizedOn, demobilizedOn,
                registration == RegistrationStatuses.NotRegistered ? null : $"ТЦК-{h % 90 + 10}", reserved ? $"Р-{h % 9000 + 1000}" : null, deferredUntil is not null, deferredUntil));
        }
        return new MilitaryBatch(rows);
    }
}
