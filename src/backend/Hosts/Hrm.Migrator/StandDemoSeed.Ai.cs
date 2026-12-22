using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.AiTasks.Domain;
using Hrm.Modules.AiTasks.Infrastructure;
using Hrm.Modules.Recruiting.Application.Ai;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Migrator;

/// <summary>
/// Демо-результати AI для вакансій демо-відділу: один завершений AI short list на вакансію (бали на дошці, висновок у картці кандидата, вкладка
/// «AI short list») і завершені питання до інтерв'ю за вакансією. Пишуться ті самі рядки, що й звичайний шлях результату агента (<c>ai.task</c>
/// у стані completed через доменні <see cref="AiTask.Enqueue"/> → <see cref="AiTask.Claim"/> → <see cref="AiTask.Complete"/> в одному збереженні),
/// тож задача ніколи не буває в черзі й справжній агент її не захопить. Події (вебхук агенту, сповіщення автору) не публікуються.
/// Позначка демо: модель <see cref="DemoAiModel"/> і id запуску <see cref="Source"/>. Лише додає: вакансія, для якої задача цього типу вже є
/// (справжня чи демо), пропускається; кандидатів і заявки не змінює.
/// </summary>
internal static partial class StandDemoSeed
{
    /// <summary>«Модель» демо-результатів: видно в UI й БД, що це не справжня відповідь агента.</summary>
    public const string DemoAiModel = "stand-demo-seed";

    /// <summary>Фіктивний агент, що «захопив» демо-задачу (зовнішнього ключа немає; справжні агенти мають інші id).</summary>
    private static readonly Guid DemoAiClient = new("5eed0a10-de70-4a10-8a10-5eed0a10de70");

    private static async Task SeedAi(IServiceProvider sp, Guid department, Actors who, TimeProvider time, CancellationToken ct)
    {
        var recruiting = sp.GetRequiredService<RecruitingDbContext>();
        var ai = sp.GetRequiredService<AiDbContext>();
        var vacancies = await Vacancies(recruiting, department, who, ct);
        await SeedSpread(recruiting, vacancies, who, time, ct);
        foreach (var v in vacancies)
        {
            await SeedShortlist(recruiting, ai, v.Vacancy, who.Recruiter, time, ct);
            await SeedQuestions(ai, v.Vacancy, who.Recruiter, time, ct);
            await AcceptQuestions(recruiting, ai, v.Vacancy, ct);
        }
    }

    private const string SpreadPrefix = "Розподіленко";

    /// <summary>
    /// Найбільше кандидатів «Розподіленко»: телефони <c>+380000000NN</c> мають дві цифри, блок бере 60–98 (до 60 — інші демо-блоки),
    /// тож 39 номерів без перетину й без тризначного NN.
    /// </summary>
    private const int MaxSpread = 39;

