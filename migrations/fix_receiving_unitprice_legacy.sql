-- =====================================================================================
-- 入荷（ORDER_RECEIVE）の単価が「購入単位のまま」保存された旧データの修正（craftlineax DB 用）
-- =====================================================================================
-- 背景
--   入荷登録の単価は、2026-10-06 より前（登録日時 createdat が 2026-10-05 まで）は
--   購入単位の単価のまま transactions.unitprice に保存されていた。
--   現在のコードは「購入単位の単価 ÷ 換算値」へ換算し、基本単位（unitcode0）あたりで保存する
--   （ReceivingLogicHelper.ToBaseUnitPrice）。古い入荷は換算前の値のため、単価が換算値倍（例: 1,000〜10,000 倍）になっている。
--   同じ入荷から作られた仕入明細（purchaseline）は、単価が「購入単位の単価 × 換算値」、金額も換算値倍に膨らんでおり、
--   仕入ヘッダ（purchase）の合計も同様に膨らんでいる（2026-11-16 時点で合計約 2.3 兆円）。
--   仕入品使用金額（docs/仕入品使用金額_設計書.md）は transactions.unitprice を使うため、運用前にこの修正が必要。
--
-- 修正の内容
--   1. transactions.unitprice : 対象の入荷の単価を「単価 ÷ 換算値」（小数第 6 位で四捨五入）に直す。
--   2. purchaseline           : 対象の入荷に紐づく明細のうち、「単価 = 入荷の旧単価 × 換算値」の形のものを直す。
--                               unitprice = 入荷の旧単価（購入単位の単価）、amount・taxamount・amountincludingtax = 現在の値 ÷ 換算値。
--   3. purchase               : 直した明細の差分だけ、ヘッダの合計（totalamount・totaltax・totalamountincludingtax）を減らす。
--
-- 対象の条件（transactions）
--   trxtype = 'ORDER_RECEIVE'、createdat < 2026-10-06、unitprice > 0、
--   換算値 > 1（購入単位が item.unitcode1〜3 のどれかと一致し、対応する換算値が 1 より大きい）、
--   かつ、すでに基本単位の単価に見えるもの（品目単価マスタの単価 ÷ 換算値に近いもの）は除く。
--   境界は実データで確認済み（購入単位の単価の最後の登録は 2026-10-05 10:04、基本単位の単価の最初の登録は 2026-10-07 14:49。
--   この間に入荷の登録はないため、境界を 10-06 のどこに置いても結果は同じ）。
--
-- 使い方
--   1. 本番に適用する前に、必ずデータベースのバックアップを取る。
--   2. このファイルは末尾が ROLLBACK になっている。まず psql で実行し、「検証」の出力を確認する。
--        psql -h <host> -U <user> -d craftlineax -v ON_ERROR_STOP=1 -f migrations/fix_receiving_unitprice_legacy.sql
--   3. 結果に問題がなければ、末尾の ROLLBACK を COMMIT に変えて再実行する。
--   4. 再実行しても二重に修正されない（修正済みの行は fix_unitprice_backup_tx に残るため、対象から外れる）。
--   5. 元に戻す場合は、末尾の「元に戻す（ロールバック用）」の SQL を実行する。
--
-- 修正の対象外（別途確認が必要）
--   - 登録日が 2026-10-06 以降の入荷（すでに基本単位の単価）。
--   - 換算値が 1 の品目（購入単位と基本単位が同じ。換算が要らない）。
--   - 取消（REVERSAL）の行（対象は下書き中の 19 件のみで、仕入品使用金額には使わない）。
--   - stocklots.unitprice（ロット別の在庫単価）と在庫の評価額。古い入荷の単価から作られていれば同様に膨らんでいる可能性がある。
--     移動平均で他の入荷と混ざっているため、この SQL では直さない。
--   - 登録日が 2026-10-06 より前でも、換算値が 1 の品目の仕入明細に極端に大きい金額（例: 1 行 150 億円）が 1 件ある。
--     本件とは別の入力誤りの可能性があるため、この SQL では直さない（下の「別件の確認用」の SELECT で確認できる）。
-- =====================================================================================

