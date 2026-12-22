using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using FluentValidation.Results;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hrm.Modules.Recruiting.Application;

public static class ViewSettings
{
    public const string MaxPerUser = "recruiting.views-max-per-user";
    public const int DefaultMaxPerUser = 30;
}

/// <summary>Вид у вигляді, незалежному від того, системний він чи особистий.</summary>
internal sealed record ViewState(
    Guid Id, string Name, bool IsSystem, CandidateFilter Filter, CandidateSort Sort, IReadOnlyList<string> Columns, bool IsDefault,
    int SortOrder, uint? Version)
{
    public CandidateViewDto ToDto(int? count = null, bool timedOut = false) =>
        new(Id, Name, IsSystem, Filter, Sort, Columns, IsDefault, SortOrder, Version, count, timedOut);
}

/// <summary>
/// Системні види визначені в коді з фіксованими UUID (<c>md5('recruit.saved_view:system:&lt;код&gt;')::uuid</c>), тож однакові в
/// усіх середовищах; змінити чи видалити їх не можна (409 <c>view_read_only</c>), але можна скопіювати.
/// </summary>
public static class SystemViews
{
    public static Guid IdOf(string code) =>
        Guid.Parse(Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes($"recruit.saved_view:system:{code}"))));

    internal static readonly CandidateSort DefaultSort = new(SortField.CreatedAt, SortDirection.Desc);

    internal static readonly IReadOnlyList<ViewState> All =
    [
        Define("all", "Усі", new CandidateFilter(), 0),
        Define("mine", "Мої", new CandidateFilter(RecruiterIds: [CandidateFilterRules.Me]), 1),
        Define("overdue", "Прострочені", new CandidateFilter(Overdue: true), 2),
        Define("new_week", "Нові за тиждень", new CandidateFilter(Created: new DateRangeFilter(null, null, "this_week")), 3),
        Define("no_application", "Без найму", new CandidateFilter(HasActiveApplication: false), 4),
        Define("reserve", "Резерв", new CandidateFilter(InReserve: true), 5)
    ];

    private static ViewState Define(string code, string name, CandidateFilter filter, int order) =>
        new(IdOf(code), name, true, filter, DefaultSort, code == "reserve" ? [.. ViewColumns.Default, "reserve"] : ViewColumns.Default, code == "all", order, null);
}

/// <summary>Доступ до видів користувача: системні з коду, особисті з <c>recruit.saved_view</c>; чужий вид — 404.</summary>
internal sealed class SavedViewStore(RecruitingDbContext db, ICurrentUser user)
{
    public Guid OwnerId => user.UserId ?? throw new ForbiddenException();

    public static ViewState ToState(SavedView v, uint version) => new(
        v.Id, v.Name, false, ViewJson.Read(v.FilterJson, new CandidateFilter()), ViewJson.Read(v.SortJson, SystemViews.DefaultSort).Resolved(),
        ViewJson.Read<List<string>>(v.ColumnsJson, [.. ViewColumns.Default]), v.IsDefault, v.SortOrder + SystemViews.All.Count, version);

    public async Task<IReadOnlyList<ViewState>> List(CancellationToken ct)
    {
        var owner = OwnerId;
        var personal = await db.SavedViews.AsNoTracking().Where(v => v.OwnerUserId == owner && v.ListKey == ViewLists.Candidates)
            .OrderBy(v => v.SortOrder).ThenBy(v => v.CreatedAt).ThenBy(v => v.Id)
            .Select(v => new { View = v, Version = EF.Property<uint>(v, "xmin") }).ToListAsync(ct);
        var hasDefault = personal.Any(p => p.View.IsDefault);
        var system = SystemViews.All.Select(s => s.Id == SystemViews.All[0].Id ? s with { IsDefault = !hasDefault } : s);
        return [.. system, .. personal.Select(p => ToState(p.View, p.Version))];
    }

    /// <summary>Системний або власний вид; чужий і неіснуючий дають однаковий 404.</summary>
    public async Task<ViewState> Resolve(Guid id, CancellationToken ct)
    {
        if (SystemViews.All.FirstOrDefault(s => s.Id == id) is { } system) return system;
        var owner = OwnerId;
        var row = await db.SavedViews.AsNoTracking().Where(v => v.Id == id && v.OwnerUserId == owner && v.ListKey == ViewLists.Candidates)
            .Select(v => new { View = v, Version = EF.Property<uint>(v, "xmin") }).FirstOrDefaultAsync(ct);
        return row is null ? throw NotFound() : ToState(row.View, row.Version);
    }

