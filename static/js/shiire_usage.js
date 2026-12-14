/**
 * 仕入品使用金額：計算実行・店舗別照会（ヘッダ → 明細）・月次集計・Excel出力
 * API: /api/shiire-usage/*（設計書: docs/仕入品使用金額_設計書.md）
 */

function getApiBase() {
    return (typeof window !== 'undefined' && typeof window.__API_BASE__ === 'string')
        ? window.__API_BASE__
        : '/api';
}

const KIND_LABELS = { PN: '製番品', MRP: 'MRP品' };

/** 直前に検索した条件（明細・Excel で使う）。 */
let lastQuery = null;

function $(id) {
    return document.getElementById(id);
}

function getTargetYm() {
    const v = $('suTargetYm')?.value?.trim() ?? '';
    return v.replace(/-/g, '');
}

function getKind() {
    return document.querySelector('input[name="suKind"]:checked')?.value ?? 'PN';
}

function formatAmount(v) {
    if (v == null) return '';
    return Number(v).toLocaleString('ja-JP', { minimumFractionDigits: 0, maximumFractionDigits: 2 });
}

function formatQty(v) {
    if (v == null) return '';
    return Number(v).toLocaleString('ja-JP', { minimumFractionDigits: 0, maximumFractionDigits: 6 });
}

/** 区分を変えたら、表示中の結果（別の区分）を隠す。Excel は選択中の区分で出力するため、画面との食い違いを防ぐ。 */
function clearResults() {
    ['suHeaderSection', 'suDetailSection', 'suSummarySection'].forEach(id => { if ($(id)) $(id).style.display = 'none'; });
    lastQuery = null;
    detailTarget = null;
    showStatus('');
}

function getView() {
    return document.querySelector('input[name="suView"]:checked')?.value ?? 'store';
}

/** 選択中の表示（店舗別照会 / 月次集計）で検索する。 */
function search() {
    return getView() === 'summary' ? showSummary() : searchHeader();
}

/** kind: 'error' | 'success' | undefined（通常）。 */
function showStatus(message, kind) {
    const el = $('suStatus');
    if (!el) return;
    el.textContent = message || '';
    el.style.display = message ? 'block' : 'none';
    const isError = kind === true || kind === 'error';
    el.style.color = isError ? '#c0392b' : (kind === 'success' ? '#1e7e34' : '');
    el.style.fontWeight = kind === 'success' || isError ? 'bold' : '';
}

async function requestJson(url, options) {
    const res = await fetch(url, options);
    const text = await res.text();
    if (!res.ok) {
        let msg = `エラー: ${res.status}`;
        try {
            const j = JSON.parse(text);
            if (j.detail) msg += ' - ' + j.detail;
        } catch (_) {
            if (text) msg += ' - ' + text;
        }
        throw new Error(msg);
    }
    return text ? JSON.parse(text) : null;
}

function buildQuery(params) {
    const q = new URLSearchParams();
    Object.entries(params).forEach(([k, v]) => {
        if (v !== undefined && v !== null && v !== '') q.append(k, String(v));
    });
    return q.toString();
}

function makeCell(tr, text, className) {
    const td = document.createElement('td');
    td.textContent = text ?? '';
    if (className) td.className = className;
    tr.appendChild(td);
    return td;
}

function clearBody(tableId) {
    const tbody = $(tableId)?.querySelector('tbody');
    if (tbody) tbody.innerHTML = '';
    return tbody;
}

function requireYm() {
    const ym = getTargetYm();
    if (ym.length !== 6) {
        alert('対象年月を入力してください');
        return null;
    }
    return ym;
}

// ---------------------------------------------------------------- 計算実行

