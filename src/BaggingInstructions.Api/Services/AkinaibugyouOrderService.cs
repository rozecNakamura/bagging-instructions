using System.Data;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using BaggingInstructions.Api.Core;

namespace BaggingInstructions.Api.Services;

/// <summary>施設区分（納入場所追加情報 addinfo11 = '1' が自社の施設）。</summary>
public enum AkinaibugyouFacilityType
{
    Own,
    Other,
}

/// <summary>出力状態（受注明細付帯の出力済フラグ列が空か）。</summary>
public enum AkinaibugyouExportStatus
{
    Unexported,
    Exported,
    All,
}

public sealed record AkinaibugyouOrderFilter(
    DateOnly DateFrom,
    DateOnly DateTo,
    AkinaibugyouFacilityType FacilityType,
    AkinaibugyouExportStatus ExportStatus,
    string? Customer,
    string? Store);

/// <summary>商奉行（受注）出力の1明細分。</summary>
public sealed record AkinaibugyouOrderRow
{
    public long SalesOrderLineId { get; init; }
    public long SalesOrderId { get; init; }
    public int LineNo { get; init; }
    /// <summary>CraftLine の得意先コード（伝票の区切り判定用）。</summary>
    public string CustomerCode { get; init; } = "";
    /// <summary>CraftLine の納入場所コード（伝票の区切り判定用）。</summary>
    public string LocationCode { get; init; } = "";
    /// <summary>SSSS005 得意先コード（納入場所追加情報 addinfo09）。</summary>
    public string BugyoCustomerCode { get; init; } = "";
    /// <summary>SSSS006 得意先名1（得意先マスタ）。</summary>
    public string CustomerName { get; init; } = "";
    /// <summary>SSSS020 直送先コード（納入場所追加情報 addinfo10）。</summary>
    public string DirectDeliveryCode { get; init; } = "";
    /// <summary>SSSS021 直送先名1（納入場所名）。</summary>
    public string LocationName { get; init; } = "";
    public string ItemCode { get; init; } = "";
    /// <summary>SSSS204 商品コード（品目追加情報 addinfo02）。</summary>
    public string BugyoItemCode { get; init; } = "";
    /// <summary>SSSS206 商品名（品目追加情報 addinfo03）。</summary>
    public string BugyoItemName { get; init; } = "";
    /// <summary>SSSS216 数量。</summary>
    public decimal Quantity { get; init; }
    /// <summary>SSSS002 売上日付（納品日）。</summary>
    public DateOnly? DeliveryDate { get; init; }
    /// <summary>SSSS018 摘要（得意先注文番号）。</summary>
    public string CustomerOrderNo { get; init; } = "";
    /// <summary>SSSS031 摘要2（備考2）。</summary>
    public string Remarks2 { get; init; } = "";
    /// <summary>SSSS032 摘要3（備考3）。</summary>
    public string Remarks3 { get; init; } = "";
    /// <summary>出力済フラグ（出力日時）。空なら未出力。</summary>
    public string ExportedAt { get; init; } = "";
}

/// <summary>
/// 商奉行出力2：受注明細を商奉行の売上伝票受入形式 CSV（Shift-JIS・カンマ区切り）で出力する。
/// 仕様: 商奉行出力情報まとめ.xlsx。
/// 出力した明細は受注明細付帯（salesorderlineaddinfo）の出力済フラグ列に出力日時を書き込む。
/// 列は設定 <c>AkinaibugyouOrder:ExportedFlagColumn</c>（既定 addinfo09）。
/// addinfo08 は検収記録簿・個人配送指示書で食数として使っているため使わない。
/// </summary>
public class AkinaibugyouOrderService
{
    public const string DefaultExportedFlagColumn = "addinfo09";
    public const string ExportedFlagName = "商奉行出力日時";
    /// <summary>納入場所追加情報 addinfo11 がこの値なら自社の施設。</summary>
    public const string OwnFacilityFlag = "1";

    /// <summary>CSV 見出し（商奉行のカラム番号）。</summary>
    public static readonly string[] CsvHeader =
    {
        "OBCD001", "SSSS005", "SSSS006", "SSSS020", "SSSS021", "SSSS204", "SSSS206",
        "SSSS216", "SSSS002", "SSSS018", "SSSS031", "SSSS032", "SSSS201", "SSSS001",
    };

