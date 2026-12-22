extern alias migrator;
using Hrm.Modules.Access.Domain;
using Hrm.Modules.Access.Infrastructure;
using Hrm.Platform.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Testcontainers.PostgreSql;
using DemoSeed = migrator::Hrm.Migrator.StandDemoSeed;
using StandSeed = migrator::Hrm.Migrator.StandSeed;
using LocalSeeder = migrator::Hrm.Migrator.LocalSeeder;

namespace Hrm.IntegrationTests;

/// <summary>
/// Сід тестового стенду (deploy/stand): лише додає. Окрема БД (не колекція «hrm»): сід засіває відділ, заявки й черги, які не мають бачити інші тести.
/// Вигадані дані; файл вакансій — з репозиторію.
/// </summary>
public abstract class StandSeedTestsBase(bool demo) : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder("postgres:17").Build();
    private IServiceProvider _sp = null!;

    public async ValueTask InitializeAsync()
    {
        await _db.StartAsync();
        var key = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 5)).ToArray());
        var blind = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 55)).ToArray());
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing" });
        builder.Configuration["ConnectionStrings:HrmMigrator"] = _db.GetConnectionString();
        builder.Configuration["Encryption:FieldKey"] = key;
        builder.Configuration["Encryption:BlindIndexKey"] = blind;
        builder.Configuration["Files:Storage"] = "Disk";
        builder.Configuration["Files:Disk:Root"] = Path.Combine(Path.GetTempPath(), $"hrm-stand-seed-{Guid.NewGuid():N}");
        builder.Configuration["Portal:PublicBaseUrl"] = "http://portal.test";
        builder.Configuration["Psychology:Encryption:FieldKey"] = HrmFixture.PsychFieldKey;
        builder.Configuration["Psychology:Encryption:BlindIndexKey"] = HrmFixture.PsychBlindKey;
        if (demo) builder.Configuration["StandSeed:Demo"] = "true";
        builder.UseMigratorConnection();
        builder.Services.AddHrmModules(builder.Configuration);
        _sp = builder.Build().Services;
        await MigrationRunner.Run(_sp);
    }

    /// <summary>Весь LocalSeeder, як мігратор стенду (без зразка оргструктури, з файлом вакансій і прапорцем демо).</summary>
    protected async Task RunLocalSeeder()
    {
        var config = (IConfigurationRoot)_sp.GetRequiredService<IConfiguration>();
        config["StandSeed:Vacancies"] = VacanciesFile();
        config["HrAdmin:Military:Source"] = DemoSeed.Source;
        await LocalSeeder.Run(_sp, CancellationToken.None, importSample: false);
    }

    public async ValueTask DisposeAsync() => await _db.DisposeAsync();

    private static string VacanciesFile()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "deploy", "stand", "seed", "astarta-vacancies.json");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("deploy/stand/seed/astarta-vacancies.json");
    }

    protected async Task<Guid> User(string name)
    {
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AccessDbContext>();
        var user = new AccessUser(Guid.NewGuid().ToString(), name, null);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    protected Guid? Psychologist;
    protected Guid? Employee;
    protected Guid? Cnb;
    protected Guid? PayApprover;
    protected Guid? Lead;

    /// <summary>Склад служби (психолог) і тестовий вхід працівника — як на стенді.</summary>
    protected async Task Staff()
    {
        Psychologist = await User("Психолог Вигаданий");
        Employee = await User("Працівник Вигаданий");
        Cnb = await User("C&B Вигадана");
        PayApprover = await User("Погоджувач Вигаданий");
        Lead = await User("Відповідальний за ветеранів Вигаданий");
        await using var scope = _sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Hrm.Modules.Psychology.Infrastructure.PsychDbContext>();
        db.Staff.Add(new Hrm.Modules.Psychology.Domain.Staff(Psychologist.Value, Hrm.Modules.Psychology.Domain.StaffKinds.Psychologist, "Психолог Вигаданий", null));
        await db.SaveChangesAsync();
    }

    protected async Task<Guid?> Seed(Guid recruiter, Guid managerA, Guid managerB, Guid hr, Guid admin, Guid coordinator)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["StandSeed:Vacancies"] = VacanciesFile() }).Build();
        await using var scope = _sp.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        if (await StandSeed.Run(sp, config, recruiter, managerA, managerB, hr, CancellationToken.None) is not { } root) return null;
        await DemoSeed.Run(sp, root, new DemoSeed.Actors(recruiter, managerA, managerB, hr, Psychologist, coordinator, Lead, admin, Employee, Cnb, PayApprover), CancellationToken.None);
        return root;
    }

    protected async Task<long> Scalar(string sql)
    {
        await using var connection = new NpgsqlConnection(_db.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    /// <summary>Рядки всіх таблиць модулів підбору, розвитку, ветеранів і оргструктури: кількість і хеш повного вмісту кожної (змінити чи прибрати рядок не можна непомітно).</summary>
    protected async Task<Dictionary<string, string>> Snapshot()
    {
        var result = new Dictionary<string, string>();
        await using var connection = new NpgsqlConnection(_db.GetConnectionString());
        await connection.OpenAsync();
        var tables = new List<string>();
        await using (var list = new NpgsqlCommand(
            "select table_schema || '.' || table_name from information_schema.tables where table_type = 'BASE TABLE' and table_schema in ('ai','recruit','develop','veterans','org','portal','comp','onboard','psych','access','hradmin') order by 1", connection))
        await using (var reader = await list.ExecuteReaderAsync())
            while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        foreach (var table in tables)
        {
            await using var command = new NpgsqlCommand($"select count(*) || ':' || coalesce(md5(string_agg(t::text, '|' order by t::text)), '') from {table} t", connection);
            result[table] = (string)(await command.ExecuteScalarAsync())!;
        }
        return result;
    }

    /// <summary>
    /// Демо-AI: на кожну відкриту вакансію демо-відділу — один завершений short list і одні питання (позначені моделлю демо-сіду), без задач у черзі;
    /// у рейтингу сильна, часткова й слабка відповідність, частина активних заявок без оцінки; вакансій поза демо-відділом не стосується.
    /// </summary>
    protected async Task DemoAiResultsSeeded()
    {
        const string demo = "select v.id from recruit.vacancy v join org.department d on d.id = v.department_id where d.ext_ref = 'DEMO' and v.status = 'open'";
        var vacancies = await Scalar($"select count(*) from ({demo}) x");
        vacancies.ShouldBeGreaterThanOrEqualTo(2);
        // Кожна демо-вакансія — кандидати на багатьох етапах (додані «Розподіленко»).
        (await Scalar($"select min(n) from (select count(distinct stage_code) n from recruit.application where vacancy_id in ({demo}) group by vacancy_id) x")).ShouldBeGreaterThanOrEqualTo(5);
        (await Scalar("select count(*) from recruit.candidate where full_name like 'Розподіленко %' and email not like '%@example.test'")).ShouldBe(0);
        (await Scalar($"select count(*) from ai.task where type = 'recruiting.shortlist' and status = 'completed' and model = '{DemoSeed.DemoAiModel}' and subject_id in ({demo})")).ShouldBe(vacancies);
        (await Scalar($"select count(*) from ai.task where type = 'recruiting.interview-questions' and status = 'completed' and model = '{DemoSeed.DemoAiModel}' and subject_id in ({demo})")).ShouldBe(vacancies);
        (await Scalar($"select count(*) from ai.task where model = '{DemoSeed.DemoAiModel}' and subject_id not in ({demo})")).ShouldBe(0);
        (await Scalar($"select count(*) from ai.task where status in ('queued', 'claimed') and subject_id in ({demo})")).ShouldBe(0);
        (await Scalar($"select count(*) from ai.task where model = '{DemoSeed.DemoAiModel}' and agent_run_id = '{DemoSeed.Source}'")).ShouldBe(2 * vacancies);
        foreach (var fit in new[] { "strong", "partial", "weak" })
            (await Scalar($"select count(*) from ai.task t, jsonb_array_elements(t.result::jsonb -> 'ranking') r where t.type = 'recruiting.shortlist' and r ->> 'fit' = '{fit}'")).ShouldBeGreaterThan(0, fit);
        var ranked = await Scalar("select count(*) from ai.task t, jsonb_object_keys(t.input_ref::jsonb -> 'aliases') k where t.type = 'recruiting.shortlist'");
        (await Scalar($"select count(*) from recruit.application where status = 'Active' and vacancy_id in ({demo})")).ShouldBeGreaterThan(ranked);
        // Сильні серед «Розподіленко» прийняті в short list (бал AI у заявці); інші заявки AI-позначки не мають.
        (await Scalar($"select count(*) from recruit.application a join recruit.candidate c on c.id = a.candidate_id where a.shortlist_source = 'ai' and a.ai_score >= 70 and c.full_name like 'Розподіленко %' and a.vacancy_id in ({demo})")).ShouldBeGreaterThan(0);
        (await Scalar("select count(*) from recruit.application a join recruit.candidate c on c.id = a.candidate_id where a.shortlist_source = 'ai' and c.full_name not like 'Розподіленко %'")).ShouldBe(0);
        (await Scalar("select count(*) from recruit.ai_suggestion_decision where decision = 'accepted' and item_kind = 'candidate_rank'")).ShouldBe(await Scalar("select count(*) from recruit.application where shortlist_source = 'ai'"));
        // Нові «Розподіленко» — без побічних дій: жодного повідомлення outbox про їхні заявки чи кандидатів, без справ адаптації й анкет.
        (await Scalar("select count(*) from platform.outbox_message o join recruit.application a on o.payload::text like '%' || a.id::text || '%' join recruit.candidate c on c.id = a.candidate_id where c.full_name like 'Розподіленко %'")).ShouldBe(0);
        (await Scalar("select count(*) from onboard.onboarding_case where newcomer_name like 'Розподіленко %'")).ShouldBe(0);
        (await Scalar("select count(*) from portal.questionnaire q join recruit.candidate c on c.id = q.candidate_id where c.full_name like 'Розподіленко %'")).ShouldBe(0);
        // Питання: по 9 на вакансію й три критерії з назвами українською (ключ службовий).
        (await Scalar($"select count(*) from ai.task where model = '{DemoSeed.DemoAiModel}' and type = 'recruiting.interview-questions' and (jsonb_array_length(result::jsonb -> 'questions') <> 9 or jsonb_array_length(result::jsonb -> 'criteria') <> 3 or result::jsonb -> 'criteria' -> 1 ->> 'name' <> 'Безпека праці')")).ShouldBe(0);
        // Агроном: набір прийнято (джерело ai, рішення accepted по 9 питаннях); механік: лише пропозиція.
        (await Scalar($"select count(*) from recruit.interview_question_set s join recruit.vacancy v on v.id = s.vacancy_id where s.source = 'ai' and s.application_id is null and s.model = '{DemoSeed.DemoAiModel}' and v.title ilike '%агроном%' and v.id in ({demo})")).ShouldBe(1);
        (await Scalar($"select count(*) from recruit.interview_question_set s join recruit.vacancy v on v.id = s.vacancy_id where v.title ilike '%механ%' and v.id in ({demo})")).ShouldBe(0);
        (await Scalar("select count(*) from recruit.ai_suggestion_decision d join recruit.interview_question_set s on s.ai_task_id = d.ai_task_id where d.item_kind = 'question' and d.decision = 'accepted'")).ShouldBe(9);
        // «Найм» не понад кількість місць.
        (await Scalar($"select count(*) from recruit.vacancy v where v.id in ({demo}) and (select count(*) from recruit.application a where a.vacancy_id = v.id and a.status = 'Hired') > v.openings")).ShouldBe(0);
        // Ні вебхука агенту, ні сповіщення автору за демо-задачами.
        (await Scalar($"select count(*) from platform.outbox_message o join ai.task t on o.payload::text like '%' || t.id::text || '%' where t.model = '{DemoSeed.DemoAiModel}'")).ShouldBe(0);
    }

    protected async Task Rerun_and_live_stand_do_not_change_existing_rows()
    {
        var recruiter = await User("Рекрутер Вигаданий");
        var managerA = await User("Керівник А Вигаданий");
        var managerB = await User("Керівник Б Вигаданий");
        var hr = await User("Кадровик Вигаданий");
        var admin = await User("Навчання Вигадане");
        var coordinator = await User("Координатор Вигаданий");
        await Staff();

        (await Seed(recruiter, managerA, managerB, hr, admin, coordinator)).ShouldNotBeNull();

        // Нове авторство, тип вакансії й демо-дані.
        (await Scalar("select count(distinct created_by) from recruit.requisition where fields ? 'code'")).ShouldBe(3);
        (await Scalar("select count(*) from recruit.requisition where fields ->> 'vacancyType' <> 'permanent'")).ShouldBe(0);
        (await Scalar($"select count(*) from recruit.requisition where created_by = '{managerA}' and salary = 42000 and status = 'Approved' and department_name like 'Демо%'")).ShouldBe(1);
        (await Scalar($"select count(*) from recruit.requisition where created_by = '{managerB}' and salary is null and status = 'Approved' and department_name like 'Демо%'")).ShouldBe(1);
        (await Scalar("select count(*) from develop.learning_request where status = 'new'")).ShouldBeGreaterThan(12);
        (await Scalar("select count(*) from develop.idp where status = 'active' and next_review_on <= current_date")).ShouldBeGreaterThan(12);
        (await Scalar($"select count(*) from veterans.veteran_case where coordinator_user_id = '{coordinator}'")).ShouldBeGreaterThan(12);
        // Повний набір: кожен активний етап воронки, офер (скасована версія й чернетка), анкети в усіх статусах, погодження заявок, C&B.
        (await Scalar("select count(*) from recruit.pipeline_stage s where s.is_active and not exists (select 1 from recruit.application a join org.department d on d.id = a.department_id where d.ext_ref = 'DEMO' and a.stage_code = s.code)")).ShouldBe(0);
        (await Scalar("select count(*) from recruit.candidate where email not like '%@example.test' and full_name like 'Етапенко%'")).ShouldBe(0);
        (await Scalar("select count(*) from recruit.offer where status = 'cancelled'")).ShouldBe(1);
        (await Scalar("select count(*) from recruit.offer where status = 'draft'")).ShouldBe(1);
        (await Scalar("select count(distinct status) from portal.questionnaire")).ShouldBe(5);
        (await Scalar("select count(*) from portal.outgoing_email")).ShouldBe(1);
        (await Scalar($"select count(*) from recruit.candidate c join recruit.application a on a.candidate_id = c.id where c.full_name = '{DemoSeed.PortalCandidate}' and a.stage_code = 'security_check'")).ShouldBe(1);
        (await Scalar("select count(*) from recruit.requisition where status in ('Submitted', 'Rejected', 'Draft') and department_name like 'Демо%'")).ShouldBe(3);
        (await Scalar("select count(*) from comp.salary_range where source = 'seed:stand-demo'")).ShouldBe(3);
        (await Scalar("select count(*) from org.employment where source = 'seed:stand-demo' and salary is not null")).ShouldBe(5);
        // Тестовий вхід працівника прив'язано до вигаданої особи; у неї є запит на навчання, ІПР і запис до психолога.
        (await Scalar($@"select count(*) from access.""user"" u join org.person p on p.id = u.employee_id where u.id = '{Employee}' and p.last_name = '{DemoSeed.EmployeePerson}'")).ShouldBe(1);
        (await Scalar("select count(*) from develop.learning_request where hr_request_number = 'ДЕМО2-W01'")).ShouldBe(1);
        (await Scalar("select count(*) from develop.idp where title = 'Демо-ІПР працівника' and status = 'active'")).ShouldBe(1);
        // Річна потреба: завершений розрахунок із рядком і людьми.
        (await Scalar("select count(*) from develop.need_calc where status = 'done'")).ShouldBe(1);
        (await Scalar("select count(*) from develop.need_person")).ShouldBe(8);
        // Звільнення на різних кроках.
        (await Scalar("select count(distinct status) from onboard.exit_case where leaver_name like 'Звільнюк %'")).ShouldBeGreaterThanOrEqualTo(3);
        // Психслужба: слоти на найближчі дні, консультації з нотатками (шифротекст, без відкритого тексту), групові заходи, запис працівника, висновок по кандидату.
        (await Scalar("select count(*) from psych.slot where starts_at > now()")).ShouldBeGreaterThanOrEqualTo(15);
        (await Scalar("select count(*) from psych.consultation where notes_protected is not null and notes_protected not like '%Вигадані%'")).ShouldBe(9);
        (await Scalar("select count(distinct status) from psych.group_event")).ShouldBe(3);
        (await Scalar("select count(*) from psych.booking where status = 'booked'")).ShouldBe(1);
        (await Scalar("select count(*) from psych.assessment where status = 'final'")).ShouldBe(2);
        // Вхідні й черги: запити до HR від manager2, C&B і погоджувача; запит на зміну окладу на погодженні; підказки й наступні дії ветеранів;
        // утриманий прохід автопризначень; задачі новачка в плані працівника; аналітика звільнень і статистика психслужби понад поріг малих груп.
        (await Scalar($"select count(distinct initiator_user_id) from hradmin.hr_request where initiator_user_id in ('{managerB}', '{Cnb}', '{PayApprover}') and status <> 'draft'")).ShouldBe(3);
        (await Scalar("select count(*) from hradmin.hr_request where type_code = 'salary_change' and status <> 'draft'")).ShouldBe(1);
        (await Scalar("select count(*) from veterans.military_suggestion where status = 'open'")).ShouldBe(2);
        (await Scalar($"select count(*) from veterans.support_request where next_action_assignee_user_id = '{Lead}'")).ShouldBe(3);
        (await Scalar("select count(*) from develop.trigger_run where status = 'held'")).ShouldBe(1);
        (await Scalar($"select count(*) from onboard.onboarding_case where newcomer_user_id = '{Employee}'")).ShouldBe(1);
        (await Scalar("select count(*) from onboard.exit_case where status in ('separated', 'closed') and reason_category is not null")).ShouldBeGreaterThanOrEqualTo(5);
        (await Scalar("select count(distinct client_id) from psych.consultation where status = 'final' and enterprise_id is not null")).ShouldBeGreaterThanOrEqualTo(5);
        // Демо-відділ і рядки аналітики — на власному вигаданому підприємстві.
        (await Scalar("select count(*) from org.department d join org.enterprise e on e.id = d.enterprise_id where d.ext_ref in ('DEMO', 'DEMO-STAT') and e.ext_ref = 'E-DEMO'")).ShouldBe(2);
        (await Scalar("select count(*) from onboard.exit_case c join org.department d on d.id = c.department_id where c.leaver_name like 'Відійшлюк %' and d.ext_ref <> 'DEMO-STAT'")).ShouldBe(0);
        // «За причинами»: окремі 5 справ з однією кодованою добровільною причиною, щоб клітинка пройшла поріг малих груп.
        (await Scalar("select count(*) from onboard.exit_case c join org.department d on d.id = c.department_id where c.leaver_name like 'Причинюк %' and d.ext_ref = 'DEMO-STAT' and c.reason_code is not null")).ShouldBe(5);
        (await Scalar("select count(distinct reason_code) from onboard.exit_case where leaver_name like 'Причинюк %'")).ShouldBe(1);
        // Наявна справа «Новачок Вигаданий» не отримує демо-задач.
        (await Scalar("select count(*) from onboard.case_task t join onboard.onboarding_case c on c.id = t.case_id where c.newcomer_name = 'Новачок Вигаданий' and t.title like '%(демо)'")).ShouldBe(0);
        (await Scalar("select count(*) from psych.consultation c where c.enterprise_id is not null and c.enterprise_id <> (select id from org.enterprise where ext_ref = 'E-DEMO')")).ShouldBe(0);
        (await Scalar("select count(*) from develop.need_calc where course_id is null")).ShouldBe(0);
        (await Scalar("select count(*) from psych.slot where starts_at::date = (now() at time zone 'Europe/Kyiv')::date")).ShouldBeGreaterThanOrEqualTo(1);        (await Scalar("select count(*) from psych.slot where starts_at::date = (now() at time zone 'Europe/Kyiv')::date")).ShouldBeGreaterThanOrEqualTo(1);
        await DemoAiResultsSeeded();

        // Повторний запуск на тій самій базі нічого не змінює.
        var before = await Snapshot();
        await Seed(recruiter, managerA, managerB, hr, admin, coordinator);
        (await Snapshot()).ShouldBe(before);

        // «Жива база» зі старим розкладом (усі заявки від одного керівника, тип «new»): сід такі рядки не чіпає.
        await Scalar($"with u as (update recruit.requisition set created_by = '{managerA}', fields = fields || '{{\"vacancyType\":\"new\"}}'::jsonb where fields ? 'code' returning 1) select count(*) from u");
        var live = await Snapshot();
        await Seed(recruiter, managerA, managerB, hr, admin, coordinator);
        (await Snapshot()).ShouldBe(live);

        // Стенд, де частини нового набору ще немає (старий демо-сід): охорона — на блок, тож відсутній блок добудовується, решта не змінюється.
        await Scalar("with d as (delete from recruit.offer returning 1) select count(*) from d");
        var withoutOffers = await Snapshot();
        await Seed(recruiter, managerA, managerB, hr, admin, coordinator);
        var rebuilt = await Snapshot();
        (await Scalar("select count(*) from recruit.offer")).ShouldBe(2);
        foreach (var (table, value) in withoutOffers.Where(t => t.Key != "recruit.offer")) rebuilt[table].ShouldBe(value, table);

        // Стенд після #126: демо-питання вже є, але без критеріїв. Сід не править ці рядки, а додає по одній новій завершеній демо-задачі з критеріями
        // (не в черзі, без подій); набір питань вакансії не змінюється.
        await Scalar($"with u as (update ai.task set result = result::jsonb || '{{\"criteria\":[]}}'::jsonb where model = '{DemoSeed.DemoAiModel}' and type = 'recruiting.interview-questions' returning 1) select count(*) from u");
        var oldTasks = await Scalar($"select count(*) from ai.task where model = '{DemoSeed.DemoAiModel}' and type = 'recruiting.interview-questions'");
        var setsBefore = await Scalar("select count(*) from recruit.interview_question_set");
        var outboxBefore = await Scalar("select count(*) from platform.outbox_message");
        await Seed(recruiter, managerA, managerB, hr, admin, coordinator);
        (await Scalar($"select count(*) from ai.task where model = '{DemoSeed.DemoAiModel}' and type = 'recruiting.interview-questions'")).ShouldBe(oldTasks * 2);
        (await Scalar($"select count(*) from ai.task where model = '{DemoSeed.DemoAiModel}' and type = 'recruiting.interview-questions' and jsonb_array_length(result::jsonb -> 'criteria') = 0")).ShouldBe(oldTasks);
        (await Scalar("select count(*) from ai.task where status in ('queued', 'claimed')")).ShouldBe(0);
        (await Scalar("select count(*) from recruit.interview_question_set")).ShouldBe(setsBefore);
        (await Scalar("select count(*) from platform.outbox_message")).ShouldBe(outboxBefore);
        // Повторний запуск більше нічого не додає.
        await Seed(recruiter, managerA, managerB, hr, admin, coordinator);
        (await Scalar($"select count(*) from ai.task where model = '{DemoSeed.DemoAiModel}' and type = 'recruiting.interview-questions'")).ShouldBe(oldTasks * 2);
    }
}

/// <summary>Демо-набір увімкнено (<c>StandSeed:Demo</c>): нові дані з'являються, повторний запуск і «жива база» наявного не змінюють.</summary>
public sealed class StandSeedDemoOnTests() : StandSeedTestsBase(true)
{
    [Fact]
    public Task Demo_adds_data_and_rerun_changes_nothing() => Rerun_and_live_stand_do_not_change_existing_rows();
}

/// <summary>
/// Той самий шлях, що й на стенді: увесь LocalSeeder (SeedStand → StandDemoSeed → блоки Local на демо-відділі, у т. ч. SeedOnboarding) на свіжій базі
/// з прапорцем демо, потім повторний запуск. Ловить конфлікти унікальних індексів між блоками (як шаблон адаптації відділу).
/// </summary>
public sealed class StandSeedLocalSeederTests() : StandSeedTestsBase(true)
{
    [Fact]
    public async Task Full_local_seeder_with_demo_runs_on_fresh_db_and_reruns()
    {
        await RunLocalSeeder();
        (await Scalar("select count(*) from org.department where ext_ref = 'DEMO'")).ShouldBe(1);
        (await Scalar("select count(*) from onboard.checklist_template t join org.department d on d.id = t.department_id where d.ext_ref = 'DEMO' and t.active and t.process = 'onboarding' and t.position_id is null")).ShouldBe(1);
        // Оцінка 360: одна тестова модель, завершена сесія з відкритим результатом входу employee (шифротекст) і сесія, що триває.
        (await Scalar("select count(*) from develop.competency_model where is_sample and status = 'active'")).ShouldBe(1);
        (await Scalar("select count(distinct status) from develop.assessment_session")).ShouldBe(2);
        (await Scalar(@"select count(*) from develop.assessment_subject x join access.""user"" u on u.employee_id = x.person_id where x.released_at is not null and x.overall is not null")).ShouldBe(1);
        (await Scalar("select count(*) from develop.assessment_answer where payload not like '%Вигаданий%'")).ShouldBe(9);
        (await Scalar("select count(*) from onboard.onboarding_case where newcomer_name in ('Іваненко Тест Вигаданий', 'Новачок Вигаданий', 'Працівенко Тест')")).ShouldBe(3);
        (await Scalar("select count(*) from recruit.candidate where full_name like 'Етапенко %'")).ShouldBeGreaterThan(5);
        await DemoAiResultsSeeded();
        var aiTasks = await Scalar("select count(*) from ai.task");
        await RunLocalSeeder();
        (await Scalar("select count(*) from ai.task")).ShouldBe(aiTasks);
        (await Scalar("select count(*) from onboard.onboarding_case where newcomer_name in ('Іваненко Тест Вигаданий', 'Новачок Вигаданий', 'Працівенко Тест')")).ShouldBe(3);
    }
}

/// <summary>Вхід employee уже прив'язано до іншої особи: сід прив'язки не змінює, плану адаптації й запису до психолога для нього не створює.</summary>
public sealed class StandSeedDemoLinkedEmployeeTests() : StandSeedTestsBase(true)
{
    [Fact]
    public async Task Employee_linked_elsewhere_gets_no_plan_or_booking()
    {
        var recruiter = await User("Рекрутер Вигаданий");
        var managerA = await User("Керівник А Вигаданий");
        var managerB = await User("Керівник Б Вигаданий");
        var hr = await User("Кадровик Вигаданий");
        var admin = await User("Навчання Вигадане");
        var coordinator = await User("Координатор Вигаданий");
        await Staff();
        var other = Guid.NewGuid();
        await Scalar($@"with u as (update access.""user"" set employee_id = '{other}' where id = '{Employee}' returning 1) select count(*) from u");

        (await Seed(recruiter, managerA, managerB, hr, admin, coordinator)).ShouldNotBeNull();

        (await Scalar($@"select count(*) from access.""user"" where id = '{Employee}' and employee_id = '{other}'")).ShouldBe(1);
        (await Scalar($"select count(*) from onboard.onboarding_case where newcomer_user_id = '{Employee}'")).ShouldBe(0);
        (await Scalar("select count(*) from psych.booking")).ShouldBe(0);
    }
}

/// <summary>Прапорець вимкнено (типово, у тому числі живий стенд): жодних демо-даних, повторний запуск наявного не змінює.</summary>
public sealed class StandSeedDemoOffTests() : StandSeedTestsBase(false)
{
    [Fact]
    public async Task Without_flag_no_demo_data_and_rerun_changes_nothing()
    {
        var recruiter = await User("Рекрутер Вигаданий");
        var managerA = await User("Керівник А Вигаданий");
        var managerB = await User("Керівник Б Вигаданий");
        var hr = await User("Кадровик Вигаданий");
        var admin = await User("Навчання Вигадане");
        var coordinator = await User("Координатор Вигаданий");

        (await Seed(recruiter, managerA, managerB, hr, admin, coordinator)).ShouldNotBeNull();

        (await Scalar("select count(*) from org.department where ext_ref = 'DEMO'")).ShouldBe(0);
        (await Scalar("select count(*) from develop.learning_request")).ShouldBe(0);
        (await Scalar("select count(*) from develop.idp")).ShouldBe(0);
        (await Scalar("select count(*) from veterans.veteran_case")).ShouldBe(0);
        (await Scalar("select count(*) from org.person where source = 'seed:stand-demo'")).ShouldBe(0);
        // Виправлення сиду стенду (нова заявка): тип permanent, автор не лише один.
        (await Scalar("select count(*) from recruit.requisition where fields ->> 'vacancyType' <> 'permanent'")).ShouldBe(0);

        var before = await Snapshot();
        await Seed(recruiter, managerA, managerB, hr, admin, coordinator);
        (await Snapshot()).ShouldBe(before);
    }
}