BEGIN;

-- 修正前の値を残すバックアップ（存在すれば再利用。追記のみで、既存の行は変更しない）
CREATE TABLE IF NOT EXISTS fix_unitprice_backup_tx (
    transactionid bigint PRIMARY KEY,
    old_unitprice numeric NOT NULL,
    conversion    numeric NOT NULL,
    fixed_at      timestamp NOT NULL DEFAULT now()
);
CREATE TABLE IF NOT EXISTS fix_unitprice_backup_pl (
    purchaselineid         bigint PRIMARY KEY,
    old_unitprice          numeric,
    old_amount             numeric,
    old_taxamount          numeric,
    old_amountincludingtax numeric,
    conversion             numeric NOT NULL,
    fixed_at               timestamp NOT NULL DEFAULT now()
);
CREATE TABLE IF NOT EXISTS fix_unitprice_backup_purchase (
    purchaseid                 bigint PRIMARY KEY,
    old_totalamount            numeric,
    old_totaltax               numeric,
    old_totalamountincludingtax numeric,
    fixed_at                   timestamp NOT NULL DEFAULT now()
);

-- ---------------------------------------------------------------------------
-- 対象の入荷（換算値は ReceivingLogicHelper.ToBaseUnitPrice と同じ決め方）
-- ---------------------------------------------------------------------------
CREATE TEMP TABLE fix_target ON COMMIT DROP AS
SELECT r.transactionid,
       r.unitprice AS old_unitprice,
       cv.v        AS conversion,
       round(r.unitprice / cv.v, 6) AS new_unitprice
FROM transactions r
JOIN item i ON i.itemcode = r.itemcode
CROSS JOIN LATERAL (
    SELECT CASE
             WHEN COALESCE(i.purchaseorderunitcode, '') <> '' AND i.purchaseorderunitcode = i.unitcode1 AND i.conversionvalue1 IS NOT NULL THEN i.conversionvalue1
             WHEN COALESCE(i.purchaseorderunitcode, '') <> '' AND i.purchaseorderunitcode = i.unitcode2 AND i.conversionvalue2 IS NOT NULL THEN i.conversionvalue2
             WHEN COALESCE(i.purchaseorderunitcode, '') <> '' AND i.purchaseorderunitcode = i.unitcode3 AND i.conversionvalue3 IS NOT NULL THEN i.conversionvalue3
             ELSE 1
           END AS v
) cv
LEFT JOIN itemcost c
       ON c.itemcode = r.itemcode
      AND r.effectivedate BETWEEN c.startdate AND c.enddate
WHERE r.trxtype = 'ORDER_RECEIVE'
  AND r.createdat < TIMESTAMP '2026-10-06 00:00:00'
  AND r.unitprice > 0
  AND cv.v > 1
  -- すでに基本単位の単価に見えるもの（品目単価マスタ ÷ 換算値に近い）は除く
  AND NOT (COALESCE(c.unitprice0, 0) > 0 AND abs(r.unitprice / c.unitprice0 * cv.v - 1) < 0.01)
  -- 修正済みの行は対象外（再実行しても二重に直さない）
  AND NOT EXISTS (SELECT 1 FROM fix_unitprice_backup_tx b WHERE b.transactionid = r.transactionid);

-- 対象の仕入明細（単価が「入荷の旧単価 × 換算値」の形のものだけ）
CREATE TEMP TABLE fix_target_pl ON COMMIT DROP AS
SELECT pl.purchaselineid,
       pl.purchaseid,
       t.conversion,
       t.old_unitprice,
       pl.unitprice AS old_unitprice_pl,
       pl.amount AS old_amount,
       pl.taxamount AS old_taxamount,
       pl.amountincludingtax AS old_amountincludingtax,
       round(pl.amount / t.conversion, 6) AS new_amount,
       round(pl.taxamount / t.conversion, 6) AS new_taxamount,
       round(pl.amountincludingtax / t.conversion, 6) AS new_amountincludingtax
