using System.Security.Cryptography;
using Hrm.Modules.Psychology.Domain;
using Hrm.Platform.Analytics;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Shouldly;

namespace Hrm.UnitTests;

public class PsychologyBookingRulesTests
{
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly BookingLimits Limits = BookingLimits.Default;

    [Fact]
    public void Booking_requires_the_minimum_lead_time()
    {
        BookingRules.EnsureBookable(Now.AddHours(2), Now, Limits);
        Should.Throw<AppException>(() => BookingRules.EnsureBookable(Now.AddHours(1), Now, Limits)).Code.ShouldBe("too_late");
    }

    [Fact]
    public void Booking_is_limited_to_the_horizon()
    {
        BookingRules.EnsureBookable(Now.AddDays(30), Now, Limits);
        Should.Throw<AppException>(() => BookingRules.EnsureBookable(Now.AddDays(31), Now, Limits)).Code.ShouldBe("outside_horizon");
    }

    [Fact]
    public void Active_limit_answers_429()
    {
        BookingRules.EnsureActiveLimit(1, 2);
        var ex = Should.Throw<AppException>(() => BookingRules.EnsureActiveLimit(2, 2));
        ex.Code.ShouldBe("too_many_active");
        ex.Status.ShouldBe(429);
    }

    [Fact]
    public void Format_must_be_offered_by_both_slot_and_staff()
    {
        BookingRules.EnsureFormat([Formats.Online, Formats.Phone], [Formats.Online], Formats.Online);
        Should.Throw<AppException>(() => BookingRules.EnsureFormat([Formats.Online], [Formats.Online], Formats.Phone));
        Should.Throw<AppException>(() => BookingRules.EnsureFormat([Formats.Online], [Formats.Phone], Formats.Online));
        Should.Throw<AppException>(() => BookingRules.EnsureFormat([Formats.Online], [Formats.Online], "carrier-pigeon"));
    }

    [Fact]
    public void Change_is_not_allowed_closer_than_the_cancel_window()
    {
        BookingRules.EnsureCanChange(Now.AddHours(3), Now, 2);
        Should.Throw<AppException>(() => BookingRules.EnsureCanChange(Now.AddHours(1), Now, 2)).Code.ShouldBe("too_late_to_change");
    }

    [Fact]
    public void Visit_type_is_repeat_after_a_final_consultation()
    {
        BookingRules.DefaultVisitType(false).ShouldBe(VisitTypes.Primary);
        BookingRules.DefaultVisitType(true).ShouldBe(VisitTypes.Repeat);
    }

    [Fact]
    public void Pattern_expands_weekdays_in_kyiv_time_across_the_summer_switch()
    {
        // 2027-03-22 (пн) — зимовий час (UTC+2), 2027-03-29 (пн) — вже літній (UTC+3).
        var slots = BookingRules.ExpandPattern([1], new DateOnly(2027, 3, 22), new DateOnly(2027, 3, 29), ["10:00"], 50, Now);
        slots.Count.ShouldBe(2);
        slots[0].Start.ShouldBe(new DateTimeOffset(2027, 3, 22, 8, 0, 0, TimeSpan.Zero));
        slots[1].Start.ShouldBe(new DateTimeOffset(2027, 3, 29, 7, 0, 0, TimeSpan.Zero));
        slots[0].End.ShouldBe(slots[0].Start.AddMinutes(50));
    }

    [Fact]
    public void Pattern_range_gives_consecutive_slots_and_skips_the_past()
    {
        var slots = BookingRules.ExpandPattern([1, 2, 3, 4, 5, 6, 7], new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 1), ["10:00-13:00"], 50, Now);
        // Слоти за Києвом (UTC+2): 10:00, 10:50, 11:40; 12:30 не вміщується до 13:00. Зараз 11:00 за Києвом: перші два в минулому.
        slots.Select(s => s.Start.UtcDateTime.ToString("HH:mm")).ToList().ShouldBe(["09:40"]);
    }

    [Theory]
    [InlineData("25:00")]
    [InlineData("10:00-09:00")]
    [InlineData("abc")]
    public void Pattern_rejects_bad_times(string time) =>
        Should.Throw<AppException>(() => BookingRules.ExpandPattern([1], new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 8), [time], 50, Now));

    [Fact]
    public void Pattern_rejects_a_range_over_a_year_and_bad_weekdays()
    {
        Should.Throw<AppException>(() => BookingRules.ExpandPattern([1], new DateOnly(2027, 1, 1), new DateOnly(2028, 6, 1), ["10:00"], 50, Now));
        Should.Throw<AppException>(() => BookingRules.ExpandPattern([8], new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 8), ["10:00"], 50, Now));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    [InlineData(12, false)]
    public void Aggregates_below_the_minimum_group_are_suppressed(int clients, bool suppressed) =>
        SmallCellSuppression.Suppressed(clients, 5).ShouldBe(suppressed);

    [Fact]
    public void Periods_start_on_calendar_boundaries()
    {
        SmallCellSuppression.Period("month", new DateOnly(2027, 5, 17)).ShouldBe((new DateOnly(2027, 5, 1), new DateOnly(2027, 6, 1)));
        SmallCellSuppression.Period("quarter", new DateOnly(2027, 5, 17)).ShouldBe((new DateOnly(2027, 4, 1), new DateOnly(2027, 7, 1)));
        SmallCellSuppression.Period("year", new DateOnly(2027, 5, 17)).ShouldBe((new DateOnly(2027, 1, 1), new DateOnly(2028, 1, 1)));
        Should.Throw<AppException>(() => SmallCellSuppression.Period("week", new DateOnly(2027, 5, 17)));
    }
}

