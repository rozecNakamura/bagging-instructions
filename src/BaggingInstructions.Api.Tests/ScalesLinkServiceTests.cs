using System.Text;
using BaggingInstructions.Api.Core;
using BaggingInstructions.Api.Entities;
using BaggingInstructions.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace BaggingInstructions.Api.Tests;

/// <summary>計量器連携 ORDER.csv：製造数（qty）列と、製造数から計算した必要数（reqpty）。</summary>
public class ScalesLinkServiceTests
{
    private static readonly DateOnly Day = new(2026, 2, 6);

    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static async Task SeedAsync(AppDbContext db, decimal qty, decimal? qtyUni0, decimal? car0)
    {
        var parent = new Item { ItemCd = "401001", ItemName = "親" };
        var child1 = new Item { ItemCd = "700001", ItemName = "子1", UnitCode0 = "0004" };
        var child2 = new Item { ItemCd = "700002", ItemName = "子2", UnitCode0 = "0002" };
        db.Items.AddRange(parent, child1, child2);
        db.ItemAdditionalInformations.AddRange(
            new ItemAdditionalInformation { ItemCd = "401001", Addinfo06 = "12345678", Car0 = car0, Item = parent },
            new ItemAdditionalInformation { ItemCd = "700001", Addinfo06 = "11111111", Item = child1 },
            new ItemAdditionalInformation { ItemCd = "700002", Addinfo06 = "22222222", Item = child2 });
        db.Units.AddRange(new Unit { UnitCode = "0004" }, new Unit { UnitCode = "0002" });

        var so = new SalesOrder { SalesOrderId = 1 };
        db.SalesOrders.Add(so);
        db.SalesOrderLines.Add(new SalesOrderLine
        {
            SalesOrderLineId = 100, SalesOrderId = 1, SalesOrder = so, ItemCd = "401001", Item = parent
        });
        db.OrderTables.Add(new OrderTable
        {
            SalesOrderLineId = 100,
            OrderTableId = 5001,
            ItemCode = "401001",
            ReleaseDate = Day,
            Qty = qty,
            QtyUni0 = qtyUni0,
            WorkCenterCode = "1",
            FacilityCode = BomFacility.Default
        });
        db.Boms.AddRange(
            new Bom
            {
                BomId = 1, FacilityCode = BomFacility.Default, ParentItemCd = "401001", ChildItemCd = "700001",
                ChildItem = child1, InputQty = 2m, OutputQty = 1m, YieldPercent = 100m
            },
            new Bom
            {
                // 投入 3 / 出来高 2、歩留まり 75% → 製造数 × 1.5 ÷ 0.75 ＝ 製造数 × 2
                BomId = 2, FacilityCode = BomFacility.Default, ParentItemCd = "401001", ChildItemCd = "700002",
                ChildItem = child2, InputQty = 3m, OutputQty = 2m, YieldPercent = 75m
            });
        await db.SaveChangesAsync();
    }

    private static async Task<string[]> ExportLinesAsync(AppDbContext db)
    {
        var bytes = await new ScalesLinkService(db).BuildOrderCsvAsync(Day, Day, CancellationToken.None);
        return Encoding.UTF8.GetString(bytes).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public async Task Order_csv_has_qty_column_and_reqpty_computed_from_manufacturing_qty()
    {
        await using var db = NewDb();
        await SeedAsync(db, qty: 10m, qtyUni0: null, car0: null);

        var lines = await ExportLinesAsync(db);

        Assert.Equal("orderid,itemcd,plandate,qty,workcenterid,chlditemcd,reqpty,unitid", lines[0]);
        Assert.Equal("5001,12345678,2026/2/6,10,1,11111111,20,0004", lines[1]);
        Assert.Equal("5001,12345678,2026/2/6,10,1,22222222,20,0002", lines[2]);
        Assert.Equal(3, lines.Length);
    }

    [Fact]
    public async Task Order_csv_uses_ordertable_qty_as_unit0_even_when_qtyuni_is_set()
    {
        // qty は各単位の入力を単位0に換算済み。qtyuni0〜3 は使わない
        await using var db = NewDb();
        await SeedAsync(db, qty: 8m, qtyUni0: 999m, car0: null);

        var lines = await ExportLinesAsync(db);

        Assert.Equal("5001,12345678,2026/2/6,8,1,11111111,16,0004", lines[1]);
        Assert.Equal("5001,12345678,2026/2/6,8,1,22222222,16,0002", lines[2]);
    }

    [Fact]
    public async Task Order_csv_rounds_reqpty_up_to_3_decimals()
    {
        // 製造数 5 × 2 ÷ 0.75 ＝ 13.333… → 13.334（子2 は 5 × 1.5 ÷ 0.75 ＝ 10 のまま）
        await using var db = NewDb();
        await SeedAsync(db, qty: 5m, qtyUni0: null, car0: null);
        var bom = await db.Boms.SingleAsync(b => b.BomId == 1);
        bom.YieldPercent = 75m;
        await db.SaveChangesAsync();

        var lines = await ExportLinesAsync(db);

        Assert.Equal("5001,12345678,2026/2/6,5,1,11111111,13.334,0004", lines[1]);
        Assert.Equal("5001,12345678,2026/2/6,5,1,22222222,10,0002", lines[2]);
    }

    [Fact]
    public async Task Order_csv_does_not_divide_qty_by_car()
    {
        // car が設定されていても qty（単位0換算済み）をさらに換算しない
        await using var db = NewDb();
        await SeedAsync(db, qty: 30m, qtyUni0: null, car0: 3m);

        var lines = await ExportLinesAsync(db);

        Assert.Equal("5001,12345678,2026/2/6,30,1,11111111,60,0004", lines[1]);
    }
}
