using System.Security.Cryptography;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Psychology.Application;

/// <summary>Відповідь опитування: захід (у тілі, не в шляху — ADR-0027), оцінка 1–5 і необов'язковий коментар.</summary>
public sealed record GroupFeedbackRequest(Guid EventId, int Score, [property: Sensitive] string? Comment);

/// <summary>Опитування, що чекає на відповідь працівника: лише його власні заходи «був» з відкритим вікном.</summary>
public sealed record MyGroupFeedbackDto(Guid EventId, string Kind, string Title, DateTimeOffset StartsAt, string Format, DateTimeOffset ClosesAt, bool CommentsEnabled);

/// <summary>
/// Результати опитування після закриття вікна. <c>State</c>: <c>shown</c> — кількість і середня; <c>too_few</c> — відповідей менше за
/// <c>MinGroup</c> (кількість не показується). <c>Distribution</c> (1–5) — лише від <c>psych.groups.feedback-comments-min</c> відповідей,
/// інакше null. <c>CommentsState</c>: <c>shown</c>, <c>disabled</c> (тогл), <c>too_few</c> (самих коментарів менше за той самий поріг)
/// або <c>none</c>. Коментарі перемішані.
/// </summary>
public sealed record GroupFeedbackResultDto(
    string State, DateTimeOffset ClosedAt, int MinGroup, int? Count, decimal? Avg, IReadOnlyList<int>? Distribution,
    string CommentsState, IReadOnlyList<string>? Comments);

