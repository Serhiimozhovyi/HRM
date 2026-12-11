namespace Hrm.Modules.Veterans.Application;

// ---- PR 3: моніторинг і дописи (імена схем OpenAPI з префіксом Veteran). Лише публічний вміст джерел, без ПД. ----

public sealed record VeteranSourceDto(
    Guid Id, string Name, string Url, string Kind, IReadOnlyList<string> Domains, bool Active, DateTimeOffset? LastCheckedAt, string? LastStatus, string? LastNote);

/// <summary>Джерело: назва (≤ 120), https-адреса, вид (<c>site</c>, <c>facebook</c>), домени (за замовчуванням — хост адреси), активність.</summary>
public sealed record VeteranSourceRequest(string? Name, string? Url, string? Kind, IReadOnlyList<string>? Domains, bool? Active);

/// <summary>
/// Запуск моніторингу. <c>Status</c>: <c>queued</c>, <c>running</c> (агент захопив задачу), <c>completed</c>, <c>failed</c>. Лічильники: переглянуто, нових, чернеток,
/// пропущено (без дії й дублікати) — для плитки «Відбір агента».
/// </summary>
public sealed record VeteranMonitoringRunDto(
    Guid Id, string Trigger, string Status, Guid? AiTaskId, DateOnly RunOn, int ReviewedCount, int NewCount, int DraftedCount, int SkippedCount,
    DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt);

public sealed record VeteranMonitoringRunPage(IReadOnlyList<VeteranMonitoringRunDto> Items, string? NextCursor);

public sealed record VeteranPostRowDto(
    Guid Id, string Title, string Audience, string Category, string? Value, string Status, string Origin, string SourceUrl, IReadOnlyList<string> SuggestedChannels,
    DateTimeOffset CreatedAt, int Version);

public sealed record VeteranPostListResult(IReadOnlyList<VeteranPostRowDto> Items, string? NextCursor, int Total);

/// <summary>Знахідка агента, з якої зроблено допис.</summary>
public sealed record VeteranFoundItemDto(Guid Id, string Url, string Title, DateOnly? PublishedOn, string Value, string? SourceName, DateTimeOffset FoundAt);

/// <summary>Дані AI для AI-чернетки: модель і час створення.</summary>
public sealed record VeteranPostAiDto(string? Model, DateTimeOffset CreatedAt);

/// <summary>Публікація в канал. <c>FailureReason</c> — код причини збою розсилки (без ПД).</summary>
public sealed record VeteranPublicationDto(
    Guid Id, string Channel, string Adapter, string Status, string? ExternalUrl, int? RecipientsCount, VeteranUserRefDto? DoneBy, DateTimeOffset? DoneAt, string? FailureReason);

public sealed record VeteranPostEventDto(DateTimeOffset At, string Kind, VeteranUserRefDto? Actor, string? Channel);

/// <summary>Допис: поля БВ-5, аудиторія, категорія, цінність знахідки, джерело, канали, стан, походження й історія.</summary>
public sealed record VeteranPostDto(
    Guid Id, string Title, string WhatHappened, string ForWhom, string WhatYouGet, string WhatToDo, string? Deadlines, string Audience, string Category, string? Value,
    string SourceUrl, IReadOnlyList<string> SuggestedChannels, string Status, string Origin, VeteranPostAiDto? Ai, VeteranFoundItemDto? FoundItem,
    VeteranUserRefDto? ReviewedBy, DateTimeOffset? ReviewedAt, string? RejectReason, DateTimeOffset? PublishedAt, IReadOnlyList<VeteranPublicationDto> Publications,
    IReadOnlyList<VeteranPostEventDto> History, DateTimeOffset CreatedAt, int Version);

/// <summary>
/// Ручний допис чи зміна чернетки (поля БВ-5, простий текст): <c>Version</c> — лише для зміни. <c>SuggestedChannels</c> — з <c>telegram</c>, <c>email</c>,
/// <c>inapp</c>.
/// </summary>
public sealed record VeteranPostRequest(
    string? Audience, string? Category, string? Title, string? WhatHappened, string? ForWhom, string? WhatYouGet, string? WhatToDo, string? Deadlines, string? SourceUrl,
    IReadOnlyList<string>? SuggestedChannels, int? Version);

/// <summary>Погодження й публікація: версія чернетки й канали (непорожній набір з <c>telegram</c>, <c>email</c>, <c>inapp</c>).</summary>
public sealed record VeteranPostApproveRequest(int Version, IReadOnlyList<string>? Channels);

/// <summary>Відхилення з причиною (≤ 300).</summary>
public sealed record VeteranPostRejectRequest(int Version, string? Reason);

/// <summary>Готовий текст для каналу (Telegram — для копіювання).</summary>
public sealed record VeteranPostPreviewDto(string Channel, string Text);

/// <summary>Позначка «Опубліковано» ручної публікації в Telegram: необов'язкове https-посилання на допис у каналі.</summary>
public sealed record VeteranPublicationDoneRequest(string? ExternalUrl);
