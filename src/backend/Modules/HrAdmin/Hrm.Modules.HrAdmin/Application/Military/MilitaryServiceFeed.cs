using System.Globalization;
using System.Text;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.HrAdmin.Contracts.VeteransFeed;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Стрічка статусу служби для Veterans (ADR-0020) над <c>hradmin.military_change</c> видів <c>mobilized</c> і <c>demobilized</c>, порядок <c>(at, id)</c>.
/// Подвійний замок: без <c>hr-military</c> (і висновку юриста, <see cref="MilitaryGate"/>) сторінка порожня, курсор не рухається. Порядок fail-closed: спершу рядок
/// <c>military_record</c> / <c>feed_read</c> в <c>audit.access_log</c> (id записів сторінки), потім дані. Назовні — лише id зміни, особа, вид і дата.
/// </summary>
internal sealed class MilitaryServiceFeed(HrAdminDbContext db, MilitaryGate gate, MilitaryCrypto crypto, IAccessLog accessLog) : IMilitaryServiceFeed
{
    public const string EntityType = "military_record";
    public const int MaxTake = 500;
    private static readonly string[] Kinds = [MilitaryChangeKinds.Mobilized, MilitaryChangeKinds.Demobilized];
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public string CursorAt(DateTimeOffset since) => Encode(since.ToUniversalTime(), Guid.Empty);

    public DateTimeOffset? CursorTime(string cursor)
    {
        try
        {
            return Decode(cursor)?.At;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public Task<bool> IsAvailable(CancellationToken ct = default) => gate.IsOn(ct);

    public async Task<MilitaryServicePage> ListServiceChanges(string? cursor, int take, CancellationToken ct = default)
    {
        var after = Decode(cursor);
        if (!await gate.IsOn(ct)) return new MilitaryServicePage([], cursor);
        take = Math.Clamp(take, 1, MaxTake);

        var kinds = Kinds.ToList();
        var q = db.MilitaryChanges.AsNoTracking().Where(c => kinds.Contains(c.Kind));
        if (after is { } a)
        {
            var at = a.At;
            var id = a.Id;
            q = q.Where(c => c.At > at || (c.At == at && c.Id.CompareTo(id) > 0));
        }
        var rows = await q.OrderBy(c => c.At).ThenBy(c => c.Id)
            .Join(db.MilitaryRecords.AsNoTracking(), c => c.RecordId, r => r.Id,
                (c, r) => new { c.Id, c.At, c.Kind, c.Values, RecordId = r.Id, r.PersonId, r.MobilizedOn, r.DemobilizedOn })
            .Take(take).ToListAsync(ct);
        // Порожня сторінка: рядок журналу без записів (факт читання), позиція не змінюється.
        if (rows.Count == 0)
        {
            await accessLog.RecordMany(EntityType, [Guid.Empty], AccessActions.FeedRead, $"consumer=veterans;count=0;cursor={(cursor is null ? "-" : "set")}", ct);
            return new MilitaryServicePage([], cursor);
        }

        // Fail-closed: журнал (id записів військового обліку сторінки) до того, як дані залишать модуль.
        await accessLog.RecordMany(EntityType, rows.Select(r => r.RecordId).Distinct().ToList(), AccessActions.FeedRead,
            $"consumer=veterans;count={rows.Count};cursor={(cursor is null ? "-" : "set")}", ct);
        var items = rows.Select(r => new MilitaryServiceChange(r.Id, r.PersonId, r.Kind == MilitaryChangeKinds.Mobilized ? MilitaryServiceChanges.Mobilized : MilitaryServiceChanges.Demobilized,
            ChangedOn(r.Id, r.Kind, r.Values, r.MobilizedOn, r.DemobilizedOn, r.At))).ToList();
        return new MilitaryServicePage(items, Encode(rows[^1].At, rows[^1].Id));
    }

    /// <summary>
    /// Дата зміни: значення <c>mobilized_on</c>/<c>demobilized_on</c> «стало» з (зашифрованого) журналу змін, інакше поточна дата запису, інакше день запису зміни за
    /// Києвом. Інші поля журналу назовні не йдуть.
    /// </summary>
    private DateOnly ChangedOn(Guid changeId, string kind, string values, DateOnly? mobilizedOn, DateOnly? demobilizedOn, DateTimeOffset at)
    {
        var field = kind == MilitaryChangeKinds.Mobilized ? MilitaryFields.MobilizedOn : MilitaryFields.DemobilizedOn;
        try
        {
            if (crypto.UnprotectChange(changeId, values).TryGetValue(field, out var v)
                && DateOnly.TryParseExact(v.Became, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Пошкоджений шифр не зупиняє стрічку: беремо дату запису.
        }
        var current = kind == MilitaryChangeKinds.Mobilized ? mobilizedOn : demobilizedOn;
        return current ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, Kyiv).DateTime);
    }

    private sealed record Position(DateTimeOffset At, Guid Id);

    // Курсор непрозорий для споживача: версія, мікросекунди UTC (точність timestamptz) і id зміни в base64url.
    private static string Encode(DateTimeOffset at, Guid id)
    {
        var micros = (at.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / 10;
        return Convert.ToBase64String(Encoding.ASCII.GetBytes($"m1:{micros.ToString(CultureInfo.InvariantCulture)}:{id:N}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static Position? Decode(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor)) return null;
        try
        {
            var b64 = cursor.Replace('-', '+').Replace('_', '/');
            b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
            var parts = Encoding.ASCII.GetString(Convert.FromBase64String(b64)).Split(':');
            if (parts.Length == 3 && parts[0] == "m1" && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var micros) && Guid.TryParseExact(parts[2], "N", out var id))
                return new Position(DateTimeOffset.UnixEpoch.AddTicks(micros * 10), id);
        }
        catch (FormatException)
        {
        }
        throw new ArgumentException("Курсор стрічки статусу служби недійсний.", nameof(cursor));
    }
}
