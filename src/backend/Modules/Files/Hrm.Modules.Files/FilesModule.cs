using Hrm.Modules.Files.Application;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Files.Endpoints;
using Hrm.Modules.Files.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Modules.Files;

public static class FilesPermissions
{
    public const string Read = "files.read";
}

public sealed class FilesModule : ModuleBase
{
    public static readonly FeatureDefinition AntivirusFeature = new(
        "files.antivirus", "—", "Антивірусна перевірка файлів",
        "Вмикає перевірку завантажених файлів через ClamAV (Files:ClamAv). Вимкнено — файли приймаються зі статусом skipped.");

    public override string Name => "Files";
    public override string Schema => "files";
    public override Type DbContextType => typeof(FilesDbContext);
    public override IReadOnlyList<FeatureDefinition> Features => [AntivirusFeature];
    public override IReadOnlyList<Permission> Permissions => [new(FilesPermissions.Read, "Завантаження файлів, до власників яких є доступ")];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<FilesDbContext>(configuration, Schema);
        services.Configure<DiskStorageOptions>(configuration.GetSection("Files:Disk"));
        services.Configure<S3StorageOptions>(configuration.GetSection("Files:S3"));
        services.Configure<ClamAvOptions>(configuration.GetSection("Files:ClamAv"));
        services.Configure<FilesHostOptions>(configuration.GetSection(FilesHostOptions.Section));

        // Files:Storage = S3 (за замовчуванням: MinIO, AWS, будь-яке S3-сумісне) | Disk (лише Local і тести, Root обов'язковий).
        if (string.Equals(configuration["Files:Storage"], "Disk", StringComparison.OrdinalIgnoreCase))
        {
            services.TryAddSingleton<IFileStorage, DiskFileStorage>();
            services.AddHostedService<DiskStorageStartupCheck>();
        }
        else
            services.TryAddSingleton<IFileStorage, S3FileStorage>();
        services.TryAddScoped<IVirusScanner, ClamAvScanner>();
        services.AddScoped<IFileStore, FileStore>();
        services.AddSingleton<IFileTextExtractor, FileTextExtractor>();
        services.AddHandlersFrom(typeof(FilesModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => FilesEndpoints.Map(endpoints);
}
