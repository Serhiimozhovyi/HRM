using Hrm.Modules.Engagement.Contracts;
using Hangfire;
using Hrm.Modules.AiTasks;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.CandidatePortal;
using Hrm.Modules.CandidatePortal.Contracts;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Development;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.HrAdmin;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.Processes.Contracts;
using Hrm.Modules.Notifications;
using Hrm.Modules.Psychology;
using Hrm.Modules.Psychology.Application;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Onboarding;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Org;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Recruiting;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Reports.Contracts;
using Hrm.Modules.Veterans.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Idempotency;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Microsoft.Extensions.Logging;

namespace Hrm.Worker.Jobs;

public sealed class OutboxDispatchJob(IFeatureToggles toggles, OutboxDispatcher dispatcher, ILogger<OutboxDispatchJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(PlatformModule.OutboxDispatch.Key, ct)) return;
        int count;
        do
        {
            count = await dispatcher.DispatchBatch(ct);
            if (count > 0) log.LogInformation("Доставлено подій outbox: {Count}", count);
        } while (count == OutboxDispatcher.BatchSize);
    }
}

public sealed class EmailSendJob(IFeatureToggles toggles, IEmailQueueProcessor processor, ILogger<EmailSendJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(NotificationsModule.EmailFeature.Key, ct)) return;
        var sent = await processor.SendPending(ct);
        if (sent > 0) log.LogInformation("Надіслано листів: {Count}", sent);
    }
}

/// <summary>
/// Щохвилини: вхідні боту (коди прив'язки, /stop) і черга Telegram (ADR-0042). Тогл і адаптер перевіряє сам канал: з вимкненим він лише повертає дописи ветеранам на
/// ручну публікацію.
/// </summary>
public sealed class TelegramJob(ITelegramJobs jobs, ILogger<TelegramJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        await jobs.Receive(ct);
        var sent = await jobs.SendPending(ct);
        if (sent > 0) log.LogInformation("Надіслано в Telegram: {Count}", sent);
    }
}

/// <summary>Щодня: старі повідомлення й коди Telegram, прив'язки звільнених. Тогла немає: це строк зберігання, а не функція.</summary>
public sealed class TelegramRetentionJob(ITelegramJobs jobs, ILogger<TelegramRetentionJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.Purge(ct);
        if (count > 0) log.LogInformation("Прибрано рядків Telegram: {Count}", count);
    }
}

/// <summary>
/// Щогодини: видаляє прострочені ключі ідемпотентності POST (ADR-0019, строк — Settings platform.idempotency-ttl-hours). Тогла немає:
/// це строк зберігання зашифрованих відповідей з ПД, і вимкнути його не можна.
/// </summary>
public sealed class IdempotencyPurgeJob(IIdempotencyJobs jobs, ILogger<IdempotencyPurgeJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.Purge(ct);
        if (count > 0) log.LogInformation("Видалено прострочених ключів ідемпотентності: {Count}", count);
    }
}

/// <summary>Щодня: події про прострочені етапи воронки (один раз на етап); рекрутер отримує повідомлення.</summary>
public sealed class RecruitingSlaJob(IFeatureToggles toggles, IRecruitingJobs jobs, ILogger<RecruitingSlaJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(RecruitingModule.CandidatesFeature.Key, ct)) return;
        var count = await jobs.NotifyOverdueApplications(ct);
        if (count > 0) log.LogInformation("Прострочених заявок позначено: {Count}", count);
    }
}

/// <summary>Кожні 15 хвилин: нагадування про співбесіди найближчої доби (одне на призначений час).</summary>
public sealed class RecruitingInterviewsJob(IFeatureToggles toggles, IRecruitingJobs jobs, ILogger<RecruitingInterviewsJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(RecruitingModule.CandidatesFeature.Key, ct) || !await toggles.IsEnabled(RecruitingModule.InterviewsFeature.Key, ct)) return;
        var count = await jobs.RemindInterviews(ct);
        if (count > 0) log.LogInformation("Нагадувань про співбесіди: {Count}", count);
    }
}

/// <summary>Кожні 15 хвилин: записи співбесід після строку стираються (тогл на це не впливає), записи онлайн-зустрічей забираються.</summary>
public sealed class RecruitingRecordingsJob(IFeatureToggles toggles, IRecordingJobs jobs, ILogger<RecruitingRecordingsJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        var erased = await jobs.EraseExpired(ct);
        if (erased > 0) log.LogInformation("Записів співбесід стерто: {Count}", erased);
        if (!await toggles.IsEnabled(RecruitingModule.InterviewsFeature.Key, ct) || !await toggles.IsEnabled(RecruitingModule.InterviewRecordingFeature.Key, ct)) return;
        var fetched = await jobs.FetchFromMeetings(ct);
        if (fetched > 0) log.LogInformation("Записів співбесід отримано із зустрічей: {Count}", fetched);
    }
}