    private static readonly Regex AddinfoColumnPattern = new("^addinfo(0[1-9]|1[0-2])$", RegexOptions.Compiled);

    private readonly AppDbContext _db;
    private readonly string _flagColumn;

    public AkinaibugyouOrderService(AppDbContext db, IConfiguration configuration)
    {
        _db = db;
        var col = (configuration["AkinaibugyouOrder:ExportedFlagColumn"] ?? DefaultExportedFlagColumn)
            .Trim().ToLowerInvariant();
        // 列名は SQL に埋め込むため、salesorderlineaddinfo の addinfo01〜12 以外は受け付けない
        if (!AddinfoColumnPattern.IsMatch(col))
            throw new InvalidOperationException(
                $"AkinaibugyouOrder:ExportedFlagColumn は addinfo01〜addinfo12 を指定してください（現在: {col}）。");
        _flagColumn = col;
    }

    /// <summary>条件に合う受注明細を返す。</summary>
    public async Task<List<AkinaibugyouOrderRow>> SearchAsync(AkinaibugyouOrderFilter filter, CancellationToken ct = default)
    {
        var conn = (NpgsqlConnection)_db.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync(ct);
        try
        {
            return await QueryRowsAsync(conn, null, filter, null, ct);
        }
        finally
        {
            if (shouldClose) await conn.CloseAsync();
        }
    }

    /// <summary>
    /// 条件に合う受注明細（<paramref name="lineIds"/> 指定時はそのうち指定分）を CSV にし、出力済フラグを更新する。
    /// 対象が無ければ null。
    /// </summary>
    public async Task<(byte[] Bytes, int Count)?> ExportAsync(
        AkinaibugyouOrderFilter filter,
        IReadOnlyCollection<long>? lineIds,
        DateTime now,
        CancellationToken ct = default)
    {
        var conn = (NpgsqlConnection)_db.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync(ct);
        try
        {
            await using var tx = await conn.BeginTransactionAsync(ct);
            var rows = await QueryRowsAsync(conn, tx, filter, lineIds, ct);
            if (rows.Count == 0) return null;

            var bytes = BuildCsvBytes(rows);
            await MarkExportedAsync(conn, tx, rows.Select(r => r.SalesOrderLineId).ToArray(), now, ct);
            await tx.CommitAsync(ct);
            return (bytes, rows.Count);
        }
        finally
        {
            if (shouldClose) await conn.CloseAsync();
        }
    }

    /// <summary>
    /// 商奉行受入用 CSV を作る。1行目はカラム番号の見出し。
    /// 得意先・納入場所・納品日・得意先注文番号が同じ明細を1伝票とし、伝票の先頭明細のみ区切に「*」を入れる。
    /// 行は <paramref name="rows"/> の順に出力する（伝票単位で並んでいる前提）。
    /// </summary>
    public static byte[] BuildCsvBytes(IReadOnlyList<AkinaibugyouOrderRow> rows)
    {
        var sb = new StringBuilder();
        AppendLine(sb, CsvHeader);

        (string, string, DateOnly?, string)? prevKey = null;
        foreach (var r in rows)
        {
            var key = (r.CustomerCode, r.LocationCode, r.DeliveryDate, r.CustomerOrderNo);
            var isFirst = prevKey == null || prevKey.Value != key;
            prevKey = key;

            AppendLine(sb, new[]
            {
                isFirst ? "*" : "",                                   // OBCD001 区切
                r.BugyoCustomerCode,                                  // SSSS005 得意先コード
                r.CustomerName,                                       // SSSS006 得意先名1
                r.DirectDeliveryCode,                                 // SSSS020 直送先コード
                r.LocationName,                                       // SSSS021 直送先名1
                r.BugyoItemCode,                                      // SSSS204 商品コード
                r.BugyoItemName,                                      // SSSS206 商品名
                FormatQuantity(r.Quantity),                           // SSSS216 数量
                r.DeliveryDate?.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture) ?? "", // SSSS002 売上日付
                r.CustomerOrderNo,                                    // SSSS018 摘要
                r.Remarks2,                                           // SSSS031 摘要2
                r.Remarks3,                                           // SSSS032 摘要3
                "0",                                                  // SSSS201 売上区分コード
                "0",                                                  // SSSS001 伝票区分コード
            });
        }