public class PsychologyCryptoTests
{
    private static string Key(byte seed) => Convert.ToBase64String(Enumerable.Range(0, 32).Select(i => (byte)(seed + i)).ToArray());

    private static FieldProtectionOptions Options() => new() { FieldKey = Key(1), BlindIndexKey = Key(100) };

    [Fact]
    public void Psych_domain_ciphertext_is_not_readable_by_the_platform_protector_with_the_same_keys()
    {
        var psych = new FieldProtector(Options(), "psych");
        var platform = new FieldProtector(Options());

        var cipher = psych.Protect("нотатки", "psych.consultation:1:notes");

        psych.Unprotect(cipher, "psych.consultation:1:notes").ShouldBe("нотатки");
        Should.Throw<CryptographicException>(() => platform.Unprotect(cipher, "psych.consultation:1:notes"));
        Should.Throw<CryptographicException>(() => new FieldProtector(Options(), "other").Unprotect(cipher, "psych.consultation:1:notes"));
    }

    [Fact]
    public void Psych_keys_that_differ_from_the_platform_keys_do_not_decrypt_each_others_data()
    {
        var psych = new FieldProtector(new FieldProtectionOptions { FieldKey = Key(50), BlindIndexKey = Key(150) }, "psych");
        var platform = new FieldProtector(Options());
        Should.Throw<CryptographicException>(() => psych.Unprotect(platform.Protect("x", "c"), "c"));
        Should.Throw<CryptographicException>(() => platform.Unprotect(psych.Protect("x", "c"), "c"));
    }

    [Fact]
    public void Ciphertext_does_not_move_between_records_or_fields()
    {
        var crypto = PsychCrypto.With(new FieldProtector(Options(), "psych"));
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();

        var cipher = crypto.Protect("consultation", a, "notes", "зміст");

        crypto.Unprotect("consultation", a, "notes", cipher).ShouldBe("зміст");
        Should.Throw<CryptographicException>(() => crypto.Unprotect("consultation", b, "notes", cipher));
        Should.Throw<CryptographicException>(() => crypto.Unprotect("consultation", a, "other", cipher));
        Should.Throw<CryptographicException>(() => crypto.Unprotect("booking", a, "notes", cipher));
        cipher.ShouldNotContain("зміст");
    }

    [Fact]
    public void Blind_index_purposes_are_separate_and_domain_bound()
    {
        var psych = new FieldProtector(Options(), "psych");
        var platform = new FieldProtector(Options());
        var id = Guid.NewGuid();
        var crypto = PsychCrypto.With(psych);

        crypto.UserHash(id).ShouldNotBe(crypto.PersonHash(id));
        crypto.UserHash(id).ShouldBe(PsychCrypto.With(new FieldProtector(Options(), "psych")).UserHash(id));
        crypto.UserHash(id).ShouldNotBe(PsychCrypto.With(platform).UserHash(id));
        crypto.UserHash(id).ShouldNotContain(id.ToString());
    }

    [Fact]
    public void Domain_validation_reports_a_broken_configuration_instead_of_throwing()
    {
        var empty = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        FieldProtectionRegistration.TryCreateDomain(empty, "Psychology:Encryption", "psych").ShouldNotBeNull();
        var ok = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Psychology:Encryption:FieldKey"] = Key(1), ["Psychology:Encryption:BlindIndexKey"] = Key(100)
        }).Build();
        FieldProtectionRegistration.TryCreateDomain(ok, "Psychology:Encryption", "psych").ShouldBeNull();
    }
}
