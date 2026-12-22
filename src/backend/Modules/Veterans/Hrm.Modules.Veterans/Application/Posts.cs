using Hrm.Modules.Access.Contracts;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Veterans.Contracts;
using Hrm.Modules.Veterans.Domain;
using Hrm.Modules.Veterans.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Veterans.Application;

/// <summary>Джерела моніторингу (<c>veterans.monitoring.manage</c>): публічні сайти й сторінки, без ПД і без області.</summary>
internal sealed class VeteranSourceService(VeteransDbContext db, ISettings settings)
{
    public async Task<IReadOnlyList<VeteranSourceDto>> List(CancellationToken ct) =>
        (await db.Sources.AsNoTracking().OrderBy(s => s.Name).ThenBy(s => s.Id).ToListAsync(ct)).Select(Dto).ToList();

    public async Task<VeteranSourceDto> Create(VeteranSourceRequest body, CancellationToken ct)
    {
        var (name, url, kind, domains) = Valid(body);
        var active = body.Active ?? true;
        if (active) await EnsureActiveRoom(ct);
        var source = new MonitoringSource(name, url, kind, domains, active);
        db.Sources.Add(source);
        await db.SaveChangesAsync(ct);
        return Dto(source);
    }

    public async Task<VeteranSourceDto> Update(Guid id, VeteranSourceRequest body, CancellationToken ct)
    {
        var source = await db.Sources.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw VeteransAccess.SourceNotFound();
        var (name, url, kind, domains) = Valid(body with
        {
            Name = body.Name ?? source.Name, Url = body.Url ?? source.Url, Kind = body.Kind ?? source.Kind, Domains = body.Domains ?? (body.Url is null ? source.Domains : null)
        });
        var active = body.Active ?? source.Active;
        if (active && !source.Active) await EnsureActiveRoom(ct);
        source.Set(name, url, kind, domains, active);
        await db.SaveChangesAsync(ct);
        return Dto(source);
    }

    /// <summary>
    /// Активних джерел не більше <c>veterans.monitoring.max-active-sources</c> (≤ <see cref="VeteransSettings.ActiveSourcesCap"/> — межа схеми результату
    /// <c>sources</c>), інакше 422 <c>veteran_sources_limit</c> (<c>max</c>): інакше агент не зміг би повернути стан кожного джерела.
    /// </summary>
    private async Task EnsureActiveRoom(CancellationToken ct)
    {
        var max = await VeteransSettings.MaxActiveSources(settings, ct);
        if (await db.Sources.CountAsync(s => s.Active, ct) >= max)
            throw new AppException("veteran_sources_limit", $"Активних джерел не більше {max}: вимкніть інше джерело.", 422,
                new Dictionary<string, object?> { ["max"] = max });
    }

    /// <summary>
    /// Назва (простий текст ≤ 120), https-адреса (інакше 422 <c>veteran_source_url_invalid</c>), вид і домени (за замовчуванням — хост адреси; хост адреси має
    /// належати доменам).
    /// </summary>
    private static (string Name, string Url, string Kind, IReadOnlyList<string> Domains) Valid(VeteranSourceRequest body)
    {
        var name = MonitoringRules.Clean(body.Name);
        if (name.Length == 0 || name.Length > MonitoringRules.SourceNameMax || !MonitoringRules.IsPlainText(name))
            throw VeteranRules.Invalid($"Назва: від 1 до {MonitoringRules.SourceNameMax} символів простого тексту.");
        var url = MonitoringRules.NormalizeUrl(body.Url) ?? throw UrlInvalid("Адреса джерела: потрібна абсолютна https-адреса без облікових даних і нестандартного порту.");
        var kind = string.IsNullOrWhiteSpace(body.Kind) ? SourceKinds.Site : VeteranRules.OneOf(body.Kind, SourceKinds.All, "Вид джерела");
        var host = new Uri(url).Host;
        // IDN (напр. мінвет.укр) — у punycode, як і хост адреси (NormalizeUrl).
        var domains = (body.Domains is { Count: > 0 } d ? d.Select(MonitoringRules.NormalizeDomain) : [host]).Distinct().ToList();
        if (domains.Count > MonitoringRules.DomainsMax) throw VeteranRules.Invalid($"Домени: не більше {MonitoringRules.DomainsMax}.");
        if (domains.Any(x => !MonitoringRules.IsDomain(x))) throw UrlInvalid("Домени: лише імена хостів (напр. mva.gov.ua), без схеми, шляху, порту й зірочок.");
        if (domains.Any(MonitoringRules.IsPublicSuffix))
            throw UrlInvalid("Домени: не зона на кшталт gov.ua чи com.ua, а домен конкретного сайту (напр. mva.gov.ua).");
        if (!MonitoringRules.HostMatches(host, domains)) throw UrlInvalid("Адреса джерела має належати одному з його доменів.");
        if (kind == SourceKinds.Facebook && MonitoringRules.FacebookPage(url) is null)
            throw UrlInvalid("Сторінка Facebook: адреса має вести на сторінку (напр. https://www.facebook.com/veteranfundua чи …/profile.php?id=…), а не на групу, допис чи службову адресу.");
        return (name, url, kind, domains);
    }

