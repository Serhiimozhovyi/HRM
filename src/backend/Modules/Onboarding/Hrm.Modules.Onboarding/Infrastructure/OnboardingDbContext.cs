using Hrm.Modules.Onboarding.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Onboarding.Infrastructure;

public sealed class OnboardingDbContext(DbContextOptions<OnboardingDbContext> options) : HrmDbContext(options, "onboard")
{
    public DbSet<ChecklistTemplate> Templates => Set<ChecklistTemplate>();
    public DbSet<ChecklistItem> Items => Set<ChecklistItem>();
    public DbSet<CheckpointDefinition> CheckpointDefinitions => Set<CheckpointDefinition>();
    public DbSet<FormTemplate> Forms => Set<FormTemplate>();
    public DbSet<OnboardingCase> Cases => Set<OnboardingCase>();
    public DbSet<CaseTask> Tasks => Set<CaseTask>();
    public DbSet<Checkpoint> Checkpoints => Set<Checkpoint>();
    public DbSet<FormResponse> Responses => Set<FormResponse>();
    public DbSet<ProbationDecision> Decisions => Set<ProbationDecision>();
    public DbSet<AutomationExclusion> AutomationExclusions => Set<AutomationExclusion>();
    public DbSet<CaseEvent> Events => Set<CaseEvent>();
    public DbSet<ExitCase> ExitCases => Set<ExitCase>();
    public DbSet<ExitTask> ExitTasks => Set<ExitTask>();
    public DbSet<ExitInterview> ExitInterviews => Set<ExitInterview>();
    public DbSet<ExitCaseEvent> ExitEvents => Set<ExitCaseEvent>();
    public DbSet<TemplateProposal> TemplateProposals => Set<TemplateProposal>();
    public DbSet<LeaveIntent> LeaveIntents => Set<LeaveIntent>();
    public DbSet<ReasonDefinition> Reasons => Set<ReasonDefinition>();

    /// <summary>Звернення про намір звільнитися не йде в <c>audit.change_log</c>: журнал читають ті, хто не має про нього знати (ADR-0041).</summary>
    public override bool ShouldAudit(EntityEntry entry) => entry.Entity is not LeaveIntent && base.ShouldAudit(entry);

