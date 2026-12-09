using Hrm.Modules.CandidatePortal.Domain;
using Shouldly;

namespace Hrm.UnitTests;

public class PortalTokenTests
{
    [Fact]
    public void Token_has_256_bits_of_url_safe_randomness()
    {
        var tokens = Enumerable.Range(0, 200).Select(_ => PortalTokens.NewToken()).ToList();

        tokens.ShouldBeUnique();
        tokens.ShouldAllBe(t => t.Length == PortalTokens.TokenLength && PortalTokens.LooksLikeToken(t));
        tokens.ShouldAllBe(t => Convert.FromBase64String(t.Replace('-', '+').Replace('_', '/') + "=").Length == 32);
    }

    [Fact]
    public void Hash_is_deterministic_hex_sha256_and_never_the_token()
    {
        var token = PortalTokens.NewToken();

        PortalTokens.Hash(token).ShouldBe(PortalTokens.Hash(token));
        PortalTokens.Hash(token).Length.ShouldBe(64);
        PortalTokens.Hash(token).ShouldNotContain(token);
        PortalTokens.Hash(token).ShouldNotBe(PortalTokens.Hash(PortalTokens.NewToken()));
        // Контрольне значення SHA-256("abc").
        PortalTokens.Hash("abc").ShouldBe("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("../../etc/passwd/................................")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA!!!")]
    public void Malformed_tokens_are_recognised_without_touching_the_database(string? value) =>
        PortalTokens.LooksLikeToken(value).ShouldBeFalse();

    [Fact]
    public void Codes_are_six_digits()
    {
        var codes = Enumerable.Range(0, 500).Select(_ => PortalTokens.NewCode()).ToList();

        codes.ShouldAllBe(c => c.Length == 6 && c.All(char.IsAsciiDigit));
        codes.Distinct().Count().ShouldBeGreaterThan(100);
    }

    [Fact]
    public void Fixed_time_comparison_matches_equality()
    {
        PortalTokens.FixedTimeEquals("abc", "abc").ShouldBeTrue();
        PortalTokens.FixedTimeEquals("abc", "abd").ShouldBeFalse();
        PortalTokens.FixedTimeEquals("abc", "abcd").ShouldBeFalse();
    }

    [Fact]
    public void Link_and_otp_lifecycle_rules()
    {
        var now = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        var link = new FormLink(Guid.NewGuid(), "hash", now.AddDays(7));

        link.IsActive(now).ShouldBeTrue();
        link.IsActive(now.AddDays(7)).ShouldBeFalse();
        link.Revoke(now);
        link.IsActive(now).ShouldBeFalse();

        var otp = new Otp(Guid.NewGuid(), link.Id, "hash", now);
        otp.IsLive(now.AddMinutes(9)).ShouldBeTrue();
        otp.IsLive(now.AddMinutes(10)).ShouldBeFalse();
        for (var i = 0; i < Otp.MaxAttempts; i++) otp.IsLocked.ShouldBeFalse(i.ToString()); // до п'ятої спроби не заблоковано
        for (var i = 0; i < Otp.MaxAttempts; i++) otp.RegisterAttempt();
        otp.IsLocked.ShouldBeTrue();
    }

    [Fact]
    public void Session_slides_at_most_once_a_minute_within_a_thirty_minute_window()
    {
        var now = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        var session = new PortalSession(Guid.NewGuid(), Guid.NewGuid(), "hash", now);

        session.IsActive(now.AddMinutes(29)).ShouldBeTrue();
        session.IsActive(now.AddMinutes(30)).ShouldBeFalse();
        session.Slide(now.AddSeconds(30)).ShouldBeFalse();
        session.Slide(now.AddMinutes(20)).ShouldBeTrue();
        session.IsActive(now.AddMinutes(49)).ShouldBeTrue();
        session.IsActive(now.AddMinutes(50)).ShouldBeFalse();
    }
}
