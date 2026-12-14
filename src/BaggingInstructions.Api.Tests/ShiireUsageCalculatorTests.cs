using BaggingInstructions.Api.Entities;
using BaggingInstructions.Api.Services;

namespace BaggingInstructions.Api.Tests;

public class ShiireUsageCalculatorTests
{
    private static readonly DateOnly Month = new(2026, 10, 1);

    private static ShiireConsumptionRow Cons(
        string productNo, string orderItem, string material, decimal qty,
        string classification = "PN", string issueUnit = "G", string unit0 = "G",
        string unit1 = "", decimal? cv1 = null, string unit2 = "", decimal? cv2 = null, long orderId = 1) =>
        new()
        {
            OrderId = orderId,
            ProductNo = productNo,
            OrderItemCode = orderItem,
            Classification = classification,
            MaterialCode = material,
            MaterialName = "名称" + material,
            Quantity = qty,
            IssueUnitCode = issueUnit,
            Unit0Code = unit0,
            Unit1Code = unit1,
            Conversion1 = cv1,
            Unit2Code = unit2,
            Conversion2 = cv2,
        };

    private static ShiireReceiptRow Receipt(string item, DateOnly date, decimal qty, decimal price) =>
        new() { ItemCode = item, EffectiveDate = date, Quantity = qty, UnitPrice = price };

    private static ShiireSalesLineRow Sales(string productNo, string cus, string loc, decimal qty) =>
        new() { ProductNo = productNo, CustomerCode = cus, LocationCode = loc, Quantity = qty };

    private static ShiireCalcInput Input(
        List<ShiireConsumptionRow> cons,
        List<ShiireReceiptRow>? receipts = null,
        List<ShiireSalesLineRow>? sales = null) =>
        new()
        {
            TargetMonth = Month,
            Consumptions = cons,
            Receipts = receipts ?? new(),
            SalesLines = sales ?? new(),
            Items = new(StringComparer.Ordinal)
            {
                ["4001"] = new ShiireItemInfo { Name = "製品A", Unit0Code = "G" },
                ["7040160001"] = new ShiireItemInfo { Name = "みかん缶", Unit0Code = "G" },
                ["5001"] = new ShiireItemInfo { Name = "MRP半製品", Unit0Code = "G" },
            },
            UnitNames = new(StringComparer.Ordinal) { ["G"] = "g", ["BAG"] = "袋", ["KG"] = "kg" },
        };

    private const string PNo = "MATSUYAMA|20261004|2|1|4001";

    // ---------------------------------------------------------------- 単価

    [Fact]
    public void Price_is_weighted_average_of_receipts_in_target_month()
    {
        var input = Input(
            [Cons(PNo, "4001", "7001", 1000)],
            [
                Receipt("7001", new DateOnly(2026, 10, 3), 1000, 1m),
                Receipt("7001", new DateOnly(2026, 10, 20), 3000, 2m),
            ],
            [Sales(PNo, "100", "A", 1)]);

        var result = ShiireUsageCalculator.Calculate(input);

        // (1000*1 + 3000*2) / 4000 = 1.75 → 1000 g × 1.75
        var material = result.Rows.Single(r => r.SeqNo == 1);
        Assert.Equal(1750m, material.Amount);
    }

    [Fact]
    public void Price_falls_back_to_latest_receipt_before_month_when_no_receipt_in_month()
    {
        var input = Input(
            [Cons(PNo, "4001", "7001", 100)],
            [
                Receipt("7001", new DateOnly(2026, 7, 1), 100, 9m),
                Receipt("7001", new DateOnly(2026, 9, 10), 100, 3m),
                Receipt("7001", new DateOnly(2026, 9, 10), 300, 7m), // 同日は加重平均 (100*3+300*7)/400 = 6
                Receipt("7001", new DateOnly(2026, 11, 5), 100, 99m), // 対象月より後は使わない
            ],
            [Sales(PNo, "100", "A", 1)]);

        var result = ShiireUsageCalculator.Calculate(input);

        Assert.Equal(600m, result.Rows.Single(r => r.SeqNo == 1).Amount);
    }

