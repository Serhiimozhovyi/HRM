using System.Text;
using System.Text.Json;
using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

internal static class VacancyViews
{
    public static VacancySummaryDto Summary(Vacancy v, int hired) =>
        new(v.Id, v.Title, v.DepartmentName, v.Status, v.Openings, hired, v.OpenedAt, v.ClosedAt);
}

public sealed record GetVacancyQuery(Guid Id) : IQuery<VacancyDetailDto>;

internal sealed class GetVacancyHandler(RecruitingDbContext db, Visibility visibility, IAccessDirectory access)
    : IQueryHandler<GetVacancyQuery, VacancyDetailDto>
{
    public async Task<VacancyDetailDto> Handle(GetVacancyQuery query, CancellationToken ct)
    {
        var vacancy = await visibility.Vacancy(query.Id, RecruitingPermissions.VacancyRead, ct);
        var counts = await db.Applications.AsNoTracking().Where(a => a.VacancyId == vacancy.Id)
            .GroupBy(a => a.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
        var publications = await db.Publications.AsNoTracking().Where(p => p.VacancyId == vacancy.Id).OrderByDescending(p => p.Id).ToListAsync(ct);
        var names = (await access.GetUsers(publications.Where(p => p.CreatedBy != null).Select(p => p.CreatedBy!.Value).Distinct().ToList(), ct))
            .ToDictionary(u => u.UserId, u => u.Name);
        return new VacancyDetailDto(
            VacancyViews.Summary(vacancy, counts.FirstOrDefault(c => c.Status == ApplicationStatus.Hired)?.Count ?? 0),
            counts.Sum(c => c.Count), counts.FirstOrDefault(c => c.Status == ApplicationStatus.Active)?.Count ?? 0,
            publications.Select(p => new PublicationDto(p.Id, p.Site, p.Url, p.PublishedOn, p.CreatedBy,
                p.CreatedBy is { } by ? names.GetValueOrDefault(by) : null, p.CreatedAt)).ToList());
    }
}

public sealed record GetBoardQuery(Guid VacancyId) : IQuery<BoardDto>;

internal sealed class GetBoardHandler(RecruitingDbContext db, Visibility visibility, TimeProvider time)
    : IQueryHandler<GetBoardQuery, BoardDto>
{
    public async Task<BoardDto> Handle(GetBoardQuery query, CancellationToken ct)
    {
        var vacancy = await visibility.Vacancy(query.VacancyId, RecruitingPermissions.CandidateRead, ct);
        var stages = await db.Stages.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.SortOrder).ToListAsync(ct);
        var cards = await (from a in db.Applications.AsNoTracking()
                           join c in db.Candidates.AsNoTracking() on a.CandidateId equals c.Id
                           where a.VacancyId == vacancy.Id
                           orderby a.StageEnteredAt
                           select new { Application = a, c.FullName, Version = EF.Property<uint>(a, "xmin") }).ToListAsync(ct);
        var now = time.GetUtcNow();
        var columns = stages.Select(s => new BoardColumnDto(s.ToDto(), cards.Where(c => c.Application.StageCode == s.Code)
            .Select(c =>
            {
                var overdue = c.Application.Status == ApplicationStatus.Active && SlaCalculator.IsOverdue(c.Application.SlaDueAt, now);
                return new BoardCardDto(c.Application.Id, c.Application.CandidateId, c.FullName,
                    c.Application.Status.ToString().ToLowerInvariant(), c.Application.StageEnteredAt, c.Application.SlaDueAt, overdue,
                    c.Application.IsShortlisted, c.Application.ShortlistSource, c.Application.AiScore, c.Application.Number, c.Version,
                    SlaCalculator.DaysOnStage(c.Application.StageEnteredAt, now), overdue ? SlaCalculator.OverdueDays(c.Application.SlaDueAt, now) : null);
            }).ToList())).ToList();
        var hired = cards.Count(c => c.Application.Status == ApplicationStatus.Hired);
        return new BoardDto(VacancyViews.Summary(vacancy, hired), columns);
    }
}

