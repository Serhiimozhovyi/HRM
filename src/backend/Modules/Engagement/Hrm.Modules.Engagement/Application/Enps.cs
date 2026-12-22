using System.Security.Cryptography;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Engagement.Contracts;
using Hrm.Modules.Engagement.Domain;
using Hrm.Modules.Engagement.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Engagement.Application;

/// <summary><c>answered</c> null — відповідей поки менше за поріг або результат приховано.</summary>
public sealed record EnpsSurveyDto(
    Guid Id, string Title, Guid? DepartmentId, string? DepartmentName, DateOnly EndsOn, string Status, int Invited, int Reachable, int? Answered, int? Score,
    DateTimeOffset? LaunchedAt, DateTimeOffset? ClosedAt, bool HasComments);

public sealed record SaveEnpsSurveyRequest(string? Title, Guid? DepartmentId, DateOnly EndsOn);

/// <summary>Моє опитування; <c>survey</c> null — зараз відповідати нічого не треба.</summary>
public sealed record MyEnpsDto(MyEnpsSurveyDto? Survey);
public sealed record MyEnpsSurveyDto(Guid Id, string Title, DateOnly EndsOn, bool Answered, int MinGroup);

/// <summary>Відповідь: id опитування — у тілі, а не в адресі, щоб журнали запитів не зв'язували людину з опитуванням.</summary>
public sealed record AnswerEnpsRequest(Guid SurveyId, [property: Sensitive] int? Score, [property: Sensitive] string? Comment);

/// <summary>Числа підрозділу; усі null — приховано, бо відповідей замало або вони розкрили б меншу групу.</summary>
public sealed record EnpsFiguresDto(int Invited, int? Responses, int? Score, int? Promoters, int? Passives, int? Detractors);
public sealed record EnpsPointDto(Guid SurveyId, string Title, DateTimeOffset ClosedAt, EnpsFiguresDto Figures);
public sealed record EnpsRowDto(Guid DepartmentId, string Name, EnpsFiguresDto Figures, int? PreviousScore);

/// <summary>
/// eNPS вибраного підрозділу в динаміці й розріз останнього опитування за дочірніми підрозділами. <c>focusName</c> null і порожня <c>history</c> — у області кілька окремих
/// підрозділів, тож є лише <c>rows</c>.
/// </summary>
public sealed record EnpsOverviewDto(int MinGroup, string? FocusName, IReadOnlyList<EnpsPointDto> History, IReadOnlyList<EnpsRowDto> Rows);