    /// <summary>
    /// По новому вигаданому кандидату на кожному активному етапі воронки на кожній демо-вакансії (щоб на кожній було кілька кандидатів на різних етапах).
    /// Лише додає нових кандидатів; наявних не переміщує. Охорона — кандидати з прізвищем <see cref="SpreadPrefix"/>.
    /// </summary>
    private static async Task SeedSpread(RecruitingDbContext db, List<DemoVacancy> vacancies, Actors who, TimeProvider time, CancellationToken ct)
    {
        if (vacancies.Count == 0 || await db.Candidates.AnyAsync(c => c.FullName.StartsWith(SpreadPrefix + " "), ct)) return;
        var stages = await db.Stages.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.SortOrder).ToListAsync(ct);
        var now = time.GetUtcNow();
        var n = 0;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        for (var vi = 0; vi < vacancies.Count; vi++)
        {
            var v = vacancies[vi];
            for (var i = 0; i < stages.Count && n < MaxSpread; i++, n++)
            {
                var stage = stages[i];
                // «Найм» — лише якщо є вільне місце (найнятих заявок і лічильник вакансії менше за кількість місць): інакше «Найнято 2 з 1».
                if (stage.Code == RecruitingStages.Hired
                    && Math.Max(v.Vacancy.HiredCount, await db.Applications.CountAsync(a => a.VacancyId == v.Vacancy.Id && a.Status == ApplicationStatus.Hired, ct)) >= v.Vacancy.Openings)
                    continue;
                var name = $"{SpreadPrefix} {FirstNames[(i + vi * 5) % FirstNames.Length]} Вигаданий-{n + 1:00}";
                var application = await AddCandidate(db, v, name, $"rozpodil{n + 1:00}@example.test", 60 + n, who.Recruiter, now.AddDays(-(stages.Count - i) - 3), ct, quiet: true);
                if (stage.Code == "received") continue;
                var reason = stage.Code == RecruitingStages.Rejected ? "Вигадана причина відмови (демо стенду)" : null;
                db.Transitions.Add(application.MoveTo(stage, "received", now.AddDays(-(stages.Count - i) - 1), who.Recruiter, "Демо стенду", false, reason, Context(v, true)));
                // Без ApplicationStageChanged: інакше outbox розішле сповіщення керівникам, створить справу адаптації на «Найм» (із задачами
                // справжнім тестувальникам) і надішле анкету на «Перевірка СБ».
                application.ClearEvents();
                await db.SaveChangesAsync(ct);
            }
        }
        await transaction.CommitAsync(ct);
    }

    private static async Task SeedShortlist(RecruitingDbContext recruiting, AiDbContext ai, Vacancy vacancy, Guid recruiter, TimeProvider time, CancellationToken ct)
    {
        if (await ai.Tasks.AnyAsync(t => t.Type == RecruitingAiTypes.Shortlist && t.SubjectType == RecruitingAiTypes.SubjectVacancy && t.SubjectId == vacancy.Id, ct)) return;
        var applications = await (from a in recruiting.Applications.AsNoTracking()
                                  join c in recruiting.Candidates.AsNoTracking() on a.CandidateId equals c.Id
                                  where a.VacancyId == vacancy.Id && a.Status == ApplicationStatus.Active
                                  orderby c.FullName, a.Id
                                  select new { a.Id, a.StageCode, c.FullName }).ToListAsync(ct);
        if (applications.Count == 0) return;

        var mechanic = vacancy.Title.Contains("механ", StringComparison.OrdinalIgnoreCase);
        var aliases = new JsonObject();
        var ranking = new List<RankItem>();
        for (var i = 0; i < applications.Count; i++)
        {
            // Без оцінки (не потрапили в рейтинг; картка показує «AI ще не оцінював»): щойно отримані резюме й кожен четвертий з решти.
            if (applications[i].StageCode == "received" || i % 4 == 3) continue;
            var alias = $"c{aliases.Count + 1:00}";
            aliases[alias] = applications[i].Id;
            ranking.Add(Rank(alias, (i + aliases.Count) % 3, i, mechanic));
        }
        var result = new ShortlistResult
        {
            Criteria = mechanic
                ? ["Досвід ремонту сільгосптехніки", "Діагностика гідравліки й дизельних двигунів", "Охорона праці", "Готовність до сезонного графіка"]
                : ["Досвід у рослинництві", "Знання технологій вирощування польових культур", "Робота з агрохімією", "Ведення польової документації"],
            Ranking = ranking
        };
        var input = new JsonObject
        {
            ["vacancyId"] = vacancy.Id,
            ["stages"] = new JsonArray(),
            ["aliases"] = aliases
        };
        var taskId = await AddCompleted(ai, RecruitingAiTypes.Shortlist, vacancy, recruiter, input, result, time, ct);

        // Як рішення рекрутера «До short list» (DecideShortlistHandler): лише сильні серед щойно доданих «Розподіленко» — бал AI потрапляє в заявку
        // (головна рекрутера). Наявних заявок не чіпаємо.
        var strong = ranking.Where(r => r.Fit == FitLevels.Strong)
            .Select(r => (Id: (Guid)aliases[r.Alias]!.GetValue<Guid>(), r.Score))
            .Where(r => applications.Any(a => a.Id == r.Id && a.FullName.StartsWith(SpreadPrefix + " ")))
            .ToDictionary(r => r.Id, r => r.Score);
        if (strong.Count == 0) return;
        var now = time.GetUtcNow();
        var ids = strong.Keys.ToList();
        foreach (var application in (await recruiting.Applications.Where(a => ids.Contains(a.Id)).ToListAsync(ct)).Where(a => !a.IsShortlisted))
        {
            application.Shortlist(now, recruiter, ShortlistSources.Ai, strong[application.Id], taskId);
            recruiting.AiDecisions.Add(new AiSuggestionDecision(taskId, SuggestionKinds.CandidateRank, application.Id.ToString(), SuggestionDecisions.Accepted));
        }
        await recruiting.SaveChangesAsync(ct);
    }

    private static RankItem Rank(string alias, int level, int i, bool mechanic) => level switch
    {
        0 => new RankItem
        {
            Alias = alias, Score = 84 + i % 7, Fit = FitLevels.Strong,
            Strengths = mechanic
                ? ["Понад 5 років ремонту тракторів і комбайнів (вигадано)", "Самостійна діагностика гідравліки"]
                : ["6 років агрономом у господарстві на 3 000 га (вигадано)", "Досвід планування сівозмін"],
            Gaps = ["Немає досвіду з обраною в компанії системою обліку"],
            Explanation = mechanic
                ? "Демо-висновок (вигадано): досвід і навички майже повністю збігаються з вимогами вакансії; варто уточнити готовність до роботи в сезон."
                : "Демо-висновок (вигадано): сильний практичний досвід у польових культурах і агрохімії; варто уточнити роботу з цифровими картами полів."
        },
        1 => new RankItem
        {
            Alias = alias, Score = 55 + i % 9, Fit = FitLevels.Partial,
            Strengths = mechanic ? ["Досвід слюсаря на виробництві (вигадано)"] : ["Профільна освіта агронома (вигадано)"],
            Gaps = mechanic
                ? ["Мало досвіду саме з сільгосптехнікою", "Немає посвідчення тракториста"]
                : ["Лише 1 рік практики", "Не працював з агрохімією самостійно"],
            Explanation = "Демо-висновок (вигадано): часткова відповідність — база є, але бракує профільного досвіду; можна запросити на інтерв'ю й перевірити прогалини."
        },
        _ => new RankItem
        {
            Alias = alias, Score = 22 + i % 12, Fit = FitLevels.Weak,
            Strengths = ["Готовність навчатися (вигадано)"],
            Gaps = mechanic
                ? ["Немає досвіду ремонту техніки", "Немає технічної освіти"]
                : ["Немає агрономічної освіти", "Немає досвіду в рослинництві"],
            Explanation = "Демо-висновок (вигадано): слабка відповідність вимогам вакансії; рішення за рекрутером — AI лише пропонує."
        }
    };

    private static async Task SeedQuestions(AiDbContext ai, Vacancy vacancy, Guid recruiter, TimeProvider time, CancellationToken ct)
    {
        var existing = await ai.Tasks.AsNoTracking()
            .Where(t => t.Type == RecruitingAiTypes.InterviewQuestions && t.SubjectType == RecruitingAiTypes.SubjectVacancy && t.SubjectId == vacancy.Id)
            .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).ToListAsync(ct);
        // Є задача: нічого не змінюємо, окрім одного випадку — найновіша результат демо (#126) без критеріїв, і критеріїв у демо-задачах ще немає:
        // тоді додаємо НОВУ завершену демо-задачу з критеріями (наявні рядки не правимо; нова не в черзі й без подій, див. AddCompleted).
        if (existing.Count > 0 && !NeedsCriteriaBackfill(existing)) return;
        var mechanic = vacancy.Title.Contains("механ", StringComparison.OrdinalIgnoreCase);
        List<QuestionItem> questions = mechanic
            ?
            [
                Q("Діагностика", "Розкажіть, як ви шукали причину несправності гідравліки трактора востаннє.", QuestionTypes.Technical, "Послідовність перевірок, знання вузлів."),
                Q("Ремонт двигунів", "Які роботи з дизельними двигунами ви виконували самостійно?", QuestionTypes.Technical, "Конкретні моделі й обсяг робіт."),
                Q("Охорона праці", "Що ви робите перед початком ремонту техніки в полі?", QuestionTypes.Situational, "Знеструмлення, фіксація, засоби захисту."),
                Q("Сезонне навантаження", "Як ви організовували роботу, коли під час жнив одночасно ламалися дві машини?", QuestionTypes.Behavioral, "Пріоритети, комунікація з бригадиром."),
                Q("Взаємодія", "Опишіть випадок, коли механізатор не погоджувався з вашим діагнозом.", QuestionTypes.Behavioral, "Аргументація, спокій, результат."),
                Q("Облік", "Як ви ведете облік запчастин і виконаних ремонтів?", QuestionTypes.Situational, "Акуратність, знання журналів чи програм."),
                Q("Електрика техніки", "Як ви перевіряєте електропроводку комбайна, якщо не запускається стартер?", QuestionTypes.Technical, "Порядок вимірювань, робота з мультиметром."),
                Q("Профілактика", "Який план техобслуговування ви склали б для парку тракторів перед посівною?", QuestionTypes.Situational, "Періодичність, перелік робіт, запас запчастин."),
                Q("Навчання", "Чого нового з сучасної техніки ви навчилися за останній рік і як?", QuestionTypes.Behavioral, "Самостійність у навчанні, приклади застосування.")
            ]
            :
            [
                Q("Технологія вирощування", "Як ви складаєте технологічну карту для озимої пшениці?", QuestionTypes.Technical, "Етапи, норми, строки."),
                Q("Агрохімія", "Як ви обираєте норму внесення добрив для конкретного поля?", QuestionTypes.Technical, "Аналізи ґрунту, попередник, бюджет."),
                Q("Захист рослин", "Що робитимете, якщо після обприскування виявили опік посівів?", QuestionTypes.Situational, "Аналіз причини, документування, комунікація."),
                Q("Планування", "Розкажіть про сезон, коли погода зірвала план сівби.", QuestionTypes.Behavioral, "Гнучкість, перепланування, результат."),
                Q("Команда", "Як ви ставите задачі механізаторам і контролюєте якість робіт?", QuestionTypes.Behavioral, "Чіткість, контроль, зворотний зв'язок."),
                Q("Документація", "Які польові документи ви ведете і як часто?", QuestionTypes.Situational, "Регулярність, знання форм обліку."),
                Q("Ґрунти", "Як ви оцінюєте стан ґрунту перед сівбою і що робите, якщо він перезволожений?", QuestionTypes.Technical, "Ознаки готовності ґрунту, альтернативні рішення."),
                Q("Бюджет", "Як ви скоротили б витрати на захист рослин без втрати врожайності?", QuestionTypes.Situational, "Розрахунки, пороги шкодочинності, пріоритети."),
                Q("Безпека", "Розкажіть, як ви організовуєте безпечну роботу з пестицидами на складі й у полі.", QuestionTypes.Behavioral, "Засоби захисту, зберігання, інструктаж.")
            ];
        var result = new InterviewQuestionsResult
        {
            // Ключ — службовий (латиниця), інтерфейс показує назву.
            Questions = questions,
            Criteria =
            [
                new CriterionItem { Key = "professional", Name = "Професійні знання", Description = "Глибина знань за профілем вакансії (демо)." },
                new CriterionItem { Key = "safety", Name = "Безпека праці", Description = "Дотримання правил безпеки й відповідальність за результат (демо)." },
                new CriterionItem { Key = "teamwork", Name = "Командна робота", Description = "Комунікація з колегами й керівником (демо)." }
            ]
        };
        await AddCompleted(ai, RecruitingAiTypes.InterviewQuestions, vacancy, recruiter, new JsonObject { ["vacancyId"] = vacancy.Id }, result, time, ct);
    }

    private static bool NeedsCriteriaBackfill(List<AiTask> newestFirst)
    {
        static int Criteria(AiTask t) => t.Result is { } json ? JsonSerializer.Deserialize<InterviewQuestionsResult>(json, WebJson)?.Criteria.Count ?? 0 : 0;
        return newestFirst[0] is { Status: AiTaskStatuses.Completed, Model: DemoAiModel }
            && newestFirst.Where(t => t.Model == DemoAiModel && t.Status == AiTaskStatuses.Completed).All(t => Criteria(t) == 0);
    }

    /// <summary>
    /// На вакансії агронома демо-питання прийнято в набір вакансії, як рекрутер кнопкою «Прийняти» на всіх пунктах (PutInterviewQuestionsHandler:
    /// набір із джерелом ai, задачею й моделлю, рішення accepted по q1…qN). На вакансії механіка питання лишаються пропозицією.
    /// Охорона — набір питань вакансії вже є (будь-який) або демо-задачі немає.
    /// </summary>
    private static async Task AcceptQuestions(RecruitingDbContext recruiting, AiDbContext ai, Vacancy vacancy, CancellationToken ct)
    {
        if (vacancy.Title.Contains("механ", StringComparison.OrdinalIgnoreCase)) return;
        if (await recruiting.QuestionSets.AnyAsync(q => q.VacancyId == vacancy.Id && q.ApplicationId == null, ct)) return;
        var task = await ai.Tasks.AsNoTracking()
            .Where(t => t.Type == RecruitingAiTypes.InterviewQuestions && t.SubjectType == RecruitingAiTypes.SubjectVacancy && t.SubjectId == vacancy.Id)
            .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).FirstOrDefaultAsync(ct);
        if (task is not { Status: AiTaskStatuses.Completed, Model: DemoAiModel, Result: { } json }) return;
        var result = JsonSerializer.Deserialize<InterviewQuestionsResult>(json, WebJson)!;
        var set = new InterviewQuestionSet(vacancy.Id, null);
        set.Replace(JsonSerializer.Serialize(result.Questions, WebJson), JsonSerializer.Serialize(result.Criteria, WebJson), QuestionSetSources.Ai, task.Id, task.Model);
        recruiting.QuestionSets.Add(set);
        for (var i = 0; i < result.Questions.Count; i++)
            recruiting.AiDecisions.Add(new AiSuggestionDecision(task.Id, SuggestionKinds.Question, $"q{i + 1}", SuggestionDecisions.Accepted));
        foreach (var c in result.Criteria)
            recruiting.AiDecisions.Add(new AiSuggestionDecision(task.Id, SuggestionKinds.Criterion, c.Key, SuggestionDecisions.Accepted));
        await recruiting.SaveChangesAsync(ct);
    }

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static QuestionItem Q(string competency, string question, string type, string listenFor) =>
        new() { Competency = competency, Question = question, Type = type, ListenFor = listenFor };

    /// <summary>
    /// Завершена задача тими самими доменними кроками, що й звичайний шлях агента (постановка → захоплення → результат), одним збереженням:
    /// у черзі вона не буває. Результат серіалізується так само (<see cref="AiResultJson.Strict"/>, той самий SHA-256).
    /// </summary>
    private static async Task<Guid> AddCompleted<T>(AiDbContext ai, string type, Vacancy vacancy, Guid recruiter, JsonObject input, T result, TimeProvider time,
        CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var task = AiTask.Enqueue(type, 1, RecruitingAiTypes.SubjectVacancy, vacancy.Id, vacancy.DepartmentId, recruiter, input.ToJsonString(),
            $"{type}:{RecruitingAiTypes.SubjectVacancy}:{vacancy.Id}:{Source}", 1, now, TimeSpan.FromHours(1));
        task.Claim(now, TimeSpan.FromMinutes(5), DemoAiClient);
        var json = JsonSerializer.Serialize(result, typeof(T), AiResultJson.Strict);
        task.Complete(json, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json))), DemoAiModel, Source, now);
        // Без вебхука агенту й сповіщення автору: це демо-дані, а не завершена справжня задача.
        task.ClearEvents();
        ai.Tasks.Add(task);
        await ai.SaveChangesAsync(ct);
        return task.Id;
    }
}
