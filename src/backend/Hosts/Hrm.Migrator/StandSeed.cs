using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;
using Hrm.Modules.Access.Domain;
using Hrm.Modules.Access.Infrastructure;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.Recruiting.Application.Ai;
using Hrm.Platform.Domain;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Migrator;

/// <summary>
/// Лише Local, тестовий стенд (deploy/stand): реальні відкриті вакансії компанії з її сайту і реальні публічні резюме з сайтів роботи.
/// Вакансії — у файлі <c>StandSeed:Vacancies</c> (у репозиторії), кандидати — у файлі <c>StandSeed:Candidates</c>
/// (не комітиться: персональні дані з публічних резюме, лише для стенду). Усі кандидати на етапі «Резюме отримано» —
/// ще не розглянуті, без контактів: посилання на публічне резюме в профілі. Ідемпотентно (за джерелом <see cref="Source"/>).
/// </summary>
internal static class StandSeed
{
    public const string Source = "seed:stand";
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record VacancyFile(string Source, string Company, DateOnly PublishedOn, List<VacancyRow> Vacancies);
    private sealed record VacancyRow(string Code, string Title, string Region, string Location, string Direction, string Business, string Level,
        int Headcount, string Responsibilities, string Requirements, string Conditions);
    private sealed record CandidateFile(Dictionary<string, List<CandidateRow>> Candidates);
    private sealed record CandidateRow(string Url, string Title, string? Name, int? Age, string? City, string? Salary, string? Experience,
        string? Education, string? Updated, string? Source = null, string? Email = null, List<string>? Phones = null, string? Conclusion = null);

    /// <summary>Оргструктура компанії й вакансії; повертає корінь (область ролей рекрутера, керівника й HRBP на стенді).</summary>
    public static async Task<Guid?> Run(IServiceProvider sp, IConfiguration config, Guid recruiter, Guid manager, Guid? managerB, Guid hr, CancellationToken ct)
    {
        var vacanciesPath = config["StandSeed:Vacancies"];
        if (string.IsNullOrEmpty(vacanciesPath) || !File.Exists(vacanciesPath)) return null;
        var file = JsonSerializer.Deserialize<VacancyFile>(await File.ReadAllTextAsync(vacanciesPath, ct), Json)!;
        var org = sp.GetRequiredService<OrgDbContext>();
        var root = await SeedOrg(org, file, ct);
        await SeedVacancies(sp.GetRequiredService<RecruitingDbContext>(), org, file, [manager, managerB ?? manager, recruiter], hr, ct);
        await SeedCandidates(sp.GetRequiredService<RecruitingDbContext>(), config["StandSeed:Candidates"], recruiter, sp.GetRequiredService<TimeProvider>(), ct);
        await EnqueueAi(sp, recruiter, hr, ct);
        return root;
    }

    /// <summary>Додає ролям рекрутера, керівника й HRBP область «піддерево компанії стенду» (після SeedUsers, який прибирає зайві області).</summary>
    public static async Task GrantScopes(AccessDbContext db, Guid root, IEnumerable<(Guid User, string Role)> grants, CancellationToken ct)
    {
        var roles = await db.Roles.AsNoTracking().ToDictionaryAsync(r => r.Code, r => r.Id, ct);
        foreach (var (user, role) in grants)
            if (!await db.RoleAssignments.AnyAsync(a => a.UserId == user && a.RoleId == roles[role] && a.Scope == ScopeKind.Subtree && a.RootDepartmentId == root, ct))
                db.RoleAssignments.Add(new RoleAssignment(user, roles[role], ScopeKind.Subtree, root));
        await db.SaveChangesAsync(ct);
    }

