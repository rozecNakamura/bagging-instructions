using System.Globalization;
using BaggingInstructions.Api.Core;
using BaggingInstructions.Api.DTOs;
using BaggingInstructions.Api.Entities;
using Microsoft.EntityFrameworkCore;

namespace BaggingInstructions.Api.Services;

/// <summary>
/// 仕入品使用金額の計算実行（※1）と照会（※2）。設計書: docs/仕入品使用金額_設計書.md
/// 計算は craftlineax（<see cref="AppDbContext"/>）の実績を読み、結果を craftlineaxother（<see cref="CstmeatDbContext"/>）の
/// shiireusage に保存する。計算ロジック本体は <see cref="ShiireUsageCalculator"/>。
/// </summary>
public sealed class ShiireUsageService
{
    private readonly AppDbContext _db;
    private readonly CstmeatDbContext _otherDb;
    private readonly ILogger<ShiireUsageService>? _logger;

    public ShiireUsageService(AppDbContext db, CstmeatDbContext otherDb, ILogger<ShiireUsageService>? logger = null)
    {
        _db = db;
        _otherDb = otherDb;
        _logger = logger;
    }

    /// <summary>YYYYMM または YYYY-MM を月初日に変換する。不正なら null。</summary>
    public static DateOnly? ParseTargetMonth(string? ym)
    {
        var digits = new string((ym ?? "").Where(char.IsDigit).ToArray());
        if (digits.Length != 6)
            return null;
        return DateOnly.TryParseExact(digits + "01", "yyyyMMdd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var d)
            ? d
            : null;
    }

    // ---------------------------------------------------------------- 計算実行（※1）

    public async Task<ShiireUsageRunResultDto> RunAsync(string targetYm, CancellationToken ct = default)
    {
        var month = ParseTargetMonth(targetYm)
            ?? throw new ArgumentException("対象年月は YYYYMM 形式で指定してください。");
        var ym = month.ToString("yyyyMM");
        var startedAt = DateTime.Now;

        try
        {
            await using var tx = await _otherDb.Database.BeginTransactionAsync(ct);

            // 同じ年月の同時実行を直列化する（トランザクション終了時に自動解放）。
            // 後から来た実行は先行の完了を待ってから、最新の実績で作り直す。結果が二重になることはない。
            var lockKey = "shiireusage:" + ym;
            await _otherDb.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext({lockKey}))", ct);

            var input = await LoadInputAsync(month, month, month.AddMonths(1), ct);
            var calc = ShiireUsageCalculator.Calculate(input);
            var now = DateTime.Now;
            foreach (var r in calc.Rows)
                r.CreatedAt = now;

            await _otherDb.ShiireUsages.Where(r => r.TargetYm == ym).ExecuteDeleteAsync(ct);
            await _otherDb.ShiireUsages.AddRangeAsync(calc.Rows, ct);

            var warnings = calc.Warnings.Distinct().ToList();
            var run = new ShiireUsageRun
            {
                TargetYm = ym,
                StartedAt = startedAt,
                FinishedAt = DateTime.Now,
                Status = "DONE",
                InputCount = input.Consumptions.Count,
                OutputCount = calc.Rows.Count,
                Message = warnings.Count > 0 ? Truncate(string.Join(" / ", warnings.Take(5)), 1000) : null,
            };
            _otherDb.ShiireUsageRuns.Add(run);
            await _otherDb.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            return ToRunResult(run, warnings);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "仕入品使用金額の計算に失敗しました（対象年月 {TargetYm}）", ym);
            await RecordFailureAsync(ym, startedAt, ex);
            throw;
        }
    }

    /// <summary>失敗した実行を履歴に残す。詳細（SQL 断片など）は保存せず例外の種類だけを残し、履歴の保存に失敗しても元の例外を優先する。</summary>
    private async Task RecordFailureAsync(string ym, DateTime startedAt, Exception ex)
    {
        try
        {
            _otherDb.ChangeTracker.Clear();
            _otherDb.ShiireUsageRuns.Add(new ShiireUsageRun
            {
                TargetYm = ym,
                StartedAt = startedAt,
                FinishedAt = DateTime.Now,
                Status = "ERROR",
                Message = $"計算に失敗しました（{ex.GetType().Name}）。詳細はサーバーのログを確認してください。",
            });
            await _otherDb.SaveChangesAsync();
        }
        catch (Exception logEx)
        {
            _logger?.LogError(logEx, "仕入品使用金額の実行履歴の保存に失敗しました（対象年月 {TargetYm}）", ym);
        }
    }

    private async Task<ShiireCalcInput> LoadInputAsync(DateOnly month, DateOnly start, DateOnly end, CancellationToken ct)
    {
        // 対象月に完成（原料投入）した確定済みの製造オーダーの、仕入品の消費。同じ groupid の完成（MFG_OUT）も確定済みのものだけ。
        // 取消済みは status が CANCELLED のため含まれない。
        var consumptions = await _db.Database
            .SqlQuery<ShiireConsumptionSqlRow>($@"
SELECT o.ordertableid AS ""OrderId"",
       COALESCE(o.productno, '') AS ""ProductNo"",
       COALESCE(o.itemcode, '') AS ""OrderItemCode"",
       COALESCE(oi.planningclassification, '') AS ""Classification"",
       t.itemcode AS ""MaterialCode"",
       COALESCE(mi.itemname, '') AS ""MaterialName"",
       t.quantity AS ""Quantity"",
       COALESCE(mi.issueunitcode, '') AS ""IssueUnitCode"",
       COALESCE(mi.unitcode0, '') AS ""Unit0Code"",
       COALESCE(mi.unitcode1, '') AS ""Unit1Code"",
       COALESCE(mi.unitcode2, '') AS ""Unit2Code"",
       COALESCE(mi.unitcode3, '') AS ""Unit3Code"",
       mi.conversionvalue1 AS ""Conversion1"",
       mi.conversionvalue2 AS ""Conversion2"",
       mi.conversionvalue3 AS ""Conversion3""
FROM transactions t
JOIN ordertable o ON o.ordertableid = t.referenceid
JOIN item mi ON mi.itemcode = t.itemcode
LEFT JOIN item oi ON oi.itemcode = o.itemcode
WHERE t.trxtype = 'MFG_IN'
  AND t.referencetype = 'MFG_ORDER'
  AND t.status = 'CONFIRMED'
  AND t.effectivedate >= {start}
  AND t.effectivedate < {end}
  AND mi.procurementtype = 'PO'
  AND EXISTS (
      SELECT 1 FROM transactions f
      WHERE f.groupid = t.groupid
        AND f.trxtype = 'MFG_OUT'
        AND f.status = 'CONFIRMED')
")
            .ToListAsync(ct);

        // 中間品（MO 品）の消費。MPS 由来の中間品オーダー（productno が空の製番品）の原料を、消費した親の製番へ按分するために使う。
        var intermediates = await _db.Database
            .SqlQuery<ShiireIntermediateSqlRow>($@"
SELECT o.ordertableid AS ""OrderId"",
       COALESCE(o.productno, '') AS ""ProductNo"",
       COALESCE(o.itemcode, '') AS ""OrderItemCode"",
       COALESCE(oi.planningclassification, '') AS ""Classification"",
       t.itemcode AS ""ItemCode"",
       t.quantity AS ""Quantity""
FROM transactions t
JOIN ordertable o ON o.ordertableid = t.referenceid
JOIN item mi ON mi.itemcode = t.itemcode
LEFT JOIN item oi ON oi.itemcode = o.itemcode
WHERE t.trxtype = 'MFG_IN'
  AND t.referencetype = 'MFG_ORDER'
  AND t.status = 'CONFIRMED'
  AND t.effectivedate >= {start}
  AND t.effectivedate < {end}
  AND mi.procurementtype = 'MO'
  AND EXISTS (
      SELECT 1 FROM transactions f
      WHERE f.groupid = t.groupid
        AND f.trxtype = 'MFG_OUT'
        AND f.status = 'CONFIRMED')
")
            .ToListAsync(ct);

        var materialCodes = consumptions.Select(c => c.MaterialCode).Distinct().ToArray();
        var productNos = consumptions
            .Where(c => !string.IsNullOrEmpty(c.ProductNo))
            .Select(c => c.ProductNo).Distinct().ToArray();

        // 入荷単価（transactions.unitprice は基本単位あたり）。月末までの入荷。
        var receipts = materialCodes.Length == 0
            ? new List<ShiireReceiptSqlRow>()
            : await _db.Database
                .SqlQuery<ShiireReceiptSqlRow>($@"
SELECT t.itemcode AS ""ItemCode"",
       t.effectivedate AS ""EffectiveDate"",
       t.quantity AS ""Quantity"",
       t.unitprice AS ""UnitPrice""
FROM transactions t
WHERE t.trxtype = 'ORDER_RECEIVE'
  AND t.status = 'CONFIRMED'
  AND t.unitprice > 0
  AND t.quantity > 0
  AND t.effectivedate < {end}
  AND t.itemcode = ANY({materialCodes})
")
                .ToListAsync(ct);

        // 店舗への割り振り用: 同じ productno の受注明細。確定済みの明細と order2（運用上、確定処理を行わず予定のまま残る受注）のみ。
        // 未確定（open／draft）の明細と、取消は含めない（既存帳票の SalesOrderStatusFilter と同じ定義）。
        var salesLines = productNos.Length == 0
            ? new List<ShiireSalesLineSqlRow>()
            : await _db.Database
                .SqlQuery<ShiireSalesLineSqlRow>($@"
SELECT l.productno AS ""ProductNo"",
       COALESCE(h.customercode, '') AS ""CustomerCode"",
       COALESCE(h.customerdeliverylocationcode, '') AS ""LocationCode"",
       COALESCE(l.quantity, 0) AS ""Quantity""
FROM salesorderline l
JOIN salesorder h ON h.salesorderid = l.salesorderid
WHERE l.productno = ANY({productNos})
  AND COALESCE(h.status, '') <> 'cancelled'
  AND (l.status = 'confirmed'
       OR (COALESCE(l.status, '') <> 'cancelled'
           AND EXISTS (
               SELECT 1 FROM salesorderlineaddinfo a
               WHERE a.salesorderlineid = l.salesorderlineid
                 AND lower(btrim(COALESCE(a.addinfo07, ''))) = 'order2')))
")
                .ToListAsync(ct);

        // 製品（最終品目）の名称・単位
        var itemCodes = consumptions
            .Select(c => string.Equals(c.Classification, "PN", StringComparison.OrdinalIgnoreCase)
                         && !string.IsNullOrEmpty(c.ProductNo)
                ? ShiireUsageCalculator.FinalItemFromProductNo(c.ProductNo, c.OrderItemCode)
                : c.OrderItemCode)
            .Distinct()
            .ToArray();
        var items = itemCodes.Length == 0
            ? new List<ShiireItemSqlRow>()
            : await _db.Database
                .SqlQuery<ShiireItemSqlRow>($@"
SELECT i.itemcode AS ""ItemCode"",
       COALESCE(i.itemname, '') AS ""Name"",
       COALESCE(i.unitcode0, '') AS ""Unit0Code""
FROM item i
WHERE i.itemcode = ANY({itemCodes})
")
                .ToListAsync(ct);

        var units = await _db.Database
            .SqlQuery<ShiireUnitSqlRow>($@"SELECT unitcode AS ""UnitCode"", COALESCE(unitname, '') AS ""UnitName"" FROM unit")
            .ToListAsync(ct);

        return new ShiireCalcInput
        {
            TargetMonth = month,
            Consumptions = consumptions.Select(c => new ShiireConsumptionRow
            {
                OrderId = c.OrderId,
                ProductNo = c.ProductNo,
                OrderItemCode = c.OrderItemCode,
                Classification = c.Classification,
                MaterialCode = c.MaterialCode,
                MaterialName = c.MaterialName,
                Quantity = c.Quantity,
                IssueUnitCode = c.IssueUnitCode,
                Unit0Code = c.Unit0Code,
                Unit1Code = c.Unit1Code,
                Unit2Code = c.Unit2Code,
                Unit3Code = c.Unit3Code,
                Conversion1 = c.Conversion1,
                Conversion2 = c.Conversion2,
                Conversion3 = c.Conversion3,
            }).ToList(),
            IntermediateConsumptions = intermediates.Select(i => new ShiireIntermediateConsumptionRow
            {
                OrderId = i.OrderId,
                ProductNo = i.ProductNo,
                OrderItemCode = i.OrderItemCode,
                Classification = i.Classification,
                ItemCode = i.ItemCode,
                Quantity = i.Quantity,
            }).ToList(),
            Receipts = receipts.Select(r => new ShiireReceiptRow
            {
                ItemCode = r.ItemCode,
                EffectiveDate = r.EffectiveDate,
                Quantity = r.Quantity,
                UnitPrice = r.UnitPrice,
            }).ToList(),
            SalesLines = salesLines.Select(s => new ShiireSalesLineRow
            {
                ProductNo = s.ProductNo,
                CustomerCode = s.CustomerCode,
                LocationCode = s.LocationCode,
                Quantity = s.Quantity,
            }).ToList(),
            Items = items
                .GroupBy(i => i.ItemCode, StringComparer.Ordinal)
                .ToDictionary(g => g.Key,
                    g => new ShiireItemInfo { Name = g.First().Name, Unit0Code = g.First().Unit0Code },
                    StringComparer.Ordinal),
            UnitNames = units
                .GroupBy(u => u.UnitCode, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().UnitName, StringComparer.Ordinal),
        };
    }

    // ---------------------------------------------------------------- 照会（※2）

    public async Task<ShiireUsageHeaderResponseDto> SearchHeaderAsync(
        string targetYm, string? kind, string? customerCode, string? locationCode, CancellationToken ct = default)
    {
        var ym = NormalizeYm(targetYm);
        var k = NormalizeKind(kind);

        var q = _otherDb.ShiireUsages.AsNoTracking().Where(r => r.TargetYm == ym && r.Kind == k && r.SeqNo == 0);
        if (!string.IsNullOrWhiteSpace(customerCode))
            q = q.Where(r => r.CustomerCode == customerCode);
        if (!string.IsNullOrWhiteSpace(locationCode))
            q = q.Where(r => r.LocationCode == locationCode);

        var sums = (await q.ToListAsync(ct))
            .GroupBy(r => (r.CustomerCode, r.LocationCode))
            .Select(g => new { g.Key.CustomerCode, g.Key.LocationCode, Cost = g.Sum(x => x.Amount) })
            .OrderBy(x => x.CustomerCode, StringComparer.Ordinal)
            .ThenBy(x => x.LocationCode, StringComparer.Ordinal)
            .ToList();

        var customerNames = await LoadCustomerNamesAsync(ct);
        var locationNames = await LoadLocationNamesAsync(ct);

        var lastRun = await _otherDb.ShiireUsageRuns.AsNoTracking()
            .Where(r => r.TargetYm == ym && r.Status == "DONE")
            .OrderByDescending(r => r.FinishedAt)
            .Select(r => r.FinishedAt)
            .FirstOrDefaultAsync(ct);

        var rows = sums.Select(x => new ShiireUsageHeaderRowDto
        {
            CustomerCode = x.CustomerCode,
            CustomerName = CustomerDisplay(customerNames, x.CustomerCode, x.LocationCode),
            LocationCode = x.LocationCode,
            LocationName = LocationDisplay(locationNames, x.CustomerCode, x.LocationCode),
            MaterialCost = x.Cost,
        }).ToList();

        return new ShiireUsageHeaderResponseDto
        {
            TargetYm = ym,
            Kind = k,
            Rows = rows,
            TotalCost = rows.Sum(r => r.MaterialCost),
            LastCalculatedAt = lastRun,
        };
    }

    public async Task<ShiireUsageDetailResponseDto> SearchDetailAsync(
        string targetYm, string? kind, string? customerCode, string? locationCode, bool includeBreakdown,
        CancellationToken ct = default)
    {
        var ym = NormalizeYm(targetYm);
        var k = NormalizeKind(kind);
        var cus = customerCode ?? "";
        var loc = locationCode ?? "";

        var q = _otherDb.ShiireUsages.AsNoTracking()
            .Where(r => r.TargetYm == ym && r.Kind == k && r.CustomerCode == cus && r.LocationCode == loc);
        if (!includeBreakdown)
            q = q.Where(r => r.SeqNo == 0);

        var list = await q.OrderBy(r => r.GroupKey).ThenBy(r => r.SeqNo).ToListAsync(ct);
        var customerNames = await LoadCustomerNamesAsync(ct);
        var locationNames = await LoadLocationNamesAsync(ct);

        return new ShiireUsageDetailResponseDto
        {
            TargetYm = ym,
            Kind = k,
            CustomerCode = cus,
            CustomerName = CustomerDisplay(customerNames, cus, loc),
            LocationCode = loc,
            LocationName = LocationDisplay(locationNames, cus, loc),
            Rows = list.Select(ToDetailDto).ToList(),
        };
    }

    /// <summary>Excel 出力用: 年月・区分の全明細。</summary>
    public async Task<List<ShiireUsage>> ListAllAsync(string targetYm, string? kind, CancellationToken ct = default)
    {
        var ym = NormalizeYm(targetYm);
        var k = NormalizeKind(kind);
        return await _otherDb.ShiireUsages.AsNoTracking()
            .Where(r => r.TargetYm == ym && r.Kind == k)
            .OrderBy(r => r.CustomerCode).ThenBy(r => r.LocationCode)
            .ThenBy(r => r.GroupKey).ThenBy(r => r.SeqNo)
            .ToListAsync(ct);
    }

    /// <summary>Excel 出力用の名称辞書（得意先コード／得意先コード＋店舗コード）。</summary>
    public async Task<(Dictionary<string, string> Customers, Dictionary<(string, string), string> Locations)> LoadNamesAsync(
        CancellationToken ct = default)
        => (await LoadCustomerNamesAsync(ct), await LoadLocationNamesAsync(ct));

    public async Task<ShiireUsageSummaryResponseDto> SearchSummaryAsync(string targetYm, CancellationToken ct = default)
    {
        var ym = NormalizeYm(targetYm);
        var rows = await _otherDb.ShiireUsages.AsNoTracking()
            .Where(r => r.TargetYm == ym && r.SeqNo > 0)
            .ToListAsync(ct);

        var summary = rows
            .GroupBy(r => (r.Kind, r.ItemCode))
            .Select(g => new ShiireUsageSummaryRowDto
            {
                Kind = g.Key.Kind,
                ItemCode = g.Key.ItemCode,
                ItemName = g.First().ItemName,
                UsageQty = g.Sum(x => x.UsageQty),
                UsageUnitName = g.First().UsageUnitName,
                Amount = g.Sum(x => x.Amount),
            })
            .OrderBy(r => r.Kind, StringComparer.Ordinal)
            .ThenBy(r => r.ItemCode, StringComparer.Ordinal)
            .ToList();

        return new ShiireUsageSummaryResponseDto
        {
            TargetYm = ym,
            Rows = summary,
            TotalsByKind = summary.GroupBy(r => r.Kind).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount)),
        };
    }

    // ---------------------------------------------------------------- 内部

    private static string NormalizeYm(string? ym)
    {
        var month = ParseTargetMonth(ym) ?? throw new ArgumentException("対象年月は YYYYMM 形式で指定してください。");
        return month.ToString("yyyyMM");
    }

    private static string NormalizeKind(string? kind)
    {
        var k = (kind ?? "").Trim().ToUpperInvariant();
        return k == ShiireUsageCalculator.KindMrp ? ShiireUsageCalculator.KindMrp : ShiireUsageCalculator.KindPn;
    }

    private async Task<Dictionary<string, string>> LoadCustomerNamesAsync(CancellationToken ct)
    {
        var list = await _db.Customers.AsNoTracking()
            .Select(c => new { c.CustomerCode, c.CustomerName })
            .ToListAsync(ct);
        return list.GroupBy(c => c.CustomerCode, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().CustomerName ?? "", StringComparer.Ordinal);
    }

    private async Task<Dictionary<(string, string), string>> LoadLocationNamesAsync(CancellationToken ct)
    {
        var list = await _db.CustomerDeliveryLocations.AsNoTracking()
            .Select(l => new { l.CustomerCode, l.LocationCode, l.LocationName })
            .ToListAsync(ct);
        return list
            .GroupBy(l => (l.CustomerCode ?? "", l.LocationCode ?? ""))
            .ToDictionary(g => g.Key, g => g.First().LocationName ?? "");
    }

    /// <summary>得意先名。得意先も店舗も空の行（MRP品・按分対象外・受注不明）には説明を付ける。</summary>
    public static string CustomerDisplay(Dictionary<string, string> names, string customerCode, string locationCode)
    {
        if (string.IsNullOrEmpty(customerCode))
            return string.IsNullOrEmpty(locationCode) ? "（店舗なし／按分対象外）" : "";
        return names.TryGetValue(customerCode, out var n) ? n : "";
    }

    public static string LocationDisplay(Dictionary<(string, string), string> names, string customerCode, string locationCode)
    {
        if (string.IsNullOrEmpty(locationCode))
            return string.IsNullOrEmpty(customerCode) ? "" : "（得意先で集計）";
        return names.TryGetValue((customerCode, locationCode), out var n) ? n : "";
    }

    private static ShiireUsageDetailRowDto ToDetailDto(ShiireUsage r) => new()
    {
        GroupKey = r.GroupKey,
        SeqNo = r.SeqNo,
        ItemCode = r.ItemCode,
        ItemName = r.ItemName,
        OrderQty = r.SeqNo == 0 ? r.OrderQty : null,
        MinUnitName = r.SeqNo == 0 ? r.MinUnitName : "",
        Amount = r.Amount,
        UsageQty = r.SeqNo == 0 ? null : r.UsageQty,
        UsageUnitName = r.SeqNo == 0 ? "" : r.UsageUnitName,
    };

    private static ShiireUsageRunResultDto ToRunResult(ShiireUsageRun run, List<string> warnings) => new()
    {
        TargetYm = run.TargetYm,
        Status = run.Status,
        InputCount = run.InputCount,
        OutputCount = run.OutputCount,
        StartedAt = run.StartedAt,
        FinishedAt = run.FinishedAt,
        Message = run.Message,
        Warnings = warnings,
    };

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}

internal sealed class ShiireConsumptionSqlRow
{
    public long OrderId { get; set; }
    public string ProductNo { get; set; } = "";
    public string OrderItemCode { get; set; } = "";
    public string Classification { get; set; } = "";
    public string MaterialCode { get; set; } = "";
    public string MaterialName { get; set; } = "";
    public decimal Quantity { get; set; }
    public string IssueUnitCode { get; set; } = "";
    public string Unit0Code { get; set; } = "";
    public string Unit1Code { get; set; } = "";
    public string Unit2Code { get; set; } = "";
    public string Unit3Code { get; set; } = "";
    public decimal? Conversion1 { get; set; }
    public decimal? Conversion2 { get; set; }
    public decimal? Conversion3 { get; set; }
}

internal sealed class ShiireIntermediateSqlRow
{
    public long OrderId { get; set; }
    public string ProductNo { get; set; } = "";
    public string OrderItemCode { get; set; } = "";
    public string Classification { get; set; } = "";
    public string ItemCode { get; set; } = "";
    public decimal Quantity { get; set; }
}

internal sealed class ShiireReceiptSqlRow
{
    public string ItemCode { get; set; } = "";
    public DateOnly EffectiveDate { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

internal sealed class ShiireSalesLineSqlRow
{
    public string ProductNo { get; set; } = "";
    public string CustomerCode { get; set; } = "";
    public string LocationCode { get; set; } = "";
    public decimal Quantity { get; set; }
}

internal sealed class ShiireItemSqlRow
{
    public string ItemCode { get; set; } = "";
    public string Name { get; set; } = "";
    public string Unit0Code { get; set; } = "";
}

internal sealed class ShiireUnitSqlRow
{
    public string UnitCode { get; set; } = "";
    public string UnitName { get; set; } = "";
}
