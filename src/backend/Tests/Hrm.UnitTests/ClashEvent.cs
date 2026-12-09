using Hrm.Platform.Messaging;

namespace Hrm.UnitTests.Clash;

[IntegrationEvent("tests.named-event")]
public sealed record NamedEvent : IIntegrationEvent;
