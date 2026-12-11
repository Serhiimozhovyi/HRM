using System.Text.Json;
using Hrm.Modules.AiTasks.Application;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.Veterans.Application;
using Hrm.Modules.Veterans.Contracts;
using Hrm.Modules.Veterans.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>
/// AI-моніторинг ветеранського напряму (PR 3) без БД: нормалізація адрес, домени джерел, простий текст, аудиторії, смислова перевірка результату агента й
/// інваріант webDomains AI Tasks. Дані вигадані (адреси — публічні домени з БВ-1 і вигадані шляхи).
/// </summary>
public class VeteransMonitoringTests
{
    private static readonly VeteranMonitoringSourceRef Mva = new("s01", Guid.NewGuid(), "Мінветеранів", "https://mva.gov.ua", SourceKinds.Site, ["mva.gov.ua"]);
    private static readonly VeteranMonitoringSourceRef Fb = new("s02", Guid.NewGuid(), "Фонд у Facebook", "https://www.facebook.com/veteranfundua", SourceKinds.Facebook, ["facebook.com"]);

    [Theory]
    [InlineData("https://MVA.gov.ua/news/1/?utm_source=x&id=5#top", "https://mva.gov.ua/news/1?id=5")]
    [InlineData("https://mva.gov.ua:443/news/2?fbclid=abc", "https://mva.gov.ua/news/2")]
    [InlineData("https://mva.gov.ua", "https://mva.gov.ua/")]
    public void Urls_are_normalized_without_tracking_and_fragment(string url, string expected) => MonitoringRules.NormalizeUrl(url).ShouldBe(expected);

    [Theory]
    [InlineData("http://mva.gov.ua/news")]
    [InlineData("https://user:pass@mva.gov.ua/news")]
    [InlineData("https://mva.gov.ua:8443/news")]
    [InlineData("ftp://mva.gov.ua/x")]
    [InlineData("/news/1")]
    [InlineData("")]
    public void Unsafe_urls_are_rejected(string url) => MonitoringRules.NormalizeUrl(url).ShouldBeNull();

    [Fact]
    public void Hash_is_stable_for_equivalent_urls()
    {
        MonitoringRules.UrlHash(MonitoringRules.NormalizeUrl("https://mva.gov.ua/a/?utm_medium=y")!)
            .ShouldBe(MonitoringRules.UrlHash(MonitoringRules.NormalizeUrl("https://MVA.gov.ua/a")!));
        MonitoringRules.UrlHash("https://mva.gov.ua/a").Length.ShouldBe(64);
    }

    [Fact]
    public void Host_matches_domain_and_subdomains_only()
    {
        MonitoringRules.HostMatches("mva.gov.ua", ["mva.gov.ua"]).ShouldBeTrue();
        MonitoringRules.HostMatches("www.mva.gov.ua", ["mva.gov.ua"]).ShouldBeTrue();
        MonitoringRules.HostMatches("evilmva.gov.ua", ["mva.gov.ua"]).ShouldBeFalse();
        MonitoringRules.HostMatches("mva.gov.ua.evil.com", ["mva.gov.ua"]).ShouldBeFalse();
        MonitoringRules.IsDomain("mva.gov.ua").ShouldBeTrue();
        MonitoringRules.IsDomain("*.mva.gov.ua").ShouldBeFalse();
        MonitoringRules.IsDomain("https://mva.gov.ua").ShouldBeFalse();
    }

    [Fact]
    public void Plain_text_rejects_html_links_and_addresses()
    {
        MonitoringRules.IsPlainText("Нова програма реабілітації: подати заяву до 2027-01-31").ShouldBeTrue();
        MonitoringRules.IsPlainText("<b>Увага</b>").ShouldBeFalse();
        MonitoringRules.IsPlainText("[тут](https://x.example)").ShouldBeFalse();
        MonitoringRules.IsPlainText("див. https://x.example").ShouldBeFalse();
        MonitoringRules.IsPlainText("див. www.x.example").ShouldBeFalse();
    }

    [Theory]
    [InlineData("Деталі на mva.gov.ua")]
    [InlineData("Пишіть на help@example.org")]
    [InlineData("Сайт example.com/apply")]
    [InlineData("Сайт EXAMPLE.COM")]
    [InlineData("Портал мінвет.укр")]
    [InlineData("Портал xn--b1agh1afp.xn--j1amh")]
    [InlineData("ww\u200Bw.example.org")]
    [InlineData("htt\u200Bps://example.org")]
    [InlineData("<\u202Eb>текст")]
    public void Plain_text_rejects_bare_domains_and_hidden_format_characters(string text) => MonitoringRules.IsPlainText(text).ShouldBeFalse();

