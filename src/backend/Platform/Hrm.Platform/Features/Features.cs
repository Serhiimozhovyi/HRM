namespace Hrm.Platform.Features;

public interface IFeatureToggles
{
    Task<bool> IsEnabled(string key, CancellationToken ct = default);
}

public interface ISettings
{
    /// <summary>Значення з settings.setting або <paramref name="defaultConstant"/>, якщо рядка немає.</summary>
    Task<T> Get<T>(string key, T defaultConstant, CancellationToken ct = default) where T : IParsable<T>;
}
