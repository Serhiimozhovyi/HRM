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
