using System.ComponentModel.DataAnnotations.Schema;

namespace BaggingInstructions.Api.Entities;

/// <summary>仕入品使用金額情報（craftlineaxother.shiireusage）。製品行は SeqNo=0、原料行は SeqNo=1 以降。</summary>
[Table("shiireusage")]
public class ShiireUsage
{
    [Column("shiireusageid")]
    public long ShiireUsageId { get; set; }

    /// <summary>対象年月 YYYYMM。</summary>
    [Column("targetym")]
    public string TargetYm { get; set; } = "";

    /// <summary>PN=製番品 / MRP=MRP品。</summary>
    [Column("kind")]
    public string Kind { get; set; } = "";

    [Column("customercode")]
    public string CustomerCode { get; set; } = "";

    [Column("locationcode")]
    public string LocationCode { get; set; } = "";

    [Column("groupkey")]
    public int GroupKey { get; set; }

    [Column("seqno")]
    public int SeqNo { get; set; }

    [Column("itemcode")]
    public string ItemCode { get; set; } = "";

    [Column("itemname")]
    public string ItemName { get; set; } = "";

    /// <summary>受注数量合計（受注明細の数量。基本単位）。製品行のみ。</summary>
    [Column("orderqty")]
    public decimal OrderQty { get; set; }

    [Column("minunitname")]
    public string MinUnitName { get; set; } = "";

    [Column("amount")]
    public decimal Amount { get; set; }

    [Column("usageqty")]
    public decimal UsageQty { get; set; }

    [Column("usageunitname")]
    public string UsageUnitName { get; set; } = "";

    [Column("createdat")]
    public DateTime CreatedAt { get; set; }
}

/// <summary>仕入品使用金額の計算実行履歴（craftlineaxother.shiireusagerun）。</summary>
[Table("shiireusagerun")]
public class ShiireUsageRun
{
    [Column("shiireusagerunid")]
    public long ShiireUsageRunId { get; set; }

    [Column("targetym")]
    public string TargetYm { get; set; } = "";

    [Column("startedat")]
    public DateTime StartedAt { get; set; }

    [Column("finishedat")]
    public DateTime? FinishedAt { get; set; }

    /// <summary>DONE / ERROR（実行の終了結果。同時実行はアドバイザリロックで直列化するため RUNNING は使わない）。</summary>
    [Column("status")]
    public string Status { get; set; } = "";

    [Column("inputcount")]
    public int InputCount { get; set; }

    [Column("outputcount")]
    public int OutputCount { get; set; }

    [Column("message")]
    public string? Message { get; set; }
}
