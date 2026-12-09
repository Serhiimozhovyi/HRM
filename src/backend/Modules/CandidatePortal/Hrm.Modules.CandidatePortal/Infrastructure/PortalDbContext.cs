using Hrm.Modules.CandidatePortal.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.CandidatePortal.Infrastructure;

public sealed class PortalDbContext(DbContextOptions<PortalDbContext> options) : HrmDbContext(options, "portal")
{
    public DbSet<Questionnaire> Questionnaires => Set<Questionnaire>();
    public DbSet<FormLink> FormLinks => Set<FormLink>();
    public DbSet<Otp> Otps => Set<Otp>();
    public DbSet<PortalSession> Sessions => Set<PortalSession>();
    public DbSet<QuestionnaireDocument> Documents => Set<QuestionnaireDocument>();
    public DbSet<OutgoingEmail> OutgoingEmails => Set<OutgoingEmail>();

    /// <summary>
    /// Примушує UPDATE рядка анкети з перевіркою xmin, навіть якщо полів не змінено: паралельні завантаження документів і
    /// подання анкети конфліктують, тож ліміт документів і «без документів після подання» не обходяться гонкою.
    /// </summary>
    public void Touch(Questionnaire questionnaire) =>
        Entry(questionnaire).Property(nameof(Hrm.Platform.Domain.Entity.UpdatedAt)).IsModified = true;

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Questionnaire>(b =>
        {
            b.ToTable("questionnaire");
            b.Property(x => x.VacancyTitle).HasMaxLength(300);
            b.Property(x => x.DepartmentName).HasMaxLength(300);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.DataJson).HasColumnName("data").HasColumnType("jsonb");
            b.Property(x => x.CorrectionsJson).HasColumnName("corrections").HasColumnType("jsonb");
            b.HasIndex(x => x.ApplicationId).IsUnique();
            b.HasIndex(x => x.DepartmentId);
            b.HasIndex(x => new { x.Status, x.CreatedAt });
            b.HasIndex(x => x.ClosedAt).HasFilter("purged_at is null and hired_at is null");
        });
        modelBuilder.Entity<FormLink>(b =>
        {
            b.ToTable("form_link");
            b.Property(x => x.TokenHash).HasMaxLength(64);
            b.HasOne<Questionnaire>().WithMany().HasForeignKey(x => x.QuestionnaireId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.TokenHash).IsUnique();
            b.HasIndex(x => x.QuestionnaireId);
        });
        modelBuilder.Entity<Otp>(b =>
        {
            b.ToTable("otp");
            b.HasKey(x => x.Id);
            b.Property(x => x.CodeHash).HasMaxLength(64);
            // Лічильник спроб — токен паралелізму: паралельні підбори коду не обходять ліміт.
            b.Property(x => x.Attempts).IsConcurrencyToken();
            b.HasOne<FormLink>().WithMany().HasForeignKey(x => x.FormLinkId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.FormLinkId, x.CreatedAt });
        });
        modelBuilder.Entity<PortalSession>(b =>
        {
            b.ToTable("session");
            b.HasKey(x => x.Id);
            b.Property(x => x.TokenHash).HasMaxLength(64);
            b.HasOne<FormLink>().WithMany().HasForeignKey(x => x.FormLinkId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.TokenHash).IsUnique();
            b.HasIndex(x => x.QuestionnaireId);
        });
        modelBuilder.Entity<QuestionnaireDocument>(b =>
        {
            b.ToTable("questionnaire_document");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.HasOne<Questionnaire>().WithMany().HasForeignKey(x => x.QuestionnaireId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.QuestionnaireId);
            b.HasIndex(x => x.FileId).IsUnique();
        });
        modelBuilder.Entity<OutgoingEmail>(b =>
        {
            b.ToTable("outgoing_email");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.Property(x => x.SecretProtected).HasMaxLength(500);
            b.Ignore(x => x.SecretContext);
            b.Ignore(x => x.DedupeKey);
            b.HasOne<FormLink>().WithMany().HasForeignKey(x => x.FormLinkId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.FormLinkId);
        });
    }
}

public sealed class PortalDbContextFactory : IDesignTimeDbContextFactory<PortalDbContext>
{
    public PortalDbContext CreateDbContext(string[] args) => new(DesignTime.Options<PortalDbContext>("portal"));
}
