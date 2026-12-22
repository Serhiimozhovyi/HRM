using Hrm.Modules.Veterans.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Veterans.Domain;

// AI-моніторинг і дописи (PR 3). Тут лише публічний вміст джерел (назви, URL, переказ новин) і службові поля: ПД немає, тож [Sensitive] не потрібен —
// зміни аудитуються звичайно (TDD veterans-support, «Ізоляція й захист»).

/// <summary>Джерело моніторингу: сайт чи сторінка Facebook. Агент читає лише домени <see cref="Domains"/> активних джерел.</summary>
public sealed class MonitoringSource : Entity
{
    public string Name { get; private set; } = "";
    public string Url { get; private set; } = "";
    public string Kind { get; private set; } = SourceKinds.Site;
    public List<string> Domains { get; private set; } = [];
    public bool Active { get; private set; } = true;
    public DateTimeOffset? LastCheckedAt { get; private set; }
    public string? LastStatus { get; private set; }

    /// <summary>Примітка агента (≤ 300, без ПД): чому заблоковано чи що пішло не так.</summary>
    public string? LastNote { get; private set; }

    private MonitoringSource() { }

    public MonitoringSource(string name, string url, string kind, IReadOnlyList<string> domains, bool active)
    {
        Set(name, url, kind, domains, active);
    }

    public void Set(string name, string url, string kind, IReadOnlyList<string> domains, bool active)
    {
        Name = name;
        Url = url;
        Kind = kind;
        Domains = domains.ToList();
        Active = active;
    }

    public void Checked(DateTimeOffset at, string status, string? note)
    {
        LastCheckedAt = at;
        LastStatus = status;
        LastNote = note;
    }
}

/// <summary>Запуск моніторингу: одна AI-задача <c>veterans.monitoring</c>. Унікальний <c>(run_on) where trigger = 'schedule'</c> — один запуск за розкладом на день.</summary>
public sealed class MonitoringRun : Entity
{
    public Guid? AiTaskId { get; private set; }
    public string Trigger { get; private set; } = MonitoringTriggers.Schedule;

    /// <summary>Null — системний запуск за розкладом.</summary>
    public Guid? RequestedBy { get; private set; }

    public DateOnly RunOn { get; private set; }
    public string Status { get; private set; } = MonitoringRunStatuses.Queued;
    public int ReviewedCount { get; private set; }
    public int NewCount { get; private set; }
    public int DraftedCount { get; private set; }
    public int SkippedCount { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }

    private MonitoringRun() { }

    public MonitoringRun(string trigger, Guid? requestedBy, DateOnly runOn)
    {
        Trigger = trigger;
        RequestedBy = requestedBy;
        RunOn = runOn;
    }

    public bool IsActive => MonitoringRunStatuses.IsActive(Status);

    public void Queued(Guid aiTaskId) => AiTaskId = aiTaskId;

    public void Complete(int reviewed, int fresh, int drafted, int skipped, DateTimeOffset at)
    {
        Status = MonitoringRunStatuses.Completed;
        ReviewedCount = reviewed;
        NewCount = fresh;
        DraftedCount = drafted;
        SkippedCount = skipped;
        FinishedAt = at;
        if (drafted > 0) Raise(new VeteranDraftsReady(Id, drafted));
    }

    /// <summary>AI-задачу не виконано (збій, строк минув, скасовано) або її не вдалося поставити: ручні дописи працюють і без агента (ADR-0011).</summary>
    public void Fail(DateTimeOffset at, bool notify = true)
    {
        Status = MonitoringRunStatuses.Failed;
        FinishedAt = at;
        if (notify) Raise(new VeteranMonitoringFailed(Id));
    }
}

/// <summary>Знайдений матеріал. <c>url_hash</c> (SHA-256 нормалізованого URL) унікальний — дедуплікація між запусками.</summary>
public sealed class FoundItem : Entity
{
    public Guid SourceId { get; private set; }
    public Guid? RunId { get; private set; }
    public string Url { get; private set; } = "";
    public string UrlHash { get; private set; } = "";
    public string Title { get; private set; } = "";
    public DateOnly? PublishedOn { get; private set; }
    public string Audience { get; private set; } = PostAudiences.Both;
    public string Category { get; private set; } = "";
    public string Value { get; private set; } = FindingValues.Low;
    public DateTimeOffset FoundAt { get; private set; }

