using Hrm.Modules.Engagement.Contracts;
using Hrm.Modules.Engagement.Domain;
using Hrm.Modules.Engagement.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Migrator;

/// <summary>
/// eNPS, план заходів, КРІ й календар для Local і демо-стенду: чотири завершені опитування, одне триває, усі числа й коментарі вигадані. Лише додає: якщо для
/// підрозділу вже є опитування, нічого не робить.
/// </summary>
internal static class EngagementSeed
{
    private const int MinGroup = 6;

    private static readonly string[] Comments =
    [
        "Вигаданий коментар: подобається команда й те, що допомагають новачкам.", "Вигаданий коментар: хочеться частіше чути, куди рухається компанія.",
        "Вигаданий коментар: бракує навчання з нових програм.", "Вигаданий коментар: графік зручний, керівник слухає.",
        "Вигаданий коментар: техніку варто оновлювати швидше.", "Вигаданий коментар: більше ясності щодо премій."
    ];

    public static async Task Run(IServiceProvider sp, Guid root, Guid? manager, CancellationToken ct)
    {
        var toggles = sp.GetRequiredService<IFeatureToggles>();
        var db = sp.GetRequiredService<EngagementDbContext>();
        if (!await toggles.IsEnabled(EngagementFeatureKeys.Enps, ct) || await db.Surveys.AnyAsync(s => s.RootDepartmentId == root, ct)) return;
        var all = await sp.GetRequiredService<IOrgOverview>().GetDepartmentTree(null, ct);
        var top = all.FirstOrDefault(d => d.Id == root);
        if (top is null) return;
        var tree = all.Where(d => d.Path.StartsWith(top.Path, StringComparison.Ordinal)).ToList();
        var protector = sp.GetRequiredService<IFieldProtector>();
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);

        // Чотири квартали: показник поволі зростає. Дочірні підрозділи різного розміру, щоб було видно й приховану малу групу.
        for (var quarter = 3; quarter >= 0; quarter--)
        {
            var closedAt = now.AddDays(-20 - 91 * quarter);
            var s = new EnpsSurvey($"Опитування команди, {closedAt:MM.yyyy}", root, today.AddDays(-20 - 91 * quarter));
            var nodes = tree.Where(d => d.Id != root).Select((d, i) => new EnpsNode(d.Id, d.ParentId, d.Name, 9 + (i * 5) % 12, Votes(5 + (i * 3) % 9, quarter + i))).ToList();
            var own = new EnpsNode(root, null, top.Name, 12, Votes(9, quarter));
            var results = EnpsTree.Compute(nodes, own, MinGroup);
            s.Launch(results.First(r => r.Node == own).Invited, results.First(r => r.Node == own).Invited - 3, MinGroup, closedAt.AddDays(-14));
            s.Close(closedAt);
            // Події «опитування відкрито» старих опитувань нікого не сповіщають: завершене опитування не має учасників.
            db.Surveys.Add(s);
            db.Results.AddRange(results.Select(r => new EnpsResult
            {
                SurveyId = s.Id, DepartmentId = r.Node.Id, ParentId = r.Node.ParentId, Name = r.Node.Name, Invited = r.Invited,
                Responses = r.Shown?.Total, Promoters = r.Shown?.Promoters, Passives = r.Shown?.Passives, Detractors = r.Shown?.Detractors
            }));
            if (quarter == 0)
                foreach (var text in Comments)
                {
                    var c = new EnpsComment { SurveyId = s.Id };
                    c.Body = protector.Protect(text, $"engage.enps_comment:{c.Id}");
                    db.Comments.Add(c);
                }
        }

