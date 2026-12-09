using Microsoft.AspNetCore.Authentication;

namespace Hrm.Platform.Security;

public enum SessionVerdict { Valid, Renew, Reject }

/// <summary>
/// Правила cookie-сесії BFF: абсолютний строк у квитку (без ковзного продовження) і періодична
/// перевірка, що користувач досі активний.
/// </summary>
public static class SessionPolicy
{
    public const string CheckedAtKey = "hrm.checked_at";
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);
    public static readonly TimeSpan RecheckEvery = TimeSpan.FromMinutes(15);

    public static void OnSignIn(AuthenticationProperties properties, DateTimeOffset now)
    {
        properties.IsPersistent = false;
        properties.IssuedUtc = now;
        properties.ExpiresUtc = now + Lifetime;
        properties.Items[CheckedAtKey] = now.ToString("O");
    }

    public static async Task<SessionVerdict> Evaluate(
        AuthenticationProperties properties, DateTimeOffset now, Func<Task<bool>> isActive)
    {
        if (properties.ExpiresUtc is not { } expires || expires <= now) return SessionVerdict.Reject;
        if (properties.IssuedUtc is { } issued && issued + Lifetime <= now) return SessionVerdict.Reject;

        var checkedAt = properties.Items.TryGetValue(CheckedAtKey, out var raw)
            && DateTimeOffset.TryParse(raw, null, System.Globalization.DateTimeStyles.RoundtripKind, out var parsed)
                ? parsed
                : DateTimeOffset.MinValue;
        if (now - checkedAt < RecheckEvery) return SessionVerdict.Valid;

        if (!await isActive()) return SessionVerdict.Reject;
        properties.Items[CheckedAtKey] = now.ToString("O");
        return SessionVerdict.Renew;
    }
}
