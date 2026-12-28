namespace SoulPilates.Modules.Reporting.Contracts;

/// <summary>A generated export file: raw bytes plus how to serve it.</summary>
public record ExportResult(byte[] Content, string ContentType, string FileName);

public interface IExportService
{
    /// <summary>Curated business datasets. <paramref name="format"/>: "xlsx" (default), "csv", "json".</summary>
    Task<ExportResult> ExportBusinessAsync(string format, CancellationToken ct = default);

    /// <summary>Full raw JSON dump of every collection (optionally zipped).</summary>
    Task<ExportResult> ExportFullBackupAsync(bool zip, CancellationToken ct = default);
}
