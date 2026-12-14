using Microsoft.AspNetCore.Mvc;
using BaggingInstructions.Api.DTOs;
using BaggingInstructions.Api.Services;

namespace BaggingInstructions.Api.Controllers;

/// <summary>仕入品使用金額（計算実行・店舗別照会・月次集計・Excel）。設計書: docs/仕入品使用金額_設計書.md</summary>
[ApiController]
[Route("api/shiire-usage")]
public class ShiireUsageController : ControllerBase
{
    private const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private readonly ShiireUsageService _service;
    private readonly ShiireUsageExcelService _excelService;
    private readonly ILogger<ShiireUsageController> _logger;

    public ShiireUsageController(
        ShiireUsageService service, ShiireUsageExcelService excelService, ILogger<ShiireUsageController> logger)
    {
        _service = service;
        _excelService = excelService;
        _logger = logger;
    }

    /// <summary>想定外の例外はログに記録し、内部情報（SQL・接続先など）を含まない汎用メッセージだけを返す。</summary>
    private ObjectResult ServerError(Exception ex, string what)
    {
        _logger.LogError(ex, "仕入品使用金額: {What}に失敗しました", what);
        return StatusCode(500, new { detail = $"{what}に失敗しました。詳細はサーバーのログを確認してください。" });
    }

    /// <summary>対象年月の仕入品使用金額を計算し、結果を保存する（同じ年月は作り直す）。</summary>
    [HttpPost("run")]
    public async Task<ActionResult<ShiireUsageRunResultDto>> Run([FromBody] ShiireUsageRunRequestDto request, CancellationToken ct)
    {
        try
        {
            var result = await _service.RunAsync(request?.TargetYm ?? "", ct);
            return Ok(result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { detail = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { detail = ex.Message });
        }
        catch (Exception ex)
        {
            return ServerError(ex, "計算");
        }
    }

    /// <summary>店舗別の材料費（照会ヘッダ）。kind は PN（製番品）または MRP（MRP品）。</summary>
    [HttpGet("header")]
    public async Task<ActionResult<ShiireUsageHeaderResponseDto>> Header(
        [FromQuery(Name = "target_ym")] string targetYm,
        [FromQuery(Name = "kind")] string? kind,
        [FromQuery(Name = "customer_code")] string? customerCode,
        [FromQuery(Name = "location_code")] string? locationCode,
        CancellationToken ct)
    {
        try
        {
            return Ok(await _service.SearchHeaderAsync(targetYm, kind, customerCode, locationCode, ct));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { detail = ex.Message });
        }
        catch (Exception ex)
        {
            return ServerError(ex, "検索");
        }
    }

    /// <summary>店舗別品目別の使用金額（照会明細）。include_breakdown=true で内訳（原料）を含む。</summary>
    [HttpGet("detail")]
    public async Task<ActionResult<ShiireUsageDetailResponseDto>> Detail(
        [FromQuery(Name = "target_ym")] string targetYm,
        [FromQuery(Name = "kind")] string? kind,
        [FromQuery(Name = "customer_code")] string? customerCode,
        [FromQuery(Name = "location_code")] string? locationCode,
        [FromQuery(Name = "include_breakdown")] bool includeBreakdown,
        CancellationToken ct)
    {
        try
        {
            return Ok(await _service.SearchDetailAsync(targetYm, kind, customerCode, locationCode, includeBreakdown, ct));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { detail = ex.Message });
        }
        catch (Exception ex)
        {
            return ServerError(ex, "検索");
        }
    }

    /// <summary>製番品・MRP品別の月次の使用原料集計。</summary>
    [HttpGet("summary")]
    public async Task<ActionResult<ShiireUsageSummaryResponseDto>> Summary(
        [FromQuery(Name = "target_ym")] string targetYm, CancellationToken ct)
    {
        try
        {
            return Ok(await _service.SearchSummaryAsync(targetYm, ct));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { detail = ex.Message });
        }
        catch (Exception ex)
        {
            return ServerError(ex, "検索");
        }
    }

    /// <summary>店舗別品目別仕入品使用金額照会の Excel。include_breakdown=false が「製品のみ」、true が「内訳含む」。</summary>
    [HttpGet("export/detail")]
    public async Task<IActionResult> ExportDetail(
        [FromQuery(Name = "target_ym")] string targetYm,
        [FromQuery(Name = "kind")] string? kind,
        [FromQuery(Name = "include_breakdown")] bool includeBreakdown,
        CancellationToken ct)
    {
        try
        {
            var rows = await _service.ListAllAsync(targetYm, kind, ct);
            var (customers, locations) = await _service.LoadNamesAsync(ct);
            var bytes = _excelService.BuildDetailWorkbook(rows, customers, locations, includeBreakdown, kind ?? "PN");
            var ym = ShiireUsageService.ParseTargetMonth(targetYm)!.Value.ToString("yyyyMM");
            var name = includeBreakdown ? "内訳含む" : "製品のみ";
            return File(bytes, XlsxContentType, $"店舗別品目別仕入品使用金額照会_{name}_{ym}.xlsx");
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { detail = ex.Message });
        }
        catch (Exception ex)
        {
            return ServerError(ex, "Excel 出力");
        }
    }

    [HttpGet("export/summary")]
    public async Task<IActionResult> ExportSummary(
        [FromQuery(Name = "target_ym")] string targetYm, CancellationToken ct)
    {
        try
        {
            var summary = await _service.SearchSummaryAsync(targetYm, ct);
            var bytes = _excelService.BuildSummaryWorkbook(summary);
            return File(bytes, XlsxContentType, $"仕入品使用金額_月次集計_{summary.TargetYm}.xlsx");
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { detail = ex.Message });
        }
        catch (Exception ex)
        {
            return ServerError(ex, "Excel 出力");
        }
    }
}
