using Hrm.Modules.Psychology.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Psychology.Infrastructure;

/// <summary>
/// Єдиний DbContext схеми <c>psych</c>: підключення ролі hrm_psych (<c>ConnectionStrings:HrmPsych</c>), власні outbox/inbox і
/// журнал змін у <c>psych</c> (SDR-0001, ADR-0014). У <c>psych.change_log</c> пишуться лише назви змінених полів — без значень.
/// </summary>
public sealed class PsychDbContext(DbContextOptions<PsychDbContext> options, IOutboxEventRegistry<PsychDbContext> events)
    : HrmDbContext(options, "psych")
{
    public const string SchemaName = "psych";

    protected override bool OwnsPlatformTables => true;
    protected override bool OwnsAuditTable => true;
    public override string MessagingSchema => SchemaName;
    public override string AuditSchema => SchemaName;
    public override bool AuditValues => false;
    protected override string EventName(Type eventType) => events.NameOf(eventType);

    /// <summary>
    /// Психолог служби, від імені якого діє запит (ставить <see cref="Application.PsychGate"/>): лише його id (<c>psych.staff.id</c>)
    /// потрапляє в <c>created_by</c>/<c>updated_by</c> і <c>change_log.user_id</c>. Дії працівника-клієнта (самозапис) і системи —
    /// <c>null</c> / «client» / «system»: відкритий UserId працівника в <c>psych</c> зв'язав би людину з записом без ключа модуля.
    /// </summary>
    public Guid? StaffActor { get; set; }

    /// <summary>
    /// Запит зовнішнього актора — рекрутера чи керівника через порт Recruiting (прийняття відповідальності, ADR-0024): у <c>change_log.user_id</c> пишеться
    /// <c>recruiting</c>, а не <c>client</c>; <c>created_by</c>/<c>updated_by</c> — <c>null</c>. Id користувача — лише в <c>access_log</c>.
    /// </summary>
    public bool ExternalActor { get; set; }

    public const string ExternalAuditUser = "recruiting";

    public override Guid? StampUser(Guid? userId) => StaffActor;

    public override string AuditUser(Guid? userId) =>
        StaffActor is { } staff ? $"staff:{staff}" : ExternalActor ? ExternalAuditUser : userId is null ? "system" : "client";

    public DbSet<Staff> Staff => Set<Staff>();
    public DbSet<Client> Clients => Set<Client>();
    public DbSet<Slot> Slots => Set<Slot>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<Consultation> Consultations => Set<Consultation>();
    public DbSet<Topic> Topics => Set<Topic>();
    public DbSet<Assessment> Assessments => Set<Assessment>();
    public DbSet<PsychAccessLogEntry> AccessLog => Set<PsychAccessLogEntry>();
    public DbSet<GroupSession> GroupSessions => Set<GroupSession>();
    public DbSet<GroupRegistration> GroupRegistrations => Set<GroupRegistration>();

    public const string ClientCodeSequence = "client_code";
    public const string AssessmentCodeSequence = "assessment_code";
    public const string AssessmentApplicationIndex = "ux_assessment_application_activity";
    public const string GroupSessionCodeSequence = "group_session_code";
    public const string GroupWaitlistSequence = "group_waitlist_seq";

    /// <summary>Одна активна (учасник чи в листі очікування) реєстрація клієнта на заняття: гонку двох одночасних додавань вирішує БД.</summary>
    public const string GroupRegistrationActiveIndex = "ux_group_registration_active";

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.HasSequence<long>(ClientCodeSequence);
        modelBuilder.HasSequence<long>(AssessmentCodeSequence);
        modelBuilder.HasSequence<long>(GroupSessionCodeSequence);
        modelBuilder.HasSequence<long>(GroupWaitlistSequence);
        modelBuilder.Entity<Staff>(b =>
        {
            b.ToTable("staff");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.Property(x => x.DisplayName).HasMaxLength(200);
            b.Property(x => x.OfficeLocation).HasMaxLength(300);
            b.Property(x => x.About).HasMaxLength(2000);
            b.HasIndex(x => x.UserId).IsUnique().HasDatabaseName("ux_staff_user");
        });
        modelBuilder.Entity<Client>(b =>
        {
            b.ToTable("client");
            b.Property(x => x.UserHash).HasMaxLength(64);
            b.Property(x => x.PersonHash).HasMaxLength(64);
            b.Property(x => x.IdentityProtected).HasColumnType("text");
            b.Property(x => x.NameProtected).HasColumnType("text");
            b.Property(x => x.OrgSnapshotProtected).HasColumnType("text");
            b.Property(x => x.Category).HasMaxLength(16);
            b.Property(x => x.ConsentSource).HasMaxLength(16);
            b.HasIndex(x => x.UserHash).IsUnique().HasFilter("user_hash is not null").HasDatabaseName("ux_client_user_hash");
            b.HasIndex(x => x.PersonHash).IsUnique().HasFilter("person_hash is not null").HasDatabaseName("ux_client_person_hash");
            b.HasIndex(x => x.EnterpriseId);
            b.Property(x => x.Code).HasDefaultValueSql($"nextval('psych.{ClientCodeSequence}')").ValueGeneratedOnAdd();
            b.HasIndex(x => x.Code).IsUnique().HasDatabaseName("ux_client_code");
            b.Property(x => x.GroupOnly).HasDefaultValue(false);
        });
        modelBuilder.Entity<Slot>(b =>
        {
            b.ToTable("slot");
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasOne<Staff>().WithMany().HasForeignKey(x => x.StaffId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.StaffId, x.StartsAt }).IsUnique().HasDatabaseName("ux_slot_staff_start");
            b.HasIndex(x => x.StartsAt);
        });
        modelBuilder.Entity<Booking>(b =>
        {
            b.ToTable("booking");
            b.Property(x => x.Format).HasMaxLength(16);
            b.Property(x => x.Status).HasMaxLength(24);
            b.Property(x => x.RequestProtected).HasColumnType("text");
            b.Property(x => x.MeetingLinkProtected).HasColumnType("text");
            b.HasOne<Slot>().WithMany().HasForeignKey(x => x.SlotId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Client>().WithMany().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Staff>().WithMany().HasForeignKey(x => x.StaffId).OnDelete(DeleteBehavior.Restrict);
            // Один активний запис на слот: гонку двох одночасних записів вирішує БД.
            b.HasIndex(x => x.SlotId).IsUnique().HasFilter("status = 'booked'").HasDatabaseName(BookingSlotIndex);
            b.HasIndex(x => x.ClientId);
            b.HasIndex(x => new { x.Status, x.StartsAt });
        });
        modelBuilder.Entity<Consultation>(b =>
        {
            b.ToTable("consultation");
            b.Property(x => x.Format).HasMaxLength(16);
            b.Property(x => x.VisitType).HasMaxLength(16);
            b.Property(x => x.Category).HasMaxLength(16);
            b.Property(x => x.TopicCode).HasMaxLength(50);
            b.Property(x => x.VeteranStage).HasMaxLength(32);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.NotesProtected).HasColumnType("text");
            b.HasOne<Client>().WithMany().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Staff>().WithMany().HasForeignKey(x => x.StaffId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Booking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.BookingId).IsUnique().HasFilter("booking_id is not null").HasDatabaseName("ux_consultation_booking");
            b.HasIndex(x => x.HeldOn);
            b.HasIndex(x => x.ClientId);
            b.HasIndex(x => new { x.EnterpriseId, x.HeldOn });
        });
        modelBuilder.Entity<Topic>(b =>
        {
            b.ToTable("topic");
            b.Property(x => x.Code).HasMaxLength(50);
            b.Property(x => x.Title).HasMaxLength(200);
            b.HasIndex(x => x.Code).IsUnique();
        });
        modelBuilder.Entity<Assessment>(b =>
        {
            b.ToTable("assessment");
            b.Property(x => x.Code).HasDefaultValueSql($"nextval('psych.{AssessmentCodeSequence}')").ValueGeneratedOnAdd();
            b.HasIndex(x => x.Code).IsUnique().HasDatabaseName("ux_assessment_code");
            b.Property(x => x.ApplicationHash).HasMaxLength(64);
            b.Property(x => x.CandidateHash).HasMaxLength(64);
            b.Property(x => x.IdentityProtected).HasColumnType("text");
            b.Property(x => x.CandidateNameProtected).HasColumnType("text");
            b.Property(x => x.SnapshotProtected).HasColumnType("text");
            b.Property(x => x.CommentProtected).HasColumnType("text");
            b.Property(x => x.AdaptationNotesProtected).HasColumnType("text");
            b.Property(x => x.ActivityType).HasMaxLength(16);
            b.Property(x => x.ConsentSource).HasMaxLength(32);
            b.Property(x => x.Conclusion).HasMaxLength(32);
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasOne<Staff>().WithMany().HasForeignKey(x => x.StaffId).OnDelete(DeleteBehavior.Restrict);
            // Щонайбільше одна картка кожного виду на заявку (діагностика й співбесіда): гонку двох створень вирішує БД.
            b.HasIndex(x => new { x.ApplicationHash, x.ActivityType }).IsUnique().HasFilter("application_hash is not null")
                .HasDatabaseName(AssessmentApplicationIndex);
            b.HasIndex(x => x.CandidateHash);
            b.HasIndex(x => x.HeldOn);
            b.HasIndex(x => new { x.StaffId, x.Status });
            b.HasIndex(x => new { x.EnterpriseId, x.HeldOn });
        });
        modelBuilder.Entity<GroupSession>(b =>
        {
            b.ToTable("group_session", t =>
            {
                t.HasCheckConstraint("ck_group_session_seats_taken", "seats_taken >= 0");
                t.HasCheckConstraint("ck_group_session_waitlisted", "waitlisted >= 0");
            });
            b.Property(x => x.Code).HasDefaultValueSql($"nextval('psych.{GroupSessionCodeSequence}')").ValueGeneratedOnAdd();
            b.HasIndex(x => x.Code).IsUnique().HasDatabaseName("ux_group_session_code");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.Property(x => x.Title).HasMaxLength(GroupRules.TitleMax);
            b.Property(x => x.Description).HasMaxLength(GroupRules.DescriptionMax);
            b.Property(x => x.Goal).HasMaxLength(GroupRules.GoalMax);
            b.Property(x => x.HostName).HasMaxLength(GroupRules.HostNameMax);
            b.Property(x => x.Format).HasMaxLength(16);
            b.Property(x => x.Location).HasMaxLength(GroupRules.LocationMax);
            b.Property(x => x.MeetingLinkProtected).HasColumnType("text");
            b.Property(x => x.SummaryProtected).HasColumnType("text");
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.AudienceEnterpriseIds).HasColumnType("uuid[]");
            b.HasOne<Staff>().WithMany().HasForeignKey(x => x.StaffId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Staff>().WithMany().HasForeignKey(x => x.HostStaffId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.StartsAt);
            b.HasIndex(x => new { x.Status, x.StartsAt });
            b.HasIndex(x => new { x.StaffId, x.StartsAt });
        });
        modelBuilder.Entity<GroupRegistration>(b =>
        {
            b.ToTable("group_registration");
            b.Property(x => x.Status).HasMaxLength(24);
            b.Property(x => x.Source).HasMaxLength(8);
            // Cascade лише страхує: ретенція (PR 2) видаляє реєстрації явно через EF, щоб кожна потрапила в change_log.
            b.HasOne<GroupSession>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<Client>().WithMany().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.SessionId, x.ClientId }).IsUnique().HasFilter("status in ('registered', 'waitlisted')")
                .HasDatabaseName(GroupRegistrationActiveIndex);
            b.HasIndex(x => new { x.SessionId, x.Status, x.WaitlistSeq });
            b.HasIndex(x => x.ClientId);
        });
        modelBuilder.Entity<PsychAccessLogEntry>(b =>
        {
            b.ToTable("access_log");
            b.HasKey(x => x.Id);
            b.Property(x => x.StaffKind).HasMaxLength(16);
            // 32: найдовша дія — accept_responsibility (21 символ).
            b.Property(x => x.Action).HasMaxLength(32);
            b.Property(x => x.EntityType).HasMaxLength(50);
            b.Property(x => x.Reason).HasMaxLength(1000);
            b.Property(x => x.Ip).HasMaxLength(64);
            b.Property(x => x.SubjectHash).HasMaxLength(64);
            b.HasIndex(x => new { x.UserId, x.OccurredAt });
            b.HasIndex(x => x.OccurredAt);
        });
    }

    public const string BookingSlotIndex = "ux_booking_slot_booked";
}

public sealed class PsychDbContextFactory : IDesignTimeDbContextFactory<PsychDbContext>
{
    public PsychDbContext CreateDbContext(string[] args) =>
        new(DesignTime.Options<PsychDbContext>("psych"), new LocalEventRegistry<PsychDbContext>(typeof(PsychDbContext).Assembly));
}
