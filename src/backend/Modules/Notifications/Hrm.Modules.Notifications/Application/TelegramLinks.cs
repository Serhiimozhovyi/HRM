using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Notifications.Domain;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

/// <summary>Мій Telegram. <c>Enabled</c> false — каналу немає; відключити чат можна й тоді.</summary>
public sealed record TelegramStatusDto(bool Enabled, bool Connected, DateTimeOffset? ConnectedAt, DateTimeOffset? CodeExpiresAt);

/// <summary>Код показується один раз. <c>Link</c> — посилання на бота з кодом, якщо ім'я бота задано.</summary>
public sealed record TelegramCodeDto(string Code, DateTimeOffset ExpiresAt, string? Link);

public sealed record TelegramConsentRequest(bool Consent);

/// <summary>Людина у списку: лише «підключено / ні», без id чату. <c>HasAccount</c> — підключає себе сама.</summary>
public sealed record TelegramPersonDto(
    Guid PersonId, string FullName, string? DepartmentName, string? PositionName, bool HasAccount, bool Connected, bool CanDisconnect, DateTimeOffset? CodeExpiresAt);

public sealed record TelegramTestMessageDto(long Id, bool Inbound, string ChatId, string Text, DateTimeOffset At);

public sealed record TelegramTestRequest(string? ChatId, string? Text);

