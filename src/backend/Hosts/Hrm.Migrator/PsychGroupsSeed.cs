using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Migrator;

/// <summary>
/// Local: групові заняття служби (TDD «Психологія, зріз 3», PR 1). Чотири опубліковані заняття «Психолога Тестового» — груповий сеанс БСТ онлайн
/// на 8 місць, індивідуальний сеанс БСТ очно («Вінниця, каб. 12»), тренінг «Стрес-менеджмент для керівників» і вебінар «Сон і відновлення» —
/// з вигаданими учасниками-клієнтами (заведені вручну, без облікових записів). Усі імена, тексти й посилання вигадані. Ідемпотентно: якщо в
/// психолога вже є заняття, нічого не робить. Без ключів Psychology чи без складу служби — пропускається.
/// </summary>
internal static class PsychGroupsSeed
{
    private const string Table = "group_session";

    public static async Task Run(IServiceProvider sp, Guid psychologistUserId, CancellationToken ct)
    {
        if (FieldProtectionRegistration.TryCreateDomain(sp.GetRequiredService<IConfiguration>(), "Psychology:Encryption", "psych") is not null) return;
        var db = sp.GetRequiredService<PsychDbContext>();
        var crypto = sp.GetRequiredService<PsychCrypto>();
        var staff = await db.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == psychologistUserId, ct);
        if (staff is null || await db.GroupSessions.AnyAsync(s => s.StaffId == staff.Id, ct)) return;
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();
        var kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, kyiv).DateTime);
        DateTimeOffset At(int days, int hour) =>
            new(TimeZoneInfo.ConvertTimeToUtc(today.AddDays(days).ToDateTime(new TimeOnly(hour, 0)), kyiv), TimeSpan.Zero);

        GroupSession Session(string kind, string? title, int capacity, DateTimeOffset start, int minutes, string format, string? location, string? link,
            string? description, string? goal)
        {
            var session = new GroupSession(kind, staff.Id, capacity);
            session.SetAnnouncement(title ?? GroupRules.DefaultTitle(kind)!, description, goal);
            session.SetTimeAndPlace(start, start.AddMinutes(minutes), format, location);
            session.SetMeetingLink(link is null ? null : crypto.Protect(Table, session.Id, "meeting_link", link));
            session.SetOptions(true, [], false, null, GroupRules.DefaultFeedback(kind));
            session.Publish(now);
            db.GroupSessions.Add(session);
            return session;
        }

        var sessions = new[]
        {
            (Session(GroupKinds.Bst, null, 8, At(3, 15), 90, Formats.Online, null, "https://meet.example.test/bst-group", "Груповий сеанс (вигаданий анонс).", null), 6),
            (Session(GroupKinds.Bst, null, 1, At(4, 10), 60, Formats.InPerson, "Вінниця, каб. 12", null, null, null), 1),
            (Session(GroupKinds.Training, "Стрес-менеджмент для керівників", 20, At(8, 11), 180, Formats.InPerson, "Полтава, конференц-зала (вигадано)", null,
                "Практичний тренінг: техніки саморегуляції й підтримки команди (вигаданий анонс).", "Навчитися помічати ознаки перевантаження."), 3),
            (Session(GroupKinds.Webinar, "Сон і відновлення", 100, At(10, 16), 60, Formats.Online, null, "https://meet.example.test/sleep-webinar",
                "Вебінар про гігієну сну (вигаданий анонс).", null), 4)
        };

        var participant = 0;
        foreach (var (session, count) in sessions)
            for (var i = 0; i < count; i++)
            {
                participant++;
                var client = new Client(null, null, null, ClientCategories.Employee, 1, now, ConsentSources.Psychologist);
                client.MarkGroupOnly();
                client.SetProtected(
                    crypto.ProtectJson("client", client.Id, "identity", new ClientIdentity(null, null)),
                    crypto.Protect("client", client.Id, "name", $"Учасник Вигаданий-{participant:00}"),
                    crypto.ProtectJson("client", client.Id, "org", new OrgSnapshot(null, null, null, "manual")));
                db.Clients.Add(client);
                db.GroupRegistrations.Add(GroupRegistration.ByStaff(session.Id, client.Id));
            }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        // Лічильники — як у GroupSeats (не через відстеження): кількість учасників кожного заняття.
        foreach (var (session, _) in sessions)
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"update psych.group_session set seats_taken = (select count(*) from psych.group_registration r where r.session_id = {session.Id} and r.status = 'registered') where id = {session.Id}",
                ct);
        await transaction.CommitAsync(ct);
    }
}
