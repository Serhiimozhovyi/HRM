using Hrm.Modules.Development.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Development.Infrastructure;

public sealed class DevelopmentDbContext(DbContextOptions<DevelopmentDbContext> options) : HrmDbContext(options, "develop")
{
    public DbSet<Course> Courses => Set<Course>();
    public DbSet<Assignment> Assignments => Set<Assignment>();
    public DbSet<AssignmentBatch> Batches => Set<AssignmentBatch>();
    public DbSet<Completion> Completions => Set<Completion>();
    public DbSet<ReminderStep> ReminderSteps => Set<ReminderStep>();
    public DbSet<LearnerLink> LearnerLinks => Set<LearnerLink>();
    public DbSet<LearningRequest> Requests => Set<LearningRequest>();
    public DbSet<LmsExchange> Exchanges => Set<LmsExchange>();
    public DbSet<LearningProgram> Programs => Set<LearningProgram>();
    public DbSet<ProgramCourse> ProgramCourses => Set<ProgramCourse>();
    public DbSet<ProgramEnrolment> Enrolments => Set<ProgramEnrolment>();
    public DbSet<AssignmentRule> Rules => Set<AssignmentRule>();
    public DbSet<PlacementSeenRow> PlacementSeen => Set<PlacementSeenRow>();
    public DbSet<TriggerRun> TriggerRuns => Set<TriggerRun>();
    public DbSet<TriggerEvent> TriggerEvents => Set<TriggerEvent>();
    public DbSet<RuleApplication> RuleApplications => Set<RuleApplication>();
    public DbSet<TriggerRerunRequest> TriggerRerunRequests => Set<TriggerRerunRequest>();
    public DbSet<KeyPosition> KeyPositions => Set<KeyPosition>();
    public DbSet<Nomination> Nominations => Set<Nomination>();
    public DbSet<NominationReview> NominationReviews => Set<NominationReview>();
    public DbSet<ReserveProposalDecision> ReserveProposalDecisions => Set<ReserveProposalDecision>();
    public DbSet<Idp> Idps => Set<Idp>();
    public DbSet<IdpGoal> IdpGoals => Set<IdpGoal>();
    public DbSet<IdpAction> IdpActions => Set<IdpAction>();
    public DbSet<IdpReview> IdpReviews => Set<IdpReview>();
    public DbSet<NeedCalc> NeedCalcs => Set<NeedCalc>();
    public DbSet<NeedRow> NeedRows => Set<NeedRow>();
    public DbSet<NeedPerson> NeedPeople => Set<NeedPerson>();
    public DbSet<TrainingEvent> TrainingEvents => Set<TrainingEvent>();
    public DbSet<TrainingEventReschedule> TrainingEventReschedules => Set<TrainingEventReschedule>();
    public DbSet<TrainingParticipant> TrainingParticipants => Set<TrainingParticipant>();
    public DbSet<Briefing> Briefings => Set<Briefing>();
    public DbSet<BriefingParticipant> BriefingParticipants => Set<BriefingParticipant>();
    public DbSet<EventReminder> EventReminders => Set<EventReminder>();
    public DbSet<EventRating> EventRatings => Set<EventRating>();
    public DbSet<MonthlyReport> MonthlyReports => Set<MonthlyReport>();
    public DbSet<MonthlyReportFile> MonthlyReportFiles => Set<MonthlyReportFile>();
    public DbSet<MonthlyReportChange> MonthlyReportChanges => Set<MonthlyReportChange>();
    public DbSet<CompetencyModel> CompetencyModels => Set<CompetencyModel>();
    public DbSet<Competency> Competencies => Set<Competency>();
    public DbSet<AssessmentSession> AssessmentSessions => Set<AssessmentSession>();
    public DbSet<AssessmentSubject> AssessmentSubjects => Set<AssessmentSubject>();
    public DbSet<AssessmentRater> AssessmentRaters => Set<AssessmentRater>();
    public DbSet<AssessmentAnswerQueueRow> AssessmentAnswerQueue => Set<AssessmentAnswerQueueRow>();
    public DbSet<AssessmentAnswerRow> AssessmentAnswers => Set<AssessmentAnswerRow>();