        var facts = sp.GetRequiredService<IEmploymentFacts>();
        var ids = tree.Select(d => d.Id).ToHashSet();
        var people = new List<MainPlacement>();
        for (Guid? after = null; ;)
        {
            var page = await facts.ListMainPlacements(after, 1000, today, ct);
            people.AddRange(page.Items.Where(p => ids.Contains(p.DepartmentId)));
            if (page.LastPersonId is not { } last) break;
            after = last;
        }
        var busy = (await db.Invites.Select(i => i.PersonId).ToListAsync(ct)).ToHashSet();
        var invited = people.Where(p => !busy.Contains(p.PersonId)).ToList();
        if (invited.Count >= MinGroup)
        {
            var active = new EnpsSurvey("Опитування команди, зараз", root, today.AddDays(21));
            active.Launch(invited.Count, invited.Count, MinGroup, now);
            db.Surveys.Add(active);
            db.Invites.AddRange(invited.Select(p => new EnpsInvite { SurveyId = active.Id, PersonId = p.PersonId, DepartmentId = p.DepartmentId }));
        }

        var owner = people.FirstOrDefault()?.PersonId;
        void Action(Guid department, string title, int due, string status)
        {
            var a = new PlanAction(department);
            a.Update(title, null, owner, today.AddDays(due), status, today);
            db.PlanActions.Add(a);
        }
        var child = tree.FirstOrDefault(d => d.ParentId == root)?.Id ?? root;
        Action(root, "Щомісячна зустріч команди з відкритими запитаннями", 40, PlanStatuses.InProgress);
        Action(child, "Навчання з нової програми обліку", 5, PlanStatuses.InProgress);
        Action(child, "Пояснити команді правила преміювання", -6, PlanStatuses.Planned);
        Action(root, "Оновити план заміни техніки", -30, PlanStatuses.Done);

        var staffing = (await sp.GetRequiredService<IOrgOverview>().GetStaffing(ids.ToList(), today, ct)).Where(r => r.People > 0).DistinctBy(r => (r.DepartmentId, r.PositionId)).Take(3).ToList();
        (string Title, string Unit, string Direction, int Weight, decimal Target, decimal? Actual)[] goals =
        [
            ("Виконання плану робіт", "%", KpiDirections.Up, 50, 100, 93), ("Втрати під час зберігання", "%", KpiDirections.Down, 30, 2, 2.8m), ("Навчені наставники", "осіб", KpiDirections.Up, 20, 4, null)
        ];
        foreach (var (row, i) in staffing.Select((r, i) => (r, i)))
            foreach (var g in goals.Take(3 - i % 2))
            {
                var k = new KpiGoal(today.Year, row.DepartmentId, row.PositionId);
                k.Update(g.Title, g.Unit, g.Direction, g.Weight, g.Target);
                k.SetActual(g.Actual is { } a && g.Direction == KpiDirections.Up ? a - i * 9 : g.Actual, null, today);
                db.KpiGoals.Add(k);
            }

        if (manager is { } me)
        {
            void Item(string kind, string title, int day, int hour, int? minutes, string? notes)
            {
                var at = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(today.AddDays(day).ToDateTime(new TimeOnly(hour, 0)), zone), TimeSpan.Zero);
                var a = new AgendaItem(me);
                a.Update(kind, title, at, minutes is { } m ? at.AddMinutes(m) : null, null, notes is null ? "" : protector.Protect(notes, $"engage.agenda_item:{a.Id}:notes"), null, now);
                db.Agenda.Add(a);
            }
            Item(AgendaKinds.Meeting, "Зустріч щодо результатів eNPS", 1, 10, 60, "Вигадана нотатка: обговорити навчання й план заходів.");
            Item(AgendaKinds.Meeting, "Планування тижня", 3, 9, 45, null);
            Item(AgendaKinds.Task, "Оновити факт КРІ за місяць", 2, 16, null, null);
        }
        await db.SaveChangesAsync(ct);

        static EnpsCounts Votes(int n, int shift)
        {
            var detractors = Math.Min(n / 3, (shift % 4) + 1);
            var passives = n / 4;
            return new EnpsCounts(n - passives - detractors, passives, detractors);
        }
    }
}
