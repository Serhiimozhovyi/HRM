using ClosedXML.Excel;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;

namespace Hrm.Modules.Org.Application.Absences;

public sealed record ImportAbsencesCommand(Stream File, string Source, bool DryRun = false, bool ConfirmDeletes = false) : ICommand<AbsenceImportReport>;

/// <summary>Ручний адаптер порту: файл → <see cref="AbsenceBatch"/> → <see cref="AbsenceBatchApplier"/>. Перевірки файлу — як в імпорті оргструктури.</summary>
internal sealed class ImportAbsencesHandler(AbsenceBatchApplier applier, IDataScope scope) : ICommandHandler<ImportAbsencesCommand, AbsenceImportReport>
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
        // Видалення «зниклих» відсутностей — лише в підрозділах області org.import того, хто завантажує («все» — без обмеження).
        var allowed = await scope.DepartmentIds(OrgPermissions.Import, ct);
        var batch = allowed.Unrestricted ? parsed.Batch : parsed.Batch with { DeleteOnlyInDepartments = allowed.DepartmentIds };
        return await applier.Apply(command.Source, batch, parsed.Errors, parsed.ProtectedRefs,
            new AbsenceApplyOptions(command.DryRun, command.ConfirmDeletes), ct);
    }
}