    [Fact]
    public void Price_is_zero_when_item_was_never_received()
    {
        var input = Input([Cons(PNo, "4001", "7001", 100)], null, [Sales(PNo, "100", "A", 1)]);

        var result = ShiireUsageCalculator.Calculate(input);

        Assert.Equal(0m, result.Rows.Single(r => r.SeqNo == 1).Amount);
        Assert.Equal(0m, result.Rows.Single(r => r.SeqNo == 0).Amount);
    }

    [Fact]
    public void Receipts_without_price_or_quantity_are_ignored()
    {
        var input = Input(
            [Cons(PNo, "4001", "7001", 100)],
            [
                Receipt("7001", new DateOnly(2026, 10, 1), 100, 0m),
                Receipt("7001", new DateOnly(2026, 10, 2), 0m, 5m),
                Receipt("7001", new DateOnly(2026, 10, 3), 100, 2m),
            ],
            [Sales(PNo, "100", "A", 1)]);

        var result = ShiireUsageCalculator.Calculate(input);

        Assert.Equal(200m, result.Rows.Single(r => r.SeqNo == 1).Amount);
    }

    // ---------------------------------------------------------------- 製番品の店舗割り振り

    [Fact]
    public void Pn_amount_is_allocated_to_stores_by_order_quantity_ratio()
    {
        var input = Input(
            [Cons(PNo, "4001", "7001", 1000)],
            [Receipt("7001", new DateOnly(2026, 10, 1), 1000, 2m)], // 総額 2000
            [
                Sales(PNo, "100", "A", 30),
                Sales(PNo, "100", "B", 10),
                Sales(PNo, "200", "C", 60),
            ]);

        var result = ShiireUsageCalculator.Calculate(input);

        var products = result.Rows.Where(r => r.SeqNo == 0).ToList();
        Assert.Equal(3, products.Count);
        Assert.Equal(600m, products.Single(p => p.LocationCode == "A").Amount);
        Assert.Equal(200m, products.Single(p => p.LocationCode == "B").Amount);
        Assert.Equal(1200m, products.Single(p => p.LocationCode == "C").Amount);
        Assert.Equal(2000m, products.Sum(p => p.Amount));
        Assert.Equal(30m, products.Single(p => p.LocationCode == "A").OrderQty);
    }

    [Fact]
    public void Product_row_amount_equals_sum_of_material_rows()
    {
        var input = Input(
            [
                Cons(PNo, "4001", "7001", 1000),
                Cons(PNo, "4001", "7002", 500),
            ],
            [
                Receipt("7001", new DateOnly(2026, 10, 1), 1000, 2m),
                Receipt("7002", new DateOnly(2026, 10, 1), 1000, 3m),
            ],
            [Sales(PNo, "100", "A", 1), Sales(PNo, "100", "B", 2)]);

        var result = ShiireUsageCalculator.Calculate(input);

        foreach (var product in result.Rows.Where(r => r.SeqNo == 0))
        {
            var materials = result.Rows.Where(r => r.GroupKey == product.GroupKey && r.SeqNo > 0);
            Assert.Equal(materials.Sum(m => m.Amount), product.Amount);
        }
    }

    [Fact]
    public void Allocated_amounts_are_truncated_to_six_decimals()
    {
        // 1000 g × 1 円を 3 店舗に 1/3 ずつ → 333.333333（第 7 桁以降は切り捨て）
        var input = Input(
            [Cons(PNo, "4001", "7001", 1000)],
            [Receipt("7001", new DateOnly(2026, 10, 1), 1000, 1m)],
            [Sales(PNo, "100", "A", 1), Sales(PNo, "100", "B", 1), Sales(PNo, "100", "C", 1)]);

        var result = ShiireUsageCalculator.Calculate(input);

        Assert.All(result.Rows.Where(r => r.SeqNo == 1), r => Assert.Equal(333.333333m, r.Amount));
    }

    [Fact]
    public void Customer_300_is_pooled_without_location()
    {
        var input = Input(
            [Cons(PNo, "4001", "7001", 1000)],
            [Receipt("7001", new DateOnly(2026, 10, 1), 1000, 1m)],
            [
                Sales(PNo, "300", "018070", 10),
                Sales(PNo, "300", "000650", 10),
                Sales(PNo, "200", "200310", 20),
            ]);

        var result = ShiireUsageCalculator.Calculate(input);

        var products = result.Rows.Where(r => r.SeqNo == 0).OrderBy(r => r.CustomerCode).ToList();
        Assert.Equal(2, products.Count);
        Assert.Equal(("200", "200310"), (products[0].CustomerCode, products[0].LocationCode));
        Assert.Equal(500m, products[0].Amount);
        Assert.Equal(("300", ""), (products[1].CustomerCode, products[1].LocationCode));
        Assert.Equal(500m, products[1].Amount);
        Assert.Equal(20m, products[1].OrderQty);
    }

