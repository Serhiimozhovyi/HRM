using FluentValidation;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

// Налаштування етапів воронки (БВ-10). Код етапу сталий: історія, фільтри й інші модулі посилаються на нього, змінюється лише назва.

/// <summary><see cref="ActiveCount"/> — скільки кандидатів зараз на етапі; <see cref="CanSwitchOff"/> — чи дозволяє логіка вимкнути етап узагалі.</summary>
public sealed record StageSettingsDto(
    string Code, string Name, int SortOrder, int? SlaDays, bool IsTerminal, bool HasLetter, bool LetterAvailable, bool NotifyManager,
    bool IsActive, bool IsSystem, bool CanSwitchOff, int ActiveCount, uint Version);

public sealed record StageSettingsQuery : IQuery<IReadOnlyList<StageSettingsDto>>;

internal static class StageSettings
{
    /// <summary>Етапи спільні для всіх підрозділів: область одного підрозділу їх не змінює.</summary>
    public static async Task EnsureAllowed(IDataScope scope, CancellationToken ct)
    {
        if (!(await scope.DepartmentIds(SettingDefinition.HrPolicyPermission, ct)).Unrestricted)
            throw new AppException("stage_settings_forbidden", "Етапи спільні для всієї компанії: їх змінює HR-адміністратор з доступом до всіх підрозділів.", 403);
    }

    public static async Task<IReadOnlyList<StageSettingsDto>> List(RecruitingDbContext db, CancellationToken ct)
    {
        var counts = await db.Applications.AsNoTracking().Where(a => a.Status == ApplicationStatus.Active)
            .GroupBy(a => a.StageCode).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var rows = await db.Stages.AsNoTracking().OrderBy(s => s.SortOrder)
            .Select(s => new { Stage = s, Version = EF.Property<uint>(s, "xmin") }).ToListAsync(ct);
        return rows.Select(r => new StageSettingsDto(
            r.Stage.Code, r.Stage.Name, r.Stage.SortOrder, r.Stage.SlaDays, r.Stage.IsTerminal, r.Stage.CandidateTemplate is not null,
            r.Stage.Code != StageCodes.Hired, r.Stage.NotifyManager, r.Stage.IsActive, StageRules.IsSystem(r.Stage.Code),
            StageRules.CanSwitchOff(r.Stage.Code), counts.GetValueOrDefault(r.Stage.Code), r.Version)).ToList();
    }

    public static async Task<PipelineStage> Load(RecruitingDbContext db, string code, uint? version, CancellationToken ct)
    {
        var stage = await db.Stages.FirstOrDefaultAsync(s => s.Code == code, ct) ?? throw new NotFoundException("stage_not_found", "Етап не знайдено.");
        if (version is { } expected) db.Entry(stage).Property<uint>("xmin").OriginalValue = expected;
        return stage;
    }

    /// <summary>Етапи з кроком 10; найм і відмова завжди в кінці.</summary>
    public static void Renumber(IEnumerable<PipelineStage> working, IEnumerable<PipelineStage> terminal)
    {
        var next = 10;
        foreach (var stage in working.Concat(terminal))
        {
            stage.PlaceAt(next);
            next += 10;
        }
    }
}

internal sealed class StageSettingsHandler(RecruitingDbContext db, IDataScope scope) : IQueryHandler<StageSettingsQuery, IReadOnlyList<StageSettingsDto>>
{
    public async Task<IReadOnlyList<StageSettingsDto>> Handle(StageSettingsQuery query, CancellationToken ct)
    {
        await StageSettings.EnsureAllowed(scope, ct);
        return await StageSettings.List(db, ct);
    }
}

/// <summary><paramref name="Code"/> порожній — новий власний етап.</summary>
public sealed record SaveStageCommand(string? Code, string Name, int? SlaDays, bool HasLetter, bool NotifyManager, uint? Version)
    : ICommand<IReadOnlyList<StageSettingsDto>>;

internal sealed class SaveStageValidator : AbstractValidator<SaveStageCommand>
{
    public SaveStageValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Вкажіть назву етапу.").MaximumLength(60).WithMessage("Назва не довша за 60 символів.");
        RuleFor(x => x.SlaDays).InclusiveBetween(1, 90).WithMessage("Строк має бути від 1 до 90 днів.");
    }
}

