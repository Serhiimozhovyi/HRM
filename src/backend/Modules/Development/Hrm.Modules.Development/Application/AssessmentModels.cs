using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

// ---- DTO моделей компетенцій ----

public sealed record CompetencyDto(Guid Id, string? Category, string Title, string? Description, IReadOnlyList<string> Indicators);

/// <summary>Модель компетенцій. <c>IsSample</c> — тестовий приклад, не затверджений HR. <c>CanManage</c> — область «все».</summary>
public sealed record CompetencyModelDto(
    Guid Id, string Title, string? Description, string Status, bool IsSample, IReadOnlyList<string> Scale, IReadOnlyList<CompetencyDto> Competencies, bool CanManage, uint Version);

public sealed record CompetencyModelSummaryDto(Guid Id, string Title, string Status, bool IsSample, int Competencies, int Levels);

public sealed record CompetencyModelListDto(IReadOnlyList<CompetencyModelSummaryDto> Items, bool CanManage);

public sealed record CompetencyBody(string? Category, string? Title, string? Description, IReadOnlyList<string>? Indicators);

public sealed record CompetencyModelBody(string? Title, string? Description, IReadOnlyList<string>? Scale, IReadOnlyList<CompetencyBody>? Competencies, uint? Version);

/// <summary>
/// Моделі компетенцій (Q-181): HR складає свою модель на екрані, без змін коду. Читають ролі <c>development.assessment.manage</c>, змінює лише область «все»:
/// модель спільна для компанії.
/// </summary>
internal sealed class AssessmentModels(DevelopmentDbContext db, LearningAccess access)
{
    private async Task EnsureManage(CancellationToken ct)
    {
        if (!(await access.AssessmentManage(ct)).Unrestricted) throw new ForbiddenException("Моделі компетенцій змінює лише роль з областю «вся компанія».");
    }