        return Encoding.GetEncoding("shift_jis").GetBytes(sb.ToString());
    }

    /// <summary>数量を末尾ゼロなしの文字列にする（10.000 → 10、1.50 → 1.5）。</summary>
    public static string FormatQuantity(decimal q) =>
        q.ToString("0.##########", CultureInfo.InvariantCulture);

    private static void AppendLine(StringBuilder sb, IReadOnlyList<string> fields)
    {
        for (var i = 0; i < fields.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(EscapeCsv(fields[i]));
        }
        sb.Append("\r\n");
    }

    /// <summary>カンマ・ダブルクォート・改行を含む値のみダブルクォートで囲む。</summary>
    public static string EscapeCsv(string? value)
    {
        var s = value ?? "";
        if (s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0) return s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }

    private async Task<List<AkinaibugyouOrderRow>> QueryRowsAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        AkinaibugyouOrderFilter filter,
        IReadOnlyCollection<long>? lineIds,
        CancellationToken ct)
    {
        var f = _flagColumn;
        // customerdeliverylocation / itemadditionalinformation は DB 上一意制約が無いため LATERAL で1件に絞る
        var sql = $"""
            SELECT
              sol.salesorderlineid,
              so.salesorderid,
              COALESCE(sol.lineno, 0),
              TRIM(COALESCE(so.customercode, '')),
              TRIM(COALESCE(so.customerdeliverylocationcode, '')),
              TRIM(COALESCE(cla.addinfo09, '')),
              TRIM(COALESCE(c.customername, '')),
              TRIM(COALESCE(cla.addinfo10, '')),
              TRIM(COALESCE(cdl.locationname, '')),
              TRIM(COALESCE(sol.itemcode, '')),
              TRIM(COALESCE(ia.addinfo02, '')),
              TRIM(COALESCE(ia.addinfo03, '')),
              COALESCE(sol.quantity, 0),
              sol.planneddeliverydate,
              TRIM(COALESCE(so.customerorderno, '')),
              TRIM(COALESCE(so.remarks2, '')),
              TRIM(COALESCE(so.remarks3, '')),
              TRIM(COALESCE(a.{f}, ''))
            FROM salesorderline sol
            INNER JOIN salesorder so ON so.salesorderid = sol.salesorderid
            LEFT JOIN customer c ON c.customercode = so.customercode
            LEFT JOIN LATERAL (
              SELECT x.locationname
              FROM customerdeliverylocation x
              WHERE x.customercode = so.customercode
                AND x.locationcode = so.customerdeliverylocationcode
              ORDER BY x.deliverylocationid
              LIMIT 1
            ) cdl ON TRUE
            LEFT JOIN customerdeliverylocationaddinfo cla
              ON cla.customercode = so.customercode
             AND cla.deliverylocationcode = so.customerdeliverylocationcode
            LEFT JOIN LATERAL (
              SELECT y.addinfo02, y.addinfo03
              FROM itemadditionalinformation y
              WHERE y.itemcode = sol.itemcode
              ORDER BY y.itemadditionalinformationid
              LIMIT 1
            ) ia ON TRUE
            LEFT JOIN salesorderlineaddinfo a ON a.salesorderlineid = sol.salesorderlineid
            WHERE sol.planneddeliverydate >= @dateFrom
              AND sol.planneddeliverydate <= @dateTo
              AND COALESCE(so.status, '') <> 'cancelled'
              AND so.cancelledat IS NULL
              AND COALESCE(sol.status, '') <> 'cancelled'
              AND ((TRIM(COALESCE(cla.addinfo11, '')) = @ownFlag) = @own)
              AND (@exportStatus = 'all'
                   OR (@exportStatus = 'unexported' AND TRIM(COALESCE(a.{f}, '')) = '')
                   OR (@exportStatus = 'exported' AND TRIM(COALESCE(a.{f}, '')) <> ''))
              AND (@customer = '' OR TRIM(COALESCE(so.customercode, '')) = @customer)
              AND (@store = '' OR TRIM(COALESCE(so.customerdeliverylocationcode, '')) = @store)
              AND (NOT @filterIds OR sol.salesorderlineid = ANY(@lineIds))
            ORDER BY
              TRIM(COALESCE(so.customercode, '')),
              TRIM(COALESCE(so.customerdeliverylocationcode, '')),
              sol.planneddeliverydate,
              TRIM(COALESCE(so.customerorderno, '')),
              so.salesorderid,
              sol.lineno,
              sol.salesorderlineid
            """;

        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("dateFrom", filter.DateFrom);
        cmd.Parameters.AddWithValue("dateTo", filter.DateTo);
        cmd.Parameters.AddWithValue("ownFlag", OwnFacilityFlag);
        cmd.Parameters.AddWithValue("own", filter.FacilityType == AkinaibugyouFacilityType.Own);
        cmd.Parameters.AddWithValue("exportStatus", filter.ExportStatus switch
        {
            AkinaibugyouExportStatus.Exported => "exported",
            AkinaibugyouExportStatus.All => "all",
            _ => "unexported",
        });
        cmd.Parameters.AddWithValue("customer", (filter.Customer ?? "").Trim());
        cmd.Parameters.AddWithValue("store", (filter.Store ?? "").Trim());
        cmd.Parameters.AddWithValue("filterIds", lineIds != null);
        cmd.Parameters.AddWithValue("lineIds", (lineIds ?? Array.Empty<long>()).ToArray());

        var list = new List<AkinaibugyouOrderRow>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new AkinaibugyouOrderRow
            {
                SalesOrderLineId = reader.GetInt64(0),
                SalesOrderId = reader.GetInt64(1),
                LineNo = reader.GetInt32(2),
                CustomerCode = reader.GetString(3),
                LocationCode = reader.GetString(4),
                BugyoCustomerCode = reader.GetString(5),
                CustomerName = reader.GetString(6),
                DirectDeliveryCode = reader.GetString(7),
                LocationName = reader.GetString(8),
                ItemCode = reader.GetString(9),
                BugyoItemCode = reader.GetString(10),
                BugyoItemName = reader.GetString(11),
                Quantity = reader.GetDecimal(12),
                DeliveryDate = reader.IsDBNull(13) ? null : reader.GetFieldValue<DateOnly>(13),
                CustomerOrderNo = reader.GetString(14),
                Remarks2 = reader.GetString(15),
                Remarks3 = reader.GetString(16),
                ExportedAt = reader.GetString(17),
            });
        }
        return list;
    }

    /// <summary>出力済フラグ列に出力日時を書く。付帯行が無い明細は行を作る。</summary>
    private async Task MarkExportedAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        long[] lineIds,
        DateTime now,
        CancellationToken ct)
    {
        var f = _flagColumn;
        var stamp = now.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);

        await using (var upd = new NpgsqlCommand(
            $"""
            UPDATE salesorderlineaddinfo
               SET {f} = @stamp, {f}name = @name
             WHERE salesorderlineid = ANY(@ids)
            """, conn, tx))
        {
            upd.Parameters.AddWithValue("stamp", stamp);
            upd.Parameters.AddWithValue("name", ExportedFlagName);
            upd.Parameters.AddWithValue("ids", lineIds);
            await upd.ExecuteNonQueryAsync(ct);
        }

        await using (var ins = new NpgsqlCommand(
            $"""
            INSERT INTO salesorderlineaddinfo (salesorderlineid, {f}, {f}name)
            SELECT t.id, @stamp, @name
              FROM unnest(@ids) AS t(id)
             WHERE NOT EXISTS (
               SELECT 1 FROM salesorderlineaddinfo x WHERE x.salesorderlineid = t.id)
            """, conn, tx))
        {
            ins.Parameters.AddWithValue("stamp", stamp);
            ins.Parameters.AddWithValue("name", ExportedFlagName);
            ins.Parameters.AddWithValue("ids", lineIds);
            await ins.ExecuteNonQueryAsync(ct);
        }
    }
}
