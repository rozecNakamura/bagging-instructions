-- 仕入品使用金額（店舗別品目別）の集計結果テーブル（craftlineaxother DB 用）
-- 設計書: docs/仕入品使用金額_設計書.md
-- 製品行は seqno = 0、原料行は seqno = 1 以降。製番品(PN)は得意先／店舗別、MRP品(MRP)は店舗なし。

CREATE TABLE IF NOT EXISTS shiireusage (
    shiireusageid  bigserial PRIMARY KEY,
    targetym       varchar(6)    NOT NULL,
    kind           varchar(3)    NOT NULL,
    customercode   varchar(50)   NOT NULL DEFAULT '',
    locationcode   varchar(50)   NOT NULL DEFAULT '',
    groupkey       integer       NOT NULL,
    seqno          integer       NOT NULL,
    itemcode       varchar(50)   NOT NULL,
    itemname       varchar(150)  NOT NULL DEFAULT '',
    orderqty       numeric(20,6) NOT NULL DEFAULT 0,
    minunitname    varchar(50)   NOT NULL DEFAULT '',
    amount         numeric(20,6) NOT NULL DEFAULT 0,
    usageqty       numeric(20,6) NOT NULL DEFAULT 0,
    usageunitname  varchar(50)   NOT NULL DEFAULT '',
    createdat      timestamp     NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_shiireusage_ym_store
    ON shiireusage (targetym, kind, customercode, locationcode);
CREATE INDEX IF NOT EXISTS ix_shiireusage_ym_group
    ON shiireusage (targetym, kind, groupkey, seqno);

-- 実行履歴（同じ年月の再実行時は shiireusage の当該年月を作り直す）
CREATE TABLE IF NOT EXISTS shiireusagerun (
    shiireusagerunid bigserial PRIMARY KEY,
    targetym         varchar(6)   NOT NULL,
    startedat        timestamp    NOT NULL,
    finishedat       timestamp,
    status           varchar(10)  NOT NULL,
    inputcount       integer      NOT NULL DEFAULT 0,
    outputcount      integer      NOT NULL DEFAULT 0,
    message          varchar(1000)
);
CREATE INDEX IF NOT EXISTS ix_shiireusagerun_ym ON shiireusagerun (targetym, startedat DESC);