    private static async Task<Guid> SeedOrg(OrgDbContext db, VacancyFile file, CancellationToken ct)
    {
        var existing = await db.Departments.AsNoTracking().Where(d => d.Source == Source && d.ExtRef == "ROOT").Select(d => (Guid?)d.Id).FirstOrDefaultAsync(ct);
        if (existing is { } id) return id;
        var enterprise = new Enterprise(Source, "E", file.Company);
        db.Enterprises.Add(enterprise);
        await db.SaveChangesAsync(ct);

        async Task<Department> Dept(string ext, string name, Department? parent)
        {
            var d = new Department(Source, ext, enterprise.Id, name);
            d.Update(enterprise.Id, name, parent?.Id);
            d.SetPath(Department.BuildPath(parent?.Path ?? "/", d.Id));
            db.Departments.Add(d);
            await db.SaveChangesAsync(ct);
            return d;
        }
        // Регіон (область) → локація: так компанія групує вакансії на сайті.
        var root = await Dept("ROOT", file.Company, null);
        var regions = new Dictionary<string, Department>();
        var locations = new Dictionary<string, Department>();
        var seq = 0;
        foreach (var v in file.Vacancies)
        {
            if (!regions.TryGetValue(v.Region, out var region))
                regions[v.Region] = region = await Dept($"R-{v.Region}", $"{v.Region} область", root);
            var locKey = $"{v.Region}/{v.Location}";
            if (!locations.TryGetValue(locKey, out var loc))
                locations[locKey] = loc = await Dept($"L-{locKey}", v.Location.EndsWith("обл.") ? $"Агровиробництво ({v.Region} обл.)" : v.Location, region);
            var position = new Position(Source, $"P-{v.Code}", v.Title, null);
            db.Positions.Add(position);
            await db.SaveChangesAsync(ct);
            db.StaffingUnits.Add(new StaffingUnit(Source, $"U{++seq}-{v.Code}", loc.Id, position.Id, v.Headcount, null));
            await db.SaveChangesAsync(ct);
        }
        return root.Id;
    }

