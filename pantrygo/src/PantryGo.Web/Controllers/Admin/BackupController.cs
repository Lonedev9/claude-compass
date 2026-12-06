using Microsoft.AspNetCore.Mvc;
using PantryGo.Web.Services;

namespace PantryGo.Web.Controllers.Admin;

public sealed class BackupIndexViewModel
{
    public required IReadOnlyList<FileInfo> ServerBackups { get; init; }
    public int MaxUploadMegabytes { get; init; }
    public BackupCapabilities? Capabilities { get; init; }
    public string? CapabilityError { get; init; }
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

    private async Task<IActionResult> IndexView(string? problem = null, IReadOnlyList<string>? errors = null)
    {
        BackupCapabilities? caps = null;
        string? capError = null;
        try { caps = await backups.CapabilitiesAsync(HttpContext.RequestAborted); }
        catch (Microsoft.Data.SqlClient.SqlException ex) { capError = $"The permission check failed (SQL error {ex.Number})."; }
        return View(View_, new BackupIndexViewModel
        {
            ServerBackups = backups.ServerBackups(), MaxUploadMegabytes = options.Value.MaxBackupUploadMegabytes, Problem = problem, Errors = errors ?? [],
            Capabilities = caps, CapabilityError = capError,
        });
    }

    [HttpGet("")]
    public Task<IActionResult> Index() => IndexView();

    /// <summary>A logical backup ZIP: every table as JSON, read in one consistent transaction, plus a manifest with checksums.</summary>
    [HttpGet("Download")]
    public async Task<IActionResult> Download(CancellationToken ct)
    {
        var stream = TempStream();
        await backups.WriteBackupZipAsync(stream, User.Identity?.Name, ct);
        stream.Position = 0;
        return File(stream, "application/zip", $"pantrygo-backup-{clock.GetUtcNow():yyyyMMdd-HHmmss}.zip");
    }

    /// <summary>One of the backup ZIPs in the server's backups folder (for example the automatic pre-restore backup).</summary>
    [HttpGet("DownloadServer")]
    public IActionResult DownloadServer(string? name)
    {
        var file = backups.FindServerBackup(name);
        return file is null ? NotFound() : PhysicalFile(file.FullName, "application/zip", file.Name);
    }

    /// <summary>Step 1 of a restore: upload and validate. The live database is not touched.</summary>
    [HttpPost("Upload")]
    [RequestFormLimits(MultipartBodyLengthLimit = long.MaxValue)]
    public async Task<IActionResult> Upload(IFormFile? backup, CancellationToken ct)
    {
        if (backup is null || backup.Length == 0) return await IndexView("Choose a PantryGo backup .zip file.");
        RestoreInspection inspection;
        await using (var s = backup.OpenReadStream())
            inspection = await backups.InspectZipAsync(s, backup.FileName, ct);
        if (!inspection.IsValid) return await IndexView("The backup cannot be restored. Nothing was changed.", inspection.Errors);
        return View(Confirm_, new RestoreConfirmViewModel { Inspection = inspection });
    }

    [HttpPost("StageServer")]
    public async Task<IActionResult> StageServer(string? name, CancellationToken ct)
    {
        var inspection = await backups.InspectServerBackupAsync(name ?? "", ct);
        if (!inspection.IsValid) return await IndexView("That backup cannot be restored. Nothing was changed.", inspection.Errors);
        return View(Confirm_, new RestoreConfirmViewModel { Inspection = inspection });
    }

    /// <summary>Step 2: explicit confirmation, then the restore.</summary>
    [HttpPost("Restore")]
    public async Task<IActionResult> Restore(string? token, string? confirmText, bool understand, CancellationToken ct)
    {
        var inspection = await backups.GetStagedAsync(token, ct);
        if (inspection is null) return await IndexView("The uploaded backup has expired (staged files are kept for 2 hours). Upload it again.");
        if (!inspection.IsValid) return await IndexView("The backup cannot be restored. Nothing was changed.", inspection.Errors);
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