/// <summary>Ведення опитувань: чернетка, запуск, завершення (<c>engagement.survey.manage</c>). Хто відповів, не видно нікому.</summary>
internal sealed class EnpsSurveys(
    EngagementDbContext db, EngagementAccess access, EngagementCrypto crypto, IOrgOverview overview, IEmploymentFacts facts, IAccessDirectory accounts,
    ISettings settings, TimeProvider time) : ISurveyAudience
{
    private static NotFoundException NotFound() => new("enps_not_found", "Опитування не знайдено.");

    private const string Manage = EngagementPermissionCodes.SurveyManage;

    private async Task<EnpsSurvey> Load(Guid id, CancellationToken ct)
    {
        var s = await db.Surveys.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw NotFound();
        var scope = await access.Scope(Manage, ct);
        return scope.Unrestricted || (s.RootDepartmentId is { } d && scope.Allows(d)) ? s : throw NotFound();
    }

    private async Task<(string Title, Guid? Root, DateOnly EndsOn)> Validate(SaveEnpsSurveyRequest r, CancellationToken ct)
    {
        var title = Input.Text(r.Title, EnpsSurvey.TitleMax, "Назва");
        var today = Kyiv.Today(time);
        if (r.EndsOn < today || r.EndsOn > today.AddDays(90)) throw Input.Invalid("Останній день — від сьогодні й не пізніше ніж за 90 днів.");
        if (r.DepartmentId is { } d)
        {
            if (!(await access.AreaOf(Manage, ct)).Has(d)) throw EngagementAccess.DepartmentNotFound();
        }
        else if (!(await access.Scope(Manage, ct)).Unrestricted) throw Input.Invalid("Оберіть підрозділ: опитати всю компанію може лише той, хто веде всю компанію.");
        return (title, r.DepartmentId, r.EndsOn);
    }

    public async Task<IReadOnlyList<EnpsSurveyDto>> List(CancellationToken ct)
    {
        var scope = await access.Scope(Manage, ct);
        var q = db.Surveys.AsNoTracking();
        if (!scope.Unrestricted)
        {
            var ids = scope.DepartmentIds.ToList();
            q = q.Where(s => s.RootDepartmentId != null && ids.Contains(s.RootDepartmentId.Value));
        }
        return await Map(await q.OrderByDescending(s => s.LaunchedAt ?? s.CreatedAt).ThenBy(s => s.Id).Take(100).ToListAsync(ct), ct);
    }

    private async Task<IReadOnlyList<EnpsSurveyDto>> Map(IReadOnlyList<EnpsSurvey> list, CancellationToken ct)
    {
        var ids = list.Select(s => s.Id).ToList();
        var names = await facts.GetDepartmentNames(list.Where(s => s.RootDepartmentId is not null).Select(s => s.RootDepartmentId!.Value).Distinct().ToList(), ct);
        var answered = await db.Invites.AsNoTracking().Where(i => ids.Contains(i.SurveyId) && i.Answered).GroupBy(i => i.SurveyId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var results = (await db.Results.AsNoTracking().Where(r => ids.Contains(r.SurveyId)).ToListAsync(ct)).ToLookup(r => r.SurveyId);
        var comments = (await db.Comments.AsNoTracking().Where(c => ids.Contains(c.SurveyId)).Select(c => c.SurveyId).Distinct().ToListAsync(ct)).ToHashSet();
        return list.Select(s =>
        {
            var root = results[s.Id].FirstOrDefault(r => r.DepartmentId == s.RootDepartmentId);
            var count = s.Status == EnpsStatuses.Active && answered.GetValueOrDefault(s.Id) is var n && n >= s.MinGroup ? n : root?.Responses;
            return new EnpsSurveyDto(s.Id, s.Title, s.RootDepartmentId, s.RootDepartmentId is { } d ? names.GetValueOrDefault(d) : null, s.EndsOn, s.Status, s.Invited, s.Reachable, count,
                root is null ? null : EnpsResults.Figures(root).Score, s.LaunchedAt, s.ClosedAt, comments.Contains(s.Id));
        }).ToList();
    }

    private async Task<EnpsSurveyDto> One(EnpsSurvey s, CancellationToken ct) => (await Map([s], ct))[0];

    public async Task<EnpsSurveyDto> Create(SaveEnpsSurveyRequest r, CancellationToken ct)
    {
        var (title, root, endsOn) = await Validate(r, ct);
        var s = new EnpsSurvey(title, root, endsOn);
        db.Surveys.Add(s);
        await db.SaveChangesAsync(ct);
        return await One(s, ct);
    }

    public async Task<EnpsSurveyDto> Update(Guid id, SaveEnpsSurveyRequest r, CancellationToken ct)
    {
        var s = await Load(id, ct);
        var (title, root, endsOn) = await Validate(r, ct);
        s.Update(title, root, endsOn);
        await db.SaveChangesAsync(ct);
        return await One(s, ct);
    }

    public async Task Delete(Guid id, CancellationToken ct)
    {
        var s = await Load(id, ct);
        s.EnsureDraft();
        db.Surveys.Remove(s);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Фіксує склад учасників: усі, хто зараз працює в підрозділі. Людина може брати участь лише в одному опитуванні одночасно (унікальний індекс запрошень).</summary>
    public async Task<EnpsSurveyDto> Launch(Guid id, CancellationToken ct)
    {
        var s = await Load(id, ct);
        s.EnsureDraft();
        var today = Kyiv.Today(time);
        if (s.EndsOn < today) throw Input.Invalid("Останній день уже минув. Змініть його перед запуском.");
        HashSet<Guid>? departments = s.RootDepartmentId is { } root ? (await access.AreaOf(Manage, ct)).Under(root).ToHashSet() : null;
        var people = new List<(Guid Person, Guid Department)>();
        for (Guid? after = null; ;)
        {
            var page = await facts.ListMainPlacements(after, 1000, today, ct);
            people.AddRange(page.Items.Where(p => departments is null || departments.Contains(p.DepartmentId)).Select(p => (p.PersonId, p.DepartmentId)));
            if (page.LastPersonId is not { } last) break;
            after = last;
        }
        var reachable = 0;
        foreach (var chunk in people.Select(p => p.Person).Chunk(1000)) reachable += (await accounts.FindActiveUsersByEmployees(chunk, ct)).Count;
        s.Launch(people.Count, reachable, await EngagementSettings.MinGroup(settings, ct), time.GetUtcNow());
        db.Invites.AddRange(people.Select(p => new EnpsInvite { SurveyId = s.Id, PersonId = p.Person, DepartmentId = p.Department }));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new AppException("enps_not_draft", "Опитування вже запущено.", 409); }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new AppException("enps_overlap", "Хтось із цих людей уже бере участь в іншому опитуванні. Дочекайтеся його завершення.", 409);
        }
        return await One(s, ct);
    }

    public async Task<EnpsSurveyDto> CloseByHand(Guid id, CancellationToken ct)
    {
        await Load(id, ct);
        await Close(id, ct);
        return await One(await db.Surveys.AsNoTracking().FirstAsync(x => x.Id == id, ct), ct);
    }

    /// <summary>
    /// Завершує збір однією транзакцією: рахує результати, лишає тільки показні числа й перемішані коментарі, а відповіді й запрошення видаляє. Блокування рядка чекає
    /// відповідь, яка саме зберігається.
    /// </summary>
    public async Task Close(Guid id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"select 1 from engage.enps_survey where id = {id} for update", ct);
        var s = await db.Surveys.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw NotFound();
        s.Close(time.GetUtcNow());
        var invites = await db.Invites.Where(i => i.SurveyId == id).ToListAsync(ct);
        var votes = await db.Votes.Where(v => v.SurveyId == id).ToListAsync(ct);
        var answers = votes.Select(v => crypto.ReadVote(v.Id, v.Payload)).ToList();

        var tree = await overview.GetDepartmentTree(null, ct);
        var rootPath = tree.FirstOrDefault(d => d.Id == s.RootDepartmentId)?.Path;
        var used = invites.Select(i => i.DepartmentId).ToHashSet();
        // Підрозділ міг переїхати чи зникнути під час збору: його люди рахуються на верхньому рівні опитування.
        var inside = tree.Where(d => d.Id != s.RootDepartmentId && (s.RootDepartmentId is null || (rootPath is not null && d.Path.StartsWith(rootPath, StringComparison.Ordinal)))
            && tree.Any(x => used.Contains(x.Id) && x.Path.StartsWith(d.Path, StringComparison.Ordinal))).ToList();
        var known = inside.Select(d => d.Id).ToHashSet();
        EnpsNode Node(Guid? nodeId, Guid? parent, string name, Func<Guid, bool> own) => new(nodeId, parent, name, invites.Count(i => own(i.DepartmentId)),
            answers.Where(a => own(a.DepartmentId)).Aggregate(default(EnpsCounts), (sum, a) => sum + EnpsCounts.Of(a.Score)));
        var top = Node(s.RootDepartmentId, null, tree.FirstOrDefault(d => d.Id == s.RootDepartmentId)?.Name ?? "Уся компанія", d => !known.Contains(d));
        var nodes = inside.Select(d => Node(d.Id, d.ParentId is { } p && known.Contains(p) ? p : s.RootDepartmentId, d.Name, x => x == d.Id)).ToList();
        db.Results.AddRange(EnpsTree.Compute(nodes, top, s.MinGroup).Select(r => new EnpsResult
        {
            SurveyId = id, DepartmentId = r.Node.Id, ParentId = r.Node.ParentId, Name = r.Node.Name, Invited = r.Invited,
            Responses = r.Shown?.Total, Promoters = r.Shown?.Promoters, Passives = r.Shown?.Passives, Detractors = r.Shown?.Detractors
        }));

        var comments = answers.Where(a => a.Comment is not null).Select(a => a.Comment!).ToArray();
        if (comments.Length >= s.MinGroup)
        {
            RandomNumberGenerator.Shuffle<string>(comments);
            foreach (var text in comments)
            {
                var c = new EnpsComment { SurveyId = id };
                c.Body = crypto.ProtectComment(c.Id, text);
                db.Comments.Add(c);
            }
        }
        db.Votes.RemoveRange(votes);
        db.Invites.RemoveRange(invites);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
    }

    public async Task<IReadOnlyList<string>> Comments(Guid id, CancellationToken ct)
    {
        await Load(id, ct);
        // Порядок за випадковим id: порядок вставки нічого не каже про автора.
        return (await db.Comments.AsNoTracking().Where(c => c.SurveyId == id).OrderBy(c => c.Id).ToListAsync(ct)).Select(c => crypto.ReadComment(c.Id, c.Body)).ToList();
    }

    async Task<SurveyAudience?> ISurveyAudience.Get(Guid surveyId, CancellationToken ct)
    {
        var s = await db.Surveys.AsNoTracking().FirstOrDefaultAsync(x => x.Id == surveyId && x.Status == EnpsStatuses.Active, ct);
        return s is null ? null : new SurveyAudience(s.EndsOn, await db.Invites.AsNoTracking().Where(i => i.SurveyId == surveyId).Select(i => i.PersonId).ToListAsync(ct));
    }
}

