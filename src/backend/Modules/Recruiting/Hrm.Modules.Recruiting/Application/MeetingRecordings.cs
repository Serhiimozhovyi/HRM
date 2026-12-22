using System.Text;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.Extensions.Hosting;

namespace Hrm.Modules.Recruiting.Application;

// Записи онлайн-зустрічей (БВ-12, Q-07, ADR-0037): порт IMeetingRecordings (ADR-0011), адаптери manual і stub.
// Справжній адаптер Teams (Microsoft Graph: onlineMeetings/{id}/recordings і /transcripts) додається після доступу до Microsoft 365.

/// <summary>Запис зустрічі. <see cref="Open"/> викликають, лише коли запис справді зберігають; розшифровки може не бути.</summary>
internal sealed record MeetingRecording(string FileName, string ContentType, Func<CancellationToken, Task<Stream>> Open, string? Transcript);

internal interface IMeetingRecordings
{
    string Name { get; }

    /// <summary>Запис зустрічі за її id у календарі; null — запису немає або сервіс ще його готує.</summary>
    Task<MeetingRecording?> Find(string calendarEventId, CancellationToken ct);
}

/// <summary>Без підключених зустрічей: запис завантажують файлом, розшифровку вставляють текстом.</summary>
internal sealed class ManualMeetingRecordings : IMeetingRecordings
{
    public string Name => MeetingRecordingAdapters.Manual;
    public Task<MeetingRecording?> Find(string calendarEventId, CancellationToken ct) => Task.FromResult<MeetingRecording?>(null);
}

/// <summary>Заглушка Teams (лише Local, CI, Testing і з <c>AllowStub=true</c>): дві секунди тиші й вигадана розшифровка; назовні нічого не йде.</summary>
internal sealed class StubMeetingRecordings : IMeetingRecordings
{
    public const string Text = """
        Рекрутер: Розкажіть, будь ласка, про останній проєкт.
        Кандидат: Я відповідав за облік врожаю на трьох елеваторах і за пів року перевів звіти з паперу в систему.
        Рекрутер: Що було найскладнішим?
        Кандидат: Домовитися з бригадами про щоденне внесення даних. Почав з однієї бригади, показав результат, далі долучилися інші.
        Рекрутер: Який досвід керування людьми?
        Кандидат: Команда з чотирьох людей. Бюджетом поки не керував.
        """;

    public string Name => MeetingRecordingAdapters.Stub;

    public Task<MeetingRecording?> Find(string calendarEventId, CancellationToken ct) =>
        Task.FromResult<MeetingRecording?>(new MeetingRecording("teams-recording.wav", "audio/wav", _ => Task.FromResult<Stream>(new MemoryStream(Silence())), Text));

    /// <summary>WAV: 8 кГц, 8 біт, моно; 128 — тиша.</summary>
    private static byte[] Silence()
    {
        const int rate = 8000, length = rate * 2;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII);
        writer.Write("RIFF"u8);
        writer.Write(36 + length);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate);
        writer.Write((short)1);
        writer.Write((short)8);
        writer.Write("data"u8);
        writer.Write(length);
        writer.Write(Enumerable.Repeat((byte)128, length).ToArray());
        writer.Flush();
        return stream.ToArray();
    }
}

/// <summary>Вибір адаптера — лише конфігурація (<c>Recruiting:Recordings:Adapter</c>, типово <c>manual</c>).</summary>
public static class MeetingRecordingAdapters
{
    public const string Manual = "manual";
    public const string Stub = "stub";
    public const string AdapterKey = "Recruiting:Recordings:Adapter";
    public const string AllowStubKey = "Recruiting:Recordings:AllowStub";

    public static string Configured(IConfiguration configuration) => StubAdapters.Value(configuration, AdapterKey);

    public static string? Error(IConfiguration configuration, string environment) =>
        StubAdapters.Error(configuration, environment, AdapterKey, AllowStubKey, "записи Teams чекають доступу до Microsoft 365 (Q-372)");
}

/// <summary>Спільне правило адаптерів: <c>manual</c> — будь-де, <c>stub</c> — лише Local, CI, Testing з явним дозволом, інше — хост не стартує.</summary>
internal static class StubAdapters
{
    public const string Manual = "manual";
    public const string Stub = "stub";

    public static string Value(IConfiguration configuration, string key)
    {
        var value = (configuration[key] ?? "").Trim().ToLowerInvariant();
        return value.Length == 0 ? Manual : value;
    }

    public static string? Error(IConfiguration configuration, string environment, string key, string allowKey, string pending) => Value(configuration, key) switch
    {
        Manual => null,
        Stub when string.Equals(configuration[allowKey]?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
                  && InterviewCalendarAdapters.StubEnvironments.Contains(environment, StringComparer.OrdinalIgnoreCase) => null,
        Stub => $"{key}=stub дозволено лише в середовищах {string.Join(", ", InterviewCalendarAdapters.StubEnvironments)} і з {allowKey}=true.",
        var other => $"{key}: адаптера «{other}» немає (manual або stub); {pending}."
    };
}

internal sealed class RecruitingAdaptersStartupCheck(IConfiguration configuration, IHostEnvironment environment) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var error = MeetingRecordingAdapters.Error(configuration, environment.EnvironmentName) ?? JobBoardSites.Error(configuration, environment.EnvironmentName);
        return error is null ? Task.CompletedTask : throw new InvalidOperationException(error);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