async function runCalculation() {
    const ym = requireYm();
    if (!ym) return;
    if (!confirm(`${ym.slice(0, 4)}年${ym.slice(4)}月の仕入品使用金額を計算します。\n計算済みの場合は作り直します。よろしいですか？`)) return;

    const btn = $('suRunBtn');
    btn.disabled = true;
    showStatus('処理中...（件数により数十秒かかる場合があります）');
    try {
        const r = await requestJson(`${getApiBase()}/shiire-usage/run`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ targetYm: ym }),
        });
        let msg = `処理終了: 入力 ${r.inputCount} 件 → 出力 ${r.outputCount} 行`;
        if (r.warnings?.length) {
            msg += `（警告 ${r.warnings.length} 件: ${r.warnings.slice(0, 3).join(' / ')}${r.warnings.length > 3 ? ' ほか' : ''}）`;
        }
        await search();
        // 検索がメッセージを消すため、完了メッセージは検索の後に出す
        const doneAt = new Date().toLocaleTimeString('ja-JP');
        showStatus(`✔ 計算が完了しました（${doneAt}）。${msg}`, 'success');
        alert(`計算が完了しました。\n入力 ${r.inputCount} 件 → 出力 ${r.outputCount} 行`
            + (r.warnings?.length ? `\n警告 ${r.warnings.length} 件（画面のメッセージを確認してください）` : ''));
    } catch (e) {
        showStatus('✖ 計算に失敗しました: ' + e.message, 'error');
        alert('計算に失敗しました。\n' + e.message);
        console.error(e);
    } finally {
        btn.disabled = false;
    }
}

// ---------------------------------------------------------------- 照会（ヘッダ）

async function searchHeader() {
    const ym = requireYm();
    if (!ym) return;
    const kind = getKind();
    const customerCode = $('suCustomerCode')?.value?.trim() ?? '';
    const locationCode = $('suLocationCode')?.value?.trim() ?? '';
    showStatus('');
    try {
        const data = await requestJson(`${getApiBase()}/shiire-usage/header?${buildQuery({
            target_ym: ym, kind, customer_code: customerCode, location_code: locationCode,
        })}`);
        lastQuery = { ym, kind };
        displayHeader(data);
    } catch (e) {
        showStatus('検索に失敗しました: ' + e.message, true);
        console.error(e);
    }
}

function displayHeader(data) {
    const section = $('suHeaderSection');
    const tbody = clearBody('suHeaderTable');
    $('suDetailSection').style.display = 'none';
    section.style.display = 'block';
    $('suSummarySection').style.display = 'none';

    const calculated = data.lastCalculatedAt
        ? `最終計算: ${new Date(data.lastCalculatedAt).toLocaleString('ja-JP')}`
        : '未計算です。「計算実行」を行ってください。';
    $('suHeaderNote').textContent =
        `${KIND_LABELS[data.kind] ?? data.kind}　${data.targetYm.slice(0, 4)}年${data.targetYm.slice(4)}月　`
        + `合計 ${formatAmount(data.totalCost)} 円　${calculated}`;

    if (!data.rows.length) {
        const tr = document.createElement('tr');
        const td = makeCell(tr, '該当するデータがありません');
        td.colSpan = 5;
        tbody.appendChild(tr);
        return;
    }

    data.rows.forEach(row => {
        const tr = document.createElement('tr');
        tr.style.cursor = 'pointer';
        tr.title = 'ダブルクリックで明細を表示';
        makeCell(tr, row.customerCode);
        makeCell(tr, row.customerName);
        makeCell(tr, row.locationCode);
        makeCell(tr, row.locationName);
        makeCell(tr, formatAmount(row.materialCost), 'col-num');
        tr.addEventListener('dblclick', () => openDetail(row.customerCode, row.locationCode));
        tbody.appendChild(tr);
    });
}

// ---------------------------------------------------------------- 照会（明細）

let detailTarget = null;

async function openDetail(customerCode, locationCode) {
    if (!lastQuery) return;
    detailTarget = { customerCode, locationCode };
    const radio = document.querySelector('input[name="suBreakdown"][value="0"]');
    if (radio) radio.checked = true;
    await loadDetail();
}

async function loadDetail() {
    if (!lastQuery || !detailTarget) return;
    const includeBreakdown = document.querySelector('input[name="suBreakdown"]:checked')?.value === '1';
    try {
        const data = await requestJson(`${getApiBase()}/shiire-usage/detail?${buildQuery({
            target_ym: lastQuery.ym,
            kind: lastQuery.kind,
            customer_code: detailTarget.customerCode,
            location_code: detailTarget.locationCode,
            include_breakdown: includeBreakdown,
        })}`);
        displayDetail(data);
    } catch (e) {
        showStatus('明細の取得に失敗しました: ' + e.message, true);
        console.error(e);
    }
}