    /// <summary>
    /// Не пишуться в <c>audit.change_log</c>: події тригерів — службові рядки з id (до десятків тисяч за прохід); кадровий резерв (ключові посади, номінації,
    /// перегляди) — журнал змін читають ролі з <c>audit.read.all</c> без області й без виключення себе та своєї посади, і він зберігається без строку, тож
    /// розкрив би, хто чий наступник (як <c>care.*</c> у Notifications). Слід змін резерву — власні поля модуля: <c>nominated_by_user_id</c>/<c>nominated_at</c>,
    /// <c>nomination_review</c> (хто, коли, готовність), <c>mentor_set_by_user_id</c>/<c>mentor_set_at</c>, <c>closed_by_user_id</c>/<c>closed_at</c>,
    /// <c>archived_by_user_id</c>/<c>archived_at</c>, <c>updated_by</c>/<c>updated_at</c>; лише id і дати, видаляються ретенцією резерву. Знімок і застосування — не <c>Entity</c>.
    /// Потреба на рік (<c>need_row</c>, <c>need_person</c>; ТЗ 8, PR 2) — поіменна розгортка до десятків тисяч службових рядків за розрахунок; переглядає лише <c>development.events.manage</c> з записом у журнал доступу.
    /// Нагадування заходів (<c>event_reminder</c>; ТЗ 8, PR 4) — службові рядки «особа × крок», до тисячі на захід; видаляються за 13 місяців.
    /// ІПР (план, цілі, дії, перегляди; PR 3) — так само: <c>idp.nomination_id</c> зв'язує особу з резервом, а сам факт плану й власника — кадрова оцінка, яку
    /// мають бачити лише ролі <c>development.idp.manage</c> в області (без власного плану). Слід змін ІПР — <c>created_by</c>/<c>updated_by</c>, поля плану
    /// (<c>owner_user_id</c>, <c>activated_at</c>, <c>closed_by_user_id</c>/<c>closed_at</c>), <c>done_by_user_id</c> дій і рядки <c>idp_review</c>; видаляється ретенцією ІПР.
    /// Оціночні сесії (ADR-0029): кого й хто оцінює, результат — кадрова оцінка; відповіді колег анонімні, тож ні оцінювач, ні відповідь у журнал змін не йдуть.
    /// </summary>
    public override bool ShouldAudit(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry) =>
        entry.Entity is not (NeedRow or NeedPerson or EventReminder or EventRating or TriggerEvent or KeyPosition or Nomination or NominationReview or ReserveProposalDecision or Idp or IdpGoal or IdpAction or IdpReview
            or AssessmentSubject or AssessmentRater or AssessmentAnswerQueueRow or AssessmentAnswerRow);

