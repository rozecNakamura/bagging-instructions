using System.Text.Json.Serialization;

namespace BaggingInstructions.Api.DTOs;

public sealed class ShiireUsageRunRequestDto
{
    /// <summary>対象年月。YYYYMM または YYYY-MM。</summary>
    [JsonPropertyName("targetYm")]
    public string TargetYm { get; set; } = "";
}

public sealed class ShiireUsageRunResultDto
{
    [JsonPropertyName("targetYm")]
    public string TargetYm { get; set; } = "";

    [JsonPropertyName("status")]
    public string Status { get; set; } = "";

    [JsonPropertyName("inputCount")]
    public int InputCount { get; set; }

    [JsonPropertyName("outputCount")]
    public int OutputCount { get; set; }

    [JsonPropertyName("startedAt")]
    public DateTime StartedAt { get; set; }

    [JsonPropertyName("finishedAt")]
    public DateTime? FinishedAt { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }

    [JsonPropertyName("warnings")]
    public List<string> Warnings { get; set; } = new();
}

/// <summary>照会ヘッダ（店舗別の材料費）。</summary>
public sealed class ShiireUsageHeaderRowDto
{
    [JsonPropertyName("customerCode")]
    public string CustomerCode { get; set; } = "";

    [JsonPropertyName("customerName")]
    public string CustomerName { get; set; } = "";

    [JsonPropertyName("locationCode")]
    public string LocationCode { get; set; } = "";

    [JsonPropertyName("locationName")]
    public string LocationName { get; set; } = "";

    /// <summary>店舗別の仕入金額の合計。</summary>
    [JsonPropertyName("materialCost")]
    public decimal MaterialCost { get; set; }
}

public sealed class ShiireUsageHeaderResponseDto
{
    [JsonPropertyName("targetYm")]
    public string TargetYm { get; set; } = "";

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "";

    [JsonPropertyName("rows")]
    public List<ShiireUsageHeaderRowDto> Rows { get; set; } = new();

    [JsonPropertyName("totalCost")]
    public decimal TotalCost { get; set; }

    /// <summary>最後に計算した日時（未計算なら null）。</summary>
    [JsonPropertyName("lastCalculatedAt")]
    public DateTime? LastCalculatedAt { get; set; }
}

/// <summary>照会明細 1 行。連番 0 が製品、1 以降が原料。</summary>
public sealed class ShiireUsageDetailRowDto
{
    [JsonPropertyName("groupKey")]
    public int GroupKey { get; set; }

    [JsonPropertyName("seqNo")]
    public int SeqNo { get; set; }

    [JsonPropertyName("itemCode")]
    public string ItemCode { get; set; } = "";

    [JsonPropertyName("itemName")]
    public string ItemName { get; set; } = "";

    /// <summary>受注数量合計（製品行のみ）。</summary>
    [JsonPropertyName("orderQty")]
    public decimal? OrderQty { get; set; }

    [JsonPropertyName("minUnitName")]
    public string MinUnitName { get; set; } = "";

    [JsonPropertyName("amount")]
    public decimal Amount { get; set; }

    /// <summary>使用数（手配単位）。原料行のみ。</summary>
    [JsonPropertyName("usageQty")]
    public decimal? UsageQty { get; set; }

    [JsonPropertyName("usageUnitName")]
    public string UsageUnitName { get; set; } = "";
}

public sealed class ShiireUsageDetailResponseDto
{
    [JsonPropertyName("targetYm")]
    public string TargetYm { get; set; } = "";

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "";

    [JsonPropertyName("customerCode")]
    public string CustomerCode { get; set; } = "";

    [JsonPropertyName("customerName")]
    public string CustomerName { get; set; } = "";

    [JsonPropertyName("locationCode")]
    public string LocationCode { get; set; } = "";

    [JsonPropertyName("locationName")]
    public string LocationName { get; set; } = "";

    [JsonPropertyName("rows")]
    public List<ShiireUsageDetailRowDto> Rows { get; set; } = new();
}

/// <summary>月次集計 1 行（区分別・原料別）。</summary>
public sealed class ShiireUsageSummaryRowDto
{
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "";

    [JsonPropertyName("itemCode")]
    public string ItemCode { get; set; } = "";

    [JsonPropertyName("itemName")]
    public string ItemName { get; set; } = "";

    [JsonPropertyName("usageQty")]
    public decimal UsageQty { get; set; }

    [JsonPropertyName("usageUnitName")]
    public string UsageUnitName { get; set; } = "";

    [JsonPropertyName("amount")]
    public decimal Amount { get; set; }
}

public sealed class ShiireUsageSummaryResponseDto
{
    [JsonPropertyName("targetYm")]
    public string TargetYm { get; set; } = "";

    [JsonPropertyName("rows")]
    public List<ShiireUsageSummaryRowDto> Rows { get; set; } = new();

    /// <summary>区分（PN / MRP）別の使用金額合計。</summary>
    [JsonPropertyName("totalsByKind")]
    public Dictionary<string, decimal> TotalsByKind { get; set; } = new();
}
