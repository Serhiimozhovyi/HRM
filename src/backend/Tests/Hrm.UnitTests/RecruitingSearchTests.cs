using System.Text.Json.Nodes;
using Hrm.Modules.Recruiting.Application;
using Hrm.Platform.Domain;
using Hrm.Platform.Idempotency;
using Hrm.Platform.Security;
using Shouldly;
using SortDirection = Hrm.Modules.Recruiting.Application.SortDirection;

namespace Hrm.UnitTests;

public class SearchTermParserTests
{
    [Fact]
    public void Empty_query_means_no_search()
    {
        SearchTermParser.Parse(null).ShouldBeNull();
        SearchTermParser.Parse("   ").ShouldBeNull();
    }

    [Fact]
    public void Uuid_matches_a_candidate_or_an_application_id()
    {
        var id = Guid.NewGuid();

        var term = SearchTermParser.Parse($"  {id}  ")!;

        term.Id.ShouldBe(id);
        term.Name.ShouldBeNull();
        term.PhoneDigits.ShouldBeNull();
    }

    [Theory]
    [InlineData("К-1042", 1042L, null)]
    [InlineData("к1042", 1042L, null)]
    [InlineData("K-1042", 1042L, null)]
    [InlineData("k 7", 7L, null)]
    [InlineData("Н-17", null, 17L)]
    [InlineData("n-17", null, 17L)]
    [InlineData("#1042", 1042L, 1042L)]
    [InlineData("1042", 1042L, 1042L)]
    [InlineData("7", 7L, 7L)]
    public void Numbers_with_or_without_prefix_find_candidate_and_or_application(string q, long? candidate, long? application)
    {
        var term = SearchTermParser.Parse(q)!;

        term.CandidateNumber.ShouldBe(candidate);
        term.ApplicationNumber.ShouldBe(application);
        term.PhoneDigits.ShouldBeNull();
        term.Name.ShouldBeNull();
    }

    [Fact]
    public void Prefixed_number_is_never_a_phone_even_with_many_digits()
    {
        var term = SearchTermParser.Parse("К-1234567")!;

        term.CandidateNumber.ShouldBe(1234567);
        term.PhoneDigits.ShouldBeNull();
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("067123")]
    public void Five_to_seven_plain_digits_are_a_number_and_a_phone_part(string q)
    {
        var term = SearchTermParser.Parse(q)!;

        term.CandidateNumber.ShouldNotBeNull();
        term.PhoneDigits.ShouldNotBeNull();
    }

    [Theory]
    [InlineData("067 123", "67123")]
    [InlineData("+38067123", "38067123")]
    [InlineData("+38 (067) 123-45-67", "380671234567")]
    [InlineData("0671234567", "671234567")]
    [InlineData("12345678", "12345678")]
    public void Phone_digits_drop_separators_and_the_national_zero(string q, string expected)
    {
        var term = SearchTermParser.Parse(q)!;

        term.PhoneDigits.ShouldBe(expected);
        term.Name.ShouldBeNull();
        term.Email.ShouldBeNull();
    }

    [Fact]
    public void Query_with_at_sign_is_an_email_part_in_lower_case()
    {
        var term = SearchTermParser.Parse("  Olena.K@Example.UA ")!;

        term.Email.ShouldBe("olena.k@example.ua");
        term.Name.ShouldBeNull();
    }

    [Theory]
    [InlineData("Ковальчук", "kovalchuk")]
    [InlineData("kovalch", "kovalch")]
    [InlineData("Олена  Ковальчук", "olena kovalchuk")]
    [InlineData("Їжак", "yizhak")]
    public void Name_is_normalized_like_the_candidate_keys(string q, string expected) =>
        SearchTermParser.Parse(q)!.Name.ShouldBe(expected);

    [Theory]
    [InlineData("ab")]
    [InlineData("Ян")]
    [InlineData("a@")]
    [InlineData("12 3")]
    [InlineData("+38 06")]
    [InlineData("''''")]
    public void Too_short_queries_are_rejected_with_search_too_short(string q)
    {
        var error = Should.Throw<AppException>(() => SearchTermParser.Parse(q));

        error.Code.ShouldBe("search_too_short");
        error.Status.ShouldBe(400);
    }

    [Fact]
    public void The_request_never_prints_the_search_text()
    {
        var request = new CandidateSearchRequest(Guid.NewGuid(), "Ковальчук Олена +380671234567", null, null, null, 10, null);

        request.ToString().ShouldNotContain("Ковальчук");
        request.ToString().ShouldNotContain("380671234567");
    }
}

