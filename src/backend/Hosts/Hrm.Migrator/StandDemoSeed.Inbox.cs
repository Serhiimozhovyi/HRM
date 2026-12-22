using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Modules.Processes.Contracts;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Modules.Veterans.Domain;
using Hrm.Modules.Veterans.Infrastructure;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Migrator;

/// <summary>
/// Демо-набір для «Вхідних» і робочих черг ролей: запити до HR від логінів <c>manager2</c>, <c>cnb</c>, <c>payapprover</c>; запити на зміну окладу на
/// погодженні (демо-відділ — для C&amp;B і кадровика, Полтавський кластер — для погоджувача окладів); підказки й наступні дії ветеранського напряму;
/// утриманий прохід автопризначень; задачі новачка й план адаптації працівника; звільнення й консультації в обсязі, достатньому для аналітики
/// (поріг малих груп не змінюється). Кожен блок — своя охорона й транзакція; лише додає.
/// </summary>
internal static partial class StandDemoSeed
{
    private const string ExitAnalyticsPrefix = "Відійшлюк";
    private const string ExitReasonPrefix = "Причинюк";
    private const string EmployeeTemplate = "Демо-спеціаліст (вигаданий шаблон)";

    private static async Task<HrRequest> StartRequest(IServiceProvider sp, HrAdminDbContext db, RequestType type, HrRequest r, Guid initiator, string departmentName,
        TimeProvider time, CancellationToken ct)
    {
        var today = Today(time);
        var now = time.GetUtcNow();
        r.Submit(now, today.AddDays(type.SlaDays), null);
        await db.SaveChangesAsync(ct);
        var started = await sp.GetRequiredService<IProcessEngine>().Start(new ProcessStart(
            HrAdminProcess.KeyOf(type.Code), HrAdminProcess.SourceModule, r.Id, r.DepartmentId, type.DecidePermission, initiator, $"Погодити запит: {type.Name}",
            $"{HrRequestNumber.Format(r.Number)}: {departmentName}", $"/hr-requests/{r.Id}", r.DueOn,
            new Dictionary<string, string> { ["request_id"] = r.Id.ToString(), ["type"] = type.Code }), ct);
        r.ProcessStarted(started.RunId, started.Engine, type.Code, type.DecidePermission);
        await db.SaveChangesAsync(ct);
        return r;
    }

    /// <summary>Питання до HR від кожного вказаного логіна (вкладка «Мої»), на погодженні. Охорона — запит цього ініціатора в демо-відділі.</summary>
    private static async Task SeedOwnRequests(IServiceProvider sp, Department department, IEnumerable<Guid?> initiators, TimeProvider time, CancellationToken ct)
    {
        var db = sp.GetRequiredService<HrAdminDbContext>();
        var type = await db.Types.AsNoTracking().FirstOrDefaultAsync(t => t.Code == HrRequestTypes.HrQuestion, ct);
        if (type is null) return;
        var protector = sp.GetRequiredService<IFieldProtector>();
        foreach (var initiator in initiators.OfType<Guid>().Distinct())
        {
            if (await db.Requests.AnyAsync(r => r.InitiatorUserId == initiator && r.DepartmentId == department.Id, ct)) continue;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var r = HrRequest.NewDraft(type, initiator, department.Id, department.Name);
            var json = RequestForms.Canonical(new HrQuestionForm("documents", "Вигадане питання: де знайти шаблон службової записки? (демо)"));
            r.SetContent(protector.Protect(json, $"hradmin.hr_request:{r.Id}:payload"), department.Id, department.Name, null, null, "", "", null);
            db.Requests.Add(r);
            await db.SaveChangesAsync(ct);
            await StartRequest(sp, db, type, r, initiator, department.Name, time, ct);
            await transaction.CommitAsync(ct);
        }
    }

