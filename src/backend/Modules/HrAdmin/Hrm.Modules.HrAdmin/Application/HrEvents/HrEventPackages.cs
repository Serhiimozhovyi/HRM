using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Збирає пакет наказу з подій (TDD «Пакет наказу»): ПІБ і ключ фізособи з Org, поточне й нове місце, наказ з кроку <c>onec</c>. Новий оклад — лише для
/// переведення й зміни окладу з запиту HR і лише для подій, де <paramref name="salaryAllowed"/> дає true: розшифровується з форми запиту в момент збирання.
/// </summary>
internal sealed class HrEventPackageBuilder(
    HrAdminDbContext db, IEmployeeDirectory people, IEmploymentFacts facts, RequestCrypto requestCrypto, IEnumerable<IHrEventSourceFeed> feeds)
{
    public async Task<HrOrderPackage> Build(
        IReadOnlyList<HrEvent> events, string system, bool salaryHidden, Func<HrEvent, bool> salaryAllowed, DateTimeOffset now, CancellationToken ct)
    {
        var personIds = events.Where(e => e.PersonId != null).Select(e => e.PersonId!.Value).Distinct().ToList();
        var cards = (await people.GetCards(personIds, ct)).ToDictionary(c => c.PersonId);
        var contacts = (await people.GetContacts(personIds, ct)).GroupBy(c => c.PersonId).ToDictionary(g => g.Key, g => g.First());
        var departments = await facts.GetDepartmentNames(events.SelectMany(e => new[] { e.DepartmentId, e.TargetDepartmentId ?? e.DepartmentId }).Distinct().ToList(), ct);
        var positions = await facts.GetPositionNames(events.Where(e => e.TargetPositionId != null).Select(e => e.TargetPositionId!.Value).Distinct().ToList(), ct);
        // Одним запитом на весь пакет (до hr-events.batch-max подій), а не запит на кожні трудові відносини.
        // Прийом без особи в Org: ПІБ зі стрічки Onboarding (person_registered = false).
        var sourceNames = await HrEventService.SourceNames(feeds, events, ct);
        var employments = (await people.GetEmploymentsByIds(events.Where(e => e.EmploymentId != null).Select(e => e.EmploymentId!.Value).Distinct().ToList(), ct))
            .ToDictionary(x => x.EmploymentId);

        var salaries = new Dictionary<Guid, decimal?>();
        if (!salaryHidden)
        {
            var requestIds = events.Where(e => e.RequestId != null && e.Kind is HrEventKinds.Transfer or HrEventKinds.SalaryChange && salaryAllowed(e))
                .Select(e => e.RequestId!.Value).Distinct().ToList();
            var requests = await db.Requests.AsNoTracking().Where(r => requestIds.Contains(r.Id)).Select(r => new { r.Id, r.TypeCode, r.Payload }).ToListAsync(ct);
            foreach (var r in requests)
            {
                if (string.IsNullOrEmpty(r.Payload)) continue;
                salaries[r.Id] = RequestForms.Parse(r.TypeCode, requestCrypto.Unprotect(r.Id, "payload", r.Payload)) switch
                {
                    TransferForm t => t.NewSalary,
                    SalaryChangeForm sc => sc.NewSalary,
                    _ => null
                };
            }
        }

        var items = events.Select(e =>
        {
            var card = e.PersonId is { } p ? cards.GetValueOrDefault(p) : null;
            var contact = e.PersonId is { } p2 ? contacts.GetValueOrDefault(p2) : null;
            var employment = e.EmploymentId is { } em ? employments.GetValueOrDefault(em) : null;
            var onec = e.Steps.FirstOrDefault(s => s.Code == HrEventSteps.OneC && s.Status == HrEventStepStatuses.Done);
            var payable = e.Kind is HrEventKinds.Transfer or HrEventKinds.SalaryChange;
            var itemHidden = salaryHidden || !payable || !salaryAllowed(e);
            decimal? salary = !itemHidden && e.RequestId is { } rid ? salaries.GetValueOrDefault(rid) : null;
            return new HrOrderPackageItem(e.Id, HrEventNumber.Format(e.Number), e.Kind, HrEventCatalog.KindName(e.Kind), e.EffectiveDate, e.TemporaryUntil,
                e.Kind == HrEventKinds.Dismissal ? e.EffectiveDate : null, e.PersonId, contact?.Source, contact?.ExtRef,
                card?.FullName ?? (e.SourceRef is { } sr ? sourceNames.GetValueOrDefault(sr) : null), e.PersonId is not null && contact is not null,
                e.EmploymentId, e.DepartmentId, employment?.DepartmentName ?? departments.GetValueOrDefault(e.DepartmentId), employment?.PositionName ?? card?.PositionName,
                e.TargetDepartmentId, e.TargetDepartmentId is { } td ? departments.GetValueOrDefault(td) : null, e.TargetPositionId,
                e.TargetPositionId is { } tp ? positions.GetValueOrDefault(tp) : null, e.StaffingUnitId, onec?.Reference, onec?.ReferenceDate, salary,
                itemHidden && payable);
        }).ToList();
        return new HrOrderPackage(system, now, salaryHidden, items);
    }
}