/// <summary>Кожні 15 хвилин: повтор невдалих дій із сайтами вакансій, зняття оголошень закритих вакансій, звірка стану раз на добу.</summary>
public sealed class RecruitingJobBoardsJob(IJobBoardJobs jobs, ILogger<RecruitingJobBoardsJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.Sync(ct);
        if (count > 0) log.LogInformation("Оголошень на сайтах оновлено: {Count}", count);
    }
}

/// <summary>Щодня: надіслані офери без відповіді після строку → «Строк минув», рекрутер і керівник отримують сповіщення.</summary>
public sealed class RecruitingOffersJob(IFeatureToggles toggles, IRecruitingJobs jobs, ILogger<RecruitingOffersJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(RecruitingModule.CandidatesFeature.Key, ct) || !await toggles.IsEnabled(RecruitingModule.OfferFeature.Key, ct)) return;
        var count = await jobs.ExpireOffers(ct);
        if (count > 0) log.LogInformation("Оферів без відповіді у строк: {Count}", count);
    }
}

/// <summary>Щодня: події про вакансії, відкриті довше за пороги Settings (один раз на поріг); рекрутери й HRBP області.</summary>
public sealed class VacancyAgeJob(IFeatureToggles toggles, IRecruitingJobs jobs, ILogger<VacancyAgeJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(RecruitingModule.CandidatesFeature.Key, ct)) return;
        var count = await jobs.NotifyAgedVacancies(ct);
        if (count > 0) log.LogInformation("Вакансій за порогом віку: {Count}", count);
    }
}

/// <summary>Щодня: анкети кандидатів без найму після строку Settings portal.retention-days і їхні документи видаляються (знеособлення).</summary>
public sealed class PortalRetentionJob(IFeatureToggles toggles, IPortalJobs jobs, ILogger<PortalRetentionJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        // Шифрування відкритих значень полів Protected — незалежно від перемикача ретенції; збій не блокує ретенцію.
        try { await jobs.ProtectPlaintextFields(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Не вдалося зашифрувати відкриті поля анкет"); }
        if (!await toggles.IsEnabled(CandidatePortalModule.RetentionFeature.Key, ct)) return;
        var count = await jobs.PurgeExpired(ct);
        if (count > 0) log.LogInformation("Знеособлено анкет кандидатів: {Count}", count);
    }
}

/// <summary>Щохвилини: оренда, що минула, повертає задачу в чергу (або failed); задачі після строку стають expired; токени відкликаються.</summary>
public sealed class AiTaskExpiryJob(IFeatureToggles toggles, IAiTaskJobs jobs, ILogger<AiTaskExpiryJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(AiTasksModule.TasksFeature.Key, ct)) return;
        var count = await jobs.ExpireTasks(ct);
        if (count > 0) log.LogInformation("AI-задач змінено за орендою чи строком: {Count}", count);
    }
}

/// <summary>Щодня: стирає вхід і результат старих AI-задач, прострочені токени й журнал викликів агентів.</summary>
public sealed class AiRetentionJob(IFeatureToggles toggles, IAiTaskJobs jobs, ILogger<AiRetentionJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(AiTasksModule.TasksFeature.Key, ct)) return;
        var count = await jobs.Retention(ct);
        if (count > 0) log.LogInformation("AI-задач знеособлено за строком зберігання: {Count}", count);
    }
}

/// <summary>
/// Спільне для джоб Psychology: тогл модуля й доступність (ключі, рядок HrmPsych, ізоляція ролей БД) перевіряються до того, як
/// створюються сервіси модуля (PsychDbContext, ключі). Недоступний модуль — попередження в журнал і пропуск, не виняток.
/// </summary>
public abstract class PsychJobBase(IFeatureToggles toggles, PsychAvailability availability, IServiceProvider services, ILogger log)
{
    protected IFeatureToggles Toggles => toggles;

    protected async Task<bool> Ready(string job, CancellationToken ct, params string[] extraToggles)
    {
        if (!await toggles.IsEnabled(PsychologyModule.Main.Key, ct)) return false;
        foreach (var key in extraToggles)
            if (!await toggles.IsEnabled(key, ct)) return false;
        if (await availability.Problem(ct) is { } problem)
        {
            log.LogWarning("Джобу {Job} пропущено: Psychology недоступна ({Problem})", job, problem);
            return false;
        }
        return true;
    }

    protected T Get<T>() where T : notnull => services.GetRequiredService<T>();
}

