namespace BaggingInstructions.Api.QueryResults;

public sealed class PlanningPreparationWorkIdSqlRow
{
    public long Planningorderid { get; set; }
    public string Delvedt { get; set; } = "";
    public string MajorCode { get; set; } = "";
    public string MiddleCode { get; set; } = "";
}

/// <summary>最終製品の候補となる計画オーダー（productno または期間で取得）。</summary>
public sealed class PlanningPreparationWorkCandidateOrderSqlRow
{
    public string Itemcode { get; set; } = "";
    public string ProductNo { get; set; } = "";
    public DateOnly? ManufacturingDate { get; set; }
    /// <summary>計画オーダーの納期（<c>planningorder.needdate</c>）。上位オーダーを日付でたどるときに使う。</summary>
    public DateOnly? NeedDate { get; set; }
}

/// <summary>親品目から BOM を遡った品目と、親品目からの最長の段数。</summary>
public sealed class PlanningPreparationWorkBomAncestorSqlRow
{
    public string Itemcode { get; set; } = "";
    public string Itemname { get; set; } = "";
    public int Depth { get; set; }
}

/// <summary>BOM を遡った品目・段数と、その品目を親に持つ子品目（BOM の1行＝親子1組）。起点の品目は子品目が NULL。</summary>
public sealed class PlanningPreparationWorkBomEdgeSqlRow
{
    public string Itemcode { get; set; } = "";
    public string Itemname { get; set; } = "";
    public int Depth { get; set; }
    public string? ChildItemcode { get; set; }
}
