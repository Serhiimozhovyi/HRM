using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Recruiting.Domain;

public static class InterviewKinds
{
    public const string Hr = "hr";
    public const string Manager = "manager";
    public const string Final = "final";
    public static readonly IReadOnlyList<string> All = [Hr, Manager, Final];
}

public static class InterviewFormats
{
    public const string Online = "online";
    public const string Office = "office";
    public const string Phone = "phone";
    public static readonly IReadOnlyList<string> All = [Online, Office, Phone];
}

public static class InterviewStatuses
{
    public const string Planned = "planned";
    public const string Done = "done";
    public const string NoShow = "no_show";
    public const string Cancelled = "cancelled";
    public static readonly IReadOnlyList<string> All = [Planned, Done, NoShow, Cancelled];
}

/// <summary>Співбесіда за заявкою кандидата (БВ-14). Оцінки й рішення лишаються в карті найму; тут — лише час, місце, учасники й підсумок «відбулась».</summary>
public sealed class Interview : Entity
{
    public Guid ApplicationId { get; private set; }
    public string Kind { get; private set; } = InterviewKinds.Hr;
    public string Format { get; private set; } = InterviewFormats.Online;

    /// <summary>Посилання на зустріч або адреса; потрапляє в лист кандидату.</summary>
    [Sensitive] public string? Place { get; private set; }

    /// <summary>Внутрішня примітка для учасників; кандидату не надсилається.</summary>
    [Sensitive] public string? Note { get; private set; }
    public DateTimeOffset StartsAt { get; private set; }
    public DateTimeOffset EndsAt { get; private set; }
    public string Status { get; private set; } = InterviewStatuses.Planned;
    public string? CancelReason { get; private set; }

    /// <summary>Хто веде співбесіду: отримує сповіщення разом з учасниками.</summary>
    public Guid? OrganizerUserId { get; private set; }

    /// <summary>Номер зміни (SEQUENCE в .ics і ключ листів): росте з кожним перенесенням і скасуванням.</summary>
    public int Sequence { get; private set; }

    /// <summary>Чи повідомляти кандидата листами про цю співбесіду.</summary>
    public bool NotifyCandidate { get; private set; }
    public DateTimeOffset? RemindedAt { get; private set; }

    private Interview() { }

    public static Interview Plan(Guid applicationId, InterviewTerms terms, Guid? organizer)
    {
        var interview = new Interview { ApplicationId = applicationId, OrganizerUserId = organizer };
        interview.Set(terms);
        interview.Raise(new InterviewChanged(interview.Id, applicationId, InterviewChanges.Scheduled, 0, []));
        return interview;
    }

    public void Move(InterviewTerms terms, IReadOnlyList<Guid> removedParticipants)
    {
        EnsurePlanned();
        Set(terms);
        Sequence++;
        RemindedAt = null;
        Raise(new InterviewChanged(Id, ApplicationId, InterviewChanges.Moved, Sequence, removedParticipants));
    }

    public void Cancel(string? reason)
    {
        EnsurePlanned();
        Status = InterviewStatuses.Cancelled;
        CancelReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        Sequence++;
        Raise(new InterviewChanged(Id, ApplicationId, InterviewChanges.Cancelled, Sequence, []));
    }

    /// <summary>Заявку закрито: співбесіда вже не потрібна. Кандидат отримує лист про рішення, тож окремого скасування не шлемо.</summary>
    public void CancelBecauseClosed()
    {
        NotifyCandidate = false;
        Cancel("Заявку кандидата закрито");
    }

    public void Complete(bool attended, DateTimeOffset now)
    {
        EnsurePlanned();
        if (StartsAt > now) throw new AppException("interview_not_started", "Співбесіда ще не почалася: підсумок можна поставити після її початку.", 409);
        Status = attended ? InterviewStatuses.Done : InterviewStatuses.NoShow;
    }

    public void Remind(DateTimeOffset now)
    {
        if (Status != InterviewStatuses.Planned || RemindedAt is not null) return;
        RemindedAt = now;
        Raise(new InterviewReminder(Id, ApplicationId, Sequence));
    }

    private void Set(InterviewTerms t)
    {
        Kind = t.Kind;
        Format = t.Format;
        Place = string.IsNullOrWhiteSpace(t.Place) ? null : t.Place.Trim();
        Note = string.IsNullOrWhiteSpace(t.Note) ? null : t.Note.Trim();
        StartsAt = t.StartsAt;
        EndsAt = t.EndsAt;
        NotifyCandidate = t.NotifyCandidate;
    }

    private void EnsurePlanned()
    {
        if (Status != InterviewStatuses.Planned) throw new AppException("interview_not_planned", "Співбесіду вже завершено або скасовано.", 409);
    }
}

public sealed record InterviewTerms(
    string Kind, string Format, string? Place, string? Note, DateTimeOffset StartsAt, DateTimeOffset EndsAt, bool NotifyCandidate);

public sealed class InterviewParticipant : Entity
{
    public Guid InterviewId { get; private set; }
    public Guid UserId { get; private set; }

    private InterviewParticipant() { }

    public InterviewParticipant(Guid interviewId, Guid userId)
    {
        InterviewId = interviewId;
        UserId = userId;
    }
}