function displayDetail(data) {
    const tbody = clearBody('suDetailTable');
    $('suHeaderSection').style.display = 'none';
    $('suDetailSection').style.display = 'block';
    $('suDetailTitle').textContent =
        `${KIND_LABELS[data.kind] ?? data.kind}　得意先: ${data.customerCode} ${data.customerName}　`
        + `店舗: ${data.locationCode} ${data.locationName}`;

    data.rows.forEach(row => {
        const tr = document.createElement('tr');
        if (row.seqNo === 0) tr.style.fontWeight = 'bold';
        makeCell(tr, String(row.groupKey), 'col-num');
        makeCell(tr, String(row.seqNo), 'col-num');
        makeCell(tr, row.itemCode);
        makeCell(tr, row.itemName);
        makeCell(tr, formatQty(row.orderQty), 'col-num');
        makeCell(tr, row.minUnitName);
        makeCell(tr, formatAmount(row.amount), 'col-num');
        makeCell(tr, formatQty(row.usageQty), 'col-num');
        makeCell(tr, row.usageUnitName);
        tbody.appendChild(tr);
    });
}

function backToHeader() {
    $('suDetailSection').style.display = 'none';
    $('suHeaderSection').style.display = 'block';
}

// ---------------------------------------------------------------- 月次集計

async function showSummary() {
    const ym = requireYm();
    if (!ym) return;
    try {
        const data = await requestJson(`${getApiBase()}/shiire-usage/summary?${buildQuery({ target_ym: ym })}`);
        const tbody = clearBody('suSummaryTable');
        $('suHeaderSection').style.display = 'none';
        $('suDetailSection').style.display = 'none';
        $('suSummarySection').style.display = 'block';
        showStatus('');
        const totals = Object.entries(data.totalsByKind ?? {})
            .map(([k, v]) => `${KIND_LABELS[k] ?? k}: ${formatAmount(v)} 円`)
            .join('　');
        $('suSummaryNote').textContent =
            `${ym.slice(0, 4)}年${ym.slice(4)}月　${totals || '未計算です。「計算実行」を行ってください。'}`;
        data.rows.forEach(row => {
            const tr = document.createElement('tr');
            makeCell(tr, KIND_LABELS[row.kind] ?? row.kind);
            makeCell(tr, row.itemCode);
            makeCell(tr, row.itemName);
            makeCell(tr, formatQty(row.usageQty), 'col-num');
            makeCell(tr, row.usageUnitName);
            makeCell(tr, formatAmount(row.amount), 'col-num');
            tbody.appendChild(tr);
        });
    } catch (e) {
        showStatus('月次集計の取得に失敗しました: ' + e.message, true);
        console.error(e);
    }
}

// ---------------------------------------------------------------- Excel

function download(url) {
    const a = document.createElement('a');
    a.href = url;
    document.body.appendChild(a);
    a.click();
    document.body.removeChild(a);
}

function exportDetail(includeBreakdown) {
    const ym = requireYm();
    if (!ym) return;
    download(`${getApiBase()}/shiire-usage/export/detail?${buildQuery({
        target_ym: ym, kind: getKind(), include_breakdown: includeBreakdown,
    })}`);
}

function exportSummary() {
    const ym = requireYm();
    if (!ym) return;
    download(`${getApiBase()}/shiire-usage/export/summary?${buildQuery({ target_ym: ym })}`);
}

document.addEventListener('DOMContentLoaded', () => {
    const now = new Date();
    const prev = new Date(now.getFullYear(), now.getMonth() - 1, 1);
    const ymInput = $('suTargetYm');
    if (ymInput && !ymInput.value) {
        ymInput.value = `${prev.getFullYear()}-${String(prev.getMonth() + 1).padStart(2, '0')}`;
    }

    $('suRunBtn')?.addEventListener('click', runCalculation);
    $('suSearchBtn')?.addEventListener('click', search);
    document.querySelectorAll('input[name="suView"]').forEach(r => r.addEventListener('change', search));
    $('suDetailBackBtn')?.addEventListener('click', backToHeader);
    document.querySelectorAll('input[name="suKind"]').forEach(r => r.addEventListener('change', clearResults));
    document.querySelectorAll('input[name="suBreakdown"]').forEach(r => r.addEventListener('change', loadDetail));
    $('suExcelProductBtn')?.addEventListener('click', () => exportDetail(false));
    $('suExcelBreakdownBtn')?.addEventListener('click', () => exportDetail(true));
    $('suExcelSummaryBtn')?.addEventListener('click', exportSummary);
});