    public async Task<CompetencyModelListDto> List(CancellationToken ct)
    {
        var counts = await db.Competencies.AsNoTracking().GroupBy(c => c.ModelId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var rows = await db.CompetencyModels.AsNoTracking().OrderBy(m => m.Status == CompetencyModelStatuses.Archived).ThenBy(m => m.Title).ThenBy(m => m.Id).ToListAsync(ct);
        return new CompetencyModelListDto(
            rows.Select(m => new CompetencyModelSummaryDto(m.Id, m.Title, m.Status, m.IsSample, counts.GetValueOrDefault(m.Id), m.Scale.Length)).ToList(),
            (await access.AssessmentManage(ct)).Unrestricted);
    }

    public async Task<CompetencyModelDto> Get(Guid id, CancellationToken ct)
    {
        var m = await db.CompetencyModels.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw LearningAccess.ModelNotFound();
        return new CompetencyModelDto(m.Id, m.Title, m.Description, m.Status, m.IsSample, m.Scale, await Competencies(db, id, ct), (await access.AssessmentManage(ct)).Unrestricted,
            db.Entry(m).Property<uint>("xmin").CurrentValue);
    }

    internal static async Task<List<CompetencyDto>> Competencies(DevelopmentDbContext db, Guid modelId, CancellationToken ct) =>
        (await db.Competencies.AsNoTracking().Where(c => c.ModelId == modelId).OrderBy(c => c.Position).ThenBy(c => c.Id).ToListAsync(ct))
        .Select(c => new CompetencyDto(c.Id, c.Category, c.Title, c.Description, c.Indicators)).ToList();

    public async Task<CompetencyModelDto> Create(CompetencyModelBody b, CancellationToken ct)
    {
        await EnsureManage(ct);
        var scale = Validate(b);
        var m = new CompetencyModel(b.Title!, b.Description, scale);
        db.CompetencyModels.Add(m);
        AddCompetencies(m.Id, b.Competencies!);
        await db.SaveChangesAsync(ct);
        return await Get(m.Id, ct);
    }

    public async Task<CompetencyModelDto> Update(Guid id, CompetencyModelBody b, CancellationToken ct)
    {
        await EnsureManage(ct);
        var m = await Load(id, b.Version, ct);
        var scale = Validate(b);
        m.Update(b.Title!, b.Description, scale);
        db.Competencies.RemoveRange(await db.Competencies.Where(c => c.ModelId == id).ToListAsync(ct));
        AddCompetencies(id, b.Competencies!);
        db.Touch(m);
        await db.SaveChangesAsync(ct);
        return await Get(id, ct);
    }

    public async Task<CompetencyModelDto> Activate(Guid id, LearningVersionBody? b, CancellationToken ct)
    {
        await EnsureManage(ct);
        var m = await Load(id, b?.Version, ct);
        m.Activate();
        await db.SaveChangesAsync(ct);
        return await Get(id, ct);
    }

    public async Task<CompetencyModelDto> Archive(Guid id, LearningVersionBody? b, CancellationToken ct)
    {
        await EnsureManage(ct);
        var m = await Load(id, b?.Version, ct);
        m.Archive();
        await db.SaveChangesAsync(ct);
        return await Get(id, ct);
    }

    /// <summary>Копія у чернетку: так змінюють чинну модель, не чіпаючи минулих сесій.</summary>
    public async Task<CompetencyModelDto> Copy(Guid id, CancellationToken ct)
    {
        await EnsureManage(ct);
        var source = await Get(id, ct);
        const string Suffix = " — копія";
        var title = source.Title.Length + Suffix.Length > AssessmentLimits.MaxTitle ? source.Title[..(AssessmentLimits.MaxTitle - Suffix.Length)] : source.Title;
        // Копія тестової моделі лишається тестовою: позначку знімає лише своя, створена з нуля модель.
        var copy = new CompetencyModel(title + Suffix, source.Description, source.Scale, source.IsSample);
        db.CompetencyModels.Add(copy);
        AddCompetencies(copy.Id, source.Competencies.Select(c => new CompetencyBody(c.Category, c.Title, c.Description, c.Indicators)).ToList());
        await db.SaveChangesAsync(ct);
        return await Get(copy.Id, ct);
    }

    private async Task<CompetencyModel> Load(Guid id, uint? version, CancellationToken ct)
    {
        var m = await db.CompetencyModels.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw LearningAccess.ModelNotFound();
        db.Entry(m).Property<uint>("xmin").OriginalValue = AssessmentInput.Version(version);
        return m;
    }

    private void AddCompetencies(Guid modelId, IReadOnlyList<CompetencyBody> items)
    {
        for (var i = 0; i < items.Count; i++)
            db.Competencies.Add(new Competency(modelId, i, items[i].Category, items[i].Title!, items[i].Description, items[i].Indicators ?? []));
    }

    private static string[] Validate(CompetencyModelBody b)
    {
        AssessmentInput.Title(b.Title);
        if (b.Description is { Length: > AssessmentLimits.MaxDescription }) throw Invalid($"Опис — до {AssessmentLimits.MaxDescription} символів.");
        var scale = (b.Scale ?? []).Select(s => s?.Trim() ?? "").ToArray();
        if (scale.Length is < AssessmentLimits.MinScale or > AssessmentLimits.MaxScale || scale.Any(s => s.Length is 0 or > AssessmentLimits.MaxScaleLabel))
            throw Invalid($"Шкала — від {AssessmentLimits.MinScale} до {AssessmentLimits.MaxScale} рівнів, назва кожного — до {AssessmentLimits.MaxScaleLabel} символів.");
        var items = b.Competencies ?? [];
        if (items.Count is 0 or > AssessmentLimits.MaxCompetencies) throw Invalid($"Компетенцій — від 1 до {AssessmentLimits.MaxCompetencies}.");
        foreach (var c in items)
        {
            if (string.IsNullOrWhiteSpace(c.Title) || c.Title.Trim().Length > AssessmentLimits.MaxTitle) throw Invalid($"Назва компетенції — до {AssessmentLimits.MaxTitle} символів.");
            if (c.Category is { Length: > AssessmentLimits.MaxTitle } || c.Description is { Length: > AssessmentLimits.MaxDescription }) throw Invalid("Група або опис компетенції задовгі.");
            if (c.Indicators is { } list && (list.Count > AssessmentLimits.MaxIndicators || list.Any(i => i is null || i.Length > AssessmentLimits.MaxIndicator)))
                throw Invalid($"Індикаторів — до {AssessmentLimits.MaxIndicators}, кожен до {AssessmentLimits.MaxIndicator} символів.");
        }
        return scale;
    }

    private static AppException Invalid(string message) => new("model_invalid", message);
}

/// <summary>Спільні перевірки тіл запитів.</summary>
internal static class AssessmentInput
{
    public static uint Version(uint? version) =>
        version ?? throw new AppException("version_required", "Вкажіть версію (version): зміна не повинна перезаписати чужу.");

    public static void Title(string? title)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Trim().Length > AssessmentLimits.MaxTitle)
            throw new AppException("title_invalid", $"Назва — обов'язкова, до {AssessmentLimits.MaxTitle} символів.");
    }
}