public class CandidateCursorTests
{
    private const string Hash = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void Cursor_round_trips_and_is_url_safe()
    {
        var id = Guid.CreateVersion7();
        var text = new CandidateCursor("fullName", "asc", "Є/І+Ї=", id, Hash).Encode();

        text.ShouldNotContain('+');
        text.ShouldNotContain('/');
        text.ShouldNotContain('=');
        var cursor = CandidateCursor.Decode(text, Hash);
        cursor.Field.ShouldBe("fullName");
        cursor.Direction.ShouldBe("asc");
        cursor.Value.ShouldBe("Є/І+Ї=");
        cursor.Id.ShouldBe(id);
    }

    [Fact]
    public void A_forged_hash_or_another_request_is_cursor_invalid()
    {
        var text = new CandidateCursor("number", "desc", "5", Guid.NewGuid(), Hash).Encode();

        Should.Throw<AppException>(() => CandidateCursor.Decode(text, Hash.Replace('0', '1'))).Code.ShouldBe("cursor_invalid");
        var forged = new CandidateCursor("number", "desc", "5", Guid.NewGuid(), "forged").Encode();
        var error = Should.Throw<AppException>(() => CandidateCursor.Decode(forged, Hash));
        error.Code.ShouldBe("cursor_invalid");
        error.Status.ShouldBe(400);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-cursor")]
    [InlineData("e30")]
    [InlineData("%%%")]
    public void Garbage_is_cursor_invalid(string text) =>
        Should.Throw<AppException>(() => CandidateCursor.Decode(text, Hash)).Code.ShouldBe("cursor_invalid");

    [Fact]
    public void An_unknown_direction_is_cursor_invalid()
    {
        var text = new CandidateCursor("number", "sideways", "5", Guid.NewGuid(), Hash).Encode();

        Should.Throw<AppException>(() => CandidateCursor.Decode(text, Hash)).Code.ShouldBe("cursor_invalid");
    }

    [Fact]
    public void Hash_depends_on_the_whole_request_and_is_16_bytes()
    {
        CandidateCursor.HashOf("a").Length.ShouldBe(32);
        CandidateCursor.HashOf("a").ShouldBe(CandidateCursor.HashOf("a"));
        CandidateCursor.HashOf("a").ShouldNotBe(CandidateCursor.HashOf("b"));
    }
}

public class CreatedRangeTests
{
    private static DateTimeOffset KyivAt(int year, int month, int day, int hour, int minute)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var local = new DateTime(year, month, day, hour, minute, 0);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    [Fact]
    public void Today_changes_exactly_at_kyiv_midnight()
    {
        var late = CreatedRange.Resolve(new DateRangeFilter(null, null, "today"), KyivAt(2026, 12, 9, 23, 59));
        var early = CreatedRange.Resolve(new DateRangeFilter(null, null, "today"), KyivAt(2026, 12, 10, 0, 1));

        late.From.ShouldBe(KyivAt(2026, 12, 9, 0, 0));
        late.ToExclusive.ShouldBe(KyivAt(2026, 12, 10, 0, 0));
        early.From.ShouldBe(KyivAt(2026, 12, 10, 0, 0));
        early.ToExclusive.ShouldBe(KyivAt(2026, 12, 11, 0, 0));
    }

    [Fact]
    public void Utc_evening_is_already_the_next_kyiv_day()
    {
        // 22:30 UTC взимку — це 00:30 наступної доби за Києвом.
        var now = new DateTimeOffset(2026, 12, 9, 22, 30, 0, TimeSpan.Zero);

        var range = CreatedRange.Days("today", now);

        range.From.ShouldBe(new DateOnly(2026, 12, 10));
    }

    [Theory]
    [InlineData(2026, 12, 7, 2026, 12, 7, 2026, 12, 13)]   // понеділок
    [InlineData(2026, 12, 13, 2026, 12, 7, 2026, 12, 13)]  // неділя
    [InlineData(2026, 12, 10, 2026, 12, 7, 2026, 12, 13)]
    public void This_week_runs_from_monday_to_sunday(int y, int m, int d, int fy, int fm, int fd, int ty, int tm, int td)
    {
        var (from, to) = CreatedRange.Days("this_week", KyivAt(y, m, d, 12, 0));

        from.ShouldBe(new DateOnly(fy, fm, fd));
        to.ShouldBe(new DateOnly(ty, tm, td));
    }