/// <summary>Прив'язка чатів: свого (користувач) і людини без облікового запису (адміністратор навчання чи кадровик у своїй області, чужа — 404).</summary>
internal sealed class TelegramLinks(
    NotificationsDbContext db, TelegramChannel channel, TelegramProcessor processor, ITelegramBot bot, IFieldProtector protector, ICurrentUser user, IDataScope scope,
    IAccessDirectory access, IEmployeeDirectory people, IEmploymentFacts facts, IAccessLog accessLog, IConfiguration configuration, TimeProvider time)
{
    private const int MaxPeople = 100;
    private const string JournalEntity = "person_telegram";

    public async Task<TelegramStatusDto> Mine(CancellationToken ct)
    {
        var me = Me;
        var link = (await MyLinks(ct)).OrderBy(l => l.ConsentAt).FirstOrDefault();
        var now = time.GetUtcNow();
        var code = await db.TelegramCodes.AsNoTracking().Where(c => c.UserId == me && c.ExpiresAt > now).Select(c => (DateTimeOffset?)c.ExpiresAt).FirstOrDefaultAsync(ct);
        return new TelegramStatusDto(await channel.IsOn(ct), link is not null, link?.ConsentAt, code);
    }

    public async Task<TelegramCodeDto> IssueMine(TelegramConsentRequest body, CancellationToken ct)
    {
        await EnsureOn(ct);
        EnsureConsent(body);
        return await Issue(Me, null, TelegramRules.SelfCodeLife, ct);
    }

    public async Task DisconnectMine(CancellationToken ct)
    {
        var me = Me;
        foreach (var link in await MyLinks(ct)) await processor.Remove(link, ct);
        db.TelegramCodes.RemoveRange(await db.TelegramCodes.Where(c => c.UserId == me).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Пошук за ПІБ (від 3 символів); без пошуку — уже підключені люди без облікового запису й ті, кому видано чинний код. Лише своя область.</summary>
    public async Task<IReadOnlyList<TelegramPersonDto>> People(string? q, CancellationToken ct)
    {
        await EnsureOn(ct);
        var allowed = await scope.DepartmentIds(NotificationsPermissions.TelegramManage, ct);
        var now = time.GetUtcNow();
        List<Guid> ids;
        if (string.IsNullOrWhiteSpace(q))
            ids = await db.TelegramLinks.Where(l => l.PersonId != null).Select(l => l.PersonId!.Value)
                .Union(db.TelegramCodes.Where(c => c.PersonId != null && c.ExpiresAt > now).Select(c => c.PersonId!.Value)).ToListAsync(ct);
        else
            ids = q.Trim().Length < 3 ? [] : (await people.SearchInDepartments(q.Trim(), allowed.Unrestricted ? null : allowed.DepartmentIds, Today, 50, ct)).Select(h => h.PersonId).ToList();
        ids = await InScope(ids, allowed, ct);
        if (ids.Count == 0) return [];
        var cards = (await people.GetCards(ids, ct)).OrderBy(c => c.FullName, StringComparer.CurrentCulture).ThenBy(c => c.PersonId).Take(MaxPeople).ToList();
        ids = cards.Select(c => c.PersonId).ToList();
        var accounts = await access.FindActiveUsersByEmployees(ids, ct);
        var userIds = accounts.Values.ToList();
        var links = await db.TelegramLinks.AsNoTracking().Where(l => (l.PersonId != null && ids.Contains(l.PersonId.Value)) || (l.UserId != null && userIds.Contains(l.UserId.Value)))
            .Select(l => new { l.UserId, l.PersonId }).ToListAsync(ct);
        var codes = await db.TelegramCodes.AsNoTracking().Where(c => c.PersonId != null && ids.Contains(c.PersonId.Value) && c.ExpiresAt > now).ToDictionaryAsync(c => c.PersonId!.Value, c => c.ExpiresAt, ct);
        await accessLog.RecordMany(JournalEntity, ids, AccessActions.List, $"search={!string.IsNullOrWhiteSpace(q)};count={ids.Count}", ct);
        return cards.Select(c =>
        {
            Guid? account = accounts.TryGetValue(c.PersonId, out var u) ? u : null;
            var paper = links.Any(l => l.PersonId == c.PersonId);
            return new TelegramPersonDto(c.PersonId, c.FullName, c.DepartmentName, c.PositionName, account is not null, paper || (account is not null && links.Any(l => l.UserId == account)), paper,
                codes.TryGetValue(c.PersonId, out var until) ? until : null);
        }).ToList();
    }

    /// <summary>Код для папірця. Згоду людина дає двічі: просить код і сама надсилає його боту (текст згоди — на папірці).</summary>
    public async Task<TelegramCodeDto> IssueFor(Guid personId, TelegramConsentRequest body, CancellationToken ct)
    {
        await EnsureOn(ct);
        await EnsurePerson(personId, ct);
        EnsureConsent(body);
        if ((await access.FindActiveUsersByEmployees([personId], ct)).Count > 0)
            throw new AppException("telegram_has_account", "У людини є обліковий запис HRM: Telegram вона підключає сама у своїх налаштуваннях сповіщень.", 422);
        var code = await Issue(null, personId, TelegramRules.PaperCodeLife, ct);
        await accessLog.Record(JournalEntity, personId, AccessActions.View, ct);
        return code;
    }

    /// <summary>Знімає лише прив'язку за папірцем і чинний код; чат, який людина підключила сама, вимикає лише вона.</summary>
    public async Task DisconnectFor(Guid personId, CancellationToken ct)
    {
        await EnsurePerson(personId, ct);
        foreach (var link in await db.TelegramLinks.Where(l => l.PersonId == personId).ToListAsync(ct)) await processor.Remove(link, ct);
        db.TelegramCodes.RemoveRange(await db.TelegramCodes.Where(c => c.PersonId == personId).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
    }

    // ---- «Тестовий Telegram»: лише адаптер stub ----

    public async Task<IReadOnlyList<TelegramTestMessageDto>> TestMessages(CancellationToken ct)
    {
        await EnsureStub(ct);
        return (await db.TelegramStubMessages.AsNoTracking().OrderByDescending(m => m.Id).Take(100).ToListAsync(ct))
            .Select(m => new TelegramTestMessageDto(m.Id, m.Inbound, m.ChatId, m.Text, m.At)).ToList();
    }

    /// <summary>Повідомлення «від імені чату»: одразу обробляється й відправляється те, що чекало в черзі, щоб не чекати джоби.</summary>
    public async Task<IReadOnlyList<TelegramTestMessageDto>> TestSend(TelegramTestRequest body, CancellationToken ct)
    {
        await EnsureStub(ct);
        var chat = body.ChatId?.Trim() ?? "";
        var text = body.Text?.Trim() ?? "";
        if (chat.Length is 0 or > 64 || text.Length is 0 or > 1000) throw new AppException("validation", "Вкажіть чат (до 64 символів) і текст (до 1000).", 422);
        db.TelegramStubMessages.Add(new TelegramStubMessage(true, chat, text, time.GetUtcNow()));
        await db.SaveChangesAsync(ct);
        await processor.Receive(ct);
        await processor.SendPending(ct);
        return await TestMessages(ct);
    }

    private Guid Me => user.UserId ?? throw new ForbiddenException();

    private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TelegramTime.Kyiv).DateTime);

    private Task<List<TelegramLink>> MyLinks(CancellationToken ct)
    {
        var me = Me;
        var person = user.EmployeeId;
        return db.TelegramLinks.Where(l => l.UserId == me || (person != null && l.PersonId == person)).ToListAsync(ct);
    }

    private async Task<TelegramCodeDto> Issue(Guid? userId, Guid? personId, TimeSpan life, CancellationToken ct)
    {
        // Чинний код у людини один: новий скасовує попередній.
        db.TelegramCodes.RemoveRange(await db.TelegramCodes.Where(c => c.UserId == userId && c.PersonId == personId).ToListAsync(ct));
        var code = TelegramRules.NewCode();
        var until = time.GetUtcNow() + life;
        db.TelegramCodes.Add(new TelegramCode(userId, personId, protector.BlindIndex(BlindIndexPurposes.TelegramCode, code), until));
        await db.SaveChangesAsync(ct);
        var name = configuration[TelegramAdapters.BotUsernameKey]?.Trim().TrimStart('@');
        return new TelegramCodeDto(TelegramRules.Pretty(code), until, string.IsNullOrEmpty(name) ? null : $"https://t.me/{name}?start={code}");
    }

    private async Task EnsureOn(CancellationToken ct)
    {
        if (!await channel.IsOn(ct)) throw new NotFoundException("feature_disabled", "Функцію вимкнено.");
    }

    private async Task EnsureStub(CancellationToken ct)
    {
        if (bot.Name != TelegramAdapters.Stub) throw new NotFoundException("feature_disabled", "Функцію вимкнено.");
        await EnsureOn(ct);
    }

    private static void EnsureConsent(TelegramConsentRequest body)
    {
        if (!body.Consent) throw new AppException("telegram_consent_required", "Потрібна згода на нагадування в Telegram.", 422);
    }

    private async Task EnsurePerson(Guid personId, CancellationToken ct)
    {
        if ((await InScope([personId], await scope.DepartmentIds(NotificationsPermissions.TelegramManage, ct), ct)).Count == 0)
            throw new NotFoundException("person_not_found", "Працівника не знайдено.");
    }

    /// <summary>Лише ті, хто працює, і основне місце яких в області.</summary>
    private async Task<List<Guid>> InScope(IReadOnlyCollection<Guid> ids, DepartmentScope allowed, CancellationToken ct)
    {
        var result = new List<Guid>();
        foreach (var chunk in ids.Distinct().Chunk(500))
            result.AddRange((await facts.GetMainPlacements(chunk, Today, ct)).Where(p => p.Active && p.DepartmentId is { } d && allowed.Allows(d)).Select(p => p.PersonId));
        return result;
    }
}