    private static AppException UrlInvalid(string message) => new("veteran_source_url_invalid", message, 422);

    public static VeteranSourceDto Dto(MonitoringSource s) => new(s.Id, s.Name, s.Url, s.Kind, s.Domains, s.Active, s.LastCheckedAt, s.LastStatus, s.LastNote);
}

/// <summary>Запуски моніторингу: журнал і «Перевірити зараз».</summary>
internal sealed class VeteranRunService(VeteransDbContext db, VeteranMonitoringStarter starter, IAiTaskResults results, VeteransAccess access, VeteranCursor cursors, TimeProvider time)
{
    private const int PageSize = 25;

    private sealed record RunCursor(DateTimeOffset CreatedAt, Guid Id);

    public async Task<VeteranMonitoringRunPage> List(string? cursor, CancellationToken ct)
    {
        var q = db.Runs.AsNoTracking();
        if (cursors.Unprotect<RunCursor>(cursor) is { } after)
        {
            var at = after.CreatedAt;
            var id = after.Id;
            q = q.Where(r => r.CreatedAt < at || (r.CreatedAt == at && r.Id.CompareTo(id) < 0));
        }
        var rows = await q.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Take(PageSize + 1).ToListAsync(ct);
        var more = rows.Count > PageSize;
        rows = rows.Take(PageSize).ToList();
        var items = new List<VeteranMonitoringRunDto>();
        foreach (var r in rows) items.Add(await Dto(r, ct));
        return new VeteranMonitoringRunPage(items, more ? cursors.Protect(new RunCursor(rows[^1].CreatedAt, rows[^1].Id)) : null);
    }

    /// <summary>
    /// «Перевірити зараз»: AI-задача від користувача (ключ <c>veterans.monitoring:manual</c>). Спершу завислі запуски стають <c>failed</c>
    /// (<see cref="VeteranMonitoringStarter.FailStale"/>); будь-який активний запуск (і за розкладом) — 409 <c>veteran_monitoring_in_progress</c> з <c>runId</c>;
    /// без активних джерел — 422 <c>validation</c>.
    /// </summary>
    public async Task<VeteranMonitoringRunDto> Start(CancellationToken ct)
    {
        await starter.FailStale(ct);
        await EnsureIdle(ct);
        var sources = await starter.ActiveSources(ct);
        if (sources.Count == 0) throw VeteranRules.Invalid("Немає активних джерел: додайте чи ввімкніть джерело.");
        var run = new MonitoringRun(MonitoringTriggers.Manual, access.Me, Kyiv.Today(time));
        db.Runs.Add(run);
        await db.SaveChangesAsync(ct);
        AiTaskHandle handle;
        try
        {
            handle = await starter.Enqueue(run, sources, ct);
        }
        catch
        {
            await Unwind(run);
            throw;
        }
        if (!handle.Created)
        {
            // Паралельне натискання: задача вже є — другий запуск не потрібен.
            db.Runs.Remove(run);
            await db.SaveChangesAsync(ct);
            await EnsureIdle(ct);
            throw InProgress(null);
        }
        // Далі задача вже активна й посилається на запуск (предмет): за збою збереження запуск лишається, FailStale прив'яже його до задачі.
        run.Queued(handle.TaskId);
        await db.SaveChangesAsync(ct);
        return await Dto(run, ct);
    }

    /// <summary>
    /// Постановка не вдалась: якщо задачу все ж створено (виняток після коміту AI Tasks), запуск лишається прив'язаним до неї — інакше задача висіла б без
    /// запуску й ключ <c>veterans.monitoring:manual</c> блокував би нові; задачі немає — запуск видаляється. Власні збої тут не перекривають початковий виняток.
    /// </summary>
    private async Task Unwind(MonitoringRun run)
    {
        try
        {
            if (await starter.TaskOf(run, CancellationToken.None) is { } task) run.Queued(task.Id);
            else db.Runs.Remove(run);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception)
        {
            // Запуск лишається queued без задачі: FailStale позначить його failed.
            db.ChangeTracker.Clear();
        }
    }

