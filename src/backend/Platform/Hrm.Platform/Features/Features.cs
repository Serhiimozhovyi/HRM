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

/// <summary>
/// Перевірка перед зміною тоглу: модуль може заборонити вмикання (напр. юридичний замок AI Tasks). Кидає AppException.
/// Settings викликає всі зареєстровані перевірки, нічого не знаючи про модулі.
/// </summary>
public interface IFeatureGuard
{
    Task EnsureCanEnable(string key, CancellationToken ct = default);
}
