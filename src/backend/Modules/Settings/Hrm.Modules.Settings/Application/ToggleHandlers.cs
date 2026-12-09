using FluentValidation;
using Hrm.Modules.Settings.Domain;
using Hrm.Modules.Settings.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Settings.Application;

public sealed record ToggleDto(string Key, string Ticket, string Title, string Purpose, bool Enabled);

public sealed record ListTogglesQuery : IQuery<IReadOnlyList<ToggleDto>>;

internal sealed class ListTogglesHandler(SettingsDbContext db, FeatureCatalog catalog)
    : IQueryHandler<ListTogglesQuery, IReadOnlyList<ToggleDto>>
{
    public async Task<IReadOnlyList<ToggleDto>> Handle(ListTogglesQuery query, CancellationToken ct)
    {
        var rows = await db.FeatureToggles.AsNoTracking().ToDictionaryAsync(t => t.Key, ct);
        return catalog.All
            .Select(d => new ToggleDto(d.Key, d.Ticket, d.Title, d.Purpose, rows.TryGetValue(d.Key, out var r) && r.Enabled))
            .OrderBy(t => t.Key)
            .ToList();
    }
}

public sealed record SetToggleCommand(string Key, bool Enabled) : ICommand<ToggleDto>;

internal sealed class SetToggleValidator : AbstractValidator<SetToggleCommand>
{
    public SetToggleValidator() => RuleFor(x => x.Key).NotEmpty().WithMessage("Ключ тоглу обов'язковий.");
}

internal sealed class SetToggleHandler(SettingsDbContext db, FeatureCatalog catalog, IEnumerable<IFeatureGuard> guards)
    : ICommandHandler<SetToggleCommand, ToggleDto>
{
    public async Task<ToggleDto> Handle(SetToggleCommand command, CancellationToken ct)
    {
        var definition = catalog.All.FirstOrDefault(d => d.Key == command.Key)
            ?? throw new NotFoundException("toggle_not_found", $"Тогл «{command.Key}» не знайдено.");
        // Модулі можуть заборонити вмикання (напр. юридичний замок AI Tasks): 409 до будь-якої зміни.
        if (command.Enabled)
            foreach (var guard in guards) await guard.EnsureCanEnable(command.Key, ct);
        var row = await db.FeatureToggles.FirstOrDefaultAsync(t => t.Key == command.Key, ct);
        if (row is null)
        {
            row = new FeatureToggle(definition.Key, definition.Ticket, definition.Title, definition.Purpose, command.Enabled);
            db.FeatureToggles.Add(row);
        }
        else row.SetEnabled(command.Enabled);
        await db.SaveChangesAsync(ct);
        return new ToggleDto(row.Key, row.Ticket, row.Title, row.Purpose, row.Enabled);
    }
}
