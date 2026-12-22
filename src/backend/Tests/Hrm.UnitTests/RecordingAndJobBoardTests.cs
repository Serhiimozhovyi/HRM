using Hrm.Modules.Files.Application;
using Hrm.Modules.Recruiting.Application;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Platform.Domain;
using Microsoft.Extensions.Configuration;
using Shouldly;

namespace Hrm.UnitTests;

public class RecordingAndJobBoardTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 22);

    [Fact]
    public void Content_lives_only_under_a_valid_consent()
    {
        var r = new InterviewRecording(Guid.NewGuid());
        Should.Throw<AppException>(() => r.SetTranscript("x", Now)).Code.ShouldBe("recording_consent_required");
        Should.Throw<AppException>(() => r.SetConsent(RecordingConsents.Withdrawn, Today, ConsentMethods.Email, null)).Code.ShouldBe("recording_consent_not_given");
        r.SetConsent(RecordingConsents.Given, Today, ConsentMethods.Email, null);
        r.SetTranscript("x", Now);
        r.SetConsent(RecordingConsents.Refused, Today, null, null);
        r.IsOpen.ShouldBeFalse();
        r.ErasePending.ShouldBeTrue();
        r.IntegrationEvents.OfType<InterviewRecordingEraseRequested>().Count().ShouldBe(1);
        // Поки старе не стерто, нової згоди не приймаємо: інакше новий запис стерло б старе прохання.
        Should.Throw<AppException>(() => r.SetConsent(RecordingConsents.Given, Today, ConsentMethods.Email, null)).Code.ShouldBe("recording_erasing");
        r.Erased(Now);
        r.HasContent.ShouldBeFalse();
        r.SetConsent(RecordingConsents.Given, Today, ConsentMethods.Email, null);
        r.AttachFile(Guid.NewGuid(), RecordingSources.Upload, Now);
        r.IsOpen.ShouldBeTrue();
        r.EraseReason.ShouldBeNull();
    }

    [Fact]
    public void Retry_after_a_failed_removal_removes_instead_of_publishing_again()
    {
        var p = VacancyPublication.Queue(Guid.NewGuid(), "work-ua", "Work.ua", "Текст", Today, Now);
        p.Published("E-1", "https://example.test/1", Today, Now);
        p.RequestClose(Now);
        for (var i = 1; i < VacancyPublication.MaxAttempts; i++) p.Fail("збій", false, Now).ShouldBeFalse();
        p.NextAttemptAt.ShouldBe(Now.AddMinutes(720));
        p.Fail("збій", false, Now).ShouldBeTrue();
        p.Retry(Now);
        p.Status.ShouldBe(PublicationStatuses.Closing);
        p.Closed(Now);
        Should.Throw<AppException>(() => p.RequestClose(Now)).Code.ShouldBe("publication_not_active");
        Should.Throw<AppException>(() => new VacancyPublication(Guid.NewGuid(), "x", "https://example.test", Today).RequestClose(Now)).Code.ShouldBe("publication_not_active");
    }

    [Theory]
    [InlineData("stub", "true", "Local", true)]
    [InlineData("stub", "", "Local", false)]
    [InlineData("stub", "true", "Astarta_Prod", false)]
    [InlineData("teams", "true", "Local", false)]
    [InlineData("", "", "Astarta_Prod", true)]
    public void Fake_adapters_are_only_for_test_environments(string adapter, string allow, string environment, bool ok)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [MeetingRecordingAdapters.AdapterKey] = adapter, [MeetingRecordingAdapters.AllowStubKey] = allow,
            [JobBoardSites.Key("linkedin")] = adapter, [JobBoardSites.AllowStubKey] = allow
        }).Build();
        (MeetingRecordingAdapters.Error(configuration, environment) is null).ShouldBe(ok);
        (JobBoardSites.Error(configuration, environment) is null).ShouldBe(ok);
    }

    [Theory]
    [InlineData("m4a", "0000001866747970", true)]
    [InlineData("mp4", "0000001866747971", false)]
    [InlineData("mp3", "FFFB9000", true)]
    [InlineData("wav", "52494646", true)]
    [InlineData("webm", "1A45DFA3", true)]
    [InlineData("ogg", "25504446", false)]
    public void Audio_is_recognised_by_content(string extension, string head, bool ok) =>
        FileRules.MatchesSignature(extension, Convert.FromHexString(head)).ShouldBe(ok);
}
