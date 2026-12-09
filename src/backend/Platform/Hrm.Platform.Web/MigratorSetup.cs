using Hrm.Platform.Persistence;
using Microsoft.Extensions.Hosting;

namespace Hrm.Platform.Web;

public static class MigratorSetup
{
    /// <summary>
    /// Hrm.Migrator: усі DbContext (зокрема з власним рядком, напр. HrmPsych) працюють під <c>ConnectionStrings:HrmMigrator</c>
    /// (роль-власник схем hrm_migrator; у Local — <c>hrm</c>). Web і Worker цього рядка не читають.
    /// </summary>
    public static void UseMigratorConnection(this IHostApplicationBuilder builder)
    {
        if (string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString(DbRegistration.MigratorConnectionStringName)))
            throw new InvalidOperationException("Не задано ConnectionStrings:HrmMigrator (підключення ролі-власника схем hrm_migrator).");
        builder.Services.AddSingleton<MigratorHostMarker>();
    }
}