/// <summary>
/// Вивантаження пакетів наказу (PR 3): одиночне (жива подія з активним кроком системи, інакше 409 <c>hr_event_package_not_applicable</c>) і пакетне (до
/// <c>hr-events.batch-max</c> подій з активним кроком системи), <c>.xlsx</c> чи <c>.json</c>.
/// Рядок <c>audit.access_log</c> пишеться до збирання даних (fail-closed: збій — 503 <c>access_log_unavailable</c> без даних), потім рядок журналу обмінів.
/// Файли не зберігаються.
/// </summary>
internal sealed class HrEventPackages(
    HrAdminDbContext db, HrEventAccess access, HrEventPackageBuilder builder, HrEventAdapterSet adapters, IAccessLog accessLog, ISettings settings, TimeProvider time)
{
    public const string AccessEntity = "hr_event";

    public async Task<HrEventPackageFile> ExportOne(Guid id, string? system, string? format, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var e = await access.Visible(s.Handle).AsNoTracking().Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw HrEventAccess.NotFound();
        var (sys, fmt) = Validate(system, format);
        // Пакет — лише для живої події на кроці цієї системи (як у пакетному експорті): закриту чи ще не підготовлену подію не вивантажуємо, щоб наказ не
        // внесли вдруге чи завчасно, а журнал доступу не наповнювався даремними вивантаженнями окладу.
        var step = HrEventSystems.StepOf(sys);
        if (!e.IsLive || e.Active is not { } active || active.Code != step)
            throw new AppException("hr_event_package_not_applicable", "Пакет вивантажується лише для події, що чекає кроку цієї системи.", 409);
        var pay = await access.PayScope(ct);
        var salaryHidden = !HrEventAccess.Allows(pay, e);
        await accessLog.RecordMany(AccessEntity, [e.Id], AccessActions.Export, Details(sys, fmt, salaryHidden, 1), ct);
        var package = await builder.Build([e], sys, salaryHidden, ev => HrEventAccess.Allows(pay, ev), time.GetUtcNow(), ct);
        await Log([e.Id], true, sys, fmt, s.Me, ct);
        return File(package, fmt, $"{HrEventNumber.Format(e.Number)}-{sys}", 1);
    }

    public async Task<HrEventPackageFile> ExportMany(string? system, string? format, string? kind, Guid? departmentId, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var (sys, fmt) = Validate(system, format);
        if (!string.IsNullOrWhiteSpace(kind) && !HrEventKinds.All.Contains(kind)) throw Invalid("Вид: hire, transfer, salary_change або dismissal.");
        var cfg = await HrEventConfig.Load(settings, ct);
        var step = HrEventSystems.StepOf(sys);
        var current = HrEventStepStatuses.Current.ToList();
        var live = HrEventStatuses.Live.ToList();
        var q = access.Visible(s.Handle).Where(e => live.Contains(e.Status) && e.CurrentStep == step && e.Steps.Any(x => x.Code == step && current.Contains(x.Status)));
        if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(e => e.Kind == kind);
        if (departmentId is { } dep) q = q.Where(e => e.DepartmentId == dep || e.TargetDepartmentId == dep);
        var total = await q.CountAsync(ct);
        if (total == 0) throw new AppException("hr_event_package_empty", "Немає подій з активним кроком для цього пакета.", 409);
        var events = await q.AsNoTracking().Include(e => e.Steps).OrderBy(e => e.EffectiveDate).ThenBy(e => e.Number).Take(cfg.BatchMax).ToListAsync(ct);
        var pay = await access.PayScope(ct);
        var salaryHidden = !events.Any(e => HrEventAccess.Allows(pay, e));
        await accessLog.RecordMany(AccessEntity, events.Select(e => e.Id).ToList(), AccessActions.Export, Details(sys, fmt, salaryHidden, events.Count), ct);
        var package = await builder.Build(events, sys, salaryHidden, e => HrEventAccess.Allows(pay, e), time.GetUtcNow(), ct);
        await Log(events.Select(e => e.Id).ToList(), false, sys, fmt, s.Me, ct);
        return File(package, fmt, $"hr-events-{sys}-{Kyiv.Today(time):yyyy-MM-dd}", total);
    }

    /// <summary>Опис для журналу доступу — лише коди й кількість (TDD «Журнал доступу»).</summary>
    private static string Details(string system, string format, bool salaryHidden, int count) =>
        $"package;system={system};format={format};salary={(salaryHidden ? 0 : 1)};count={count}";

    private async Task Log(IReadOnlyCollection<Guid> ids, bool single, string system, string format, Guid me, CancellationToken ct)
    {
        db.HrEventExchanges.Add(new HrEventExchange(ids, single, system, adapters.Name(system), HrEventExchangeOperations.Export, format, HrEventExchangeStatuses.Ok, null,
            null, me, time.GetUtcNow()));
        await db.SaveChangesAsync(ct);
    }

    private static HrEventPackageFile File(HrOrderPackage package, string format, string name, int total) => format == HrEventPackageFormats.Json
        ? new HrEventPackageFile(HrOrderPackageFiles.ToJson(package), HrOrderPackageFiles.JsonContentType, name + ".json", package.Items.Count, total)
        : new HrEventPackageFile(HrOrderPackageFiles.ToXlsx(package), HrOrderPackageFiles.XlsxContentType, name + ".xlsx", package.Items.Count, total);

    private static (string System, string Format) Validate(string? system, string? format)
    {
        var sys = (system ?? HrEventSystems.OneC).Trim().ToLowerInvariant();
        var fmt = (format ?? HrEventPackageFormats.Xlsx).Trim().ToLowerInvariant();
        if (!HrEventSystems.All.Contains(sys)) throw Invalid("Система: onec або docnet.");
        if (!HrEventPackageFormats.All.Contains(fmt)) throw Invalid("Формат: xlsx або json.");
        return (sys, fmt);
    }

    private static AppException Invalid(string message) => new("validation", message, 422);
}
