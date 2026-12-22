using System.Text.Json;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Onboarding.Application;

/// <summary>Збирає картку справи, задачі й точки для DTO (імена виконавців — через Access).</summary>
internal sealed class CaseViews(
    OnboardingDbContext db, IAccessDirectory access, CaseAccess caseAccess, ISettings settings, TimeProvider time,
    IFeatureToggles toggles, IEnumerable<IQuestionnaireStatusSource> questionnaires, IEnumerable<Hrm.Modules.HrAdmin.Contracts.IHrEventLinks> hrEvents)
{
    public static bool IsOverdue(ChecklistTask t, DateOnly today) => t.Status == TaskStatuses.Open && t.DueDate is { } due && due < today;

    public static bool Counts(ChecklistTask t) => t.Status is TaskStatuses.Open or TaskStatuses.PendingApproval or TaskStatuses.Done;

    public static uint VersionOf(OnboardingDbContext db, OnboardingCase c) => db.Entry(c).Property<uint>("xmin").CurrentValue;

    public static TaskDto ToDto(ChecklistTask t, DateOnly today, IReadOnlyDictionary<Guid, UserRef> users) => new(
        t.Id, t.Phase, t.Category, t.Title, t.Description, t.AssigneeKind, t.AssigneeRole, t.AssigneeUserId,
        t.AssigneeUserId is { } a && users.TryGetValue(a, out var assignee) ? assignee.Name : null,
        t.DueDate, IsOverdue(t, today), t.Status, t.RequiresApproval, t.ProcessStep, t.ApprovedBy, t.ApprovedAt, t.DoneBy,
        t.DoneBy is { } d && users.TryGetValue(d, out var done) ? done.Name : null, t.DoneAt, t.Comment, t.FileId, t.ItemId is null)
    {
        DocumentRequired = t.DocumentRequired, PaperOriginal = t.PaperOriginal, DocumentMissing = t.DocumentMissing
    };

    public static CheckpointDto ToDto(Checkpoint c, IReadOnlyCollection<string> submitted) =>
        new(c.Id, c.Day, c.Title, c.MeetingWith, c.Forms, submitted.ToList(), c.DueDate, c.Status, c.MeetingHeldAt);

    public async Task<List<CheckpointDto>> Checkpoints(Guid caseId, CancellationToken ct)
    {
        var rows = await db.Checkpoints.AsNoTracking().Where(c => c.CaseId == caseId).OrderBy(c => c.DueDate).ThenBy(c => c.Day).ToListAsync(ct);
        var ids = rows.Select(c => c.Id).ToList();
        var submitted = (await db.Responses.AsNoTracking().Where(r => ids.Contains(r.CheckpointId))
                .Select(r => new { r.CheckpointId, r.FormCode }).ToListAsync(ct))
            .GroupBy(r => r.CheckpointId).ToDictionary(g => g.Key, g => (IReadOnlyCollection<string>)g.Select(r => r.FormCode).ToList());
        return rows.Select(c => ToDto(c, submitted.GetValueOrDefault(c.Id) ?? [])).ToList();
    }

    public async Task<CaseCardDto> Card(OnboardingCase c, CancellationToken ct)
    {
        var today = Kyiv.Today(time);
        var tasks = await db.Tasks.AsNoTracking().Where(t => t.CaseId == c.Id).ToListAsync(ct);
        tasks = tasks.OrderBy(t => Array.IndexOf(Phases.All.ToArray(), t.Phase)).ThenBy(t => t.SortOrder).ThenBy(t => t.Id).ToList();
        var users = await UserNames.Load(access, tasks.SelectMany(t => new[] { t.AssigneeUserId, t.DoneBy })
            .Concat([c.ManagerUserId, c.MentorUserId]), ct);
        var templateName = await db.Templates.AsNoTracking().Where(t => t.Id == c.TemplateId).Select(t => t.Name).FirstOrDefaultAsync(ct);
        var canFeedback = await caseAccess.CanSeeFeedback(c, ct);
        DecisionSummaryDto? decision = null;
        if (canFeedback)
        {
            var latest = await db.Decisions.AsNoTracking().Where(d => d.CaseId == c.Id && d.RevokedAt == null).OrderByDescending(d => d.Id).FirstOrDefaultAsync(ct);
            if (latest is not null)
                decision = new DecisionSummaryDto(latest.Id, latest.Decision, latest.NewEndDate, latest.DecidedAt, latest.Acknowledged, latest.OrderTaskId);
        }
        var counted = tasks.Where(Counts).ToList();
        var probationDays = await settings.Get(OnboardingSettings.ProbationDays, OnboardingSettings.DefaultProbationDays, ct);
        int? day = c.StartDate is { } start && c.Status is CaseStatuses.Probation or CaseStatuses.Extended or CaseStatuses.Completed
            ? Deadlines.DayNumber(start, today) : null;
        // Особистий email — лише тим, хто веде справу (кадровик, рекрутер: лист), а не керівнику чи наставнику за зв'язком.
        var personalEmail = await caseAccess.InScope(c, OnboardingPermissions.CaseWrite, ct) ? c.PersonalEmail : null;
        var canManage = await caseAccess.CanManage(c, ct);

        var exclusions = await AutomationExclusions.Enabled(toggles, ct);
        var excluded = exclusions && c.IsActive
            ? await db.AutomationExclusions.AsNoTracking().FirstOrDefaultAsync(x => x.CaseId == c.Id && x.ResumedAt == null, ct) : null;

        return new CaseCardDto(
            c.Id, c.Source, c.NewcomerName, personalEmail, c.WorkEmail, c.NewcomerUserId, c.PositionName, c.DepartmentId, c.DepartmentName,
            c.StartDate, c.FirstDayTime?.ToString("HH\\:mm"), c.WorkAddress, c.MeetBy, c.ProbationEndDate, c.Status, c.PaperMode,
            c.PositionCheck, c.ManagerUserId, c.ManagerUserId is { } m && users.TryGetValue(m, out var manager) ? manager.Name : null,
            c.MentorUserId, c.MentorUserId is { } n && users.TryGetValue(n, out var mentor) ? mentor.Name : null, c.TemplateId, templateName,
            c.WelcomeSentAt, c.WelcomeVersion, c.WelcomeVersion > 0 && c.WelcomeFingerprint != c.WelcomeContentFingerprint(),
            c.WelcomeDataComplete, day, probationDays, counted.Count(t => t.Status == TaskStatuses.Done), counted.Count, c.CancelReason,
            await Steps(c, tasks, ct), tasks.Select(t => ToDto(t, today, users)).ToList(), await Checkpoints(c.Id, ct),
            decision, canFeedback, VersionOf(db, c), c.ManagerMissing, canManage, caseAccess.IsManager(c) || canManage,
            await caseAccess.CanApprove(c, ct)) 
        {
            HrEvent = await HrEventOf(hrEvents, c.HrEventId, ct),
            AutomationExclusion = excluded is null ? null
                : new AutomationExclusionDto(canManage || caseAccess.IsManager(c) ? excluded.Reason : null, excluded.ExcludedAt, c.PersonId is not null),
            CanExcludeFromAutomation = exclusions && canManage && c.IsActive
        };
    }

    /// <summary>Номер і стан кадрової події справи (HR Admin, <c>hr_event_id</c>); немає події чи HR Admin — null.</summary>
    public static async Task<OnboardingHrEventDto?> HrEventOf(
        IEnumerable<Hrm.Modules.HrAdmin.Contracts.IHrEventLinks> links, Guid? eventId, CancellationToken ct)
    {
        if (eventId is not { } id || links.FirstOrDefault() is not { } source) return null;
        return (await source.Get([id], ct)).GetValueOrDefault(id) is { } e ? new OnboardingHrEventDto(e.EventId, e.Number, e.Status) : null;
    }

    /// <summary>8 кроків прийому (екран 01 прототипу): кроки 2–3 — статус анкети, 4–7 — задачі за <c>process_step</c>, 8 — адаптація.</summary>
    private async Task<List<ProcessStepDto>> Steps(OnboardingCase c, IReadOnlyList<CaseTask> tasks, CancellationToken ct)
    {
        QuestionnaireStatusInfo? questionnaire = null;
        if (c.ApplicationId is { } applicationId)
            foreach (var source in questionnaires)
                if ((questionnaire = await source.Get(applicationId, ct)) is not null) break;

        string TaskStep(int step)
        {
            var own = tasks.Where(t => t.ProcessStep == step && t.Status != TaskStatuses.Cancelled).ToList();
            if (own.Count == 0) return "unknown";
            if (own.All(t => t.Status is TaskStatuses.Done or TaskStatuses.NotNeeded)) return "done";
            return own.Any(t => t.Status is TaskStatuses.Done) ? "in_progress" : "pending";
        }

        var sent = questionnaire is not null;
        var verified = questionnaire?.Status is "verified" or "transferred_1c";
        return
        [
            new(1, "Найм", "done"),
            new(2, "Анкета кандидата надіслана", questionnaire is null ? "unknown" : sent ? "done" : "pending"),
            new(3, "Анкета перевірена кадровиком", questionnaire is null ? "unknown" : verified ? "done" : "pending"),
            new(4, "Внесення в 1С", TaskStep(4)),
            new(5, "Підписання в DocNet", TaskStep(5)),
            new(6, "Доступи й обладнання", TaskStep(6)),
            new(7, "Ознайомлення з документами", TaskStep(7)),
            new(8, "Адаптація", c.Status switch
            {
                CaseStatuses.Preboarding => "pending",
                CaseStatuses.Probation or CaseStatuses.Extended => "in_progress",
                CaseStatuses.Completed => "done",
                _ => "unknown"
            })
        ];
    }

    public static JsonElement ParseObject(string json)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        return doc.RootElement.Clone();
    }
}
