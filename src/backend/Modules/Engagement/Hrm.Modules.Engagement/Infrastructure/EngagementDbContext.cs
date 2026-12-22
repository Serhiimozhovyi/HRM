using Hrm.Modules.Engagement.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Engagement.Infrastructure;

/// <summary>
/// Схема <c>engage</c> (ADR-0040). У <c>audit.change_log</c> ідуть опитування, заходи й КРІ. Запрошення, голоси й коментарі не йдуть: журнал зв'язав би людину з
/// відповіддю. Особистий календар теж не йде: його бачить лише власник.
/// </summary>
public sealed class EngagementDbContext(DbContextOptions<EngagementDbContext> options) : HrmDbContext(options, "engage")
{
    public DbSet<EnpsSurvey> Surveys => Set<EnpsSurvey>();
    public DbSet<EnpsInvite> Invites => Set<EnpsInvite>();
    public DbSet<EnpsVote> Votes => Set<EnpsVote>();
    public DbSet<EnpsResult> Results => Set<EnpsResult>();
    public DbSet<EnpsComment> Comments => Set<EnpsComment>();
    public DbSet<PlanAction> PlanActions => Set<PlanAction>();
    public DbSet<KpiGoal> KpiGoals => Set<KpiGoal>();
    public DbSet<AgendaItem> Agenda => Set<AgendaItem>();

    public override bool ShouldAudit(EntityEntry entry) => entry.Entity is EnpsSurvey or PlanAction or KpiGoal;

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EnpsSurvey>(b =>
        {
            b.ToTable("enps_survey");
            b.Property(x => x.Title).HasMaxLength(EnpsSurvey.TitleMax);
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasIndex(x => new { x.Status, x.EndsOn });
        });
        modelBuilder.Entity<EnpsInvite>(b =>
        {
            b.ToTable("enps_invite");
            // Запрошення видаляються при завершенні, тож унікальність за особою = одне активне опитування на людину.
            b.HasIndex(x => x.PersonId).IsUnique();
            b.HasIndex(x => x.SurveyId);
            b.HasOne<EnpsSurvey>().WithMany().HasForeignKey(x => x.SurveyId);
        });
        modelBuilder.Entity<EnpsVote>(b =>
        {
            b.ToTable("enps_vote");
            b.HasOne<EnpsSurvey>().WithMany().HasForeignKey(x => x.SurveyId);
        });
        modelBuilder.Entity<EnpsResult>(b =>
        {
            b.ToTable("enps_result");
            b.Property(x => x.Name).HasMaxLength(300);
            b.HasIndex(x => new { x.SurveyId, x.DepartmentId }).IsUnique().AreNullsDistinct(false);
            b.HasOne<EnpsSurvey>().WithMany().HasForeignKey(x => x.SurveyId);
        });
        modelBuilder.Entity<EnpsComment>(b =>
        {
            b.ToTable("enps_comment");
            b.HasOne<EnpsSurvey>().WithMany().HasForeignKey(x => x.SurveyId);
        });
        modelBuilder.Entity<PlanAction>(b =>
        {
            b.ToTable("plan_action");
            b.Property(x => x.Title).HasMaxLength(PlanAction.TitleMax);
            b.Property(x => x.Details).HasMaxLength(PlanAction.DetailsMax);
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasIndex(x => new { x.DepartmentId, x.DueOn });
        });
        modelBuilder.Entity<KpiGoal>(b =>
        {
            b.ToTable("kpi_goal");
            b.Property(x => x.Title).HasMaxLength(KpiGoal.TitleMax);
            b.Property(x => x.Unit).HasMaxLength(KpiGoal.UnitMax);
            b.Property(x => x.Direction).HasMaxLength(8);
            b.Property(x => x.Note).HasMaxLength(KpiGoal.NoteMax);
            b.Property(x => x.Target).HasPrecision(18, 2);
            b.Property(x => x.Actual).HasPrecision(18, 2);
            b.HasIndex(x => new { x.Year, x.DepartmentId, x.PositionId, x.Title }).IsUnique();
        });
        modelBuilder.Entity<AgendaItem>(b =>
        {
            b.ToTable("agenda_item");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.Property(x => x.Title).HasMaxLength(AgendaItem.TitleMax);
            b.Property(x => x.Place).HasMaxLength(AgendaItem.PlaceMax);
            b.HasIndex(x => new { x.UserId, x.StartsAt });
            b.HasIndex(x => x.RemindAt).HasFilter("remind_at is not null");
        });
    }
}

public sealed class EngagementDbContextFactory : IDesignTimeDbContextFactory<EngagementDbContext>
{
    public EngagementDbContext CreateDbContext(string[] args) => new(DesignTime.Options<EngagementDbContext>("engage"));
}