    [Fact]
    public void Product_with_7040_prefix_is_not_allocated_to_stores()
    {
        const string pno = "MATSUYAMA|20261004|2|1|7040160001";
        var input = Input(
            [Cons(pno, "7040160001", "7001", 100)],
            [Receipt("7001", new DateOnly(2026, 10, 1), 100, 1m)],
            [Sales(pno, "100", "A", 5), Sales(pno, "200", "B", 5)]);

        var result = ShiireUsageCalculator.Calculate(input);

        var product = Assert.Single(result.Rows, r => r.SeqNo == 0);
        Assert.Equal(("", ""), (product.CustomerCode, product.LocationCode));
        Assert.Equal("7040160001", product.ItemCode);
        Assert.Equal(100m, product.Amount);
        Assert.Equal(10m, product.OrderQty);
    }

    [Fact]
    public void Pn_without_matching_sales_line_goes_to_unallocated_row_and_keeps_total()
    {
        var input = Input(
            [Cons(PNo, "4001", "7001", 100)],
            [Receipt("7001", new DateOnly(2026, 10, 1), 100, 1m)],
            []);

        var result = ShiireUsageCalculator.Calculate(input);

        var product = Assert.Single(result.Rows, r => r.SeqNo == 0);
        Assert.Equal(("", ""), (product.CustomerCode, product.LocationCode));
        Assert.Equal(100m, product.Amount);
    }

    [Fact]
    public void Multiple_orders_with_same_productno_are_summed_into_one_product()
    {
        // 最終品目 4001 の製番に、半製品など別の製造オーダー（別の品目コード）が同じ productno で原料を消費する
        var input = Input(
            [
                Cons(PNo, "4001", "7001", 600, orderId: 1),
                Cons(PNo, "5502", "7001", 400, orderId: 2),
                Cons(PNo, "5502", "7002", 100, orderId: 2),
            ],
            [
                Receipt("7001", new DateOnly(2026, 10, 1), 1000, 1m),
                Receipt("7002", new DateOnly(2026, 10, 1), 1000, 10m),
            ],
            [Sales(PNo, "100", "A", 1)]);

        var result = ShiireUsageCalculator.Calculate(input);

        var product = Assert.Single(result.Rows, r => r.SeqNo == 0);
        Assert.Equal("4001", product.ItemCode);
        Assert.Equal("製品A", product.ItemName);
        var materials = result.Rows.Where(r => r.SeqNo > 0).ToList();
        Assert.Equal(2, materials.Count);
        Assert.Equal(1000m, materials.Single(m => m.ItemCode == "7001").Amount); // 600+400 = 1000 g × 1
        Assert.Equal(1000m, materials.Single(m => m.ItemCode == "7002").Amount); // 100 g × 10
        Assert.Equal(2000m, product.Amount);
    }

    // ---------------------------------------------------------------- MRP品

    [Fact]
    public void Mrp_orders_are_summed_by_order_item_without_store()
    {
        var input = Input(
            [
                Cons("", "5001", "7001", 100, classification: "MRP", orderId: 1),
                Cons("", "5001", "7001", 300, classification: "MRP", orderId: 2),
            ],
            [Receipt("7001", new DateOnly(2026, 10, 1), 1000, 2m)],
            [Sales("", "100", "A", 1)]);

        var result = ShiireUsageCalculator.Calculate(input);

        var product = Assert.Single(result.Rows, r => r.SeqNo == 0);
        Assert.Equal(ShiireUsageCalculator.KindMrp, product.Kind);
        Assert.Equal(("", ""), (product.CustomerCode, product.LocationCode));
        Assert.Equal("5001", product.ItemCode);
        Assert.Equal(800m, product.Amount); // 400 g × 2
        Assert.Equal(400m, Assert.Single(result.Rows, r => r.SeqNo == 1).UsageQty);
    }