    private FoundItem() { }

    public FoundItem(Guid sourceId, Guid? runId, string url, string urlHash, string title, DateOnly? publishedOn, string audience, string category, string value,
        DateTimeOffset foundAt)
    {
        SourceId = sourceId;
        RunId = runId;
        Url = url;
        UrlHash = urlHash;
        Title = title;
        PublishedOn = publishedOn;
        Audience = audience;
        Category = category;
        Value = value;
        FoundAt = foundAt;
    }
}

/// <summary>Текст допису за форматом БВ-5.</summary>
public sealed record PostContent(string Title, string WhatHappened, string ForWhom, string WhatYouGet, string WhatToDo, string? Deadlines);

/// <summary>
/// Допис. Стани: <c>draft</c> → <c>approved</c> → <c>published</c>; <c>draft</c> → <c>rejected</c>. Змінювати можна лише чернетку. Погодити може лише людина
/// (<see cref="Approve"/> вимагає користувача): шляху «AI → публікація» немає (БВ-7).
/// </summary>
public sealed class Post : Entity
{
    public Guid? FoundItemId { get; private set; }
    public string Audience { get; private set; } = PostAudiences.Both;
    public string Category { get; private set; } = "";
    public string Title { get; private set; } = "";
    public string WhatHappened { get; private set; } = "";
    public string ForWhom { get; private set; } = "";
    public string WhatYouGet { get; private set; } = "";
    public string WhatToDo { get; private set; } = "";
    public string? Deadlines { get; private set; }
    public string SourceUrl { get; private set; } = "";
    public List<string> SuggestedChannels { get; private set; } = [];
    public string Status { get; private set; } = PostStatuses.Draft;
    public string Origin { get; private set; } = PostOrigins.Manual;
    public Guid? AiTaskId { get; private set; }
    public string? Model { get; private set; }
    public Guid? ReviewedBy { get; private set; }
    public DateTimeOffset? ReviewedAt { get; private set; }
    public string? RejectReason { get; private set; }
    public DateTimeOffset? PublishedAt { get; private set; }
    public int Version { get; private set; } = 1;

    private Post() { }

    public static Post Draft(Guid? foundItemId, string audience, string category, PostContent content, string sourceUrl, IReadOnlyList<string> channels, string origin,
        Guid? aiTaskId, string? model)
    {
        var post = new Post
        {
            FoundItemId = foundItemId, Audience = audience, Category = category, SourceUrl = sourceUrl, SuggestedChannels = channels.ToList(), Origin = origin,
            AiTaskId = aiTaskId, Model = model
        };
        post.Write(content);
        return post;
    }

    public PostContent Content => new(Title, WhatHappened, ForWhom, WhatYouGet, WhatToDo, Deadlines);

    private void Write(PostContent c)
    {
        Title = c.Title;
        WhatHappened = c.WhatHappened;
        ForWhom = c.ForWhom;
        WhatYouGet = c.WhatYouGet;
        WhatToDo = c.WhatToDo;
        Deadlines = c.Deadlines;
    }

    public void EnsureVersion(int expected)
    {
        if (Version == expected) return;
        throw new AppException("veteran_post_version_conflict", "Допис уже змінили: оновіть його й повторіть дію.", 409,
            new Dictionary<string, object?> { ["version"] = Version, ["changedAt"] = UpdatedAt ?? CreatedAt });
    }

    public void EnsureDraft()
    {
        if (Status != PostStatuses.Draft) throw new AppException("veteran_post_not_editable", "Змінювати, погоджувати й відхиляти можна лише чернетку.", 409);
    }

    /// <summary>Зміна чернетки; зміна тексту AI-чернетки ставить <c>ai_edited</c>. Повертає true, якщо щось змінилось.</summary>
    public bool Edit(PostContent content, string audience, string category, string sourceUrl, IReadOnlyList<string> channels)
    {
        EnsureDraft();
        var textChanged = content != Content || sourceUrl != SourceUrl;
        var changed = textChanged || audience != Audience || category != Category || !channels.SequenceEqual(SuggestedChannels);
        if (!changed) return false;
        if (textChanged && Origin == PostOrigins.Ai) Origin = PostOrigins.AiEdited;
        Write(content);
        Audience = audience;
        Category = category;
        SourceUrl = sourceUrl;
        SuggestedChannels = channels.ToList();
        Version++;
        return true;
    }

