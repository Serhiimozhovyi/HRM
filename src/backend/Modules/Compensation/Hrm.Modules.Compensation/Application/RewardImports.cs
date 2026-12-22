using System.Text.Json;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Compensation.Domain;
using Hrm.Modules.Compensation.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Compensation.Application;

/// <summary>
/// Звіт завантаження премій і пільг. <c>applied: false</c> — нічого не змінено (пробний запуск або є помилки рядків). <c>existing</c> — скільки рядків цих
/// років і підприємств уже було, <c>lost</c> — скільки з них у файлі немає.
/// </summary>
public sealed record RewardImportReportDto(
    Guid ImportId, bool DryRun, bool Applied, IReadOnlyList<int> Years, int Rows, int People, int Existing, int Lost, int Rejected, IReadOnlyList<SalaryRangeRowErrorDto> Errors);

public sealed record RewardImportRunDto(
    Guid Id, DateTimeOffset StartedAt, bool DryRun, bool Applied, IReadOnlyList<int> Years, int Rows, int People, int Replaced, int Rejected, IReadOnlyList<SalaryRangeRowErrorDto> Errors);

public sealed record RewardImportRunPage(IReadOnlyList<RewardImportRunDto> Items, string? NextCursor);

/// <summary>
/// Премії, страхування й пільги по людині (Q-365) з файлу C&amp;B. Той самий дозвіл, що й на поіменний оклад (<c>comp.salary.read</c>), але лише з областю «все» чи
/// «підприємство». Файл повністю замінює свої пари «рік × підприємство»; хоч одна помилка рядка — не змінено нічого, запуск лишається в журналі.
/// </summary>
internal sealed class RewardImports(
    CompensationDbContext db, CompBulkWriter writer, CompAccess access, CompSettings settings, IEmployeeDirectory employees, IConfiguration configuration, TimeProvider time)
{
    private const string Lock = "comp.reward_line";
    private const int MaxErrors = 1000;

    private sealed record Key(int Year, Guid PersonId, string Article, string Name);

    private async Task<EnterpriseAccess> Scope(CancellationToken ct)
    {
        var scope = await access.Enterprises(CompensationPermissionCodes.SalaryRead, ct);
        return scope.Any ? scope : throw new ForbiddenException("Завантаження премій і пільг: потрібна область «вся компанія» або «підприємство».");
    }

    public async Task<RewardImportReportDto> Import(Stream file, string fileName, string? source, bool dryRun, bool confirmDeletes, CancellationToken ct)
    {
        var scope = await Scope(ct);
        source = CompSourceSettings.Resolve(configuration, source);
        var batch = RewardFiles.Read(file, fileName, Kyiv.Today(time).Year);
        var config = await settings.Read(ct);
        var importId = Guid.CreateVersion7();
        var people = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var chunk in batch.Rows.Select(r => r.PersonExtRef).Distinct(StringComparer.Ordinal).Chunk(1000))
            foreach (var p in await employees.FindPersonsByExtRef(source, chunk, ct)) people[p.ExtRef] = p.PersonId;
        var places = await Places(batch.Rows, people, scope, ct);

        var errors = new List<SalaryRangeError>(batch.Errors);
        var lines = new Dictionary<Key, RewardLine>();
        foreach (var row in batch.Rows)
        {
            // Людина чужого підприємства — той самий код, що й відсутня: звіт не підказує, які коди існують.
            if (!people.TryGetValue(row.PersonExtRef, out var person) || !places.TryGetValue((person, row.Year), out var enterprise))
            {
                errors.Add(new SalaryRangeError(row.Row, row.PersonExtRef, RewardErrorCodes.PersonNotFound));
                continue;
            }
            var line = new RewardLine
            {
                Year = row.Year, EnterpriseId = enterprise, PersonId = person, Article = row.Article, Name = row.Name, Amount = row.Amount, ImportId = importId
            };
            if (!lines.TryAdd(new Key(row.Year, person, row.Article, row.Name), line)) errors.Add(new SalaryRangeError(row.Row, row.PersonExtRef, RewardErrorCodes.Duplicate));
        }

        var parts = lines.Values.Select(l => (l.Year, l.EnterpriseId)).Distinct().Order().ToList();
        var apply = !dryRun && errors.Count == 0;
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext({Lock}))", ct);
            int existing = 0, lost = 0;
            foreach (var (year, enterprise) in parts)
            {
                var keys = await db.RewardLines.AsNoTracking().Where(l => l.Year == year && l.EnterpriseId == enterprise)
                    .Select(l => new { l.PersonId, l.Article, l.Name }).ToListAsync(ct);
                existing += keys.Count;
                lost += keys.Count(k => !lines.ContainsKey(new Key(year, k.PersonId, k.Article, k.Name)));
            }
            if (apply && !confirmDeletes && lost * 100L > (long)config.DeleteMaxPercent * existing)
                throw new AppException(SalaryRangeImporter.ConfirmationRequired,
                    $"Файл прибирає {lost} з {existing} наявних рядків (понад {config.DeleteMaxPercent} %): підтвердіть заміну (confirmDeletes=true).",
                    StatusCodes.Status409Conflict, new Dictionary<string, object?> { ["lost"] = lost, ["existing"] = existing, ["maxPercent"] = config.DeleteMaxPercent });

            if (apply) await writer.ReplaceRewards(parts, [.. lines.Values], ct);
            var shown = errors.OrderBy(e => e.Row).Take(MaxErrors).Select(e => new SalaryRangeRowErrorDto(e.Row, SalaryRangeRules.SafeExtRef(e.ExtRef), e.Code)).ToList();
            var years = parts.Select(p => p.Year).Distinct().Order().ToArray();
            var count = lines.Values.Select(l => l.PersonId).Distinct().Count();
            db.RewardImports.Add(new RewardImport(importId, source, time.GetUtcNow(), access.Me, dryRun, apply, years, parts.Select(p => p.EnterpriseId).Distinct().Order().ToArray(),
                !scope.All, lines.Count, count, apply ? existing : 0, errors.Count, JsonSerializer.Serialize(shown, JsonSerializerOptions.Web)));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new RewardImportReportDto(importId, dryRun, apply, years, lines.Count, count, existing, lost, errors.Count, shown);
        });
    }

    /// <summary>
    /// Підприємство людини за рік: місце останнього місяця року в знімку окладів (з кількох — з більшою ставкою), а без знімка — нинішнє місце. Лише
    /// підприємства області; людини без такого місця в результаті немає.
    /// </summary>
    private async Task<Dictionary<(Guid PersonId, int Year), Guid>> Places(
        IReadOnlyList<RewardRow> rows, Dictionary<string, Guid> people, EnterpriseAccess scope, CancellationToken ct)
    {
        var result = new Dictionary<(Guid, int), Guid>();
        var current = new Dictionary<Guid, Guid>();
        foreach (var year in rows.Select(r => r.Year).Distinct())
        {
            DateOnly from = new(year, 1, 1), to = new(year, 12, 1);
            foreach (var chunk in rows.Where(r => r.Year == year && people.ContainsKey(r.PersonExtRef)).Select(r => people[r.PersonExtRef]).Distinct().Chunk(1000))
            {
                var ids = chunk.ToList();
                var months = await db.SalaryMonths.AsNoTracking().Where(s => ids.Contains(s.PersonId) && s.Month >= from && s.Month <= to)
                    .Select(s => new { s.PersonId, s.EnterpriseId, s.Month, s.Fte }).ToListAsync(ct);
                foreach (var g in months.GroupBy(m => m.PersonId))
                    if (g.Where(m => scope.Allows(m.EnterpriseId)).OrderByDescending(m => m.Month).ThenByDescending(m => m.Fte).ThenBy(m => m.EnterpriseId).FirstOrDefault() is { } place)
                        result[(g.Key, year)] = place.EnterpriseId;
                var known = months.Select(m => m.PersonId).ToHashSet();
                foreach (var card in await employees.GetCards(ids.Where(i => !known.Contains(i)).ToList(), ct))
                    if (card.EnterpriseId is { } e && scope.Allows(e)) result[(card.PersonId, year)] = e;
            }
        }
        return result;
    }

    public async Task<RewardImportRunPage> List(string? cursor, int? limit, CancellationToken ct)
    {
        var scope = await Scope(ct);
        var take = Math.Clamp(limit ?? 20, 1, 100);
        var query = db.RewardImports.AsNoTracking().AsQueryable();
        if (!scope.All)
        {
            var mine = scope.Ids.ToArray();
            var me = access.Me;
            query = query.Where(r => r.Limited && r.EnterpriseIds.All(e => mine.Contains(e)) && (r.EnterpriseIds.Length > 0 || r.ByUserId == me));
        }
        if (cursor is not null)
        {
            var (at, id) = Cursors.Read(cursor);
            query = query.Where(r => r.StartedAt < at || (r.StartedAt == at && r.Id.CompareTo(id) < 0));
        }
        var rows = await query.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Take(take + 1).ToListAsync(ct);
        return new RewardImportRunPage(rows.Take(take).Select(r => new RewardImportRunDto(r.Id, r.StartedAt, r.DryRun, r.Applied, r.Years, r.Rows, r.People, r.Replaced, r.Rejected,
                JsonSerializer.Deserialize<List<SalaryRangeRowErrorDto>>(r.Errors, JsonSerializerOptions.Web) ?? [])).ToList(),
            rows.Count > take ? Cursors.Write(rows[take - 1].StartedAt, rows[take - 1].Id) : null);
    }
}