/// <summary>Щохвилини: доставка подій outbox Psychology (psych.outbox_message) у сповіщення без змісту. Не чіпає platform.outbox_message.</summary>
public sealed class PsychOutboxJob(IFeatureToggles toggles, PsychAvailability availability, IServiceProvider services, ILogger<PsychOutboxJob> log)
    : PsychJobBase(toggles, availability, services, log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await Ready("psych-outbox-dispatch", ct)) return;
        var dispatcher = Get<OutboxDispatcher<PsychDbContext>>();
        int count;
        do
        {
            count = await dispatcher.DispatchBatch(ct);
            if (count > 0) log.LogInformation("Доставлено подій Psychology: {Count}", count);
        } while (count == OutboxDispatcher<PsychDbContext>.BatchSize);
    }
}

/// <summary>Кожні 5 хвилин: нагадування за день і за 2 години (один раз на запис і вид) і ранкове нагадування психологам (один раз на день).</summary>
public sealed class PsychRemindersJob(IFeatureToggles toggles, PsychAvailability availability, IServiceProvider services, ILogger<PsychRemindersJob> log)
    : PsychJobBase(toggles, availability, services, log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await Ready("psych-reminders", ct, PsychologyModule.Reminders.Key)) return;
        var count = await Get<IPsychJobs>().RunReminders(ct);
        if (count > 0) log.LogInformation("Нагадувань поставлено: {Count}", count);
        if (!await Toggles.IsEnabled(PsychologyModule.StaffReminder.Key, ct)) return;
        var staff = await Get<IPsychJobs>().RunStaffDay(ct);
        if (staff > 0) log.LogInformation("Нагадувань психологам про консультації дня: {Count}", staff);
    }
}

/// <summary>
/// Щохвилини: опитування після заходів психслужби — відкриття вікон і закриття з перемішаним перенесенням буфера (ADR-0026).
/// Тогли psych.groups і psych.groups.feedback; у логах лише кількості.
/// </summary>
public sealed class PsychGroupFeedbackJob(IFeatureToggles toggles, PsychAvailability availability, IServiceProvider services, ILogger<PsychGroupFeedbackJob> log)
    : PsychJobBase(toggles, availability, services, log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await Ready("psych-group-feedback", ct, PsychologyModule.Groups.Key, PsychologyModule.GroupFeedback.Key)) return;
        await Get<IPsychJobs>().RunGroupFeedback(ct);
    }
}

/// <summary>Щохвилини: нагадування учасникам групових заходів за день і за 2 години (тогли psych.groups і psych.reminders).</summary>
public sealed class PsychGroupRemindersJob(IFeatureToggles toggles, PsychAvailability availability, IServiceProvider services, ILogger<PsychGroupRemindersJob> log)
    : PsychJobBase(toggles, availability, services, log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await Ready("psych-group-reminders", ct, PsychologyModule.Groups.Key, PsychologyModule.Reminders.Key)) return;
        var count = await Get<IPsychJobs>().RunGroupReminders(ct);
        if (count > 0) log.LogInformation("Нагадувань про заходи поставлено: {Count}", count);
    }
}

/// <summary>
/// Щохвилини: прострочені пропозиції місця → наступному в листі очікування. Лише тогл psych.groups: пропозиції, видані до вимкнення
/// psych.groups.waitlist, теж мають спливти, щоб не тримати місця.
/// </summary>
public sealed class PsychGroupOffersJob(IFeatureToggles toggles, PsychAvailability availability, IServiceProvider services, ILogger<PsychGroupOffersJob> log)
    : PsychJobBase(toggles, availability, services, log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await Ready("psych-group-offers", ct, PsychologyModule.Groups.Key)) return;
        var count = await Get<IPsychJobs>().RunGroupOffers(ct);
        if (count > 0) log.LogInformation("Прострочених пропозицій місця: {Count}", count);
    }
}

/// <summary>Щодня 02:30 за Києвом: знищення карток і журналів за строком. Вимкнено — лише попередження про прострочені картки.</summary>
public sealed class PsychRetentionJob(IFeatureToggles toggles, PsychAvailability availability, IServiceProvider services, ILogger<PsychRetentionJob> log)
    : PsychJobBase(toggles, availability, services, log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    public async Task Run(CancellationToken ct)
    {
        if (!await Ready("psych-retention", ct)) return;
        var jobs = Get<IPsychJobs>();
        if (!await Toggles.IsEnabled(PsychologyModule.Retention.Key, ct))
        {
            var overdue = await jobs.CountExpired(ct);
            if (overdue > 0) log.LogWarning("Ретенцію Psychology вимкнено, а карток зі строком, що минув: {Count}", overdue);
            return;
        }
        await jobs.RunRetention(ct);
    }
}

/// <summary>Щодня 02:45: повідомлення <c>care.*</c> старші за Settings notify.care-retention-days (30) видаляються.</summary>
public sealed class CareRetentionJob(INotificationJobs jobs, ILogger<CareRetentionJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.PurgeCareMessages(ct);
        if (count > 0) log.LogInformation("Видалено повідомлень care: {Count}", count);
    }
}