    [Fact]
    public void Mrp_order_with_productno_is_not_allocated_to_stores()
    {
        // MRP 品は productno を持っていても店舗には結びつけない
        var input = Input(
            [Cons(PNo, "5001", "7001", 100, classification: "MRP")],
            [Receipt("7001", new DateOnly(2026, 10, 1), 100, 1m)],
            [Sales(PNo, "100", "A", 1)]);

        var result = ShiireUsageCalculator.Calculate(input);

        var product = Assert.Single(result.Rows, r => r.SeqNo == 0);
        Assert.Equal(ShiireUsageCalculator.KindMrp, product.Kind);
        Assert.Equal(("", ""), (product.CustomerCode, product.LocationCode));
    }

    // ---------------------------------------------------------------- 使用数の単位

    [Fact]
    public void Usage_qty_is_in_issue_unit_converted_by_conversion_value()
    {
        var input = Input(
            [Cons(PNo, "4001", "7001", 320000, issueUnit: "BAG", unit1: "BAG", cv1: 10000)],
            [Receipt("7001", new DateOnly(2026, 10, 1), 320000, 0.46m)],
            [Sales(PNo, "100", "A", 1)]);

        var result = ShiireUsageCalculator.Calculate(input);

        var m = result.Rows.Single(r => r.SeqNo == 1);
        Assert.Equal(32m, m.UsageQty);
        Assert.Equal("袋", m.UsageUnitName);
        Assert.Equal(147200m, m.Amount);
    }

    [Fact]
    public void Usage_unit_uses_unitcode0_when_issue_unit_is_not_set()
    {
        var input = Input(
            [Cons(PNo, "4001", "7001", 250, issueUnit: "", unit0: "KG")],
            null,
            [Sales(PNo, "100", "A", 1)]);

        var m = ShiireUsageCalculator.Calculate(input).Rows.Single(r => r.SeqNo == 1);

        Assert.Equal(250m, m.UsageQty);
        Assert.Equal("kg", m.UsageUnitName);
    }

    [Fact]
    public void Issue_unit_matching_second_alternative_unit_is_converted()
    {
        var row = Cons(PNo, "4001", "7001", 5000, issueUnit: "KG", unit0: "G", unit1: "BAG", cv1: 10000, unit2: "KG", cv2: 1000);

        var (qty, unit, warning) = ShiireUsageCalculator.ConvertToIssueUnit(row, 5000);

        Assert.Equal(5m, qty);
        Assert.Equal("KG", unit);
        Assert.Null(warning);
    }

    [Fact]
    public void Unknown_issue_unit_keeps_base_unit_and_warns()
    {
        var row = Cons(PNo, "4001", "7001", 100, issueUnit: "XX", unit0: "G");

        var (qty, unit, warning) = ShiireUsageCalculator.ConvertToIssueUnit(row, 100);

        Assert.Equal(100m, qty);
        Assert.Equal("G", unit);
        Assert.NotNull(warning);
        Assert.Contains("7001", warning);
    }

    [Fact]
    public void Issue_unit_with_zero_conversion_value_keeps_base_unit_and_warns()
    {
        var row = Cons(PNo, "4001", "7001", 100, issueUnit: "BAG", unit1: "BAG", cv1: 0);

        var (qty, unit, warning) = ShiireUsageCalculator.ConvertToIssueUnit(row, 100);

        Assert.Equal(100m, qty);
        Assert.Equal("G", unit);
        Assert.NotNull(warning);
    }

    // ---------------------------------------------------------------- 構成・採番

    [Fact]
    public void Group_keys_and_sequence_numbers_follow_spec()
    {
        const string pno2 = "MATSUYAMA|20261004|2|1|4002";
        var input = Input(
            [
                Cons(PNo, "4001", "7003", 10),
                Cons(PNo, "4001", "7001", 10),
                Cons(pno2, "4002", "7001", 10),
            ],
            [Receipt("7001", new DateOnly(2026, 10, 1), 100, 1m), Receipt("7003", new DateOnly(2026, 10, 1), 100, 1m)],
            [Sales(PNo, "100", "A", 1), Sales(pno2, "100", "A", 1)]);

        var rows = ShiireUsageCalculator.Calculate(input).Rows;

        // 製品（連番 0）→ 原料（連番 1〜、品目コード昇順）。グループキーは店舗・品目ごとに 1 から。
        Assert.Equal(new[] { (1, 0, "4001"), (1, 1, "7001"), (1, 2, "7003"), (2, 0, "4002"), (2, 1, "7001") },
            rows.Select(r => (r.GroupKey, r.SeqNo, r.ItemCode)).ToArray());
        Assert.All(rows, r => Assert.Equal("202610", r.TargetYm));
    }