    [Fact]
    public void The_week_that_contains_the_spring_clock_change_has_exact_kyiv_midnights()
    {
        // 2026-03-29 (неділя): о 03:00 годинник переходить на літній час, тож доба має 23 години.
        var range = CreatedRange.Resolve(new DateRangeFilter(null, null, "this_week"), KyivAt(2026, 3, 29, 12, 0));

        range.From.ShouldBe(new DateTimeOffset(2026, 3, 22, 22, 0, 0, TimeSpan.Zero));   // понеділок 23.03 00:00 за UTC+2
        range.ToExclusive.ShouldBe(new DateTimeOffset(2026, 3, 29, 21, 0, 0, TimeSpan.Zero)); // понеділок 30.03 00:00 за UTC+3
    }

    [Fact]
    public void The_day_of_the_autumn_clock_change_is_25_hours_long()
    {
        // 2026-10-25: о 04:00 годинник повертається на 03:00.
        var range = CreatedRange.Resolve(new DateRangeFilter(null, null, "today"), KyivAt(2026, 10, 25, 12, 0));

        (range.ToExclusive - range.From).ShouldBe(TimeSpan.FromHours(25));
    }

    [Theory]
    [InlineData("last_7_days", 6)]
    [InlineData("last_30_days", 29)]
    public void Rolling_periods_include_today(string relative, int daysBack)
    {
        var (from, to) = CreatedRange.Days(relative, KyivAt(2026, 12, 10, 9, 0));

        to.ShouldBe(new DateOnly(2026, 12, 10));
        from.ShouldBe(new DateOnly(2026, 12, 10).AddDays(-daysBack));
    }

    [Fact]
    public void This_month_covers_the_whole_month()
    {
        var (from, to) = CreatedRange.Days("this_month", KyivAt(2026, 2, 14, 9, 0));

        from.ShouldBe(new DateOnly(2026, 2, 1));
        to.ShouldBe(new DateOnly(2026, 2, 28));
    }

    [Fact]
    public void Explicit_bounds_are_inclusive_kyiv_days_and_open_ends_stay_open()
    {
        var range = CreatedRange.Resolve(new DateRangeFilter(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 10), null), DateTimeOffset.UtcNow);

        range.From.ShouldBe(KyivAt(2026, 12, 1, 0, 0));
        range.ToExclusive.ShouldBe(KyivAt(2026, 12, 11, 0, 0));
        CreatedRange.Resolve(new DateRangeFilter(new DateOnly(2026, 12, 1), null, null), DateTimeOffset.UtcNow).ToExclusive.ShouldBeNull();
        CreatedRange.Resolve(null, DateTimeOffset.UtcNow).ShouldBe((null, null));
    }
}

public class CandidateFilterRulesTests
{
    [Fact]
    public void Valid_filter_has_no_errors() =>
        CandidateFilterRules.Validate(new CandidateFilter(
            VacancyIds: [Guid.NewGuid()], Stages: ["screening"], ApplicationStatuses: ["active", "hired"], RecruiterIds: ["me", Guid.NewGuid().ToString()],
            Created: new DateRangeFilter(null, null, "this_week"))).ShouldBeEmpty();

    [Fact]
    public void More_than_fifty_values_in_one_field_are_rejected() =>
        CandidateFilterRules.Validate(new CandidateFilter(Stages: Enumerable.Range(0, 51).Select(i => $"s{i}").ToList()))
            .ShouldContain(e => e.PropertyName == "filter.stages");

    [Fact]
    public void Unknown_status_recruiter_and_period_are_rejected()
    {
        var errors = CandidateFilterRules.Validate(new CandidateFilter(
            ApplicationStatuses: ["closed"], RecruiterIds: ["somebody"], Created: new DateRangeFilter(null, null, "yesterday")));

        errors.Select(e => e.PropertyName).ShouldBe(["filter.applicationStatuses", "filter.recruiterIds", "filter.created.relative"], ignoreOrder: true);
    }