/// <summary>Щодня о 07:00: справи з початком не пізніше сьогодні стають «випробувальний термін», точки scheduled → due → missed.</summary>
public sealed class OnboardingDailyJob(IFeatureToggles toggles, IOnboardingJobs jobs, ILogger<OnboardingDailyJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(OnboardingModule.ModuleFeature.Key, ct)) return;
        var count = await jobs.RunDaily(ct);
        if (count > 0) log.LogInformation("Змін у справах адаптації: {Count}", count);
    }
}

/// <summary>
/// Щогодини о :15 за Києвом: звільнення. З першим запуском не раніше (останній день + 1) о <c>offboarding.deactivate-at</c> (00:15) справа стає
/// «звільнено», відкриті пункти працівника переходять до керівника, обліковий запис HRM вимикається (тогл offboarding.deactivate-account), знімок
/// дати Org для звірки. Кожна справа — окремий скоуп; невдале вимкнення повторюється на наступному запуску.
/// </summary>
public sealed class OffboardingDailyJob(IFeatureToggles toggles, IOnboardingJobs jobs, ILogger<OffboardingDailyJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(OnboardingModule.ModuleFeature.Key, ct) || !await toggles.IsEnabled(OnboardingModule.OffboardingFeature.Key, ct)) return;
        var count = await jobs.RunOffboardingDaily(ct);
        if (count > 0) log.LogInformation("Змін у справах звільнення: {Count}", count);
    }
}

/// <summary>Щодня о 08:10: нагадування й ескалації задач адаптації, нагадування про рішення по випробувальному терміну.</summary>
public sealed class OnboardingRemindersJob(IFeatureToggles toggles, IOnboardingJobs jobs, ILogger<OnboardingRemindersJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(OnboardingModule.ModuleFeature.Key, ct) || !await toggles.IsEnabled(OnboardingModule.RemindersFeature.Key, ct)) return;
        var count = await jobs.SendReminders(ct);
        if (count > 0) log.LogInformation("Нагадувань адаптації: {Count}", count);
    }
}

/// <summary>Щодня о 03:40: скасовані справи адаптації знеособлюються після строку Settings onboarding.retention-days.</summary>
public sealed class OnboardingRetentionJob(IFeatureToggles toggles, IOnboardingJobs jobs, ILogger<OnboardingRetentionJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        // Конфіденційні звернення видаляються за строком і з вимкненим модулем.
        var intents = await jobs.PurgeLeaveIntents(ct);
        if (intents > 0) log.LogInformation("Видалено звернень про намір звільнитися за строком: {Count}", intents);
        if (!await toggles.IsEnabled(OnboardingModule.ModuleFeature.Key, ct) || !await toggles.IsEnabled(OnboardingModule.RetentionFeature.Key, ct)) return;
        var count = await jobs.PurgeCancelled(ct);
        if (count > 0) log.LogInformation("Знеособлено справ адаптації: {Count}", count);
    }
}

/// <summary>
/// Кожні 2 години за Києвом: відсутності через порт <c>IAbsenceSource</c> (адаптер з <c>Org:Absences:Adapter</c>; у Local і CI — заглушка з
/// вигаданими даними). Тогл <c>org.absence-sync</c>. Один запуск — одна транзакція й один <c>import_run</c>; помилка адаптера лишає попередні дані.
/// </summary>
public sealed class AbsenceSyncJob(IFeatureToggles toggles, IAbsenceJobs jobs, ILogger<AbsenceSyncJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(OrgModule.AbsenceSyncFeature.Key, ct)) return;
        var result = await jobs.Sync(ct);
        if (result.Ran) log.LogInformation("Відсутності синхронізовано: створено {Created}, оновлено {Updated}, видалено {Deleted}, помилок {Failed}",
            result.Created, result.Updated, result.Deleted, result.Failed);
        else if (result.Skipped is { } reason) log.LogWarning("Синхронізацію відсутностей пропущено: {Reason}", reason);
    }
}

/// <summary>Щодня о 03:50: відсутності, що закінчились раніше за <c>org.absence-retention-months</c> (24 міс), видаляються. Працює, коли ввімкнено імпорт чи синхронізацію.</summary>
public sealed class AbsenceRetentionJob(IFeatureToggles toggles, IAbsenceJobs jobs, ILogger<AbsenceRetentionJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(OrgModule.AbsenceImportFeature.Key, ct) && !await toggles.IsEnabled(OrgModule.AbsenceSyncFeature.Key, ct)) return;
        var count = await jobs.PurgeExpired(ct);
        if (count > 0) log.LogInformation("Видалено відсутностей за строком зберігання: {Count}", count);
    }
}

