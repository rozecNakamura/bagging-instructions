using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using BaggingInstructions.Api.Services;

namespace BaggingInstructions.Api.Controllers;

/// <summary>商奉行出力2：受注明細の検索と商奉行受入用 CSV の出力。</summary>
[ApiController]
[Route("api/akinaibugyou-order")]
public class AkinaibugyouOrderController : ControllerBase
{
    private readonly AkinaibugyouOrderService _service;

    public AkinaibugyouOrderController(AkinaibugyouOrderService service)
    {
        _service = service;
    }

    public sealed class ExportRequest
    {
        public string? DateFrom { get; set; }
        public string? DateTo { get; set; }
        public string? FacilityType { get; set; }
        public string? ExportStatus { get; set; }
        public string? Customer { get; set; }
        public string? Store { get; set; }
        /// <summary>出力する受注明細ID。null なら条件に合う全件。</summary>
        public List<long>? LineIds { get; set; }
    }

    /// <summary>条件に合う受注明細の一覧を返す。</summary>
    [HttpGet("search")]
    public async Task<ActionResult<object>> Search(
        [FromQuery(Name = "date_from")] string? dateFrom,
        [FromQuery(Name = "date_to")] string? dateTo,
        [FromQuery(Name = "facility_type")] string? facilityType,
        [FromQuery(Name = "export_status")] string? exportStatus,
        [FromQuery(Name = "customer")] string? customer,
        [FromQuery(Name = "store")] string? store,
        CancellationToken ct)
    {
        var (filter, error) = BuildFilter(dateFrom, dateTo, facilityType, exportStatus, customer, store);
        if (filter == null) return BadRequest(new { detail = error });

        try
        {
            var rows = await _service.SearchAsync(filter, ct);
            return Ok(new
            {
                count = rows.Count,
                rows = rows.Select(r => new
                {
                    salesorderlineid = r.SalesOrderLineId,
                    salesorderid = r.SalesOrderId,
                    delivery_date = r.DeliveryDate?.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture) ?? "",
                    customer_code = r.CustomerCode,
                    bugyo_customer_code = r.BugyoCustomerCode,
                    customer_name = r.CustomerName,
                    location_code = r.LocationCode,
                    direct_delivery_code = r.DirectDeliveryCode,
                    location_name = r.LocationName,
                    item_code = r.ItemCode,
                    bugyo_item_code = r.BugyoItemCode,
                    bugyo_item_name = r.BugyoItemName,
                    quantity = AkinaibugyouOrderService.FormatQuantity(r.Quantity),
                    customer_order_no = r.CustomerOrderNo,
                    exported_at = r.ExportedAt,
                }),
            });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { detail = $"検索エラー: {ex.Message}" });
        }
    }

    /// <summary>CSV を出力し、出力した明細に出力済フラグ（出力日時）を付ける。</summary>
    [HttpPost("export")]
    public async Task<IActionResult> Export([FromBody] ExportRequest req, CancellationToken ct)
    {
        var (filter, error) = BuildFilter(req.DateFrom, req.DateTo, req.FacilityType, req.ExportStatus, req.Customer, req.Store);
        if (filter == null) return BadRequest(new { detail = error });
        if (req.LineIds != null && req.LineIds.Count == 0)
            return BadRequest(new { detail = "出力する明細を選択してください。" });

        try
        {
            var now = DateTime.Now;
            var result = await _service.ExportAsync(filter, req.LineIds, now, ct);
            if (result == null)
                return NotFound(new { detail = "出力対象の明細がありません。再度検索してください。" });

            var kind = filter.FacilityType == AkinaibugyouFacilityType.Own ? "自社" : "自社以外";
            var filename = $"商奉行出力2_{kind}_{now:yyyyMMddHHmmss}.csv";
            Response.Headers["X-Export-Count"] = result.Value.Count.ToString(CultureInfo.InvariantCulture);
            return File(result.Value.Bytes, "text/csv; charset=shift_jis", filename);
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { detail = $"出力エラー: {ex.Message}" });
        }
    }

    private static (AkinaibugyouOrderFilter? Filter, string Error) BuildFilter(
        string? dateFrom, string? dateTo, string? facilityType, string? exportStatus, string? customer, string? store)
    {
        if (!TryParseDate(dateFrom, out var from))
            return (null, "date_from はYYYYMMDD形式（8桁）で指定してください。");
        if (!TryParseDate(dateTo, out var to))
            return (null, "date_to はYYYYMMDD形式（8桁）で指定してください。");
        if (from > to)
            return (null, "納品日（開始）は納品日（終了）以前を指定してください。");

        AkinaibugyouFacilityType ft;
        switch ((facilityType ?? "").Trim())
        {
            case "own": ft = AkinaibugyouFacilityType.Own; break;
            case "other": ft = AkinaibugyouFacilityType.Other; break;
            default: return (null, "facility_type は own（自社の施設）または other（自社以外の施設）を指定してください。");
        }

        var es = (exportStatus ?? "").Trim() switch
        {
            "exported" => AkinaibugyouExportStatus.Exported,
            "all" => AkinaibugyouExportStatus.All,
            _ => AkinaibugyouExportStatus.Unexported,
        };

        return (new AkinaibugyouOrderFilter(from, to, ft, es, customer, store), "");
    }

    private static bool TryParseDate(string? s, out DateOnly date) =>
        DateOnly.TryParseExact((s ?? "").Replace("-", "").Trim(), "yyyyMMdd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}
