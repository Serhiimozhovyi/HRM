using System.Globalization;
using Hrm.Modules.Settings.Domain;
using Hrm.Modules.Settings.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Security;
using Npgsql;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Settings.Application;

/// <summary>Налаштування з оголошення модуля й поточним значенням; <see cref="Editable"/> — чи має поточний користувач дозвіл змінювати його; <see cref="IsDefault"/> — рядка в БД немає, діє <see cref="Default"/>.</summary>
public sealed record SettingDto(
    string Key, string Title, string Module, string Type, string Value, string Default, bool IsDefault, decimal? Min, decimal? Max, uint Version,
    bool Editable = true);

public sealed record SettingsOverviewDto(IReadOnlyList<ToggleDto> Toggles, IReadOnlyList<SettingDto> Settings);

public sealed record ListSettingsQuery : IQuery<SettingsOverviewDto>;

internal static class SettingsViews
{
    public static string TypeName(SettingValueType type) => type switch
    {
        SettingValueType.Int => "int",
        SettingValueType.Decimal => "decimal",
        SettingValueType.Bool => "bool",
        SettingValueType.Time => "time",
        SettingValueType.IntList => "int-list",
        _ => "text"
    };

    public static SettingDto Dto(SettingDefinition d, SettingCatalog catalog, string? value, uint version, ICurrentUser user) =>
        new(d.Key, d.Title, catalog.ModuleByKey.GetValueOrDefault(d.Key, ""), TypeName(d.Type), value ?? d.Default, d.Default, value is null, d.Min, d.Max, version,
            user.Has(d.RequiredPermission));
}

internal sealed class ListSettingsHandler(SettingsDbContext db, FeatureCatalog features, SettingCatalog settings, ICurrentUser user)
    : IQueryHandler<ListSettingsQuery, SettingsOverviewDto>
{
    public async Task<SettingsOverviewDto> Handle(ListSettingsQuery query, CancellationToken ct)
    {
        var toggleRows = await db.FeatureToggles.AsNoTracking().Select(t => new { t.Key, t.Enabled, Version = EF.Property<uint>(t, "xmin") })
            .ToDictionaryAsync(t => t.Key, ct);
        var settingRows = await db.Settings.AsNoTracking().Select(s => new { s.Key, s.Value, Version = EF.Property<uint>(s, "xmin") })
            .ToDictionaryAsync(s => s.Key, ct);
        var toggles = features.All.OrderBy(d => d.Key).Select(d =>
            new ToggleDto(d.Key, d.Ticket, d.Title, d.Purpose, toggleRows.TryGetValue(d.Key, out var r) && r.Enabled, toggleRows.TryGetValue(d.Key, out var v) ? v.Version : 0)).ToList();
        var values = settings.All.OrderBy(d => d.Key).Select(d =>
            SettingsViews.Dto(d, settings, settingRows.TryGetValue(d.Key, out var r) ? r.Value : null, settingRows.TryGetValue(d.Key, out var v) ? v.Version : 0, user)).ToList();
        return new SettingsOverviewDto(toggles, values);
    }
}

// ---- Атомарне збереження ----

public sealed record SettingsBatchToggle(string Key, bool Enabled, uint Version);
public sealed record SettingsBatchValue(string Key, string Value, uint Version);

/// <summary>Помилка одного елемента: <c>kind</c> — <c>toggle</c> чи <c>setting</c>.</summary>
public sealed record SettingsBatchError(string Kind, string Key, string Code, string Message);

/// <summary>Версія елемента не збігається з поточною: хтось змінив його після завантаження форми.</summary>
public sealed record SettingsBatchConflict(string Kind, string Key, uint ExpectedVersion, uint CurrentVersion);

public sealed record SettingsBatchResult(IReadOnlyList<ToggleDto> Toggles, IReadOnlyList<SettingDto> Settings, int Changed);