    [Fact]
    public void Product_row_has_min_unit_name_and_materials_do_not()
    {
        var input = Input([Cons(PNo, "4001", "7001", 10)], null, [Sales(PNo, "100", "A", 7)]);

        var rows = ShiireUsageCalculator.Calculate(input).Rows;

        Assert.Equal("g", rows.Single(r => r.SeqNo == 0).MinUnitName);
        Assert.Equal("", rows.Single(r => r.SeqNo == 1).MinUnitName);
    }

    [Fact]
    public void Zero_quantity_consumption_is_skipped()
    {
        var input = Input([Cons(PNo, "4001", "7001", 0)], null, [Sales(PNo, "100", "A", 1)]);

        Assert.Empty(ShiireUsageCalculator.Calculate(input).Rows);
    }

    [Fact]
    public void Group_key_wraps_to_one_after_9999()
    {
        var cons = new List<ShiireConsumptionRow>();
        var sales = new List<ShiireSalesLineRow>();
        for (var i = 0; i < 10001; i++)
        {
            var item = "P" + i.ToString("D5");
            var pno = "MATSUYAMA|20261004|2|1|" + item;
            cons.Add(Cons(pno, item, "7001", 1));
            sales.Add(Sales(pno, "100", "A", 1));
        }

        var rows = ShiireUsageCalculator.Calculate(Input(cons, null, sales)).Rows;
        var keys = rows.Where(r => r.SeqNo == 0).Select(r => r.GroupKey).ToList();

        Assert.Equal(10001, keys.Count);
        Assert.Equal(9999, keys[9998]);
        Assert.Equal(1, keys[9999]); // 10000 件目は 1 に戻る
        Assert.Equal(2, keys[10000]);
    }

    [Theory]
    [InlineData("MATSUYAMA|20261004|2|1|4001", "XX", "4001")]
    [InlineData("4001", "XX", "XX")]
    [InlineData("MATSUYAMA|20261004|2|1|", "XX", "XX")]
    public void Final_item_is_last_segment_of_productno(string productNo, string fallback, string expected)
    {
        Assert.Equal(expected, ShiireUsageCalculator.FinalItemFromProductNo(productNo, fallback));
    }

