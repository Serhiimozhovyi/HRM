using Hangfire;
using Hrm.Modules.AiTasks;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.CandidatePortal;
using Hrm.Modules.CandidatePortal.Contracts;
using Hrm.Modules.Notifications;
using Hrm.Modules.Psychology;
using Hrm.Modules.Psychology.Application;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Onboarding;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Recruiting;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Features;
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

/// <summary>Щохвилини: доставка подій outbox Psychology (psych.outbox_message) у сповіщення без змісту. Не чіпає platform.outbox_message.</summary>
public sealed class PsychOutboxJob(IFeatureToggles toggles, PsychAvailability availability, OutboxDispatcher<PsychDbContext> dispatcher, ILogger<PsychOutboxJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(PsychologyModule.Main.Key, ct) || await availability.Problem(ct) is not null) return;
        int count;
        do
        {
            count = await dispatcher.DispatchBatch(ct);
            if (count > 0) log.LogInformation("Доставлено подій Psychology: {Count}", count);
        } while (count == OutboxDispatcher<PsychDbContext>.BatchSize);
    }
}

/// <summary>Кожні 5 хвилин: нагадування за день і за 2 години (один раз на запис і вид).</summary>
public sealed class PsychRemindersJob(IFeatureToggles toggles, PsychAvailability availability, IPsychJobs jobs, ILogger<PsychRemindersJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(PsychologyModule.Main.Key, ct) || !await toggles.IsEnabled(PsychologyModule.Reminders.Key, ct)) return;
        if (await availability.Problem(ct) is not null) return;
        var count = await jobs.RunReminders(ct);
        if (count > 0) log.LogInformation("Нагадувань поставлено: {Count}", count);
    }
}

/// <summary>Щодня 02:30 за Києвом: знищення карток і журналів за строком. Вимкнено — лише попередження про прострочені картки.</summary>
public sealed class PsychRetentionJob(IFeatureToggles toggles, PsychAvailability availability, IPsychJobs jobs, ILogger<PsychRetentionJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(PsychologyModule.Main.Key, ct) || await availability.Problem(ct) is not null) return;
        if (!await toggles.IsEnabled(PsychologyModule.Retention.Key, ct))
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
        if (!await toggles.IsEnabled(OnboardingModule.ModuleFeature.Key, ct) || !await toggles.IsEnabled(OnboardingModule.RetentionFeature.Key, ct)) return;
        var count = await jobs.PurgeCancelled(ct);
        if (count > 0) log.LogInformation("Знеособлено справ адаптації: {Count}", count);
    }
}
