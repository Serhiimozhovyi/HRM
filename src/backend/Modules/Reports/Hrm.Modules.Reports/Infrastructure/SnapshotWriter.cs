using Hrm.Modules.Reports.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Hrm.Modules.Reports.Infrastructure;

/// <summary>Довідники місяця для повної перебудови (відкритий місяць, закриття, ручна перебудова): замінюють заморожені.</summary>
public sealed record MonthDictionaryRows(IReadOnlyList<EnterpriseMonth> Enterprises, IReadOnlyList<DepartmentMonth> Departments, IReadOnlyList<PositionMonth> Positions);

/// <summary>
/// Єдине місце сирого SQL запису знімків (архітектурний тест): параметризований <c>delete</c> місяця й Npgsql <c>COPY</c> в одній транзакції на місяць,
/// потім рядок <c>snapshot_run</c> (через EF, у тій самій транзакції — аудит). Довідники (<paramref name="dictionaries"/>) і військові лічильники
/// (<c>military</c>) переписуються лише тоді, коли їх передано: закритий місяць зберігає заморожене.
/// </summary>
internal sealed class SnapshotWriter(ReportsDbContext db)
{
    public async Task WriteMonth(
        DateOnly month, MonthFacts facts, MonthDictionaryRows? dictionaries, IReadOnlyList<MilitaryMonth>? military, SnapshotRun run, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await db.Database.ExecuteSqlAsync($"delete from reports.employment_month where month = {month}", ct);
        await db.Database.ExecuteSqlAsync($"delete from reports.staffing_month where month = {month}", ct);
        await db.Database.ExecuteSqlAsync($"delete from reports.vacancy_month where month = {month}", ct);
        if (dictionaries is not null)
        {
            await db.Database.ExecuteSqlAsync($"delete from reports.enterprise_month where month = {month}", ct);
            await db.Database.ExecuteSqlAsync($"delete from reports.department_month where month = {month}", ct);
            await db.Database.ExecuteSqlAsync($"delete from reports.position_month where month = {month}", ct);
        }
        if (military is not null) await db.Database.ExecuteSqlAsync($"delete from reports.military_month where month = {month}", ct);

        await Copy(connection, "COPY reports.employment_month (month, employment_id, staffing_unit_id, fte, employment_type, department_id, enterprise_id, position_id, segment, function, category, person_id, active_from, active_to, active_end, hired_on, tenure_start, left_on, exit_kind, exit_reason, absent_days, long_absence_end, late_mapped, overtime_hours) FROM STDIN (FORMAT BINARY)",
            facts.Employments, async (w, r) =>
            {
                await w.WriteAsync(r.Month, NpgsqlDbType.Date, ct);
                await w.WriteAsync(r.EmploymentId, NpgsqlDbType.Uuid, ct);
                await w.WriteAsync(r.StaffingUnitId, NpgsqlDbType.Uuid, ct);
                await w.WriteAsync(r.Fte, NpgsqlDbType.Numeric, ct);
                await Text(w, r.EmploymentType, ct);
                await w.WriteAsync(r.DepartmentId, NpgsqlDbType.Uuid, ct);
                await w.WriteAsync(r.EnterpriseId, NpgsqlDbType.Uuid, ct);
                await w.WriteAsync(r.PositionId, NpgsqlDbType.Uuid, ct);
                await Text(w, r.Segment, ct);
                await Text(w, r.Function, ct);
                await Text(w, r.Category, ct);
                await w.WriteAsync(r.PersonId, NpgsqlDbType.Uuid, ct);
                await w.WriteAsync(r.ActiveFrom, NpgsqlDbType.Date, ct);
                await w.WriteAsync(r.ActiveTo, NpgsqlDbType.Date, ct);
                await w.WriteAsync(r.ActiveEnd, NpgsqlDbType.Boolean, ct);
                await Date(w, r.HiredOn, ct);
                await w.WriteAsync(r.TenureStart, NpgsqlDbType.Date, ct);
                await Date(w, r.LeftOn, ct);
                await Text(w, r.ExitKind, ct);
                await Text(w, r.ExitReason, ct);
                await w.WriteAsync(r.AbsentDays, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(r.LongAbsenceEnd, NpgsqlDbType.Boolean, ct);
                await w.WriteAsync(r.LateMapped, NpgsqlDbType.Boolean, ct);
                if (r.OvertimeHours is { } hours) await w.WriteAsync(hours, NpgsqlDbType.Numeric, ct);
                else await w.WriteNullAsync(ct);
            }, ct);
        await Copy(connection, "COPY reports.staffing_month (month, staffing_unit_id, department_id, position_id, rate, filled_fte, active_fte, held_fte) FROM STDIN (FORMAT BINARY)",
            facts.Staffing, async (w, r) =>
            {
                await w.WriteAsync(r.Month, NpgsqlDbType.Date, ct);
                await w.WriteAsync(r.StaffingUnitId, NpgsqlDbType.Uuid, ct);
                await w.WriteAsync(r.DepartmentId, NpgsqlDbType.Uuid, ct);
                await w.WriteAsync(r.PositionId, NpgsqlDbType.Uuid, ct);
                await w.WriteAsync(r.Rate, NpgsqlDbType.Numeric, ct);
                await w.WriteAsync(r.FilledFte, NpgsqlDbType.Numeric, ct);
                await w.WriteAsync(r.ActiveFte, NpgsqlDbType.Numeric, ct);
                await w.WriteAsync(r.HeldFte, NpgsqlDbType.Numeric, ct);
            }, ct);
        await Copy(connection, "COPY reports.vacancy_month (month, vacancy_id, department_id, enterprise_id, openings, hired, opened_on, closed_on, open_end, age_days_end) FROM STDIN (FORMAT BINARY)",
            facts.Vacancies, async (w, r) =>
            {
                await w.WriteAsync(r.Month, NpgsqlDbType.Date, ct);
                await w.WriteAsync(r.VacancyId, NpgsqlDbType.Uuid, ct);
                await w.WriteAsync(r.DepartmentId, NpgsqlDbType.Uuid, ct);
                await w.WriteAsync(r.EnterpriseId, NpgsqlDbType.Uuid, ct);
                await w.WriteAsync(r.Openings, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(r.Hired, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(r.OpenedOn, NpgsqlDbType.Date, ct);
                await Date(w, r.ClosedOn, ct);
                await w.WriteAsync(r.OpenEnd, NpgsqlDbType.Boolean, ct);
                if (r.AgeDaysEnd is { } age) await w.WriteAsync(age, NpgsqlDbType.Integer, ct); else await w.WriteNullAsync(ct);
            }, ct);
        if (dictionaries is not null)
        {
            await Copy(connection, "COPY reports.enterprise_month (month, enterprise_id, name, segment) FROM STDIN (FORMAT BINARY)", dictionaries.Enterprises, async (w, r) =>
            {
                await w.WriteAsync(r.Month, NpgsqlDbType.Date, ct);
                await w.WriteAsync(r.EnterpriseId, NpgsqlDbType.Uuid, ct);
                await w.WriteAsync(r.Name, NpgsqlDbType.Varchar, ct);
                await Text(w, r.Segment, ct);
            }, ct);
            await Copy(connection, "COPY reports.department_month (month, department_id, parent_id, path, depth, name, enterprise_id) FROM STDIN (FORMAT BINARY)", dictionaries.Departments, async (w, r) =>
            {
                await w.WriteAsync(r.Month, NpgsqlDbType.Date, ct);
                await w.WriteAsync(r.DepartmentId, NpgsqlDbType.Uuid, ct);
                if (r.ParentId is { } parent) await w.WriteAsync(parent, NpgsqlDbType.Uuid, ct); else await w.WriteNullAsync(ct);
                await w.WriteAsync(r.Path, NpgsqlDbType.Text, ct);
                await w.WriteAsync(r.Depth, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(r.Name, NpgsqlDbType.Varchar, ct);
                await w.WriteAsync(r.EnterpriseId, NpgsqlDbType.Uuid, ct);
            }, ct);
            await Copy(connection, "COPY reports.position_month (month, position_id, name, category, function) FROM STDIN (FORMAT BINARY)", dictionaries.Positions, async (w, r) =>
            {
                await w.WriteAsync(r.Month, NpgsqlDbType.Date, ct);
                await w.WriteAsync(r.PositionId, NpgsqlDbType.Uuid, ct);
                await w.WriteAsync(r.Name, NpgsqlDbType.Varchar, ct);
                await Text(w, r.Category, ct);
                await Text(w, r.Function, ct);
            }, ct);
        }
        if (military is not null)
            await Copy(connection, "COPY reports.military_month (month, enterprise_id, liable, reserved, reserved_ending60, mobilized, demobilized_active, deferred) FROM STDIN (FORMAT BINARY)", military, async (w, r) =>
            {
                await w.WriteAsync(r.Month, NpgsqlDbType.Date, ct);
                await w.WriteAsync(r.EnterpriseId, NpgsqlDbType.Uuid, ct);
                await w.WriteAsync(r.Liable, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(r.Reserved, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(r.ReservedEnding60, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(r.Mobilized, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(r.DemobilizedActive, NpgsqlDbType.Integer, ct);
                if (r.Deferred is { } deferred) await w.WriteAsync(deferred, NpgsqlDbType.Integer, ct);
                else await w.WriteNullAsync(ct);
            }, ct);

        if (db.Entry(run).State == EntityState.Detached) db.Runs.Add(run);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Ретенція: рядки знімків місяців до <paramref name="before"/> (виключно). Повертає кількість місяців.</summary>
    public async Task<int> PurgeMonthsBefore(DateOnly before, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var months = await db.Database.SqlQuery<DateOnly>($"select distinct month as \"Value\" from reports.enterprise_month where month < {before}").ToListAsync(ct);
        await db.Database.ExecuteSqlAsync($"delete from reports.employment_month where month < {before}", ct);
        await db.Database.ExecuteSqlAsync($"delete from reports.staffing_month where month < {before}", ct);
        await db.Database.ExecuteSqlAsync($"delete from reports.vacancy_month where month < {before}", ct);
        await db.Database.ExecuteSqlAsync($"delete from reports.enterprise_month where month < {before}", ct);
        await db.Database.ExecuteSqlAsync($"delete from reports.department_month where month < {before}", ct);
        await db.Database.ExecuteSqlAsync($"delete from reports.position_month where month < {before}", ct);
        await db.Database.ExecuteSqlAsync($"delete from reports.military_month where month < {before}", ct);
        await tx.CommitAsync(ct);
        return months.Count;
    }

    private static async Task Copy<T>(NpgsqlConnection connection, string command, IEnumerable<T> rows, Func<NpgsqlBinaryImporter, T, Task> write, CancellationToken ct)
    {
        await using var writer = await connection.BeginBinaryImportAsync(command, ct);
        foreach (var row in rows)
        {
            await writer.StartRowAsync(ct);
            await write(writer, row);
        }
        await writer.CompleteAsync(ct);
    }

    private static Task Text(NpgsqlBinaryImporter w, string? value, CancellationToken ct) =>
        value is null ? w.WriteNullAsync(ct) : w.WriteAsync(value, NpgsqlDbType.Varchar, ct);

    private static Task Date(NpgsqlBinaryImporter w, DateOnly? value, CancellationToken ct) =>
        value is { } d ? w.WriteAsync(d, NpgsqlDbType.Date, ct) : w.WriteNullAsync(ct);
}