    /// <summary>Власний (змінюваний) вид із відстеженням; для системного — 409 <c>view_read_only</c>.</summary>
    public async Task<SavedView> Own(Guid id, CancellationToken ct)
    {
        if (SystemViews.All.Any(s => s.Id == id))
            throw new AppException("view_read_only", "Системний вид не можна змінити чи видалити: скопіюйте його.", 409);
        var owner = OwnerId;
        return await db.SavedViews.FirstOrDefaultAsync(v => v.Id == id && v.OwnerUserId == owner && v.ListKey == ViewLists.Candidates, ct)
            ?? throw NotFound();
    }

    public uint VersionOf(SavedView view) => db.Entry(view).Property<uint>("xmin").CurrentValue;

    private static NotFoundException NotFound() => new("view_not_found", "Вид не знайдено.");
}

// ---- Список ----

public sealed record ListCandidateViewsQuery(bool Counts) : IQuery<IReadOnlyList<CandidateViewDto>>;

internal sealed class ListCandidateViewsHandler(SavedViewStore views, CandidateSearchEngine engine, RecruitingDbContext db, SearchBudgets budgets)
    : IQueryHandler<ListCandidateViewsQuery, IReadOnlyList<CandidateViewDto>>
{
    public async Task<IReadOnlyList<CandidateViewDto>> Handle(ListCandidateViewsQuery query, CancellationToken ct)
    {
        var all = await views.List(ct);
        if (!query.Counts) return all.Select(v => v.ToDto()).ToList();

        // Бюджет одного лічильника (SET LOCAL statement_timeout) і загальний бюджет усіх: коли загальний вичерпано, решта видів
        // отримує count: null, countTimedOut: true без запиту до БД.
        var deadline = new Deadline(budgets.ViewCounts);
        var result = new List<CandidateViewDto>();
        foreach (var view in all)
        {
            var (count, timedOut) = await TimedCount(view, deadline, ct);
            result.Add(view.ToDto(count, timedOut));
        }
        return result;
    }

    private async Task<(int? Count, bool TimedOut)> TimedCount(ViewState view, Deadline deadline, CancellationToken ct)
    {
        if (deadline.Remaining <= TimeSpan.Zero) return (null, true);
        // Той самий код, що й пошук (без рядка пошуку: у види він не потрапляє), в області користувача.
        var plan = await engine.Plan(view.Filter, null, ct);
        return await QueryBudget.Run(db, deadline, budgets.ViewCount, async _ => (int?)await engine.Count(plan, ct), ct);
    }
}

// ---- Створення, зміна, видалення, копія ----

public sealed record CreateCandidateViewCommand(CandidateViewRequest Request) : ICommand<CandidateViewDto>;
public sealed record UpdateCandidateViewCommand(Guid Id, CandidateViewRequest Request) : ICommand<CandidateViewDto>;
public sealed record DeleteCandidateViewCommand(Guid Id) : ICommand<bool>;
public sealed record CopyCandidateViewCommand(Guid Id) : ICommand<CandidateViewDto>;

internal static class ViewRequestRules
{
    public static void Apply<T>(AbstractValidator<T> validator, System.Linq.Expressions.Expression<Func<T, CandidateViewRequest>> request)
    {
        var get = request.Compile();
        validator.RuleFor(x => x).Custom((x, context) =>
        {
            var r = get(x);
            var errors = new List<ValidationFailure>();
            if (string.IsNullOrWhiteSpace(r.Name)) errors.Add(new ValidationFailure("name", "Вкажіть назву виду."));
            else if (r.Name.Trim().Length > 100) errors.Add(new ValidationFailure("name", "Назва виду не може бути довшою за 100 символів."));
            errors.AddRange(CandidateFilterRules.Validate(r.Filter));
            errors.AddRange(ViewColumns.Validate(r.Columns));
            foreach (var error in errors) context.AddFailure(error);
        });
    }
}

/// <summary>Спільне для створення, зміни й копії особистих видів.</summary>
internal static class ViewWrites
{
    /// <summary>Унікальна назва без урахування регістру: <c>(owner_user_id, list_key, lower(name))</c> (міграція SavedViewNameIgnoreCase).</summary>
    public const string NameIndex = "ux_saved_view_owner_list_lower_name";