FROM purchaseline pl
JOIN fix_target t ON t.transactionid = pl.transactionid
WHERE pl.unitprice IS NOT NULL
  AND abs(pl.unitprice - t.old_unitprice * t.conversion) <= GREATEST(0.0001 * pl.unitprice, 0.000001)
  AND NOT EXISTS (SELECT 1 FROM fix_unitprice_backup_pl b WHERE b.purchaselineid = pl.purchaselineid);

-- ---------------------------------------------------------------------------
-- 修正前の確認（件数と金額）
-- ---------------------------------------------------------------------------
\echo '=== 修正前: 対象の件数と金額 ==='
SELECT (SELECT count(*) FROM fix_target)    AS 入荷の対象件数,
       (SELECT count(*) FROM fix_target_pl) AS 仕入明細の対象件数,
       (SELECT count(DISTINCT purchaseid) FROM fix_target_pl) AS 仕入ヘッダの対象件数,
       (SELECT round(sum(old_amount)) FROM fix_target_pl)     AS 明細金額_修正前,
       (SELECT round(sum(new_amount)) FROM fix_target_pl)     AS 明細金額_修正後;

\echo '=== 対象の入荷のうち仕入明細が見つからない／形が違うもの（修正しない。件数のみ） ==='
SELECT count(*) AS 明細なしまたは形が違う入荷
FROM fix_target t
WHERE NOT EXISTS (SELECT 1 FROM fix_target_pl p JOIN purchaseline pl ON pl.purchaselineid = p.purchaselineid WHERE pl.transactionid = t.transactionid);

-- ---------------------------------------------------------------------------
-- バックアップ → 修正
-- ---------------------------------------------------------------------------
INSERT INTO fix_unitprice_backup_tx (transactionid, old_unitprice, conversion)
SELECT transactionid, old_unitprice, conversion FROM fix_target;

INSERT INTO fix_unitprice_backup_pl
    (purchaselineid, old_unitprice, old_amount, old_taxamount, old_amountincludingtax, conversion)
SELECT purchaselineid, old_unitprice_pl, old_amount, old_taxamount, old_amountincludingtax, conversion FROM fix_target_pl;

INSERT INTO fix_unitprice_backup_purchase (purchaseid, old_totalamount, old_totaltax, old_totalamountincludingtax)
SELECT p.purchaseid, p.totalamount, p.totaltax, p.totalamountincludingtax
FROM purchase p
WHERE p.purchaseid IN (SELECT purchaseid FROM fix_target_pl)
ON CONFLICT (purchaseid) DO NOTHING;

-- 1. 入荷の単価
UPDATE transactions r
SET unitprice = t.new_unitprice
FROM fix_target t
WHERE r.transactionid = t.transactionid;

-- 2. 仕入明細
UPDATE purchaseline pl
SET unitprice          = p.old_unitprice,
    amount             = p.new_amount,
    taxamount          = p.new_taxamount,
    amountincludingtax = p.new_amountincludingtax
FROM fix_target_pl p
WHERE pl.purchaselineid = p.purchaselineid;

-- 3. 仕入ヘッダ: 直した明細の差分だけ減らす（ヘッダ側の端数処理などの差は保つ）
UPDATE purchase h
SET totalamount             = h.totalamount             - d.diff_amount,
    totaltax                = h.totaltax                - d.diff_tax,
    totalamountincludingtax = h.totalamountincludingtax - d.diff_incl
FROM (
    SELECT purchaseid,
           sum(old_amount - new_amount)                      AS diff_amount,
           sum(old_taxamount - new_taxamount)                AS diff_tax,
           sum(old_amountincludingtax - new_amountincludingtax) AS diff_incl
    FROM fix_target_pl
    GROUP BY purchaseid
) d
WHERE h.purchaseid = d.purchaseid;