    private async Task EnsureIdle(CancellationToken ct)
    {
        var active = await db.Runs.AsNoTracking().Where(r => r.Status == MonitoringRunStatuses.Queued).OrderByDescending(r => r.CreatedAt).Select(r => (Guid?)r.Id)
            .FirstOrDefaultAsync(ct);
        if (active is not null) throw InProgress(active);
    }

    private static AppException InProgress(Guid? runId) =>
        new("veteran_monitoring_in_progress", "Перевірка вже триває: дочекайтеся її завершення.", 409, new Dictionary<string, object?> { ["runId"] = runId });

    /// <summary><c>running</c> не зберігається: активний запуск, чию AI-задачу агент уже захопив.</summary>
    private async Task<VeteranMonitoringRunDto> Dto(MonitoringRun r, CancellationToken ct)
    {
        var status = r.Status;
        if (r.IsActive && r.AiTaskId is { } taskId && (await results.Get(taskId, ct))?.Status == AiTaskStatuses.Claimed) status = MonitoringRunStatuses.Running;
        return new VeteranMonitoringRunDto(r.Id, r.Trigger, status, r.AiTaskId, r.RunOn, r.ReviewedCount, r.NewCount, r.DraftedCount, r.SkippedCount, r.CreatedAt, r.FinishedAt);
    }
}