    /// <summary>
    /// Блокування власника на час транзакції: дві паралельні вкладки не обійдуть ліміт видів, не візьмуть той самий
    /// <c>sort_order</c> і не зіткнуться на «виді за замовчуванням». Ключ — хеш рядка з id власника.
    /// </summary>
    public static async Task LockOwner(RecruitingDbContext db, Guid owner, CancellationToken ct)
    {
        var key = $"recruit.saved_view:{owner}";
        await db.Database.ExecuteSqlInterpolatedAsync($"select pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }

    public static AppException NameExists() => new("view_name_exists", "Вид з такою назвою вже є.", 409);

    /// <summary>Порушення унікальності назви (гонка, якої не побачила перевірка) — той самий 409 <c>view_name_exists</c>.</summary>
    public static bool IsNameConflict(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: NameIndex };
}

/// <summary>Назви особистих видів.</summary>
public static class ViewNames
{
    public const int MaxName = 100;

    /// <summary>
    /// Назва копії: «Назва (копія)», «Назва (копія) 2»… Обрізається <b>основа</b>, а суфікс лишається, тож обрізання до 100 символів
    /// не робить дві різні назви однаковими.
    /// </summary>
    public static string CopyName(string source, IReadOnlySet<string> takenLower)
    {
        for (var n = 1; ; n++)
        {
            var suffix = n == 1 ? " (копія)" : $" (копія) {n}";
            var stem = source.Length + suffix.Length > MaxName ? source[..(MaxName - suffix.Length)].TrimEnd() : source;
            var name = stem + suffix;
            if (!takenLower.Contains(name.ToLowerInvariant())) return name;
        }
    }
}

internal sealed class CreateCandidateViewValidator : AbstractValidator<CreateCandidateViewCommand>
{
    public CreateCandidateViewValidator() => ViewRequestRules.Apply(this, c => c.Request);
}

internal sealed class UpdateCandidateViewValidator : AbstractValidator<UpdateCandidateViewCommand>
{
    public UpdateCandidateViewValidator() => ViewRequestRules.Apply(this, c => c.Request);
}

internal sealed class CreateCandidateViewHandler(RecruitingDbContext db, SavedViewStore views, ISettings settings, CandidateSearchEngine engine)
    : ICommandHandler<CreateCandidateViewCommand, CandidateViewDto>
{
    public async Task<CandidateViewDto> Handle(CreateCandidateViewCommand command, CancellationToken ct)
    {
        var request = command.Request;
        var owner = views.OwnerId;
        await engine.Plan(request.Filter, null, ct); // коди етапів і джерел перевіряються тут, а не під час відкриття виду
        var max = await settings.Get(ViewSettings.MaxPerUser, ViewSettings.DefaultMaxPerUser, ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ViewWrites.LockOwner(db, owner, ct);
        var existing = await db.SavedViews.Where(v => v.OwnerUserId == owner && v.ListKey == ViewLists.Candidates).ToListAsync(ct);
        if (existing.Count >= max)
            throw new AppException("views_limit", $"Можна мати не більше {max} особистих видів. Видаліть непотрібні.", 422);
        var name = request.Name.Trim();
        if (existing.Any(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase))) throw ViewWrites.NameExists();

        var makeDefault = request.IsDefault == true;
        if (makeDefault) await ClearDefaults(db, existing, ct);
        var view = new SavedView(owner, name, ViewJson.Write(CandidateFilterRules.Normalize(request.Filter)),
            ViewJson.Write((request.Sort ?? SystemViews.DefaultSort).Resolved()), ViewJson.Write(request.Columns ?? ViewColumns.Default),
            makeDefault, existing.Count == 0 ? 0 : existing.Max(v => v.SortOrder) + 1);
        db.SavedViews.Add(view);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ViewWrites.IsNameConflict(ex))
        {
            throw ViewWrites.NameExists();
        }
        await transaction.CommitAsync(ct);
        return SavedViewStore.ToState(view, views.VersionOf(view)).ToDto();
    }

    internal static async Task ClearDefaults(RecruitingDbContext db, IEnumerable<SavedView> views, CancellationToken ct, Guid? except = null)
    {
        var changed = false;
        foreach (var v in views.Where(v => v.IsDefault && v.Id != except)) { v.ClearDefault(); changed = true; }
        // Частковий унікальний індекс «один вид за замовчуванням»: знімаємо старий до того, як ставимо новий.
        if (changed) await db.SaveChangesAsync(ct);
    }
}

internal sealed class UpdateCandidateViewHandler(RecruitingDbContext db, SavedViewStore views, CandidateSearchEngine engine)
    : ICommandHandler<UpdateCandidateViewCommand, CandidateViewDto>
{
    public async Task<CandidateViewDto> Handle(UpdateCandidateViewCommand command, CancellationToken ct)
    {
        var request = command.Request;
        var view = await views.Own(command.Id, ct);
        await engine.Plan(request.Filter, null, ct);
        var owner = views.OwnerId;
        var name = request.Name.Trim();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ViewWrites.LockOwner(db, owner, ct);
        if (await db.SavedViews.AnyAsync(v => v.OwnerUserId == owner && v.ListKey == ViewLists.Candidates && v.Id != view.Id
                                              && v.Name.ToLower() == name.ToLower(), ct))
            throw ViewWrites.NameExists();

        var makeDefault = request.IsDefault ?? view.IsDefault;
        if (makeDefault)
            await CreateCandidateViewHandler.ClearDefaults(db,
                await db.SavedViews.Where(v => v.OwnerUserId == owner && v.ListKey == ViewLists.Candidates && v.IsDefault && v.Id != view.Id).ToListAsync(ct),
                ct);
        if (request.Version is { } version) db.Entry(view).Property<uint>("xmin").OriginalValue = version;
        view.Replace(name, ViewJson.Write(CandidateFilterRules.Normalize(request.Filter)),
            ViewJson.Write((request.Sort ?? SystemViews.DefaultSort).Resolved()), ViewJson.Write(request.Columns ?? ViewColumns.Default), makeDefault);
        Concurrency.Touch(db, view); // застаріла версія — 409 concurrency, навіть якщо зміст не змінився
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ViewWrites.IsNameConflict(ex))
        {
            throw ViewWrites.NameExists();
        }
        await transaction.CommitAsync(ct);
        return SavedViewStore.ToState(view, views.VersionOf(view)).ToDto();
    }
}