    [Theory]
    [InlineData("Звернутися до ЦНАП у м.Київ, т.д. і т.п.")]
    [InlineData("Ст. 12 Закону, п.3.1, сума 1.5 млн грн до 31.03.2027")]
    [InlineData("Програма e-Ветеран і Дія.Освіта для ветеранів")]
    [InlineData("Нова програма реабілітації: подати заяву до 2027-01-31")]
    public void Plain_text_accepts_ordinary_ukrainian_text(string text) => MonitoringRules.IsPlainText(text).ShouldBeTrue();

    [Fact]
    public void Clean_strips_zero_width_and_bidi_characters()
    {
        MonitoringRules.Clean("\u200BПіль\u200Dга\u202E \uFEFF").ShouldBe("Пільга");
        MonitoringRules.Clean("Рядок 1\nРядок 2\u0007").ShouldBe("Рядок 1\nРядок 2");
    }

    [Fact]
    public void Domains_accept_punycode_zones_normalize_idn_and_reject_public_suffixes()
    {
        MonitoringRules.IsDomain("xn--b1agh1afp.xn--j1amh").ShouldBeTrue();
        MonitoringRules.NormalizeDomain(" Мінвет.УКР ").ShouldBe(new System.Globalization.IdnMapping().GetAscii("мінвет.укр"));
        MonitoringRules.IsDomain(MonitoringRules.NormalizeDomain("мінвет.укр")).ShouldBeTrue();
        MonitoringRules.IsDomain("мінвет.укр").ShouldBeFalse();
        AiWebDomains.IsValidHost("xn--b1agh1afp.xn--j1amh").ShouldBeTrue();
        foreach (var zone in new[] { "gov.ua", "com.ua", "org.ua", "net.ua", "in.ua", "kiev.ua" }) MonitoringRules.IsPublicSuffix(zone).ShouldBeTrue(zone);
        MonitoringRules.IsPublicSuffix("mva.gov.ua").ShouldBeFalse();
    }

    [Fact]
    public void Facebook_items_must_be_on_the_source_page_not_on_service_addresses()
    {
        // Сторінка джерела: дописи, фото й відео самої сторінки.
        Validate(Result(Item("https://www.facebook.com/veteranfundua/posts/pfbid02", "s02"))).ShouldBeEmpty();
        Validate(Result(Item("https://m.facebook.com/VeteranFundUA/videos/123", "s02"))).ShouldBeEmpty();
        // Службові адреси спільного домену не прив'язані до сторінки: не приймаються, навіть з назвою сторінки далі в шляху.
        foreach (var url in new[]
                 {
                     "https://www.facebook.com/permalink.php?story_fbid=1&id=2", "https://www.facebook.com/groups/veteranfundua/posts/1",
                     "https://www.facebook.com/share/p/abc", "https://www.facebook.com/watch/?v=1", "https://www.facebook.com/people/veteranfundua/1",
                     "https://www.facebook.com/pages/veteranfundua/1", "https://www.facebook.com/events/1", "https://www.facebook.com/story.php?story_fbid=1&id=2",
                     "https://www.facebook.com/photo/?fbid=1", "https://www.facebook.com/reel/1", "https://www.facebook.com/sharer/sharer.php?u=x",
                     "https://www.facebook.com/l.php?u=https%3A%2F%2Fevil.example", "https://www.facebook.com/login", "https://www.facebook.com/profile.php?id=5",
                     "https://www.facebook.com/", "https://www.facebook.com/otherpage/posts/3"
                 })
            Validate(Result(Item(url, "s02"))).ShouldHaveSingleItem(url).ShouldContain("Facebook");

        // Профіль profile.php: сторінку визначає параметр id.
        var profile = new VeteranMonitoringSourceRef("s03", Guid.NewGuid(), "Профіль", "https://www.facebook.com/profile.php?id=100064", SourceKinds.Facebook, ["facebook.com"]);
        IReadOnlyList<string> ValidateProfile(string url) =>
            VeteranMonitoringValidation.Validate(new VeteranMonitoringResult { Items = [Item(url, "s03")] }, [profile], new HashSet<string>(), 30);
        ValidateProfile("https://www.facebook.com/profile.php?id=100064&sk=posts").ShouldBeEmpty();
        ValidateProfile("https://www.facebook.com/profile.php?id=999").ShouldHaveSingleItem().ShouldContain("Facebook");
        ValidateProfile("https://www.facebook.com/profile.php").ShouldHaveSingleItem().ShouldContain("Facebook");

        MonitoringRules.FacebookPage("https://www.facebook.com/veteranfundua").ShouldBe("veteranfundua");
        MonitoringRules.FacebookPage("https://www.facebook.com/p/Fund-123/").ShouldBe("p/fund-123");
        MonitoringRules.FacebookPage("https://www.facebook.com/profile.php").ShouldBeNull();
        MonitoringRules.FacebookPage("https://www.facebook.com/groups/x").ShouldBeNull();
    }

