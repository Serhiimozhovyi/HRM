using System.Globalization;
using System.Text.Json;
using ClosedXML.Excel;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Modules.Org.Application.Absences;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Persistence;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Org.Application;

/// <summary>Помилка рядка імпорту. <see cref="Code"/> — код причини відхилення (<see cref="RejectionCodes"/>), якщо рядок відхилено; текст не змінюється.</summary>
public sealed record ImportError(string Sheet, int Row, string Message)
{
    public string? Code { get; init; }
}

public sealed record SheetReport(string Sheet, int Created, int Updated, int Failed);

public sealed record ImportReport(Guid ImportId, string Source, IReadOnlyList<SheetReport> Sheets, IReadOnlyList<ImportError> Errors, int TermsDeleted = 0)
{
    public int Processed => Sheets.Sum(s => s.Created + s.Updated);
    public int Failed => Errors.Count;
}

public sealed record ImportOrgCommand(Stream File, string Source, bool ConfirmDeletes = false) : ICommand<ImportReport>;

internal sealed class ImportOrgHandler(OrgDbContext db, TimeProvider time, ICurrentUser user, ICorrelation correlation, ISettings settings, IDataScope scope)
    : ICommandHandler<ImportOrgCommand, ImportReport>
{
    private const string DefaultEnterprise = "Основне підприємство";

    private static readonly (string Sheet, string[] Columns)[] RequiredColumns =
    [
        ("departments", ["ext_ref", "name"]),
        ("positions", ["ext_ref", "name"]),
        ("staffing_units", ["ext_ref", "department_ext_ref", "position_ext_ref"]),
        ("employees", ["ext_ref", "last_name", "first_name", "staffing_unit_ext_ref"])
    ];

    private readonly List<ImportError> _errors = [];
    private readonly List<SheetReport> _sheets = [];
    private readonly List<ImportRejection> _rejections = [];
    private Guid _importId;

    public async Task<ImportReport> Handle(ImportOrgCommand command, CancellationToken ct)
    {
        // Файл — знімок усієї оргструктури: з областю одного підрозділу він переписав би чужі підприємства.
        // Без користувача імпортує лише система (підготовка стенду): право людини вже перевірив ендпоінт.
        if (user.UserId is not null && !(await scope.DepartmentIds(OrgPermissions.Import, ct)).Unrestricted) throw new ForbiddenException();
        XlsxGuard.Check(command.File);
        XLWorkbook workbook;
        try { workbook = new XLWorkbook(command.File); }
        catch (Exception)
        {
            throw new AppException("org_import_bad_file", "Файл не вдалося прочитати: очікується книга Excel (.xlsx).", 400);
        }
        using var disposeWorkbook = workbook;

        // Структуру файлу перевіряємо до першої зміни в БД: немає аркуша чи колонки — нічого не імпортуємо.
        foreach (var (sheet, columns) in RequiredColumns) _ = XlsxSheets.Rows(workbook, sheet, columns).FirstOrDefault();

        // Увесь імпорт, включно з аудитом і outbox, — одна транзакція: збій посеред файлу нічого не залишає в БД.
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            _errors.Clear();
            _sheets.Clear();
            _rejections.Clear();
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var source = command.Source;
            _source = source;
            var importId = Guid.CreateVersion7();
            _importId = importId;
            var startedAt = time.GetUtcNow();

            var enterprises = await db.Enterprises.Where(x => x.Source == source).ToDictionaryAsync(x => x.ExtRef, ct);
            var departments = await db.Departments.Where(x => x.Source == source).ToDictionaryAsync(x => x.ExtRef, ct);
            var positions = await db.Positions.Where(x => x.Source == source).ToDictionaryAsync(x => x.ExtRef, ct);
            var units = await db.StaffingUnits.Where(x => x.Source == source).ToDictionaryAsync(x => x.ExtRef, ct);
            var people = await db.People.Where(x => x.Source == source).ToDictionaryAsync(x => x.ExtRef, ct);
            var employments = await db.Employments.Where(x => x.Source == source).ToDictionaryAsync(x => x.ExtRef, ct);

            await ImportDepartments(workbook, source, enterprises, departments, ct);
            await ImportPositions(workbook, source, positions, ct);
            await ImportUnits(workbook, source, departments, positions, units, ct);
            await ImportEmployees(workbook, source, units, people, employments, departments, ct);
            var termsDeleted = workbook.TryGetWorksheet("employment_terms", out var termsSheet)
                ? await ImportTerms(termsSheet, source, employments, command.ConfirmDeletes, ct)
                : 0;
            await ReplaceRejections(source, ct);

            var report = new ImportReport(importId, source, _sheets, _errors, termsDeleted);
            db.ImportRuns.Add(new ImportRun(importId, source, startedAt, time.GetUtcNow(), report.Processed, report.Failed));
            db.AuditEntries.Add(new AuditEntry
            {
                Id = Guid.CreateVersion7(),
                Module = db.Schema,
                EntityType = "OrgImport",
                EntityId = importId,
                Action = "import",
                Changes = JsonSerializer.Serialize(new { report.Source, report.Sheets, report.Errors, report.TermsDeleted }),
                UserId = user.UserId?.ToString() ?? "system",
                OccurredAt = time.GetUtcNow(),
                CorrelationId = correlation.Id
            });
            db.Publish(new OrgImported(importId, source, report.Processed, report.Failed), time, correlation.Id);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return report;
        });
    }

    private async Task ImportDepartments(XLWorkbook wb, string source, Dictionary<string, Enterprise> enterprises,
        Dictionary<string, Department> departments, CancellationToken ct)
    {
        int created = 0, updated = 0, failed = 0;
        var parents = new Dictionary<Department, string?>();
        // Сегмент підприємства (необов'язкова колонка segment, TDD HR-метрик): одне значення на підприємство у файлі; інше значення — помилка рядка.
        var segments = new Dictionary<Enterprise, string?>();
        // Кластер (необов'язкова колонка cluster, Q-291) — за тим самим правилом; порожній або без колонки (як і category) ручного значення HR не стирає, а колишнє значення 1С прибирає.
        var clusters = new Dictionary<Enterprise, string?>();
        foreach (var row in XlsxSheets.Rows(wb, "departments", ["ext_ref", "name"]))
        {
            var extRef = row["ext_ref"];
            var name = row["name"];
            if (extRef.Length == 0 || name.Length == 0) { Fail("departments", row, "Потрібні ext_ref і name.", ref failed); continue; }

            var enterpriseName = row["enterprise"].Length > 0 ? row["enterprise"] : DefaultEnterprise;
            if (!enterprises.TryGetValue(enterpriseName, out var enterprise))
            {
                enterprise = new Enterprise(source, enterpriseName, enterpriseName);
                enterprises[enterpriseName] = enterprise;
                db.Enterprises.Add(enterprise);
            }

            if (row.Has("segment"))
            {
                var segment = MetricCode(row["segment"]);
                if (!segments.TryGetValue(enterprise, out var known) || known is null) segments[enterprise] = segment ?? known;
                else if (segment is not null && segment != known)
                {
                    _errors.Add(new ImportError("departments", row.RowNumber,
                        $"Підрозділ {extRef}: сегмент «{segment}» відрізняється від сегмента підприємства «{known}» в іншому рядку.") { Code = SegmentConflict });
                    failed++;
                }
            }

            var cluster = row["cluster"].Trim() is { Length: > 0 } c ? c[..Math.Min(c.Length, 100)] : null;
            if (!clusters.TryGetValue(enterprise, out var sameCluster) || sameCluster is null) clusters[enterprise] = cluster ?? sameCluster;
            else if (cluster is not null && cluster != sameCluster)
            {
                _errors.Add(new ImportError("departments", row.RowNumber,
                    $"Підрозділ {extRef}: кластер «{cluster}» відрізняється від кластера підприємства «{sameCluster}» в іншому рядку.") { Code = ClusterConflict });
                failed++;
            }

            if (departments.TryGetValue(extRef, out var department))
            {
                department.Update(enterprise.Id, name, department.ParentId);
                updated++;
            }
            else
            {
                department = new Department(source, extRef, enterprise.Id, name);
                departments[extRef] = department;
                db.Departments.Add(department);
                created++;
            }
            parents[department] = row["parent_ext_ref"].Length > 0 ? row["parent_ext_ref"] : null;
        }

        foreach (var (department, parentRef) in parents)
        {
            if (parentRef is null) { department.Update(department.EnterpriseId, department.Name, null); continue; }
            if (!departments.TryGetValue(parentRef, out var parent) || parent == department)
            {
                _errors.Add(new ImportError("departments", 0, $"Підрозділ {department.ExtRef}: батьківський підрозділ {parentRef} не знайдено."));
                failed++;
                department.Update(department.EnterpriseId, department.Name, null);
                continue;
            }
            department.Update(department.EnterpriseId, department.Name, parent.Id);
        }
        foreach (var (enterprise, segment) in segments) enterprise.SetSegment(segment);
        foreach (var (enterprise, cluster) in clusters) enterprise.ImportCluster(cluster);
        RecalculatePaths(departments.Values);
        _sheets.Add(new SheetReport("departments", created, updated, failed));
        await db.SaveChangesAsync(ct);
    }

    private static void RecalculatePaths(IEnumerable<Department> all)
    {
        var list = all.ToList();
        var byId = list.ToDictionary(d => d.Id);
        var done = new HashSet<Guid>();
        string PathOf(Department d, HashSet<Guid> visiting)
        {
            if (done.Contains(d.Id)) return d.Path;
            if (!visiting.Add(d.Id)) { d.Update(d.EnterpriseId, d.Name, null); d.SetPath(Department.BuildPath("/", d.Id)); done.Add(d.Id); return d.Path; }
            var parentPath = d.ParentId is { } pid && byId.TryGetValue(pid, out var parent) ? PathOf(parent, visiting) : "/";
            d.SetPath(Department.BuildPath(parentPath, d.Id));
            done.Add(d.Id);
            return d.Path;
        }
        foreach (var d in list) PathOf(d, []);
    }

    private async Task ImportPositions(XLWorkbook wb, string source, Dictionary<string, Position> positions, CancellationToken ct)
    {
        int created = 0, updated = 0, failed = 0;
        foreach (var row in XlsxSheets.Rows(wb, "positions", ["ext_ref", "name"]))
        {
            if (row["ext_ref"].Length == 0 || row["name"].Length == 0) { Fail("positions", row, "Потрібні ext_ref і name.", ref failed); continue; }
            var category = row["category"].Length > 0 ? row["category"] : null;
            if (positions.TryGetValue(row["ext_ref"], out var position)) { position.Update(row["name"], category); updated++; }
            else
            {
                position = new Position(source, row["ext_ref"], row["name"], category);
                positions[row["ext_ref"]] = position;
                db.Positions.Add(position);
                created++;
            }
            // Необов'язкова колонка function: немає колонки — поле не змінюється, порожня клітинка — null.
            if (row.Has("function")) position.SetFunction(MetricCode(row["function"]));
            // Без колонки назва лишається тією, що була; порожня клітинка — назву прибрано (показуємо код).
            if (row.Has("function_name")) position.SetFunctionName(row["function_name"] is { Length: > 0 } title ? title.Length > 200 ? title[..200] : title : null);
            // Грейд (Q-173) — ключ до діапазону окладу, тож обрізати його не можна: задовгий — помилка рядка, решту полів посади збережено.
            if (row.Has("grade"))
            {
                if (row["grade"].Length > 32) Fail("positions", row, "Грейд — до 32 символів.", ref failed, RejectionCodes.Other);
                else position.SetGrade(row["grade"] is { Length: > 0 } grade ? grade : null);
            }
        }
        _sheets.Add(new SheetReport("positions", created, updated, failed));
        await db.SaveChangesAsync(ct);
    }

    private async Task ImportUnits(XLWorkbook wb, string source, Dictionary<string, Department> departments,
        Dictionary<string, Position> positions, Dictionary<string, StaffingUnit> units, CancellationToken ct)
    {
        int created = 0, updated = 0, failed = 0;
        foreach (var row in XlsxSheets.Rows(wb, "staffing_units", ["ext_ref", "department_ext_ref", "position_ext_ref"]))
        {
            if (row["ext_ref"].Length == 0) { Fail("staffing_units", row, "Потрібен ext_ref.", ref failed); continue; }
            if (!departments.TryGetValue(row["department_ext_ref"], out var department))
            { Fail("staffing_units", row, $"Підрозділ {row["department_ext_ref"]} не знайдено.", ref failed, RejectionCodes.Other); continue; }
            if (!positions.TryGetValue(row["position_ext_ref"], out var position))
            { Fail("staffing_units", row, $"Посаду {row["position_ext_ref"]} не знайдено.", ref failed, RejectionCodes.Other); continue; }
            if (!TryDecimal(row["rate"], 1m, out var rate) || rate <= 0)
            { Fail("staffing_units", row, "Кількість ставок (rate) має бути додатним числом.", ref failed); continue; }
            if (!TryDecimal(row["salary"], null, out var salary) || salary < 0)
            { Fail("staffing_units", row, "Оклад (salary) має бути невід'ємним числом.", ref failed); continue; }

            if (units.TryGetValue(row["ext_ref"], out var unit)) { unit.Update(department.Id, position.Id, rate!.Value, salary); updated++; }
            else
            {
                unit = new StaffingUnit(source, row["ext_ref"], department.Id, position.Id, rate!.Value, salary);
                units[row["ext_ref"]] = unit;
                db.StaffingUnits.Add(unit);
                created++;
            }
        }
        _sheets.Add(new SheetReport("staffing_units", created, updated, failed));
        await db.SaveChangesAsync(ct);
    }

    private async Task ImportEmployees(XLWorkbook wb, string source, Dictionary<string, StaffingUnit> units,
        Dictionary<string, Person> people, Dictionary<string, Employment> employments,
        Dictionary<string, Department> departments, CancellationToken ct)
    {
        int created = 0, updated = 0, failed = 0;
        var managers = new Dictionary<Employment, string>();
        foreach (var row in XlsxSheets.Rows(wb, "employees", ["ext_ref", "last_name", "first_name", "staffing_unit_ext_ref"]))
        {
            var extRef = row["ext_ref"];
            if (extRef.Length == 0 || row["last_name"].Length == 0 || row["first_name"].Length == 0)
            { Fail("employees", row, "Потрібні ext_ref, last_name і first_name.", ref failed, RejectionCodes.MissingName); continue; }
            if (!units.TryGetValue(row["staffing_unit_ext_ref"], out var unit))
            { Fail("employees", row, $"Штатну одиницю {row["staffing_unit_ext_ref"]} не знайдено.", ref failed, RejectionCodes.UnitNotFound); continue; }
            if (!TryDecimal(row["fte"], 1m, out var fte) || fte <= 0 || fte > 1)
            { Fail("employees", row, "FTE має бути числом від 0 до 1.", ref failed, RejectionCodes.BadFte); continue; }
            if (!TryDecimal(row["salary"], null, out var salary) || salary < 0)
            { Fail("employees", row, "Оклад (salary) має бути невід'ємним числом.", ref failed, RejectionCodes.Other); continue; }
            if (!TryDate(row["hire_date"], out var start) || start is null)
            { Fail("employees", row, "Дата прийому (hire_date) обов'язкова, формат РРРР-ММ-ДД або ДД.ММ.РРРР.", ref failed,
                    row["hire_date"].Length == 0 ? RejectionCodes.MissingHireDate : RejectionCodes.BadDate); continue; }
            if (!TryDate(row["end_date"], out var end))
            { Fail("employees", row, "Некоректна дата звільнення (end_date).", ref failed, RejectionCodes.BadDate); continue; }
            // Необов'язкові колонки: немає колонки — поле не змінюється, порожня клітинка — null.
            DateOnly? probationEnd = null, contractEnd = null;
            if (row.Has("probation_end") && !TryDate(row["probation_end"], out probationEnd))
            { Fail("employees", row, "Некоректна дата кінця випробувального терміну (probation_end).", ref failed, RejectionCodes.BadDate); continue; }
            if (row.Has("contract_end") && !TryDate(row["contract_end"], out contractEnd))
            { Fail("employees", row, "Некоректна дата кінця строкового договору (contract_end).", ref failed, RejectionCodes.BadDate); continue; }
            var employmentType = MetricCode(row["employment_type"]);
            if (employmentType is not null && !EmploymentTypes.All.Contains(employmentType))
            { Fail("employees", row, $"Тип зайнятості (employment_type): {string.Join(", ", EmploymentTypes.All)}.", ref failed, RejectionCodes.Other); continue; }
            var exitBasis = MetricCode(row["exit_basis"]);

            var middle = row["middle_name"].Length > 0 ? row["middle_name"] : null;
            var email = row["email"].Length > 0 ? row["email"] : null;
            var taxId = row["tax_id"].Length > 0 ? row["tax_id"] : null;
            if (people.TryGetValue(extRef, out var person)) person.Update(row["last_name"], row["first_name"], middle, email, taxId);
            else
            {
                person = new Person(source, extRef, row["last_name"], row["first_name"], middle, email, taxId);
                people[extRef] = person;
                db.People.Add(person);
            }

            if (employments.TryGetValue(extRef, out var employment))
            {
                employment.Update(person.Id, unit.Id, fte!.Value, start.Value, end, salary);
                employment.SetDeadlines(row.Has("probation_end") ? probationEnd : employment.ProbationEndDate,
                    row.Has("contract_end") ? contractEnd : employment.ContractEndDate);
                employment.SetMetricDimensions(row.Has("employment_type") ? employmentType : employment.EmploymentType,
                    row.Has("exit_basis") ? exitBasis : employment.ExitBasis);
                updated++;
            }
            else
            {
                employment = new Employment(source, extRef, person.Id, unit.Id, fte!.Value, start.Value, end, salary);
                employment.SetDeadlines(probationEnd, contractEnd);
                employment.SetMetricDimensions(employmentType, exitBasis);
                employments[extRef] = employment;
                db.Employments.Add(employment);
                created++;
            }
            if (row["manager_ext_ref"].Length > 0) managers[employment] = row["manager_ext_ref"];
        }

        foreach (var (employment, managerRef) in managers)
        {
            if (people.TryGetValue(managerRef, out var manager)) employment.SetManager(manager.Id);
            else
            {
                _errors.Add(new ImportError("employees", 0, $"Працівник {employment.ExtRef}: керівника {managerRef} не знайдено.") { Code = RejectionCodes.ManagerNotFound });
                _rejections.Add(new ImportRejection(source, _importId, "employees", 0, employment.ExtRef, null, RejectionCodes.ManagerNotFound));
                failed++;
            }
        }

        foreach (var row in XlsxSheets.Rows(wb, "departments", ["ext_ref"]))
        {
            if (row["head_ext_ref"].Length == 0 || !departments.TryGetValue(row["ext_ref"], out var department)) continue;
            if (people.TryGetValue(row["head_ext_ref"], out var head)) department.SetHead(head.Id);
            else
            {
                _errors.Add(new ImportError("departments", row.RowNumber, $"Керівника підрозділу {row["head_ext_ref"]} не знайдено."));
                failed++;
            }
        }
        _sheets.Add(new SheetReport("employees", created, updated, failed));
        await db.SaveChangesAsync(ct);
    }

    private void Fail(string sheet, SheetRow row, string message, ref int failed, string code = RejectionCodes.Other)
    {
        _errors.Add(new ImportError(sheet, row.RowNumber, message) { Code = code });
        _rejections.Add(new ImportRejection(_source, _importId, sheet, row.RowNumber, row["ext_ref"], row["staffing_unit_ext_ref"] is { Length: > 0 } unit ? unit : null, code));
        failed++;
    }

    private string _source = "";

    /// <summary>
    /// Відхилені рядки цього імпорту замінюють усі відхилені рядки джерела (коди причин без значень полів): з них нічна перевірка
    /// даних ставить задачі. Рядок без ext_ref теж зберігається (ключ — аркуш і номер).
    /// </summary>
    private async Task ReplaceRejections(string source, CancellationToken ct)
    {
        db.ImportRejections.RemoveRange(await db.ImportRejections.Where(r => r.Source == source).ToListAsync(ct));
        db.ImportRejections.AddRange(_rejections);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Аркуш <c>employment_terms</c> повністю замінює строкові умови джерела: суми, відсотки й підстави не читаються. Рядок із помилкою не
    /// видаляє наявну умову. Масове видалення — понад <c>org.term-delete-max-rows</c> чи <c>org.term-delete-max-percent</c> % — без
    /// підтвердження дає 409 і нічого не змінює (транзакція відкочується).
    /// </summary>
    private async Task<int> ImportTerms(IXLWorksheet sheet, string source, Dictionary<string, Employment> employments, bool confirmDeletes, CancellationToken ct)
    {
        var maxRows = Math.Clamp(await settings.Get(OrgTermSettings.DeleteMaxRows, OrgTermSettings.DefaultDeleteMaxRows, ct), 0, 1_000_000);
        var maxPercent = Math.Clamp(await settings.Get(OrgTermSettings.DeleteMaxPercent, OrgTermSettings.DefaultDeleteMaxPercent, ct), 0, 100);
        var existing = await db.EmploymentTerms.Where(t => t.Source == source).ToDictionaryAsync(t => t.ExtRef, ct);
        var keep = new HashSet<string>(StringComparer.Ordinal);
        int created = 0, updated = 0, failed = 0;
        foreach (var row in XlsxSheets.Rows(sheet, "employment_terms", ["ext_ref", "employment_ext_ref", "kind", "end_date"]))
        {
            var extRef = row["ext_ref"];
            if (extRef.Length > 0) keep.Add(extRef);
            void Bad(string message) { _errors.Add(new ImportError("employment_terms", row.RowNumber, message) { Code = RejectionCodes.Other }); failed++; }
            if (extRef.Length == 0) { Bad("Потрібен ext_ref."); continue; }
            if (!employments.TryGetValue(row["employment_ext_ref"], out var employment)) { Bad($"Строкова умова {extRef}: трудові відносини {row["employment_ext_ref"]} не знайдено."); continue; }
            var kind = row["kind"].Trim().ToLowerInvariant();
            if (!EmploymentTermKinds.All.Contains(kind)) { Bad($"Строкова умова {extRef}: невідомий вид (kind)."); continue; }
            if (!TryDate(row["end_date"], out var end) || end is null) { Bad($"Строкова умова {extRef}: end_date обов'язкова, формат РРРР-ММ-ДД або ДД.ММ.РРРР."); continue; }
            DateOnly? start = null;
            if (row.Has("start_date") && !TryDate(row["start_date"], out start)) { Bad($"Строкова умова {extRef}: некоректна start_date."); continue; }
            if (start is { } s && end < s) { Bad($"Строкова умова {extRef}: end_date раніше за start_date."); continue; }
            if (existing.TryGetValue(extRef, out var term))
            {
                if (term.Differs(employment.Id, kind, start, end.Value)) { term.Update(employment.Id, employment.PersonId, kind, start, end.Value, _importId); updated++; }
            }
            else
            {
                term = new EmploymentTerm(source, extRef, employment.Id, employment.PersonId, kind, start, end.Value, _importId);
                existing[extRef] = term;
                db.EmploymentTerms.Add(term);
                created++;
            }
        }

        var stale = existing.Where(x => !keep.Contains(x.Key) && db.Entry(x.Value).State != EntityState.Added).Select(x => x.Value).ToList();
        var total = existing.Count(x => db.Entry(x.Value).State != EntityState.Added);
        if (OrgAbsenceSettings.ExceedsMassDelete(stale.Count, total, maxRows, maxPercent) && !confirmDeletes)
            throw new AppException("employment_term_mass_delete",
                $"Файл видалить {stale.Count} з {total} строкових умов: це більше за дозволене ({maxRows} рядків або {maxPercent} %). Перевірте файл або підтвердіть видалення.", 409);
        db.EmploymentTerms.RemoveRange(stale);
        _sheets.Add(new SheetReport("employment_terms", created, updated, failed));
        await db.SaveChangesAsync(ct);
        return stale.Count;
    }

    private static bool TryDecimal(string text, decimal? whenEmpty, out decimal? value) => XlsxSheets.TryDecimal(text, whenEmpty, out value);

    /// <summary>Код помилки рядка: різні сегменти одного підприємства у файлі.</summary>
    public const string SegmentConflict = "segment_conflict";
    public const string ClusterConflict = "cluster_conflict";

    /// <summary>Код виміру метрик (сегмент, функція, тип зайнятості, підстава): нижній регістр, до 32 символів; порожньо — null.</summary>
    private static string? MetricCode(string text)
    {
        var value = text.Trim().ToLowerInvariant();
        return value.Length == 0 ? null : value.Length > 32 ? value[..32] : value;
    }

    private static bool TryDate(string text, out DateOnly? value) => XlsxSheets.TryDate(text, out value);
}