/// <summary>
/// Анонімне опитування після заходу (TDD «Психологія, зріз 3», PR 5; ADR-0026, ADR-0027). Голос — дві окремі транзакції: HMAC-токен
/// <c>psych-feedback</c> (пара клієнт+захід) у накопичувач токенів і рядок черги голосів без часу й людини; джоба переносить токени й
/// голоси пакетами однією транзакцією, перемішано (від 3 голосів; токени — також через <c>psych.groups.feedback-flush-hours</c>). До перенесення
/// сусідні xid токена й голосу — залишковий ризик (ADR-0027). <c>group_participant</c> не змінюється, журнал доступу,
/// <c>change_log</c> і outbox не пишуться. До закриття вікна результатів (навіть кількості) не бачить ніхто. Логи — без оцінки, коментаря й токена.
/// </summary>
public sealed class GroupFeedbackService(
    PsychDbContext db, PsychGate gate, ClientService clients, PsychCrypto crypto, PsychAccessLogger log, PsychSettings settings,
    IFeatureToggles toggles, ICurrentUser user, TimeProvider time)
{
    public const int MaxCommentLength = 2000;
    public const string QueueTable = "group_feedback_queue";
    public const string BufferTable = "group_feedback_buffer";
    public const string FeedbackTable = "group_feedback";
    public const string CommentField = "comment";

    public async Task<IReadOnlyList<MyGroupFeedbackDto>> Pending(CancellationToken ct)
    {
        if (user.UserId is not { } userId || await clients.FindByUser(userId, ct) is not { } client) return [];
        var now = time.GetUtcNow();
        var events = await (from p in db.GroupParticipants.AsNoTracking()
                            join e in db.GroupEvents.AsNoTracking() on p.EventId equals e.Id
                            where p.ClientId == client.Id && p.Status == GroupParticipantStatuses.Attended && e.Status == GroupStatuses.Held
                                  && e.FeedbackClosesAt != null && e.FeedbackClosedAt == null && e.FeedbackClosesAt > now
                            orderby e.StartsAt
                            select e).ToListAsync(ct);
        if (events.Count == 0) return [];
        var hashes = events.Select(e => crypto.FeedbackToken(client.Id, e.Id)).ToList();
        var ids = events.Select(e => e.Id).ToList();
        var done = (await db.GroupFeedbackTokens.AsNoTracking().Where(t => ids.Contains(t.EventId) && hashes.Contains(t.ClientHash))
            .Select(t => new { t.EventId, t.ClientHash }).ToListAsync(ct))
            .Concat(await db.GroupFeedbackPendingTokens.AsNoTracking().Where(t => ids.Contains(t.EventId) && hashes.Contains(t.ClientHash))
                .Select(t => new { t.EventId, t.ClientHash }).ToListAsync(ct)).ToHashSet();
        var comments = await toggles.IsEnabled(PsychologyModule.GroupFeedbackComments.Key, ct);
        return events.Where(e => !done.Contains(new { EventId = e.Id, ClientHash = crypto.FeedbackToken(client.Id, e.Id) }))
            .Select(e => new MyGroupFeedbackDto(e.Id, e.Kind, e.Title, e.StartsAt, e.Format, e.FeedbackClosesAt!.Value, comments)).ToList();
    }

    /// <summary>
    /// Голос (ADR-0027): дві окремі транзакції. Перша — токен у накопичувач <c>group_feedback_token_pending</c> під <c>FOR SHARE</c>
    /// заходу з перевіркою відкритого вікна й унікальності по pending ∪ token. Друга — рядок черги голосів, з <c>CancellationToken.None</c>
    /// і без повторної перевірки вікна: після першої транзакції голос не губиться через скасування запиту. Джоба переносить токени й
    /// голоси заходу однією транзакцією, перемішано. До перенесення токен і голос — сусідні транзакції (залишковий ризик, ADR-0027).
    /// Якщо друга транзакція все ж не вдалась (збій БД), — 503 <c>feedback_not_saved</c> без повтору. Логи — без оцінки, коментаря й токена.
    /// </summary>
    public async Task Submit(GroupFeedbackRequest request, CancellationToken ct)
    {
        var eventId = request.EventId;
        if (request.Score is < 1 or > 5) throw PsychErrors.Invalid("Оцінка — від 1 до 5.");
        var comment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim();
        if (comment is { Length: > MaxCommentLength }) throw PsychErrors.Invalid($"Коментар — до {MaxCommentLength} символів.");
        if (comment is not null && !await toggles.IsEnabled(PsychologyModule.GroupFeedbackComments.Key, ct))
            throw new AppException("comments_disabled", "Коментарі в опитуванні вимкнено.");

        if (user.UserId is not { } userId || await clients.FindByUser(userId, ct) is not { } client) throw PsychErrors.NotFound();
        // Не учасник «був» чи чужий захід — 404, як і неіснуючий: факт участі не розкривається.
        var attended = await db.GroupParticipants.AsNoTracking()
            .AnyAsync(p => p.EventId == eventId && p.ClientId == client.Id && p.Status == GroupParticipantStatuses.Attended, ct);
        if (!attended) throw PsychErrors.NotFound();
        var hash = crypto.FeedbackToken(client.Id, eventId);
        // Шифрування — до транзакцій: між ними не лишається роботи, що могла б упасти.
        var row = new GroupFeedbackQueueRow { EventId = eventId, Score = request.Score };
        row.CommentProtected = crypto.ProtectOrNull(QueueTable, row.Id, CommentField, comment);
        db.ChangeTracker.Clear();

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await EnsureOpen(eventId, ct);
            if (await db.GroupFeedbackTokens.AnyAsync(t => t.EventId == eventId && t.ClientHash == hash, ct)
                || await db.GroupFeedbackPendingTokens.AnyAsync(t => t.EventId == eventId && t.ClientHash == hash, ct)) throw Done();
            db.GroupFeedbackPendingTokens.Add(new GroupFeedbackTokenPending { EventId = eventId, ClientHash = hash });
            try { await db.SaveChangesAsync(ct); }
            catch (Exception ex) when (PsychErrors.IsUnique(ex)) { throw Done(); }
            finally { db.ChangeTracker.Clear(); }
            await tx.CommitAsync(ct);
        }

        if (AfterTokenSaved is { } hook) await hook();
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(CancellationToken.None);
            db.GroupFeedbackQueue.Add(row);
            await db.SaveChangesAsync(CancellationToken.None);
            await tx.CommitAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is DbUpdateException or Npgsql.NpgsqlException or TimeoutException or InvalidOperationException)
        {
            throw new AppException("feedback_not_saved",
                "Відповідь не збережено через збій. Повторити неможливо: так гарантується, що відповідь не пов'язана з вами.",
                StatusCodes.Status503ServiceUnavailable);
        }
        finally { db.ChangeTracker.Clear(); }
    }

    /// <summary>Лише для тестів: викликається між транзакціями токена й голосу (перевірка, що скасування запиту не губить голос).</summary>
    internal Func<Task>? AfterTokenSaved { get; set; }

    private async Task EnsureOpen(Guid eventId, CancellationToken ct)
    {
        var e = await db.GroupEvents.FromSql($"select g.*, g.xmin from psych.group_event g where id = {eventId} for share")
            .AsNoTracking().FirstOrDefaultAsync(ct) ?? throw PsychErrors.NotFound();
        if (e.Status != GroupStatuses.Held) throw PsychErrors.NotFound();
        if (!e.FeedbackOpen(time.GetUtcNow()))
            throw new AppException("feedback_closed", "Опитування закрито або ще не відкрито.");
    }

    private static AppException Done() => new("feedback_done", "Ви вже відповіли на це опитування.", StatusCodes.Status409Conflict);

    /// <summary>
    /// Результати для ведучого (для зовнішнього — автора) і головного; іншим — 404. До закриття вікна — 409 <c>feedback_open</c> без
    /// кількості. Журнал доступу — факт перегляду з id заходу (без id відповідей), до розшифрування коментарів.
    /// </summary>
    public async Task<GroupFeedbackResultDto> Results(Guid eventId, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var e = await db.GroupEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == eventId, ct) ?? throw PsychErrors.NotFound();
        if (!e.ManagesParticipants(me)) throw PsychErrors.NotFound();
        if (e.FeedbackClosedAt is not { } closedAt)
            throw new AppException("feedback_open", "Результати з'являться після закриття вікна опитування.", StatusCodes.Status409Conflict);

        await log.Write(me.Kind, AccessActions.View, AccessEntityTypes.GroupFeedback, [e.Id], ct);
        var min = await settings.MinGroup(ct);
        var rows = await db.GroupFeedback.AsNoTracking().Where(f => f.EventId == e.Id).ToListAsync(ct);
        if (rows.Count < min) return new GroupFeedbackResultDto("too_few", closedAt, min, null, null, null, "none", null);

        // Розподіл 1–5 — лише від порогу коментарів: у малій групі розподіл разом із розмовами відновлює окремі оцінки; нижче — лише середня.
        var detailMin = await settings.GroupsFeedbackCommentsMin(ct);
        var distribution = rows.Count >= detailMin ? Enumerable.Range(1, 5).Select(s => rows.Count(r => r.Score == s)).ToList() : null;
        var avg = Math.Round((decimal)rows.Average(r => r.Score), 2);
        var withComments = rows.Where(r => r.CommentProtected is not null).ToList();
        string commentsState;
        List<string>? comments = null;
        if (!await toggles.IsEnabled(PsychologyModule.GroupFeedbackComments.Key, ct)) commentsState = "disabled";
        else if (withComments.Count == 0) commentsState = "none";
        // Поріг — на кількість самих коментарів, не відповідей: два коментарі з дев'яти відповідей видають авторів.
        else if (withComments.Count < detailMin) commentsState = "too_few";
        else
        {
            commentsState = "shown";
            comments = withComments.Select(r => crypto.Unprotect(FeedbackTable, r.Id, CommentField, r.CommentProtected!)).ToList();
            Shuffle(comments);
        }
        return new GroupFeedbackResultDto("shown", closedAt, min, rows.Count, avg, distribution, commentsState, comments);
    }

    /// <summary>Криптографічно випадкове перемішування (порядок не відтворюється ні з часу, ні з id).</summary>
    public static void Shuffle<T>(IList<T> items)
    {
        for (var i = items.Count - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }
}