public sealed record ApplySettingsBatchCommand(IReadOnlyList<SettingsBatchToggle>? Toggles, IReadOnlyList<SettingsBatchValue>? Settings)
    : ICommand<SettingsBatchResult>;

/// <summary>
/// Атомарне збереження форми налаштувань: усі тогли й значення в одній транзакції (один <c>SaveChanges</c>). Спершу перевіряються всі
/// елементи (ключ, тип, межі, <see cref="IFeatureGuard"/> для вмикання): будь-яка помилка — 422 <c>settings_batch_invalid</c> з переліком
/// помилок по ключах, і нічого не змінюється. Потім версії: розбіжність хоча б одного — 409 <c>settings_version_conflict</c> з переліком.
/// Журнал змін (<c>audit.change_log</c>) пише аудит-перехоплювач по кожному зміненому рядку; незмінені елементи не пишуться.
/// </summary>
internal sealed class ApplySettingsBatchHandler(
    SettingsDbContext db, FeatureCatalog features, SettingCatalog settings, IEnumerable<IFeatureGuard> guards, ICurrentUser user)
    : ICommandHandler<ApplySettingsBatchCommand, SettingsBatchResult>
{
    public const int MaxItems = 100;

    public async Task<SettingsBatchResult> Handle(ApplySettingsBatchCommand command, CancellationToken ct)
    {
        var toggles = command.Toggles ?? [];
        var values = command.Settings ?? [];
        var errors = new List<SettingsBatchError>();
        if (toggles.Count + values.Count == 0)
            throw new AppException("settings_batch_empty", "Немає що зберігати: передайте toggles чи settings.");
        if (toggles.Count + values.Count > MaxItems)
            throw new AppException("settings_batch_too_large", $"Не більше {MaxItems} елементів за раз.");

        // ---- 1. Перевірка кожного елемента без змін у БД ----
        var normalized = new Dictionary<string, string>();
        var toggleKeys = new HashSet<string>();
        foreach (var t in toggles)
        {
            if (string.IsNullOrWhiteSpace(t.Key) || !features.All.Any(d => d.Key == t.Key))
                errors.Add(new("toggle", t.Key, "toggle_not_found", $"Тогл «{t.Key}» не знайдено."));
            else if (!user.Has(SettingDefinition.DefaultPermission))
                errors.Add(new("toggle", t.Key, "toggle_not_editable", "Змінювати тогли може лише адміністратор із дозволом settings.toggle.write."));
            else if (!toggleKeys.Add(t.Key)) errors.Add(new("toggle", t.Key, "duplicate_key", "Ключ повторюється."));
        }
        var settingKeys = new HashSet<string>();
        foreach (var v in values)
        {
            var definition = string.IsNullOrWhiteSpace(v.Key) ? null : settings.All.FirstOrDefault(d => d.Key == v.Key);
            if (definition is null) errors.Add(new("setting", v.Key, "setting_not_found", $"Налаштування «{v.Key}» не знайдено або воно не редагується через API."));
            else if (!user.Has(definition.RequiredPermission))
                errors.Add(new("setting", v.Key, "setting_not_editable", $"Це налаштування змінює лише користувач із дозволом {definition.RequiredPermission}."));
            else if (!settingKeys.Add(definition.Key)) errors.Add(new("setting", v.Key, "duplicate_key", "Ключ повторюється."));
            else if (SettingValues.Validate(definition, v.Value) is { } bad) errors.Add(new("setting", v.Key, bad.Code, bad.Message));
            else normalized[v.Key] = SettingValues.Normalize(definition, v.Value);
        }

        var toggleRows = await db.FeatureToggles.Where(t => toggleKeys.Contains(t.Key)).ToDictionaryAsync(t => t.Key, ct);
        var settingRows = await db.Settings.Where(s => settingKeys.Contains(s.Key)).ToDictionaryAsync(s => s.Key, ct);

        // Існуючі перевірки вмикання (юридичний замок, заглушка BPMS, LMS, військовий облік) — для кожного тогла, що вмикається.
        foreach (var t in toggles.Where(t => toggleKeys.Contains(t.Key) && t.Enabled && !(toggleRows.TryGetValue(t.Key, out var row) && row.Enabled)))
        {
            try
            {
                foreach (var guard in guards) await guard.EnsureCanEnable(t.Key, ct);
            }
            catch (AppException ex)
            {
                errors.Add(new("toggle", t.Key, ex.Code, ex.Message));
            }
        }
        if (errors.Count > 0)
            throw new AppException("settings_batch_invalid", "Налаштування не збережено: виправте помилки й повторіть. Жодну зміну не застосовано.", 422,
                new Dictionary<string, object?> { ["errors"] = errors });

        // ---- 2. Версії: усе або нічого ----
        var conflicts = new List<SettingsBatchConflict>();
        foreach (var t in toggles)
        {
            var current = toggleRows.TryGetValue(t.Key, out var row) ? Version(row) : 0u;
            if (current != t.Version) conflicts.Add(new("toggle", t.Key, t.Version, current));
        }
        foreach (var v in values)
        {
            var current = settingRows.TryGetValue(v.Key, out var row) ? Version(row) : 0u;
            if (current != v.Version) conflicts.Add(new("setting", v.Key, v.Version, current));
        }
        if (conflicts.Count > 0)
            throw new AppException("settings_version_conflict", "Налаштування змінено після завантаження форми. Оновіть сторінку й повторіть. Жодну зміну не застосовано.", 409,
                new Dictionary<string, object?> { ["conflicts"] = conflicts });

        // ---- 3. Застосування одним SaveChanges ----
        // Рядки змінюємо в порядку ключів: два паралельні пакети беруть блокування в однаковому порядку й рідше дають взаємне блокування (40P01).
        var changed = 0;
        foreach (var t in toggles.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            var definition = features.All.First(d => d.Key == t.Key);
            if (!toggleRows.TryGetValue(t.Key, out var row))
            {
                // Рядка не було (тогол вимкнено за замовчуванням): вимкнення нічого не міняє, вмикання створює рядок.
                if (!t.Enabled) continue;
                row = new FeatureToggle(definition.Key, definition.Ticket, definition.Title, definition.Purpose, true);
                db.FeatureToggles.Add(row);
                toggleRows[t.Key] = row;
                changed++;
            }
            else if (row.Enabled != t.Enabled)
            {
                db.Entry(row).Property<uint>("xmin").OriginalValue = t.Version;
                row.SetEnabled(t.Enabled);
                changed++;
            }
        }
        foreach (var v in values.OrderBy(v => v.Key, StringComparer.Ordinal))
        {
            var value = normalized[v.Key];
            if (!settingRows.TryGetValue(v.Key, out var row))
            {
                row = new Setting(v.Key, value);
                db.Settings.Add(row);
                settingRows[v.Key] = row;
                changed++;
            }
            else if (row.Value != value)
            {
                db.Entry(row).Property<uint>("xmin").OriginalValue = v.Version;
                row.Set(value);
                changed++;
            }
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new AppException("settings_version_conflict", "Налаштування змінено паралельно. Оновіть сторінку й повторіть. Жодну зміну не застосовано.", 409);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure })
        {
            // Рядок, якого не було за версією 0, створили паралельно (23505), або база обрала жертвою взаємне блокування (40P01) чи
            // збій серіалізації (40001) двох паралельних пакетів: для клієнта це та сама відповідь, що й застаріла версія.
            throw new AppException("settings_version_conflict", "Налаштування змінено паралельно. Оновіть сторінку й повторіть. Жодну зміну не застосовано.", 409);
        }

        var toggleResult = toggles.Select(t =>
        {
            var d = features.All.First(x => x.Key == t.Key);
            return toggleRows.TryGetValue(t.Key, out var row)
                ? new ToggleDto(d.Key, d.Ticket, d.Title, d.Purpose, row.Enabled, Version(row))
                : new ToggleDto(d.Key, d.Ticket, d.Title, d.Purpose, false, 0);
        }).ToList();
        var settingResult = values.Select(v => SettingsViews.Dto(settings.All.First(d => d.Key == v.Key), settings, settingRows[v.Key].Value, Version(settingRows[v.Key]), user)).ToList();
        return new SettingsBatchResult(toggleResult, settingResult, changed);
    }

    private uint Version(Entity entity) => db.Entry(entity).Property<uint>("xmin").CurrentValue;
}

