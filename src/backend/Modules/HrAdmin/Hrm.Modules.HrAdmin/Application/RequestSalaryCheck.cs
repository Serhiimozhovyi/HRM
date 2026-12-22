using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>Перевірка нового окладу: коди діапазону й бюджету, місяць бюджету й позначка тестових даних. Меж і сум немає.</summary>
public sealed record HrRequestSalaryCheckDto(string Range, string Budget, DateOnly? BudgetMonth, bool BudgetTestData);

public sealed record GetRequestSalaryCheckQuery(Guid Id) : IQuery<HrRequestSalaryCheckDto>;

/// <summary>
/// БВ-3: новий оклад проти діапазону й бюджету. Рахується на момент перегляду, поки запит чекає рішення, і нічого не блокує. Бачить лише той, хто вирішує чи
/// виконує запит і кому відкрито сам оклад; ініціатор — ніколи, навіть із дозволом: серією запитів він міг би вгадати межі діапазону.
/// </summary>
internal sealed class GetRequestSalaryCheckHandler(RequestAccess access, RequestCrypto crypto, HrEventAccess hrEvents, ISalaryCheck salary, IAccessLog accessLog)
    : IQueryHandler<GetRequestSalaryCheckQuery, HrRequestSalaryCheckDto>
{
    public async Task<HrRequestSalaryCheckDto> Handle(GetRequestSalaryCheckQuery query, CancellationToken ct)
    {
        var (r, s) = await access.Load(query.Id, ct);
        if (!s.IsHr(r) || !(await hrEvents.PayScope(ct)).Allows(r.DepartmentId)) throw new ForbiddenException();
        if (r.TypeCode != HrRequestTypes.SalaryChange || r.Status is not (HrRequestStatuses.Submitted or HrRequestStatuses.InApproval) || r.SubjectEmploymentId is not { } employment
            || r.PurgedAt is not null || RequestForms.Parse(r.TypeCode, crypto.Unprotect(r.Id, "payload", r.Payload)) is not SalaryChangeForm { NewSalary: { } amount } form)
            throw new NotFoundException("salary_check_not_available", "У цьому запиті немає окладу, який треба перевірити.");
        await accessLog.RecordMany("hr_request", [r.Id], AccessActions.View, "salary_check", ct);
        var result = await salary.Check(employment, amount, form.EffectiveDate ?? r.EffectiveDate ?? DateOnly.MaxValue, ct);
        return new HrRequestSalaryCheckDto(result.Range, result.Budget, result.BudgetMonth, result.BudgetTestData);
    }
}
