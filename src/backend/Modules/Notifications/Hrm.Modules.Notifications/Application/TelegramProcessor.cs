using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Domain;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Veterans.Contracts;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Notifications.Application;

/// <summary>Відповіді бота: загальні, без імен і будь-яких даних про людину. Код у відповідях і журналі не повторюється.</summary>
internal static class TelegramReplies
{
    public const string Connected = "Готово, чат підключено. Сюди надходитимуть нагадування про навчання та адаптацію. Вимкнути будь-коли: /stop";
    public const string AlreadyConnected = "Цей чат уже підключено. Вимкнути нагадування: /stop";
    public const string OtherPerson = "Цей чат уже підключено до іншої людини. Щоб змінити, спершу надішліть /stop, а потім код ще раз.";
    public const string BadCode = "Код не підійшов або вже не діє. Візьміть новий код там, де отримали цей.";
    public const string Stopped = "Чат відключено, нагадувань більше не буде. Щоб увімкнути знову, потрібен новий код.";
    public const string NotConnected = "Цей чат не підключено.";
    public const string Help = "Надішліть код, який показав HRM або видав відділ навчання чи кадрів. Вимкнути нагадування: /stop";
}

/// <summary>Приймання вхідних, черга й прибирання каналу Telegram (ADR-0042).</summary>
internal sealed class TelegramProcessor(
    NotificationsDbContext db, ITelegramBot bot, TelegramChannel channel, IFieldProtector protector, IAccessDirectory access, IEmploymentFacts facts,
    IVeteranPostDelivery posts, IConfiguration configuration, TimeProvider time, ILogger<TelegramProcessor> logger) : ITelegramJobs
{
    private const int BatchSize = 50;
    private const int KeepDays = 30;
    private static readonly TimeSpan LeaseTime = TimeSpan.FromMinutes(5);

    public async Task<int> Receive(CancellationToken ct = default)
    {
        if (!await channel.IsOn(ct)) return 0;
        // Один приймач на всю систему: паралельний getUpdates Telegram теж забороняє.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext('notify.telegram-receive'))", ct);
        var count = 0;
        long offset = 0;
        while (await bot.Updates(offset, BatchSize, ct) is { Count: > 0 } updates)
        {
            foreach (var update in updates.Where(u => u.Private))
            {
                var reply = await Handle(update, ct);
                try
                {
                    await bot.Send(update.ChatId, reply, ct);
                }
                catch (TelegramException ex)
                {
                    // Прив'язка вже діє (чи знята); без відповіді людина просто повторить.
                    logger.LogWarning("Telegram: відповідь не надіслано ({Reason})", ex.Reason);
                }
            }
            count += updates.Count;
            offset = updates[^1].Id + 1;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return count;
    }

    private async Task<string> Handle(TelegramUpdate update, CancellationToken ct)
    {
        var current = await db.TelegramLinks.FirstOrDefaultAsync(l => l.ChatId == update.ChatId, ct);
        if (TelegramRules.IsStop(update.Text))
        {
            if (current is null) return TelegramReplies.NotConnected;
            await Remove(current, ct);
            await db.SaveChangesAsync(ct);
            return TelegramReplies.Stopped;
        }
        if (TelegramRules.ParseCode(update.Text) is not { } value) return current is null ? TelegramReplies.Help : TelegramReplies.AlreadyConnected;
        var now = time.GetUtcNow();
        var hash = protector.BlindIndex(BlindIndexPurposes.TelegramCode, value);
        var code = await db.TelegramCodes.FirstOrDefaultAsync(c => c.CodeHash == hash && c.ExpiresAt > now, ct);
        if (code is null || !await IsWorking(code.UserId, code.PersonId, ct)) return TelegramReplies.BadCode;
        if (current is not null && (current.UserId != code.UserId || current.PersonId != code.PersonId)) return TelegramReplies.OtherPerson;
        var link = current ?? await db.TelegramLinks.FirstOrDefaultAsync(l => l.UserId == code.UserId && l.PersonId == code.PersonId, ct);
        if (link is null) db.TelegramLinks.Add(new TelegramLink(code.UserId, code.PersonId, update.ChatId, now));
        else link.Connect(update.ChatId, now);
        db.TelegramCodes.Remove(code);
        await db.SaveChangesAsync(ct);
        return TelegramReplies.Connected;
    }

    private async Task<bool> IsWorking(Guid? userId, Guid? personId, CancellationToken ct) =>
        userId is { } u ? (await access.GetActiveUsers([u], ct)).Count > 0
            : personId is { } p && (await facts.GetPlacements([p], Today(), ct)).Any(x => x.Active);

    private DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TelegramTime.Kyiv).DateTime);

    /// <summary>Знімає прив'язку разом з усією її чергою (без збереження).</summary>
    public async Task Remove(TelegramLink link, CancellationToken ct)
    {
        var target = link.Id.ToString("N");
        db.TelegramOutbox.RemoveRange(await db.TelegramOutbox.Where(m => m.Target == target).ToListAsync(ct));
        db.TelegramLinks.Remove(link);
    }

    public async Task<int> SendPending(CancellationToken ct = default)
    {
        var sent = 0;
        if (await channel.IsOn(ct))
        {
            foreach (var item in await Claim(ct)) sent += await SendOne(item, ct) ? 1 : 0;
        }
        else
        {
            // Канал вимкнули, коли допис уже чекав: повертаємо його людині. Нагадування просто застаріють.
            // Допис, на якому обробник обірвався (оренда спливла), — так само: інакше він лишився б «у черзі», доки канал не ввімкнуть.
            var now = time.GetUtcNow();
            foreach (var item in await db.TelegramOutbox.Where(m => m.PublicationId != null
                && (m.Status == TelegramStatuses.Pending || (m.Status == TelegramStatuses.Sending && m.NextAttemptAt < now))).ToListAsync(ct))
                item.MarkFailed("telegram_disabled", true, null, now);
            await db.SaveChangesAsync(ct);
        }
        await Report(ct);
        return sent;
    }

    private async Task<bool> SendOne(TelegramOutboxItem item, CancellationToken ct)
    {
        TelegramLink? link = null;
        try
        {
            string? chat;
            if (item.PublicationId is { } publication)
            {
                // Допис могли вже опублікувати вручну або вимкнути бота: дозвіл перевіряється в мить надсилання.
                var d = await posts.GetDelivery(publication, ct);
                if (d is not { Allowed: true })
                {
                    if (d?.Reason is { } reason and not "not_queued") item.MarkFailed(reason, true, null, time.GetUtcNow());
                    else item.Skip("not_queued");
                    await db.SaveChangesAsync(ct);
                    return false;
                }
                chat = TelegramAdapters.VeteransChannel(configuration);
                if (chat is null) throw new TelegramException("telegram_no_channel", permanent: true);
            }
            else
            {
                link = Guid.TryParseExact(item.Target, "N", out var id) ? await db.TelegramLinks.FirstOrDefaultAsync(l => l.Id == id, ct) : null;
                if (link is null || item.ExpiresAt <= time.GetUtcNow())
                {
                    item.Skip(link is null ? "unlinked" : "expired");
                    await db.SaveChangesAsync(ct);
                    return false;
                }
                chat = link.ChatId;
            }
            var result = await bot.Send(chat, item.Text, ct);
            item.MarkSent(time.GetUtcNow(), result.Url);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var known = ex as TelegramException;
            var reason = known?.Reason ?? "unavailable";
            logger.LogWarning("Telegram: повідомлення {MessageId} не надіслано ({Reason})", item.Id, reason);
            item.MarkFailed(item.IsPost && reason == "unavailable" ? "telegram_unavailable" : reason, known?.Permanent ?? false, known?.RetryAfter, time.GetUtcNow());
            // Людина заблокувала бота: це відмова, прив'язки більше немає.
            if (known?.Blocked == true && link is not null) await Remove(link, ct);
        }
        await db.SaveChangesAsync(ct);
        return item.Status == TelegramStatuses.Sent;
    }

    /// <summary>
    /// FOR UPDATE SKIP LOCKED + оренда, як у черзі листів. Допис з простроченою орендою вдруге не береться: невідомо, чи він вийшов, тож стає <c>failed</c>, і
    /// координатор дивиться в канал.
    /// </summary>
    private async Task<List<TelegramOutboxItem>> Claim(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = time.GetUtcNow();
        var ids = await db.Database.SqlQuery<Guid>($"""
            select id as "Value" from notify.telegram_outbox
            where (status = 'pending' and (next_attempt_at is null or next_attempt_at <= {now}))
               or (status = 'sending' and next_attempt_at <= {now})
            order by id
            limit {BatchSize}
            for update skip locked
            """).ToListAsync(ct);
        var batch = await db.TelegramOutbox.Where(m => ids.Contains(m.Id)).OrderBy(m => m.Id).ToListAsync(ct);
        foreach (var item in batch.Where(i => i.IsPost && i.Status == TelegramStatuses.Sending)) item.MarkFailed("telegram_unknown", true, null, now);
        batch = batch.Where(i => i.IsOpen).ToList();
        foreach (var item in batch) item.Lease(now + LeaseTime);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return batch;
    }

    /// <summary>Передає результат дописів у Veterans окремим кроком: збій між надсиланням і позначкою не лишає допис «надсилається» назавжди.</summary>
    private async Task Report(CancellationToken ct)
    {
        var done = await db.TelegramOutbox.Where(m => m.PublicationId != null && m.ReportedAt == null
            && (m.Status == TelegramStatuses.Sent || m.Status == TelegramStatuses.Failed || m.Status == TelegramStatuses.Skipped)).OrderBy(m => m.Id).Take(BatchSize).ToListAsync(ct);
        foreach (var item in done)
        {
            var id = item.PublicationId!.Value;
            if (item.Status == TelegramStatuses.Sent) await posts.MarkPublished(id, item.ExternalUrl, ct);
            else if (item.Status == TelegramStatuses.Failed) await posts.MarkFailed(id, item.LastError ?? "telegram_unavailable", ct);
            item.MarkReported(time.GetUtcNow());
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<int> Purge(CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var cutoff = now.AddDays(-KeepDays);
        db.TelegramCodes.RemoveRange(await db.TelegramCodes.Where(c => c.ExpiresAt < now).ToListAsync(ct));
        // Дописи не чіпаємо: рядок береже від повторної публікації; його стирає ретенція дописів (veterans.post-purged).
        db.TelegramOutbox.RemoveRange(await db.TelegramOutbox.Where(m => m.PublicationId == null && m.CreatedAt < cutoff).ToListAsync(ct));
        db.TelegramStubMessages.RemoveRange(await db.TelegramStubMessages.Where(m => m.At < cutoff).ToListAsync(ct));
        foreach (var chunk in (await db.TelegramLinks.ToListAsync(ct)).Chunk(500))
        {
            var users = (await access.GetActiveUsers(chunk.Where(l => l.UserId != null).Select(l => l.UserId!.Value).ToList(), ct)).Select(u => u.UserId).ToHashSet();
            var persons = chunk.Where(l => l.PersonId != null).Select(l => l.PersonId!.Value).ToList();
            var working = persons.Count == 0 ? [] : (await facts.GetPlacements(persons, Today(), ct)).Where(p => p.Active).Select(p => p.PersonId).ToHashSet();
            foreach (var link in chunk.Where(l => l.UserId is { } u ? !users.Contains(u) : !working.Contains(l.PersonId!.Value))) await Remove(link, ct);
        }
        return await db.SaveChangesAsync(ct);
    }
}