    [Fact]
    public async Task Cancel_permission_defaults_to_view_permission()
    {
        IAiTaskType type = new FakeType(personal: false, []);
        (await type.CanCancel(Ref("x"), CancellationToken.None)).ShouldBeTrue();
    }

    [Fact]
    public void Audience_maps_to_case_categories()
    {
        PostAudiences.CaseCategories(PostAudiences.Serving).ShouldBe([VeteranCategories.Serving]);
        PostAudiences.CaseCategories(PostAudiences.Veterans).ShouldBe([VeteranCategories.Demobilized, VeteranCategories.Veteran]);
        PostAudiences.CaseCategories(PostAudiences.Both).ShouldBe(VeteranCategories.All);
        PostAudiences.CaseCategories("other").ShouldBeEmpty();
    }

    [Fact]
    public void Rendered_post_has_structure_and_official_source()
    {
        var text = MonitoringRules.Render(Post().Content(), "https://mva.gov.ua/news/1");
        text.ShouldStartWith("Нова програма реабілітації\n\n");
        text.ShouldContain("Що сталося: ");
        text.ShouldContain("Що зробити: ");
        text.ShouldEndWith("Офіційне джерело: https://mva.gov.ua/news/1");
    }

    [Fact]
    public void Valid_result_passes()
    {
        Validate(Result(Item("https://mva.gov.ua/news/1"), Item("https://www.facebook.com/veteranfundua/posts/2", "s02"))).ShouldBeEmpty();
    }

    [Fact]
    public void Foreign_domain_http_repeat_known_and_unknown_ref_are_errors()
    {
        Validate(Result(Item("https://evil.example/news/1"))).ShouldHaveSingleItem().ShouldContain("не належить джерелу");
        Validate(Result(Item("http://mva.gov.ua/news/1"))).ShouldHaveSingleItem().ShouldContain("https");
        Validate(Result(Item("https://mva.gov.ua/news/1"), Item("https://mva.gov.ua/news/1/?utm_source=t"))).ShouldHaveSingleItem().ShouldContain("повторюється");
        Validate(Result(Item("https://mva.gov.ua/news/1")), known: [MonitoringRules.UrlHash("https://mva.gov.ua/news/1")]).ShouldHaveSingleItem().ShouldContain("knownUrls");
        Validate(Result(Item("https://mva.gov.ua/news/1", "s99"))).ShouldContain(e => e.Contains("невідоме джерело"));
        // Інша сторінка того самого домену facebook.com — не джерело.
        Validate(Result(Item("https://www.facebook.com/otherpage/posts/3", "s02"))).ShouldHaveSingleItem().ShouldContain("Facebook");
    }

    [Fact]
    public void Html_lengths_vocabulary_and_limits_are_errors()
    {
        Validate(Result(Item("https://mva.gov.ua/n/1") with { Post = Post() with { WhatHappened = "<script>x</script>" } })).ShouldNotBeEmpty();
        Validate(Result(Item("https://mva.gov.ua/n/2") with { Post = Post() with { Title = new string('а', MonitoringRules.TitleMax + 1) } })).ShouldNotBeEmpty();
        Validate(Result(Item("https://mva.gov.ua/n/3") with { Audience = "everyone" })).ShouldHaveSingleItem().ShouldContain("audience");
        Validate(Result(Item("https://mva.gov.ua/n/4") with { Channels = ["viber"] })).ShouldHaveSingleItem().ShouldContain("channels");
        Validate(Result(Item("https://mva.gov.ua/n/5"), Item("https://mva.gov.ua/n/6")), maxItems: 1).ShouldContain(e => e.Contains("не більше 1"));
        Validate(new VeteranMonitoringResult { Sources = [new() { Ref = "s01", Status = "fine" }] }).ShouldHaveSingleItem().ShouldContain("status");
    }

