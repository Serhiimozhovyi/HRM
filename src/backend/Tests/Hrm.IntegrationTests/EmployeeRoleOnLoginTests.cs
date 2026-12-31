using Hrm.Platform.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.IntegrationTests;

/// <summary>Q-402: працівник, якого HRM знає з 1С, під час першого входу отримує роль «працівник»; звільнений — ні. Дані вигадані.</summary>
[Collection("hrm")]
public class EmployeeRoleOnLoginTests(HrmFixture fixture) : DevelopmentHarness(fixture)
{
    [Fact]
    public async Task Person_with_a_current_job_gets_the_employee_role_and_a_leaver_does_not()
    {
        var w = await NewWorld();
        var (workingEmail, leftEmail) = ($"w-{Guid.NewGuid():N}@talent-os.local", $"l-{Guid.NewGuid():N}@talent-os.local");
        await NewEmployee(w, email: workingEmail);
        var left = await NewEmployee(w, email: leftEmail);
        await fx.Exec($"update org.employment set end_date = '{Today().AddDays(-1):yyyy-MM-dd}' where id = '{left.Employment.Id}'");

        var grant = (await SignIn(workingEmail)).Grants.ShouldHaveSingleItem();
        grant.RoleCode.ShouldBe("employee");
        grant.Scope.ShouldBe(ScopeKind.Own);
        (await SignIn(leftEmail)).Grants.ShouldBeEmpty();
    }

    private async Task<UserAccess> SignIn(string email)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAccessResolver>()
            .Provision(Guid.NewGuid().ToString(), "Вигаданий Працівник", email, true, CancellationToken.None);
    }
}
