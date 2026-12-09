using Hrm.Modules.Recruiting.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Recruiting.Infrastructure;

public sealed class RecruitingDbContext(DbContextOptions<RecruitingDbContext> options) : HrmDbContext(options, "recruit")
{
    public DbSet<Requisition> Requisitions => Set<Requisition>();
    public DbSet<Vacancy> Vacancies => Set<Vacancy>();
    public DbSet<PipelineStage> Stages => Set<PipelineStage>();
    public DbSet<CandidateSource> Sources => Set<CandidateSource>();
    public DbSet<Candidate> Candidates => Set<Candidate>();
    public DbSet<CandidateIdentity> CandidateIdentities => Set<CandidateIdentity>();
    public DbSet<CandidateFile> CandidateFiles => Set<CandidateFile>();
    public DbSet<JobApplication> Applications => Set<JobApplication>();
    public DbSet<StageTransition> Transitions => Set<StageTransition>();
    public DbSet<Scorecard> Scorecards => Set<Scorecard>();
    public DbSet<ApplicationComment> Comments => Set<ApplicationComment>();
    public DbSet<ManagerDecision> Decisions => Set<ManagerDecision>();
    public DbSet<VacancyPublication> Publications => Set<VacancyPublication>();
    public DbSet<SecurityCheck> SecurityChecks => Set<SecurityCheck>();
    public DbSet<CandidateProfile> CandidateProfiles => Set<CandidateProfile>();
    public DbSet<InterviewQuestionSet> QuestionSets => Set<InterviewQuestionSet>();
    public DbSet<AiSuggestionDecision> AiDecisions => Set<AiSuggestionDecision>();

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        // Триграмний пошук дублікатів за ПІБ (БВ-9): розширення створює міграція.
        modelBuilder.HasPostgresExtension("pg_trgm");

