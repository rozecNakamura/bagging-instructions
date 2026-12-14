using BaggingInstructions.Api.Entities;

namespace BaggingInstructions.Api.Services;

/// <summary>仕入品使用金額の対象製造オーダーの原料消費（MFG_IN）1 行。</summary>
public sealed class ShiireConsumptionRow
{
    public long OrderId { get; set; }

    /// <summary>製造オーダーの productno（無い場合は空）。</summary>
    public string ProductNo { get; set; } = "";

    /// <summary>製造オーダーの品目コード。</summary>
    public string OrderItemCode { get; set; } = "";

    /// <summary>製造オーダー品目の item.planningclassification（PN / MRP）。</summary>
    public string Classification { get; set; } = "";

    public string MaterialCode { get; set; } = "";
    public string MaterialName { get; set; } = "";

    /// <summary>消費量（基本単位 = unitcode0）。</summary>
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

/// <summary>中間品（自社製造品 = MO 品）の消費 1 行。MPS 由来の中間品オーダー（productno が空の製番品）の原料を、
/// その中間品を消費した親の製造オーダー（製番）へ按分するために使う。</summary>
public sealed class ShiireIntermediateConsumptionRow
{
    public long OrderId { get; set; }

    /// <summary>消費した側（親）の製造オーダーの productno（無い場合は空）。</summary>
    public string ProductNo { get; set; } = "";

    /// <summary>消費した側（親）の製造オーダーの品目コード。</summary>
    public string OrderItemCode { get; set; } = "";

    /// <summary>消費した側（親）の製造オーダー品目の item.planningclassification。</summary>
    public string Classification { get; set; } = "";

    /// <summary>消費された中間品の品目コード。</summary>
    public string ItemCode { get; set; } = "";

