using Hrm.Modules.Psychology.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Psychology.Infrastructure;

/// <summary>
/// Лічильники місць групового заняття (TDD зрізу 3, «Конкурентність»; ADR-0026). Єдине місце в модулі з <c>ExecuteUpdate</c> (архітектурний
/// тест): лічильник змінюється умовним <c>UPDATE</c> у явній транзакції разом із реєстрацією, кількість змінених рядків вирішує результат.
/// <c>UPDATE</c> бере блокування рядка заняття до коміту, тож усі зміни місць одного заняття серіалізуються в Postgres без повторів.
/// Лічильники обходять інтерцептор: <c>updated_at</c> заняття не змінюється, у <c>change_log</c> вони не потрапляють (історію дає
/// <c>change_log</c> реєстрацій). Виклик поза транзакцією — помилка програміста.
/// </summary>
internal static class GroupSeats
{
    private static void EnsureTransaction(PsychDbContext db)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Лічильники місць змінюються лише в явній транзакції разом із реєстрацією.");
    }

    /// <summary>
    /// Взяти місце: <c>seats_taken + 1</c>, якщо заняття можна змінювати, є вільне місце й лист очікування порожній. Психолог із
    /// <paramref name="overCapacity"/> переповнює заняття без умови на місткість і лист. Повертає false — місця немає.
    /// </summary>
    public static async Task<bool> TakeSeat(PsychDbContext db, Guid sessionId, bool overCapacity, CancellationToken ct)
    {
        EnsureTransaction(db);
        var query = db.GroupSessions.Where(s => s.Id == sessionId
                                                && (s.Status == GroupSessionStatuses.Draft || s.Status == GroupSessionStatuses.Published));
        if (!overCapacity) query = query.Where(s => s.SeatsTaken < s.Capacity && s.Waitlisted == 0);
        return await query.ExecuteUpdateAsync(u => u.SetProperty(s => s.SeatsTaken, s => s.SeatsTaken + 1), ct) == 1;
    }

    /// <summary>Звільнити місце учасника (<paramref name="wasRegistered"/>) чи місце в листі очікування; лічильник не опускається нижче нуля.</summary>
    public static async Task Release(PsychDbContext db, Guid sessionId, bool wasRegistered, CancellationToken ct)
    {
        EnsureTransaction(db);
        var session = db.GroupSessions.Where(s => s.Id == sessionId);
        if (wasRegistered)
            await session.Where(s => s.SeatsTaken > 0).ExecuteUpdateAsync(u => u.SetProperty(s => s.SeatsTaken, s => s.SeatsTaken - 1), ct);
        else
            await session.Where(s => s.Waitlisted > 0).ExecuteUpdateAsync(u => u.SetProperty(s => s.Waitlisted, s => s.Waitlisted - 1), ct);
    }

    /// <summary>Заняття скасовано: усі реєстрації вже <c>session_cancelled</c>, лічильники — нулі.</summary>
    public static async Task Reset(PsychDbContext db, Guid sessionId, CancellationToken ct)
    {
        EnsureTransaction(db);
        await db.GroupSessions.Where(s => s.Id == sessionId)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.SeatsTaken, 0).SetProperty(s => s.Waitlisted, 0), ct);
    }
}