    /// <summary>Примушує UPDATE з перевіркою xmin, навіть якщо полів не змінено (паралельні зміни справи конфліктують).</summary>
    public void Touch(Hrm.Platform.Domain.Entity entity) =>
        Entry(entity).Property(nameof(Hrm.Platform.Domain.Entity.UpdatedAt)).IsModified = true;

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ChecklistTemplate>(b =>
        {
            b.ToTable("checklist_template");
            b.Property(x => x.Name).HasMaxLength(200);
            b.Property(x => x.PositionName).HasMaxLength(300);
            b.Property(x => x.Process).HasMaxLength(16);
            // Один активний шаблон на (процес, посада, підрозділ); NULL вважаються рівними, тож «за замовчуванням» теж один у межах процесу.
            b.HasIndex(x => new { x.Process, x.PositionId, x.DepartmentId }).IsUnique().AreNullsDistinct(false).HasFilter("active");
        });
        modelBuilder.Entity<ChecklistItem>(b =>
        {
            b.ToTable("checklist_item");
            b.Property(x => x.Phase).HasMaxLength(16);
            b.Property(x => x.Category).HasMaxLength(16);
            b.Property(x => x.Title).HasMaxLength(300);
            b.Property(x => x.Description).HasMaxLength(2000);
            b.Property(x => x.AssigneeKind).HasMaxLength(16);
            b.Property(x => x.AssigneeRole).HasMaxLength(64);
            b.Property(x => x.Process).HasMaxLength(16);
            b.HasOne<ChecklistTemplate>().WithMany().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.TemplateId);
        });
        modelBuilder.Entity<CheckpointDefinition>(b =>
        {
            b.ToTable("checkpoint_definition");
            b.Property(x => x.Title).HasMaxLength(200);
            b.Property(x => x.MeetingWith).HasMaxLength(16);
            b.HasIndex(x => x.Day).IsUnique();
        });
        modelBuilder.Entity<FormTemplate>(b =>
        {
            b.ToTable("form_template");
            b.Property(x => x.Code).HasMaxLength(64);
            b.Property(x => x.Title).HasMaxLength(200);
            b.Property(x => x.Respondent).HasMaxLength(16);
            b.Property(x => x.QuestionsJson).HasColumnName("questions").HasColumnType("jsonb");
            b.HasIndex(x => new { x.Code, x.Version }).IsUnique();
        });
        modelBuilder.Entity<OnboardingCase>(b =>
        {
            b.ToTable("onboarding_case");
            b.Property(x => x.Source).HasMaxLength(16);
            b.Property(x => x.NewcomerName).HasMaxLength(300);
            b.Property(x => x.PersonalEmail).HasMaxLength(320);
            b.Property(x => x.WorkEmail).HasMaxLength(320);
            b.Property(x => x.WorkEmailNorm).HasMaxLength(320);
            b.Property(x => x.DepartmentName).HasMaxLength(300);
            b.Property(x => x.PositionName).HasMaxLength(300);
            b.Property(x => x.WorkAddress).HasMaxLength(500);
            b.Property(x => x.MeetBy).HasMaxLength(300);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.WelcomeFingerprint).HasMaxLength(1000);
            b.Property(x => x.CancelReason).HasMaxLength(1000);
            b.Property(x => x.DecisionRemindedDays).HasMaxLength(64);
            b.HasIndex(x => x.ApplicationId).IsUnique().HasFilter("application_id is not null");
            b.HasIndex(x => x.DepartmentId);
            b.HasIndex(x => x.Status);
            b.HasIndex(x => x.WorkEmailNorm).HasFilter("work_email_norm is not null");
            b.HasIndex(x => x.NewcomerUserId);
            b.HasIndex(x => x.ManagerUserId);
            b.HasIndex(x => x.MentorUserId);
            b.HasIndex(x => x.StartDate);
        });
        modelBuilder.Entity<CaseTask>(b =>
        {
            b.ToTable("case_task");
            b.Property(x => x.Phase).HasMaxLength(16);
            b.Property(x => x.Category).HasMaxLength(16);
            b.Property(x => x.Title).HasMaxLength(300);
            b.Property(x => x.Description).HasMaxLength(2000);
            b.Property(x => x.AssigneeKind).HasMaxLength(16);
            b.Property(x => x.AssigneeRole).HasMaxLength(64);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.Comment).HasMaxLength(2000);
            b.HasOne<OnboardingCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.CaseId);
            b.HasIndex(x => new { x.Status, x.DueDate });
            b.HasIndex(x => x.AssigneeUserId);
        });
        modelBuilder.Entity<ExitCase>(b =>
        {
            b.ToTable("exit_case");
            b.Property(x => x.Source).HasMaxLength(16);
            b.Property(x => x.LeaverName).HasMaxLength(300);
            b.Property(x => x.DepartmentName).HasMaxLength(300);
            b.Property(x => x.PositionName).HasMaxLength(300);
            b.Property(x => x.ReasonCategory).HasMaxLength(16);
            b.Property(x => x.ReasonCode).HasMaxLength(32);
            b.Property(x => x.LegalBasis).HasMaxLength(64);
            b.Property(x => x.ReasonComment).HasMaxLength(2000);
            b.Property(x => x.Rehire).HasMaxLength(8);
            b.Property(x => x.RehireComment).HasMaxLength(1000);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.CancelReason).HasMaxLength(1000);
            b.Property(x => x.AccountIssue).HasMaxLength(32);
            b.Property(x => x.SettlementRef).HasMaxLength(64);
            b.Property(x => x.ArchiveRef).HasMaxLength(64);
            // Одна активна справа на трудові відносини й на справу адаптації.
            b.HasIndex(x => x.EmploymentId).IsUnique().HasFilter("employment_id is not null and status in ('in_progress', 'separated')");
            b.HasIndex(x => x.OnboardingCaseId).IsUnique().HasFilter("onboarding_case_id is not null and status in ('in_progress', 'separated', 'closed')");
            // Один запит HR — одна справа (ідемпотентність обробника hr-requests.dismissal-approved).
            b.Property(x => x.LinkedRequestNumber).HasMaxLength(16);
            b.HasIndex(x => x.RequestId).IsUnique().HasFilter("request_id is not null");
            b.HasIndex(x => x.DepartmentId);
            b.HasIndex(x => x.Status);
            b.HasIndex(x => x.LastDay);
            b.HasIndex(x => x.ManagerUserId);
            b.HasIndex(x => x.LeaverUserId);
        });
        modelBuilder.Entity<ExitTask>(b =>
        {
            b.ToTable("exit_task");
            b.Property(x => x.Phase).HasMaxLength(16);
            b.Property(x => x.Category).HasMaxLength(16);
            b.Property(x => x.Title).HasMaxLength(300);
            b.Property(x => x.Description).HasMaxLength(2000);
            b.Property(x => x.AssigneeKind).HasMaxLength(16);
            b.Property(x => x.AssigneeRole).HasMaxLength(64);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.Comment).HasMaxLength(2000);
            b.HasOne<ExitCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.CaseId);
            b.HasIndex(x => new { x.Status, x.DueDate });
            b.HasIndex(x => x.AssigneeUserId);
        });
        modelBuilder.Entity<ExitInterview>(b =>
        {
            b.ToTable("exit_interview");
            b.Property(x => x.FormCode).HasMaxLength(64);
            b.Property(x => x.Respondent).HasMaxLength(16);
            b.Property(x => x.Mode).HasMaxLength(16);
            b.Property(x => x.AnswersJson).HasColumnName("answers").HasColumnType("jsonb");
            b.Property(x => x.Comment).HasMaxLength(2000);
            b.HasOne<ExitCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.CaseId, x.FormCode }).IsUnique();
        });
        modelBuilder.Entity<ExitCaseEvent>(b =>
        {
            b.ToTable("exit_case_event");
            b.Property(x => x.Kind).HasMaxLength(32);
            b.Property(x => x.DataJson).HasColumnName("data").HasColumnType("jsonb");
            b.HasOne<ExitCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.CaseId, x.At });
        });
        modelBuilder.Entity<ReasonDefinition>(b =>
        {
            b.ToTable("reason_definition");
            b.Property(x => x.Code).HasMaxLength(32);
            b.Property(x => x.Category).HasMaxLength(16);
            b.Property(x => x.Title).HasMaxLength(200);
            b.HasIndex(x => x.Code).IsUnique();
        });
        modelBuilder.Entity<Checkpoint>(b =>
        {
            b.ToTable("checkpoint");
            b.Property(x => x.Title).HasMaxLength(200);
            b.Property(x => x.MeetingWith).HasMaxLength(16);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.MeetingComment).HasMaxLength(1000);
            b.HasOne<OnboardingCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.CaseId);
            b.HasIndex(x => new { x.Status, x.DueDate });
        });
        modelBuilder.Entity<FormResponse>(b =>
        {
            b.ToTable("form_response");
            b.Property(x => x.FormCode).HasMaxLength(64);
            b.Property(x => x.Respondent).HasMaxLength(16);
            b.Property(x => x.AnswersJson).HasColumnName("answers").HasColumnType("jsonb");
            b.Property(x => x.Comment).HasMaxLength(2000);
            b.HasOne<Checkpoint>().WithMany().HasForeignKey(x => x.CheckpointId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.CheckpointId, x.FormCode }).IsUnique();
            b.HasIndex(x => x.CaseId);
        });
        modelBuilder.Entity<ProbationDecision>(b =>
        {
            b.ToTable("probation_decision");
            b.Property(x => x.Decision).HasMaxLength(16);
            b.Property(x => x.Comment).HasMaxLength(2000);
            b.Property(x => x.EffectsJson).HasColumnName("effects").HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
            b.HasOne<OnboardingCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.CaseId);
        });
        modelBuilder.Entity<AutomationExclusion>(b =>
        {
            b.ToTable("automation_exclusion");
            b.Property(x => x.Reason).HasMaxLength(AutomationExclusion.MaxReason);
            b.HasOne<OnboardingCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            // Діюче виключення на справу — одне.
            b.HasIndex(x => x.CaseId).IsUnique().HasFilter("resumed_at is null").HasDatabaseName("ux_automation_exclusion_active");
        });
        modelBuilder.Entity<TemplateProposal>(b =>
        {
            b.ToTable("template_proposal");
            b.Property(x => x.PositionName).HasMaxLength(300);
            b.Property(x => x.ItemsJson).HasColumnName("items").HasColumnType("jsonb");
            b.Property(x => x.Comment).HasMaxLength(1000);
            b.Property(x => x.DecisionComment).HasMaxLength(1000);
            b.Property(x => x.Status).HasMaxLength(16);
            // Нерозглянута пропозиція на посаду й підрозділ — одна.
            b.HasIndex(x => new { x.DepartmentId, x.PositionId }).IsUnique().AreNullsDistinct(false).HasFilter("status = 'pending'").HasDatabaseName("ux_template_proposal_pending");
            b.HasIndex(x => x.ProposedBy);
        });
        modelBuilder.Entity<LeaveIntent>(b =>
        {
            b.ToTable("leave_intent");
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.Outcome).HasMaxLength(16);
            // Відкрите звернення працівника — одне.
            b.HasIndex(x => x.PersonId).IsUnique().HasFilter("status in ('new', 'in_work')").HasDatabaseName("ux_leave_intent_open");
            b.HasIndex(x => new { x.DepartmentId, x.Status });
            b.HasIndex(x => x.UserId);
        });
        modelBuilder.Entity<CaseEvent>(b =>
        {
            b.ToTable("case_event");
            b.Property(x => x.Kind).HasMaxLength(32);
            b.Property(x => x.DataJson).HasColumnName("data").HasColumnType("jsonb");
            b.HasOne<OnboardingCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.CaseId, x.At });
        });
    }
}

public sealed class OnboardingDbContextFactory : IDesignTimeDbContextFactory<OnboardingDbContext>
{
    public OnboardingDbContext CreateDbContext(string[] args) => new(DesignTime.Options<OnboardingDbContext>("onboard"));
}
