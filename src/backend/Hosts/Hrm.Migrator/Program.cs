using Hrm.Migrator;
using Hrm.Platform.Web;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddHrmFiles(builder.Environment.EnvironmentName);
builder.Configuration.AddHrmKeyVault(builder.Environment, excluded: HrmKeyVaultSecretManager.MigratorExcluded);
builder.AddHrmLogging();
builder.UseMigratorConnection();
builder.Services.AddHrmModules(builder.Configuration);
builder.Services.AddSingleton<Hrm.Platform.Persistence.IMigrationStep, HangfireSchemaStep>();

using var host = builder.Build();
var log = host.Services.GetRequiredService<ILogger<Program>>();
try
{
    await MigrationRunner.Run(host.Services);
    // Поля, що стали Protected (відомості про судимість, Q-285): шифруються одразу після міграцій; ідемпотентно.
    // Нічна джоба portal-retention повторює це як страховку.
    await using (var scope = host.Services.CreateAsyncScope())
    {
        var count = await scope.ServiceProvider.GetRequiredService<Hrm.Modules.CandidatePortal.Contracts.IPortalJobs>().ProtectPlaintextFields();
        if (count > 0) log.LogInformation("Зашифровано відкриті поля анкет: {Count}", count);
    }
    if (builder.Environment.IsEnvironment("Local") && builder.Configuration.GetValue<bool>("LocalSeed:Enabled"))
        await LocalSeeder.Run(host.Services);
    log.LogInformation("Міграції застосовано");
    return 0;
}
catch (Exception ex)
{
    log.LogCritical(ex, "Міграції не застосовано");
    return 1;
}
