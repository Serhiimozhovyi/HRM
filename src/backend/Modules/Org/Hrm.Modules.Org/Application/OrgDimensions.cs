using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Org.Application;

/// <summary>
/// Довідник розрізів оргструктури (Q-291): кластер підприємства й категорія посади. Поки 1С їх не передає, значення веде HR; те, що дала 1С, тут лише для
/// перегляду. Довідник — на всю компанію, тож потрібна область «все» дозволу <c>org.import</c> (той самий, що й на імпорт цих полів).
/// </summary>
internal sealed class OrgDimensions(OrgDbContext db, IDataScope scope)
{
    private const int MaxValue = 100;
    private const int MaxIds = 500;
    private const int MaxPositions = 200;

    public async Task<OrgDimensionsDto> Get(string? q, bool? missing, CancellationToken ct)
    {
        await EnsureAll(ct);
        var enterprises = await db.Enterprises.AsNoTracking().OrderBy(e => e.Name).ThenBy(e => e.Id)
            .Select(e => new OrgDimensionEnterpriseDto(e.Id, e.Name, e.Cluster, e.ClusterSource != DimensionSources.OneC)).ToListAsync(ct);
        var query = db.Positions.AsNoTracking();
        var withoutCategory = await query.CountAsync(p => p.Category == null, ct);
        if (missing == true) query = query.Where(p => p.Category == null);
        if (q?.Trim() is { Length: > 0 } text)
        {
            var pattern = $"%{text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            query = query.Where(p => EF.Functions.ILike(p.Name, pattern));
        }
        var positions = await query.OrderBy(p => p.Name).ThenBy(p => p.Id).Take(MaxPositions + 1)
            .Select(p => new OrgDimensionPositionDto(p.Id, p.Name, p.Category, p.FunctionName ?? p.Function, p.CategorySource != DimensionSources.OneC, p.Grade)).ToListAsync(ct);
        var categories = await db.Positions.AsNoTracking().Where(p => p.Category != null).Select(p => p.Category!).Distinct().OrderBy(c => c).ToListAsync(ct);
        return new OrgDimensionsDto(enterprises, positions.Take(MaxPositions).ToList(), positions.Count > MaxPositions, withoutCategory,
            enterprises.Where(e => e.Cluster != null).Select(e => e.Cluster!).Distinct().Order(StringComparer.CurrentCulture).ToList(), categories);
    }

    public async Task SetCluster(OrgDimensionBody b, CancellationToken ct)
    {
        await EnsureAll(ct);
        var (ids, value) = Valid(b);
        var rows = await db.Enterprises.Where(e => ids.Contains(e.Id)).ToListAsync(ct);
        if (rows.Count != ids.Count) throw new NotFoundException("enterprise_not_found", "Підприємство не знайдено.");
        if (rows.Any(e => !e.SetCluster(value))) throw Imported();
        await db.SaveChangesAsync(ct);
    }

    public async Task SetCategory(OrgDimensionBody b, CancellationToken ct)
    {
        await EnsureAll(ct);
        var (ids, value) = Valid(b);
        var rows = await db.Positions.Where(p => ids.Contains(p.Id)).ToListAsync(ct);
        if (rows.Count != ids.Count) throw new NotFoundException("position_not_found", "Посаду не знайдено.");
        if (rows.Any(p => !p.SetCategory(value))) throw Imported();
        await db.SaveChangesAsync(ct);
    }

    private static (List<Guid> Ids, string? Value) Valid(OrgDimensionBody b)
    {
        var ids = (b.Ids ?? []).Distinct().ToList();
        if (ids.Count is 0 or > MaxIds) throw new AppException("ids_invalid", $"Оберіть від 1 до {MaxIds} рядків.");
        var value = string.IsNullOrWhiteSpace(b.Value) ? null : b.Value.Trim();
        if (value is { Length: > MaxValue }) throw new AppException("value_too_long", $"Значення — до {MaxValue} символів.");
        return (ids, value);
    }

    private async Task EnsureAll(CancellationToken ct)
    {
        if (!(await scope.DepartmentIds(OrgPermissions.Import, ct)).Unrestricted) throw new ForbiddenException();
    }

    private static AppException Imported() => new("value_from_1c", "Значення веде 1С: змініть його там.", 409);
}

/// <summary><c>Value</c> порожнє — прибрати значення. <c>Ids</c> — підприємства або посади, до 500.</summary>
public sealed record OrgDimensionBody(IReadOnlyList<Guid>? Ids, string? Value);

/// <summary><c>Editable</c> false — значення прийшло з 1С.</summary>
public sealed record OrgDimensionEnterpriseDto(Guid Id, string Name, string? Cluster, bool Editable);

public sealed record OrgDimensionPositionDto(Guid Id, string Name, string? Category, string? Function, bool Editable, string? Grade);

/// <summary><c>Truncated</c> — посад понад 200: звузьте пошук. <c>WithoutCategory</c> — скільки посад узагалі без категорії. <c>Clusters</c>, <c>Categories</c> — наявні значення для підказок.</summary>
public sealed record OrgDimensionsDto(
    IReadOnlyList<OrgDimensionEnterpriseDto> Enterprises, IReadOnlyList<OrgDimensionPositionDto> Positions, bool Truncated, int WithoutCategory,
    IReadOnlyList<string> Clusters, IReadOnlyList<string> Categories);
