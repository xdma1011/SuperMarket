using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using SupermarketSystem.Application.Common.Interfaces;
using SupermarketSystem.Infrastructure.Persistence;
using SupermarketSystem.Infrastructure.Services;

namespace SupermarketSystem.Infrastructure.PostgreSql;

/// <summary>
/// نسخة PostgreSQL بأداة <c>pg_dump</c> (صيغة custom، بتترجّع بـ<c>pg_restore</c>). الملف بينكتب على جهاز الـAPI.
/// مسار الأداة: الإعداد <c>Database:PgDumpPath</c>، وإلا أحدث تنصيب بـProgram Files، وإلا الـPATH.
/// </summary>
public sealed class PostgresBackupService : IBackupService
{
    private readonly AppDbContext _context;
    private readonly ISettingsProvider _settingsProvider;
    private readonly IConfiguration _configuration;

    public PostgresBackupService(AppDbContext context, ISettingsProvider settingsProvider, IConfiguration configuration)
    {
        _context = context;
        _settingsProvider = settingsProvider;
        _configuration = configuration;
    }

    public async Task<BackupFileInfo> CreateBackupAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnectionStringBuilder(_context.Database.GetConnectionString()
            ?? throw new InvalidOperationException("لا يوجد connection string مُعدّ."));
        var configured = await _settingsProvider.GetStringAsync(
            BackupSettingsKeys.StorageDirectory, defaultValue: string.Empty, cancellationToken);
        var directory = !string.IsNullOrWhiteSpace(configured) && Path.IsPathRooted(configured)
            ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SupermarketSystem", "Backups");
        Directory.CreateDirectory(directory);

        var fileName = $"{connection.Database}_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}.dump";
        var filePath = Path.Combine(directory, fileName);

        var start = new ProcessStartInfo(FindPgDump()) { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[]
                 {
                     "--format=custom", "--no-password", $"--file={filePath}", $"--host={connection.Host}",
                     $"--port={connection.Port}", $"--username={connection.Username}", $"--dbname={connection.Database}"
                 })
        {
            start.ArgumentList.Add(argument);
        }

        // كلمة السر بمتغيّر البيئة لا بسطر الأوامر (سطر الأوامر ظاهر لكل العمليات).
        if (!string.IsNullOrEmpty(connection.Password))
        {
            start.Environment["PGPASSWORD"] = connection.Password;
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("تعذّر تشغيل pg_dump.");
        var errors = await process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);

        if (process.ExitCode != 0)
        {
            File.Delete(filePath);
            throw new InvalidOperationException($"فشل pg_dump (رمز {process.ExitCode}): {errors.Trim()}");
        }

        return new BackupFileInfo(fileName, filePath, new FileInfo(filePath).Length);
    }

    public Task CopyToSecondaryAsync(string sourceFilePath, string secondaryDirectory, CancellationToken cancellationToken) =>
        BackupFiles.CopyToSecondaryAsync(sourceFilePath, secondaryDirectory, cancellationToken);

    public Task<IReadOnlyList<string>> DeleteBackupFilesAsync(IReadOnlyList<string> filePaths, CancellationToken cancellationToken) =>
        BackupFiles.DeleteAsync(filePaths);

    private string FindPgDump()
    {
        if (_configuration["Database:PgDumpPath"] is { Length: > 0 } configured)
        {
            return configured;
        }

        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PostgreSQL");
        var installed = Directory.Exists(root)
            ? Directory.GetDirectories(root)
                .OrderByDescending(d => int.TryParse(Path.GetFileName(d), out var version) ? version : 0)
                .Select(d => Path.Combine(d, "bin", "pg_dump.exe"))
                .FirstOrDefault(File.Exists)
            : null;

        return installed ?? "pg_dump";
    }
}
