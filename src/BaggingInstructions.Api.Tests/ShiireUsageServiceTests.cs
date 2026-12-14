using BaggingInstructions.Api.Core;
using BaggingInstructions.Api.DTOs;
using BaggingInstructions.Api.Entities;
using BaggingInstructions.Api.Services;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;

namespace BaggingInstructions.Api.Tests;

/// <summary>仕入品使用金額の照会（※2）と Excel 出力。計算実行（生 SQL）は実 DB でのみ動くため対象外。</summary>
public class ShiireUsageServiceTests
{
    private static (ShiireUsageService Service, AppDbContext App, CstmeatDbContext Other) Create()
    {
        var app = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var other = new CstmeatDbContext(new DbContextOptionsBuilder<CstmeatDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        return (new ShiireUsageService(app, other), app, other);
    }

    private static ShiireUsage Row(
        string ym, string kind, string cus, string loc, int group, int seq,
        string item, decimal amount, decimal usageQty = 0, string unit = "kg", decimal orderQty = 0) =>
        new()
        {
            TargetYm = ym,
            Kind = kind,
            CustomerCode = cus,
            LocationCode = loc,
            GroupKey = group,
            SeqNo = seq,
            ItemCode = item,
            ItemName = "名称" + item,
            Amount = amount,
            UsageQty = usageQty,
            UsageUnitName = seq == 0 ? "" : unit,
            OrderQty = orderQty,
            MinUnitName = seq == 0 ? "g" : "",
        };

    private static async Task SeedAsync(AppDbContext app, CstmeatDbContext other)
    {
        app.Customers.AddRange(
            new Customer { CustomerCode = "100", CustomerName = "病院グループ" },
            new Customer { CustomerCode = "300", CustomerName = "個人配食" });
        app.CustomerDeliveryLocations.AddRange(
            new CustomerDeliveryLocation { DeliveryLocationId = 1, CustomerCode = "100", LocationCode = "A", LocationName = "A病院" },
            new CustomerDeliveryLocation { DeliveryLocationId = 2, CustomerCode = "100", LocationCode = "B", LocationName = "B病院" });
        await app.SaveChangesAsync();

        other.ShiireUsages.AddRange(
            // 202610 製番品: A病院に製品 2 品、B病院に製品 1 品、300 まとめ
            Row("202610", "PN", "100", "A", 1, 0, "4001", 300, orderQty: 30),
            Row("202610", "PN", "100", "A", 1, 1, "7001", 200, 2),
            Row("202610", "PN", "100", "A", 1, 2, "7002", 100, 1),
            Row("202610", "PN", "100", "A", 2, 0, "4002", 50),
            Row("202610", "PN", "100", "A", 2, 1, "7001", 50, 0.5m),
            Row("202610", "PN", "100", "B", 3, 0, "4001", 70),
            Row("202610", "PN", "100", "B", 3, 1, "7001", 70, 0.7m),
            Row("202610", "PN", "300", "", 4, 0, "4001", 40),
            Row("202610", "PN", "300", "", 4, 1, "7001", 40, 0.4m),
            // 202610 MRP品
            Row("202610", "MRP", "", "", 5, 0, "5001", 500),
            Row("202610", "MRP", "", "", 5, 1, "7001", 500, 5),
            // 別月
            Row("202609", "PN", "100", "A", 1, 0, "4001", 9999));
        other.ShiireUsageRuns.Add(new ShiireUsageRun
        {
            TargetYm = "202610",
            StartedAt = new DateTime(2026, 11, 1, 9, 0, 0),
            FinishedAt = new DateTime(2026, 11, 1, 9, 5, 0),
            Status = "DONE",
        });
        await other.SaveChangesAsync();
    }

    [Fact]
    public async Task Header_sums_material_cost_per_store_using_product_rows_only()
    {
        var (service, app, other) = Create();
        await SeedAsync(app, other);

        var result = await service.SearchHeaderAsync("202610", "PN", null, null);

        Assert.Equal(3, result.Rows.Count);
        var a = result.Rows.Single(r => r.LocationCode == "A");
        Assert.Equal(350m, a.MaterialCost); // 製品 2 品の合計（原料行は二重計上しない）
        Assert.Equal("A病院", a.LocationName);
        Assert.Equal("病院グループ", a.CustomerName);
        Assert.Equal(70m, result.Rows.Single(r => r.LocationCode == "B").MaterialCost);
        var pooled = result.Rows.Single(r => r.CustomerCode == "300");
        Assert.Equal(40m, pooled.MaterialCost);
        Assert.Equal("（得意先で集計）", pooled.LocationName);
        Assert.Equal(460m, result.TotalCost);
        Assert.Equal(new DateTime(2026, 11, 1, 9, 5, 0), result.LastCalculatedAt);
    }

    [Fact]
    public async Task Header_can_be_filtered_by_customer_and_location()
    {
        var (service, app, other) = Create();
        await SeedAsync(app, other);

        var byCustomer = await service.SearchHeaderAsync("202610", "PN", "100", null);
        Assert.Equal(2, byCustomer.Rows.Count);

        var byLocation = await service.SearchHeaderAsync("2026-10", "PN", "100", "B");
        var row = Assert.Single(byLocation.Rows);
        Assert.Equal("B", row.LocationCode);
    }

    [Fact]
    public async Task Header_for_mrp_has_single_row_without_store_and_describes_it()
    {
        var (service, app, other) = Create();
        await SeedAsync(app, other);

        var result = await service.SearchHeaderAsync("202610", "mrp", null, null);

        var row = Assert.Single(result.Rows);
        Assert.Equal("MRP", result.Kind);
        Assert.Equal(500m, row.MaterialCost);
        Assert.Equal("（店舗なし／按分対象外）", row.CustomerName);
    }

    [Fact]
    public async Task Header_with_unknown_kind_defaults_to_pn_and_other_month_is_excluded()
    {
        var (service, app, other) = Create();
        await SeedAsync(app, other);

        var result = await service.SearchHeaderAsync("202610", null, null, null);

        Assert.Equal("PN", result.Kind);
        Assert.DoesNotContain(result.Rows, r => r.MaterialCost == 9999m);
    }

    [Fact]
    public async Task Header_has_no_last_calculated_time_before_first_run()
    {
        var (service, _, _) = Create();

        var result = await service.SearchHeaderAsync("202610", "PN", null, null);

        Assert.Empty(result.Rows);
        Assert.Null(result.LastCalculatedAt);
    }

    [Fact]
    public async Task Detail_without_breakdown_returns_only_product_rows()
    {
        var (service, app, other) = Create();
        await SeedAsync(app, other);

        var result = await service.SearchDetailAsync("202610", "PN", "100", "A", includeBreakdown: false);

        Assert.Equal(new[] { 1, 2 }, result.Rows.Select(r => r.GroupKey).ToArray());
        Assert.All(result.Rows, r => Assert.Equal(0, r.SeqNo));
        Assert.Equal(30m, result.Rows[0].OrderQty);
        Assert.Equal("g", result.Rows[0].MinUnitName);
        Assert.Null(result.Rows[0].UsageQty);
        Assert.Equal("A病院", result.LocationName);
    }

    [Fact]
    public async Task Detail_with_breakdown_returns_materials_in_group_and_sequence_order()
    {
        var (service, app, other) = Create();
        await SeedAsync(app, other);

        var result = await service.SearchDetailAsync("202610", "PN", "100", "A", includeBreakdown: true);

        Assert.Equal(new[] { (1, 0), (1, 1), (1, 2), (2, 0), (2, 1) },
            result.Rows.Select(r => (r.GroupKey, r.SeqNo)).ToArray());
        var material = result.Rows[1];
        Assert.Equal("7001", material.ItemCode);
        Assert.Equal(2m, material.UsageQty);
        Assert.Equal("kg", material.UsageUnitName);
        Assert.Null(material.OrderQty);
    }

    [Fact]
    public async Task Detail_for_pooled_customer_uses_empty_location()
    {
        var (service, app, other) = Create();
        await SeedAsync(app, other);

        var result = await service.SearchDetailAsync("202610", "PN", "300", null, includeBreakdown: false);

        var row = Assert.Single(result.Rows);
        Assert.Equal(40m, row.Amount);
        Assert.Equal("個人配食", result.CustomerName);
    }

    [Fact]
    public async Task Summary_totals_materials_by_kind_and_item()
    {
        var (service, app, other) = Create();
        await SeedAsync(app, other);

        var result = await service.SearchSummaryAsync("202610");

        var pn7001 = result.Rows.Single(r => r.Kind == "PN" && r.ItemCode == "7001");
        Assert.Equal(200m + 50m + 70m + 40m, pn7001.Amount);
        Assert.Equal(2m + 0.5m + 0.7m + 0.4m, pn7001.UsageQty);
        Assert.Equal("kg", pn7001.UsageUnitName);
        Assert.Equal(500m, result.Rows.Single(r => r.Kind == "MRP" && r.ItemCode == "7001").Amount);
        Assert.Equal(460m, result.TotalsByKind["PN"]);
        Assert.Equal(500m, result.TotalsByKind["MRP"]);
        Assert.DoesNotContain(result.Rows, r => r.ItemCode == "4001"); // 製品行は含めない
    }

    [Fact]
    public async Task Search_rejects_invalid_target_month()
    {
        var (service, _, _) = Create();

        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchHeaderAsync("2026", "PN", null, null));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchDetailAsync("", "PN", null, null, false));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchSummaryAsync("abc"));
        await Assert.ThrowsAsync<ArgumentException>(() => service.RunAsync("202613"));
    }

    // ---------------------------------------------------------------- Excel

    [Fact]
    public async Task Excel_product_only_contains_only_product_rows()
    {
        var (service, app, other) = Create();
        await SeedAsync(app, other);
        var rows = await service.ListAllAsync("202610", "PN");
        var (customers, locations) = await service.LoadNamesAsync();

        var bytes = new ShiireUsageExcelService().BuildDetailWorkbook(rows, customers, locations, false, "PN");

        using var wb = new XLWorkbook(new MemoryStream(bytes));
        var ws = wb.Worksheet("製品のみ");
        var dataRows = ws.RowsUsed().Skip(1).ToList();
        Assert.Equal(4, dataRows.Count);
        Assert.All(dataRows, r => Assert.Equal(0, r.Cell(6).GetValue<int>()));
        Assert.Equal("A病院", dataRows[0].Cell(4).GetString());
        Assert.Equal(300m, dataRows[0].Cell(11).GetValue<decimal>());
    }

    [Fact]
    public async Task Excel_with_breakdown_contains_material_rows_with_usage_columns()
    {
        var (service, app, other) = Create();
        await SeedAsync(app, other);
        var rows = await service.ListAllAsync("202610", "PN");
        var (customers, locations) = await service.LoadNamesAsync();

        var bytes = new ShiireUsageExcelService().BuildDetailWorkbook(rows, customers, locations, true, "PN");

        using var wb = new XLWorkbook(new MemoryStream(bytes));
        var ws = wb.Worksheet("内訳含む");
        var dataRows = ws.RowsUsed().Skip(1).ToList();
        Assert.Equal(rows.Count, dataRows.Count);
        var material = dataRows.First(r => r.Cell(7).GetString() == "7001");
        Assert.Equal(1, material.Cell(6).GetValue<int>());
        Assert.Equal(2m, material.Cell(12).GetValue<decimal>());
        Assert.Equal("kg", material.Cell(13).GetString());
        Assert.True(material.Cell(9).IsEmpty()); // 受注量は製品行のみ
    }

    [Fact]
    public async Task Excel_summary_lists_items_and_totals_per_kind()
    {
        var (service, app, other) = Create();
        await SeedAsync(app, other);
        var summary = await service.SearchSummaryAsync("202610");

        var bytes = new ShiireUsageExcelService().BuildSummaryWorkbook(summary);

        using var wb = new XLWorkbook(new MemoryStream(bytes));
        var ws = wb.Worksheet("月次集計");
        var text = string.Join("|", ws.CellsUsed().Select(c => c.GetString()));
        Assert.Contains("製番品 合計", text);
        Assert.Contains("MRP品 合計", text);
    }
}