    /// <summary>
    /// Запит на зміну окладу на погодженні для першого працівника підрозділу (ініціатор — керівник А). Рішення бачать власники
    /// <c>hradmin.request.decide-pay</c> в області підрозділу: у демо-відділі — C&amp;B і кадровик, у Полтавському кластері — погоджувач окладів.
    /// Охорона — запит на зміну окладу в цьому підрозділі.
    /// </summary>
    private static async Task SeedPayRequest(IServiceProvider sp, string orgSource, Guid initiator, TimeProvider time, CancellationToken ct)
    {
        var org = sp.GetRequiredService<OrgDbContext>();
        var subject = await (from e in org.Employments.AsNoTracking()
                             join u in org.StaffingUnits.AsNoTracking() on e.StaffingUnitId equals u.Id
                             join d in org.Departments.AsNoTracking() on u.DepartmentId equals d.Id
                             join p in org.Positions.AsNoTracking() on u.PositionId equals p.Id
                             join person in org.People.AsNoTracking() on e.PersonId equals person.Id
                             where e.Source == orgSource && e.EndDate == null
                             orderby e.ExtRef
                             select new { e.Id, e.PersonId, DepartmentId = d.Id, DepartmentName = d.Name, Position = p.Name, person.LastName, person.FirstName })
            .FirstOrDefaultAsync(ct);
        if (subject is null) return;
        var db = sp.GetRequiredService<HrAdminDbContext>();
        if (await db.Requests.AnyAsync(r => r.TypeCode == HrRequestTypes.SalaryChange && r.DepartmentId == subject.DepartmentId && r.InitiatorUserId == initiator, ct)) return;
        var type = await db.Types.AsNoTracking().FirstOrDefaultAsync(t => t.Code == HrRequestTypes.SalaryChange, ct);
        if (type is null) return;
        var protector = sp.GetRequiredService<IFieldProtector>();
        var effective = Today(time).AddMonths(1);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var r = HrRequest.NewDraft(type, initiator, subject.DepartmentId, subject.DepartmentName);
        var json = RequestForms.Canonical(new SalaryChangeForm(36000m, effective, "Вигадане обґрунтування: розширення обов'язків (демо)."));
        r.SetContent(protector.Protect(json, $"hradmin.hr_request:{r.Id}:payload"), subject.DepartmentId, subject.DepartmentName, subject.PersonId, subject.Id,
            protector.Protect($"{subject.LastName} {subject.FirstName}", $"hradmin.hr_request:{r.Id}:subject_name"), subject.Position, effective);
        db.Requests.Add(r);
        await db.SaveChangesAsync(ct);
        await StartRequest(sp, db, type, r, initiator, subject.DepartmentName, time, ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// Ветеранський напрям: дві відкриті підказки з військового обліку (працівники демо-відділу без справи) і запити з наступною дією на відповідального
    /// за напрям. Охорона — підказки демо-відділу; наступні дії — запити з виконавцем-відповідальним.
    /// </summary>
    private static async Task SeedVeteranWork(IServiceProvider sp, Guid department, Guid? lead, TimeProvider time, CancellationToken ct)
    {
        var db = sp.GetRequiredService<VeteransDbContext>();
        var org = sp.GetRequiredService<OrgDbContext>();
        var today = Today(time);
        if (!await db.Suggestions.AnyAsync(s => s.DepartmentId == department, ct))
        {
            var withCase = db.Cases.Where(c => c.DepartmentId == department).Select(c => c.PersonId);
            var withCaseIds = await withCase.ToListAsync(ct);
            var people = (await org.Employments.AsNoTracking().Where(e => e.Source == Source && e.ExtRef.StartsWith("M")).OrderByDescending(e => e.ExtRef)
                .Select(e => e.PersonId).ToListAsync(ct)).Where(p => !withCaseIds.Contains(p)).Take(2).ToList();
            string[] changes = [SuggestionChanges.Demobilized, SuggestionChanges.Demobilized];
            for (var i = 0; i < people.Count; i++)
                db.Suggestions.Add(MilitarySuggestion.Create(Guid.CreateVersion7(), people[i], SuggestionKinds.OfferSupport, changes[i], today.AddDays(-3 - i), department, null));
            await db.SaveChangesAsync(ct);
        }
        if (lead is not { } leadUser || await db.Requests.AnyAsync(r => r.NextActionAssigneeUserId == leadUser, ct)) return;
        var cases = await db.Cases.Where(c => c.DepartmentId == department).OrderBy(c => c.Id).Select(c => c.Id).Take(3).ToListAsync(ct);
        var protector = sp.GetRequiredService<IFieldProtector>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        for (var i = 0; i < cases.Count; i++)
        {
            var id = Guid.CreateVersion7();
            var request = SupportRequest.Create(id, cases[i], "documents", protector.Protect($"Вигадане: погодити супровід {i + 1} (демо)", $"veterans.support_request:{id}:title"),
                today.AddDays(-5), null);
            request.SetNextAction(protector.Protect($"Вигадане: рішення відповідального {i + 1}", $"veterans.support_request:{id}:next_action_text"), leadUser, "",
                today.AddDays(i));
            db.Requests.Add(request);
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// Пакет автопризначень до підтвердження: утриманий прохід виявлення тригерів (вигадані лічильники, без подій). Рішення адміністратора навчання
    /// («застосувати» чи «відхилити») нічого не призначає, бо подій у проході немає. Охорона — будь-який утриманий прохід.
    /// </summary>
    private static async Task SeedHeldRun(IServiceProvider sp, TimeProvider time, CancellationToken ct)
    {
        var db = sp.GetRequiredService<DevelopmentDbContext>();
        if (await db.TriggerRuns.AnyAsync(r => r.Status == TriggerRunStatuses.Held, ct)) return;
        var now = time.GetUtcNow();
        var run = new TriggerRun(TriggerRunReasons.OrgImported, now.AddHours(-3));
        run.Count(7, 3, 1);
        run.Finish(true, now.AddHours(-3).AddMinutes(2));
        db.TriggerRuns.Add(run);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Справи звільнення після останнього дня з причинами (5 шт., у поточному кварталі) — щоб аналітика звільнень пройшла поріг малих груп для
    /// підприємства демо-відділу. Охорона — ПІБ на <see cref="ExitAnalyticsPrefix"/>.
    /// </summary>
    private static async Task SeedExitAnalytics(IServiceProvider sp, Department department, Guid manager, TimeProvider time, CancellationToken ct)
    {
        var db = sp.GetRequiredService<OnboardingDbContext>();
        if (await db.ExitCases.AnyAsync(c => c.LeaverName.StartsWith(ExitAnalyticsPrefix + " ") && c.DepartmentId == department.Id, ct)) return;
        var templateId = await db.Templates.AsNoTracking().Where(t => t.IsDefault && t.Active && t.Process == TemplateProcesses.Offboarding)
            .Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        if (templateId is null) return;
        var today = Today(time);
        var quarter = new DateOnly(today.Year, (today.Month - 1) / 3 * 3 + 1, 1);
        var now = time.GetUtcNow();
        string[] categories = [ExitReasonCategories.Voluntary, ExitReasonCategories.Voluntary, ExitReasonCategories.Voluntary, ExitReasonCategories.Voluntary, ExitReasonCategories.Voluntary, ExitReasonCategories.Voluntary];
        string[] names = ["Андрій", "Валентина", "Григорій", "Дарина", "Ілля", "Катерина"];
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        for (var i = 0; i < names.Length; i++)
        {
            var lastDay = today.AddDays(-1 - i) < quarter ? quarter : today.AddDays(-1 - i);
            if (lastDay >= today) lastDay = today.AddDays(-1);
            var c = ExitCase.Create(ExitSources.Manual, null, null, null, $"{ExitAnalyticsPrefix} {names[i]} Вигаданий", null, department.Id, department.Name,
                null, "Демо-спеціаліст", manager, templateId.Value, lastDay, lastDay.AddDays(-14), categories[i]);
            db.ExitCases.Add(c);
            await db.SaveChangesAsync(ct);
            if (i % 2 == 0)
            {
                c.AckOrder(manager, now);
                c.AckSettlement(manager, now);
            }
            c.Separate(0);
            if (i % 2 == 0) c.Close(now);
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// Розріз «За причинами»: 5 вигаданих звільнень демо-відділу статистики з однією кодованою причиною (перша активна добровільна з довідника),
    /// щоб клітинка пройшла поріг малих груп. Додає нові справи, наявних не змінює. Охорона — ПІБ на <see cref="ExitReasonPrefix"/> у підрозділі.
    /// </summary>
    private static async Task SeedExitReasons(IServiceProvider sp, Department department, Guid manager, TimeProvider time, CancellationToken ct)
    {
        var db = sp.GetRequiredService<OnboardingDbContext>();
        if (await db.ExitCases.AnyAsync(c => c.LeaverName.StartsWith(ExitReasonPrefix + " ") && c.DepartmentId == department.Id, ct)) return;
        var templateId = await db.Templates.AsNoTracking().Where(t => t.IsDefault && t.Active && t.Process == TemplateProcesses.Offboarding)
            .Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        var reason = await db.Reasons.AsNoTracking().Where(r => r.Active && r.Category == ExitReasonCategories.Voluntary)
            .OrderBy(r => r.SortOrder).ThenBy(r => r.Code).Select(r => r.Code).FirstOrDefaultAsync(ct);
        if (templateId is null || reason is null) return;
        var today = Today(time);
        var quarter = new DateOnly(today.Year, (today.Month - 1) / 3 * 3 + 1, 1);
        var now = time.GetUtcNow();
        string[] names = ["Богдан", "Галина", "Євген", "Злата", "Кирило"];
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        for (var i = 0; i < names.Length; i++)
        {
            var lastDay = today.AddDays(-1 - i) < quarter ? quarter : today.AddDays(-1 - i);
            if (lastDay >= today) lastDay = today.AddDays(-1);
            var c = ExitCase.Create(ExitSources.Manual, null, null, null, $"{ExitReasonPrefix} {names[i]} Вигаданий", null, department.Id, department.Name,
                null, "Демо-спеціаліст", manager, templateId.Value, lastDay, lastDay.AddDays(-14), ExitReasonCategories.Voluntary);
            c.SetReason(ExitReasonCategories.Voluntary, reason, null, "Вигаданий коментар (демо стенду).");
            db.ExitCases.Add(c);
            await db.SaveChangesAsync(ct);
            if (i % 2 == 0)
            {
                c.AckOrder(manager, now);
                c.AckSettlement(manager, now);
            }
            c.Separate(0);
            if (i % 2 == 0) c.Close(now);
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// Консультації для статистики психслужби: 6 вигаданих клієнтів підприємства демо-відділу з завершеними консультаціями в поточному кварталі (поріг
    /// малих груп не змінюється). Охорона — консультації цього психолога з підприємством демо-відділу.
    /// </summary>
    private static async Task SeedPsychStats(PsychDbContext db, PsychCrypto crypto, Staff staff, Guid enterprise, TimeProvider time, CancellationToken ct)
    {
        if (await db.Consultations.AnyAsync(c => c.StaffId == staff.Id && c.EnterpriseId == enterprise, ct)) return;
        var today = Today(time);
        var quarter = new DateOnly(today.Year, (today.Month - 1) / 3 * 3 + 1, 1);
        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        for (var i = 0; i < 6; i++)
        {
            var client = new Client(null, null, enterprise, ClientCategories.Employee, 1, now.AddDays(-20), ConsentSources.Psychologist);
            client.SetProtected(
                crypto.ProtectJson("client", client.Id, "identity", new ClientIdentity(null, null)),
                crypto.Protect("client", client.Id, "name", $"Статистенко-{i + 1:00} Вигаданий"),
                crypto.ProtectJson("client", client.Id, "org", new OrgSnapshot(null, "Демо-відділ (вигадане)", "Демо-спеціаліст", "manual")));
            db.Clients.Add(client);
            var held = today.AddDays(-1 - i) < quarter ? quarter : today.AddDays(-1 - i);
            if (held >= today) held = today;
            var startsAt = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(held.ToDateTime(new TimeOnly(9, 0)), Kyiv), TimeSpan.Zero);
            var visit = i % 3 == 0 ? VisitTypes.Repeat : VisitTypes.Primary;
            var c = new Consultation(null, client.Id, staff.Id, held, startsAt, i % 2 == 0 ? Formats.InPerson : Formats.Online, visit, ClientCategories.Employee, enterprise);
            c.UpdateMeta(held, startsAt, c.Format, visit, ClientCategories.Employee, null, 50);
            c.SetTopics(["stress", "burnout"]);
            c.SetNotes(crypto.Protect("consultation", c.Id, "notes", "Вигадані нотатки (демо стенду): робоче навантаження; висновок — підтримка без направлення."));
            c.Complete();
            db.Consultations.Add(c);
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// Адаптація: власний вигаданий шаблон, справа адаптації вигаданого працівника
    /// «Працівенко Тест», прив'язана до тестового входу <c>employee</c> (на випробувальному терміні). Охорона — шаблон, задачі й справа за назвами.
    /// </summary>
    private static async Task SeedOnboardingPlans(IServiceProvider sp, Department department, Actors who, (Guid Person, Guid Employment)? employee, TimeProvider time,
        CancellationToken ct)
    {
        var db = sp.GetRequiredService<OnboardingDbContext>();
        var today = Today(time);
        (string Phase, string Category, string Title, string Kind, int Offset)[] newcomerItems =
        [
            (Phases.FirstDay, Categories.Other, "Прочитати вітальний лист і правила відділу (демо)", AssigneeKinds.Newcomer, 0),
            (Phases.FirstDay, Categories.HrDocument, "Підписати ознайомлення з інструкціями (демо)", AssigneeKinds.Newcomer, 1),
            (Phases.Probation, Categories.Other, "Скласти план цілей на випробувальний термін (демо)", AssigneeKinds.Newcomer, 5)
        ];

        // Задач у наявну справу «Новачок Вигаданий» не додаємо: справа може бути з попереднього запуску (на живому стенді), а сід лише додає нові записи.
        if (employee is null || who.Employee is not { } employeeUser) return;
        if (await db.Cases.AnyAsync(c => c.NewcomerName == $"{EmployeePerson} Тест", ct)) return;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Один активний шаблон підрозділу без посади (унікальний індекс): беремо будь-який наявний (у т. ч. «Агроном» LocalSeeder), інакше створюємо свій.
        var template = await db.Templates.FirstOrDefaultAsync(t => t.Active && t.Process == TemplateProcesses.Onboarding && t.PositionId == null
                                                                  && t.DepartmentId == department.Id, ct);
        if (template is null)
        {
            template = new ChecklistTemplate(EmployeeTemplate, null, null, department.Id, false);
            db.Templates.Add(template);
            await db.SaveChangesAsync(ct);
        }
        var start = today.AddDays(-20);
        var c = OnboardingCase.Create(CaseSources.Manual, null, null, null, $"{EmployeePerson} Тест", null, department.Id, department.Name, null, null,
            "Демо-спеціаліст", who.ManagerA, template.Id, false);
        c.SetSchedule(start, new TimeOnly(9, 0), "м. Київ, вул. Вигадана, 1", "Наставник Тестовий");
        c.SetProbationEnd(Deadlines.ProbationEnd(start, 90));
        c.LinkUser(employeeUser);
        db.Cases.Add(c);
        var n = 0;
        foreach (var it in newcomerItems)
            db.Tasks.Add(CaseTask.Create(c, null, it.Phase, it.Category, it.Title, null, it.Kind, null, it.Offset, null, false, false, ++n, null, start));
        db.Tasks.Add(CaseTask.Create(c, null, Phases.Probation, Categories.Meeting, "Зустріч із керівником за підсумками місяця (демо)", null, AssigneeKinds.Manager, null, 30,
            null, false, false, ++n, null, start));
        foreach (var d in await db.CheckpointDefinitions.AsNoTracking().OrderBy(d => d.Day).ToListAsync(ct))
        {
            var due = Deadlines.CheckpointDue(start, d.Day);
            db.Checkpoints.Add(new Checkpoint(c.Id, d, d.Day, due, due <= today ? CheckpointStatuses.Due : CheckpointStatuses.Scheduled));
        }
        c.StartProbation();
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