/// <summary>Щодня о 01:20: табель понаднормових через порт (лише заглушка Local і CI; в інших середовищах табель завантажують файлом) і видалення старих годин. Тогл <c>org.overtime</c>.</summary>
public sealed class OvertimeJob(IFeatureToggles toggles, IOvertimeJobs jobs, ILogger<OvertimeJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    public async Task Run(CancellationToken ct)
    {
        // Старі години видаляються й після вимкнення тогла: строк зберігання від нього не залежить.
        var count = await jobs.PurgeExpired(ct);
        if (count > 0) log.LogInformation("Видалено рядків табеля за строком зберігання: {Count}", count);
        if (!await toggles.IsEnabled(OrgModule.OvertimeFeature.Key, ct)) return;
        if (await jobs.Sync(ct)) log.LogInformation("Табель понаднормових синхронізовано");
    }
}

/// <summary>Кожні 5 хвилин: довершує збої між Processes і HR Admin (запуск без процесу, скасування запуску, втрачений результат). Ідемпотентно.</summary>
public sealed class HrRequestSyncJob(IFeatureToggles toggles, IHrRequestJobs jobs, ILogger<HrRequestSyncJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(HrAdminModule.ModuleFeature.Key, ct)) return;
        var count = await jobs.Sync(ct);
        if (count > 0) log.LogInformation("Запитів HR довершено: {Count}", count);
    }
}

/// <summary>Щодня о 07:00 за Києвом: прострочені запити, видалення старих чернеток, ретенція закритих запитів.</summary>
public sealed class HrRequestDailyJob(IFeatureToggles toggles, IHrRequestJobs jobs, ILogger<HrRequestDailyJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(HrAdminModule.ModuleFeature.Key, ct)) return;
        var count = await jobs.RunDaily(ct);
        if (count > 0) log.LogInformation("Змін у запитах HR: {Count}", count);
    }
}

/// <summary>
/// Кожні 5 хвилин: повтор запусків у AI BPMS, які не прийняті (лише з тоглом processes.bpms), повтор скасувань, які BPMS не прийняв, і ретенція
/// закритих запусків (processes.retention-days). Тогл перевіряє сама джоба Processes: скасування й ретенція працюють і з вимкненим тоглом.
/// </summary>
public sealed class ProcessSyncJob(IProcessJobs jobs, ILogger<ProcessSyncJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.Sync(ct);
        if (count > 0) log.LogInformation("Запусків оброблено (BPMS, ретенція): {Count}", count);
    }
}

/// <summary>Кожні 6 годин за Києвом: знімок військового обліку через адаптер з конфігурації (тогли hr-military і hr-military.sync; без адаптера — нічого).</summary>
public sealed class HrMilitarySyncJob(IHrControlJobs jobs, ILogger<HrMilitarySyncJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 1200)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.RunMilitarySync(ct);
        if (count > 0) log.LogInformation("Змін у військовому обліку: {Count}", count);
    }
}

/// <summary>Щодня о 03:15 за Києвом: нічна перевірка даних (тогол hr-data-check перевіряє сама джоба).</summary>
public sealed class HrDataCheckNightlyJob(IHrControlJobs jobs, ILogger<HrDataCheckNightlyJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.RunDataCheck(false, ct);
        if (count > 0) log.LogInformation("Нічна перевірка даних: змінено задач {Count}", count);
    }
}

/// <summary>Щодня о 06:30 за Києвом: кадрові строки, строки бронювання, військові події й ранковий дайджест.</summary>
public sealed class HrDeadlinesDailyJob(IHrControlJobs jobs, ILogger<HrDeadlinesDailyJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.RunDeadlines(ct);
        if (count > 0) log.LogInformation("Строки й задачі: змін {Count}", count);
    }
}

/// <summary>Щодня о 07:20 за Києвом: прострочені кроки кадрових подій (тогл hr-events перевіряє сама джоба).</summary>
public sealed class HrEventsDailyJob(IHrEventJobs jobs, ILogger<HrEventsDailyJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.RunDaily(ct);
        if (count > 0) log.LogInformation("Кадрові події: прострочених кроків {Count}", count);
    }
}

/// <summary>Кожні 15 хвилин: синхронізація кадрових подій — фази requests (наздоганяння запитів HR) і adapters (адаптери 1С і DocNet); тогли перевіряє сама джоба.</summary>
public sealed class HrEventsSyncJob(IHrEventJobs jobs, ILogger<HrEventsSyncJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.Sync(ct);
        if (count > 0) log.LogInformation("Кадрові події: відкрито з запитів HR {Count}", count);
    }
}

