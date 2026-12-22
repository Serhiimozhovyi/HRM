using Hrm.Modules.Recruiting.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Recruiting.Infrastructure;

public sealed class RecruitingDbContext(DbContextOptions<RecruitingDbContext> options) : HrmDbContext(options, "recruit")
{
    public DbSet<Requisition> Requisitions => Set<Requisition>();
    public DbSet<RequisitionVersion> RequisitionVersions => Set<RequisitionVersion>();
    public DbSet<RequisitionTemplate> RequisitionTemplates => Set<RequisitionTemplate>();
    public DbSet<Vacancy> Vacancies => Set<Vacancy>();
    public DbSet<PipelineStage> Stages => Set<PipelineStage>();
    public DbSet<CandidateSource> Sources => Set<CandidateSource>();
    public DbSet<Candidate> Candidates => Set<Candidate>();
    public DbSet<CandidateIdentity> CandidateIdentities => Set<CandidateIdentity>();
    public DbSet<CandidateFile> CandidateFiles => Set<CandidateFile>();
    public DbSet<JobApplication> Applications => Set<JobApplication>();
    public DbSet<StageTransition> Transitions => Set<StageTransition>();
    public DbSet<Interview> Interviews => Set<Interview>();
    public DbSet<InterviewParticipant> InterviewParticipants => Set<InterviewParticipant>();
    public DbSet<InterviewRecording> InterviewRecordings => Set<InterviewRecording>();
    public DbSet<Scorecard> Scorecards => Set<Scorecard>();
    public DbSet<ApplicationComment> Comments => Set<ApplicationComment>();
    public DbSet<ManagerDecision> Decisions => Set<ManagerDecision>();
    public DbSet<VacancyPublication> Publications => Set<VacancyPublication>();
    public DbSet<SecurityCheck> SecurityChecks => Set<SecurityCheck>();
    public DbSet<Offer> Offers => Set<Offer>();
    public DbSet<OfferApprovalStep> OfferSteps => Set<OfferApprovalStep>();
    public DbSet<OfferDepartmentRule> OfferRules => Set<OfferDepartmentRule>();
    public DbSet<CandidateProfile> CandidateProfiles => Set<CandidateProfile>();
    public DbSet<InterviewQuestionSet> QuestionSets => Set<InterviewQuestionSet>();
    public DbSet<AiSuggestionDecision> AiDecisions => Set<AiSuggestionDecision>();
    public DbSet<SavedView> SavedViews => Set<SavedView>();
    public DbSet<BulkOperation> BulkOperations => Set<BulkOperation>();
    public DbSet<ReserveEntry> ReserveEntries => Set<ReserveEntry>();