-- ---------------------------------------------------------------------------
-- 検証（この結果を確認してから COMMIT する）
-- ---------------------------------------------------------------------------
\echo '=== 検証1: 修正した入荷の単価と品目単価マスタの比（購入単位の単価 ÷ 換算値 に近いはず） ==='
SELECT count(*) AS 件数,
       count(*) FILTER (WHERE c.unitprice0 > 0 AND abs(r.unitprice * t.conversion / c.unitprice0 - 1) < 0.01) AS マスタ÷換算値に一致,
       count(*) FILTER (WHERE c.unitprice0 > 0 AND abs(r.unitprice * t.conversion / c.unitprice0 - 1) >= 0.01) AS 一致しない_マスタと価格差あり
FROM transactions r
JOIN fix_target t ON t.transactionid = r.transactionid
LEFT JOIN itemcost c ON c.itemcode = r.itemcode AND r.effectivedate BETWEEN c.startdate AND c.enddate;

\echo '=== 検証2: 修正した仕入明細の 単価×数量(購入単位) と 金額 の一致 ==='
SELECT count(*) AS 件数,
       count(*) FILTER (WHERE abs(pl.amount - pl.unitprice * (pl.quantity / p.conversion)) <= GREATEST(0.01 * pl.amount, 1)) AS 金額一致,
       round(max(pl.amount)) AS 最大金額
FROM purchaseline pl
JOIN fix_target_pl p ON p.purchaselineid = pl.purchaselineid;

\echo '=== 検証3: 仕入ヘッダの合計 と 明細の合計（修正したヘッダのみ。差が出るのは元から端数差があったもの） ==='
SELECT count(*) AS ヘッダ件数,
       count(*) FILTER (WHERE abs(h.totalamount - s.a) < 1) AS 合計一致,
       round(sum(h.totalamount)) AS ヘッダ合計
FROM purchase h
JOIN (SELECT purchaseid, sum(amount) a FROM purchaseline GROUP BY 1) s USING (purchaseid)
WHERE h.purchaseid IN (SELECT purchaseid FROM fix_target_pl);

\echo '=== 検証4: 仕入ヘッダ全体の合計（修正後。極端に大きくないこと） ==='
SELECT round(sum(totalamount)) AS 仕入ヘッダ合計, round(max(totalamount)) AS 最大ヘッダ金額 FROM purchase;

-- ---------------------------------------------------------------------------
-- 別件の確認用（修正しない）: 換算値が 1 なのに、金額が極端に大きい仕入明細
-- ---------------------------------------------------------------------------
\echo '=== 別件の確認用: 1 行で 1 億円を超える仕入明細（修正対象外） ==='
SELECT pl.purchaselineid, pl.itemcode, pl.quantity, pl.unitprice, pl.amount, pl.purchaseid
FROM purchaseline pl
WHERE pl.amount > 100000000
ORDER BY pl.amount DESC
LIMIT 20;

-- 結果を確認して問題がなければ、下の ROLLBACK を COMMIT に変えて再実行する。
ROLLBACK;

-- =====================================================================================
-- 元に戻す（ロールバック用）: COMMIT 後に、修正前の値へ戻す場合に別途実行する。
-- =====================================================================================
-- BEGIN;
-- UPDATE transactions r SET unitprice = b.old_unitprice
--   FROM fix_unitprice_backup_tx b WHERE r.transactionid = b.transactionid;
-- UPDATE purchaseline pl
--   SET unitprice = b.old_unitprice, amount = b.old_amount, taxamount = b.old_taxamount,
--       amountincludingtax = b.old_amountincludingtax
--   FROM fix_unitprice_backup_pl b WHERE pl.purchaselineid = b.purchaselineid;
-- UPDATE purchase h
--   SET totalamount = b.old_totalamount, totaltax = b.old_totaltax,
--       totalamountincludingtax = b.old_totalamountincludingtax
--   FROM fix_unitprice_backup_purchase b WHERE h.purchaseid = b.purchaseid;
-- -- 戻した後にバックアップを消す場合（再実行できるようになる）:
-- -- DELETE FROM fix_unitprice_backup_tx; DELETE FROM fix_unitprice_backup_pl; DELETE FROM fix_unitprice_backup_purchase;
-- COMMIT;
