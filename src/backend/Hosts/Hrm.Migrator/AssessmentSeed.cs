using System.Text.Json;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Migrator;

/// <summary>
/// Оцінка 360 для Local і демо-стенду: тестова модель компетенцій (<see cref="SampleCompetencyModel"/>, позначка <c>is_sample</c>), завершена сесія (один результат
/// відкрито працівнику, один — без окремих груп через поріг) і сесія, що триває. Усі відповіді вигадані. Лише додає; охорона — модель-приклад.
/// </summary>
internal static class AssessmentSeed
{
    private const int MinGroup = 3;

    public static async Task Run(IServiceProvider sp, Guid department, Guid owner, Guid? employee, CancellationToken ct)
    {
        var toggles = sp.GetRequiredService<IFeatureToggles>();
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct) || !await toggles.IsEnabled(DevelopmentFeatureKeys.Assessment, ct)) return;
        var db = sp.GetRequiredService<DevelopmentDbContext>();
        if (await db.CompetencyModels.AnyAsync(m => m.IsSample, ct)) return;
        var subtree = await sp.GetRequiredService<IOrgDirectory>().GetSubtree(department, ct);
        var people = (await sp.GetRequiredService<IEmploymentFacts>().ListActiveEmployments(subtree, null, null, 100, ct))
            .DistinctBy(e => e.PersonId).Select(e => (e.PersonId, Department: e.DepartmentId))
            // Людину, з якою зв'язано вхід employee, оцінюють першою: її сторінка «Оцінювання» має і результат, і анкети.
            .OrderByDescending(p => p.PersonId == employee).ToList();
        if (people.Count < 6) return;
        var protector = sp.GetRequiredService<IFieldProtector>();
        var time = sp.GetRequiredService<TimeProvider>();
        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);

        var model = new CompetencyModel(SampleCompetencyModel.Title, SampleCompetencyModel.Description, SampleCompetencyModel.Scale, isSample: true);
        model.Activate();
        db.CompetencyModels.Add(model);
        var competencies = SampleCompetencyModel.Items.Select((i, n) => new Competency(model.Id, n, i.Category, i.Title, i.Description, i.Indicators)).ToList();
        db.Competencies.AddRange(competencies);
        var ids = competencies.Select(c => c.Id).ToList();

        // Завершена: перша людина — три колеги (група видима), друга — два колеги й один підлеглий (лише разом).
        var closed = new AssessmentSession("Вигадана оцінка 360: осінь", model.Id, AssessmentRoles.All, today.AddDays(-15), owner);
        closed.Activate(now.AddDays(-45), MinGroup);
        closed.Close(now.AddDays(-14));
        db.AssessmentSessions.Add(closed);
        var first = Subject(closed, 0, [(0, "self", 4), (1, "manager", 3), (2, "peer", 4), (3, "peer", 3), (4, "peer", 5)]);
        first.SetConclusion(protector.Protect("Вигаданий висновок: сильна командна робота, варто більше делегувати. Наступний крок — додати ціль у план розвитку.",
            $"develop.assessment_subject:{first.Id}:conclusion"), owner);
        first.Release(now.AddDays(-7), owner);
        Subject(closed, 1, [(1, "self", 3), (0, "peer", 4), (2, "peer", 2), (3, "report", 4)]);

        // Триває: ще ніхто не відповів.
        var active = new AssessmentSession("Вигадана оцінка 360: зима", model.Id, AssessmentRoles.All, today.AddDays(60), owner);
        active.Activate(now, MinGroup);
        db.AssessmentSessions.Add(active);
        Subject(active, 2, [(2, "self", null), (1, "manager", null), (0, "peer", null), (3, "peer", null), (4, "peer", null)]);
        Subject(active, 0, [(0, "self", null), (1, "manager", null), (3, "peer", null), (4, "peer", null), (5, "peer", null)]);
        await db.SaveChangesAsync(ct);

        AssessmentSubject Subject(AssessmentSession s, int person, (int Person, string Role, int? Level)[] raters)
        {
            var x = new AssessmentSubject(s.Id, people[person].PersonId, people[person].Department);
            db.AssessmentSubjects.Add(x);
            var answers = new List<AssessmentAnswer>();
            foreach (var (rater, role, level) in raters)
            {
                var r = new AssessmentRater(x.Id, people[rater].PersonId, role);
                db.AssessmentRaters.Add(r);
                if (level is not { } l) continue;
                r.Submit();
                var scores = ids.Select((id, i) => (id, Score: (int?)Math.Clamp(l + i % 3 - 1, 1, SampleCompetencyModel.Scale.Count))).ToDictionary(v => v.id, v => v.Score);
                var answer = new AssessmentAnswer(role, scores, "Вигаданий коментар: допомагає колегам", "Вигаданий коментар: раніше попереджати про затримки");
                answers.Add(answer);
                var row = new AssessmentAnswerRow { SubjectId = x.Id, Role = role };
                row.Payload = protector.Protect(JsonSerializer.Serialize(new { answer.Scores, answer.Strengths, answer.Growth }), $"develop.assessment_answer:{row.Id}:payload");
                db.AssessmentAnswers.Add(row);
            }
            if (answers.Count > 0) x.SetOverall(AssessmentScoring.Compute(answers, ids, MinGroup).Average);
            return x;
        }
    }
}
