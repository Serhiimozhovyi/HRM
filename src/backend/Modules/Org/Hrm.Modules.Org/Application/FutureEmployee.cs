using FluentValidation;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Org.Application;

internal sealed class RegisterFutureEmployeeValidator : AbstractValidator<RegisterFutureEmployeeCommand>
{
    public RegisterFutureEmployeeValidator()
    {
        RuleFor(x => x.SourceRef).NotEmpty().MaximumLength(100);
        RuleFor(x => x.LastName).NotEmpty().MaximumLength(100).WithMessage("Вкажіть прізвище.");
        RuleFor(x => x.FirstName).NotEmpty().MaximumLength(100).WithMessage("Вкажіть ім'я.");
        RuleFor(x => x.MiddleName).MaximumLength(100);
        RuleFor(x => x.Email).MaximumLength(300);
        RuleFor(x => x.TaxIdHash).MaximumLength(64);
    }
}

/// <summary>
/// Створює особу з source = hrm (ext_ref — id анкети) один раз: повторний виклик з тим самим ext_ref повертає наявну особу.
/// Збіг лише за blind index РНОКПП з особою іншого джерела (1С, інша анкета) — конфлікт без створення й без зв'язку:
/// автоматичне злиття могло б приписати анкету чужій особі. Одночасні виклики вирішує унікальний індекс.
/// </summary>
internal sealed class RegisterFutureEmployeeHandler(OrgDbContext db) : ICommandHandler<RegisterFutureEmployeeCommand, FutureEmployeeRegistration>
{
    public async Task<FutureEmployeeRegistration> Handle(RegisterFutureEmployeeCommand command, CancellationToken ct)
    {
        var existing = await Find(command, ct);
        if (existing is not null) return existing;

        var person = Person.FutureEmployee(command.SourceRef, command.LastName.Trim(), command.FirstName.Trim(),
            string.IsNullOrWhiteSpace(command.MiddleName) ? null : command.MiddleName.Trim(),
            string.IsNullOrWhiteSpace(command.Email) ? null : command.Email.Trim(), command.TaxIdHash);
        db.People.Add(person);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Паралельний виклик устиг першим (або РНОКПП зайняли тієї ж миті): беремо його результат.
            db.Entry(person).State = EntityState.Detached;
            return await Find(command, ct) ?? throw new InvalidOperationException("Особу не створено.");
        }
        return new FutureEmployeeRegistration(person.Id, false);
    }

    private async Task<FutureEmployeeRegistration?> Find(RegisterFutureEmployeeCommand command, CancellationToken ct)
    {
        var bySource = await db.People.AsNoTracking().Where(p => p.Source == OrgSources.Hrm && p.ExtRef == command.SourceRef)
            .Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
        if (bySource is { } id) return new FutureEmployeeRegistration(id, false);
        if (string.IsNullOrEmpty(command.TaxIdHash)) return null;
        var byTaxId = await db.People.AsNoTracking().AnyAsync(p => p.TaxIdHash == command.TaxIdHash, ct);
        return byTaxId ? new FutureEmployeeRegistration(null, true) : null;
    }
}