/// <summary>Щодня о 03:25 за Києвом: кадрові події — фаза reconcile (звірка кроку confirm з копією 1С); тогли перевіряє сама джоба. Ретенцію додасть PR 4.</summary>
public sealed class HrEventsNightlyJob(IHrEventJobs jobs, ILogger<HrEventsNightlyJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.RunNightly(ct);
        if (count > 0) log.LogInformation("Кадрові події: закрито звіркою з копією 1С {Count}", count);
    }
}

/// <summary>Щодня о 04:10 за Києвом: ретенція задач, строків, військового обліку й журналів (працює й з вимкненими тоглами).</summary>
public sealed class HrControlRetentionJob(IHrControlJobs jobs, ILogger<HrControlRetentionJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.RunRetention(ct);
        if (count > 0) log.LogInformation("Ретенція контролю: видалено {Count}", count);
    }
}

/// <summary>Щодня о 07:30 за Києвом: звірка призначень з Org, кроки нагадувань «за 7 днів» і «прострочено». Повтор у той самий день нічого не дублює.</summary>
public sealed class DevelopmentDailyJob(IFeatureToggles toggles, IDevelopmentJobs jobs, ILogger<DevelopmentDailyJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 900)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(DevelopmentModule.ModuleFeature.Key, ct)) return;
        var count = await jobs.RunDaily(ct);
        if (count > 0) log.LogInformation("Навчання: оброблено призначень {Count}", count);
    }
}

/// <summary>
/// Щодня о 07:00 за Києвом: прохід виявлення тригерів розвитку (ADR-0023) — знімок основного місця роботи, події hire/transfer/manager (з тоглом
/// development.rules), запобіжник проходу. Той самий прохід запускає імпорт Org (org.imported); замок у БД — один прохід одночасно.
/// </summary>
public sealed class DevelopmentTriggersJob(IFeatureToggles toggles, IDevelopmentJobs jobs, ILogger<DevelopmentTriggersJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(DevelopmentModule.ModuleFeature.Key, ct)) return;
        var count = await jobs.RunTriggers(ct);
        if (count > 0) log.LogInformation("Тригери розвитку: записано подій {Count}", count);
    }
}

/// <summary>Кожні 15 хвилин: запис на курси через адаптер LMS, довершення передачі запитів HR на навчання, застосування подій тригерів правилами.</summary>
public sealed class DevelopmentSyncJob(IFeatureToggles toggles, IDevelopmentJobs jobs, ILogger<DevelopmentSyncJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(DevelopmentModule.ModuleFeature.Key, ct)) return;
        var count = await jobs.RunSync(ct);
        if (count > 0) log.LogInformation("Навчання: довершено дій {Count}", count);
    }
}

/// <summary>Щогодини о :20: знімок каталогу й проходження через адаптер LMS (лише з тоглом development.lms-sync).</summary>
public sealed class DevelopmentLmsPullJob(IFeatureToggles toggles, IDevelopmentJobs jobs, ILogger<DevelopmentLmsPullJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(DevelopmentModule.ModuleFeature.Key, ct) || !await toggles.IsEnabled(DevelopmentFeatureKeys.LmsSync, ct)) return;
        var count = await jobs.RunLmsPull(ct);
        if (count > 0) log.LogInformation("LMS: змін у каталозі й проходженнях {Count}", count);
    }
}

/// <summary>Щопонеділка о 08:00 за Києвом: дайджест керівникам «у команді N прострочених обов'язкових курсів» (без ПІБ).</summary>
public sealed class DevelopmentWeeklyJob(IFeatureToggles toggles, IDevelopmentJobs jobs, ILogger<DevelopmentWeeklyJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(DevelopmentModule.ModuleFeature.Key, ct)) return;
        var count = await jobs.RunWeekly(ct);
        if (count > 0) log.LogInformation("Навчання: дайджестів керівникам {Count}", count);
    }
}

/// <summary>Щохвилини: розрахунок річної потреби обов'язкового навчання для запитів у черзі (<c>POST /development/needs</c> лише ставить запит; Web не тримає клієнта Hangfire). Без запитів — порожній прохід.</summary>
public sealed class DevelopmentNeedJob(IFeatureToggles toggles, IDevelopmentJobs jobs, ILogger<DevelopmentNeedJob> log)
{
    // Хвилинна джоба не стоїть у черзі на блокуванні: якщо попередній розрахунок ще йде, цей запуск пропускається (видаляється без повтору).
    [DisableConcurrentExecution(timeoutInSeconds: 0)]
    [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Delete)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(DevelopmentModule.ModuleFeature.Key, ct) || !await toggles.IsEnabled(DevelopmentModule.EventsFeature.Key, ct)) return;
        var count = await jobs.RunNeed(ct);
        if (count > 0) log.LogInformation("Навчання: розрахунків потреби {Count}", count);
    }
}

