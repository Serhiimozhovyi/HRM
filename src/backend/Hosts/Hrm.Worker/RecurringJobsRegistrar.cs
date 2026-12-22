using Hangfire;
using Hrm.Worker.Jobs;
using Microsoft.Extensions.Hosting;

namespace Hrm.Worker;

/// <summary>Джоби реєструються завжди; кожна на кожному тіку перевіряє свій тогл.</summary>
internal sealed class RecurringJobsRegistrar(IRecurringJobManager jobs) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        jobs.AddOrUpdate<OutboxDispatchJob>("outbox-dispatch", j => j.Run(CancellationToken.None), Cron.Minutely());
        jobs.AddOrUpdate<EmailSendJob>("email-send", j => j.Run(CancellationToken.None), Cron.Minutely());
        jobs.AddOrUpdate<TelegramJob>("telegram", j => j.Run(CancellationToken.None), Cron.Minutely());
        // Щогодини (о :20): прострочені ключі ідемпотентності POST (ADR-0019).
        jobs.AddOrUpdate<IdempotencyPurgeJob>("platform-idempotency-purge", j => j.Run(CancellationToken.None), "20 * * * *");
        // Щодня о 08:00 за Києвом.
        var kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        jobs.AddOrUpdate<RecruitingSlaJob>("recruiting-sla", j => j.Run(CancellationToken.None), "0 8 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<RecruitingInterviewsJob>("recruiting-interviews", j => j.Run(CancellationToken.None), "*/15 * * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<RecruitingRecordingsJob>("recruiting-recordings", j => j.Run(CancellationToken.None), "5,20,35,50 * * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<RecruitingJobBoardsJob>("recruiting-job-boards", j => j.Run(CancellationToken.None), "10,25,40,55 * * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<RecruitingOffersJob>("recruiting-offers", j => j.Run(CancellationToken.None), "10 8 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<VacancyAgeJob>("vacancy-age", j => j.Run(CancellationToken.None), "5 8 * * *", new RecurringJobOptions { TimeZone = kyiv });
        // Щодня о 03:00 за Києвом: ретенція анкет кандидатів (SDR-0001, п. 8).
        jobs.AddOrUpdate<PortalRetentionJob>("portal-retention", j => j.Run(CancellationToken.None), "0 3 * * *", new RecurringJobOptions { TimeZone = kyiv });
        // AI-задачі: щохвилини оренда й строки; щодня о 03:30 ретенція.
        jobs.AddOrUpdate<AiTaskExpiryJob>("ai-task-expiry", j => j.Run(CancellationToken.None), Cron.Minutely());
        jobs.AddOrUpdate<AiRetentionJob>("ai-retention", j => j.Run(CancellationToken.None), "30 3 * * *", new RecurringJobOptions { TimeZone = kyiv });
        // Психологічна підтримка: власний outbox щохвилини, нагадування кожні 5 хвилин, ретенція о 02:30 і care-повідомлення о 02:45 за Києвом.
        jobs.AddOrUpdate<PsychOutboxJob>("psych-outbox-dispatch", j => j.Run(CancellationToken.None), Cron.Minutely());
        jobs.AddOrUpdate<PsychRemindersJob>("psych-reminders", j => j.Run(CancellationToken.None), "*/5 * * * *");
        // Групові заходи: нагадування й прострочені пропозиції листа очікування — щохвилини.
        jobs.AddOrUpdate<PsychGroupRemindersJob>("psych-group-reminders", j => j.Run(CancellationToken.None), Cron.Minutely());
        jobs.AddOrUpdate<PsychGroupOffersJob>("psych-group-offers", j => j.Run(CancellationToken.None), Cron.Minutely());
        jobs.AddOrUpdate<PsychGroupFeedbackJob>("psych-group-feedback", j => j.Run(CancellationToken.None), Cron.Minutely());
        jobs.AddOrUpdate<PsychRetentionJob>("psych-retention", j => j.Run(CancellationToken.None), "30 2 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<CareRetentionJob>("care-retention", j => j.Run(CancellationToken.None), "45 2 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<TelegramRetentionJob>("telegram-retention", j => j.Run(CancellationToken.None), "50 2 * * *", new RecurringJobOptions { TimeZone = kyiv });
        // Адаптація: щодня о 07:00 переходи й точки, о 08:10 нагадування, о 03:40 ретенція (за Києвом).
        jobs.AddOrUpdate<OnboardingDailyJob>("onboarding-daily", j => j.Run(CancellationToken.None), "0 7 * * *", new RecurringJobOptions { TimeZone = kyiv });
        // Звільнення: щогодини о :15 за Києвом — перехід настає з першим запуском після (останній день + 1) о offboarding.deactivate-at
        // (за замовчуванням 00:15), тож налаштування діє з точністю до години; збої вимкнення облікового запису повторюються щогодини.
        jobs.AddOrUpdate<OffboardingDailyJob>("offboarding-daily", j => j.Run(CancellationToken.None), "15 * * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<OnboardingRemindersJob>("onboarding-reminders", j => j.Run(CancellationToken.None), "10 8 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<OnboardingRetentionJob>("onboarding-retention", j => j.Run(CancellationToken.None), "40 3 * * *", new RecurringJobOptions { TimeZone = kyiv });
        // Відсутності (порт IAbsenceSource): синхронізація кожні 2 години за Києвом, ретенція 24 міс щодня о 03:50.
        jobs.AddOrUpdate<AbsenceSyncJob>("absence-sync", j => j.Run(CancellationToken.None), "0 */2 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<AbsenceRetentionJob>("absence-retention", j => j.Run(CancellationToken.None), "50 3 * * *", new RecurringJobOptions { TimeZone = kyiv });
        // Табель понаднормових (порт IOvertimeSource) і його ретенція: щодня о 01:20, до нічної побудови знімків HR-метрик.
        jobs.AddOrUpdate<OvertimeJob>("overtime", j => j.Run(CancellationToken.None), "20 1 * * *", new RecurringJobOptions { TimeZone = kyiv });
        // Запити керівника до HR: синхронізація з Processes кожні 5 хвилин, щоденні задачі о 07:00 за Києвом; повтор запусків BPMS кожні 5 хвилин.
        jobs.AddOrUpdate<HrRequestSyncJob>("hr-requests-sync", j => j.Run(CancellationToken.None), "*/5 * * * *");
        jobs.AddOrUpdate<HrRequestDailyJob>("hr-requests-daily", j => j.Run(CancellationToken.None), "0 7 * * *", new RecurringJobOptions { TimeZone = kyiv });
        // Кадрові строки, військовий облік і перевірка даних (за Києвом): військова синхронізація кожні 6 год, перевірка даних о 03:15,
        // ретенція о 04:10, строки й дайджест о 06:30. Кожна джоба сама перевіряє свої тогли.
        jobs.AddOrUpdate<HrMilitarySyncJob>("hr-military-sync", j => j.Run(CancellationToken.None), "0 */6 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<HrDataCheckNightlyJob>("hr-data-check-nightly", j => j.Run(CancellationToken.None), "15 3 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<HrControlRetentionJob>("hr-control-retention", j => j.Run(CancellationToken.None), "10 4 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<HrDeadlinesDailyJob>("hr-deadlines-daily", j => j.Run(CancellationToken.None), "30 6 * * *", new RecurringJobOptions { TimeZone = kyiv });
        // Кадрові події: прострочені кроки о 07:20 за Києвом (07:00 зайнято hr-requests-daily, onboarding-daily, development-triggers).
        jobs.AddOrUpdate<HrEventsDailyJob>("hr-events-daily", j => j.Run(CancellationToken.None), "20 7 * * *", new RecurringJobOptions { TimeZone = kyiv });
        // Кадрові події: синхронізація кожні 15 хв (фази requests — події для погоджених раніше запитів HR, adapters — адаптери 1С і DocNet).
        jobs.AddOrUpdate<HrEventsSyncJob>("hr-events-sync", j => j.Run(CancellationToken.None), "*/15 * * * *", new RecurringJobOptions { TimeZone = kyiv });
        // Кадрові події: нічна звірка з копією 1С о 03:25 (вільне вікно між hr-data-check-nightly о 03:15 і ai-retention о 03:30).
        jobs.AddOrUpdate<HrEventsNightlyJob>("hr-events-nightly", j => j.Run(CancellationToken.None), "25 3 * * *", new RecurringJobOptions { TimeZone = kyiv });
        // Розвиток персоналу (за Києвом): нагадування й звірка о 07:30, синхронізація кожні 15 хв, знімок LMS щогодини о :20, дайджест у понеділок о 08:00, ретенція о 04:30.
        jobs.AddOrUpdate<DevelopmentTriggersJob>("development-triggers", j => j.Run(CancellationToken.None), "0 7 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<DevelopmentDailyJob>("development-daily", j => j.Run(CancellationToken.None), "30 7 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<DevelopmentSyncJob>("development-sync", j => j.Run(CancellationToken.None), "*/15 * * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<DevelopmentLmsPullJob>("development-lms-pull", j => j.Run(CancellationToken.None), "20 * * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<DevelopmentWeeklyJob>("development-weekly", j => j.Run(CancellationToken.None), "0 8 * * 1", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<DevelopmentNeedJob>("development-need", j => j.Run(CancellationToken.None), "* * * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<DevelopmentEventsJob>("development-events", j => j.Run(CancellationToken.None), "*/5 * * * *", new RecurringJobOptions { TimeZone = kyiv });
        // Щогодини: звіт 1-го числа о 08:00 (година — у Settings), пропущений простоєм — наступної години.
        jobs.AddOrUpdate<DevelopmentMonthlyReportJob>("development-monthly-report", j => j.Run(CancellationToken.None), "0 * * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<DevelopmentRetentionJob>("development-retention", j => j.Run(CancellationToken.None), "30 4 * * *", new RecurringJobOptions { TimeZone = kyiv });
        // Ветеранський напрям (за Києвом): ретенція о 03:45, звірка з Org о 05:30, підказки з військового обліку о 06:30 (після імпорту), нагадування о 08:00.
        jobs.AddOrUpdate<VeteransRetentionJob>("veterans-retention", j => j.Run(CancellationToken.None), "45 3 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<VeteransSyncJob>("veterans-sync", j => j.Run(CancellationToken.None), "30 5 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<VeteransMilitaryLinkJob>("veterans-military-link", j => j.Run(CancellationToken.None), "30 6 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<VeteransMonitoringJob>("veterans-monitoring", j => j.Run(CancellationToken.None), "*/15 * * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<VeteransRemindersJob>("veterans-reminders", j => j.Run(CancellationToken.None), "0 8 * * *", new RecurringJobOptions { TimeZone = kyiv });
        // HR-метрики (за Києвом): знімки о 04:40 (після військової синхронізації й перевірки даних), ретенція о 05:30.
        jobs.AddOrUpdate<ReportsSnapshotJob>("reports-snapshot", j => j.Run(CancellationToken.None), "40 4 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<ReportsRetentionJob>("reports-retention", j => j.Run(CancellationToken.None), "30 5 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<CompSalarySnapshotJob>("comp-salary-snapshot", j => j.Run(CancellationToken.None), "10 4 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<CompPayrollReportJob>("comp-payroll-report", j => j.Run(CancellationToken.None), "20 4 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<CompRetentionJob>("comp-retention", j => j.Run(CancellationToken.None), "30 5 * * *", new RecurringJobOptions { TimeZone = kyiv });
        jobs.AddOrUpdate<EngagementTickJob>("engagement-tick", j => j.Run(CancellationToken.None), "*/5 * * * *");
        jobs.AddOrUpdate<ProcessSyncJob>("processes-sync", j => j.Run(CancellationToken.None), "*/5 * * * *");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
