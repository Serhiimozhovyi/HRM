using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Authentication;
using Shouldly;

namespace Hrm.UnitTests;

[IntegrationEvent("tests.named-event")]
public sealed record NamedEvent : IIntegrationEvent;

public sealed record PlainEvent : IIntegrationEvent;

public class IntegrationEventRegistryTests
{
    [Fact]
    public void Name_comes_from_the_attribute_or_the_type_name_and_resolves_back()
    {
        IntegrationEventRegistry.Register(typeof(NamedEvent));
        IntegrationEventRegistry.Register(typeof(PlainEvent));

        IntegrationEventRegistry.NameOf(typeof(NamedEvent)).ShouldBe("tests.named-event");
        IntegrationEventRegistry.NameOf(typeof(PlainEvent)).ShouldBe("PlainEvent");
        IntegrationEventRegistry.Resolve("tests.named-event").ShouldBe(typeof(NamedEvent));
        IntegrationEventRegistry.Resolve("No.Such.Event, Nowhere").ShouldBeNull();
    }

    [Fact]
    public void Unregistered_event_and_name_clash_are_errors()
    {
        // Реєстр статичний, а порядок тестів не гарантований: реєструємо власника назви тут же.
        IntegrationEventRegistry.Register(typeof(NamedEvent));
        Should.Throw<InvalidOperationException>(() => IntegrationEventRegistry.NameOf(typeof(string)));
        Should.Throw<InvalidOperationException>(() => IntegrationEventRegistry.Register(typeof(Clash.NamedEvent)));
    }
}

public class SessionPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    private static AuthenticationProperties SignedIn(DateTimeOffset at)
    {
        var p = new AuthenticationProperties();
        SessionPolicy.OnSignIn(p, at);
        return p;
    }

    [Fact]
    public async Task Fresh_session_is_valid_without_a_database_check()
    {
        var p = SignedIn(Now);

        var verdict = await SessionPolicy.Evaluate(p, Now.AddMinutes(5), () => throw new InvalidOperationException("не має викликатися"));

        verdict.ShouldBe(SessionVerdict.Valid);
    }

    [Fact]
    public async Task Session_is_rechecked_every_fifteen_minutes_and_rejected_when_the_user_is_inactive()
    {
        var p = SignedIn(Now);

        (await SessionPolicy.Evaluate(p, Now.AddMinutes(16), () => Task.FromResult(true))).ShouldBe(SessionVerdict.Renew);
        (await SessionPolicy.Evaluate(p, Now.AddMinutes(20), () => throw new InvalidOperationException())).ShouldBe(SessionVerdict.Valid);
        (await SessionPolicy.Evaluate(p, Now.AddMinutes(32), () => Task.FromResult(false))).ShouldBe(SessionVerdict.Reject);
    }

    [Fact]
    public async Task Session_expires_after_eight_hours_regardless_of_activity()
    {
        var p = SignedIn(Now);

        (await SessionPolicy.Evaluate(p, Now.AddHours(8).AddSeconds(1), () => Task.FromResult(true))).ShouldBe(SessionVerdict.Reject);
        p.ExpiresUtc = Now.AddDays(30);
        (await SessionPolicy.Evaluate(p, Now.AddHours(9), () => Task.FromResult(true))).ShouldBe(SessionVerdict.Reject);
    }
}
