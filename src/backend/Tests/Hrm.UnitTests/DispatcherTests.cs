using FluentValidation;
using Hrm.Platform.Messaging;
using Shouldly;

namespace Hrm.UnitTests;

public class DispatcherTests
{
    public sealed record Add(int A, int B) : ICommand<int>;
    public sealed record Echo(string Text) : IQuery<string>;
    public sealed record NoHandler : ICommand<int>;

    public sealed class AddHandler : ICommandHandler<Add, int>
    {
        public Task<int> Handle(Add command, CancellationToken ct) => Task.FromResult(command.A + command.B);
    }

    public sealed class EchoHandler : IQueryHandler<Echo, string>
    {
        public Task<string> Handle(Echo query, CancellationToken ct) => Task.FromResult(query.Text);
    }

    public sealed class AddValidator : AbstractValidator<Add>
    {
        public AddValidator() => RuleFor(x => x.A).GreaterThanOrEqualTo(0).WithMessage("A не може бути від'ємним.");
    }

    private static IDispatcher Build()
    {
        var services = new ServiceCollection();
        services.AddHandlersFrom(typeof(DispatcherTests).Assembly);
        return services.BuildServiceProvider().CreateScope().ServiceProvider.GetRequiredService<IDispatcher>();
    }

    [Fact]
    public async Task Command_is_routed_to_its_handler() =>
        (await Build().Send(new Add(2, 3))).ShouldBe(5);

    [Fact]
    public async Task Query_is_routed_to_its_handler() =>
        (await Build().Query(new Echo("привіт"))).ShouldBe("привіт");

    [Fact]
    public async Task Invalid_command_fails_validation_before_the_handler()
    {
        var ex = await Should.ThrowAsync<ValidationException>(() => Build().Send(new Add(-1, 3)));
        ex.Errors.Single().ErrorMessage.ShouldBe("A не може бути від'ємним.");
    }

    [Fact]
    public async Task Missing_handler_is_reported() =>
        await Should.ThrowAsync<InvalidOperationException>(() => Build().Send(new NoHandler()));
}