// ---- Публікації ----

public sealed record AddPublicationCommand(Guid VacancyId, string Site, string Url, DateOnly PublishedOn) : ICommand<PublicationDto>;

internal sealed class AddPublicationValidator : AbstractValidator<AddPublicationCommand>
{
    public AddPublicationValidator()
    {
        RuleFor(x => x.Site).NotEmpty().WithMessage("Вкажіть сайт.").MaximumLength(100).WithMessage("Назва сайту — до 100 символів.");
        RuleFor(x => x.Url).Must(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            .WithMessage("Посилання має починатися з http:// або https://.")
            .MaximumLength(1000).WithMessage("Посилання — до 1000 символів.");
        RuleFor(x => x.PublishedOn).Must(d => d != default).WithMessage("Вкажіть дату публікації.");
    }
}

internal sealed class AddPublicationHandler(RecruitingDbContext db, Visibility visibility, ICurrentUser user, TimeProvider time)
    : ICommandHandler<AddPublicationCommand, PublicationDto>
{
    public async Task<PublicationDto> Handle(AddPublicationCommand command, CancellationToken ct)
    {
        var vacancy = await visibility.Vacancy(command.VacancyId, RecruitingPermissions.PublicationWrite, ct);
        var publication = new VacancyPublication(vacancy.Id, command.Site, command.Url, command.PublishedOn);
        db.Publications.Add(publication);
        await db.SaveChangesAsync(ct);
        return new PublicationDto(publication.Id, publication.Site, publication.Url, publication.PublishedOn, user.UserId, user.Name, time.GetUtcNow());
    }
}

public sealed record PublicationTextQuery(Guid VacancyId) : IQuery<PublicationTextDto>;

/// <summary>
/// Текст для ручної публікації (ADR-0011): лише публічні поля заявки (description, responsibilities, requirements,
/// conditions); внутрішні (причина відкриття, оклад) у текст не потрапляють.
/// </summary>
internal sealed class PublicationTextHandler(RecruitingDbContext db, Visibility visibility)
    : IQueryHandler<PublicationTextQuery, PublicationTextDto>
{
    private static readonly (string Key, string Heading)[] Sections =
    [
        (RequisitionFields.Description, "Про вакансію"),
        (RequisitionFields.Responsibilities, "Обов'язки"),
        (RequisitionFields.Requirements, "Вимоги"),
        (RequisitionFields.Conditions, "Ми пропонуємо")
    ];

    public async Task<PublicationTextDto> Handle(PublicationTextQuery query, CancellationToken ct)
    {
        var vacancy = await visibility.Vacancy(query.VacancyId, RecruitingPermissions.VacancyRead, ct);
        var fieldsJson = await db.Requisitions.AsNoTracking().Where(r => r.Id == vacancy.RequisitionId)
            .Select(r => r.FieldsJson).FirstOrDefaultAsync(ct) ?? "{}";
        var fields = RequisitionFields.PublicOnly(fieldsJson);

        var text = new StringBuilder();
        text.AppendLine(vacancy.Title).AppendLine($"Підрозділ: {vacancy.DepartmentName}");
        if (vacancy.Openings > 1) text.AppendLine($"Кількість місць: {vacancy.Openings}");
        foreach (var (key, heading) in Sections)
        {
            if (!fields.TryGetProperty(key, out var value)) continue;
            List<string> lines = value.ValueKind switch
            {
                JsonValueKind.String => [value.GetString()!],
                JsonValueKind.Array => value.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList(),
                _ => []
            };
            lines = lines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()).ToList();
            if (lines.Count == 0) continue;
            text.AppendLine().AppendLine($"{heading}:");
            foreach (var line in lines) text.AppendLine(value.ValueKind == JsonValueKind.Array ? $"- {line}" : line);
        }
        text.AppendLine().AppendLine("Надсилайте резюме відповіддю на це оголошення.");
        return new PublicationTextDto(vacancy.Id, vacancy.Title, text.ToString().TrimEnd());
    }
}