    [Theory]
    [InlineData("202610", true)]
    [InlineData("2026-10", true)]
    [InlineData("2026/10", true)]
    [InlineData("202613", false)]
    [InlineData("2026", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Target_month_parsing(string? ym, bool valid)
    {
        Assert.Equal(valid, ShiireUsageService.ParseTargetMonth(ym).HasValue);
    }

    // ---------------------------------------------------------------- レビュー指摘の追加ケース

    [Fact]
    public void Material_without_any_receipt_adds_warning_listing_item_codes()
    {
        var input = Input(
            [Cons(PNo, "4001", "7001", 100), Cons(PNo, "4001", "7002", 100)],
            [Receipt("7002", new DateOnly(2026, 10, 1), 100, 1m)],
            [Sales(PNo, "100", "A", 1)]);

        var result = ShiireUsageCalculator.Calculate(input);

        var warning = Assert.Single(result.Warnings);
        Assert.Contains("1 品目", warning);
        Assert.Contains("7001", warning);
        Assert.DoesNotContain("7002", warning);
    }

    [Fact]
    public void No_price_warning_is_not_added_when_all_materials_have_a_price()
    {
        var input = Input(
            [Cons(PNo, "4001", "7001", 100)],
            [Receipt("7001", new DateOnly(2026, 9, 1), 100, 1m)],
            [Sales(PNo, "100", "A", 1)]);

        Assert.Empty(ShiireUsageCalculator.Calculate(input).Warnings);
    }

    [Fact]
    public void Receipts_only_after_target_month_give_zero_price()
    {
        var input = Input(
            [Cons(PNo, "4001", "7001", 100)],
            [Receipt("7001", new DateOnly(2026, 11, 2), 100, 5m)],
            [Sales(PNo, "100", "A", 1)]);

        var result = ShiireUsageCalculator.Calculate(input);

        Assert.Equal(0m, result.Rows.Single(r => r.SeqNo == 1).Amount);
        Assert.Single(result.Warnings);
    }

    [Fact]
    public void Product_with_7040_prefix_without_sales_lines_goes_to_unallocated_row()
    {
        const string pno = "MATSUYAMA|20261004|2|1|7040160001";
        var input = Input(
            [Cons(pno, "7040160001", "7001", 100)],
            [Receipt("7001", new DateOnly(2026, 10, 1), 100, 1m)],
            []);

        var product = Assert.Single(ShiireUsageCalculator.Calculate(input).Rows, r => r.SeqNo == 0);

        Assert.Equal(("", ""), (product.CustomerCode, product.LocationCode));
        Assert.Equal(100m, product.Amount);
        Assert.Equal(0m, product.OrderQty);
    }

    [Fact]
    public void Sales_lines_with_zero_or_negative_quantity_are_ignored_for_allocation()
    {
        var input = Input(
            [Cons(PNo, "4001", "7001", 100)],
            [Receipt("7001", new DateOnly(2026, 10, 1), 100, 1m)],
            [Sales(PNo, "100", "A", 0), Sales(PNo, "100", "B", -5), Sales(PNo, "100", "C", 4)]);

        var product = Assert.Single(ShiireUsageCalculator.Calculate(input).Rows, r => r.SeqNo == 0);

        Assert.Equal("C", product.LocationCode);
        Assert.Equal(100m, product.Amount);
    }

    [Fact]
    public void Allocation_keeps_total_within_truncation_error()
    {
        // 7 店舗に不均等な数量で割り振っても、合計は元の金額から切り捨て誤差（1e-6 × 店舗数 × 原料数）以内
        var qtys = new decimal[] { 1, 2, 3, 5, 7, 11, 13 };
        var sales = qtys.Select((q, i) => Sales(PNo, "100", "S" + i, q)).ToList();
        var input = Input(
            [Cons(PNo, "4001", "7001", 1234.567m), Cons(PNo, "4001", "7002", 89.1m)],
            [
                Receipt("7001", new DateOnly(2026, 10, 1), 1000, 3.3333m),
                Receipt("7002", new DateOnly(2026, 10, 1), 1000, 17.7777m),
            ],
            sales);

        var rows = ShiireUsageCalculator.Calculate(input).Rows;

        var expected = 1234.567m * 3.3333m + 89.1m * 17.7777m;
        var actual = rows.Where(r => r.SeqNo == 0).Sum(r => r.Amount);
        Assert.InRange(expected - actual, 0m, 0.000014m);
    }

    [Fact]
    public void Different_productnos_for_same_store_and_item_are_merged_into_one_group()
    {
        const string pno1 = "MATSUYAMA|20261004|2|1|4001";
        const string pno2 = "MATSUYAMA|20261011|2|1|4001";
        var input = Input(
            [Cons(pno1, "4001", "7001", 100, orderId: 1), Cons(pno2, "4001", "7001", 50, orderId: 2)],
            [Receipt("7001", new DateOnly(2026, 10, 1), 1000, 2m)],
            [Sales(pno1, "100", "A", 10), Sales(pno2, "100", "A", 5)]);

        var rows = ShiireUsageCalculator.Calculate(input).Rows;

        var product = Assert.Single(rows, r => r.SeqNo == 0);
        Assert.Equal(300m, product.Amount); // 150 g × 2
        Assert.Equal(15m, product.OrderQty);
        Assert.Equal(150m, Assert.Single(rows, r => r.SeqNo == 1).UsageQty);
    }

    [Fact]
    public void Store_is_split_only_by_sales_lines_of_the_same_productno()
    {
        const string pno1 = "MATSUYAMA|20261004|2|1|4001";
        const string pno2 = "MATSUYAMA|20261011|2|1|4001";
        var input = Input(
            [Cons(pno1, "4001", "7001", 100, orderId: 1), Cons(pno2, "4001", "7001", 100, orderId: 2)],
            [Receipt("7001", new DateOnly(2026, 10, 1), 1000, 1m)],
            [Sales(pno1, "100", "A", 1), Sales(pno2, "100", "B", 1)]);

        var products = ShiireUsageCalculator.Calculate(input).Rows.Where(r => r.SeqNo == 0).ToList();

        Assert.Equal(2, products.Count);
        Assert.Equal(100m, products.Single(p => p.LocationCode == "A").Amount);
        Assert.Equal(100m, products.Single(p => p.LocationCode == "B").Amount);
    }

    // ---------------------------------------------------------------- MPS 由来の中間品オーダーの按分（親の製番へ）

    private const string PNo2 = "MATSUYAMA|20261004|2|1|4002";

    private static ShiireIntermediateConsumptionRow Inter(
        string item, string parentPno, string parentItem, decimal qty, string classification = "PN") =>
        new()
        {
            ItemCode = item,
            ProductNo = parentPno,
            OrderItemCode = parentItem,
            Classification = classification,
            Quantity = qty,
        };

    private static ShiireCalcInput WithIntermediates(
        ShiireCalcInput input, params ShiireIntermediateConsumptionRow[] rows)
    {
        input.IntermediateConsumptions = rows.ToList();
        input.Items["5101"] = new ShiireItemInfo { Name = "中間品X", Unit0Code = "G" };
        input.Items["5102"] = new ShiireItemInfo { Name = "中間品Y", Unit0Code = "G" };
        input.Items["4002"] = new ShiireItemInfo { Name = "製品B", Unit0Code = "G" };
        return input;
    }

    [Fact]
    public void Intermediate_pool_is_allocated_to_parent_productno_and_then_to_stores()
    {
        // 中間品 5101（productno 空の製番品オーダー）が 7001 を 1000 g 消費。親の製番 PNo（製品 4001）が 5101 を消費。
        var input = WithIntermediates(
            Input(
                [Cons("", "5101", "7001", 1000)],
                [Receipt("7001", new DateOnly(2026, 10, 1), 1000, 2m)],
                [Sales(PNo, "100", "A", 30), Sales(PNo, "100", "B", 10)]),
            Inter("5101", PNo, "4001", 400));

        var rows = ShiireUsageCalculator.Calculate(input).Rows;

        var products = rows.Where(r => r.SeqNo == 0).ToList();
        Assert.All(products, p => Assert.Equal("4001", p.ItemCode)); // 親の製番の製品として出る
        Assert.Equal(1500m, products.Single(p => p.LocationCode == "A").Amount); // 2000 × 30/40
        Assert.Equal(500m, products.Single(p => p.LocationCode == "B").Amount);
        Assert.DoesNotContain(rows, r => r.CustomerCode == "" && r.SeqNo == 0); // 店舗なしの行は残らない
    }

    [Fact]
    public void Intermediate_pool_is_split_between_parents_by_consumed_quantity()
    {
        var input = WithIntermediates(
            Input(
                [Cons("", "5101", "7001", 1000)],
                [Receipt("7001", new DateOnly(2026, 10, 1), 1000, 1m)],
                [Sales(PNo, "100", "A", 1), Sales(PNo2, "100", "B", 1)]),
            Inter("5101", PNo, "4001", 300),
            Inter("5101", PNo2, "4002", 100));

        var products = ShiireUsageCalculator.Calculate(input).Rows.Where(r => r.SeqNo == 0).ToList();

        Assert.Equal(750m, products.Single(p => p.ItemCode == "4001").Amount); // 1000 g × 1 円 × 3/4
        Assert.Equal(250m, products.Single(p => p.ItemCode == "4002").Amount);
    }

    [Fact]
    public void Intermediate_pool_is_added_to_the_direct_consumption_of_the_parent()
    {
        var input = WithIntermediates(
            Input(
                [Cons("", "5101", "7001", 1000), Cons(PNo, "4001", "7001", 500), Cons(PNo, "4001", "7002", 100)],
                [
                    Receipt("7001", new DateOnly(2026, 10, 1), 1000, 1m),
                    Receipt("7002", new DateOnly(2026, 10, 1), 1000, 10m),
                ],
                [Sales(PNo, "100", "A", 1)]),
            Inter("5101", PNo, "4001", 50));

        var rows = ShiireUsageCalculator.Calculate(input).Rows;

        var product = Assert.Single(rows, r => r.SeqNo == 0);
        Assert.Equal(1500m + 1000m, product.Amount); // 7001: (500+1000) g × 1、7002: 100 g × 10
        Assert.Equal(1500m, rows.Single(r => r.SeqNo > 0 && r.ItemCode == "7001").UsageQty);
    }

    [Fact]
    public void Intermediate_chain_is_traced_to_the_final_parent()
    {
        // 5101 は中間品 5102（productno 空）に消費され、5102 が製番 PNo の製品に消費される
        var input = WithIntermediates(
            Input(
                [Cons("", "5101", "7001", 1000), Cons("", "5102", "7002", 200)],
                [
                    Receipt("7001", new DateOnly(2026, 10, 1), 1000, 1m),
                    Receipt("7002", new DateOnly(2026, 10, 1), 1000, 5m),
                ],
                [Sales(PNo, "100", "A", 1)]),
            Inter("5101", "", "5102", 80),
            Inter("5102", PNo, "4001", 20));

        var rows = ShiireUsageCalculator.Calculate(input).Rows;

        var product = Assert.Single(rows, r => r.SeqNo == 0);
        Assert.Equal("4001", product.ItemCode);
        Assert.Equal(1000m + 1000m, product.Amount); // 7001 の 1000 g × 1 ＋ 7002 の 200 g × 5
    }

    [Fact]
    public void Intermediate_consumed_by_mrp_item_goes_to_mrp_group()
    {
        var input = WithIntermediates(
            Input(
                [Cons("", "5101", "7001", 100)],
                [Receipt("7001", new DateOnly(2026, 10, 1), 1000, 1m)],
                []),
            Inter("5101", "", "5001", 10, classification: "MRP"));

        var product = Assert.Single(ShiireUsageCalculator.Calculate(input).Rows, r => r.SeqNo == 0);

        Assert.Equal(ShiireUsageCalculator.KindMrp, product.Kind);
        Assert.Equal("5001", product.ItemCode);
        Assert.Equal(100m, product.Amount);
    }

    [Fact]
    public void Intermediate_without_any_consumer_stays_unallocated_and_warns()
    {
        var input = WithIntermediates(
            Input(
                [Cons("", "5101", "7001", 100)],
                [Receipt("7001", new DateOnly(2026, 10, 1), 1000, 1m)],
                []));

        var result = ShiireUsageCalculator.Calculate(input);

        var product = Assert.Single(result.Rows, r => r.SeqNo == 0);
        Assert.Equal(("PN", "", "", "5101"), (product.Kind, product.CustomerCode, product.LocationCode, product.ItemCode));
        Assert.Equal(100m, product.Amount);
        Assert.Contains(result.Warnings, w => w.Contains("5101"));
    }

    [Fact]
    public void Circular_intermediate_consumption_does_not_loop_and_keeps_total()
    {
        var input = WithIntermediates(
            Input(
                [Cons("", "5101", "7001", 100), Cons("", "5102", "7001", 100)],
                [Receipt("7001", new DateOnly(2026, 10, 1), 1000, 1m)],
                []),
            Inter("5101", "", "5102", 1),
            Inter("5102", "", "5101", 1));

        var rows = ShiireUsageCalculator.Calculate(input).Rows;

        Assert.Equal(200m, rows.Where(r => r.SeqNo == 0).Sum(r => r.Amount));
    }

    [Fact]
    public void Allocation_to_parents_keeps_total_amount()
    {
        var input = WithIntermediates(
            Input(
                [Cons("", "5101", "7001", 777), Cons("", "5101", "7002", 333)],
                [
                    Receipt("7001", new DateOnly(2026, 10, 1), 1000, 1.1111m),
                    Receipt("7002", new DateOnly(2026, 10, 1), 1000, 2.2222m),
                ],
                [Sales(PNo, "100", "A", 3), Sales(PNo2, "100", "B", 7)]),
            Inter("5101", PNo, "4001", 3),
            Inter("5101", PNo2, "4002", 11));

        var rows = ShiireUsageCalculator.Calculate(input).Rows;

        var expected = 777m * 1.1111m + 333m * 2.2222m;
        Assert.InRange(expected - rows.Where(r => r.SeqNo == 0).Sum(r => r.Amount), 0m, 0.00001m);
    }
}