/// <summary>
/// Дописи й публікації (<c>veterans.post.review</c>). Допис стає <c>approved</c> лише через <see cref="Approve"/> — дію людини з ендпоінта
/// <c>approveVeteranPost</c>; жоден інший код (зокрема застосування результату агента) погодження не викликає (БВ-7, архітектурний тест).
/// </summary>
internal sealed class VeteranPostService(
    VeteransDbContext db, VeteransAccess access, VeteransGate gate, VeteranViews views, VeteranCursor cursors, VeteranRecipients recipients, ISettings settings,
    TimeProvider time)
{
    private const int PageSize = 25;

    private sealed record PostCursor(DateTimeOffset CreatedAt, Guid Id);

    public async Task<VeteranPostListResult> List(string? status, string? audience, string? cursor, CancellationToken ct)
    {
        var q = db.Posts.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) { var s = VeteranRules.OneOf(status, PostStatuses.All, "Статус допису"); q = q.Where(p => p.Status == s); }
        if (!string.IsNullOrWhiteSpace(audience)) { var a = VeteranRules.OneOf(audience, PostAudiences.All, "Аудиторія"); q = q.Where(p => p.Audience == a); }
        var total = await q.CountAsync(ct);
        if (cursors.Unprotect<PostCursor>(cursor) is { } after)
        {
            var at = after.CreatedAt;
            var id = after.Id;
            q = q.Where(p => p.CreatedAt < at || (p.CreatedAt == at && p.Id.CompareTo(id) < 0));
        }
        var rows = await q.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).Take(PageSize + 1).ToListAsync(ct);
        var more = rows.Count > PageSize;
        rows = rows.Take(PageSize).ToList();
        var foundIds = rows.Where(r => r.FoundItemId is not null).Select(r => r.FoundItemId!.Value).ToList();
        var values = foundIds.Count == 0 ? [] : await db.FoundItems.AsNoTracking().Where(f => foundIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.Value, ct);
        var items = rows.Select(p => new VeteranPostRowDto(p.Id, p.Title, p.Audience, p.Category, p.FoundItemId is { } f ? values.GetValueOrDefault(f) : null, p.Status,
            p.Origin, p.SourceUrl, p.SuggestedChannels, p.CreatedAt, p.Version)).ToList();
        return new VeteranPostListResult(items, more ? cursors.Protect(new PostCursor(rows[^1].CreatedAt, rows[^1].Id)) : null, total);
    }

    public async Task<VeteranPostDto> Get(Guid id, CancellationToken ct) => await Dto(await Find(id, ct, track: false), ct);

    /// <summary>Ручний допис (Facebook заблоковано, агент недоступний — ADR-0011, Q-131): одразу чернетка, далі те саме погодження.</summary>
    public async Task<VeteranPostDto> Create(VeteranPostRequest body, CancellationToken ct)
    {
        var (audience, category, content, url, channels) = Valid(body);
        var post = Post.Draft(null, audience, category, content, url, channels, PostOrigins.Manual, null, null);
        db.Posts.Add(post);
        db.PostEvents.Add(new PostEvent(post.Id, time.GetUtcNow(), access.Me, PostEventKinds.Drafted));
        await db.SaveChangesAsync(ct);
        return await Dto(post, ct);
    }

    public async Task<VeteranPostDto> Update(Guid id, VeteranPostRequest body, CancellationToken ct)
    {
        var post = await Find(id, ct);
        if (body.Version is not { } version) throw VeteranRules.Invalid("Вкажіть версію допису (version).");
        post.EnsureDraft();
        post.EnsureVersion(version);
        var (audience, category, content, url, channels) = Valid(body with
        {
            Audience = body.Audience ?? post.Audience, Category = body.Category ?? post.Category, Title = body.Title ?? post.Title,
            WhatHappened = body.WhatHappened ?? post.WhatHappened, ForWhom = body.ForWhom ?? post.ForWhom, WhatYouGet = body.WhatYouGet ?? post.WhatYouGet,
            WhatToDo = body.WhatToDo ?? post.WhatToDo, Deadlines = body.Deadlines ?? post.Deadlines, SourceUrl = body.SourceUrl ?? post.SourceUrl,
            SuggestedChannels = body.SuggestedChannels ?? post.SuggestedChannels
        });
        if (post.Edit(content, audience, category, url, channels)) db.PostEvents.Add(new PostEvent(post.Id, time.GetUtcNow(), access.Me, PostEventKinds.Edited));
        await Save(ct);
        return await Dto(post, ct);
    }

    /// <summary>
    /// «Погодити й опублікувати» — єдиний шлях до публікації. Канали з <c>telegram</c>, <c>email</c>, <c>inapp</c> (порожньо — 422 <c>validation</c>). Telegram:
    /// <c>manual</c> → <c>pending</c> (текст для копіювання), підключений бот → <c>queued</c>. Email і застосунок: потрібні тогли <c>veterans.distribution</c> і
    /// <c>veterans.support</c> з юридичним замком (інакше 422 <c>veteran_channel_unavailable</c>), не більше <c>veterans.distribution-max-recipients</c> одержувачів
    /// (інакше 422 <c>veteran_distribution_too_large</c>); публікація <c>queued</c> і подія для Notifications.
    /// </summary>
    public async Task<VeteranPostDto> Approve(Guid id, VeteranPostApproveRequest body, CancellationToken ct)
    {
        var post = await Find(id, ct);
        post.EnsureDraft();
        post.EnsureVersion(body.Version);
        var channels = Channels(body.Channels, required: true);
        if (channels.Any(PostChannels.IsDistribution))
        {
            if (!await gate.IsDistributionOn(ct))
                throw new AppException("veteran_channel_unavailable", "Розсилка email і в застосунку зараз вимкнена: оберіть Telegram.", 422);
            var max = Math.Clamp(await settings.Get(VeteransSettings.DistributionMaxRecipients, VeteransSettings.DefaultDistributionMaxRecipients, ct), 1, 100000);
            var count = await recipients.Cases(post.Audience).CountAsync(ct);
            if (count > max)
                throw new AppException("veteran_distribution_too_large", $"Забагато одержувачів розсилки: {count} (не більше {max}).", 422,
                    new Dictionary<string, object?> { ["count"] = count, ["max"] = max });
        }
        var me = access.Me;
        var now = time.GetUtcNow();
        post.Approve(me, now);
        db.PostEvents.Add(new PostEvent(post.Id, now, me, PostEventKinds.Approved));
        foreach (var channel in channels)
        {
            Publication publication;
            if (channel == PostChannels.Telegram)
            {
                // Бот публікує через чергу Notifications: допис стане опублікованим після надсилання, а не зараз.
                var adapter = await gate.TelegramAdapter(ct);
                publication = new Publication(post.Id, channel, adapter, adapter == PublicationAdapters.Manual ? PublicationStatuses.Pending : PublicationStatuses.Queued);
            }
            else publication = new Publication(post.Id, channel, PublicationAdapters.Notifications, PublicationStatuses.Queued);
            db.Publications.Add(publication);
        }
        await Save(ct);
        return await Dto(post, ct);
    }

    public async Task<VeteranPostDto> Reject(Guid id, VeteranPostRejectRequest body, CancellationToken ct)
    {
        var post = await Find(id, ct);
        post.EnsureDraft();
        post.EnsureVersion(body.Version);
        var reason = MonitoringRules.Clean(body.Reason);
        if (reason.Length == 0) throw VeteranRules.Invalid("Вкажіть причину відхилення.");
        if (reason.Length > MonitoringRules.RejectReasonMax) throw VeteranRules.Invalid($"Причина: не більше {MonitoringRules.RejectReasonMax} символів.");
        var now = time.GetUtcNow();
        post.Reject(access.Me, now, reason);
        db.PostEvents.Add(new PostEvent(post.Id, now, access.Me, PostEventKinds.Rejected));
        await Save(ct);
        return await Dto(post, ct);
    }

    public async Task<VeteranPostPreviewDto> Preview(Guid id, string? channel, CancellationToken ct)
    {
        var post = await Find(id, ct, track: false);
        var c = string.IsNullOrWhiteSpace(channel) ? PostChannels.Telegram : VeteranRules.OneOf(channel, PostChannels.All, "Канал");
        return new VeteranPostPreviewDto(c, MonitoringRules.Render(post.Content, post.SourceUrl));
    }

    /// <summary>Публікація в Telegram виконана людиною: ручна <c>pending</c> чи невдала публікація бота <c>failed</c> → <c>done</c> (інакше 409 <c>veteran_publication_not_pending</c>).</summary>
    public async Task<VeteranPostDto> MarkDone(Guid publicationId, VeteranPublicationDoneRequest body, CancellationToken ct)
    {
        var publication = await db.Publications.FirstOrDefaultAsync(p => p.Id == publicationId, ct) ?? throw VeteransAccess.PublicationNotFound();
        var post = await Find(publication.PostId, ct);
        if (!publication.CanMarkDone)
            throw new AppException("veteran_publication_not_pending", "Позначити «Опубліковано» можна лише публікацію в Telegram, що очікує або не вдалася.", 409);
        string? url = null;
        if (!string.IsNullOrWhiteSpace(body.ExternalUrl))
            url = MonitoringRules.NormalizeUrl(body.ExternalUrl) ?? throw VeteranRules.Invalid("Посилання: абсолютна https-адреса.");
        var now = time.GetUtcNow();
        publication.Done(access.Me, now, url, null);
        db.PostEvents.Add(new PostEvent(post.Id, now, access.Me, PostEventKinds.PublicationDone, publication.Channel));
        await Save(ct);
        await PostPublishing.PublishIfAllDone(db, post.Id, now, ct);
        await db.Entry(post).ReloadAsync(ct);
        return await Dto(post, ct);
    }

    /// <summary>Повтор невдалої розсилки (<c>failed</c> → <c>queued</c>, нова подія); інший стан — 409 <c>veteran_publication_not_failed</c>.</summary>
    public async Task<VeteranPostDto> Retry(Guid publicationId, CancellationToken ct)
    {
        var publication = await db.Publications.FirstOrDefaultAsync(p => p.Id == publicationId, ct) ?? throw VeteransAccess.PublicationNotFound();
        var post = await Find(publication.PostId, ct);
        if (publication.Status == PublicationStatuses.Failed && PostChannels.IsDistribution(publication.Channel) && !await gate.IsDistributionOn(ct))
            throw new AppException("veteran_channel_unavailable", "Розсилка email і в застосунку зараз вимкнена.", 422);
        publication.Retry();
        await Save(ct);
        // Інша публікація могла завершитись паралельно: та сама умовна перевірка, що й після кожного завершення.
        if (await PostPublishing.PublishIfAllDone(db, post.Id, time.GetUtcNow(), ct) > 0) await db.Entry(post).ReloadAsync(ct);
        return await Dto(post, ct);
    }

    private async Task Save(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || VeteranDb.IsUnique(ex))
        {
            // Паралельна дія над тим самим дописом (друге погодження, відхилення): версія вже інша.
            db.ChangeTracker.Clear();
            throw new AppException("veteran_post_version_conflict", "Допис уже змінили: оновіть його й повторіть дію.", 409);
        }
    }

    private async Task<Post> Find(Guid id, CancellationToken ct, bool track = true)
    {
        var q = track ? db.Posts : db.Posts.AsNoTracking();
        return await q.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw VeteransAccess.PostNotFound();
    }

    private static IReadOnlyList<string> Channels(IReadOnlyList<string>? channels, bool required)
    {
        var list = (channels ?? []).Select(c => c?.Trim() ?? "").Distinct().ToList();
        if (required && list.Count == 0) throw VeteranRules.Invalid("Оберіть хоча б один канал публікації.");
        if (list.Any(c => !PostChannels.All.Contains(c))) throw VeteranRules.Invalid("Канали: telegram, email, inapp.");
        return PostChannels.All.Where(list.Contains).ToList();
    }

    /// <summary>Канали за замовчуванням (БВ-6): ветеранам — Telegram; тим, хто служить, — Telegram і email.</summary>
    private static IReadOnlyList<string> DefaultChannels(string audience) =>
        audience == PostAudiences.Veterans ? [PostChannels.Telegram] : [PostChannels.Telegram, PostChannels.Email];

    private static (string Audience, string Category, PostContent Content, string SourceUrl, IReadOnlyList<string> Channels) Valid(VeteranPostRequest body)
    {
        var audience = VeteranRules.OneOf(body.Audience, PostAudiences.All, "Аудиторія");
        var category = VeteranRules.OneOf(body.Category, PostCategories.All, "Категорія");
        var content = new PostContent(MonitoringRules.Clean(body.Title), MonitoringRules.Clean(body.WhatHappened), MonitoringRules.Clean(body.ForWhom),
            MonitoringRules.Clean(body.WhatYouGet), MonitoringRules.Clean(body.WhatToDo), string.IsNullOrWhiteSpace(body.Deadlines) ? null : MonitoringRules.Clean(body.Deadlines));
        var errors = MonitoringRules.CheckContent(content);
        if (errors.Count > 0) throw VeteranRules.Invalid(string.Join(" ", errors));
        var sourceUrl = MonitoringRules.NormalizeUrl(body.SourceUrl) ?? throw VeteranRules.Invalid("Посилання на офіційне джерело: абсолютна https-адреса.");
        var channels = Channels(body.SuggestedChannels, required: false);
        return (audience, category, content, sourceUrl, channels.Count == 0 ? DefaultChannels(audience) : channels);
    }

    private async Task<VeteranPostDto> Dto(Post p, CancellationToken ct)
    {
        var found = p.FoundItemId is { } fid ? await db.FoundItems.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fid, ct) : null;
        var sourceName = found is null ? null : await db.Sources.AsNoTracking().Where(s => s.Id == found.SourceId).Select(s => s.Name).FirstOrDefaultAsync(ct);
        var publications = await db.Publications.AsNoTracking().Where(x => x.PostId == p.Id).OrderBy(x => x.CreatedAt).ThenBy(x => x.Channel).ToListAsync(ct);
        var history = await db.PostEvents.AsNoTracking().Where(e => e.PostId == p.Id).OrderBy(e => e.At).ThenBy(e => e.Id).ToListAsync(ct);
        var users = await views.Users(history.Select(e => e.ActorUserId).Concat(publications.Select(x => x.DoneBy)).Append(p.ReviewedBy), ct);
        VeteranUserRefDto? User(Guid? id) => id is { } u ? VeteranViews.User(users, u) : null;
        var ai = p.Origin is PostOrigins.Ai or PostOrigins.AiEdited ? new VeteranPostAiDto(p.Model, p.CreatedAt) : null;
        return new VeteranPostDto(p.Id, p.Title, p.WhatHappened, p.ForWhom, p.WhatYouGet, p.WhatToDo, p.Deadlines, p.Audience, p.Category, found?.Value, p.SourceUrl,
            p.SuggestedChannels, p.Status, p.Origin, ai,
            found is null ? null : new VeteranFoundItemDto(found.Id, found.Url, found.Title, found.PublishedOn, found.Value, sourceName, found.FoundAt),
            User(p.ReviewedBy), p.ReviewedAt, p.RejectReason, p.PublishedAt,
            publications.Select(x => new VeteranPublicationDto(x.Id, x.Channel, x.Adapter, x.Status, x.ExternalUrl, x.RecipientsCount, User(x.DoneBy), x.DoneAt, x.FailureReason)).ToList(),
            history.Select(e => new VeteranPostEventDto(e.At, e.Kind, User(e.ActorUserId), e.Channel)).ToList(), p.CreatedAt, p.Version);
    }
}