/// <summary>Моя відповідь. Дві транзакції (ADR-0040, як ADR-0029): спершу «відповів», потім зашифрований голос без людини й часу.</summary>
internal sealed class EnpsAnswers(EngagementDbContext db, EngagementAccess access, EngagementCrypto crypto)
{
    public const int CommentMax = 2000;

    private static AppException Closed() => new("enps_closed", "Опитування вже завершено.", 409);

    private Task<EnpsInvite?> Invite(IReadOnlyList<Guid> selves, CancellationToken ct) =>
        db.Invites.AsNoTracking().Where(i => selves.Contains(i.PersonId)).OrderBy(i => i.Answered).FirstOrDefaultAsync(ct);

    public async Task<MyEnpsDto> Mine(CancellationToken ct)
    {
        if (await Invite(await access.Selves(ct), ct) is not { } invite) return new MyEnpsDto(null);
        var s = await db.Surveys.AsNoTracking().FirstAsync(x => x.Id == invite.SurveyId, ct);
        return new MyEnpsDto(new MyEnpsSurveyDto(s.Id, s.Title, s.EndsOn, invite.Answered, s.MinGroup));
    }

    public async Task Answer(AnswerEnpsRequest r, CancellationToken ct)
    {
        if (r.Score is not { } score || score is < 0 or > 10) throw Input.Invalid("Оберіть оцінку від 0 до 10.");
        var comment = Input.Optional(r.Comment, CommentMax, "Коментар");
        var selves = await access.Selves(ct);
        var invite = await db.Invites.AsNoTracking().FirstOrDefaultAsync(i => i.SurveyId == r.SurveyId && selves.Contains(i.PersonId), ct)
            ?? throw new NotFoundException("enps_not_found", "Для вас зараз немає відкритого опитування.");

        // Шифрування — до транзакцій: між ними не лишається роботи, що могла б упасти.
        var vote = new EnpsVote { SurveyId = r.SurveyId };
        vote.Payload = crypto.ProtectVote(vote.Id, new EngagementCrypto.Vote(invite.DepartmentId, score, comment));

        await Mark(invite, true, ct);
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(CancellationToken.None);
            if (!await Open(r.SurveyId, CancellationToken.None)) throw Closed();
            db.Votes.Add(vote);
            await db.SaveChangesAsync(CancellationToken.None);
            await tx.CommitAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is DbUpdateException or Npgsql.NpgsqlException or TimeoutException or InvalidOperationException)
        {
            db.ChangeTracker.Clear();
            // Зв'язок міг обірватися вже після commit: збережений голос не повторюємо.
            if (await db.Votes.AsNoTracking().AnyAsync(v => v.Id == vote.Id, CancellationToken.None)) return;
            await Mark(invite, false, CancellationToken.None);
            throw new AppException("enps_not_saved", "Відповідь не збережено через збій. Спробуйте надіслати ще раз.", StatusCodes.Status503ServiceUnavailable);
        }
        finally { db.ChangeTracker.Clear(); }
    }

    /// <summary><c>for share</c> не дає завершити опитування, поки транзакція не закінчиться.</summary>
    private Task<bool> Open(Guid surveyId, CancellationToken ct) =>
        db.Database.SqlQuery<string>($"select status as \"Value\" from engage.enps_survey where id = {surveyId} for share").AnyAsync(s => s == EnpsStatuses.Active, ct);

    private async Task Mark(EnpsInvite invite, bool answered, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await Open(invite.SurveyId, ct)) throw Closed();
        // Блокування рядка: дві вкладки не проголосують двічі.
        await db.Database.ExecuteSqlAsync($"select 1 from engage.enps_invite where id = {invite.Id} for update", ct);
        var row = await db.Invites.FirstOrDefaultAsync(i => i.Id == invite.Id, ct) ?? throw Closed();
        if (row.Answered == answered) throw new AppException("enps_answered", "Ви вже відповіли на це опитування.", 409);
        row.Answered = answered;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
    }
}