/// <summary>Кожні 5 хвилин: захід обов'язкового навчання «заплановано» → «триває» в час початку; нагадування учасникам і відповідальному за 7 днів, 1 день і 1 годину.</summary>
public sealed class DevelopmentEventsJob(IFeatureToggles toggles, IDevelopmentJobs jobs, ILogger<DevelopmentEventsJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 0)]
    [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Delete)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(DevelopmentModule.ModuleFeature.Key, ct) || !await toggles.IsEnabled(DevelopmentModule.EventsFeature.Key, ct)) return;
        var count = await jobs.RunEvents(ct);
        if (count > 0) log.LogInformation("Навчання: оброблено заходів {Count}", count);
    }
}

/// <summary>Щогодини: місячний звіт обов'язкового навчання 1-го числа о 08:00 і виправлені версії, якщо дані місяця змінилися.</summary>
public sealed class DevelopmentMonthlyReportJob(IFeatureToggles toggles, IDevelopmentJobs jobs, ILogger<DevelopmentMonthlyReportJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 0)]
    [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Delete)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(DevelopmentModule.ModuleFeature.Key, ct) || !await toggles.IsEnabled(DevelopmentModule.EventsFeature.Key, ct)) return;
        var count = await jobs.RunMonthlyReport(ct);
        if (count > 0) log.LogInformation("Навчання: сформовано місячних звітів {Count}", count);
    }
}

/// <summary>Щодня о 04:30 за Києвом: видалення даних навчання за строками ретенції.</summary>
public sealed class DevelopmentRetentionJob(IFeatureToggles toggles, IDevelopmentJobs jobs, ILogger<DevelopmentRetentionJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(DevelopmentModule.ModuleFeature.Key, ct)) return;
        var count = await jobs.RunRetention(ct);
        if (count > 0) log.LogInformation("Навчання: ретенція {Count}", count);
    }
}

/// <summary>Щодня о 08:00 за Києвом: нагадування про наступні дії за запитами й про зустрічі (лише ідентифікатори й дати). Перевірку тоглів і юридичного висновку робить сам модуль.</summary>
public sealed class VeteransRemindersJob(IVeteransJobs jobs, ILogger<VeteransRemindersJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 900)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.RunReminders(ct);
        if (count > 0) log.LogInformation("Ветеранський напрям: нагадувань {Count}", count);
    }
}

/// <summary>Щодня о 05:30 за Києвом: звірка підрозділу й дати завершення служби з Org (картки не закриваються автоматично).</summary>
public sealed class VeteransSyncJob(IVeteransJobs jobs, ILogger<VeteransSyncJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 900)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.RunSync(ct);
        if (count > 0) log.LogInformation("Ветеранський напрям: оновлено карток {Count}", count);
    }
}

/// <summary>
/// Щодня о 06:30 за Києвом (після імпорту військового обліку): підказки координаторам зі стрічки статусу служби HR Admin (ADR-0020). Тогли й юридичні замки перевіряє
/// модуль; у журнал — лише кількість.
/// </summary>
public sealed class VeteransMilitaryLinkJob(IVeteransJobs jobs, ILogger<VeteransMilitaryLinkJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 900)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.RunMilitaryLink(ct);
        if (count > 0) log.LogInformation("Ветеранський напрям: нових підказок з військового обліку {Count}", count);
    }
}

/// <summary>
/// Кожні 15 хв (PR 3): після <c>veterans.monitoring-time</c> за Києвом, якщо запуску за розкладом сьогодні ще немає, ставить AI-задачу <c>veterans.monitoring</c>
/// (тогли veterans, veterans.monitoring і ai.tasks перевіряє модуль). AI виконує агент власника через MCP; бекенд LLM не викликає.
/// </summary>
public sealed class VeteransMonitoringJob(IVeteransJobs jobs, ILogger<VeteransMonitoringJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.RunMonitoring(ct);
        if (count > 0) log.LogInformation("Ветеранський напрям: поставлено AI-задачу моніторингу");
    }
}

/// <summary>
/// Щодня о 03:45 за Києвом: видалення закритих карток за строком ретенції, оброблених підказок, відхилених і старих опублікованих дописів, знахідок без
/// допису; стирання адрес і змісту старих листів розсилки дописів (Notifications, <c>veterans.post-mail-retention-days</c>).
/// </summary>
public sealed class VeteransRetentionJob(IVeteransJobs jobs, INotificationJobs notifications, ILogger<VeteransRetentionJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.RunRetention(ct);
        if (count > 0) log.LogInformation("Ветеранський напрям: ретенція {Count}", count);
        var mail = await notifications.RedactVeteranPostMail(ct);
        if (mail > 0) log.LogInformation("Ветеранський напрям: стерто адрес листів розсилки {Count}", mail);
    }
}

