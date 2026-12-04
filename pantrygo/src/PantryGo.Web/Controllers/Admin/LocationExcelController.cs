using Microsoft.AspNetCore.Mvc;
using PantryGo.Web.Infrastructure;
using PantryGo.Web.Services;

namespace PantryGo.Web.Controllers.Admin;

public sealed class ExcelImportViewModel
{
    public required string Kind { get; init; }
    public string Title => Kind == "Seats" ? "Seat-Location" : "Room-Location";
    public string BasePath => $"/Admin/{Kind}";
    public ImportPlan? Plan { get; init; }
    public string? Token { get; init; }
    public string? FileName { get; init; }
    public string? Problem { get; init; }
}

/// <summary>
/// Excel export, template and two-step import (upload → preview → apply) for rooms and seats. The uploaded file is
/// staged under the data directory with a random name; Apply re-validates it inside a transaction and only proceeds if
/// the result is identical to the preview the administrator confirmed.
/// </summary>
[Route("Admin/{kind:regex(^(Rooms|Seats)$)}/Excel")]
public class LocationExcelController(LocationExcelService excel, AppPaths paths, TimeProvider clock) : AdminBase
{
    private const string XlsxType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private string BaseUrl() => $"{Request.Scheme}://{Request.Host}{Request.PathBase}";
    private string Stamp() => clock.GetUtcNow().ToString("yyyyMMdd-HHmm");
    private string StagedPath(string token) => Path.Combine(paths.Staging, $"import-{token}.xlsx");

    [HttpGet("Export")]
    public async Task<IActionResult> Export(string kind, CancellationToken ct) => File(
        kind == "Seats" ? await excel.ExportSeatsAsync(BaseUrl(), false, ct) : await excel.ExportRoomsAsync(BaseUrl(), false, ct),
        XlsxType, $"pantrygo-{kind.ToLowerInvariant()}-{Stamp()}.xlsx");

    [HttpGet("Template")]
    public async Task<IActionResult> Template(string kind, CancellationToken ct) => File(
        kind == "Seats" ? await excel.ExportSeatsAsync(BaseUrl(), true, ct) : await excel.ExportRoomsAsync(BaseUrl(), true, ct),
        XlsxType, $"pantrygo-{kind.ToLowerInvariant()}-template.xlsx");

    [HttpGet("Import")]
    public IActionResult Import(string kind) => View("~/Views/LocationExcel/Import.cshtml", new ExcelImportViewModel { Kind = kind });

    /// <summary>Step 1: upload and preview. Nothing is written to the database.</summary>
    [HttpPost("Import")]
    [RequestSizeLimit(LocationExcelService.MaxFileBytes + 64 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = LocationExcelService.MaxFileBytes + 64 * 1024)]
    public async Task<IActionResult> Preview(string kind, IFormFile? file, CancellationToken ct)
    {
        IActionResult Fail(string message) => View("~/Views/LocationExcel/Import.cshtml", new ExcelImportViewModel { Kind = kind, Problem = message });
        if (file is null || file.Length == 0) return Fail("Choose an .xlsx file to upload.");
        if (file.Length > LocationExcelService.MaxFileBytes) return Fail($"The file is larger than {LocationExcelService.MaxFileBytes / 1024 / 1024} MB.");
        if (!file.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) return Fail("Upload an Excel workbook (.xlsx). Older .xls and .csv files are not accepted.");

        paths.CleanStaging(TimeSpan.FromHours(2));
        var token = AppPaths.NewToken();
        var staged = StagedPath(token);
        await using (var dst = System.IO.File.Create(staged))
            await file.CopyToAsync(dst, ct);

        ImportPlan plan;
        await using (var src = System.IO.File.OpenRead(staged))
            plan = await excel.PlanAsync(kind, src, ct);
        if (!plan.CanApply) System.IO.File.Delete(staged);
        return View("~/Views/LocationExcel/Preview.cshtml", new ExcelImportViewModel
        {
            Kind = kind, Plan = plan, Token = plan.CanApply ? token : null, FileName = BrandedQrService.SafeFileName(file.FileName),
        });
    }

    /// <summary>Step 2: apply the previewed file in one transaction.</summary>
    [HttpPost("Apply")]
    public async Task<IActionResult> Apply(string kind, string? token, string? fingerprint, string? fileName, CancellationToken ct)
    {
        if (!AppPaths.IsToken(token) || !System.IO.File.Exists(StagedPath(token!)))
        {
            TempData["Error"] = "The uploaded file has expired or was already applied. Upload it again.";
            return RedirectToAction(nameof(Import), new { kind });
        }
        var staged = StagedPath(token!);
        (ImportPlan Plan, bool Applied, string? Problem) result;
        await using (var src = System.IO.File.OpenRead(staged))
            result = await excel.ApplyAsync(kind, src, fingerprint ?? "", ct);
        if (!result.Applied)
        {
            if (!result.Plan.CanApply) System.IO.File.Delete(staged);
            return View("~/Views/LocationExcel/Preview.cshtml", new ExcelImportViewModel
            {
                Kind = kind, Plan = result.Plan, Token = result.Plan.CanApply ? token : null, FileName = BrandedQrService.SafeFileName(fileName), Problem = result.Problem,
            });
        }
        System.IO.File.Delete(staged);
        TempData["Message"] = $"Import complete: {result.Plan.New} added, {result.Plan.Changed} updated, {result.Plan.Unchanged} unchanged. No records were deleted.";
        return Redirect($"/Admin/{kind}");
    }
}
