using ClosedXML.Excel;
using BaggingInstructions.Api.DTOs;
using BaggingInstructions.Api.Entities;

namespace BaggingInstructions.Api.Services;

/// <summary>
/// 仕入品使用金額の Excel 出力（店舗別品目別仕入品使用金額照会）。テンプレート不要で ClosedXML から生成する。
/// 「製品のみ」は連番 0 の行（受注品目）、「内訳含む」は製品行に続けて仕入品の原料行を出力する。
/// 列は 得意先・店舗・グループキー・連番・品目コード・品目名称・食数／受注数量合計・最小単位・使用金額・使用数(手配)・単位(手配)。
/// </summary>
public sealed class ShiireUsageExcelService
{
    private static readonly string[] DetailHeaders =
    {
        "得意先コード", "得意先名", "店舗コード", "店舗名",
        "グループキー", "連番", "品目コード", "品目名称",
        "受注量\n合計", "単位\n(最小)", "使用\n金額", "使用数\n(手配)", "単位\n(手配)",
    };

    public byte[] BuildDetailWorkbook(
        IReadOnlyList<ShiireUsage> rows,
        Dictionary<string, string> customerNames,
        Dictionary<(string, string), string> locationNames,
        bool includeBreakdown,
        string kind)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(includeBreakdown ? "内訳含む" : "製品のみ");

        for (var i = 0; i < DetailHeaders.Length; i++)
        {
            var c = ws.Cell(1, i + 1);
            c.Value = DetailHeaders[i];
            c.Style.Font.Bold = true;
            c.Style.Alignment.WrapText = true;
            c.Style.Fill.BackgroundColor = XLColor.LightGray;
        }

        var r = 2;
        foreach (var row in rows.Where(x => includeBreakdown || x.SeqNo == 0))
        {
            var customerName = ShiireUsageService.CustomerDisplay(customerNames, row.CustomerCode, row.LocationCode);
            var locationName = ShiireUsageService.LocationDisplay(locationNames, row.CustomerCode, row.LocationCode);
            ws.Cell(r, 1).Value = row.CustomerCode;
            ws.Cell(r, 2).Value = customerName;
            ws.Cell(r, 3).Value = row.LocationCode;
            ws.Cell(r, 4).Value = locationName;
            ws.Cell(r, 5).Value = row.GroupKey;
            ws.Cell(r, 6).Value = row.SeqNo;
            ws.Cell(r, 7).Value = row.ItemCode;
            ws.Cell(r, 8).Value = row.ItemName;
            if (row.SeqNo == 0)
            {
                ws.Cell(r, 9).Value = row.OrderQty;
                ws.Cell(r, 10).Value = row.MinUnitName;
            }

            ws.Cell(r, 11).Value = row.Amount;
            if (row.SeqNo != 0)
            {
                ws.Cell(r, 12).Value = row.UsageQty;
                ws.Cell(r, 13).Value = row.UsageUnitName;
            }

            ws.Cell(r, 9).Style.NumberFormat.Format = "#,##0.######";
            ws.Cell(r, 11).Style.NumberFormat.Format = "#,##0.######";
            ws.Cell(r, 12).Style.NumberFormat.Format = "#,##0.######";
            if (row.SeqNo == 0)
                ws.Range(r, 1, r, DetailHeaders.Length).Style.Font.Bold = true;
            r++;
        }

        _ = kind;
        ws.SheetView.FreezeRows(1);
        ws.Columns().AdjustToContents(1, Math.Min(r, 200));
        ws.Column(8).Width = Math.Max(ws.Column(8).Width, 40);
        return Save(wb);
    }

    public byte[] BuildSummaryWorkbook(ShiireUsageSummaryResponseDto summary)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("月次集計");
        var headers = new[] { "区分", "品目コード", "品目名称", "使用数(手配)", "単位(手配)", "使用金額" };
        for (var i = 0; i < headers.Length; i++)
        {
            var c = ws.Cell(1, i + 1);
            c.Value = headers[i];
            c.Style.Font.Bold = true;
            c.Style.Fill.BackgroundColor = XLColor.LightGray;
        }

        var r = 2;
        foreach (var row in summary.Rows)
        {
            ws.Cell(r, 1).Value = KindLabel(row.Kind);
            ws.Cell(r, 2).Value = row.ItemCode;
            ws.Cell(r, 3).Value = row.ItemName;
            ws.Cell(r, 4).Value = row.UsageQty;
            ws.Cell(r, 5).Value = row.UsageUnitName;
            ws.Cell(r, 6).Value = row.Amount;
            ws.Cell(r, 4).Style.NumberFormat.Format = "#,##0.######";
            ws.Cell(r, 6).Style.NumberFormat.Format = "#,##0.######";
            r++;
        }

        r++;
        foreach (var kv in summary.TotalsByKind.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            ws.Cell(r, 1).Value = KindLabel(kv.Key) + " 合計";
            ws.Cell(r, 6).Value = kv.Value;
            ws.Cell(r, 6).Style.NumberFormat.Format = "#,##0.######";
            ws.Range(r, 1, r, 6).Style.Font.Bold = true;
            r++;
        }

        ws.SheetView.FreezeRows(1);
        ws.Columns().AdjustToContents(1, Math.Min(r, 200));
        return Save(wb);
    }

    public static string KindLabel(string kind) => kind switch
    {
        ShiireUsageCalculator.KindPn => "製番品",
        ShiireUsageCalculator.KindMrp => "MRP品",
        _ => kind,
    };

    private static byte[] Save(XLWorkbook wb)
    {
        using var stream = new MemoryStream();
        wb.SaveAs(stream);
        return stream.ToArray();
    }
}
