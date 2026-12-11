using Hrm.Modules.Veterans.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Veterans.Infrastructure;

public sealed class VeteransDbContext(DbContextOptions<VeteransDbContext> options) : HrmDbContext(options, "veterans")
{
    public DbSet<VeteranCase> Cases => Set<VeteranCase>();
    public DbSet<SupportRequest> Requests => Set<SupportRequest>();
    public DbSet<CaseEvent> Events => Set<CaseEvent>();
    public DbSet<ReminderStep> ReminderSteps => Set<ReminderStep>();
    public DbSet<MilitarySuggestion> Suggestions => Set<MilitarySuggestion>();
    public DbSet<FeedState> FeedStates => Set<FeedState>();
    public DbSet<MonitoringSource> Sources => Set<MonitoringSource>();
    public DbSet<MonitoringRun> Runs => Set<MonitoringRun>();
    public DbSet<FoundItem> FoundItems => Set<FoundItem>();
    public DbSet<Post> Posts => Set<Post>();
    public DbSet<PostEvent> PostEvents => Set<PostEvent>();
    public DbSet<Publication> Publications => Set<Publication>();

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.HasSequence<long>("case_code");
        modelBuilder.HasSequence<long>("request_number");

        modelBuilder.Entity<VeteranCase>(b =>
        {
            b.ToTable("veteran_case");
            b.Property(x => x.Code).HasDefaultValueSql("nextval('veterans.case_code')").ValueGeneratedOnAdd();
            b.Property(x => x.Category).HasMaxLength(16);
            b.Property(x => x.Stage).HasMaxLength(16);
            b.Property(x => x.CloseReason).HasMaxLength(16);
            b.Property(x => x.PreferredContact).HasMaxLength(16);
            b.Property(x => x.DeliveryEmail).HasMaxLength(1000);
            b.Property(x => x.Source).HasMaxLength(24);
            b.HasIndex(x => x.Code).IsUnique();
            // Одна активна картка на особу; закрита не заважає створити нову.
            b.HasIndex(x => x.PersonId).IsUnique().HasFilter("stage <> 'closed'");
            b.HasIndex(x => new { x.DepartmentId, x.Stage });
            b.HasIndex(x => new { x.CoordinatorUserId, x.Stage });
            b.HasIndex(x => x.ClosedOn);
        });
        modelBuilder.Entity<SupportRequest>(b =>
        {
            b.ToTable("support_request");
            b.Property(x => x.Number).HasDefaultValueSql("nextval('veterans.request_number')").ValueGeneratedOnAdd();
            b.Property(x => x.Topic).HasMaxLength(24);
            b.Property(x => x.Title).HasMaxLength(2000);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.Outcome).HasMaxLength(16);
            b.Property(x => x.NextActionText).HasMaxLength(4000);
            b.Property(x => x.NextActionAssigneeLabel).HasMaxLength(1000);
            b.Property(x => x.CreatedWithKey).HasMaxLength(64);
            b.HasOne<VeteranCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.Number).IsUnique();
            // Природний захист повтору створення (ADR-0019, п. 7): той самий Idempotency-Key у межах картки не створює другий запит.
            b.HasIndex(x => new { x.CaseId, x.CreatedWithKey }).IsUnique().HasFilter("created_with_key is not null");
            b.HasIndex(x => new { x.CaseId, x.Status });
            b.HasIndex(x => x.NextActionDueOn).HasFilter("status in ('new','in_progress','waiting')");
            b.HasIndex(x => x.NextActionAssigneeUserId).HasFilter("next_action_assignee_user_id is not null");
        });
        modelBuilder.Entity<CaseEvent>(b =>
        {
            b.ToTable("case_event");
            b.Property(x => x.Kind).HasMaxLength(32);
            b.Property(x => x.CreatedWithKey).HasMaxLength(64);
            b.HasOne<VeteranCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.CaseId, x.At, x.Id });
            b.HasIndex(x => new { x.CaseId, x.CreatedWithKey }).IsUnique().HasFilter("created_with_key is not null");
        });
        modelBuilder.Entity<ReminderStep>(b =>
        {
            b.ToTable("reminder_step");
            b.Property(x => x.SubjectKey).HasMaxLength(64);
            b.Property(x => x.Kind).HasMaxLength(16);
            b.HasIndex(x => new { x.SubjectKey, x.Kind, x.DueOn }).IsUnique();
        });
        // PR 2 (ADR-0020): підказки з військового обліку й курсор стрічки HR Admin.
        modelBuilder.Entity<MilitarySuggestion>(b =>
        {
            b.ToTable("military_suggestion");
            b.Property(x => x.Kind).HasMaxLength(24);
            b.Property(x => x.Change).HasMaxLength(16);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.DismissReason).HasMaxLength(16);
            // Повторний запуск джоби (чи паралельний) не дублює підказку однієї зміни.
            b.HasIndex(x => x.FeedChangeId).IsUnique();
            b.HasIndex(x => new { x.Status, x.DepartmentId });
            b.HasIndex(x => new { x.PersonId, x.Status });
            b.HasIndex(x => x.HandledAt).HasFilter("status <> 'open'");
            b.HasOne<VeteranCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<FeedState>(b =>
        {
            b.ToTable("feed_state");
            b.Property(x => x.Key).HasMaxLength(32);
            b.Property(x => x.Cursor).HasMaxLength(500);
            b.HasIndex(x => x.Key).IsUnique();
        });
        // PR 3: AI-моніторинг і дописи (публічний вміст, без ПД).
        modelBuilder.Entity<MonitoringSource>(b =>
        {
            b.ToTable("source");
            b.Property(x => x.Name).HasMaxLength(MonitoringRules.SourceNameMax);
            b.Property(x => x.Url).HasMaxLength(MonitoringRules.UrlMax);
            b.Property(x => x.Kind).HasMaxLength(16);
            b.Property(x => x.LastStatus).HasMaxLength(16);
            b.Property(x => x.LastNote).HasMaxLength(MonitoringRules.NoteMax);
            b.HasIndex(x => x.Active);
        });
        modelBuilder.Entity<MonitoringRun>(b =>
        {
            b.ToTable("monitoring_run");
            b.Property(x => x.Trigger).HasMaxLength(16);
            b.Property(x => x.Status).HasMaxLength(16);
            // Один запуск за розкладом на день: друга джоба (паралельний Worker) упирається в ключ.
            b.HasIndex(x => x.RunOn).IsUnique().HasFilter("trigger = 'schedule'").HasDatabaseName("ux_monitoring_run_schedule_day");
            b.HasIndex(x => x.AiTaskId);
            b.HasIndex(x => new { x.Status, x.CreatedAt });
        });
        modelBuilder.Entity<FoundItem>(b =>
        {
            b.ToTable("found_item");
            b.Property(x => x.Url).HasMaxLength(MonitoringRules.UrlMax);
            b.Property(x => x.UrlHash).HasMaxLength(64);
            b.Property(x => x.Title).HasMaxLength(MonitoringRules.TitleMax);
            b.Property(x => x.Audience).HasMaxLength(16);
            b.Property(x => x.Category).HasMaxLength(32);
            b.Property(x => x.Value).HasMaxLength(16);
            b.HasIndex(x => x.UrlHash).IsUnique();
            b.HasIndex(x => x.FoundAt);
            b.HasOne<MonitoringSource>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<Post>(b =>
        {
            b.ToTable("post");
            b.Property(x => x.Audience).HasMaxLength(16);
            b.Property(x => x.Category).HasMaxLength(32);
            b.Property(x => x.Title).HasMaxLength(MonitoringRules.TitleMax);
            b.Property(x => x.WhatHappened).HasMaxLength(MonitoringRules.WhatHappenedMax);
            b.Property(x => x.ForWhom).HasMaxLength(MonitoringRules.ForWhomMax);
            b.Property(x => x.WhatYouGet).HasMaxLength(MonitoringRules.WhatYouGetMax);
            b.Property(x => x.WhatToDo).HasMaxLength(MonitoringRules.WhatToDoMax);
            b.Property(x => x.Deadlines).HasMaxLength(MonitoringRules.DeadlinesMax);
            b.Property(x => x.SourceUrl).HasMaxLength(MonitoringRules.UrlMax);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.Origin).HasMaxLength(16);
            b.Property(x => x.Model).HasMaxLength(100);
            b.Property(x => x.RejectReason).HasMaxLength(MonitoringRules.RejectReasonMax);
            b.HasIndex(x => new { x.Status, x.CreatedAt });
            b.HasIndex(x => x.FoundItemId);
            b.HasOne<FoundItem>().WithMany().HasForeignKey(x => x.FoundItemId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<PostEvent>(b =>
        {
            b.ToTable("post_event");
            b.Property(x => x.Kind).HasMaxLength(32);
            b.Property(x => x.Channel).HasMaxLength(16);
            b.HasIndex(x => new { x.PostId, x.At });
            b.HasOne<Post>().WithMany().HasForeignKey(x => x.PostId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<Publication>(b =>
        {
            b.ToTable("publication");
            b.Property(x => x.Channel).HasMaxLength(16);
            b.Property(x => x.Adapter).HasMaxLength(16);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.ExternalUrl).HasMaxLength(MonitoringRules.UrlMax);
            b.Property(x => x.FailureReason).HasMaxLength(64);
            b.HasIndex(x => new { x.PostId, x.Channel }).IsUnique();
            b.HasOne<Post>().WithMany().HasForeignKey(x => x.PostId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}

public sealed class VeteransDbContextFactory : IDesignTimeDbContextFactory<VeteransDbContext>
{
    public VeteransDbContext CreateDbContext(string[] args) => new(DesignTime.Options<VeteransDbContext>("veterans"));
}