/// <summary>Перевірка й нормалізація значення за оголошенням налаштування (чисті функції, перевіряються юніт-тестами).</summary>
public static class SettingValues
{
    public sealed record Problem(string Code, string Message);

    /// <summary>Знак і десяткова крапка; без роздільників тисяч («1,000» не 1000: кома в IntList — роздільник) і без експоненти.</summary>
    private const NumberStyles DecimalStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

    /// <summary>Десяткове без зайвих нулів у дробовій частині: <c>1.50</c> → <c>1.5</c>, <c>007.0</c> → <c>7</c>, <c>-0.0</c> → <c>0</c>.</summary>
    private static string CanonicalDecimal(decimal number) =>
        number == 0 ? "0" : number.ToString("0.############################", CultureInfo.InvariantCulture);

    public static Problem? Validate(SettingDefinition d, string? raw)
    {
        var value = raw?.Trim() ?? "";
        switch (d.Type)
        {
            case SettingValueType.Int:
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) return new("setting_invalid_value", "Очікується ціле число.");
                return Range(d, i);
            case SettingValueType.Decimal:
                if (!decimal.TryParse(value, DecimalStyles, CultureInfo.InvariantCulture, out var m)) return new("setting_invalid_value", "Очікується число.");
                return Range(d, m);
            case SettingValueType.Bool:
                return value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : new("setting_invalid_value", "Очікується true або false.");
            case SettingValueType.Time:
                return TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                    ? null
                    : new("setting_invalid_value", "Очікується час у форматі ГГ:ХХ.");
            case SettingValueType.IntList:
                var parts = value.Split(',', StringSplitOptions.TrimEntries);
                if (value.Length == 0 || parts.Any(p => !int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)))
                    return new("setting_invalid_value", "Очікується список цілих чисел через кому.");
                return parts.Select(p => Range(d, int.Parse(p, CultureInfo.InvariantCulture))).FirstOrDefault(p => p is not null);
            default:
                return value.Length > d.MaxLength ? new("setting_too_long", $"Не більше {d.MaxLength} символів.") : null;
        }
    }

    private static Problem? Range(SettingDefinition d, decimal number)
    {
        if (d.Min is { } min && number < min) return new("setting_below_min", $"Не менше {min.ToString(CultureInfo.InvariantCulture)}.");
        if (d.Max is { } max && number > max) return new("setting_above_max", $"Не більше {max.ToString(CultureInfo.InvariantCulture)}.");
        return null;
    }

    /// <summary>Канонічний запис значення (після <see cref="Validate"/>): без пробілів, <c>true</c>/<c>false</c> малими, число без зайвих нулів (десяткові — див. <see cref="CanonicalDecimal"/>).</summary>
    public static string Normalize(SettingDefinition d, string? raw)
    {
        var value = raw?.Trim() ?? "";
        return d.Type switch
        {
            SettingValueType.Int => int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            SettingValueType.Decimal => CanonicalDecimal(decimal.Parse(value, DecimalStyles, CultureInfo.InvariantCulture)),
            SettingValueType.Bool => value.ToLowerInvariant(),
            SettingValueType.IntList => string.Join(",", value.Split(',', StringSplitOptions.TrimEntries).Select(p => int.Parse(p, CultureInfo.InvariantCulture))),
            _ => value
        };
    }
}