    public const string CandidateNumberSequence = "candidate_number";
    public const string ApplicationNumberSequence = "application_number";

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        // Триграмний пошук дублікатів за ПІБ (БВ-9): розширення створює міграція.
        modelBuilder.HasPostgresExtension("pg_trgm");
        modelBuilder.HasSequence<long>(CandidateNumberSequence);
        modelBuilder.HasSequence<long>(ApplicationNumberSequence);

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
            b.Property(x => x.AdvertSalaryMin).HasPrecision(12, 2);
            b.Property(x => x.AdvertSalaryMax).HasPrecision(12, 2);
            b.Property(x => x.AdvertSalaryNote).HasMaxLength(200);
            b.HasIndex(x => x.DepartmentId);
        });
        modelBuilder.Entity<RequisitionVersion>(b =>
        {
            b.ToTable("requisition_version");
            b.Property(x => x.FieldsJson).HasColumnName("fields").HasColumnType("jsonb");
            b.HasOne<Requisition>().WithMany().HasForeignKey(x => x.RequisitionId);
            b.HasIndex(x => new { x.RequisitionId, x.Number }).IsUnique();
        });
        modelBuilder.Entity<RequisitionTemplate>(b =>
        {
            b.ToTable("requisition_template");
            b.Property(x => x.Name).HasMaxLength(200);
            b.Property(x => x.FieldsJson).HasColumnName("fields").HasColumnType("jsonb");
            b.HasIndex(x => x.Name).IsUnique();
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
            b.Property(x => x.LetterTemplate).HasMaxLength(100);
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
            b.Property(x => x.Number).HasDefaultValueSql($"nextval('recruit.{CandidateNumberSequence}')").ValueGeneratedOnAdd();
            b.HasIndex(x => x.Number, "ux_candidate_number").IsUnique().HasDatabaseName("ux_candidate_number");
            // Сортування за замовчуванням і за номером у списку (без об'єднаних). Індекс за ПІБ з ICU-колацією
            // (ix_candidate_live_name) створює міграція SQL-ом: колація залежить від кластера.
            b.HasIndex(x => x.Id, "ix_candidate_live_id").IsDescending().HasFilter("merged_into_id is null").HasDatabaseName("ix_candidate_live_id");
            b.HasIndex(x => x.ReserveSince).HasFilter("reserve_since is not null").HasDatabaseName("ix_candidate_reserve");
            b.HasIndex(x => x.Number, "ix_candidate_live_number").HasFilter("merged_into_id is null").HasDatabaseName("ix_candidate_live_number");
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
            b.HasIndex(x => x.Value, "ix_candidate_identity_name_trgm").HasMethod("gin").HasOperators("gin_trgm_ops").HasFilter("kind = 'name'").HasDatabaseName("ix_candidate_identity_name_trgm");
            // Пошук за частиною телефону й email (LIKE '%…%').
            b.HasIndex(x => x.Value, "ix_candidate_identity_contact_trgm").HasMethod("gin").HasOperators("gin_trgm_ops").HasFilter("kind in ('email', 'phone')").HasDatabaseName("ix_candidate_identity_contact_trgm");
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
            b.Property(x => x.Number).HasDefaultValueSql($"nextval('recruit.{ApplicationNumberSequence}')").ValueGeneratedOnAdd();
            b.HasIndex(x => x.Number).IsUnique().HasDatabaseName("ux_application_number");
            // Область видимості, nextDueAt й фільтри рівня найму (TDD «API для інтерфейсу найму»).
            b.HasIndex(x => new { x.CandidateId, x.SlaDueAt }).HasFilter("status = 'Active'").HasDatabaseName("ix_application_candidate_active");
            b.HasIndex(x => new { x.DepartmentId, x.CandidateId }).HasDatabaseName("ix_application_department_candidate");
            b.HasIndex(x => x.RecruiterId).HasFilter("status = 'Active'").HasDatabaseName("ix_application_recruiter");
            b.Property(x => x.ShortlistSource).HasMaxLength(16);
            b.HasIndex(x => x.VacancyId).HasFilter("shortlisted_at is not null").HasDatabaseName("ix_application_shortlist");
            b.HasIndex(x => x.SlaDueAt).HasFilter("status = 'Active' and sla_notified_at is null")
                .HasDatabaseName("ix_application_sla_pending");
            b.HasOne<BulkOperation>().WithMany().HasForeignKey(x => x.BulkOperationId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.BulkOperationId).HasFilter("bulk_operation_id is not null").HasDatabaseName("ix_application_bulk_operation");
        });
        modelBuilder.Entity<Interview>(b =>
        {
            b.ToTable("interview");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.Property(x => x.Format).HasMaxLength(16);
            b.Property(x => x.Place).HasMaxLength(500);
            b.Property(x => x.Note).HasMaxLength(2000);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.CancelReason).HasMaxLength(500);
            b.Property(x => x.CalendarEventId).HasMaxLength(500);
            b.Property(x => x.CalendarStatus).HasMaxLength(16);
            b.HasOne<JobApplication>().WithMany().HasForeignKey(x => x.ApplicationId);
            b.HasIndex(x => x.ApplicationId);
            b.HasIndex(x => x.StartsAt).HasFilter("status = 'planned'").HasDatabaseName("ix_interview_planned");
        });
        modelBuilder.Entity<InterviewParticipant>(b =>
        {
            b.ToTable("interview_participant");
            b.HasOne<Interview>().WithMany().HasForeignKey(x => x.InterviewId);
            b.HasIndex(x => new { x.InterviewId, x.UserId }).IsUnique();
            b.HasIndex(x => x.UserId);
        });
        modelBuilder.Entity<InterviewRecording>(b =>
        {
            b.ToTable("interview_recording");
            b.Property(x => x.Consent).HasMaxLength(16);
            b.Property(x => x.ConsentMethod).HasMaxLength(16);
            b.Property(x => x.FileSource).HasMaxLength(16);
            b.Property(x => x.Transcript).HasMaxLength(InterviewRecording.TranscriptMax);
            b.Property(x => x.EraseReason).HasMaxLength(16);
            b.HasOne<Interview>().WithMany().HasForeignKey(x => x.InterviewId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.InterviewId).IsUnique();
            b.HasIndex(x => x.ContentSince).HasFilter("content_since is not null").HasDatabaseName("ix_interview_recording_content");
            // Вміст є лише за чинної згоди або поки стирається.
            b.ToTable(t => t.HasCheckConstraint("ck_interview_recording_consent",
                "consent = 'given' or (file_id is null and transcript is null) or (erase_reason is not null and erased_at is null)"));
        });
        modelBuilder.Entity<StageTransition>(b =>
        {
            b.ToTable("stage_transition");
            b.Property(x => x.FromStage).HasMaxLength(50);
            b.Property(x => x.ToStage).HasMaxLength(50);
            b.Property(x => x.Comment).HasMaxLength(2000);
            b.HasOne<JobApplication>().WithMany().HasForeignKey(x => x.ApplicationId);
            b.HasIndex(x => new { x.ApplicationId, x.ChangedAt });
            b.HasOne<BulkOperation>().WithMany().HasForeignKey(x => x.BulkOperationId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.BulkOperationId).HasFilter("bulk_operation_id is not null").HasDatabaseName("ix_stage_transition_bulk_operation");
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
        modelBuilder.Entity<Offer>(b =>
        {
            b.ToTable("offer");
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.PositionName).HasMaxLength(300);
            b.Property(x => x.SalaryAmount).HasPrecision(12, 2);
            b.Property(x => x.SalaryCurrency).HasMaxLength(3);
            b.Property(x => x.Conditions).HasMaxLength(Offer.ConditionsMax);
            b.Property(x => x.DeclineReason).HasMaxLength(Offer.DeclineReasonMax);
            b.Property(x => x.DeclineKind).HasMaxLength(16);
            b.HasIndex(x => x.RespondBy).HasDatabaseName("ix_offer_awaiting").HasFilter("status = 'sent'");
            b.HasOne<JobApplication>().WithMany().HasForeignKey(x => x.ApplicationId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.ApplicationId, x.Version }).IsUnique();
            // Одна відкрита (не закрита) версія на заявку.
            b.HasIndex(x => x.ApplicationId).IsUnique().HasDatabaseName("ux_offer_application_open")
                .HasFilter("status not in ('returned', 'cancelled', 'declined', 'expired')");
            b.ToTable(t => t.HasCheckConstraint("ck_offer_probation", "probation_months is null or probation_months between 0 and 6"));
        });
        modelBuilder.Entity<OfferApprovalStep>(b =>
        {
            b.ToTable("offer_approval_step");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasOne<Offer>().WithMany().HasForeignKey(x => x.OfferId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.OfferId, x.Kind }).IsUnique();
            b.HasIndex(x => x.Kind).HasDatabaseName("ix_offer_approval_step_pending").HasFilter("status = 'pending'");
        });
        modelBuilder.Entity<OfferDepartmentRule>(b =>
        {
            b.ToTable("offer_department_rule");
            b.HasIndex(x => x.DepartmentId).IsUnique();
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
        modelBuilder.Entity<SavedView>(b =>
        {
            b.ToTable("saved_view");
            b.Property(x => x.ListKey).HasMaxLength(32);
            b.Property(x => x.Name).HasMaxLength(100);
            b.Property(x => x.FilterJson).HasColumnName("filter").HasColumnType("jsonb");
            b.Property(x => x.SortJson).HasColumnName("sort").HasColumnType("jsonb");
            b.Property(x => x.ColumnsJson).HasColumnName("columns").HasColumnType("jsonb");
            // Унікальність назви без урахування регістру — індекс за виразом lower(name) (ux_saved_view_owner_list_lower_name), який
            // EF не моделює: його створює міграція SavedViewNameIgnoreCase сирим SQL.
            b.HasIndex(x => new { x.OwnerUserId, x.ListKey }).IsUnique().HasFilter("is_default").HasDatabaseName("ux_saved_view_default");
        });
        modelBuilder.Entity<BulkOperation>(b =>
        {
            b.ToTable("bulk_operation");
            b.Property(x => x.Action).HasMaxLength(32);
            b.Property(x => x.SelectionKind).HasMaxLength(16);
            b.Property(x => x.FilterJson).HasColumnName("filter").HasColumnType("jsonb");
            b.Property(x => x.ParamsJson).HasColumnName("params").HasColumnType("jsonb");
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasIndex(x => new { x.ByUserId, x.CreatedAt });
        });
        modelBuilder.Entity<ReserveEntry>(b =>
        {
            b.ToTable("reserve_entry");
            b.Property(x => x.Action).HasMaxLength(16);
            b.Property(x => x.Mode).HasMaxLength(24);
            b.Property(x => x.Reason).HasMaxLength(ReserveEntry.ReasonMax);
            b.HasOne<Candidate>().WithMany().HasForeignKey(x => x.CandidateId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<BulkOperation>().WithMany().HasForeignKey(x => x.BulkOperationId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.CandidateId, x.CreatedAt });
        });
        modelBuilder.Entity<VacancyPublication>(b =>
        {
            b.ToTable("vacancy_publication");
            b.Property(x => x.Site).HasMaxLength(100);
            b.Property(x => x.Url).HasMaxLength(1000);
            b.Property(x => x.SiteCode).HasMaxLength(32);
            b.Property(x => x.Status).HasMaxLength(16).HasDefaultValue(PublicationStatuses.Manual);
            b.Property(x => x.Text).HasMaxLength(VacancyPublication.TextMax);
            b.Property(x => x.ExternalId).HasMaxLength(200);
            b.Property(x => x.Error).HasMaxLength(500);
            b.HasOne<Vacancy>().WithMany().HasForeignKey(x => x.VacancyId);
            b.HasIndex(x => x.VacancyId);
            // На сайті — одне чинне оголошення вакансії.
            b.HasIndex(x => new { x.VacancyId, x.SiteCode }).IsUnique().HasFilter("site_code is not null and status <> 'closed'").HasDatabaseName("ux_vacancy_publication_site");
            b.HasIndex(x => x.NextAttemptAt).HasFilter("status in ('queued', 'closing')").HasDatabaseName("ix_vacancy_publication_due");
        });
    }
}

public sealed class RecruitingDbContextFactory : IDesignTimeDbContextFactory<RecruitingDbContext>
{
    public RecruitingDbContext CreateDbContext(string[] args) => new(DesignTime.Options<RecruitingDbContext>("recruit"));
}
