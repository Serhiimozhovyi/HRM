using System.Globalization;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Settings.Infrastructure;

internal sealed class FeatureTogglesService(SettingsDbContext db) : IFeatureToggles
{
    public Task<bool> IsEnabled(string key, CancellationToken ct = default) =>
        db.FeatureToggles.AsNoTracking().AnyAsync(t => t.Key == key && t.Enabled, ct);
}

internal sealed class SettingsService(SettingsDbContext db) : ISettings
{
    public async Task<T> Get<T>(string key, T defaultConstant, CancellationToken ct = default) where T : IParsable<T>
    {
        var value = await db.Settings.AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return value is not null && T.TryParse(value, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : defaultConstant;
    }
}
