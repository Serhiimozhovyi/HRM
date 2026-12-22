using Hrm.Modules.Development.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Infrastructure;

/// <summary>Таблиці оціночних сесій (зріз 4, ADR-0029).</summary>
internal static class AssessmentMapping
{
    public static void ConfigureAssessments(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CompetencyModel>(b =>
        {
            b.ToTable("competency_model");
            b.Property(x => x.Title).HasMaxLength(AssessmentLimits.MaxTitle);
            b.Property(x => x.Description).HasMaxLength(AssessmentLimits.MaxDescription);
            b.Property(x => x.Scale).HasColumnType("text[]");
            b.Property(x => x.Status).HasMaxLength(16);
        });
        modelBuilder.Entity<Competency>(b =>
        {
            b.ToTable("competency");
            b.Property(x => x.Category).HasMaxLength(AssessmentLimits.MaxTitle);
            b.Property(x => x.Title).HasMaxLength(AssessmentLimits.MaxTitle);
            b.Property(x => x.Description).HasMaxLength(AssessmentLimits.MaxDescription);
            b.Property(x => x.Indicators).HasColumnType("text[]");
            b.HasOne<CompetencyModel>().WithMany().HasForeignKey(x => x.ModelId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.ModelId, x.Position });
        });
        modelBuilder.Entity<AssessmentSession>(b =>
        {
            b.ToTable("assessment_session");
            b.Property(x => x.Title).HasMaxLength(AssessmentLimits.MaxTitle);
            b.Property(x => x.Roles).HasColumnType("text[]");
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasOne<CompetencyModel>().WithMany().HasForeignKey(x => x.ModelId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.Status, x.EndsOn });
        });
        modelBuilder.Entity<AssessmentSubject>(b =>
        {
            b.ToTable("assessment_subject");
            b.Property(x => x.Overall).HasColumnType("numeric(4,2)");
            b.HasOne<AssessmentSession>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.SessionId, x.PersonId }).IsUnique();
            b.HasIndex(x => x.PersonId);
            b.HasIndex(x => x.DepartmentId);
        });
        modelBuilder.Entity<AssessmentRater>(b =>
        {
            b.ToTable("assessment_rater");
            b.Property(x => x.Role).HasMaxLength(16);
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasOne<AssessmentSubject>().WithMany().HasForeignKey(x => x.SubjectId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.SubjectId, x.PersonId }).IsUnique();
            b.HasIndex(x => new { x.PersonId, x.Status });
        });
        modelBuilder.Entity<AssessmentAnswerQueueRow>(b =>
        {
            b.ToTable("assessment_answer_queue");
            b.HasKey(x => x.Id);
            b.Property(x => x.Role).HasMaxLength(16);
            b.HasOne<AssessmentSubject>().WithMany().HasForeignKey(x => x.SubjectId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.SubjectId);
        });
        modelBuilder.Entity<AssessmentAnswerRow>(b =>
        {
            b.ToTable("assessment_answer");
            b.HasKey(x => x.Id);
            b.Property(x => x.Role).HasMaxLength(16);
            b.HasOne<AssessmentSubject>().WithMany().HasForeignKey(x => x.SubjectId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.SubjectId);
        });
    }
}