/// <summary>Результати завершених опитувань у межах <c>engagement.result.read</c>. Які підрозділи приховати, вирішено при завершенні й однаково для всіх.</summary>
internal sealed class EnpsResults(EngagementDbContext db, EngagementAccess access, ISettings settings)
{
    private const int HistoryLimit = 12;

    public static EnpsFiguresDto Figures(EnpsResult r) => new(r.Invited, r.Responses,
        r.Responses is { } n and > 0 ? EnpsCounts.Score(r.Promoters!.Value, r.Detractors!.Value, n) : null, r.Promoters, r.Passives, r.Detractors);

    public async Task<EnpsOverviewDto> Overview(Guid? departmentId, CancellationToken ct)
    {
        var scope = await access.Scope(EngagementPermissionCodes.ResultRead, ct);
        if (departmentId is { } asked && !(await access.AreaOf(EngagementPermissionCodes.ResultRead, ct)).Has(asked)) throw EngagementAccess.DepartmentNotFound();
        var min = await EngagementSettings.MinGroup(settings, ct);

        var surveys = await db.Surveys.AsNoTracking().Where(s => s.Status == EnpsStatuses.Closed).OrderByDescending(s => s.ClosedAt).Take(100).ToListAsync(ct);
        var ids = surveys.Select(s => s.Id).ToList();
        var rows = (await db.Results.AsNoTracking().Where(r => ids.Contains(r.SurveyId)).ToListAsync(ct))
            .Where(r => scope.Unrestricted || (r.DepartmentId is { } d && scope.Allows(d))).ToLookup(r => r.SurveyId);

        // Верх області в опитуванні: рядки, чийого батька користувач не бачить. Один — це «мій підрозділ», кілька — лише порівняння.
        static IReadOnlyList<EnpsResult> Tops(IEnumerable<EnpsResult> list)
        {
            var all = list.ToList();
            var seen = all.Where(r => r.DepartmentId is not null).Select(r => r.DepartmentId!.Value).ToHashSet();
            var company = all.Where(r => r.DepartmentId is null).ToList();
            return company.Count > 0 ? company : all.Where(r => r.ParentId is not { } p || !seen.Contains(p)).ToList();
        }
        EnpsResult? Focus(Guid surveyId)
        {
            if (departmentId is { } d) return rows[surveyId].FirstOrDefault(r => r.DepartmentId == d);
            var tops = Tops(rows[surveyId]);
            return tops.Count == 1 ? tops[0] : null;
        }

        var visible = surveys.Where(s => departmentId is null ? rows[s.Id].Any() : Focus(s.Id) is not null).ToList();
        if (visible.Count == 0) return new EnpsOverviewDto(min, null, [], []);
        var latest = visible[0];
        var focus = Focus(latest.Id);
        // Динаміка — лише для того самого підрозділу: опитування іншого підрозділу порівнювати не можна.
        var history = focus is null ? [] : visible.Select(s => (Survey: s, Row: rows[s.Id].FirstOrDefault(r => r.DepartmentId == focus.DepartmentId))).Where(x => x.Row is not null)
            .Take(HistoryLimit).Select(x => new EnpsPointDto(x.Survey.Id, x.Survey.Title, x.Survey.ClosedAt!.Value, Figures(x.Row!))).ToList();

        var parts = focus is null ? Tops(rows[latest.Id]) : rows[latest.Id].Where(r => r != focus && r.ParentId == focus.DepartmentId).ToList();
        int? Previous(Guid department) => visible.Skip(1).Select(s => rows[s.Id].FirstOrDefault(r => r.DepartmentId == department)).FirstOrDefault(r => r is not null) is { } r
            ? Figures(r).Score : null;
        return new EnpsOverviewDto(min, focus?.Name, history,
            parts.Where(r => r.DepartmentId is not null).OrderBy(r => r.Name, StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("uk-UA"), true))
                .Select(r => new EnpsRowDto(r.DepartmentId!.Value, r.Name, Figures(r), Previous(r.DepartmentId.Value))).ToList());
    }
}