    [Fact]
    public void Relative_period_and_explicit_bounds_are_mutually_exclusive_and_ordered()
    {
        CandidateFilterRules.Validate(new CandidateFilter(Created: new DateRangeFilter(new DateOnly(2026, 12, 1), null, "today")))
            .ShouldNotBeEmpty();
        CandidateFilterRules.Validate(new CandidateFilter(Created: new DateRangeFilter(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 1), null)))
            .ShouldNotBeEmpty();
    }

    [Fact]
    public void Normalization_makes_equal_filters_look_the_same()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();

        var first = CandidateFilterRules.Normalize(new CandidateFilter(VacancyIds: [a, b, a], Stages: ["x", "a"], Cities: []));
        var second = CandidateFilterRules.Normalize(new CandidateFilter(VacancyIds: [b, a], Stages: ["a", "x"]));

        ViewJson.Write(first).ShouldBe(ViewJson.Write(second));
    }

    [Fact]
    public void View_columns_need_an_identifying_column_from_the_whitelist()
    {
        ViewColumns.Validate(["number", "stage"]).ShouldBeEmpty();
        ViewColumns.Validate(["fullName"]).ShouldBeEmpty();
        ViewColumns.Validate(["stage", "vacancy"]).ShouldNotBeEmpty();
        ViewColumns.Validate(["fullName", "salary"]).ShouldNotBeEmpty();
        ViewColumns.Validate(["fullName", "fullName"]).ShouldNotBeEmpty();
        ViewColumns.Validate(null).ShouldBeEmpty();
    }

    [Fact]
    public void System_view_ids_are_stable_and_distinct()
    {
        var ids = new[] { "all", "mine", "overdue", "new_week", "no_application", "reserve" }.Select(SystemViews.IdOf).ToList();

        ids.Distinct().Count().ShouldBe(6);
        SystemViews.IdOf("all").ShouldBe(SystemViews.IdOf("all"));
    }
}

public class IdempotencyFingerprintTests
{
    private static FieldProtector Protector(byte blindSeed = 100) => new(new FieldProtectionOptions
    {
        FieldKey = Convert.ToBase64String(Enumerable.Range(0, 32).Select(i => (byte)(1 + i)).ToArray()),
        BlindIndexKey = Convert.ToBase64String(Enumerable.Range(0, 32).Select(i => (byte)(blindSeed + i)).ToArray())
    });

    private static readonly KeyValuePair<string, string?>[] NoValues = [];

    private static string Hash(string body, string method = "POST", string template = "/api/v1/recruiting/candidates",
        FieldProtector? protector = null, KeyValuePair<string, string?>[]? route = null) =>
        IdempotencyFingerprint.Compute(protector ?? Protector(), method, template, route ?? NoValues, NoValues, JsonNode.Parse(body));

    [Fact]
    public void Field_order_in_json_does_not_change_the_hash() =>
        Hash("""{"fullName":"Олена","email":"a@x.ua","phones":["1","2"],"nested":{"a":1,"b":2}}""")
            .ShouldBe(Hash("""{"nested":{"b":2,"a":1},"phones":["1","2"],"email":"a@x.ua","fullName":"Олена"}"""));

    [Fact]
    public void A_different_value_or_array_order_changes_the_hash()
    {
        var baseline = Hash("""{"fullName":"Олена","phones":["1","2"]}""");

        Hash("""{"fullName":"Олексій","phones":["1","2"]}""").ShouldNotBe(baseline);
        Hash("""{"fullName":"Олена","phones":["2","1"]}""").ShouldNotBe(baseline);
        Hash("""{"fullName":"Олена","phones":["1","2"],"city":null}""").ShouldNotBe(baseline);
    }

    [Fact]
    public void Method_route_template_and_route_values_are_part_of_the_hash()
    {
        var baseline = Hash("{}", route: [new("id", "1")]);

        Hash("{}", method: "PUT", route: [new("id", "1")]).ShouldNotBe(baseline);
        Hash("{}", template: "/api/v1/other", route: [new("id", "1")]).ShouldNotBe(baseline);
        Hash("{}", route: [new("id", "2")]).ShouldNotBe(baseline);
        Hash("{}", method: "post", route: [new("id", "1")]).ShouldBe(baseline);
    }

    [Fact]
    public void Hash_is_a_keyed_hmac_not_a_plain_sha256()
    {
        var one = Hash("""{"a":1}""", protector: Protector(100));
        var other = Hash("""{"a":1}""", protector: Protector(150));

        one.Length.ShouldBe(64);
        one.ShouldNotBe(other);
        one.ShouldNotContain("Олена");
    }

    [Fact]
    public void Query_string_is_part_of_the_hash()
    {
        var p = Protector();
        var a = IdempotencyFingerprint.Compute(p, "POST", "/x", NoValues, [new("force", "true")], null);
        var b = IdempotencyFingerprint.Compute(p, "POST", "/x", NoValues, [new("force", "false")], null);

        a.ShouldNotBe(b);
    }
}

public class SearchReviewFixTests
{
    private const string Hash = "0123456789abcdef0123456789abcdef";

