using Microsoft.Extensions.Options;
using nClam;

namespace Hrm.Modules.Files.Infrastructure;

public sealed record ScanResult(bool Infected, string? Signature);

/// <summary>Порт антивірусної перевірки. Реальний адаптер — ClamAV; вмикається тоглом files.antivirus.</summary>
public interface IVirusScanner
{
    /// <summary>Кидає виняток, якщо перевірити не вдалося (файл тоді не приймається).</summary>
    Task<ScanResult> Scan(Stream content, CancellationToken ct);
}

public sealed class ClamAvOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 3310;
}

internal sealed class ClamAvScanner(IOptions<ClamAvOptions> options) : IVirusScanner
{
    private const long MaxStreamSize = Hrm.Modules.Files.Contracts.FileScanLimits.MaxBytes;

    public async Task<ScanResult> Scan(Stream content, CancellationToken ct)
    {
        var o = options.Value;
        var client = new ClamClient(o.Host, o.Port) { MaxStreamSize = MaxStreamSize };
        content.Position = 0;
        var result = await client.SendAndScanFileAsync(content, ct);
        content.Position = 0;
        return result.Result switch
        {
            ClamScanResults.Clean => new ScanResult(false, null),
            ClamScanResults.VirusDetected => new ScanResult(true, result.InfectedFiles?.FirstOrDefault()?.VirusName),
            _ => throw new InvalidOperationException($"ClamAV: {result.RawResult}")
        };
    }
}
