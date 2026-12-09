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
/// Створює особу з source = hrm (ext_ref — id анкети) один раз: повторний виклик з тим самим ext_ref або тим самим blind
/// index повертає наявну особу. Одночасні виклики вирішує унікальний індекс.
/// </summary>
internal sealed class RegisterFutureEmployeeHandler(OrgDbContext db) : ICommandHandler<RegisterFutureEmployeeCommand, Guid>
{
    public async Task<Guid> Handle(RegisterFutureEmployeeCommand command, CancellationToken ct)
    {
        var existing = await Find(command, ct);
        if (existing is not null) return existing.Value;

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
            // Паралельний виклик устиг першим: беремо його результат.
            db.Entry(person).State = EntityState.Detached;
            return await Find(command, ct) ?? throw new InvalidOperationException("Особу не створено.");
        }
        return person.Id;
    }

    private async Task<Guid?> Find(RegisterFutureEmployeeCommand command, CancellationToken ct)
    {
        var bySource = await db.People.AsNoTracking().Where(p => p.Source == OrgSources.Hrm && p.ExtRef == command.SourceRef)
            .Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
        if (bySource is not null || string.IsNullOrEmpty(command.TaxIdHash)) return bySource;
        return await db.People.AsNoTracking().Where(p => p.TaxIdHash == command.TaxIdHash)
            .Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
    }
}