    /// <summary>Примушує UPDATE з перевіркою xmin, навіть якщо полів не змінено.</summary>
    public void Touch(Hrm.Platform.Domain.Entity entity) =>
        Entry(entity).Property(nameof(Hrm.Platform.Domain.Entity.UpdatedAt)).IsModified = true;

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.ConfigureAssessments();
        modelBuilder.Entity<Course>(b =>
        {
            b.ToTable("course");
            b.Property(x => x.Source).HasMaxLength(64);
            b.Property(x => x.ExtRef).HasMaxLength(200);
            b.Property(x => x.Title).HasMaxLength(300);
            b.Property(x => x.Provider).HasMaxLength(200);
            b.Property(x => x.Direction).HasMaxLength(16);
            b.Property(x => x.Format).HasMaxLength(16);
            b.Property(x => x.Hours).HasColumnType("numeric(6,2)");
            b.Property(x => x.Url).HasMaxLength(500);
            b.Property(x => x.Description).HasMaxLength(2000);
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasIndex(x => new { x.Source, x.ExtRef }).IsUnique().HasFilter("ext_ref is not null");
            b.HasIndex(x => new { x.Status, x.Title });
            b.Property(x => x.DefaultDurationHours).HasColumnType("numeric(6,2)");
            b.Property(x => x.CoveragePositionIds).HasColumnType("uuid[]").HasDefaultValueSql("'{}'::uuid[]");
            b.Property(x => x.CoverageCategories).HasColumnType("text[]").HasDefaultValueSql("'{}'::text[]");
            b.Property(x => x.CoverageFunctions).HasColumnType("text[]").HasDefaultValueSql("'{}'::text[]");
            b.Property(x => x.CoverageEnterpriseIds).HasColumnType("uuid[]").HasDefaultValueSql("'{}'::uuid[]");
            b.ToTable(t => t.HasCheckConstraint("ck_course_periodicity", "periodicity_months is null or periodicity_months between 1 and 120"));
            b.HasIndex(x => new { x.IsMandatory, x.Status });
        });
        modelBuilder.Entity<Assignment>(b =>
        {
            b.ToTable("assignment");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.Property(x => x.Source).HasMaxLength(16);
            b.Property(x => x.SourceRef).HasMaxLength(64);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.CompletionSource).HasMaxLength(16);
            b.Property(x => x.CancelReason).HasMaxLength(32);
            b.Property(x => x.LmsEnrolStatus).HasMaxLength(16);
            b.Property(x => x.LmsLastError).HasMaxLength(64);
            b.HasOne<Course>().WithMany().HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.CourseId, x.PersonId }).IsUnique().HasFilter("status in ('assigned','in_progress')");
            b.HasIndex(x => new { x.DepartmentId, x.Status });
            b.HasIndex(x => new { x.PersonId, x.Status });
            b.HasIndex(x => new { x.Status, x.DueOn });
            b.HasIndex(x => new { x.LmsEnrolStatus, x.LmsNextAttemptAt });
            b.HasOne<ProgramEnrolment>().WithMany().HasForeignKey(x => x.ProgramEnrolmentId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.ProgramEnrolmentId);
        });
        modelBuilder.Entity<AssignmentBatch>(b =>
        {
            b.ToTable("assignment_batch");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.Property(x => x.FilterJson).HasColumnName("filter").HasColumnType("jsonb");
            b.HasOne<Course>().WithMany().HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<Completion>(b =>
        {
            b.ToTable("completion");
            b.Property(x => x.Score).HasColumnType("numeric(5,2)");
            b.Property(x => x.Hours).HasColumnType("numeric(6,2)");
            b.Property(x => x.Source).HasMaxLength(16);
            b.Property(x => x.ExtRef).HasMaxLength(200);
            b.HasOne<Course>().WithMany().HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.CourseId, x.PersonId, x.CompletedOn }).IsUnique();
            b.HasIndex(x => new { x.PersonId, x.CompletedOn });
        });
        modelBuilder.Entity<ReminderStep>(b =>
        {
            b.ToTable("reminder_step");
            b.Property(x => x.Step).HasMaxLength(16);
            b.Property(x => x.Status).HasMaxLength(24);
            b.HasOne<Assignment>().WithMany().HasForeignKey(x => x.AssignmentId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.AssignmentId, x.Step }).IsUnique();
        });
        modelBuilder.Entity<LearnerLink>(b =>
        {
            b.ToTable("learner_link");
            b.Property(x => x.Source).HasMaxLength(64);
            b.Property(x => x.LearnerKey).HasMaxLength(320);
            b.Property(x => x.MatchedBy).HasMaxLength(16);
            b.HasIndex(x => new { x.Source, x.PersonId }).IsUnique();
        });
        modelBuilder.Entity<LearningRequest>(b =>
        {
            b.ToTable("learning_request");
            b.Property(x => x.HrRequestNumber).HasMaxLength(32);
            b.Property(x => x.ProgramTitle).HasMaxLength(300);
            b.Property(x => x.Provider).HasMaxLength(200);
            b.Property(x => x.Format).HasMaxLength(16);
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasIndex(x => x.HrRequestId).IsUnique();
            b.HasIndex(x => new { x.Status, x.DepartmentId });
        });
        modelBuilder.Entity<LmsExchange>(b =>
        {
            b.ToTable("lms_exchange");
            b.Property(x => x.Adapter).HasMaxLength(16);
            b.Property(x => x.Source).HasMaxLength(64);
            b.Property(x => x.Kind).HasMaxLength(24);
            b.Property(x => x.ErrorsJson).HasColumnName("errors").HasColumnType("jsonb");
            b.Property(x => x.Status).HasMaxLength(16).HasDefaultValue(ExchangeStatuses.Done);
            b.Property(x => x.AssignmentIds).HasColumnType("uuid[]");
            b.HasIndex(x => x.StartedAt);
        });
        modelBuilder.Entity<LearningProgram>(b =>
        {
            b.ToTable("program");
            b.Property(x => x.Title).HasMaxLength(300);
            b.Property(x => x.Description).HasMaxLength(2000);
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasIndex(x => new { x.Status, x.Title });
        });
        modelBuilder.Entity<ProgramCourse>(b =>
        {
            b.ToTable("program_course", t => t.HasCheckConstraint("ck_program_course_due_days", "due_days is null or due_days between 1 and 730"));
            b.HasKey(x => new { x.ProgramId, x.CourseId });
            b.Property(x => x.Kind).HasMaxLength(16);
            b.HasOne<LearningProgram>().WithMany().HasForeignKey(x => x.ProgramId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<Course>().WithMany().HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<ProgramEnrolment>(b =>
        {
            b.ToTable("program_enrolment");
            b.Property(x => x.Source).HasMaxLength(16);
            b.Property(x => x.SourceRef).HasMaxLength(64);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.CancelReason).HasMaxLength(32);
            b.Property(x => x.CourseIds).HasColumnType("uuid[]");
            b.Property(x => x.MandatoryCourseIds).HasColumnType("uuid[]");
            b.HasOne<LearningProgram>().WithMany().HasForeignKey(x => x.ProgramId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.ProgramId, x.PersonId }).IsUnique().HasFilter("status = 'active'");
            b.HasIndex(x => new { x.PersonId, x.Status });
            b.HasIndex(x => new { x.DepartmentId, x.Status });
        });
        modelBuilder.Entity<AssignmentRule>(b =>
        {
            b.ToTable("assignment_rule", t => t.HasCheckConstraint("ck_assignment_rule_target", "(course_id is null) <> (program_id is null)"));
            b.Property(x => x.Title).HasMaxLength(200);
            b.Property(x => x.Trigger).HasMaxLength(16);
            b.Property(x => x.Target).HasMaxLength(16);
            b.Property(x => x.Kind).HasMaxLength(16);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.DepartmentIds).HasColumnType("uuid[]");
            b.Property(x => x.PositionIds).HasColumnType("uuid[]");
            b.Property(x => x.SkipIfCompleted).HasDefaultValue(true);
            b.HasOne<Course>().WithMany().HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<LearningProgram>().WithMany().HasForeignKey(x => x.ProgramId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.Trigger, x.Status });
        });
        modelBuilder.Entity<PlacementSeenRow>(b =>
        {
            b.ToTable("placement_seen");
            b.HasKey(x => x.PersonId);
            b.HasIndex(x => new { x.PositionId, x.DepartmentId });
        });
        modelBuilder.Entity<TriggerRun>(b =>
        {
            b.ToTable("trigger_run");
            b.Property(x => x.Reason).HasMaxLength(16);
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasIndex(x => x.Status);
        });
        modelBuilder.Entity<TriggerEvent>(b =>
        {
            b.ToTable("trigger_event");
            b.Property(x => x.Trigger).HasMaxLength(16);
            b.Property(x => x.SourceRef).HasMaxLength(120);
            b.HasOne<TriggerRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.SourceRef).IsUnique();
            b.HasIndex(x => new { x.RunId, x.ProcessedAt });
            b.HasIndex(x => x.PersonId);
        });
        modelBuilder.Entity<RuleApplication>(b =>
        {
            b.ToTable("rule_application");
            b.HasKey(x => new { x.RuleId, x.TriggerEventId });
            b.Property(x => x.Outcome).HasMaxLength(32);
            b.HasOne<AssignmentRule>().WithMany().HasForeignKey(x => x.RuleId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<TriggerEvent>().WithMany().HasForeignKey(x => x.TriggerEventId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.RuleId, x.At });
            b.HasIndex(x => x.TriggerEventId);
        });
        modelBuilder.Entity<TriggerRerunRequest>(b =>
        {
            b.ToTable("trigger_rerun_request");
            b.HasKey(x => x.Key);
            b.Property(x => x.Key).HasMaxLength(32);
        });
        modelBuilder.Entity<KeyPosition>(b =>
        {
            b.ToTable("key_position");
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.Note).HasMaxLength(500);
            b.HasIndex(x => new { x.PositionId, x.DepartmentId }).IsUnique().HasFilter("status = 'active'");
            b.HasIndex(x => new { x.DepartmentId, x.Status });
        });
        modelBuilder.Entity<Nomination>(b =>
        {
            b.ToTable("nomination");
            b.Property(x => x.Readiness).HasMaxLength(16);
            b.Property(x => x.Source).HasMaxLength(16);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.ClosedReason).HasMaxLength(32);
            b.HasOne<KeyPosition>().WithMany().HasForeignKey(x => x.KeyPositionId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.KeyPositionId, x.PersonId }).IsUnique().HasFilter("status = 'active'");
            b.HasIndex(x => new { x.DepartmentId, x.Status });
            b.HasIndex(x => new { x.Status, x.NextReviewOn });
            b.HasIndex(x => x.PersonId);
        });
        modelBuilder.Entity<NominationReview>(b =>
        {
            b.ToTable("nomination_review");
            b.Property(x => x.Readiness).HasMaxLength(16);
            b.HasOne<Nomination>().WithMany().HasForeignKey(x => x.NominationId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.NominationId);
        });
        modelBuilder.Entity<ReserveProposalDecision>(b =>
        {
            b.ToTable("reserve_proposal_decision");
            b.Property(x => x.Decision).HasMaxLength(16);
            b.HasOne<Nomination>().WithMany().HasForeignKey(x => x.NominationId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<AssignmentRule>().WithMany().HasForeignKey(x => x.RuleId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.NominationId, x.RuleId, x.PersonId }).IsUnique();
            b.HasIndex(x => x.PersonId);
        });
        modelBuilder.Entity<Idp>(b =>
        {
            b.ToTable("idp");
            b.Property(x => x.Title).HasMaxLength(IdpRules.MaxTitle);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.CancelReason).HasMaxLength(32);
            b.HasIndex(x => x.PersonId).IsUnique().HasFilter("status in ('draft','active')");
            b.HasIndex(x => new { x.DepartmentId, x.Status });
            b.HasIndex(x => new { x.Status, x.NextReviewOn });
            b.HasIndex(x => new { x.OwnerUserId, x.Status });
        });
        modelBuilder.Entity<IdpGoal>(b =>
        {
            b.ToTable("idp_goal");
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasOne<Idp>().WithMany().HasForeignKey(x => x.IdpId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.IdpId);
        });
        modelBuilder.Entity<IdpAction>(b =>
        {
            b.ToTable("idp_action");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.DoneBy).HasMaxLength(16);
            b.HasOne<IdpGoal>().WithMany().HasForeignKey(x => x.GoalId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<Idp>().WithMany().HasForeignKey(x => x.IdpId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<Course>().WithMany().HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<LearningProgram>().WithMany().HasForeignKey(x => x.ProgramId).OnDelete(DeleteBehavior.Restrict);
            // assignment_id і program_enrolment_id — без FK (як rule_application): ретенція призначень і записів живе своїм строком.
            b.HasIndex(x => x.IdpId);
            b.HasIndex(x => x.GoalId);
            b.HasIndex(x => x.AssignmentId);
            b.HasIndex(x => x.ProgramEnrolmentId);
        });
        modelBuilder.Entity<IdpReview>(b =>
        {
            b.ToTable("idp_review");
            b.HasOne<Idp>().WithMany().HasForeignKey(x => x.IdpId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.IdpId);
        });
        ConfigureTraining(modelBuilder);
    }

    /// <summary>Зріз 3 (ТЗ 8): потреба, заходи, учасники, інструктажі, нагадування заходів, місячний звіт.</summary>
    private static void ConfigureTraining(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<NeedCalc>(b =>
        {
            b.ToTable("need_calc");
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasOne<Course>().WithMany().HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
            b.Property(x => x.FailReason).HasMaxLength(32);
            b.HasIndex(x => new { x.Year, x.CalculatedAt });
            // Один розрахунок у черзі на пару «рік × вид»; окремо для «усіх видів» (NULL у унікальному індексі не збігаються).
            b.HasIndex(x => new { x.Year, x.CourseId }).IsUnique().HasDatabaseName("ux_need_calc_running_course").HasFilter("status = 'running' and course_id is not null");
            b.HasIndex(x => x.Year).IsUnique().HasDatabaseName("ux_need_calc_running_all").HasFilter("status = 'running' and course_id is null");
        });
        modelBuilder.Entity<NeedRow>(b =>
        {
            b.ToTable("need_row");
            b.HasOne<NeedCalc>().WithMany().HasForeignKey(x => x.CalcId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<Course>().WithMany().HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.CalcId, x.CourseId, x.EnterpriseId }).IsUnique();
        });
        modelBuilder.Entity<NeedPerson>(b =>
        {
            b.ToTable("need_person");
            b.HasOne<NeedCalc>().WithMany().HasForeignKey(x => x.CalcId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<Course>().WithMany().HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.CalcId, x.CourseId, x.EnterpriseId });
            b.HasIndex(x => new { x.CalcId, x.PersonId });
        });
        modelBuilder.Entity<TrainingEvent>(b =>
        {
            b.ToTable("training_event", t =>
            {
                t.HasCheckConstraint("ck_training_event_dates", "ends_at > starts_at");
                t.HasCheckConstraint("ck_training_event_capacity", "capacity > 0");
            });
            b.Property(x => x.Title).HasMaxLength(300);
            b.Property(x => x.Location).HasMaxLength(300);
            b.Property(x => x.OnlineLinkText).HasMaxLength(500);
            b.Property(x => x.DurationHours).HasColumnType("numeric(6,2)");
            b.Property(x => x.ActualDurationHours).HasColumnType("numeric(6,2)");
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.CancelReason).HasMaxLength(500);
            b.HasOne<Course>().WithMany().HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.Status, x.StartsAt });
            b.HasIndex(x => new { x.CourseId, x.StartsAt });
        });
        modelBuilder.Entity<TrainingEventReschedule>(b =>
        {
            b.ToTable("training_event_reschedule");
            b.Property(x => x.Reason).HasMaxLength(500);
            b.HasOne<TrainingEvent>().WithMany().HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.EventId);
        });
        modelBuilder.Entity<TrainingParticipant>(b =>
        {
            b.ToTable("training_participant");
            b.HasOne<TrainingEvent>().WithMany().HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.EventId, x.PersonId }).IsUnique();
            b.HasIndex(x => x.PersonId);
            b.HasIndex(x => x.DepartmentId);
        });
        modelBuilder.Entity<Briefing>(b =>
        {
            b.ToTable("briefing", t => t.HasCheckConstraint("ck_briefing_participants", "participants_count >= 0"));
            b.Property(x => x.Topic).HasMaxLength(300);
            b.Property(x => x.DurationHours).HasColumnType("numeric(6,2)");
            b.HasOne<Course>().WithMany().HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.DepartmentId, x.HeldOn });
            b.HasIndex(x => x.HeldOn);
        });
        modelBuilder.Entity<BriefingParticipant>(b =>
        {
            b.ToTable("briefing_participant");
            b.HasKey(x => new { x.BriefingId, x.PersonId });
            b.HasOne<Briefing>().WithMany().HasForeignKey(x => x.BriefingId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.PersonId);
        });
        modelBuilder.Entity<EventReminder>(b =>
        {
            b.ToTable("event_reminder");
            b.Property(x => x.Step).HasMaxLength(16);
            b.Property(x => x.Status).HasMaxLength(24);
            b.HasOne<TrainingEvent>().WithMany().HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.EventId, x.PersonId, x.Step, x.Version }).IsUnique();
            b.HasIndex(x => x.At);
        });
        modelBuilder.Entity<EventRating>(b =>
        {
            b.ToTable("event_rating", t => t.HasCheckConstraint("ck_event_rating_stars", "stars between 1 and 5"));
            b.HasOne<TrainingEvent>().WithMany().HasForeignKey(x => x.EventId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.EventId, x.PersonId }).IsUnique();
            b.HasIndex(x => x.RatedAt);
        });
        modelBuilder.Entity<MonthlyReport>(b =>
        {
            b.ToTable("monthly_report");
            b.Property(x => x.Month).HasMaxLength(7);
            b.Property(x => x.TotalsJson).HasColumnName("totals").HasColumnType("jsonb");
            b.HasIndex(x => new { x.Month, x.Version }).IsUnique();
        });
        modelBuilder.Entity<MonthlyReportFile>(b =>
        {
            b.ToTable("monthly_report_file");
            b.HasKey(x => x.ReportId);
            b.HasOne<MonthlyReport>().WithOne().HasForeignKey<MonthlyReportFile>(x => x.ReportId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<MonthlyReportChange>(b =>
        {
            b.ToTable("monthly_report_change");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Month).HasMaxLength(7);
            b.HasIndex(x => x.Month);
        });
    }
}

public sealed class DevelopmentDbContextFactory : IDesignTimeDbContextFactory<DevelopmentDbContext>
{
    public DevelopmentDbContext CreateDbContext(string[] args) => new(DesignTime.Options<DevelopmentDbContext>("develop"));
}
