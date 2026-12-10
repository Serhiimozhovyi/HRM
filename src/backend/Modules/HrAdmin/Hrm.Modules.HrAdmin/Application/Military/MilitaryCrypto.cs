using System.Text.Json;
using Hrm.Platform.Security;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Шифрування реквізитів військового обліку (SDR-0001): контекст прив'язує шифр до запису й поля, тому шифр, перенесений в інше місце, не
/// розшифровується. Шифрує лише застосунок; БД бачить тільки <c>v1:…</c>.
/// </summary>
internal sealed class MilitaryCrypto(IFieldProtector protector)
{
    public static string RecordContext(Guid id, string field) => $"hradmin.military_record:{id}:{field}";
    public static string ChangeContext(Guid id) => $"hradmin.military_change:{id}:values";
    public static string NoteContext(Guid id) => $"hradmin.control_task:{id}:note";

    public string ProtectField(Guid recordId, string field, string? text) =>
        string.IsNullOrWhiteSpace(text) ? "" : protector.Protect(text.Trim(), RecordContext(recordId, field));

    public string UnprotectField(Guid recordId, string field, string cipher) =>
        string.IsNullOrEmpty(cipher) ? "" : protector.Unprotect(cipher, RecordContext(recordId, field));

    public string ProtectChange(Guid changeId, IReadOnlyDictionary<string, MilitaryChangeValue> values) =>
        protector.Protect(JsonSerializer.Serialize(values), ChangeContext(changeId));

    public IReadOnlyDictionary<string, MilitaryChangeValue> UnprotectChange(Guid changeId, string cipher) =>
        string.IsNullOrEmpty(cipher)
            ? new Dictionary<string, MilitaryChangeValue>()
            : JsonSerializer.Deserialize<Dictionary<string, MilitaryChangeValue>>(protector.Unprotect(cipher, ChangeContext(changeId))) ?? [];

    public string ProtectNote(Guid taskId, string? text) =>
        string.IsNullOrWhiteSpace(text) ? "" : protector.Protect(text.Trim(), NoteContext(taskId));

    public string UnprotectNote(Guid taskId, string cipher) => string.IsNullOrEmpty(cipher) ? "" : protector.Unprotect(cipher, NoteContext(taskId));
}

/// <summary>«Було/стало» одного поля у зашифрованому журналі змін.</summary>
public sealed record MilitaryChangeValue(string? Was, string? Became);