    /// <summary>Погодження людиною (<paramref name="reviewer"/> — користувач з <c>veterans.post.review</c>). Публікації створює сервіс погодження.</summary>
    public void Approve(Guid reviewer, DateTimeOffset at)
    {
        EnsureDraft();
        Status = PostStatuses.Approved;
        ReviewedBy = reviewer;
        ReviewedAt = at;
        Version++;
    }

    public void Reject(Guid reviewer, DateTimeOffset at, string reason)
    {
        EnsureDraft();
        Status = PostStatuses.Rejected;
        ReviewedBy = reviewer;
        ReviewedAt = at;
        RejectReason = reason;
        Version++;
    }

    /// <summary>Усі публікації виконано: допис <c>published</c> (версія не змінюється: це наслідок публікацій, а не правка допису).</summary>
    public void MarkPublished(DateTimeOffset at)
    {
        if (Status != PostStatuses.Approved) return;
        Status = PostStatuses.Published;
        PublishedAt = at;
    }
}

/// <summary>Історія допису (лише вставка).</summary>
public sealed class PostEvent : Entity
{
    public Guid PostId { get; private set; }
    public DateTimeOffset At { get; private set; }

    /// <summary>Null — система (агент, розсилка).</summary>
    public Guid? ActorUserId { get; private set; }

    public string Kind { get; private set; } = "";
    public string? Channel { get; private set; }

    private PostEvent() { }

    public PostEvent(Guid postId, DateTimeOffset at, Guid? actor, string kind, string? channel = null)
    {
        PostId = postId;
        At = at;
        ActorUserId = actor;
        Kind = kind;
        Channel = channel;
    }
}

/// <summary>Публікація допису в один канал. Унікальний <c>(post_id, channel)</c>.</summary>
public sealed class Publication : Entity
{
    public Guid PostId { get; private set; }
    public string Channel { get; private set; } = "";
    public string Adapter { get; private set; } = "";
    public string Status { get; private set; } = PublicationStatuses.Pending;
    public string? ExternalUrl { get; private set; }
    public int? RecipientsCount { get; private set; }
    public Guid? DoneBy { get; private set; }
    public DateTimeOffset? DoneAt { get; private set; }

    /// <summary>Код причини збою (без ПД): <c>distribution_disabled</c>, <c>support_not_approved</c> тощо.</summary>
    public string? FailureReason { get; private set; }

    private Publication() { }

    /// <summary>Публікацію в Telegram людина може позначити сама: ручну — коли очікує, публікацію бота — після збою.</summary>
    public bool CanMarkDone => Channel == PostChannels.Telegram && Status is PublicationStatuses.Pending or PublicationStatuses.Failed;

    public Publication(Guid postId, string channel, string adapter, string status)
    {
        PostId = postId;
        Channel = channel;
        Adapter = adapter;
        Status = status;
        if (status == PublicationStatuses.Queued) Raise(new VeteranPublicationQueued(Id, channel));
    }

    public bool IsDone => Status == PublicationStatuses.Done;

    public void Done(Guid? by, DateTimeOffset at, string? externalUrl, int? recipients)
    {
        Status = PublicationStatuses.Done;
        DoneBy = by;
        DoneAt = at;
        ExternalUrl = externalUrl;
        RecipientsCount = recipients;
        FailureReason = null;
    }

    public void Failed(string reason)
    {
        Status = PublicationStatuses.Failed;
        FailureReason = reason;
    }

    /// <summary>Повтор невдалої розсилки: знову в чергу Notifications.</summary>
    public void Retry()
    {
        if (Status != PublicationStatuses.Failed)
            throw new AppException("veteran_publication_not_failed", "Повторити можна лише невдалу публікацію.", 409);
        Status = PublicationStatuses.Queued;
        FailureReason = null;
        Raise(new VeteranPublicationQueued(Id, Channel));
    }
}
