using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Recruiting.Domain;

public static class PublicationStatuses
{
    /// <summary>Рекрутер опублікував сам і вніс посилання; HRM таким оголошенням не керує.</summary>
    public const string Manual = "manual";
    public const string Queued = "queued";
    public const string Published = "published";
    public const string Closing = "closing";
    public const string Closed = "closed";

    /// <summary>Спроби вичерпано. З <see cref="VacancyPublication.ExternalId"/> — не вдалося зняти, без нього — не вдалося опублікувати.</summary>
    public const string Failed = "failed";
}

/// <summary>Оголошення вакансії на сайті: внесене вручну посилання або оголошення, яким HRM керує через адаптер сайту (БВ-6, ADR-0038).</summary>
public sealed class VacancyPublication : Entity
{
    public const int MaxAttempts = 5;
    public const int TextMax = 20_000;

    /// <summary>Паузи між спробами, хвилин; далі — <see cref="PublicationStatuses.Failed"/>.</summary>
    private static readonly int[] RetryMinutes = [15, 60, 240, 720];

    public Guid VacancyId { get; private set; }
    public string Site { get; private set; } = "";
    public string? Url { get; private set; }
    public DateOnly PublishedOn { get; private set; }

    /// <summary>Код сайту з довідника адаптерів; порожньо для внесених вручну.</summary>
    public string? SiteCode { get; private set; }
    public string Status { get; private set; } = PublicationStatuses.Manual;
    public string? Text { get; private set; }
    public string? ExternalId { get; private set; }

    /// <summary>Пояснення для рекрутера: чому не вийшло або чому оголошення знято.</summary>
    public string? Error { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }

    /// <summary>Коли сайт востаннє підтвердив стан оголошення.</summary>
    public DateTimeOffset? SyncedAt { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }

    private VacancyPublication() { }

    public VacancyPublication(Guid vacancyId, string site, string url, DateOnly publishedOn)
    {
        VacancyId = vacancyId;
        Site = site.Trim();
        Url = url.Trim();
        PublishedOn = publishedOn;
    }

    public static VacancyPublication Queue(Guid vacancyId, string siteCode, string site, string text, DateOnly today, DateTimeOffset now)
    {
        var publication = new VacancyPublication
        {
            VacancyId = vacancyId, SiteCode = siteCode, Site = site, Text = text.Trim(), PublishedOn = today
        };
        publication.Request(PublicationStatuses.Queued, now);
        return publication;
    }

    public void Published(string externalId, string url, DateOnly today, DateTimeOffset now)
    {
        Status = PublicationStatuses.Published;
        ExternalId = externalId;
        Url = url;
        PublishedOn = today;
        SyncedAt = now;
        Settle();
    }

    public void Confirmed(DateTimeOffset now) => SyncedAt = now;

    public void RequestClose(DateTimeOffset now)
    {
        switch (Status)
        {
            case PublicationStatuses.Published: Request(PublicationStatuses.Closing, now); break;
            // До сайту оголошення не дійшло: знімати нема чого.
            case PublicationStatuses.Queued or PublicationStatuses.Failed when ExternalId is null: Closed(now); break;
            case PublicationStatuses.Failed: Request(PublicationStatuses.Closing, now); break;
            default: throw new AppException("publication_not_active", "Це оголошення не можна зняти з HRM.", 409);
        }
    }

    public void Closed(DateTimeOffset now, string? reason = null)
    {
        Status = PublicationStatuses.Closed;
        ClosedAt = now;
        Settle();
        Error = reason;
    }

    public void Retry(DateTimeOffset now)
    {
        if (Status != PublicationStatuses.Failed) throw new AppException("publication_not_failed", "Повторити можна лише невдалу дію.", 409);
        Request(ExternalId is null ? PublicationStatuses.Queued : PublicationStatuses.Closing, now);
    }

    /// <summary>Невдала спроба; <paramref name="final"/> — сайт відмовив, повтор без змін не допоможе. Повертає true, якщо спроб більше не буде.</summary>
    public bool Fail(string error, bool final, DateTimeOffset now)
    {
        Attempts++;
        Error = error.Length > 500 ? error[..500] : error;
        if (!final && Attempts < MaxAttempts)
        {
            NextAttemptAt = now.AddMinutes(RetryMinutes[Attempts - 1]);
            return false;
        }
        Status = PublicationStatuses.Failed;
        NextAttemptAt = null;
        return true;
    }

    /// <summary>Повідомити рекрутера, що оголошення потребує уваги.</summary>
    public void Alert(Vacancy vacancy) => Raise(new VacancyPublicationFailed(Guid.CreateVersion7(), Id, vacancy.Id, vacancy.DepartmentId, vacancy.Title, Site, CreatedBy));

    private void Request(string status, DateTimeOffset now)
    {
        Status = status;
        Attempts = 0;
        Error = null;
        NextAttemptAt = now;
        Raise(new VacancyPublicationRequested(Id));
    }

    private void Settle()
    {
        Attempts = 0;
        Error = null;
        NextAttemptAt = null;
    }
}