    [Fact]
    public void Web_domains_are_forbidden_for_tasks_reading_candidate_data()
    {
        var task = Ref("x");
        var safe = new FakeType(personal: false, ["mva.gov.ua", "mva.gov.ua", "facebook.com"]);
        AiWebDomains.Violates(safe, task).ShouldBeFalse();
        AiWebDomains.For(safe, task).ShouldBe(["facebook.com", "mva.gov.ua"]);
        AiWebDomains.RegistrationError([safe]).ShouldBeNull();

        var personal = new FakeType(personal: true, ["mva.gov.ua"]);
        AiWebDomains.Violates(personal, task).ShouldBeTrue();
        Should.Throw<InvalidOperationException>(() => AiWebDomains.For(personal, task));
        AiWebDomains.RegistrationError([safe, personal]).ShouldNotBeNull();

        var invalid = new FakeType(personal: false, ["https://mva.gov.ua/x"]);
        AiWebDomains.Violates(invalid, task).ShouldBeTrue();
        AiWebDomains.Violates(new FakeType(personal: true, []), task).ShouldBeFalse();
    }

    [Fact]
    public async Task Telegram_stub_and_bot_toggle_only_in_local_and_testing()
    {
        static VeteransTelegramOptions Options(string environment, string? adapter) => new(
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [VeteransTelegramOptions.AdapterKey] = adapter }).Build(),
            new Env(environment));
        Options("Production", null).Error.ShouldBeNull();
        Options("Production", null).Adapter.ShouldBe(PublicationAdapters.Manual);
        Options("Production", "stub").Error.ShouldNotBeNull();
        Options("Production", "bot").Error.ShouldNotBeNull();
        Options("Testing", "stub").Error.ShouldBeNull();
        Options("Local", "stub").Error.ShouldBeNull();

        var refused = await Should.ThrowAsync<Hrm.Platform.Domain.AppException>(() => new VeteransTelegramGuard(Options("Production", null)).EnsureCanEnable(VeteransFeatureKeys.TelegramBot));
        refused.Code.ShouldBe("veterans_telegram_bot_unavailable");
        refused.Status.ShouldBe(409);
        await new VeteransTelegramGuard(Options("Production", null)).EnsureCanEnable(VeteransFeatureKeys.Monitoring);
        await new VeteransTelegramGuard(Options("Testing", null)).EnsureCanEnable(VeteransFeatureKeys.TelegramBot);
    }

    private sealed class Env(string name) : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = "/";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    private static IReadOnlyList<string> Validate(VeteranMonitoringResult result, string[]? known = null, int maxItems = 30) =>
        VeteranMonitoringValidation.Validate(result, [Mva, Fb], new HashSet<string>(known ?? []), maxItems);

    private static VeteranMonitoringResult Result(params VeteranMonitoringItem[] items) => new() { Sources = [new() { Ref = "s01", Status = "ok", Reviewed = 5 }], Items = items.ToList() };

    private static VeteranMonitoringItem Item(string url, string source = "s01") => new()
    {
        SourceRef = source, Url = url, Title = "Нова програма реабілітації", Audience = PostAudiences.Veterans, Category = "rehabilitation", Value = FindingValues.High,
        Post = Post(), Channels = [PostChannels.Telegram, PostChannels.Email]
    };

    private static VeteranMonitoringPost Post() => new()
    {
        Title = "Нова програма реабілітації", WhatHappened = "Уряд запустив вигадану програму безоплатної реабілітації.", ForWhom = "Ветерани й демобілізовані",
        WhatYouGet = "Курс реабілітації за рахунок держави", WhatToDo = "Звернутися до сімейного лікаря по направлення", Deadlines = "До 2027-03-31"
    };

    private static AiTaskRef Ref(string subject) => new(Guid.NewGuid(), "test", 1, subject, Guid.NewGuid(), null, JsonDocument.Parse("{}").RootElement.Clone(), null);

    private sealed class FakeType(bool personal, IReadOnlyList<string> domains) : IAiTaskType
    {
        public string Type => "test.web";
        public int Version => 1;
        public string FeatureKey => "test";
        public bool ContainsCandidatePersonalData => personal;
        public TimeSpan Deadline => TimeSpan.FromMinutes(5);
        public string Instructions => "";
        public Type ResultType => typeof(object);
        public Task<AiTaskInput> BuildInput(AiTaskRef task, CancellationToken ct) => throw new NotSupportedException();
        public Task<AiResource?> OpenResource(AiTaskRef task, string resourceRef, CancellationToken ct) => Task.FromResult<AiResource?>(null);
        public IReadOnlyList<string> Validate(AiTaskRef task, object result) => [];
        public Task<bool> CanView(AiTaskRef task, CancellationToken ct) => Task.FromResult(true);
        public IReadOnlyList<string> WebDomains(AiTaskRef task) => domains;
    }
}
