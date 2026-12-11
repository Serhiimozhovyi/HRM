using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Hrm.Modules.Veterans.Domain;

/// <summary>Правила моніторингу й дописів без БД і HTTP: межі довжин БВ-5, нормалізація URL і хеш, домени джерел, простий текст.</summary>
public static partial class MonitoringRules
{
    public const int TitleMax = 120;
    public const int WhatHappenedMax = 600;
    public const int ForWhomMax = 200;
    public const int WhatYouGetMax = 400;
    public const int WhatToDoMax = 400;
    public const int DeadlinesMax = 200;
    public const int RejectReasonMax = 300;
    public const int SourceNameMax = 120;
    public const int NoteMax = 300;
    public const int UrlMax = 2000;
    public const int DomainsMax = 10;

    private static readonly string[] TrackingParameters = ["fbclid", "gclid", "yclid", "mc_cid", "mc_eid"];

    /// <summary>
    /// Нормалізований https-URL для дедуплікації: схема й хост у нижньому регістрі, без порту за замовчуванням, фрагмента, параметрів <c>utm_*</c> і трекерів,
    /// без кінцевої «/» у шляху. null — не абсолютний https-URL, з обліковими даними, нестандартним портом чи довший за <see cref="UrlMax"/>.
    /// </summary>
    public static string? NormalizeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > UrlMax) return null;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        if (!string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort || uri.HostNameType != UriHostNameType.Dns) return null;
        var host = uri.IdnHost.ToLowerInvariant().TrimEnd('.');
        var path = uri.AbsolutePath;
        if (path.Length > 1) path = path.TrimEnd('/');
        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p =>
            {
                var name = p.Split('=')[0].ToLowerInvariant();
                return !name.StartsWith("utm_", StringComparison.Ordinal) && !TrackingParameters.Contains(name);
            }).ToList();
        return $"https://{host}{path}{(query.Count == 0 ? "" : "?" + string.Join('&', query))}";
    }

    /// <summary>SHA-256 нормалізованого URL (hex, нижній регістр): унікальний ключ <c>found_item.url_hash</c>.</summary>
    public static string UrlHash(string normalizedUrl) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedUrl)));

    /// <summary>Хост збігається з доменом джерела або є його піддоменом (<c>news.mva.gov.ua</c> для <c>mva.gov.ua</c>).</summary>
    public static bool HostMatches(string host, IEnumerable<string> domains)
    {
        host = host.ToLowerInvariant().TrimEnd('.');
        return domains.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal));
    }

    /// <summary>
    /// Сторінка соцмережі (джерело <c>facebook</c>): адреса елемента має бути на тій самій сторінці — перший сегмент шляху збігається з адресою джерела
    /// (домен facebook.com спільний для всіх сторінок).
    /// </summary>
    public static bool SamePage(string url, string sourceUrl)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var item) || !Uri.TryCreate(sourceUrl, UriKind.Absolute, out var source)) return false;
        var page = source.AbsolutePath.Trim('/').Split('/')[0];
        if (page.Length == 0) return false;
        var first = item.AbsolutePath.Trim('/').Split('/')[0];
        return string.Equals(first, page, StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"^(?=.{4,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex DomainPattern();

    /// <summary>Домен для <c>WebFetch(domain:…)</c>: ASCII (punycode), нижній регістр, без схеми, шляху, порту й зірочок.</summary>
    public static bool IsDomain(string? value) => value is not null && DomainPattern().IsMatch(value);

    [GeneratedRegex(@"<\s*[a-zA-Z/!]|\[[^\]]*\]\s*\(|https?://|www\.", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex MarkupPattern();

    /// <summary>Простий текст: без HTML, markdown-посилань і адрес (посилання на джерело — лише окремим полем URL).</summary>
    public static bool IsPlainText(string? text) => text is null || !MarkupPattern().IsMatch(text);

    /// <summary>Прибирає керівні символи (крім переносу рядка) і пробіли на краях.</summary>
    public static string Clean(string? text) => new string((text ?? "").Where(c => !char.IsControl(c) || c == '\n').ToArray()).Trim();

    /// <summary>Помилки тексту допису (поле: що не так); порожньо — гаразд.</summary>
    public static IReadOnlyList<string> CheckContent(PostContent c, string prefix = "")
    {
        var errors = new List<string>();
        void Field(string name, string? value, int max, bool required)
        {
            var v = value ?? "";
            if (required && v.Trim().Length == 0) errors.Add($"{prefix}{name}: поле обов'язкове.");
            else if (v.Length > max) errors.Add($"{prefix}{name}: не більше {max} символів.");
            if (!IsPlainText(v)) errors.Add($"{prefix}{name}: лише простий текст, без HTML, markdown-посилань і адрес.");
        }
        Field("title", c.Title, TitleMax, true);
        Field("whatHappened", c.WhatHappened, WhatHappenedMax, true);
        Field("forWhom", c.ForWhom, ForWhomMax, true);
        Field("whatYouGet", c.WhatYouGet, WhatYouGetMax, true);
        Field("whatToDo", c.WhatToDo, WhatToDoMax, true);
        Field("deadlines", c.Deadlines, DeadlinesMax, false);
        return errors;
    }

    /// <summary>Текст для каналу (Telegram — для копіювання координатором): заголовок, поля БВ-5 і офіційне джерело.</summary>
    public static string Render(PostContent c, string sourceUrl) => $"{c.Title}\n\n{Body(c)}\nОфіційне джерело: {sourceUrl}";

    /// <summary>Поля БВ-5 без заголовка й джерела (тіло листа й повідомлення в застосунку; шаблон додає джерело).</summary>
    public static string Body(PostContent c)
    {
        var lines = new List<string> { $"Що сталося: {c.WhatHappened}", $"Для кого: {c.ForWhom}", $"Що можна отримати: {c.WhatYouGet}", $"Що зробити: {c.WhatToDo}" };
        if (!string.IsNullOrWhiteSpace(c.Deadlines)) lines.Add($"Строки: {c.Deadlines}");
        return string.Join('\n', lines);
    }
}