/// <summary>
/// Допис стає <c>published</c>, коли всі його публікації виконано. Перевірка — один умовний UPDATE після коміту зміни публікації (ручна позначка Telegram,
/// розсилка Notifications, повтор): дві публікації, завершені паралельно, у власних транзакціях не бачать одна одну, а умовний UPDATE після коміту бачить обидві —
/// допис не лишиться <c>approved</c> назавжди. Повторний виклик нічого не змінює (умова <c>status = 'approved'</c>).
/// </summary>
internal static class PostPublishing
{
    public static Task<int> PublishIfAllDone(VeteransDbContext db, Guid postId, DateTimeOffset now, CancellationToken ct)
    {
        string approved = PostStatuses.Approved, published = PostStatuses.Published, done = PublicationStatuses.Done;
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"""
             update veterans.post set status = {published}, published_at = {now}, updated_at = {now}
             where id = {postId} and status = {approved}
               and not exists (select 1 from veterans.publication where post_id = {postId} and status <> {done})
             """, ct);
    }
}

/// <summary>
/// Одержувачі розсилки: активні картки з <c>subscribe_posts</c> (дата згоди обов'язкова для кожної картки) і категорією аудиторії допису. З
/// <paramref name="subscribedBy"/> — лише картки, підписані не пізніше (повтор розсилки виконаної публікації не дописує тих, хто підписався після неї).
/// </summary>
internal sealed class VeteranRecipients(VeteransDbContext db)
{
    public IQueryable<VeteranCase> Cases(string audience, DateTimeOffset? subscribedBy = null)
    {
        var categories = PostAudiences.CaseCategories(audience).ToList();
        var closed = VeteranStages.Closed;
        var q = db.Cases.AsNoTracking().Where(c => c.Stage != closed && c.SubscribePosts && categories.Contains(c.Category));
        if (subscribedBy is { } by) q = q.Where(c => c.PostsSubscribedAt != null && c.PostsSubscribedAt <= by);
        return q;
    }
}