    [Theory]
    [InlineData("١٢٣٤٥")] // арабсько-індійські цифри
    [InlineData("К-١٢٣")]
    [InlineData("１２３４５")] // повноширинні цифри
    public void Non_ascii_digits_are_never_a_number_and_never_a_500(string q)
    {
        SearchTerm? term;
        try { term = SearchTermParser.Parse(q); }
        catch (AppException e)
        {
            e.Code.ShouldBe("search_too_short"); // 400, а не 500 від long.Parse
            return;
        }
        term.ShouldNotBeNull();
        term.CandidateNumber.ShouldBeNull();
        term.ApplicationNumber.ShouldBeNull();
        term.PhoneDigits.ShouldBeNull();
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1e3")]
    [InlineData("-5")]
    [InlineData("99999999999999999999999")]
    [InlineData(null)]
    public void A_number_cursor_with_a_non_number_is_cursor_invalid(string? value) =>
        Should.Throw<AppException>(() => new CandidateCursor("number", "asc", value, Guid.NewGuid(), Hash).NumberValue()).Code.ShouldBe("cursor_invalid");

    [Fact]
    public void A_due_cursor_with_an_offset_is_converted_to_utc_and_garbage_is_cursor_invalid()
    {
        var due = new CandidateCursor("nextDueAt", "asc", "2026-12-10T14:00:00+02:00", Guid.NewGuid(), Hash).DueValue();
        due.ShouldBe(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        due!.Value.Offset.ShouldBe(TimeSpan.Zero);
        new CandidateCursor("nextDueAt", "asc", null, Guid.NewGuid(), Hash).DueValue().ShouldBeNull();
        Should.Throw<AppException>(() => new CandidateCursor("nextDueAt", "asc", "вчора", Guid.NewGuid(), Hash).DueValue()).Code.ShouldBe("cursor_invalid");
        new CandidateCursor("number", "asc", "42", Guid.NewGuid(), Hash).NumberValue().ShouldBe(42);
    }

    [Theory]
    [InlineData(SortField.CreatedAt, SortDirection.Desc)]
    [InlineData(SortField.Number, SortDirection.Desc)]
    [InlineData(SortField.FullName, SortDirection.Asc)]
    [InlineData(SortField.NextDueAt, SortDirection.Asc)]
    public void Sort_without_dir_takes_the_field_default_and_an_explicit_dir_wins(SortField field, SortDirection expected)
    {
        new CandidateSort(field).Resolved().Dir.ShouldBe(expected);
        var other = expected == SortDirection.Asc ? SortDirection.Desc : SortDirection.Asc;
        new CandidateSort(field, other).Resolved().Dir.ShouldBe(other);
        ViewJson.Read("""{"field":"createdAt"}""", new CandidateSort(SortField.Number)).Resolved().Dir.ShouldBe(SortDirection.Desc);
    }

    [Fact]
    public void Copy_names_keep_the_suffix_when_truncated_and_never_collide()
    {
        ViewNames.CopyName("Мої", new HashSet<string>()).ShouldBe("Мої (копія)");
        ViewNames.CopyName("Мої", new HashSet<string> { "мої (копія)" }).ShouldBe("Мої (копія) 2");

        var longName = new string('Я', 100);
        var taken = new HashSet<string>();
        for (var i = 0; i < 12; i++)
        {
            var name = ViewNames.CopyName(longName, taken);
            name.Length.ShouldBeLessThanOrEqualTo(ViewNames.MaxName);
            name.ShouldContain("(копія)");
            taken.Add(name.ToLowerInvariant()).ShouldBeTrue(name);
        }
    }
}

public class IdempotencyActorTests
{
    private sealed record Actor(ActorKind Kind, Guid? UserId, Guid? AgentClientId, Guid? AiTaskId) : ICurrentActor;

    [Fact]
    public void Agent_keys_are_scoped_by_the_ai_task_so_two_tasks_of_one_client_never_share_a_response()
    {
        var client = Guid.NewGuid();
        var first = IdempotencyActor.Of(new Actor(ActorKind.Agent, null, client, Guid.NewGuid()));
        var second = IdempotencyActor.Of(new Actor(ActorKind.Agent, null, client, Guid.NewGuid()));

        first.ShouldStartWith($"agent:{client}:task:");
        first.ShouldNotBe(second);
        first!.Length.ShouldBeLessThanOrEqualTo(100); // platform.idempotency_key.actor
        IdempotencyActor.Of(new Actor(ActorKind.Agent, null, client, null)).ShouldBe($"agent:{client}");
        var user = Guid.NewGuid();
        IdempotencyActor.Of(new Actor(ActorKind.User, user, null, null)).ShouldBe($"user:{user}");
        IdempotencyActor.Of(new Actor(ActorKind.System, null, null, null)).ShouldBeNull();
    }
}
