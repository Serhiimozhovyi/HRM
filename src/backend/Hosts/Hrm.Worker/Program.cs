using Hangfire;
using Hangfire.PostgreSql;
using Hrm.Platform.Persistence;
using Hrm.Platform.Web;
using Hrm.Worker;
using Hrm.Worker.Jobs;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddHrmFiles(builder.Environment.EnvironmentName);
builder.Configuration.AddHrmKeyVault(builder.Environment);
builder.AddHrmLogging();
builder.Services.AddHrmModules(builder.Configuration);

var connectionString = builder.Configuration.GetConnectionString(DbRegistration.ConnectionStringName)
    ?? throw new InvalidOperationException("Не задано ConnectionStrings:Hrm.");
// Схему Hangfire встановлює Hrm.Migrator (власник); Worker працює роллю hrm_app без права CREATE.
builder.Services.AddHangfire(c => c
    .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
    .UseSimpleAssemblyNameTypeSerializer()
    .UseRecommendedSerializerSettings()
    .UsePostgreSqlStorage(o => o.UseNpgsqlConnection(connectionString),
        new PostgreSqlStorageOptions { SchemaName = "hangfire", PrepareSchemaIfNecessary = false }));
builder.Services.AddHangfireServer();
builder.Services.AddScoped<OutboxDispatchJob>();
builder.Services.AddScoped<EmailSendJob>();
builder.Services.AddScoped<IdempotencyPurgeJob>();
builder.Services.AddScoped<HrRequestSyncJob>();
builder.Services.AddScoped<HrRequestDailyJob>();
builder.Services.AddScoped<DevelopmentDailyJob>();
builder.Services.AddScoped<VeteransRemindersJob>();
builder.Services.AddScoped<VeteransSyncJob>();
builder.Services.AddScoped<VeteransRetentionJob>();
builder.Services.AddScoped<VeteransMilitaryLinkJob>();
builder.Services.AddScoped<VeteransMonitoringJob>();
builder.Services.AddScoped<DevelopmentSyncJob>();
builder.Services.AddScoped<DevelopmentTriggersJob>();
builder.Services.AddScoped<DevelopmentLmsPullJob>();
builder.Services.AddScoped<DevelopmentWeeklyJob>();
builder.Services.AddScoped<DevelopmentRetentionJob>();
builder.Services.AddScoped<DevelopmentEventsJob>();
builder.Services.AddScoped<DevelopmentMonthlyReportJob>();
builder.Services.AddScoped<HrMilitarySyncJob>();
builder.Services.AddScoped<HrDataCheckNightlyJob>();
builder.Services.AddScoped<HrDeadlinesDailyJob>();
builder.Services.AddScoped<HrControlRetentionJob>();
builder.Services.AddScoped<HrEventsDailyJob>();
builder.Services.AddScoped<HrEventsSyncJob>();
builder.Services.AddScoped<HrEventsNightlyJob>();
builder.Services.AddScoped<ProcessSyncJob>();
builder.Services.AddScoped<ReportsSnapshotJob>();
builder.Services.AddScoped<ReportsRetentionJob>();
builder.Services.AddScoped<CompSalarySnapshotJob>();
builder.Services.AddScoped<CompRetentionJob>();
builder.Services.AddScoped<EngagementTickJob>();
builder.Services.AddScoped<RecruitingSlaJob>();
builder.Services.AddScoped<RecruitingRecordingsJob>();
builder.Services.AddScoped<RecruitingJobBoardsJob>();
builder.Services.AddScoped<RecruitingOffersJob>();
builder.Services.AddScoped<VacancyAgeJob>();
builder.Services.AddScoped<PortalRetentionJob>();
builder.Services.AddScoped<PsychOutboxJob>();
builder.Services.AddScoped<PsychRemindersJob>();
builder.Services.AddScoped<PsychGroupRemindersJob>();
builder.Services.AddScoped<PsychGroupOffersJob>();
builder.Services.AddScoped<PsychRetentionJob>();
builder.Services.AddScoped<PsychGroupFeedbackJob>();
builder.Services.AddScoped<CareRetentionJob>();
builder.Services.AddScoped<OnboardingDailyJob>();
builder.Services.AddScoped<OnboardingRemindersJob>();
builder.Services.AddScoped<OnboardingRetentionJob>();
builder.Services.AddScoped<AbsenceSyncJob>();
builder.Services.AddScoped<AbsenceRetentionJob>();
builder.Services.AddScoped<OvertimeJob>();
builder.Services.AddHostedService<RecurringJobsRegistrar>();

await builder.Build().RunAsync();
