/**
 * 商奉行出力2：受注明細の検索・CSV 出力
 * 出力した明細には出力済フラグ（出力日時）が付き、「未出力のみ」検索の対象外になる。
 */
import { searchAkinaibugyouOrder, exportAkinaibugyouOrderCsv } from './api.js';

const PREFIX = 'akinaibugyouOrder';
let lastSearchParams = null;

function el(id) {
    return document.getElementById(PREFIX + id);
}

function getFormParams() {
    return {
        dateFrom: el('DateFrom')?.value || '',
        dateTo: el('DateTo')?.value || '',
        facilityType: document.querySelector(`input[name="${PREFIX}FacilityType"]:checked`)?.value || '',
        exportStatus: document.querySelector(`input[name="${PREFIX}ExportStatus"]:checked`)?.value || 'unexported',
        customer: el('Customer')?.value || '',
        store: el('Store')?.value || '',
    };
}

function escapeHtml(s) {
    return String(s ?? '')
        .replace(/&/g, '&amp;')
        .replace(/</g, '&lt;')
        .replace(/>/g, '&gt;')
        .replace(/"/g, '&quot;');
}

function triggerDownload(blob, filename) {
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = filename;
    a.rel = 'noopener';
    document.body.appendChild(a);
    a.click();
    document.body.removeChild(a);
    URL.revokeObjectURL(url);
}

function rowCheckboxes() {
    return Array.from(document.querySelectorAll(`#${PREFIX}ResultsBody input[type="checkbox"]`));
}

function updateSelectedCount() {
    const boxes = rowCheckboxes();
    const checked = boxes.filter((b) => b.checked).length;
    const countEl = el('ResultCount');
    if (countEl) countEl.textContent = `${boxes.length}件（選択 ${checked}件）`;
    const header = el('HeaderCheckbox');
    if (header) {
        header.checked = boxes.length > 0 && checked === boxes.length;
        header.indeterminate = checked > 0 && checked < boxes.length;
    }
    const exportSection = el('ExportSection');
    if (exportSection) exportSection.style.display = checked > 0 ? 'flex' : 'none';
}

/** 商奉行の必須項目（得意先コード・得意先名・商品コード・商品名・数量・売上日付）が空か。 */
function missingRequired(r) {
    return !r.bugyo_customer_code || !r.customer_name || !r.bugyo_item_code
        || !r.bugyo_item_name || !r.quantity || !r.delivery_date;
}

function renderRows(rows) {
    const body = el('ResultsBody');
    if (!body) return;
    body.innerHTML = rows.map((r) => {
        const warn = missingRequired(r);
        const cell = (v) => (v ? escapeHtml(v) : '<span style="color:#c00;">（未設定）</span>');
        return `<tr${warn ? ' style="background:#fff3f3;"' : ''}>
            <td><input type="checkbox" data-line-id="${r.salesorderlineid}" checked></td>
            <td>${escapeHtml(r.exported_at || '未出力')}</td>
            <td>${escapeHtml(r.delivery_date)}</td>
            <td>${cell(r.bugyo_customer_code)}</td>
            <td>${cell(r.customer_name)}</td>
            <td>${escapeHtml(r.direct_delivery_code)}</td>
            <td>${escapeHtml(r.location_name)}</td>
            <td>${cell(r.bugyo_item_code)}</td>
            <td>${cell(r.bugyo_item_name)}</td>
            <td style="text-align:right;">${escapeHtml(r.quantity)}</td>
            <td>${escapeHtml(r.customer_order_no)}</td>
            <td>${escapeHtml(r.salesorderid)}</td>
        </tr>`;
    }).join('');
    rowCheckboxes().forEach((b) => b.addEventListener('change', updateSelectedCount));

    const warnCount = rows.filter(missingRequired).length;
    const warnEl = el('Warning');
    if (warnEl) {
        warnEl.textContent = warnCount > 0
            ? `商奉行の必須項目が未設定の明細が ${warnCount} 件あります（赤背景の行）。マスタを確認してください。`
            : '';
        warnEl.style.display = warnCount > 0 ? 'block' : 'none';
    }
    updateSelectedCount();
}

async function runSearch() {
    const params = getFormParams();
    if (!params.dateFrom) { alert('納品日（開始）を入力してください'); return false; }
    if (!params.dateTo) { alert('納品日（終了）を入力してください'); return false; }
    if (params.dateFrom > params.dateTo) { alert('納品日（開始）は納品日（終了）以前を指定してください'); return false; }
    if (!params.facilityType) { alert('施設区分を選択してください'); return false; }

    lastSearchParams = params;
    const resultsSection = el('ResultsSection');
    const exportSection = el('ExportSection');
    if (exportSection) exportSection.style.display = 'none';
    if (resultsSection) resultsSection.style.display = 'none';

    const res = await searchAkinaibugyouOrder(params);
    const rows = Array.isArray(res.rows) ? res.rows : [];
    renderRows(rows);
    if (resultsSection) resultsSection.style.display = 'block';
    return rows.length;
}

document.addEventListener('DOMContentLoaded', () => {
    const searchBtn = el('SearchBtn');
    if (!searchBtn) return;

    searchBtn.addEventListener('click', async () => {
        try {
            const count = await runSearch();
            if (count === 0) alert('該当するデータが見つかりませんでした');
        } catch (e) {
            alert('検索に失敗しました: ' + e.message);
            console.error(e);
        }
    });

    el('HeaderCheckbox')?.addEventListener('change', (ev) => {
        rowCheckboxes().forEach((b) => { b.checked = ev.target.checked; });
        updateSelectedCount();
    });
    el('SelectAllBtn')?.addEventListener('click', () => {
        rowCheckboxes().forEach((b) => { b.checked = true; });
        updateSelectedCount();
    });
    el('DeselectAllBtn')?.addEventListener('click', () => {
        rowCheckboxes().forEach((b) => { b.checked = false; });
        updateSelectedCount();
    });

    el('ExportBtn')?.addEventListener('click', async () => {
        if (!lastSearchParams) { alert('先に検索してください'); return; }
        const lineIds = rowCheckboxes()
            .filter((b) => b.checked)
            .map((b) => Number(b.dataset.lineId));
        if (lineIds.length === 0) { alert('出力する明細を選択してください'); return; }

        const kind = lastSearchParams.facilityType === 'own' ? '自社の施設' : '自社以外の施設';
        if (!confirm(`${kind}の明細 ${lineIds.length} 件をCSV出力します。\n出力した明細は出力済になります。よろしいですか？`)) return;

        try {
            const { blob, filename, count } = await exportAkinaibugyouOrderCsv(lastSearchParams, lineIds);
            triggerDownload(blob, filename);
            alert(`${count}件を出力しました。`);
            // 出力済フラグが変わったので検索し直す
            await runSearch();
        } catch (e) {
            alert('出力に失敗しました: ' + e.message);
            console.error(e);
        }
    });
});