    private static async Task SeedVacancies(RecruitingDbContext db, OrgDbContext org, VacancyFile file, Guid[] authors, Guid hr, CancellationToken ct)
    {
        var units = await (from u in org.StaffingUnits.AsNoTracking()
                           join p in org.Positions.AsNoTracking() on u.PositionId equals p.Id
                           join d in org.Departments.AsNoTracking() on u.DepartmentId equals d.Id
                           where u.Source == Source
                           select new { u.Id, u.Rate, u.DepartmentId, Department = d.Name, PositionId = p.Id, PositionExt = p.ExtRef, Position = p.Name }).ToListAsync(ct);
        var deptIds = units.Select(u => u.DepartmentId).Distinct().ToList();
        if (await db.Requisitions.AnyAsync(r => deptIds.Contains(r.DepartmentId), ct)) return;
        var opened = new DateTimeOffset(file.PublishedOn.ToDateTime(new TimeOnly(9, 0)), Kyiv.GetUtcOffset(file.PublishedOn.ToDateTime(TimeOnly.MinValue))).ToUniversalTime();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var n = 0;
        foreach (var v in file.Vacancies)
        {
            // Автори заявок розподілені між двома керівниками й рекрутером (кадровик погоджує, тож не автор). Лише для щойно створених заявок: наявні блок пропускає вище.
            var author = authors[n++ % authors.Length];
            var u = units.First(x => x.PositionExt == $"P-{v.Code}");
            var info = new StaffingUnitInfo(u.Id, u.DepartmentId, u.Department, u.Position, null, u.Rate, null, null) { PositionId = u.PositionId };
            var fields = new JsonObject
            {
                ["description"] = $"{v.Location}, {v.Region} обл. · {v.Direction} · {v.Business} · {v.Level}. Вакансія з сайту компанії: {file.Source}",
                ["responsibilities"] = v.Responsibilities,
                ["requirements"] = v.Requirements,
                ["conditions"] = v.Conditions,
                ["vacancyType"] = "permanent",
                ["direction"] = v.Direction,
                ["business"] = v.Business,
                ["level"] = v.Level,
                ["code"] = v.Code
            };
            var r = Requisition.Create(info, v.Headcount, fields.ToJsonString());
            db.Requisitions.Add(r);
            await db.SaveChangesAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"update recruit.requisition set created_by = {author} where id = {r.Id}", ct);
            await db.Entry(r).ReloadAsync(ct);
            r.Submit(author, opened.AddDays(-3));
            await db.SaveChangesAsync(ct);
            var vacancy = r.Approve(hr, opened, "Погоджено (тестовий стенд)");
            db.Vacancies.Add(vacancy);
            await db.SaveChangesAsync(ct);
            db.Publications.Add(new VacancyPublication(vacancy.Id, new Uri(file.Source).Host, file.Source, file.PublishedOn));
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    private static async Task SeedCandidates(RecruitingDbContext db, string? path, Guid recruiter, TimeProvider time, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        var file = JsonSerializer.Deserialize<CandidateFile>(await File.ReadAllTextAsync(path, ct), Json)!;
        const string marker = "Публічне резюме: ";
        // Ідемпотентно за посиланням на резюме: повторний запуск додає лише нові рядки файлу (напр. джерело robota.ua).
        var known = (await db.CandidateProfiles.AsNoTracking().Where(p => p.Summary != null && p.Summary.Contains(marker))
            .Select(p => p.Summary!).ToListAsync(ct)).ToList();
        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Kyiv).DateTime);
        var sources = await db.Sources.AsNoTracking().ToDictionaryAsync(s => s.Code, s => s.Id, ct);
        var received = await db.Stages.AsNoTracking().FirstAsync(s => s.Code == StageCodes.Received, ct);
        var vacancies = await (from v in db.Vacancies
                               join r in db.Requisitions.AsNoTracking() on v.RequisitionId equals r.Id
                               select new { Vacancy = v, r.FieldsJson }).ToListAsync(ct);
        var byCode = vacancies.Select(x => (Code: JsonNode.Parse(x.FieldsJson)?["code"]?.GetValue<string>(), x.Vacancy))
            .Where(x => !string.IsNullOrEmpty(x.Code)).ToDictionary(x => x.Code!, x => x.Vacancy);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var minutes = 0;
        foreach (var (code, rows) in file.Candidates)
        {
            if (!byCode.TryGetValue(code, out var vacancy)) continue;
            foreach (var c in rows)
            {
                if (known.Any(k => k.Contains(c.Url)))
                {
                    await AddConclusion(db, c, vacancy.Id, ct);
                    continue;
                }
                var site = c.Source ?? new Uri(c.Url).Host.Replace("www.", "");
                var id = c.Url.TrimEnd('/').Split('/').Last();
                var name = string.IsNullOrWhiteSpace(c.Name) || c.Name == "Приховано" ? $"Кандидат {site} {id}" : c.Name.Trim();
                var candidate = Candidate.Create(name, c.Email, c.Phones ?? [], c.City, sources.GetValueOrDefault(site, sources["other"]), today);
                db.Candidates.Add(candidate);
                await db.SaveChangesAsync(ct);
                var profile = new CandidateProfile(candidate.Id);
                var summary = string.Join(" ", new[]
                {
                    $"{c.Title}.",
                    c.Age is { } age ? $"Вік: {age}." : null,
                    c.Salary is { Length: > 0 } s ? $"Очікування: {s}." : null,
                    c.Experience is { Length: > 0 } e ? $"Досвід: {e}." : null,
                    c.Education is { Length: > 0 } ed ? $"Освіта: {ed}." : null,
                    $"{marker}{c.Url} (на сайті: {c.Updated ?? "—"}; зібрано 11.12.2026 для тестового стенду)."
                }.Where(x => x is not null));
                profile.Replace(summary, null, [], "[]", "[]", "[]", ProfileSources.Manual, null, null);
                db.CandidateProfiles.Add(profile);
                var application = JobApplication.Start(candidate.Id, vacancy, recruiter);
                db.Applications.Add(application);
                await db.SaveChangesAsync(ct);
                // Резюме «надійшли» сьогодні вранці, усі ще не розглянуті.
                db.Transitions.Add(application.MoveTo(received, null, now.AddMinutes(-(90 + minutes++ * 3)), null, null, false, null,
                    new StageChangeContext(vacancy.Title, vacancy.DepartmentName, null, c.Email is not null)));
                await db.SaveChangesAsync(ct);
                await AddConclusion(db, c, vacancy.Id, ct);
            }
        }
        await transaction.CommitAsync(ct);
    }

    // Прострочена чи невдала задача (агент не працював) ставиться знову при наступному запуску стенду.
    private static bool Missing(AiTaskView? t) => t is null || t.Status is AiTaskStatuses.Expired or AiTaskStatuses.Failed;

    /// <summary>
    /// Перший прохід AI для кожної вакансії стенду: питання до співбесіди (без ПД) і AI shortlist (ПД, лише якщо юридичний замок
    /// відкрито). Задачі виконує агент стенду (deploy/stand/agent). Лише раз: якщо задача такого типу для вакансії вже була, нову не ставимо (крім простроченої чи невдалої — див. Missing).
    /// Питання ставить «Кадровик», shortlist — «Рекрутер» (ліміт активних задач на користувача).
    /// </summary>
    private static async Task EnqueueAi(IServiceProvider sp, Guid recruiter, Guid hr, CancellationToken ct)
    {
        var db = sp.GetRequiredService<RecruitingDbContext>();
        var queue = sp.GetRequiredService<IAiTaskQueue>();
        var results = sp.GetRequiredService<IAiTaskResults>();
        var vacancies = (await (from v in db.Vacancies.AsNoTracking()
                                join r in db.Requisitions.AsNoTracking() on v.RequisitionId equals r.Id
                                where v.Status == VacancyStatus.Open
                                select new { v.Id, v.DepartmentId, r.FieldsJson }).ToListAsync(ct))
            .Where(x => JsonNode.Parse(x.FieldsJson)?["code"] is not null).ToList();
        var stages = await db.Stages.AsNoTracking().Where(s => s.IsActive && !s.IsTerminal).Select(s => s.Code).ToListAsync(ct);
        foreach (var v in vacancies)
        {
            try
            {
                if (Missing(await results.Latest(RecruitingAiTypes.InterviewQuestions, RecruitingAiTypes.SubjectVacancy, v.Id, ct)))
                    await queue.Enqueue(new EnqueueAiTask(RecruitingAiTypes.InterviewQuestions, RecruitingAiTypes.SubjectVacancy, v.Id, v.DepartmentId,
                        new JsonObject { ["vacancyId"] = v.Id }, $"{RecruitingAiTypes.InterviewQuestions}:{RecruitingAiTypes.SubjectVacancy}:{v.Id}", hr), ct);
                if (!Missing(await results.Latest(RecruitingAiTypes.Shortlist, RecruitingAiTypes.SubjectVacancy, v.Id, ct))) continue;
                var ids = await (from a in db.Applications.AsNoTracking()
                                 where a.VacancyId == v.Id && a.Status == ApplicationStatus.Active && stages.Contains(a.StageCode)
                                    && db.CandidateProfiles.Any(p => p.CandidateId == a.CandidateId)
                                 orderby a.StageEnteredAt, a.Id
                                 select a.Id).Take(30).ToArrayAsync(ct);
                if (ids.Length == 0) continue;
                System.Security.Cryptography.RandomNumberGenerator.Shuffle(ids.AsSpan());
                var aliases = new JsonObject();
                for (var i = 0; i < ids.Length; i++) aliases[$"c{i + 1:00}"] = ids[i];
                await queue.Enqueue(new EnqueueAiTask(RecruitingAiTypes.Shortlist, RecruitingAiTypes.SubjectVacancy, v.Id, v.DepartmentId,
                    new JsonObject { ["vacancyId"] = v.Id, ["stages"] = new JsonArray(stages.Select(x => (JsonNode)x!).ToArray()), ["aliases"] = aliases },
                    $"{RecruitingAiTypes.Shortlist}:{v.Id}", recruiter), ct);
            }
            catch (AppException e)
            {
                // Вимкнений тогл, закритий юридичний замок чи ліміт — стенд працює без AI, рекрутер запустить вручну.
                Console.WriteLine($"StandSeed: AI для вакансії {v.Id} не поставлено: {e.Code}");
            }
        }
    }

    private const string ConclusionPrefix = "Висновок AI (попередній, за публічним резюме): ";

    /// <summary>Висновок AI щодо відповідності вакансії — коментар у картці найму; один на найм (додається й до вже засіяних кандидатів).</summary>
    private static async Task AddConclusion(RecruitingDbContext db, CandidateRow c, Guid vacancyId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(c.Conclusion)) return;
        var candidateId = await db.CandidateProfiles.AsNoTracking().Where(p => p.Summary != null && p.Summary.Contains(c.Url))
            .Select(p => (Guid?)p.CandidateId).FirstOrDefaultAsync(ct);
        var applicationId = await db.Applications.AsNoTracking().Where(a => a.CandidateId == candidateId && a.VacancyId == vacancyId)
            .Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
        if (applicationId is not { } id || await db.Comments.AnyAsync(x => x.ApplicationId == id && x.Text.StartsWith(ConclusionPrefix), ct)) return;
        db.Comments.Add(new ApplicationComment(id, ConclusionPrefix + c.Conclusion.Trim()));
        await db.SaveChangesAsync(ct);
    }
}