internal sealed class SaveStageHandler(RecruitingDbContext db, IDataScope scope) : ICommandHandler<SaveStageCommand, IReadOnlyList<StageSettingsDto>>
{
    public async Task<IReadOnlyList<StageSettingsDto>> Handle(SaveStageCommand command, CancellationToken ct)
    {
        await StageSettings.EnsureAllowed(scope, ct);
        var name = command.Name.Trim();
        var stages = await db.Stages.OrderBy(s => s.SortOrder).ToListAsync(ct);
        if (stages.Any(s => s.Code != command.Code && string.Equals(s.Name, name, StringComparison.CurrentCultureIgnoreCase)))
            throw new AppException("stage_name_taken", "Етап із такою назвою вже є.", 409);

        if (command.Code is { } code)
        {
            var stage = await StageSettings.Load(db, code, command.Version, ct);
            stage.Configure(name, command.SlaDays, command.HasLetter, command.NotifyManager);
        }
        else
        {
            if (stages.Count >= StageRules.MaxStages)
                throw new AppException("stage_limit", $"Етапів може бути не більше {StageRules.MaxStages}.", 409);
            var stage = PipelineStage.Custom(name, 0, command.SlaDays, command.HasLetter, command.NotifyManager);
            db.Stages.Add(stage);
            var working = stages.Where(s => !s.IsTerminal).ToList();
            working.Insert(working.FindIndex(s => s.Code == StageCodes.Offer), stage);
            StageSettings.Renumber(working, stages.Where(s => s.IsTerminal));
        }
        await db.SaveChangesAsync(ct);
        return await StageSettings.List(db, ct);
    }
}

public sealed record OrderStagesCommand(IReadOnlyList<string> Codes) : ICommand<IReadOnlyList<StageSettingsDto>>;

internal sealed class OrderStagesValidator : AbstractValidator<OrderStagesCommand>
{
    public OrderStagesValidator() => RuleFor(x => x.Codes).NotEmpty().WithMessage("Передайте порядок етапів.");
}

internal sealed class OrderStagesHandler(RecruitingDbContext db, IDataScope scope) : ICommandHandler<OrderStagesCommand, IReadOnlyList<StageSettingsDto>>
{
    public async Task<IReadOnlyList<StageSettingsDto>> Handle(OrderStagesCommand command, CancellationToken ct)
    {
        await StageSettings.EnsureAllowed(scope, ct);
        var stages = await db.Stages.OrderBy(s => s.SortOrder).ToListAsync(ct);
        var working = stages.Where(s => !s.IsTerminal).ToDictionary(s => s.Code);
        if (command.Codes.Count != working.Count || command.Codes.Distinct().Count() != working.Count || !command.Codes.All(working.ContainsKey))
            throw new AppException("stage_list_changed", "Перелік етапів уже змінився. Оновіть сторінку й повторіть.", 409);
        if (StageRules.OrderError(command.Codes) is { } error) throw new AppException("stage_order_invalid", error);
        StageSettings.Renumber(command.Codes.Select(c => working[c]), stages.Where(s => s.IsTerminal));
        await db.SaveChangesAsync(ct);
        return await StageSettings.List(db, ct);
    }
}

public sealed record SwitchStageCommand(string Code, bool IsActive, uint? Version) : ICommand<IReadOnlyList<StageSettingsDto>>;

internal sealed class SwitchStageHandler(RecruitingDbContext db, IDataScope scope) : ICommandHandler<SwitchStageCommand, IReadOnlyList<StageSettingsDto>>
{
    public async Task<IReadOnlyList<StageSettingsDto>> Handle(SwitchStageCommand command, CancellationToken ct)
    {
        await StageSettings.EnsureAllowed(scope, ct);
        var stage = await StageSettings.Load(db, command.Code, command.Version, ct);
        if (command.IsActive) stage.SwitchOn();
        // Перехід, що стартував до вимкнення, може лишити тут кандидата: дошка тоді показує вимкнений етап, доки його не переведуть далі.
        else stage.SwitchOff(await db.Applications.CountAsync(a => a.StageCode == stage.Code && a.Status == ApplicationStatus.Active, ct));
        await db.SaveChangesAsync(ct);
        return await StageSettings.List(db, ct);
    }
}