    /// <summary>消費量（基本単位）。</summary>
    public decimal Quantity { get; set; }
}

/// <summary>入荷実績（ORDER_RECEIVE）1 行。UnitPrice は基本単位あたりの単価。</summary>
public sealed class ShiireReceiptRow
{
    public string ItemCode { get; set; } = "";
    public DateOnly EffectiveDate { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

/// <summary>受注明細 1 行（店舗への割り振り用）。</summary>
public sealed class ShiireSalesLineRow
{
    public string ProductNo { get; set; } = "";
    public string CustomerCode { get; set; } = "";
    public string LocationCode { get; set; } = "";
    public decimal Quantity { get; set; }
}

/// <summary>品目の表示用情報。</summary>
public sealed class ShiireItemInfo
{
    public string Name { get; set; } = "";
    public string Unit0Code { get; set; } = "";
}

public sealed class ShiireCalcInput
{
    /// <summary>対象年月（月初日。day は無視する）。</summary>
    public DateOnly TargetMonth { get; set; }

    public List<ShiireConsumptionRow> Consumptions { get; set; } = new();

    /// <summary>中間品の消費（親への按分用）。</summary>
    public List<ShiireIntermediateConsumptionRow> IntermediateConsumptions { get; set; } = new();

    public List<ShiireReceiptRow> Receipts { get; set; } = new();
    public List<ShiireSalesLineRow> SalesLines { get; set; } = new();
    public Dictionary<string, ShiireItemInfo> Items { get; set; } = new(StringComparer.Ordinal);

    /// <summary>単位コード → 単位名。</summary>
    public Dictionary<string, string> UnitNames { get; set; } = new(StringComparer.Ordinal);
}

public sealed class ShiireCalcResult
{
    public List<ShiireUsage> Rows { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}

/// <summary>
/// 仕入品使用金額の計算（DB に依存しない純粋なロジック）。設計書: docs/仕入品使用金額_設計書.md
/// <list type="bullet">
/// <item>消費量 × 単価（対象月の入荷の加重平均。無ければ以前の最新の入荷単価。入荷が無ければ 0）で使用金額を求める。</item>
/// <item>製番品（PN）は productno ごとの原料消費を、同じ productno の受注明細の数量比で店舗に割り振る。</item>
/// <item>得意先コード 300 は店舗で分けず 300 にまとめる。製品の品目コードが 7040 で始まるものは按分せずまとめる。</item>
/// <item>MRP 品は店舗に結びつかないため、品目別に月次で集計する。</item>
/// </list>
/// </summary>
public static class ShiireUsageCalculator
{
    public const string KindPn = "PN";
    public const string KindMrp = "MRP";

    /// <summary>店舗で分けずにまとめる得意先コード。</summary>
    public const string PooledCustomerCode = "300";

    /// <summary>按分対象外（まとめて集計）とする製品の品目コード接頭辞。</summary>
    public const string NoAllocationItemPrefix = "7040";

    /// <summary>金額・数量の小数点以下の桁数。金額は第 7 桁以降を切り捨て、使用数・受注数量は第 7 桁で四捨五入する。</summary>
    public const int Digits = 6;

    private const int MaxGroupKey = 9999;

    public static ShiireCalcResult Calculate(ShiireCalcInput input)
    {
        var result = new ShiireCalcResult();
        var month = new DateOnly(input.TargetMonth.Year, input.TargetMonth.Month, 1);
        var targetYm = month.ToString("yyyyMM");

        var prices = new PriceResolver(input.Receipts, month);

        // 製番品の店舗割り振り先: productno → 店舗キー別の受注数量
        var salesByProductNo = input.SalesLines
            .Where(l => !string.IsNullOrEmpty(l.ProductNo) && l.Quantity > 0)
            .GroupBy(l => l.ProductNo, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        // (区分, 得意先, 店舗, 製品品目) → 集計バケット
        var buckets = new Dictionary<BucketKey, Bucket>();
        var noPriceMaterials = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var productGroup in BuildProductGroups(input, result.Warnings))
        {
            var isPn = productGroup.Key.Kind == KindPn;
            var finalItem = productGroup.Key.FinalItemCode;

            var materials = productGroup.Materials.Values.Where(m => m.Quantity != 0).ToList();
            if (materials.Count == 0)
                continue;

            var shares = isPn
                ? ResolveShares(productGroup.Key.ProductNo, finalItem, salesByProductNo)
                : new List<StoreShare> { new("", "", 1m, 0m) };

            foreach (var share in shares)
            {
                var key = new BucketKey(productGroup.Key.Kind, share.CustomerCode, share.LocationCode, finalItem);
                if (!buckets.TryGetValue(key, out var bucket))
                {
                    bucket = new Bucket();
                    buckets[key] = bucket;
                }

                bucket.OrderQty += share.OrderQty;
                foreach (var m in materials)
                {
                    var price = prices.Resolve(m.Row.MaterialCode);
                    if (price <= 0)
                        noPriceMaterials.Add(m.Row.MaterialCode);
                    var amount = Truncate(m.Quantity * price * share.Ratio);
                    var qty = m.Quantity * share.Ratio;
                    if (!bucket.Materials.TryGetValue(m.Row.MaterialCode, out var acc))
                    {
                        acc = new MaterialAcc(m.Row);
                        bucket.Materials[m.Row.MaterialCode] = acc;
                    }

                    acc.Amount += amount;
                    acc.BaseQuantity += qty;
                }
            }
        }

        // 単価が取得できない（入荷が一度も無い）原料は金額が 0 になるため、実行結果に警告として残す
        if (noPriceMaterials.Count > 0)
        {
            var sample = string.Join(", ", noPriceMaterials.Take(10));
            var more = noPriceMaterials.Count > 10 ? " ほか" : "";
            result.Warnings.Add($"入荷単価が無く使用金額が 0 の原料が {noPriceMaterials.Count} 品目あります（{sample}{more}）。");
        }

        // 出力: 区分 → 得意先 → 店舗 → 品目の順にグループキーを 1 から採番する（9999 を超えたら 1 に戻る）
        var groupKey = 0;
        foreach (var entry in buckets
                     .OrderBy(e => e.Key.Kind, StringComparer.Ordinal)
                     .ThenBy(e => e.Key.CustomerCode, StringComparer.Ordinal)
                     .ThenBy(e => e.Key.LocationCode, StringComparer.Ordinal)
                     .ThenBy(e => e.Key.ProductItemCode, StringComparer.Ordinal))
        {
            groupKey = groupKey >= MaxGroupKey ? 1 : groupKey + 1;
            var key = entry.Key;
            var bucket = entry.Value;

            var materialRows = new List<ShiireUsage>();
            var seq = 0;
            foreach (var acc in bucket.Materials.Values.OrderBy(a => a.Row.MaterialCode, StringComparer.Ordinal))
            {
                seq++;
                var (usageQty, unitCode, warn) = ConvertToIssueUnit(acc.Row, acc.BaseQuantity);
                if (warn != null)
                    result.Warnings.Add(warn);
                materialRows.Add(new ShiireUsage
                {
                    TargetYm = targetYm,
                    Kind = key.Kind,
                    CustomerCode = key.CustomerCode,
                    LocationCode = key.LocationCode,
                    GroupKey = groupKey,
                    SeqNo = seq,
                    ItemCode = acc.Row.MaterialCode,
                    ItemName = acc.Row.MaterialName,
                    Amount = Truncate(acc.Amount),
                    UsageQty = Math.Round(usageQty, Digits, MidpointRounding.AwayFromZero),
                    UsageUnitName = UnitName(input.UnitNames, unitCode),
                });
            }

            input.Items.TryGetValue(key.ProductItemCode, out var productInfo);
            result.Rows.Add(new ShiireUsage
            {
                TargetYm = targetYm,
                Kind = key.Kind,
                CustomerCode = key.CustomerCode,
                LocationCode = key.LocationCode,
                GroupKey = groupKey,
                SeqNo = 0,
                ItemCode = key.ProductItemCode,
                ItemName = productInfo?.Name ?? "",
                OrderQty = Math.Round(bucket.OrderQty, Digits, MidpointRounding.AwayFromZero),
                MinUnitName = UnitName(input.UnitNames, productInfo?.Unit0Code ?? ""),
                // 製品行の使用金額は原料行の合計
                Amount = materialRows.Sum(r => r.Amount),
            });
            result.Rows.AddRange(materialRows);
        }

        return result;
    }

    /// <summary>小数点以下 <see cref="Digits"/> 桁で切り捨てる。</summary>
    public static decimal Truncate(decimal value)
    {
        var factor = 1_000_000m;
        return Math.Truncate(value * factor) / factor;
    }

    /// <summary>
    /// 使用数の単位への換算。単位は issueunitcode、未設定なら unitcode0。
    /// unitcode1〜3 と一致するときは「消費量 ÷ 換算値」。どれにも一致しなければ基本単位のまま警告を返す。
    /// </summary>
    public static (decimal Quantity, string UnitCode, string? Warning) ConvertToIssueUnit(
        ShiireConsumptionRow row, decimal baseQuantity)
    {
        var target = string.IsNullOrWhiteSpace(row.IssueUnitCode) ? row.Unit0Code : row.IssueUnitCode;
        if (string.IsNullOrWhiteSpace(target) || string.Equals(target, row.Unit0Code, StringComparison.Ordinal))
            return (baseQuantity, row.Unit0Code, null);

        var candidates = new[]
        {
            (row.Unit1Code, row.Conversion1),
            (row.Unit2Code, row.Conversion2),
            (row.Unit3Code, row.Conversion3),
        };
        foreach (var (code, conv) in candidates)
        {
            if (string.Equals(code, target, StringComparison.Ordinal) && conv is > 0)
                return (baseQuantity / conv.Value, code, null);
        }

        return (baseQuantity, row.Unit0Code,
            $"品目 {row.MaterialCode}: 使用数の単位 '{target}' に換算できないため基本単位のまま出力しました。");
    }

    private static string UnitName(Dictionary<string, string> names, string code) =>
        !string.IsNullOrEmpty(code) && names.TryGetValue(code, out var n) ? n : code;

    /// <summary>
    /// 原料消費を製品単位にまとめる。
    /// 製番品（PN）で productno があるものは productno 単位、MRP 品は製造オーダー品目単位。
    /// 製番品でも productno が空のもの（MPS 由来の中間品オーダー）は、その中間品を消費した親の製造オーダー
    /// （<see cref="ShiireCalcInput.IntermediateConsumptions"/>）へ消費量の比で按分し、親の製番の原料に加える
    /// （親も中間品なら更にその親へたどる）。親が見つからない中間品は、品目単位の「店舗なし」にまとめる。
    /// </summary>
    private static List<ProductGroup> BuildProductGroups(ShiireCalcInput input, List<string> warnings)
    {
        var groups = new Dictionary<ProductGroupKey, Dictionary<string, MaterialTotal>>();
        var pools = new Dictionary<string, Dictionary<string, MaterialTotal>>(StringComparer.Ordinal);

        foreach (var r in input.Consumptions)
        {
            if (IsPn(r.Classification) && string.IsNullOrEmpty(r.ProductNo))
            {
                if (!pools.TryGetValue(r.OrderItemCode, out var pool))
                    pools[r.OrderItemCode] = pool = new Dictionary<string, MaterialTotal>(StringComparer.Ordinal);
                AddMaterial(pool, r, r.Quantity);
                continue;
            }

            var key = IsPn(r.Classification)
                ? new ProductGroupKey(KindPn, r.ProductNo, FinalItemFromProductNo(r.ProductNo, r.OrderItemCode))
                : new ProductGroupKey(KindMrp, "", r.OrderItemCode);
            AddMaterial(GetGroup(groups, key), r, r.Quantity);
        }

        if (pools.Count > 0)
        {
            var consumersByItem = input.IntermediateConsumptions
                .Where(c => c.Quantity > 0)
                .GroupBy(c => c.ItemCode, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            var memo = new Dictionary<string, Dictionary<ProductGroupKey, decimal>>(StringComparer.Ordinal);
            var unlinked = new SortedSet<string>(StringComparer.Ordinal);

            foreach (var (itemCode, poolMaterials) in pools)
            {
                var distribution = ResolveDistribution(itemCode, consumersByItem, memo, new HashSet<string>(StringComparer.Ordinal));
                foreach (var (target, fraction) in distribution)
                {
                    if (target.Kind == KindPn && target.ProductNo == "")
                        unlinked.Add(target.FinalItemCode);
                    var group = GetGroup(groups, target);
                    foreach (var m in poolMaterials.Values)
                        AddMaterial(group, m.Row, m.Quantity * fraction);
                }
            }

            if (unlinked.Count > 0)
            {
                var sample = string.Join(", ", unlinked.Take(10));
                warnings.Add($"親の製番に紐づけられない中間品が {unlinked.Count} 品目あります（{sample}{(unlinked.Count > 10 ? " ほか" : "")}）。品目単位の「店舗なし」にまとめました。");
            }
        }

        return groups.Select(g => new ProductGroup(g.Key, g.Value)).ToList();
    }

    /// <summary>
    /// 中間品 <paramref name="itemCode"/> の原料の行き先（親の製番など）と割合（合計 1）。
    /// 消費した親ごとの消費量の比で決め、親がまた中間品（productno が空の製番品）なら、その親の行き先へたどる。
    /// 消費した親が無い、または循環する場合は、品目単位の「店舗なし」（<c>PN, productno 空</c>）にする。
    /// </summary>
    private static Dictionary<ProductGroupKey, decimal> ResolveDistribution(
        string itemCode,
        Dictionary<string, List<ShiireIntermediateConsumptionRow>> consumersByItem,
        Dictionary<string, Dictionary<ProductGroupKey, decimal>> memo,
        HashSet<string> visiting)
    {
        if (memo.TryGetValue(itemCode, out var cached))
            return cached;

        var self = new ProductGroupKey(KindPn, "", itemCode);
        if (visiting.Contains(itemCode) || !consumersByItem.TryGetValue(itemCode, out var consumers))
            return new Dictionary<ProductGroupKey, decimal> { [self] = 1m };

        visiting.Add(itemCode);
        var total = consumers.Sum(c => c.Quantity);
        var result = new Dictionary<ProductGroupKey, decimal>();
        void Add(ProductGroupKey key, decimal share) => result[key] = result.GetValueOrDefault(key) + share;

        foreach (var c in consumers)
        {
            var share = c.Quantity / total;
            if (!IsPn(c.Classification))
            {
                Add(new ProductGroupKey(KindMrp, "", c.OrderItemCode), share);
            }
            else if (!string.IsNullOrEmpty(c.ProductNo))
            {
                Add(new ProductGroupKey(KindPn, c.ProductNo, FinalItemFromProductNo(c.ProductNo, c.OrderItemCode)), share);
            }
            else
            {
                foreach (var (key, fraction) in ResolveDistribution(c.OrderItemCode, consumersByItem, memo, visiting))
                    Add(key, share * fraction);
            }
        }

        visiting.Remove(itemCode);
        memo[itemCode] = result;
        return result;
    }

    private static bool IsPn(string? classification) =>
        string.Equals(classification, "PN", StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, MaterialTotal> GetGroup(
        Dictionary<ProductGroupKey, Dictionary<string, MaterialTotal>> groups, ProductGroupKey key)
    {
        if (!groups.TryGetValue(key, out var materials))
            groups[key] = materials = new Dictionary<string, MaterialTotal>(StringComparer.Ordinal);
        return materials;
    }

    private static void AddMaterial(Dictionary<string, MaterialTotal> materials, ShiireConsumptionRow row, decimal quantity)
    {
        materials[row.MaterialCode] = materials.TryGetValue(row.MaterialCode, out var existing)
            ? existing with { Quantity = existing.Quantity + quantity }
            : new MaterialTotal(row, quantity);
    }

    /// <summary>productno（拠点|日付|便|?|品目コード）の末尾の品目コード。形式が違うときは製造オーダー品目。</summary>
    public static string FinalItemFromProductNo(string productNo, string fallback)
    {
        var idx = productNo.LastIndexOf('|');
        if (idx < 0 || idx == productNo.Length - 1)
            return fallback;
        return productNo[(idx + 1)..].Trim();
    }

    /// <summary>
    /// productno の受注明細を店舗キー別に集計し、受注数量の比（合計 1）を返す。
    /// 受注明細が無い、または数量合計が 0 のときは、店舗不明の 1 行（按分率 1）を返す。
    /// </summary>
    private static List<StoreShare> ResolveShares(
        string productNo, string finalItem, Dictionary<string, List<ShiireSalesLineRow>> salesByProductNo)
    {
        if (string.IsNullOrEmpty(productNo) || !salesByProductNo.TryGetValue(productNo, out var lines))
            return new List<StoreShare> { new("", "", 1m, 0m) };

        // 製品が 7040 始まりの場合は店舗に割り振らず、まとめて 1 行にする
        if (finalItem.StartsWith(NoAllocationItemPrefix, StringComparison.Ordinal))
            return new List<StoreShare> { new("", "", 1m, lines.Sum(l => l.Quantity)) };

        var grouped = lines
            .GroupBy(l => l.CustomerCode == PooledCustomerCode
                ? (Customer: l.CustomerCode, Location: "")
                : (Customer: l.CustomerCode ?? "", Location: l.LocationCode ?? ""))
            .Select(g => (g.Key.Customer, g.Key.Location, Qty: g.Sum(x => x.Quantity)))
            .OrderBy(g => g.Customer, StringComparer.Ordinal)
            .ThenBy(g => g.Location, StringComparer.Ordinal)
            .ToList();

        var total = grouped.Sum(g => g.Qty);
        if (total <= 0)
            return new List<StoreShare> { new("", "", 1m, 0m) };

        return grouped.Select(g => new StoreShare(g.Customer, g.Location, g.Qty / total, g.Qty)).ToList();
    }

    /// <summary>原料ごとの単価。対象月の入荷の加重平均、無ければ月初より前で最新の入荷日の加重平均、それも無ければ 0。</summary>
    private sealed class PriceResolver
    {
        private readonly Dictionary<string, List<ShiireReceiptRow>> _byItem;
        private readonly DateOnly _monthStart;
        private readonly DateOnly _monthEnd;
        private readonly Dictionary<string, decimal> _cache = new(StringComparer.Ordinal);

        public PriceResolver(IEnumerable<ShiireReceiptRow> receipts, DateOnly monthStart)
        {
            _monthStart = monthStart;
            _monthEnd = monthStart.AddMonths(1).AddDays(-1);
            _byItem = receipts
                .Where(r => r.UnitPrice > 0 && r.Quantity > 0)
                .GroupBy(r => r.ItemCode, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        }

        public decimal Resolve(string itemCode)
        {
            if (_cache.TryGetValue(itemCode, out var cached))
                return cached;

            var price = 0m;
            if (_byItem.TryGetValue(itemCode, out var list))
            {
                var inMonth = list.Where(r => r.EffectiveDate >= _monthStart && r.EffectiveDate <= _monthEnd).ToList();
                if (inMonth.Count > 0)
                {
                    price = Weighted(inMonth);
                }
                else
                {
                    var before = list.Where(r => r.EffectiveDate < _monthStart).ToList();
                    if (before.Count > 0)
                    {
                        var latest = before.Max(r => r.EffectiveDate);
                        price = Weighted(before.Where(r => r.EffectiveDate == latest).ToList());
                    }
                }
            }

            _cache[itemCode] = price;
            return price;
        }

        private static decimal Weighted(List<ShiireReceiptRow> rows)
        {
            var qty = rows.Sum(r => r.Quantity);
            return qty > 0 ? rows.Sum(r => r.Quantity * r.UnitPrice) / qty : 0m;
        }
    }

    private readonly record struct ProductGroupKey(string Kind, string ProductNo, string FinalItemCode);

    private sealed record ProductGroup(ProductGroupKey Key, Dictionary<string, MaterialTotal> Materials);

    private readonly record struct BucketKey(string Kind, string CustomerCode, string LocationCode, string ProductItemCode);

    private sealed record MaterialTotal(ShiireConsumptionRow Row, decimal Quantity);

    private sealed record StoreShare(string CustomerCode, string LocationCode, decimal Ratio, decimal OrderQty);

    private sealed class Bucket
    {
        public decimal OrderQty { get; set; }
        public Dictionary<string, MaterialAcc> Materials { get; } = new(StringComparer.Ordinal);
    }

    private sealed class MaterialAcc
    {
        public MaterialAcc(ShiireConsumptionRow row) => Row = row;
        public ShiireConsumptionRow Row { get; }
        public decimal Amount { get; set; }
        public decimal BaseQuantity { get; set; }
    }
}
