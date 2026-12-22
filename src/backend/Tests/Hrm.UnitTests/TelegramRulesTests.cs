using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Domain;
using Hrm.Platform.Messaging;
using Microsoft.Extensions.Configuration;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Канал Telegram (ADR-0042): код прив'язки, білий список шаблонів, адаптери, стани черги.</summary>
public class TelegramRulesTests
{
    [Fact]
    public void Code_is_read_as_people_type_it()
    {
        var code = TelegramRules.NewCode();
        code.Length.ShouldBe(TelegramRules.CodeLength);
        code.ShouldAllBe(c => TelegramRules.Alphabet.Contains(c));
        foreach (var text in new[] { code, TelegramRules.Pretty(code), $" {code.ToLowerInvariant()} ", $"/start {code}", $"/start {TelegramRules.Pretty(code)}" })
            TelegramRules.ParseCode(text).ShouldBe(code);
        foreach (var text in new[] { "", "/start", "Привіт", "ABCD-234", "ABCD-23456", "ABCD-1O0I" }) TelegramRules.ParseCode(text).ShouldBeNull();
        TelegramRules.IsStop("/stop").ShouldBeTrue();
        TelegramRules.IsStop(" СТОП ").ShouldBeTrue();
        TelegramRules.IsStop("зупинка").ShouldBeFalse();
    }

    [Theory]
    [InlineData("Охорона праці", "«Охорона праці»")]
    [InlineData("Робота з 1С:Бухгалтерія", "«Робота з 1С:Бухгалтерія»")]
    [InlineData("Психологічна стійкість", TelegramRules.HiddenCourse)]
    [InlineData("Основи: військовий облік", TelegramRules.HiddenCourse)]
    [InlineData("Профілактика вигорання", TelegramRules.HiddenCourse)]
    [InlineData("ВІЛ на робочому місці", TelegramRules.HiddenCourse)]
    [InlineData("Звільнення працівника", TelegramRules.HiddenCourse)]
    [InlineData("„Психологічна стійкість”", TelegramRules.HiddenCourse)]
    [InlineData("ПТСР: як підтримати колегу", TelegramRules.HiddenCourse)]
    [InlineData("Антистрес+", TelegramRules.HiddenCourse)]
    [InlineData("Psychology basics", TelegramRules.HiddenCourse)]
    [InlineData("", TelegramRules.HiddenCourse)]
    public void Course_title_that_reveals_something_sensitive_is_replaced(string title, string expected) => TelegramRules.Course(title).ShouldBe(expected);

    [Fact]
    public void Only_learning_and_plan_reminders_are_allowed()
    {
        TelegramTemplateCodes.All.ShouldBe(["development.assigned", "development.due-soon", "development.event-reminder", "onboarding.task-due-soon"], ignoreOrder: true);
        foreach (var code in TelegramTemplateCodes.All) TelegramTemplateCodes.EnsureAllowed(code, ["course", "date", "time"]);
        // Психологія, військовий облік, оплата, звільнення, ветеранська підтримка, оцінювання — ніколи.
        foreach (var code in new[] { "care.booking-created", "psych.reminder", "hr-military.expiring", "compensation.total-reward", "offboarding.started", "veterans.reminder", "development.assessment-invitation" })
            Should.Throw<ArgumentException>(() => TelegramTemplateCodes.EnsureAllowed(code, ["date"]));
        foreach (var key in new[] { "person", "name", "score", "reason", "salary", "place", "link" })
            Should.Throw<ArgumentException>(() => TelegramTemplateCodes.EnsureAllowed(DevelopmentTemplateCodes.Assigned, ["course", key]));
    }

    [Theory]
    [InlineData(null, null, "Production", true)]
    [InlineData("manual", null, "Production", true)]
    [InlineData("stub", "true", "Local", true)]
    [InlineData("stub", "true", "Testing", true)]
    [InlineData("stub", null, "Local", false)]
    [InlineData("stub", "true", "Production", false)]
    [InlineData("stub", "true", "PredProd", false)]
    [InlineData("bot", null, "Production", false)]
    [InlineData("viber", null, "Local", false)]
    public void Stub_starts_only_in_test_environments_and_the_bot_is_not_there_yet(string? adapter, string? allow, string environment, bool ok)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [TelegramAdapters.AdapterKey] = adapter, [TelegramAdapters.AllowStubKey] = allow }).Build();
        (TelegramAdapters.Error(configuration, environment) is null).ShouldBe(ok);
    }

    [Fact]
    public void Reminder_is_retried_and_a_post_is_not()
    {
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var item = TelegramOutboxItem.ToChat(Guid.NewGuid(), DevelopmentTemplateCodes.Assigned, "текст", "k", now.AddDays(1));
        item.MarkFailed("unavailable", false, null, now);
        item.Status.ShouldBe(TelegramStatuses.Pending);
        item.NextAttemptAt.ShouldBe(now.AddSeconds(30));
        item.MarkFailed("too_many", false, TimeSpan.FromMinutes(7), now);
        item.NextAttemptAt.ShouldBe(now.AddMinutes(7), "паузу визначає Telegram");
        for (var i = 0; i < TelegramOutboxItem.MaxAttempts; i++) item.MarkFailed("unavailable", false, null, now);
        item.Status.ShouldBe(TelegramStatuses.Failed);

        var post = TelegramOutboxItem.ToVeteransChannel(Guid.NewGuid(), "допис", "p");
        post.MarkFailed("telegram_unavailable", false, null, now);
        post.Status.ShouldBe(TelegramStatuses.Failed, "невідомо, чи допис вийшов: повтор вирішує людина");
        post.Requeue();
        post.Status.ShouldBe(TelegramStatuses.Pending);
        post.MarkSent(now, "https://t.me/x/1");
        post.IsOpen.ShouldBeFalse();
    }
}
