using Hrm.Modules.Veterans.Domain;
using Hrm.Modules.Veterans.Infrastructure;

namespace Hrm.Modules.Veterans.Application;

/// <summary>Додає запис до незмінної історії справи (без збереження: потрапляє в ту саму транзакцію, що й зміна).</summary>
internal sealed class VeteranHistory(VeteransDbContext db, VeteranCrypto crypto, TimeProvider time)
{
    public static VeteranChangeDto Change(string field, string? was, string? became) => new(field, was, became);

    public static VeteranChangeDto Change(string field, DateOnly? was, DateOnly? became) => new(field, was?.ToString("yyyy-MM-dd"), became?.ToString("yyyy-MM-dd"));

    /// <summary>Поле без значень: текст (назва запиту, текст дії, email) в історію не потрапляє, лише факт зміни.</summary>
    public static VeteranChangeDto Changed(string field) => new(field, null, null);

    public CaseEvent Add(Guid caseId, Guid? requestId, Guid? actor, string kind, IReadOnlyList<VeteranChangeDto>? changes = null, string? note = null, string? createdWithKey = null)
    {
        var id = Guid.CreateVersion7();
        var e = CaseEvent.Create(id, caseId, requestId, time.GetUtcNow(), actor, kind, crypto.SealEvent(id, new EventData(changes, note)), createdWithKey);
        db.Events.Add(e);
        return e;
    }
}
