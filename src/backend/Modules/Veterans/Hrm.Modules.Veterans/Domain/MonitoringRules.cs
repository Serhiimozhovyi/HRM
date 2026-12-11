using System.Globalization;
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
    /// Перші сегменти шляху facebook.com, що не є назвою сторінки (службові адреси, групи, профілі, відео, «поділитися», переходи): з ними адреса
    /// джерела чи матеріалу не прив'язана до сторінки, тож не приймається. <c>profile.php</c> — окремо: сторінка визначається параметром <c>id</c>.
    /// </summary>
    public static readonly IReadOnlySet<string> FacebookReservedSegments = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "groups", "people", "pages", "pg", "watch", "share", "sharer", "sharer.php", "events", "story.php", "permalink.php", "photo", "photo.php", "photos",
        "reel", "reels", "l.php", "login", "login.php", "logout.php", "home.php", "hashtag", "search", "marketplace", "gaming", "video.php", "videos", "media",
        "stories", "notes", "help", "privacy", "policies", "policy.php", "settings", "messages", "friends", "dialog", "plugins", "ads", "business", "fundraisers",
        "live", "posts", "permalink", "story", "profile", "checkpoint", "recover", "r.php", "index.php", "bookmarks", "notifications", "places", "jobs", "lite",
        "public", "directory", "about", "legal", "terms", "careers", "commerce", "games", "apps", "developers", "events.php"
    };

    /// <summary>
    /// Ключ сторінки Facebook за адресою: перший сегмент шляху (назва сторінки, нижній регістр), <c>profile.php?id=…</c> — <c>profile.php?id={цифри}</c>,
    /// новий формат <c>/p/{назва}</c> — <c>p/{назва}</c>. null — службова адреса (<see cref="FacebookReservedSegments"/>), профіль без <c>id</c> чи без шляху.
    /// </summary>
    public static string? FacebookPage(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return null;
        var first = Uri.UnescapeDataString(segments[0]).ToLowerInvariant();
        if (first == "profile.php")
        {
            var id = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2))
                .Where(p => p.Length == 2 && p[0].Equals("id", StringComparison.OrdinalIgnoreCase)).Select(p => p[1]).FirstOrDefault();
            return id is { Length: > 0 and <= 30 } && id.All(char.IsAsciiDigit) ? $"profile.php?id={id}" : null;
        }
        if (first == "p") return segments.Length > 1 ? $"p/{Uri.UnescapeDataString(segments[1]).ToLowerInvariant()}" : null;
        if (FacebookReservedSegments.Contains(first) || first.Contains('?') || first.Length == 0) return null;
        return first;
    }

    /// <summary>
    /// Сторінка соцмережі (джерело <c>facebook</c>): адреса елемента має бути на тій самій сторінці (домен facebook.com спільний для всіх сторінок) — ключ
    /// <see cref="FacebookPage"/> обох адрес визначений і збігається. Службові адреси (<c>permalink.php</c>, <c>share/…</c>, <c>groups/…</c>) не приймаються.
    /// </summary>
    public static bool SamePage(string url, string sourceUrl) =>
        FacebookPage(sourceUrl) is { } page && string.Equals(FacebookPage(url), page, StringComparison.Ordinal);

    /// <summary>
    /// Публічні суфікси (зона, де реєструють домени різні власники): такий домен джерела відкрив би агенту всі сайти зони (напр. <c>gov.ua</c>).
    /// Невеликий перелік поширених зон; одиночна зона (<c>ua</c>, <c>com</c>) і так не проходить <see cref="IsDomain"/>.
    /// </summary>
    public static readonly IReadOnlySet<string> PublicSuffixes = new HashSet<string>(StringComparer.Ordinal)
    {
        "gov.ua", "com.ua", "org.ua", "net.ua", "in.ua", "kiev.ua", "kyiv.ua", "edu.ua", "co.ua", "biz.ua", "pp.ua", "mil.ua", "lviv.ua", "odesa.ua", "dp.ua",
        "kharkov.ua", "kharkiv.ua", "zp.ua", "if.ua", "lg.ua", "te.ua", "vn.ua", "ck.ua", "cn.ua", "km.ua", "kr.ua", "ks.ua", "lt.ua", "lutsk.ua", "mk.ua",
        "od.ua", "pl.ua", "rv.ua", "sm.ua", "sumy.ua", "uz.ua", "zt.ua", "cv.ua", "kh.ua", "co.uk", "org.uk", "gov.uk", "ac.uk", "com.pl", "org.pl", "gov.pl",
        "github.io", "blogspot.com", "appspot.com", "herokuapp.com", "netlify.app", "vercel.app", "pages.dev", "web.app", "firebaseapp.com"
    };

    /// <summary>Домен — публічний суфікс (<see cref="PublicSuffixes"/>): джерелом бути не може.</summary>
    public static bool IsPublicSuffix(string domain) => PublicSuffixes.Contains(domain.ToLowerInvariant().TrimEnd('.'));

    /// <summary>
    /// Домен у вигляді для <see cref="IsDomain"/>: обрізаний, нижній регістр, IDN (напр. <c>мінвет.укр</c>) — у punycode через <see cref="IdnMapping"/>.
    /// Некоректний IDN повертається як є (його відхилить <see cref="IsDomain"/>).
    /// </summary>
    public static string NormalizeDomain(string? value)
    {
        var d = (value ?? "").Trim().TrimEnd('.').ToLowerInvariant();
        if (d.All(char.IsAscii)) return d;
        try
        {
            return new IdnMapping().GetAscii(d).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return d;
        }
    }

    // Зона — латинські літери або punycode (xn--…, напр. .укр = xn--j1amh).
    [GeneratedRegex(@"^(?=.{4,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+([a-z]{2,63}|xn--[a-z0-9-]{1,59})$", RegexOptions.CultureInvariant)]
    private static partial Regex DomainPattern();

    /// <summary>Домен для <c>WebFetch(domain:…)</c>: ASCII (punycode), нижній регістр, без схеми, шляху, порту й зірочок.</summary>
    public static bool IsDomain(string? value) => value is not null && DomainPattern().IsMatch(value);

    [GeneratedRegex(@"<\s*[a-zA-Z/!]|\[[^\]]*\]\s*\(|https?://|www\.", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex MarkupPattern();

    /// <summary>
    /// «Голий» домен чи email, які поштові клієнти й месенджери самі роблять посиланням (<c>mva.gov.ua</c>, <c>example.com/x</c>, <c>a@b.org</c>): мітки з
    /// літер, цифр і дефісів через крапку, остання — латинська зона з двох і більше літер, punycode (<c>xn--…</c>) або <c>укр</c>. Звичайний український
    /// текст («м.Київ», «т.д.», «ст.5», «1.5») не підпадає: кирилична «зона» (крім <c>укр</c>) і цифри не рахуються.
    /// </summary>
    [GeneratedRegex(@"(?<![\w-])[\w-]+(\.[\w-]+)*\.([a-z]{2,63}|xn--[a-z0-9-]+|укр)(?![\w-])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex BareDomainPattern();

    /// <summary>
    /// Простий текст: без HTML, markdown-посилань, адрес і «голих» доменів (посилання на джерело — лише окремим полем URL). Перевіряється текст без невидимих
    /// символів форматування (<see cref="Clean"/>), щоб їх не можна було вставити всередину адреси.
    /// </summary>
    public static bool IsPlainText(string? text)
    {
        if (text is null) return true;
        var visible = StripFormat(text);
        return !MarkupPattern().IsMatch(visible) && !BareDomainPattern().IsMatch(visible);
    }

    /// <summary>
    /// Прибирає керівні символи (крім переносу рядка), невидимі символи форматування Unicode (категорія Cf: нульової ширини, керування напрямком тексту,
    /// м'який перенос) і пробіли на краях.
    /// </summary>
    public static string Clean(string? text) => StripFormat(new string((text ?? "").Where(c => !char.IsControl(c) || c == '\n').ToArray())).Trim();

    private static string StripFormat(string text) =>
        text.Any(c => char.GetUnicodeCategory(c) == UnicodeCategory.Format) ? new string(text.Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray()) : text;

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