internal sealed class DeleteCandidateViewHandler(RecruitingDbContext db, SavedViewStore views) : ICommandHandler<DeleteCandidateViewCommand, bool>
{
    public async Task<bool> Handle(DeleteCandidateViewCommand command, CancellationToken ct)
    {
        db.SavedViews.Remove(await views.Own(command.Id, ct));
        await db.SaveChangesAsync(ct);
        return true;
    }
}

internal sealed class CopyCandidateViewHandler(RecruitingDbContext db, SavedViewStore views, ISettings settings)
    : ICommandHandler<CopyCandidateViewCommand, CandidateViewDto>
{
    public async Task<CandidateViewDto> Handle(CopyCandidateViewCommand command, CancellationToken ct)
    {
        var source = await views.Resolve(command.Id, ct);
        var owner = views.OwnerId;
        var max = await settings.Get(ViewSettings.MaxPerUser, ViewSettings.DefaultMaxPerUser, ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ViewWrites.LockOwner(db, owner, ct);
        var existing = await db.SavedViews.AsNoTracking().Where(v => v.OwnerUserId == owner && v.ListKey == ViewLists.Candidates)
            .Select(v => new { v.Name, v.SortOrder }).ToListAsync(ct);
        if (existing.Count >= max)
            throw new AppException("views_limit", $"Можна мати не більше {max} особистих видів. Видаліть непотрібні.", 422);

        var name = ViewNames.CopyName(source.Name, existing.Select(v => v.Name.ToLowerInvariant()).ToHashSet());
        var view = new SavedView(owner, name, ViewJson.Write(CandidateFilterRules.Normalize(source.Filter)), ViewJson.Write(source.Sort.Resolved()),
            ViewJson.Write(source.Columns), false, existing.Count == 0 ? 0 : existing.Max(v => v.SortOrder) + 1);
        db.SavedViews.Add(view);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ViewWrites.IsNameConflict(ex))
        {
            throw ViewWrites.NameExists();
        }
        await transaction.CommitAsync(ct);
        return SavedViewStore.ToState(view, views.VersionOf(view)).ToDto();
    }
}
