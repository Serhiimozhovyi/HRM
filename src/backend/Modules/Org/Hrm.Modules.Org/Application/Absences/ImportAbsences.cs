using ClosedXML.Excel;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;

namespace Hrm.Modules.Org.Application.Absences;

public sealed record ImportAbsencesCommand(Stream File, string Source) : ICommand<AbsenceImportReport>;

/// <summary>Ручний адаптер порту: файл → <see cref="AbsenceBatch"/> → <see cref="AbsenceBatchApplier"/>. Перевірки файлу — як в імпорті оргструктури.</summary>
internal sealed class ImportAbsencesHandler(AbsenceBatchApplier applier) : ICommandHandler<ImportAbsencesCommand, AbsenceImportReport>
{
    public async Task<AbsenceImportReport> Handle(ImportAbsencesCommand command, CancellationToken ct)
    {
        XlsxGuard.Check(command.File);
        XLWorkbook workbook;
        try { workbook = new XLWorkbook(command.File); }
        catch (Exception)
        {
            throw new AppException("org_import_bad_file", "Файл не вдалося прочитати: очікується книга Excel (.xlsx).", 400);
        }
        using var disposeWorkbook = workbook;

        // Структура файлу перевіряється до першої зміни в БД (Read кидає 400); далі одна транзакція в applier.
        var parsed = XlsxAbsenceReader.Read(workbook);
        return await applier.Apply(command.Source, parsed.Batch, parsed.Errors, parsed.ProtectedRefs, ct);
    }
}