/// <summary>
/// Порт розсилки для Notifications. Одержувачі визначаються лише в момент доставки (агент і події їх не бачать). Читання адрес учасників реєстру пише
/// <c>audit.access_log</c> (<c>veteran_case</c>, <c>distribution</c>, виконавець — система) до віддачі адрес: збій журналу — виняток, обробник повторить.
/// </summary>
internal sealed class VeteranPostDeliveryService(
    VeteransDbContext db, VeteransGate gate, VeteranRecipients recipients, VeteranCrypto crypto, IEmployeeDirectory directory, IAccessDirectory users, IAccessLog accessLog,
    ISettings settings, TimeProvider time, ILogger<VeteranPostDeliveryService> logger) : IVeteranPostDelivery
{
    /// <summary>
    /// Зміст і одержувачі. Одержувач — картка (<see cref="VeteranDeliveryRecipient.CaseId"/>: ключ дедуплікації й стирання повідомлень разом з карткою).
    /// Email: <c>delivery_email</c> або робочий з Org — робочий лише поки трудові відносини тривають (<c>employment_ended_on</c> порожнє); шифр, який не
    /// розшифровується, пропускає лише цю картку (попередження в журналі без даних). У застосунку — лише активний обліковий запис особи. Повтор виконаної
    /// публікації — лише картки, підписані до її виконання.
    /// </summary>
    public async Task<VeteranPostDelivery?> GetDelivery(Guid publicationId, CancellationToken ct = default)
    {
        var publication = await db.Publications.AsNoTracking().FirstOrDefaultAsync(p => p.Id == publicationId, ct);
        if (publication is null) return null;
        var post = await db.Posts.AsNoTracking().FirstOrDefaultAsync(p => p.Id == publication.PostId, ct);
        if (post is null) return null;
        if (publication.Channel == PostChannels.Telegram)
        {
            // Канал публічний: одержувачів немає, журнал доступу не потрібен. Лише погоджений людиною допис, що чекає на бота.
            var reason = publication.Status != PublicationStatuses.Queued ? "not_queued" : post.Status != PostStatuses.Approved ? "post_not_approved"
                : await gate.TelegramAdapter(ct) == PublicationAdapters.Manual ? "telegram_disabled" : null;
            return new VeteranPostDelivery(publication.Id, publication.Channel, reason is null, reason, post.Title, reason is null ? MonitoringRules.Render(post.Content, post.SourceUrl) : "", post.SourceUrl, []);
        }
        VeteranPostDelivery Denied(string reason) => new(publication.Id, publication.Channel, false, reason, post.Title, "", post.SourceUrl, []);
        // done допускається: обробник Notifications міг позначити розсилку виконаною й не зберегти листи (повтор події) — дублі ловить ключ дедуплікації.
        if (!PostChannels.IsDistribution(publication.Channel) || publication.Status is not (PublicationStatuses.Queued or PublicationStatuses.Done))
            return Denied("not_queued");
        if (post.Status is not (PostStatuses.Approved or PostStatuses.Published)) return Denied("post_not_approved");
        if (!await gate.IsDistributionOn(ct)) return Denied("distribution_disabled");
        var max = Math.Clamp(await settings.Get(VeteransSettings.DistributionMaxRecipients, VeteransSettings.DefaultDistributionMaxRecipients, ct), 1, 100000);
        var cases = await recipients.Cases(post.Audience, publication.DoneAt ?? time.GetUtcNow()).OrderBy(c => c.Id).Take(max + 1).ToListAsync(ct);
        if (cases.Count > max) return Denied("too_many_recipients");

        // Fail-closed: адреси учасників реєстру віддаються лише після запису в журнал доступу.
        if (cases.Count > 0)
            await accessLog.RecordMany(VeteranAccessJournal.CaseEntity, cases.Select(c => c.Id).ToList(), AccessActions.Distribution,
                $"publication={publication.Id:N};channel={publication.Channel};count={cases.Count}", ct);
        var list = new List<VeteranDeliveryRecipient>();
        if (publication.Channel == PostChannels.Email)
        {
            var employed = cases.Where(c => c.EmploymentEndedOn is null).Select(c => c.PersonId).Distinct().ToList();
            var work = employed.Count == 0 ? new Dictionary<Guid, string?>() : (await directory.GetContacts(employed, ct)).ToDictionary(c => c.PersonId, c => (string?)c.Email);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var skipped = 0;
            foreach (var c in cases)
            {
                string own;
                try
                {
                    own = crypto.DeliveryEmail(c);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    skipped++;
                    continue;
                }
                var email = (own.Length > 0 ? own : c.EmploymentEndedOn is null ? work.GetValueOrDefault(c.PersonId) : null)?.Trim();
                if (!string.IsNullOrWhiteSpace(email) && seen.Add(email)) list.Add(new VeteranDeliveryRecipient(c.Id, email, null));
            }
            if (skipped > 0)
                logger.LogWarning("Розсилка {PublicationId}: email {Count} карток не розшифровано, їх пропущено", publication.Id, skipped);
        }
        else
        {
            var map = await users.FindUsersByEmployees(cases.Select(c => c.PersonId).Distinct().ToList(), ct);
            var active = map.Count == 0 ? [] : (await users.GetActiveUsers(map.Values.Distinct().ToList(), ct)).Select(u => u.UserId).ToHashSet();
            var seen = new HashSet<Guid>();
            foreach (var c in cases)
                if (map.TryGetValue(c.PersonId, out var userId) && active.Contains(userId) && seen.Add(userId))
                    list.Add(new VeteranDeliveryRecipient(c.Id, null, userId));
        }
        return new VeteranPostDelivery(publication.Id, publication.Channel, true, null, post.Title, MonitoringRules.Body(post.Content), post.SourceUrl, list);
    }

    public Task MarkQueued(Guid publicationId, int recipientsCount, CancellationToken ct = default) => Complete(publicationId, null, recipientsCount, ct);

    public Task MarkPublished(Guid publicationId, string? externalUrl, CancellationToken ct = default) => Complete(publicationId, externalUrl, null, ct);

    private async Task Complete(Guid publicationId, string? externalUrl, int? recipientsCount, CancellationToken ct)
    {
        var publication = await db.Publications.FirstOrDefaultAsync(p => p.Id == publicationId, ct);
        if (publication is null || publication.Status != PublicationStatuses.Queued) return;
        var post = await db.Posts.FirstOrDefaultAsync(p => p.Id == publication.PostId, ct);
        if (post is null) return;
        var now = time.GetUtcNow();
        publication.Done(null, now, externalUrl, recipientsCount);
        db.PostEvents.Add(new PostEvent(post.Id, now, null, PostEventKinds.PublicationDone, publication.Channel));
        await db.SaveChangesAsync(ct);
        await PostPublishing.PublishIfAllDone(db, post.Id, now, ct);
    }

    public async Task MarkFailed(Guid publicationId, string reason, CancellationToken ct = default)
    {
        var publication = await db.Publications.FirstOrDefaultAsync(p => p.Id == publicationId, ct);
        if (publication is null || publication.Status != PublicationStatuses.Queued) return;
        publication.Failed(reason.Length > 64 ? reason[..64] : reason);
        db.PostEvents.Add(new PostEvent(publication.PostId, time.GetUtcNow(), null, PostEventKinds.PublicationFailed, publication.Channel));
        await db.SaveChangesAsync(ct);
    }
}
