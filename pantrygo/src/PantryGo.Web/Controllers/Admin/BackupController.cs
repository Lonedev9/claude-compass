using Microsoft.AspNetCore.Mvc;
using PantryGo.Web.Services;

namespace PantryGo.Web.Controllers.Admin;

public sealed class BackupIndexViewModel
{
    public required IReadOnlyList<FileInfo> ServerBackups { get; init; }
    public int MaxUploadMegabytes { get; init; }
    public string? Problem { get; init; }
    public IReadOnlyList<string> Errors { get; init; } = [];
}

public sealed class RestoreConfirmViewModel
{
    public required RestoreInspection Inspection { get; init; }
    public string? Problem { get; init; }
}

/// <summary>Download a backup ZIP, and restore from an uploaded ZIP or a server-side backup (validate → confirm → restore).</summary>
[Route("Admin/Backup")]
public class BackupController(BackupService backups, TimeProvider clock, Microsoft.Extensions.Options.IOptions<PantryGoOptions> options) : AdminBase
{
    private const string View_ = "~/Views/Backup/Index.cshtml";
    private const string Confirm_ = "~/Views/Backup/Confirm.cshtml";

    private IActionResult IndexView(string? problem = null, IReadOnlyList<string>? errors = null) => View(View_, new BackupIndexViewModel
    {
        ServerBackups = backups.ServerBackups(), MaxUploadMegabytes = options.Value.MaxBackupUploadMegabytes, Problem = problem, Errors = errors ?? [],
    });

    [HttpGet("")]
    public IActionResult Index() => IndexView();

    /// <summary>A ZIP with a consistent copy of the database (SQLite online backup) and a manifest.</summary>
    [HttpGet("Download")]
    public async Task<IActionResult> Download(CancellationToken ct)
    {
        var stream = TempStream();
        await backups.WriteBackupZipAsync(stream, User.Identity?.Name, ct);
        stream.Position = 0;
        return File(stream, "application/zip", $"pantrygo-backup-{clock.GetUtcNow():yyyyMMdd-HHmmss}.zip");
    }

    /// <summary>One of the server's backup files (for example the automatic pre-restore backup) as a backup ZIP.</summary>
    [HttpGet("DownloadServer")]
    public async Task<IActionResult> DownloadServer(string? name, CancellationToken ct)
    {
        var file = backups.FindServerBackup(name);
        if (file is null) return NotFound();
        var copy = Path.Combine(Path.GetTempPath(), $"pantrygo-{Infrastructure.AppPaths.NewToken()}.db");
        try
        {
            await Infrastructure.SqliteBackup.CopyToNewFileAsync(file.FullName, copy, singleFile: true, ct);
            var stream = TempStream();
            await backups.ZipDatabaseAsync(copy, stream, User.Identity?.Name, ct);
            stream.Position = 0;
            return File(stream, "application/zip", Path.GetFileNameWithoutExtension(file.Name) + ".zip");
        }
        finally { System.IO.File.Delete(copy); }
    }

    /// <summary>Step 1 of a restore: upload and validate. The live database is not touched.</summary>
    [HttpPost("Upload")]
    [RequestFormLimits(MultipartBodyLengthLimit = long.MaxValue)]
    public async Task<IActionResult> Upload(IFormFile? backup, CancellationToken ct)
    {
        if (backup is null || backup.Length == 0) return IndexView("Choose a PantryGo backup .zip file.");
        RestoreInspection inspection;
        await using (var s = backup.OpenReadStream())
            inspection = await backups.InspectZipAsync(s, backup.FileName, ct);
        if (!inspection.IsValid) return IndexView("The backup cannot be restored. Nothing was changed.", inspection.Errors);
        return View(Confirm_, new RestoreConfirmViewModel { Inspection = inspection });
    }

    [HttpPost("StageServer")]
    public async Task<IActionResult> StageServer(string? name, CancellationToken ct)
    {
        var inspection = await backups.InspectServerBackupAsync(name ?? "", ct);
        if (!inspection.IsValid) return IndexView("That backup cannot be restored. Nothing was changed.", inspection.Errors);
        return View(Confirm_, new RestoreConfirmViewModel { Inspection = inspection });
    }

    /// <summary>Step 2: explicit confirmation, then the restore.</summary>
    [HttpPost("Restore")]
    public async Task<IActionResult> Restore(string? token, string? confirmText, bool understand, CancellationToken ct)
    {
        var inspection = await backups.GetStagedAsync(token, ct);
        if (inspection is null) return IndexView("The uploaded backup has expired (staged files are kept for 2 hours). Upload it again.");
        if (!inspection.IsValid) return IndexView("The backup cannot be restored. Nothing was changed.", inspection.Errors);
        if (!understand || !string.Equals(confirmText?.Trim(), "RESTORE", StringComparison.Ordinal))
            return View(Confirm_, new RestoreConfirmViewModel { Inspection = inspection, Problem = "Tick the box and type RESTORE (in capitals) to confirm." });

        var result = await backups.RestoreAsync(token!, HttpContext.TraceIdentifier, User.Identity?.Name, CancellationToken.None);
        TempData[result.Success ? "Message" : "Error"] = result.Message;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("Cancel")]
    public IActionResult Cancel(string? token)
    {
        backups.DeleteStaged(token);
        TempData["Message"] = "Restore cancelled. Nothing was changed.";
        return RedirectToAction(nameof(Index));
    }

    private static FileStream TempStream() => new(Path.Combine(Path.GetTempPath(), $"pantrygo-{Infrastructure.AppPaths.NewToken()}.zip"),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
}