/// <summary>
/// Щодня о 04:40 за Києвом: знімки HR-метрик (тогли reports і reports.hr-metrics перевіряє модуль) — відкриті місяці повністю, закриття в день
/// platform.analytics-month-close-day, перерахунок датованих фактів закритих місяців (без запису, якщо хеш не змінився), бекфіл першим проходом.
/// </summary>
public sealed class ReportsSnapshotJob(IReportsJobs jobs, ILogger<ReportsSnapshotJob> log)
{
    /// <summary>Спроб, якщо замок побудови зайнятий (ручна перебудова чи імпорт Org): нічний прохід не пропускає ніч, а чекає.</summary>
    public const int Attempts = 6;

    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(5);

    [DisableConcurrentExecution(timeoutInSeconds: 3600)]
    public async Task Run(CancellationToken ct)
    {
        var written = await RunWithRetry(jobs, Attempts, RetryDelay, ct);
        if (written < 0) log.LogWarning("HR-метрики: замок побудови знімків зайнятий після {Attempts} спроб, прохід пропущено", Attempts);
        else if (written > 0) log.LogInformation("HR-метрики: записано місяців {Count}", written);
        // Алерти — щоночі після знімка (тогл reports.alerts перевіряє модуль): подія reports.snapshot-built буває лише за змін знімка, а оклади нижче
        // діапазону (Compensation, 04:10) й строки змінюються й без неї.
        var changed = await jobs.RunAlerts(ct);
        if (changed > 0) log.LogInformation("Алерти HR-метрик: змін {Count}", changed);
    }

    /// <summary>Нічний прохід з повторами, поки замок зайнятий (−1); повертає результат останньої спроби.</summary>
    public static async Task<int> RunWithRetry(IReportsJobs jobs, int attempts, TimeSpan delay, CancellationToken ct)
    {
        var written = -1;
        for (var i = 0; i < attempts; i++)
        {
            if (i > 0) await Task.Delay(delay, ct);
            written = await jobs.RunSnapshot(ct);
            if (written >= 0) break;
        }
        return written;
    }
}

/// <summary>
/// Щодня о 04:10 за Києвом: знімок окладів Compensation (тогли comp і comp.salary перевіряє модуль) — відкриті місяці з поточного Org, закриття в день
/// platform.analytics-month-close-day, перерахунок range_min і below_range за останніми діапазонами.
/// </summary>
public sealed class CompSalarySnapshotJob(ICompensationJobs jobs, ILogger<CompSalarySnapshotJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 3600)]
    public async Task Run(CancellationToken ct)
    {
        var written = await jobs.RunSalarySnapshot(ct);
        if (written > 0) log.LogInformation("Компенсації: записано місяців знімка окладів {Count}", written);
    }
}

/// <summary>
/// Щодня о 04:20 за Києвом, після знімка окладів: чернетки місячного звіту ФОП за новими даними й AI-аналіз (тогли comp, comp.payroll і comp.payroll-ai
/// перевіряє модуль). Без нових даних нічого не робить.
/// </summary>
public sealed class CompPayrollReportJob(ICompensationJobs jobs, ILogger<CompPayrollReportJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public async Task Run(CancellationToken ct)
    {
        var built = await jobs.RunPayrollReports(ct);
        if (built > 0) log.LogInformation("Контроль ФОП: побудовано чернеток звіту {Count}", built);
    }
}

/// <summary>Щодня о 05:30 за Києвом: ретенція знімків окладів, замінених діапазонів, даних ФОП і журналів імпортів. Працює й з вимкненим модулем.</summary>
public sealed class CompRetentionJob(ICompensationJobs jobs, ILogger<CompRetentionJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.RunRetention(ct);
        if (count > 0) log.LogInformation("Компенсації: ретенція {Count}", count);
    }
}

/// <summary>Щодня о 05:30 за Києвом: ретенція знімків HR-метрик (reports.snapshot-retention-months) і журналу побудов (365 днів). Працює й з вимкненим модулем.</summary>
public sealed class ReportsRetentionJob(IReportsJobs jobs, ILogger<ReportsRetentionJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public async Task Run(CancellationToken ct)
    {
        var count = await jobs.RunRetention(ct);
        if (count > 0) log.LogInformation("HR-метрики: ретенція {Count}", count);
    }
}

/// <summary>Кожні 5 хвилин: завершення eNPS після останнього дня, нагадування про опитування й події особистого календаря, видалення старих записів календаря.</summary>
public sealed class EngagementTickJob(IEngagementJobs jobs, ILogger<EngagementTickJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 1800)]
    public async Task Run(CancellationToken ct)
    {
        var changed = await jobs.RunTick(ct);
        if (changed > 0) log.LogInformation("eNPS і календар: оброблено {Count}", changed);
    }
}