        modelBuilder.Entity<Requisition>(b =>
        {
            b.ToTable("requisition");
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.PositionName).HasMaxLength(300);
            b.Property(x => x.DepartmentName).HasMaxLength(300);
            b.Property(x => x.ManagerName).HasMaxLength(300);
            b.Property(x => x.Salary).HasPrecision(12, 2);
            b.Property(x => x.FieldsJson).HasColumnName("fields").HasColumnType("jsonb");
            b.Property(x => x.DecisionComment).HasMaxLength(2000);
            b.HasIndex(x => x.DepartmentId);
        });
        modelBuilder.Entity<Vacancy>(b =>
        {
            b.ToTable("vacancy");
            b.Property(x => x.Title).HasMaxLength(300);
            b.Property(x => x.DepartmentName).HasMaxLength(300);
            b.Property(x => x.Salary).HasPrecision(12, 2);
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasOne<Requisition>().WithMany().HasForeignKey(x => x.RequisitionId);
            b.HasIndex(x => x.RequisitionId).IsUnique();
            b.HasIndex(x => x.DepartmentId);
        });

        modelBuilder.Entity<PipelineStage>(b =>
        {
            b.ToTable("pipeline_stage");
            b.Property(x => x.Code).HasMaxLength(50);
            b.Property(x => x.Name).HasMaxLength(200);
            b.Property(x => x.CandidateTemplate).HasMaxLength(100);
            b.HasIndex(x => x.Code).IsUnique();
        });
        modelBuilder.Entity<CandidateSource>(b =>
        {
            b.ToTable("candidate_source");
            b.Property(x => x.Code).HasMaxLength(50);
            b.Property(x => x.Name).HasMaxLength(200);
            b.HasIndex(x => x.Code).IsUnique();
        });
        modelBuilder.Entity<Candidate>(b =>
        {
            b.ToTable("candidate");
            b.Property(x => x.FullName).HasMaxLength(300);
            b.Property(x => x.Email).HasMaxLength(300);
            b.Property(x => x.City).HasMaxLength(100);
            b.HasOne<CandidateSource>().WithMany().HasForeignKey(x => x.SourceId);
            b.HasOne<Candidate>().WithMany().HasForeignKey(x => x.MergedIntoId);
            b.HasIndex(x => x.MergedIntoId);
        });
        modelBuilder.Entity<CandidateIdentity>(b =>
        {
            b.ToTable("candidate_identity");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.Property(x => x.Value).HasMaxLength(400);
            b.HasOne<Candidate>().WithMany().HasForeignKey(x => x.CandidateId);
            b.HasIndex(x => x.CandidateId);
            // Email і телефон унікальні серед усіх кандидатів; ПІБ — ні (однофамільці).
            b.HasIndex(x => new { x.Kind, x.Value }).IsUnique().HasFilter("kind in ('email', 'phone')")
                .HasDatabaseName("ux_candidate_identity_email_phone");
            b.HasIndex(x => x.Value).HasMethod("gin").HasOperators("gin_trgm_ops").HasFilter("kind = 'name'")
                .HasDatabaseName("ix_candidate_identity_name_trgm");
        });
        modelBuilder.Entity<CandidateFile>(b =>
        {
            b.ToTable("candidate_file");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.HasOne<Candidate>().WithMany().HasForeignKey(x => x.CandidateId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.CandidateId);
            b.HasIndex(x => x.FileId).IsUnique();
        });
        modelBuilder.Entity<JobApplication>(b =>
        {
            b.ToTable("application");
            b.Property(x => x.StageCode).HasMaxLength(50);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.RejectReason).HasMaxLength(1000);
            // Заявки не видаляються каскадом: видалення кандидата чи вакансії з історією блокується.
            b.HasOne<Candidate>().WithMany().HasForeignKey(x => x.CandidateId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Vacancy>().WithMany().HasForeignKey(x => x.VacancyId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.CandidateId, x.VacancyId }).IsUnique();
            b.HasIndex(x => new { x.VacancyId, x.StageCode });
            b.HasIndex(x => x.DepartmentId);
            b.Property(x => x.ShortlistSource).HasMaxLength(16);
            b.HasIndex(x => x.VacancyId).HasFilter("shortlisted_at is not null").HasDatabaseName("ix_application_shortlist");
            b.HasIndex(x => x.SlaDueAt).HasFilter("status = 'Active' and sla_notified_at is null")
                .HasDatabaseName("ix_application_sla_pending");
        });
        modelBuilder.Entity<StageTransition>(b =>
        {
            b.ToTable("stage_transition");
            b.Property(x => x.FromStage).HasMaxLength(50);
            b.Property(x => x.ToStage).HasMaxLength(50);
            b.Property(x => x.Comment).HasMaxLength(2000);
            b.HasOne<JobApplication>().WithMany().HasForeignKey(x => x.ApplicationId);
            b.HasIndex(x => new { x.ApplicationId, x.ChangedAt });
        });
        modelBuilder.Entity<Scorecard>(b =>
        {
            b.ToTable("scorecard");
            b.Property(x => x.StageCode).HasMaxLength(50);
            b.Property(x => x.ScoresJson).HasColumnName("scores").HasColumnType("jsonb");
            b.Property(x => x.Recommendation).HasMaxLength(16);
            b.Property(x => x.Comment).HasMaxLength(2000);
            b.HasOne<JobApplication>().WithMany().HasForeignKey(x => x.ApplicationId);
            b.HasIndex(x => x.ApplicationId);
        });
        modelBuilder.Entity<ApplicationComment>(b =>
        {
            b.ToTable("application_comment");
            b.Property(x => x.Text).HasMaxLength(4000);
            b.HasOne<JobApplication>().WithMany().HasForeignKey(x => x.ApplicationId);
            b.HasIndex(x => x.ApplicationId);
        });
        modelBuilder.Entity<ManagerDecision>(b =>
        {
            b.ToTable("manager_decision");
            b.Property(x => x.Decision).HasMaxLength(16);
            b.Property(x => x.Comment).HasMaxLength(2000);
            b.HasOne<JobApplication>().WithMany().HasForeignKey(x => x.ApplicationId);
            b.HasIndex(x => x.ApplicationId);
        });
        modelBuilder.Entity<SecurityCheck>(b =>
        {
            b.ToTable("security_check");
            b.Property(x => x.Conclusion).HasMaxLength(20);
            b.Property(x => x.Comment).HasMaxLength(2000);
            b.HasOne<JobApplication>().WithMany().HasForeignKey(x => x.ApplicationId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.ApplicationId);
        });
        modelBuilder.Entity<CandidateProfile>(b =>
        {
            b.ToTable("candidate_profile");
            b.Property(x => x.Summary).HasMaxLength(4000);
            b.Property(x => x.TotalExperienceYears).HasPrecision(4, 1);
            b.Property(x => x.LanguagesJson).HasColumnName("languages").HasColumnType("jsonb");
            b.Property(x => x.ExperienceJson).HasColumnName("experience").HasColumnType("jsonb");
            b.Property(x => x.EducationJson).HasColumnName("education").HasColumnType("jsonb");
            b.Property(x => x.Source).HasMaxLength(16);
            b.Property(x => x.Model).HasMaxLength(100);
            b.HasOne<Candidate>().WithMany().HasForeignKey(x => x.CandidateId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.CandidateId).IsUnique();
        });
        modelBuilder.Entity<InterviewQuestionSet>(b =>
        {
            b.ToTable("interview_question_set");
            b.Property(x => x.QuestionsJson).HasColumnName("questions").HasColumnType("jsonb");
            b.Property(x => x.CriteriaJson).HasColumnName("criteria").HasColumnType("jsonb");
            b.Property(x => x.Source).HasMaxLength(16);
            b.Property(x => x.Model).HasMaxLength(100);
            b.HasOne<Vacancy>().WithMany().HasForeignKey(x => x.VacancyId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<JobApplication>().WithMany().HasForeignKey(x => x.ApplicationId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.VacancyId, x.ApplicationId }).IsUnique().AreNullsDistinct(false);
        });
        modelBuilder.Entity<AiSuggestionDecision>(b =>
        {
            b.ToTable("ai_suggestion_decision");
            b.Property(x => x.ItemKind).HasMaxLength(20);
            b.Property(x => x.ItemKey).HasMaxLength(100);
            b.Property(x => x.Decision).HasMaxLength(16);
            b.HasIndex(x => new { x.AiTaskId, x.ItemKind, x.ItemKey }).IsUnique();
        });
        modelBuilder.Entity<VacancyPublication>(b =>
        {
            b.ToTable("vacancy_publication");
            b.Property(x => x.Site).HasMaxLength(100);
            b.Property(x => x.Url).HasMaxLength(1000);
            b.HasOne<Vacancy>().WithMany().HasForeignKey(x => x.VacancyId);
            b.HasIndex(x => x.VacancyId);
        });
    }
}

public sealed class RecruitingDbContextFactory : IDesignTimeDbContextFactory<RecruitingDbContext>
{
    public RecruitingDbContext CreateDbContext(string[] args) => new(DesignTime.Options<RecruitingDbContext>("recruit"));
}
