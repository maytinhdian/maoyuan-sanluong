// Trang quản lý (bản 4.x): sửa số liệu mọi ngày, kế hoạch, mục tiêu tháng, danh mục, lịch làm việc, xuất/nhập Excel.
// Đăng nhập dùng chung mã phiên với trang /nhap; máy chủ chỉ cho người được đánh dấu "Quản lý".
(function () {
  'use strict';

  const $ = (id) => document.getElementById(id);
  const TOKEN = 'nhap.token', NAME = 'nhap.name';
  const store = {
    get(k) { try { return localStorage.getItem(k); } catch { return null; } },
    set(k, v) { try { v == null ? localStorage.removeItem(k) : localStorage.setItem(k, v); } catch { } }
  };
  const state = { token: store.get(TOKEN), catalog: null, day: null, tab: 'day' };

  const fmt = (n) => n == null ? '' : Number(n).toLocaleString('vi-VN');
  const esc = (s) => String(s == null ? '' : s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  const iso = (d) => d.getFullYear() + '-' + String(d.getMonth() + 1).padStart(2, '0') + '-' + String(d.getDate()).padStart(2, '0');
  const vn = (s) => s ? s.split('-').reverse().join('/') : '';
  const addDays = (s, n) => { const d = new Date(s + 'T00:00:00'); d.setDate(d.getDate() + n); return iso(d); };
  const num = (v) => { v = String(v == null ? '' : v).trim().replace(',', '.'); return v === '' ? null : Number(v); };
  const text = (v) => { v = String(v == null ? '' : v).trim(); return v === '' ? null : v; };

  // ---------- Gọi máy chủ ----------
  async function api(path, options = {}) {
    const headers = {};
    if (state.token) headers['X-Entry-Token'] = state.token;
    let body = options.body;
    if (options.json !== undefined) {
      headers['Content-Type'] = 'application/json';
      body = JSON.stringify(options.json);
    }
    let res;
    try {
      res = options.onProgress
        ? await send(path, options.method || 'GET', headers, body, options.onProgress)
        : await fetch(path, { method: options.method || 'GET', headers, body, cache: 'no-store' });
    } catch {
      throw new Error('Không kết nối được máy chủ.');
    }
    if (options.raw && res.ok) return res;
    let data = null;
    try { data = await res.json(); } catch { }
    if (res.status === 401 || res.status === 403) {
      logout(data && data.error);
      throw new Error((data && data.error) || 'Cần đăng nhập lại.');
    }
    if (!res.ok) throw new Error((data && data.error) || ('Lỗi máy chủ (' + res.status + ').'));
    return data;
  }

  // Gửi bằng XMLHttpRequest để báo % tải lên (video có thể vài chục MB); trả về giống fetch (status, ok, json()).
  function send(path, method, headers, body, onProgress) {
    return new Promise((resolve, reject) => {
      const xhr = new XMLHttpRequest();
      xhr.open(method, path);
      Object.keys(headers).forEach((k) => xhr.setRequestHeader(k, headers[k]));
      xhr.upload.onprogress = (e) => { if (e.lengthComputable) onProgress(e.loaded / e.total); };
      xhr.onload = () => resolve({ status: xhr.status, ok: xhr.status >= 200 && xhr.status < 300, json: async () => JSON.parse(xhr.responseText) });
      xhr.onerror = xhr.ontimeout = () => reject(new Error());
      xhr.send(body);
    });
  }

  let toastTimer;
  function toast(msg, bad) {
    const el = $('toast');
    el.textContent = msg;
    el.classList.toggle('bad', !!bad);
    el.classList.remove('hidden');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => el.classList.add('hidden'), bad ? 7000 : 3000);
  }

  async function busy(button, action) {
    if (button) button.disabled = true;
    try { return await action(); } catch (e) { toast(e.message, true); } finally { if (button) button.disabled = false; }
  }

  // ---------- Đăng nhập ----------
  async function showLogin(message) {
    $('main').classList.add('hidden');
    $('login').classList.remove('hidden');
    $('loginError').textContent = message || '';
    $('loginError').classList.toggle('hidden', !message);
    try {
      const info = await api('/api/nhap/info');
      $('loginApp').textContent = info.appName || 'Quản lý';
      document.title = 'Quản lý · ' + (info.appName || '');
    } catch { }
    $('pin').focus();
  }

  async function login() {
    const pin = $('pin').value.trim();
    if (!pin) return;
    await busy($('loginBtn'), async () => {
      try {
        const r = await api('/api/nhap/login', { method: 'POST', json: { pin } });
        if (!r.manager) throw new Error(r.name + ' không phải quản lý. Trang này chỉ dành cho quản lý.');
        state.token = r.token;
        store.set(TOKEN, r.token);
        store.set(NAME, r.name);
        $('pin').value = '';
        await start();
      } catch (e) {
        $('loginError').textContent = e.message;
        $('loginError').classList.remove('hidden');
      }
    });
  }

  function logout(message) {
    state.token = null;
    store.set(TOKEN, null);
    showLogin(message);
  }

  async function start() {
    state.catalog = await api('/api/quanly/catalog');
    $('login').classList.add('hidden');
    $('main').classList.remove('hidden');
    $('who').textContent = (store.get(NAME) || '') + ' · Đăng xuất';
    const info = await api('/api/nhap/info').catch(() => null);
    $('appName').textContent = 'Quản lý · ' + ((info && info.appName) || '');
    $('dbInfo').textContent = state.catalog.filePath || '';
    const today = state.catalog.today;
    $('dayDate').value = state.catalog.displayDate || today;
    $('exportDate').value = state.catalog.displayDate || today;
    $('targetMonth').value = (state.catalog.displayDate || today).slice(0, 7);
    $('exportMonth').value = today.slice(0, 7);
    showTab(state.tab);
    // Có bản mới thì hiện chấm đỏ ở tab Cập nhật.
    api('/api/quanly/update').then(renderUpdate).catch(() => { });
  }

  // ---------- Tab ----------
  function showTab(tab) {
    state.tab = tab;
    document.querySelectorAll('#tabs button').forEach((b) => b.classList.toggle('on', b.dataset.tab === tab));
    document.querySelectorAll('.tab').forEach((t) => t.classList.toggle('hidden', t.id !== 'tab-' + tab));
    if (tab === 'day') loadDay();
    if (tab === 'targets') loadTargets();
    if (tab === 'catalog') renderCatalog();
    if (tab === 'calendar') renderCalendar();
    if (tab === 'audit') loadAudit();
    if (tab === 'videos') loadVideos();
    if (tab === 'update') loadUpdate();
  }

  // ---------- Bảng sửa được dùng chung ----------
  // columns: { key, label, type: 'text'|'num'|'check'|'select'|'periods', options?, cls? }
  function editGrid(table, columns, rows, extra) {
    table.innerHTML = '<thead><tr>' + columns.map((c) => '<th>' + esc(c.label) + '</th>').join('') + '<th></th></tr></thead><tbody></tbody>';
    const body = table.tBodies[0];
    const add = (row) => {
      const tr = document.createElement('tr');
      tr.innerHTML = columns.map((c) => '<td' + lbl(c.label) + (c.span ? ' class="' + c.span + '"' : '') + '>' + cell(c, row[c.key]) + '</td>').join('') +
        '<td class="act"><button class="btn danger" title="Xoá dòng">✕</button></td>';
      tr.querySelector('.danger').onclick = () => tr.remove();
      tr.addEventListener('input', () => tr.classList.add('dirty'));
      if (extra) extra(tr, row);
      body.appendChild(tr);
      return tr;
    };
    rows.forEach(add);
    return {
      add: (row) => { const tr = add(row || {}); tr.classList.add('dirty'); const f = tr.querySelector('input,select'); if (f) f.focus(); },
      values: () => Array.from(body.rows).map((tr) => {
        const out = {};
        columns.forEach((c, i) => { out[c.key] = read(c, tr.cells[i]); });
        return out;
      })
    };
  }

  // Nhãn cho từng ô: trên điện thoại bảng hiện thành thẻ, nhãn này thay cho dòng tiêu đề.
  const lbl = (label) => ' data-label="' + esc(label) + '"';

  function cell(c, value) {
    if (c.type === 'check') return '<input type="checkbox"' + (value ? ' checked' : '') + '>';
    if (c.type === 'select') {
      const opts = (c.options || []);
      const has = value == null || value === '' || opts.some((o) => o.value === value);
      return '<select><option value=""></option>' + (has ? '' : '<option selected>' + esc(value) + '</option>') +
        opts.map((o) => '<option value="' + esc(o.value) + '"' + (o.value === value ? ' selected' : '') + '>' + esc(o.label) + '</option>').join('') + '</select>';
    }
    if (c.type === 'periods') {
      const p = value || [];
      return [0, 1, 2].map((i) => '<input class="m"' + (i === 0 && !p[0] ? ' placeholder="07:30-11:30"' : '') + ' value="' + esc(p[i] || '') + '">').join(' ');
    }
    if (c.type === 'readonly') return '<span class="num">' + esc(value == null ? '' : value) + '</span>';
    return '<input class="' + (c.cls || (c.type === 'num' ? 'n' : '')) + '" ' + (c.type === 'num' ? 'inputmode="decimal" ' : '') +
      'value="' + esc(value == null ? '' : value) + '">';
  }

  function read(c, td) {
    if (c.type === 'check') return td.querySelector('input').checked;
    if (c.type === 'select') return text(td.querySelector('select').value);
    if (c.type === 'periods') return Array.from(td.querySelectorAll('input')).map((i) => text(i.value)).filter(Boolean);
    if (c.type === 'readonly') return undefined;
    const v = td.querySelector('input').value;
    return c.type === 'num' ? num(v) : text(v);
  }

  // ---------- Theo ngày ----------
  async function loadDay(date) {
    if (date) $('dayDate').value = date;
    const d = $('dayDate').value || state.catalog.today;
    try {
      state.day = await api('/api/quanly/day?date=' + d);
      renderDay();
    } catch (e) { toast(e.message, true); }
  }

  // ---------- Cột của bảng Theo ngày: ẩn/hiện, nhớ trong trình duyệt ----------
  // Mỗi cột có khoá; giờ G1..G12 là một nhóm: "auto" chỉ hiện tới giờ đã nhập cuối cùng + 1 giờ kế tiếp.
  const DAY_COLS = [
    { key: 'line', label: 'Chuyền', fixed: true }, { key: 'product', label: 'Mã sản phẩm', fixed: true }, { key: 'shift', label: 'Ca', fixed: true },
    { key: 'workers', label: 'Số người' }, { key: 'pphTarget', label: 'PPH MT' }, { key: 'hourlyTarget', label: 'MT/giờ' },
  ].concat(Array.from({ length: 12 }, (_, i) => ({ key: 'h' + (i + 1), label: 'G' + (i + 1), hour: i + 1 }))).concat([
    { key: 'actual', label: 'Tổng' }, { key: 'dailyTarget', label: 'MT ngày' }, { key: 'rate', label: '%' }, { key: 'pph', label: 'PPH' },
    { key: 'defects', label: 'Lỗi' }, { key: 'downtime', label: 'Dừng máy (phút)' }, { key: 'reason', label: 'Lý do' },
    { key: 'status', label: 'Trạng thái' }, { key: 'note', label: 'Ghi chú' }, { key: 'act', label: '', fixed: true },
  ]);
  const DAY_COLS_KEY = 'quanly.dayCols';
  const DAY_COLS_DEFAULT = { hidden: ['downtime', 'reason', 'status', 'note'], hours: 'auto' };
  function dayColPrefs() {
    try { const p = JSON.parse(store.get(DAY_COLS_KEY) || 'null'); if (p && Array.isArray(p.hidden)) return p; } catch { }
    return { hidden: DAY_COLS_DEFAULT.hidden.slice(), hours: DAY_COLS_DEFAULT.hours };
  }
  // Giờ cuối cùng đã nhập của mọi chuyền + 1 (ít nhất G1), để luôn có ô cho giờ kế tiếp.
  function autoHourCount(day) {
    let last = 0;
    day.lines.forEach((l) => (l.entry && l.entry.hours || []).forEach((h, i) => { if (h != null) last = Math.max(last, i + 1); }));
    return Math.min(12, Math.max(1, last + 1));
  }
  function applyDayCols() {
    const p = dayColPrefs(), hours = p.hours === 'all' ? 12 : autoHourCount(state.day);
    const hide = DAY_COLS.filter((c) => !c.fixed && (c.hour ? c.hour > hours : p.hidden.includes(c.key))).map((c) => '#dayTable .col-' + c.key);
    $('dayColsStyle').textContent = hide.length ? hide.join(', ') + ' { display: none; }' : '';
    const hiddenCount = DAY_COLS.filter((c) => !c.fixed && !c.hour && p.hidden.includes(c.key)).length;
    $('dayColsBtn').textContent = '⚙ Cột' + (hiddenCount ? ' (ẩn ' + hiddenCount + ')' : '');
    $('dayHoursNote').textContent = p.hours === 'all' ? '' : 'Đang hiện G1–G' + hours + ' (tới giờ đã nhập + 1).';
  }
  function renderDayColsPanel() {
    const p = dayColPrefs(), box = $('dayColsPanel');
    const opt = DAY_COLS.filter((c) => !c.fixed && !c.hour);
    box.innerHTML = '<div class="cols-title">Chọn cột hiện trong bảng · nhớ trên máy này</div>' +
      '<div class="cols-grid">' + opt.map((c) => '<label><input type="checkbox" data-col="' + c.key + '"' + (p.hidden.includes(c.key) ? '' : ' checked') + '> ' + esc(c.label) + '</label>').join('') + '</div>' +
      '<div class="cols-title">Cột giờ G1–G12</div>' +
      '<label><input type="radio" name="dayHours" value="auto"' + (p.hours !== 'all' ? ' checked' : '') + '> Chỉ tới giờ đã nhập + 1 giờ kế tiếp</label>' +
      '<label><input type="radio" name="dayHours" value="all"' + (p.hours === 'all' ? ' checked' : '') + '> Luôn hiện đủ 12 giờ</label>' +
      '<div class="cols-foot"><button class="btn" id="dayColsReset">Mặc định</button><button class="btn primary" id="dayColsClose">Xong</button></div>';
    box.querySelectorAll('input').forEach((i) => i.onchange = () => {
      const next = { hidden: Array.from(box.querySelectorAll('input[data-col]')).filter((x) => !x.checked).map((x) => x.dataset.col),
        hours: (box.querySelector('input[name=dayHours]:checked') || {}).value || 'auto' };
      store.set(DAY_COLS_KEY, JSON.stringify(next));
      applyDayCols();
    });
    $('dayColsReset').onclick = () => { store.set(DAY_COLS_KEY, null); renderDayColsPanel(); applyDayCols(); };
    $('dayColsClose').onclick = () => box.classList.add('hidden');
  }

  function renderDay() {
    const c = state.catalog, day = state.day;
    // Tên trùng mã (BT XÁM · BT XÁM) thì chỉ hiện mã cho gọn.
    const products = c.products.filter((p) => p.active).map((p) => ({ value: p.code, label: p.code + (p.name && p.name !== p.code ? ' · ' + p.name : '') }));
    const shifts = c.shifts.filter((s) => s.active).map((s) => ({ value: s.code, label: s.code + ' (' + fmt(s.hours) + 'h)' }));
    const reasons = c.reasons.map((r) => ({ value: r.name, label: r.name }));
    const sel = (opts, v) => cell({ type: 'select', options: opts }, v);
    const t = $('dayTable');
    t.innerHTML = '<thead><tr>' + DAY_COLS.map((c) => '<th class="col-' + c.key + '">' + c.label + '</th>').join('') + '</tr></thead><tbody></tbody>';
    day.lines.forEach((l) => {
      const e = l.entry || { hours: [] };
      const tr = document.createElement('tr');
      if (!l.active) tr.classList.add('off');
      // % đạt như cột % HOÀN THÀNH của HIEN_THI (đã nhân 100).
      const rate = l.dailyRate == null ? '' : Math.round(l.dailyRate) + '%';
      const rateCls = l.dailyRate == null ? '' : l.dailyRate >= 100 ? 'ok' : l.dailyRate >= 90 ? 'low' : 'bad';
      // PPH = thực tế ÷ (số người × giờ đã chạy); màu so với PPH mục tiêu = MT/giờ ÷ số người.
      const pph = l.pph == null ? '' : (Math.round(l.pph * 10) / 10).toFixed(1).replace('.', ',') +
        (l.pphTarget == null ? '' : '<span class="t2 small"> / ' + (Math.round(l.pphTarget * 10) / 10).toFixed(1).replace('.', ',') + '</span>');
      const pphCls = l.pph == null || !l.pphTarget ? '' : l.pph >= l.pphTarget ? 'ok' : l.pph >= l.pphTarget * 0.9 ? 'low' : 'bad';
      const td = (label, cls, html) => '<td' + (label ? lbl(label) : '') + (cls ? ' class="' + cls + '"' : '') + '>' + html + '</td>';
      const slots = e.slots || [];
      tr.innerHTML = td('', 'head', '<b>' + esc(l.name) + '</b>' + (l.active ? '' : ' <span class="t2 small">(ngừng)</span>')) +
        td('Mã sản phẩm', '', sel(products, e.productCode)) + td('Ca', 'c2', sel(shifts, e.shiftCode)) +
        td('Số người', 'c2', '<input class="n" inputmode="numeric" title="Số công nhân đi làm, dùng tính PPH" value="' + esc(e.workers != null ? e.workers : !l.entry && l.lastWorkers != null ? l.lastWorkers : '') + '">') +
        td('PPH MT', 'c2', '<input class="n pph" inputmode="decimal" title="PPH mục tiêu bấm giờ trên chuyền (cái/người/giờ). Có PPH và số người thì MT/giờ = PPH × số người."' +
          ' value="' + esc(e.pphTarget != null ? e.pphTarget : !l.entry && l.lastPph != null ? l.lastPph : '') + '">') +
        td('MT/giờ', 'c2', '<input class="n" inputmode="decimal" value="' + esc(e.hourlyTarget == null ? '' : e.hourlyTarget) + '">') +
        Array.from({ length: 12 }, (_, i) => td('G' + (i + 1) + (slots[i] ? ' · ' + slots[i].split('-')[0] : ''), 'c1 hr',
          '<input class="h" inputmode="decimal" title="' + esc(slots[i] || '') + '" value="' + esc(e.hours[i] == null ? '' : e.hours[i]) + '">')).join('') +
        td('Tổng', 'num c1', '<b>' + (l.entry ? fmt(e.actual) : '') + '</b>') + td('MT ngày', 'num c1', fmt(e.dailyTarget)) +
        td('% đạt', 'num c1 ' + rateCls, rate) +
        td('PPH', 'num c1 ' + pphCls, pph) + td('Lỗi', 'num c1', fmt(l.defects)) +
        td('Dừng máy (phút)', 'c2', '<input class="n" inputmode="decimal" value="' + esc(e.downtimeMinutes == null ? '' : e.downtimeMinutes) + '">') +
        td('Lý do', '', sel(reasons, e.reason)) +
        td('Trạng thái', '', '<input class="s" value="' + esc(e.status || '') + '">') +
        td('Ghi chú', '', '<input class="w" value="' + esc(e.note || '') + '">') +
        td('', 'act', '<button class="btn primary save" title="Lưu dòng này (Ctrl+S khi đang nhập trong dòng)">Lưu</button> ' + (l.entry ? '<button class="btn danger del" title="Xoá dòng của chuyền ngày này">Xoá</button>' : ''));
      tr.addEventListener('input', () => tr.classList.add('dirty'));
      // Có PPH mục tiêu và số người thì MT/giờ tự tính (= PPH × số người), không sửa tay.
      const cellInputs = tr.querySelectorAll('input');
      const autoTarget = () => {
        const w = num(cellInputs[0].value), p = num(cellInputs[1].value), mt = cellInputs[2];
        const auto = w > 0 && p > 0;
        if (auto) mt.value = Math.round(w * p);
        mt.readOnly = auto;
        mt.title = auto ? 'Tự tính = PPH × số người' : '';
        mt.classList.toggle('auto', auto);
      };
      cellInputs[0].addEventListener('input', autoTarget);
      cellInputs[1].addEventListener('input', autoTarget);
      autoTarget();
      tr.querySelector('.save').onclick = (ev) => busy(ev.target, () => saveEntry(l, tr));
      const del = tr.querySelector('.del');
      if (del) del.onclick = (ev) => {
        if (!confirm('Xoá cả dòng của ' + l.name + ' ngày ' + vn(day.date) + ' (kế hoạch và sản lượng các giờ)?')) return;
        busy(ev.target, async () => {
          state.day = await api('/api/quanly/entry?date=' + day.date + '&line=' + encodeURIComponent(l.code), { method: 'DELETE' });
          renderDay();
          toast('Đã xoá dòng ' + l.name);
        });
      };
      // Gắn khoá cột cho từng ô (thứ tự ô = thứ tự DAY_COLS) để ẩn/hiện bằng CSS; ô ẩn vẫn còn nên Lưu đọc đủ số.
      Array.from(tr.children).forEach((cellEl, i) => { if (DAY_COLS[i]) cellEl.classList.add('col-' + DAY_COLS[i].key); });
      t.tBodies[0].appendChild(tr);
    });
    applyDayCols();
    renderDefects();
  }

  async function saveEntry(line, tr) {
    const inputs = tr.querySelectorAll('input, select');
    const v = Array.from(inputs).map((i) => i.value);
    // Thứ tự ô: mã SP, ca, số người, PPH mục tiêu, MT/giờ, 12 giờ, dừng máy, lý do, trạng thái, ghi chú.
    const body = {
      line: line.code, date: state.day.date, productCode: text(v[0]), shiftCode: text(v[1]), workers: num(v[2]), pphTarget: num(v[3]), hourlyTarget: num(v[4]),
      hours: v.slice(5, 17).map(num), downtimeMinutes: num(v[17]), reason: text(v[18]), status: text(v[19]), note: text(v[20])
    };
    if ([body.hourlyTarget, body.workers, body.pphTarget, body.downtimeMinutes].concat(body.hours).some((n) => n != null && isNaN(n)))
      throw new Error(line.name + ': có ô không phải số.');
    state.day = await api('/api/quanly/entry', { method: 'POST', json: body });
    renderDay();
    toast('Đã lưu ' + line.name + ' ngày ' + vn(body.date));
  }

  function renderDefects() {
    const c = state.catalog, day = state.day;
    const lines = c.lines.map((l) => ({ value: l.name, label: l.name }));
    const types = c.defectTypes.map((t) => ({ value: t.name, label: t.name }));
    const t = $('defectTable');
    t.innerHTML = '<thead><tr><th>Giờ</th><th>Chuyền</th><th>Loại lỗi</th><th>Số lượng</th><th>Ghi chú</th><th>Ảnh</th><th></th></tr></thead><tbody></tbody>';
    const add = (d) => {
      const tr = document.createElement('tr');
      tr.innerHTML = '<td class="c2"' + lbl('Giờ') + '><input class="s" placeholder="09:30" value="' + esc(d.time || '') + '"></td>' +
        '<td class="c2"' + lbl('Chuyền') + '>' + cell({ type: 'select', options: lines }, d.line) + '</td>' +
        '<td class="c2"' + lbl('Loại lỗi') + '>' + cell({ type: 'select', options: types }, d.defectType) + '</td>' +
        '<td class="c2"' + lbl('Số lượng') + '><input class="n" inputmode="decimal" value="' + esc(d.quantity == null ? '' : d.quantity) + '"></td>' +
        '<td' + lbl('Ghi chú') + '><input class="w" value="' + esc(d.note || '') + '"></td>' +
        '<td class="pics"' + lbl('Ảnh') + '><div class="thumbs"></div></td>' +
        '<td class="act"><button class="btn primary save">Lưu</button> ' + (d.id ? '<button class="btn danger del">Xoá</button>' : '') + '</td>';
      tr.addEventListener('input', () => tr.classList.add('dirty'));
      if (!d.id) tr.classList.add('dirty');
      tr.querySelector('.save').onclick = (ev) => busy(ev.target, async () => {
        const v = Array.from(tr.querySelectorAll('input, select')).map((i) => i.value);
        state.day = await api('/api/quanly/defect', {
          method: 'POST',
          json: { id: d.id || 0, date: day.date, time: text(v[0]), line: text(v[1]), defectType: text(v[2]), quantity: num(v[3]), note: text(v[4]) }
        });
        renderDay();
        toast('Đã lưu phiếu hàng lỗi');
      });
      renderDefectPhotos(tr.querySelector('.thumbs'), d);
      const del = tr.querySelector('.del');
      if (del) del.onclick = (ev) => {
        if (!confirm('Xoá phiếu hàng lỗi này?')) return;
        busy(ev.target, async () => {
          state.day = await api('/api/quanly/defect/' + d.id, { method: 'DELETE' });
          renderDay();
          toast('Đã xoá phiếu hàng lỗi');
        });
      };
      t.tBodies[0].appendChild(tr);
      return tr;
    };
    day.defects.forEach(add);
    $('addDefect').onclick = () => add({}).querySelector('input').focus();
  }

  // Ảnh/video của một phiếu lỗi: ô nhỏ (bấm để xem to/phát, ✕ để bỏ) và ô "+ Ảnh/Video" để thêm (tối đa 4 tệp).
  // Ảnh lấy qua API có mã phiên nên tải bằng fetch rồi gắn vào <img>. Video phát thẳng từ máy chủ (mã phiên ở ?token=).
  const MAX_PHOTOS = 4, MAX_VIDEO_MB = 100;
  const VIDEO_EXT = /\.(mp4|mov|m4v|webm|mkv|avi|3gp)$/i;
  const isVideoFile = (f) => /^video\//.test(f.type) || VIDEO_EXT.test(f.name);
  const mediaUrl = (file) => '/api/quanly/defect-photo?file=' + encodeURIComponent(file) + '&token=' + encodeURIComponent(state.token || '');
  const photoFiles = (d) => String(d.imageFiles || '').split(';').map((x) => x.trim()).filter(Boolean);

  function renderDefectPhotos(box, d) {
    const files = photoFiles(d);
    box.innerHTML = '';
    files.forEach((file) => {
      const el = document.createElement('div');
      const video = VIDEO_EXT.test(file);
      el.className = 'thumb' + (video ? ' video' : '');
      el.title = file;
      if (video) {
        el.innerHTML = '<div class="play">▶<small></small></div><button class="x" title="Bỏ video này">✕</button>';
        el.querySelector('small').textContent = file.split('.').pop().toUpperCase();
        el.querySelector('.play').onclick = () => viewVideo(file);
      } else {
        el.innerHTML = '<img alt=""><button class="x" title="Bỏ ảnh này">✕</button>';
        loadPhoto(file).then((url) => { if (url) el.querySelector('img').src = url; });
        el.querySelector('img').onclick = () => viewPhoto(el.querySelector('img').src, file);
      }
      const what = video ? 'video' : 'ảnh';
      el.querySelector('.x').onclick = (ev) => {
        if (!confirm('Bỏ ' + what + ' ' + file + ' khỏi phiếu lỗi?')) return;
        busy(ev.target, async () => {
          state.day = await api('/api/quanly/defect/' + d.id + '/photos?file=' + encodeURIComponent(file), { method: 'DELETE' });
          renderDay();
          toast('Đã bỏ ' + what);
        });
      };
      box.appendChild(el);
    });
    if (!d.id) {
      box.insertAdjacentHTML('beforeend', '<span class="t2 small">Lưu phiếu trước rồi thêm ảnh/video.</span>');
      return;
    }
    if (files.length >= MAX_PHOTOS) return;
    const add = document.createElement('label');
    add.className = 'thumb add';
    add.innerHTML = '<span>＋ Ảnh/<br>Video</span><input type="file" accept="image/*,video/*" multiple hidden>';
    add.querySelector('input').onchange = (ev) => {
      const picked = Array.from(ev.target.files || []).slice(0, MAX_PHOTOS - files.length);
      ev.target.value = '';
      if (picked.length === 0) return;
      const big = picked.find((f) => isVideoFile(f) && f.size > MAX_VIDEO_MB * 1024 * 1024);
      if (big) { toast('Video ' + big.name + ' quá ' + MAX_VIDEO_MB + ' MB.', true); return; }
      const videos = picked.filter(isVideoFile).length;
      busy(null, async () => {
        const form = new FormData();
        for (let i = 0; i < picked.length; i++) {
          if (isVideoFile(picked[i])) form.append('photos', picked[i], picked[i].name);
          else form.append('photos', await shrink(picked[i]), 'anh' + (i + 1) + '.jpg');
        }
        state.day = await api('/api/quanly/defect/' + d.id + '/photos', {
          method: 'POST', body: form,
          onProgress: videos > 0 ? (f) => toast('Đang tải lên ' + Math.round(f * 100) + '%…') : null
        });
        renderDay();
        const photos = picked.length - videos;
        toast('Đã thêm ' + [photos ? photos + ' ảnh' : '', videos ? videos + ' video' : ''].filter(Boolean).join(' và '));
      });
    };
    box.appendChild(add);
  }

  // Ảnh máy ảnh/điện thoại thường 3–5 MB: thu nhỏ còn cạnh dài 1600px, JPEG (như trang /nhap) trước khi gửi.
  async function shrink(file) {
    const url = URL.createObjectURL(file);
    try {
      const img = await new Promise((resolve, reject) => { const i = new Image(); i.onload = () => resolve(i); i.onerror = reject; i.src = url; });
      const scale = Math.min(1, 1600 / Math.max(img.naturalWidth, img.naturalHeight));
      const canvas = document.createElement('canvas');
      canvas.width = Math.round(img.naturalWidth * scale);
      canvas.height = Math.round(img.naturalHeight * scale);
      canvas.getContext('2d').drawImage(img, 0, 0, canvas.width, canvas.height);
      const blob = await new Promise((resolve) => canvas.toBlob(resolve, 'image/jpeg', 0.82));
      if (!blob) throw new Error();
      return blob;
    } catch {
      throw new Error('Không đọc được ảnh ' + file.name + '.');
    } finally {
      URL.revokeObjectURL(url);
    }
  }

  const photoCache = new Map();
  async function loadPhoto(file) {
    if (photoCache.has(file)) return photoCache.get(file);
    try {
      const res = await api('/api/quanly/defect-photo?file=' + encodeURIComponent(file), { raw: true });
      const url = URL.createObjectURL(await res.blob());
      photoCache.set(file, url);
      return url;
    } catch { return null; }
  }

  function viewPhoto(url, file) {
    if (!url) return;
    const box = document.createElement('div');
    box.className = 'viewer';
    box.innerHTML = '<img alt=""><div class="cap"></div>';
    box.querySelector('img').src = url;
    box.querySelector('.cap').textContent = file + ' · bấm để đóng';
    box.onclick = () => box.remove();
    document.body.appendChild(box);
  }

  // Phát video ngay trên trang (trình duyệt tự tải từng đoạn). Định dạng trình duyệt không phát được (avi, có khi mkv/HEVC) thì cho tải về.
  function viewVideo(file) {
    const url = mediaUrl(file);
    const box = document.createElement('div');
    box.className = 'viewer';
    box.innerHTML = '<video controls autoplay playsinline></video><div class="cap"><span></span> · <a target="_blank" rel="noopener">Tải về</a> · bấm ra ngoài để đóng</div>';
    const video = box.querySelector('video');
    const name = box.querySelector('.cap span');
    name.textContent = file;
    box.querySelector('a').href = url;
    box.querySelector('a').download = file;
    video.onerror = () => { name.textContent = file + ' · trình duyệt này không phát được video, bấm Tải về để xem bằng máy'; video.remove(); };
    video.src = url;
    box.onclick = (ev) => {
      if (ev.target !== box) return;
      video.pause(); video.removeAttribute('src'); video.load();
      box.remove();
    };
    document.body.appendChild(box);
  }

  // ---------- Mục tiêu tháng ----------
  let targetGrid;
  async function loadTargets() {
    const month = ($('targetMonth').value || state.catalog.today.slice(0, 7)) + '-01';
    await busy(null, async () => renderTargets(await api('/api/quanly/targets?month=' + month)));
  }

  function renderTargets(r) {
    const products = state.catalog.products.map((p) => ({ value: p.code, label: p.code + (p.name ? ' · ' + p.name : '') }));
    $('workDays').textContent = 'Ngày làm việc trong tháng: ' + r.workingDays;
    targetGrid = editGrid($('targetTable'), [
      { key: 'productCode', label: 'Mã sản phẩm', type: 'select', options: products },
      { key: 'target', label: 'Mục tiêu tháng', type: 'num', cls: 'm' },
      { key: 'done', label: 'Đã làm', type: 'readonly', span: 'c2' },
      { key: 'rate', label: '% hoàn thành', type: 'readonly', span: 'c2' },
      { key: 'note', label: 'Ghi chú', type: 'text', cls: 'w' }
    ], r.targets.map((t) => Object.assign({}, t, { done: fmt(t.done), rate: rateOf(t.done, t.target) })), (tr, row) => {
      // Tô màu như cột % trên TV: đủ 100% xanh, từ 90% vàng, dưới 90% đỏ; kèm thanh tiến độ.
      const cell = tr.querySelector('td[data-label="% hoàn thành"]');
      if (!cell || row.rate == null) return;
      const cls = row.rate >= 100 ? 'ok' : row.rate >= 90 ? 'low' : 'bad';
      cell.innerHTML = '<div class="rate"><span class="num ' + cls + '">' + Math.round(row.rate) + '%</span>' +
        '<span class="track"><i class="' + cls + '" style="width:' + Math.min(100, row.rate) + '%"></i></span></div>';
    });
  }

  // % hoàn thành của mục tiêu tháng, chưa làm tròn (màu xét theo số thật như TV), rỗng khi chưa đặt mục tiêu.
  const rateOf = (done, target) => !target ? null : (done || 0) * 100 / target;

  async function saveTargets(button) {
    await busy(button, async () => {
      const month = $('targetMonth').value + '-01';
      const targets = targetGrid.values().filter((t) => t.productCode).map((t) => ({ productCode: t.productCode, target: t.target || 0, note: t.note }));
      renderTargets(await api('/api/quanly/targets', { method: 'POST', json: { month, targets } }));
      toast('Đã lưu mục tiêu tháng ' + $('targetMonth').value.split('-').reverse().join('/'));
    });
  }

  // ---------- Danh mục ----------
  const lists = {
    lines: {
      path: 'lines', what: 'chuyền',
      columns: [{ key: 'code', label: 'Mã', cls: 's' }, { key: 'name', label: 'Tên hiện trên TV', cls: 'm' }, { key: 'leader', label: 'Trưởng chuyền', cls: 'm' }, { key: 'active', label: 'Đang dùng', type: 'check' }],
      rows: (c) => c.lines, blank: () => ({ active: true })
    },
    products: {
      path: 'products', what: 'sản phẩm',
      columns: [{ key: 'code', label: 'Mã sản phẩm', cls: 'm' }, { key: 'name', label: 'Tên sản phẩm', cls: 'w' }, { key: 'note', label: 'Ghi chú', cls: 'w' }, { key: 'active', label: 'Đang dùng', type: 'check' }],
      rows: (c) => c.products, blank: () => ({ active: true })
    },
    shifts: {
      path: 'shifts', what: 'ca',
      columns: [{ key: 'code', label: 'Mã ca', cls: 's' }, { key: 'name', label: 'Tên ca', cls: 'm' }, { key: 'periods', label: 'Đợt 1 · Đợt 2 · Đợt 3', type: 'periods' }, { key: 'hours', label: 'Giờ ca', type: 'readonly' }, { key: 'active', label: 'Đang dùng', type: 'check' }],
      rows: (c) => c.shifts, blank: () => ({ active: true })
    },
    reasons: { path: 'reasons', what: 'lý do', columns: [{ key: 'name', label: 'Lý do', cls: 'w' }, { key: 'note', label: 'Ghi chú', cls: 'w' }], rows: (c) => c.reasons, blank: () => ({}) },
    defectTypes: { path: 'defect-types', what: 'loại lỗi', columns: [{ key: 'name', label: 'Loại lỗi', cls: 'w' }, { key: 'note', label: 'Ghi chú', cls: 'w' }], rows: (c) => c.defectTypes, blank: () => ({}) },
    calendar: {
      path: 'calendar', what: 'lịch',
      columns: [{ key: 'date', label: 'Ngày (năm-tháng-ngày)', cls: 'm' }, { key: 'kind', label: 'Loại', type: 'select', options: [{ value: 'Nghỉ', label: 'Nghỉ' }, { value: 'Làm bù', label: 'Làm bù' }] }, { key: 'note', label: 'Ghi chú', cls: 'w' }],
      rows: (c) => c.calendar, blank: () => ({ kind: 'Nghỉ' })
    }
  };

  function renderList(panel) {
    const def = lists[panel.dataset.list];
    const grid = editGrid(panel.querySelector('table'), def.columns, def.rows(state.catalog));
    panel.querySelector('.add').onclick = () => grid.add(def.blank());
    panel.querySelector('.save').onclick = (ev) => busy(ev.target, async () => {
      let rows = grid.values().map((r) => { delete r.hours; return r; });
      if (def.path === 'calendar') {
        rows = rows.filter((r) => r.date);
        if (rows.some((r) => !/^\d{4}-\d{2}-\d{2}$/.test(r.date))) throw new Error('Ngày phải dạng 2026-10-05.');
      }
      state.catalog = await api('/api/quanly/' + def.path, { method: 'POST', json: rows });
      renderList(panel);
      toast('Đã lưu danh sách ' + def.what);
    });
  }

  function renderCatalog() {
    document.querySelectorAll('#tab-catalog .panel').forEach(renderList);
  }

  function renderCalendar() {
    renderList(document.querySelector('#tab-calendar .panel[data-list=calendar]'));
    const c = state.catalog;
    $('displayInfo').textContent = c.displayDateOverride
      ? 'TV đang hiện ngày ' + vn(c.displayDateOverride) + ' (chọn tay). Bấm "Hiện ngày mới nhất" để TV tự theo ngày có số liệu mới nhất.'
      : 'TV đang hiện ngày mới nhất có số liệu' + (c.displayDate ? ': ' + vn(c.displayDate) : '') + '.';
    $('displayDate').value = c.displayDateOverride || c.displayDate || c.today;
  }

  async function setDisplay(button, date) {
    await busy(button, async () => {
      state.catalog = await api('/api/quanly/display-date', { method: 'POST', json: { date } });
      renderCalendar();
      toast(date ? 'TV sẽ hiện ngày ' + vn(date) : 'TV hiện ngày mới nhất');
    });
  }

  // ---------- Xuất / nhập Excel ----------
  async function download(button, query) {
    await busy(button, async () => {
      const res = await api('/api/quanly/export?' + query, { raw: true });
      const name = (/filename\*?=(?:UTF-8'')?"?([^";]+)/i.exec(res.headers.get('Content-Disposition') || '') || [])[1] || 'SanLuong.xlsx';
      const url = URL.createObjectURL(await res.blob());
      const a = document.createElement('a');
      a.href = url;
      a.download = decodeURIComponent(name);
      document.body.appendChild(a);
      a.click();
      a.remove();
      setTimeout(() => URL.revokeObjectURL(url), 10000);
    });
  }

  async function importRead(button) {
    const file = $('importFile').files[0];
    if (!file) return toast('Chọn file Excel trước.', true);
    await busy(button, async () => {
      const form = new FormData();
      form.append('file', file);
      const r = await api('/api/quanly/import', { method: 'POST', body: form });
      const box = $('importResult');
      const ok = r.mismatches === 0;
      box.innerHTML =
        '<div class="msg ' + (ok ? 'ok' : 'warn') + '"><b>' + esc(r.file) + '</b>: ' + r.lines + ' chuyền, ' + r.products + ' mã sản phẩm, ' +
        r.entries + ' dòng nhập liệu' + (r.from ? ' (từ ' + vn(r.from) + ' đến ' + vn(r.to) + ')' : '') + ', ' + r.defects + ' phiếu hàng lỗi.<br>' +
        (!r.hasExcelValues ? 'File chưa được lưu bằng Excel nên không có số để so. Mở file bằng Excel, bấm Lưu rồi chọn lại nếu muốn so số.'
          : ok ? '✓ Đã so ' + r.checked + ' dòng: mục tiêu ngày và sản lượng app tính khớp với file Excel.'
          : '⚠ Có ' + r.mismatches + ' chỗ khác nhau giữa số trong file và số app tính (xem bảng dưới).') + '</div>' +
        (r.warnings.length ? '<p class="small t2">Lưu ý: ' + r.warnings.map(esc).join('<br>') + '</p>' : '') +
        (r.rows.length ? '<div class="scroll"><table class="grid"><thead><tr><th>Ngày</th><th>Chuyền</th><th>MT ngày Excel</th><th>MT ngày app</th><th>SL Excel</th><th>SL app</th></tr></thead><tbody>' +
          r.rows.map((x) => '<tr><td>' + vn(x.date) + '</td><td>' + esc(x.line) + '</td><td class="num">' + fmt(x.excelTarget) + '</td><td class="num">' + fmt(x.appTarget) +
            '</td><td class="num">' + fmt(x.excelActual) + '</td><td class="num">' + fmt(x.appActual) + '</td></tr>').join('') + '</tbody></table></div>' : '') +
        (r.displayDifferences.length ? '<p class="small t2">' + r.displayDifferences.map(esc).join('<br>') + '</p>' : '') +
        '<div class="bar"><button class="btn primary" id="importApply">Xác nhận: thay toàn bộ dữ liệu bằng file này</button></div>';
      box.classList.remove('hidden');
      $('importApply').onclick = (ev) => {
        if (!confirm('Thay toàn bộ dữ liệu trên máy chủ bằng dữ liệu trong file ' + r.file + '? Dữ liệu hiện có được sao lưu trước.')) return;
        busy(ev.target, async () => {
          state.catalog = await api('/api/quanly/import/' + r.id, { method: 'POST' });
          box.innerHTML = '<div class="msg ok">✓ Đã nhập dữ liệu từ ' + esc(r.file) + '. TV đã cập nhật.</div>';
          $('dayDate').value = state.catalog.displayDate || state.catalog.today;
        });
      };
    });
  }

  // ---------- Nhật ký ----------
  async function loadAudit() {
    await busy(null, async () => {
      const rows = await api('/api/quanly/audit');
      $('auditTable').innerHTML = '<thead><tr><th>Lúc</th><th>Người</th><th>Việc</th><th>Trước</th><th>Sau</th></tr></thead><tbody>' +
        rows.map((a) => '<tr><td>' + new Date(a.at).toLocaleString('vi-VN') + '</td><td>' + esc(a.user) + '</td><td>' + esc(a.action) +
          '</td><td class="wrap t2">' + esc(a.before) + '</td><td class="wrap">' + esc(a.after) + '</td></tr>').join('') + '</tbody>';
    });
  }

  // ---------- Gắn sự kiện ----------
  $('loginBtn').onclick = login;
  $('pin').addEventListener('keydown', (e) => { if (e.key === 'Enter') login(); });
  $('who').onclick = () => { if (confirm('Đăng xuất?')) logout(); };
  document.querySelectorAll('#tabs button').forEach((b) => { b.onclick = () => showTab(b.dataset.tab); });
  $('dayDate').onchange = () => loadDay();
  $('dayPrev').onclick = () => loadDay(addDays($('dayDate').value, -1));
  $('dayNext').onclick = () => loadDay(addDays($('dayDate').value, 1));
  $('dayToday').onclick = () => loadDay(state.catalog.today);
  // Ctrl+S (Cmd+S trên Mac): lưu đúng dòng đang nhập (dòng có ô đang được chọn), không mở hộp lưu trang của trình duyệt.
  document.addEventListener('keydown', (ev) => {
    if (!(ev.ctrlKey || ev.metaKey) || ev.altKey || String(ev.key).toLowerCase() !== 's') return;
    ev.preventDefault();
    const tr = document.activeElement && document.activeElement.closest ? document.activeElement.closest('tr') : null;
    const editor = document.activeElement && document.activeElement.closest ? document.activeElement.closest('#videoEditor') : null;
    const save = editor ? editor.querySelector('.save') : tr && tr.querySelector('.save');
    if (save && !save.disabled) save.click();
    else toast('Bấm vào một ô của dòng cần lưu rồi nhấn Ctrl+S.', true);
  });
  $('dayColsBtn').onclick = () => {
    const box = $('dayColsPanel');
    if (box.classList.toggle('hidden')) return;
    renderDayColsPanel();
  };
  $('copyPlan').onclick = (ev) => busy(ev.target, async () => {
    state.day = await api('/api/quanly/copy-plan?date=' + $('dayDate').value, { method: 'POST' });
    renderDay();
    toast('Đã chép kế hoạch cho các chuyền chưa có dòng');
  });
  $('targetMonth').onchange = loadTargets;
  $('addTarget').onclick = () => targetGrid && targetGrid.add({});
  $('saveTargets').onclick = (ev) => saveTargets(ev.target);
  $('setDisplay').onclick = (ev) => setDisplay(ev.target, $('displayDate').value || null);
  $('clearDisplay').onclick = (ev) => setDisplay(ev.target, null);
  $('exportDay').onclick = (ev) => download(ev.target, 'date=' + $('exportDate').value);
  $('exportMonthBtn').onclick = (ev) => download(ev.target, 'month=' + $('exportMonth').value + '-01');
  $('importRead').onclick = (ev) => importRead(ev.target);

  // ---------- Quản lý video (cảnh Video trên TV) ----------
  const COLORS = ['#B91C1C', '#C2410C', '#CA8A04', '#15803D', '#1D4ED8', '#7C3AED', '#0F2447'];
  const video = { data: null, edit: null, file: null, duration: null };
  const videoUrl = (file) => '/api/quanly/video-file?file=' + encodeURIComponent(file) + '&token=' + encodeURIComponent(state.token || '');
  const mmss = (sec) => sec == null ? '' : Math.floor(sec / 60) + ':' + String(Math.round(sec % 60)).padStart(2, '0');
  const mb = (bytes) => bytes == null ? '' : (bytes / 1048576).toFixed(bytes < 10485760 ? 1 : 0).replace('.', ',') + ' MB';
  const dm = (s) => s ? vn(s).slice(0, 5) : '';

  async function loadVideos(selected) {
    video.data = await api('/api/quanly/videos').catch((e) => { toast(e.message, true); return null; });
    if (!video.data) return;
    if (selected !== undefined) openVideo(selected);
    else if (video.edit && video.edit.id) openVideo(video.edit.id);
    renderVideos();
  }

  function screenNames(ids) {
    if (!ids || ids.length === 0) return 'Tất cả TV';
    return ids.map((id) => { const s = video.data.screens.find((x) => x.id === id); return s ? s.name : 'TV' + id; }).join(', ');
  }

  function renderVideos() {
    const d = video.data, t = $('videoTable');
    const missing = d.screens.filter((s) => !s.hasScene).map((s) => s.name);
    $('videoSceneNote').classList.toggle('hidden', missing.length === 0 || d.videos.length === 0);
    $('videoSceneNote').textContent = 'Chưa có cảnh "Video" trong vòng xoay của: ' + missing.join(', ') +
      '. Thêm ở app trên máy chủ (Cài đặt TV → danh sách cảnh) thì video mới lên các TV này.';
    if (d.videos.length === 0) {
      t.innerHTML = '<tr><td class="t2">Chưa có video nào. Bấm "+ Thêm video" để tải video lên.</td></tr>';
      return;
    }
    t.innerHTML = '<thead><tr><th>#</th><th>Video</th><th>Tiêu đề</th><th>Bố cục</th><th>Banner</th><th>Ngày hiện</th><th>Phát</th><th>TV</th><th>Bật</th><th></th></tr></thead><tbody>' +
      d.videos.map((v, i) => {
        const days = !v.from && !v.to ? 'Luôn hiện' : v.from === v.to ? dm(v.from) : (dm(v.from) || '…') + ' – ' + (dm(v.to) || '…');
        const file = v.fileName
          ? '<div class="t2 small">' + esc(v.fileName) + (v.durationSeconds ? ' · ' + mmss(v.durationSeconds) : '') + (v.sizeBytes ? ' · ' + mb(v.sizeBytes) : '') +
            (v.fileMissing ? ' · <span class="bad">mất file</span>' : '') + '</div>'
          : '<div class="small" style="color:var(--near)">Chưa có file video</div>';
        return '<tr data-id="' + v.id + '" class="' + (v.enabled ? '' : 'off') + (video.edit && video.edit.id === v.id ? ' sel' : '') + '">' +
          '<td class="t2 c1" data-label="#">' + (i + 1) + '</td>' +
          '<td class="c1" data-label="Video">' + thumb(v) + '</td>' +
          '<td class="head"><b>' + esc(v.title) + '</b>' + file + '</td>' +
          '<td class="c1" data-label="Bố cục">' + (v.layout === 'B' ? 'B · toàn màn' : 'A · có khung') + '</td>' +
          '<td class="c2 wrap" data-label="Banner">' + (v.banner ? '<span class="swatch" style="background:' + esc(v.bannerColor) + '"></span>' + esc(v.banner) : '<span class="t2">—</span>') + '</td>' +
          '<td class="c1" data-label="Ngày hiện">' + days + '</td>' +
          '<td class="c1" data-label="Phát">' + (v.maxSeconds ? 'Tối đa ' + v.maxSeconds + ' giây' : 'Hết video') + (v.sound ? ' · có tiếng' : '') + '</td>' +
          '<td class="c2" data-label="TV">' + esc(screenNames(v.screens)) + '</td>' +
          '<td class="c1" data-label="Bật"><button class="tg' + (v.enabled ? ' on' : '') + '" data-act="toggle" title="Bật/tắt video trên TV"><i></i></button></td>' +
          '<td class="act"><button class="btn" data-act="up" title="Phát trước"' + (i === 0 ? ' disabled' : '') + '>↑</button> ' +
          '<button class="btn" data-act="down" title="Phát sau"' + (i === d.videos.length - 1 ? ' disabled' : '') + '>↓</button> ' +
          '<button class="btn" data-act="edit">Sửa</button></td></tr>';
      }).join('') + '</tbody>';
  }

  function thumb(v, cls) {
    return v && v.fileName && !v.fileMissing
      ? '<span class="vthumb ' + (cls || '') + '"><video src="' + esc(videoUrl(v.fileName)) + '#t=1" preload="metadata" muted playsinline></video></span>'
      : '<span class="vthumb none ' + (cls || '') + '"></span>';
  }

  $('videoTable').onclick = (ev) => {
    const b = ev.target.closest('button[data-act]'), tr = ev.target.closest('tr[data-id]');
    if (!b || !tr) return;
    const id = Number(tr.dataset.id), v = video.data.videos.find((x) => x.id === id);
    if (b.dataset.act === 'edit') { openVideo(id); renderVideos(); return; }
    if (b.dataset.act === 'up' || b.dataset.act === 'down')
      return busy(b, async () => {
        video.data = await api('/api/quanly/video/' + id + '/move?delta=' + (b.dataset.act === 'up' ? -1 : 1), { method: 'POST' });
        renderVideos();
      });
    if (b.dataset.act === 'toggle')
      return busy(b, async () => {
        video.data = await api('/api/quanly/video', { method: 'POST', json: Object.assign(requestOf(v), { enabled: !v.enabled }) });
        if (video.edit && video.edit.id === id) video.edit.enabled = !v.enabled;
        renderVideos();
        renderVideoEditor();
        toast(v.enabled ? 'Đã tắt video trên TV' : 'Đã bật video trên TV');
      });
  };

  function requestOf(v) {
    return {
      id: v.id || 0, title: v.title, content: v.content, banner: v.banner, bannerColor: v.bannerColor, bannerScroll: !!v.bannerScroll,
      from: v.from || null, to: v.to || null, enabled: v.enabled !== false, maxSeconds: v.maxSeconds || null, sound: !!v.sound,
      screens: v.screens || [], layout: v.layout || 'A'
    };
  }

  function openVideo(id) {
    const v = id ? video.data.videos.find((x) => x.id === id) : null;
    if (id && !v) { video.edit = null; renderVideoEditor(); return; }
    video.edit = v ? JSON.parse(JSON.stringify(v))
      : { id: 0, title: '', content: '', banner: '', bannerColor: COLORS[0], bannerScroll: false, from: null, to: null, enabled: true, maxSeconds: null, sound: false, screens: [], layout: 'A' };
    video.file = null;
    video.duration = null;
    renderVideoEditor();
  }

  $('addVideo').onclick = () => { openVideo(0); renderVideos(); $('videoEditor').scrollIntoView({ behavior: 'smooth' }); $('vTitle').focus(); };

  function renderVideoEditor() {
    const box = $('videoEditor'), v = video.edit;
    box.classList.toggle('hidden', !v);
    if (!v) { box.innerHTML = ''; return; }
    const f = video.file;
    const fileInfo = f
      ? '<b>' + esc(f.name) + '</b><div class="t2 small">' + (video.duration ? mmss(video.duration) + ' · ' : '') + mb(f.size) + ' · sẽ tải lên khi bấm Lưu</div>'
      : v.fileName
        ? '<b>' + esc(v.fileName) + '</b><div class="t2 small">' + [mmss(v.durationSeconds), mb(v.sizeBytes)].filter(Boolean).join(' · ') + (v.fileMissing ? ' · <span class="bad">không tìm thấy file trên máy chủ</span>' : '') + '</div>'
        : '<b>Chưa có file</b><div class="t2 small">Kéo thả video vào đây hoặc bấm "Chọn file…"</div>';
    box.innerHTML = '<h3>' + (v.id ? 'Sửa video #' + v.id : 'Thêm video') + '</h3><div class="ved">' +
      '<div class="f" style="grid-column:1/span 2"><label>File video (MP4, WebM, MOV; tối đa ' + video.data.maxMb + ' MB)</label>' +
      '<div class="drop" id="vDrop">' + (f ? '<span class="vthumb"><video id="vLocal" muted playsinline preload="metadata"></video></span>' : thumb(v)) +
      '<div style="min-width:0">' + fileInfo + '</div><span class="grow"></span>' +
      '<input type="file" id="vFile" accept="video/*" class="hidden"><button class="btn" id="vPick">' + (v.fileName || f ? 'Đổi file…' : 'Chọn file…') + '</button></div>' +
      '<div class="upbar hidden" id="vUp"><i></i></div></div>' +
      '<div class="f"><label for="vTitle">Tiêu đề (hiện trên đầu màn TV)</label><input id="vTitle" maxlength="120" value="' + esc(v.title) + '"></div>' +
      '<div class="f"><label>Ngày hiện</label><div class="row"><input type="date" id="vFrom" value="' + (v.from || '') + '" style="width:auto;flex:1"> đến <input type="date" id="vTo" value="' + (v.to || '') + '" style="width:auto;flex:1"></div><span class="t2 small">Để trống = luôn hiện</span></div>' +
      '<div class="f"><label for="vContent">Nội dung (mỗi dòng 1 ý)</label><textarea id="vContent" rows="4" maxlength="1000">' + esc(v.content || '') + '</textarea></div>' +
      '<div class="f"><label for="vBanner">Banner (dải chữ dưới cùng, để trống = không có)</label><input id="vBanner" maxlength="200" value="' + esc(v.banner || '') + '">' +
      '<div class="row" style="margin-top:6px"><span class="t2 small">Màu</span><span class="colors" id="vColors">' +
      COLORS.map((c) => '<button type="button" data-c="' + c + '" class="' + (c.toLowerCase() === String(v.bannerColor).toLowerCase() ? 'on' : '') + '" style="background:' + c + '"></button>').join('') +
      '</span><label class="chk"><input type="checkbox" id="vScroll"' + (v.bannerScroll ? ' checked' : '') + '> Chữ chạy</label></div></div>' +
      '<div class="f"><label>Bố cục trên TV</label><div class="layouts" id="vLayouts">' +
      '<label class="' + (v.layout !== 'B' ? 'on' : '') + '"><input type="radio" name="vLayout" value="A"' + (v.layout !== 'B' ? ' checked' : '') + '> A · Video + khung nội dung</label>' +
      '<label class="' + (v.layout === 'B' ? 'on' : '') + '"><input type="radio" name="vLayout" value="B"' + (v.layout === 'B' ? ' checked' : '') + '> B · Video toàn màn</label></div></div>' +
      '<div class="f"><label>Chiếu trên</label><div class="chips" id="vScreens"><button type="button" data-s="" class="' + (v.screens.length === 0 ? 'on' : '') + '">Tất cả TV</button>' +
      video.data.screens.map((s) => '<button type="button" data-s="' + esc(s.id) + '" class="' + (v.screens.indexOf(s.id) >= 0 ? 'on' : '') + '">' + esc(s.name) + '</button>').join('') + '</div></div>' +
      '<div class="f"><label>Phát trên TV</label><div class="row"><select id="vMode" style="width:auto;flex:1"><option value="">Hết video rồi chuyển cảnh</option><option value="max"' + (v.maxSeconds ? ' selected' : '') + '>Tối đa … giây</option></select>' +
      '<input id="vMax" type="number" min="5" step="5" style="width:90px' + (v.maxSeconds ? '' : ';display:none') + '" value="' + (v.maxSeconds || 60) + '"></div>' +
      '<div class="row" style="margin-top:6px"><label class="chk"><input type="checkbox" id="vSound"' + (v.sound ? ' checked' : '') + '> Bật tiếng (chỉ TV có loa)</label>' +
      '<label class="chk"><input type="checkbox" id="vEnabled"' + (v.enabled ? ' checked' : '') + '> Bật trên TV</label></div></div>' +
      '<div class="f pv"><label>Xem trước trên TV</label><div class="pvbox" id="vPreview"></div>' +
      '<div class="row" style="margin-top:12px"><button class="btn primary save" id="vSave">Lưu</button><button class="btn" id="vClose">Đóng</button><span class="grow"></span>' +
      (v.id ? '<button class="btn danger" id="vDelete">Xoá video</button>' : '') + '</div></div></div>';

    if (f) { const el = $('vLocal'); el.src = URL.createObjectURL(f) + '#t=1'; }
    const read = () => {
      v.title = $('vTitle').value; v.content = $('vContent').value; v.banner = $('vBanner').value; v.bannerScroll = $('vScroll').checked;
      v.from = $('vFrom').value || null; v.to = $('vTo').value || null; v.sound = $('vSound').checked; v.enabled = $('vEnabled').checked;
      v.maxSeconds = $('vMode').value === 'max' ? Math.max(5, Math.round(num($('vMax').value) || 0)) : null;
      renderPreview();
    };
    box.querySelectorAll('input,textarea,select').forEach((el) => { el.oninput = read; el.onchange = read; });
    $('vMode').onchange = () => { $('vMax').style.display = $('vMode').value === 'max' ? '' : 'none'; read(); };
    $('vColors').onclick = (ev) => {
      const b = ev.target.closest('button[data-c]'); if (!b) return;
      v.bannerColor = b.dataset.c;
      $('vColors').querySelectorAll('button').forEach((x) => x.classList.toggle('on', x === b));
      renderPreview();
    };
    $('vLayouts').onchange = () => {
      v.layout = box.querySelector('input[name=vLayout]:checked').value;
      $('vLayouts').querySelectorAll('label').forEach((l) => l.classList.toggle('on', l.querySelector('input').checked));
      renderPreview();
    };
    $('vScreens').onclick = (ev) => {
      const b = ev.target.closest('button[data-s]'); if (!b) return;
      const id = b.dataset.s;
      if (!id) v.screens = [];
      else if (v.screens.indexOf(id) >= 0) v.screens = v.screens.filter((x) => x !== id);
      else v.screens = v.screens.concat([id]);
      $('vScreens').querySelectorAll('button').forEach((x) => x.classList.toggle('on', x.dataset.s ? v.screens.indexOf(x.dataset.s) >= 0 : v.screens.length === 0));
    };
    $('vPick').onclick = () => $('vFile').click();
    $('vFile').onchange = () => { if ($('vFile').files[0]) pickVideoFile($('vFile').files[0]); };
    const drop = $('vDrop');
    drop.ondragover = (ev) => { ev.preventDefault(); drop.classList.add('over'); };
    drop.ondragleave = () => drop.classList.remove('over');
    drop.ondrop = (ev) => { ev.preventDefault(); drop.classList.remove('over'); if (ev.dataTransfer.files[0]) pickVideoFile(ev.dataTransfer.files[0]); };
    $('vSave').onclick = (ev) => saveVideo(ev.target);
    $('vClose').onclick = () => { video.edit = null; video.file = null; renderVideoEditor(); renderVideos(); };
    if ($('vDelete')) $('vDelete').onclick = (ev) => deleteVideo(ev.target);
    renderPreview();
  }

  // Đọc độ dài video ngay trên máy (trước khi tải lên) để TV biết phát bao lâu.
  function pickVideoFile(file) {
    if (!/^video\//.test(file.type) && !/\.(mp4|m4v|mov|webm|mkv|avi|3gp)$/i.test(file.name)) { toast('Tệp ' + file.name + ' không phải video.', true); return; }
    if (file.size > video.data.maxMb * 1048576) { toast('Video lớn quá ' + video.data.maxMb + ' MB.', true); return; }
    video.file = file;
    video.duration = null;
    const probe = document.createElement('video');
    probe.preload = 'metadata';
    // Chọn file khác trước khi đọc xong file này: bỏ kết quả cũ, không ghi nhầm độ dài.
    probe.onloadedmetadata = () => {
      URL.revokeObjectURL(probe.src);
      if (video.file !== file) return;
      video.duration = isFinite(probe.duration) ? probe.duration : null;
      renderVideoEditor();
    };
    probe.onerror = () => URL.revokeObjectURL(probe.src);
    probe.src = URL.createObjectURL(file);
    if (video.edit && !video.edit.title.trim()) video.edit.title = file.name.replace(/\.[^.]+$/, '').replace(/[_-]+/g, ' ').toUpperCase();
    renderVideoEditor();
  }

  function renderPreview() {
    const v = video.edit, el = $('vPreview');
    if (!el) return;
    const lines = String(v.content || '').split('\n').map((x) => x.trim()).filter(Boolean);
    const src = video.file ? $('vLocal') && $('vLocal').src : v.fileName && !v.fileMissing ? videoUrl(v.fileName) + '#t=1' : '';
    const vid = src ? '<video src="' + esc(src) + '" muted playsinline preload="metadata"></video>' : '';
    const ban = v.banner ? '<div class="pban" style="background:' + esc(v.bannerColor) + '">📣 ' + esc(v.banner) + '</div>' : '';
    el.className = 'pvbox' + (v.layout === 'B' ? ' b' : '');
    el.innerHTML = v.layout === 'B'
      ? '<div class="pvid" style="inset:0;border-radius:0">' + vid + '</div><div class="ph" style="background:linear-gradient(rgba(10,24,48,.9),rgba(10,24,48,0))">' + esc(String(v.title || '').toUpperCase()) + '</div>' +
        (lines.length ? '<div class="pover">' + lines.map(esc).join(' · ') + '</div>' : '') + ban
      : '<div class="ph">' + esc(String(v.title || '').toUpperCase()) + '</div>' +
        '<div class="pvid" style="left:8px;top:30px;width:' + (lines.length ? 256 : 364) + 'px;bottom:' + (v.banner ? 36 : 8) + 'px">' + vid + '</div>' +
        (lines.length ? '<div class="pside" style="left:270px;top:30px;right:8px;bottom:' + (v.banner ? 36 : 8) + 'px"><b>NỘI DUNG</b><br>' + lines.map((x) => '• ' + esc(x)).join('<br>') + '</div>' : '') + ban;
  }

  async function saveVideo(button) {
    const v = video.edit;
    if (!String(v.title || '').trim()) { toast('Chưa nhập tiêu đề.', true); $('vTitle').focus(); return; }
    if (!v.id && !video.file) { toast('Chưa chọn file video.', true); return; }
    await busy(button, async () => {
      let r = await api('/api/quanly/video', { method: 'POST', json: requestOf(v) });
      v.id = r.selected;
      if (video.file) {
        const bar = $('vUp');
        bar.classList.remove('hidden');
        r = await api('/api/quanly/video/' + v.id + '/file' + (video.duration ? '?duration=' + video.duration.toFixed(1) : ''), {
          method: 'POST', body: video.file, onProgress: (p) => { bar.firstChild.style.width = (p * 100).toFixed(1) + '%'; }
        });
        video.file = null;
      }
      video.data = r;
      openVideo(v.id);
      renderVideos();
      toast('Đã lưu video');
    });
  }

  async function deleteVideo(button) {
    const v = video.edit;
    if (!confirm('Xoá video "' + v.title + '"? File video trên máy chủ cũng bị xoá.')) return;
    await busy(button, async () => {
      video.data = await api('/api/quanly/video/' + v.id, { method: 'DELETE' });
      video.edit = null;
      renderVideoEditor();
      renderVideos();
      toast('Đã xoá video');
    });
  }

  if (state.token) start().catch(() => showLogin()); else showLogin();

  // ---------- Cập nhật phần mềm ----------
  let updateTimer = null;
  const fmtTime = (s) => s ? new Date(s).toLocaleString('vi-VN') : 'chưa kiểm tra';

  async function loadUpdate() {
    try { renderUpdate(await api('/api/quanly/update')); } catch (e) { toast(e.message, true); return; }
    // Chưa kiểm tra lần nào từ khi mở app thì kiểm tra luôn.
    if (!state.update.checkedAt && state.update.stage === 'Idle') checkUpdate();
  }

  async function checkUpdate() {
    await busy($('updCheck'), async () => renderUpdate(await api('/api/quanly/update/check', { method: 'POST' })));
  }

  async function installUpdate() {
    const u = state.update;
    if (!u || !u.latest) return;
    if (!confirm('Cài bản ' + u.latest.version + '?\n\nMáy chủ sẽ sao lưu dữ liệu, cài đè rồi tự mở lại app (khoảng 1 phút). TV tạm mất kết nối trong lúc này.')) return;
    await busy($('updInstall'), async () => renderUpdate(await api('/api/quanly/update/install', { method: 'POST' })));
  }

  function renderUpdate(u) {
    state.update = u;
    $('updateDot').classList.toggle('hidden', !u.updateAvailable);
    $('updCurrent').textContent = u.currentVersion;
    $('updLatest').textContent = u.latest ? u.latest.version + (u.latest.publishedAt ? ' (' + new Date(u.latest.publishedAt).toLocaleDateString('vi-VN') + ')' : '') : '…';
    $('updChecked').textContent = fmtTime(u.checkedAt);
    const working = u.stage !== 'Idle';
    const msg = $('updMsg');
    const text = u.error || u.message || '';
    msg.textContent = text;
    msg.className = 'msg' + (u.error ? ' bad' : u.updateAvailable && !working ? ' warn' : working ? '' : ' ok') + (text ? '' : ' hidden');
    $('updProgress').classList.toggle('hidden', u.downloadPercent == null);
    $('updBar').style.width = (u.downloadPercent || 0) + '%';
    $('updPct').textContent = u.downloadPercent == null ? '' : u.downloadPercent + '%';
    $('updCheck').disabled = working;
    $('updInstall').classList.toggle('hidden', !u.updateAvailable);
    $('updInstall').disabled = working;
    if (u.latest) $('updInstall').textContent = 'Tải và cài bản ' + u.latest.version + (u.latest.sizeMb ? ' (' + u.latest.sizeMb + ' MB)' : '');
    $('updNotesBox').classList.toggle('hidden', !u.latest || !u.latest.notes);
    if (u.latest) {
      $('updNotesTitle').textContent = 'Có gì mới trong bản ' + u.latest.version;
      $('updNotes').textContent = u.latest.notes || '';
    }
    // Đang tải hoặc cài: hỏi lại mỗi giây. Khi app tự tắt để cài thì máy chủ ngừng trả lời, đợi nó mở lại.
    clearTimeout(updateTimer);
    if (working && state.tab === 'update') updateTimer = setTimeout(pollUpdate, 1000);
  }

  async function pollUpdate() {
    try {
      const r = await fetch('/api/quanly/update', { headers: { 'X-Entry-Token': state.token || '' }, cache: 'no-store' });
      if (r.ok) return renderUpdate(await r.json());
    } catch { }
    $('updMsg').className = 'msg';
    $('updMsg').textContent = 'Máy chủ đang cài bản mới và khởi động lại. Trang tự tải lại khi máy chủ chạy lại...';
    clearTimeout(updateTimer);
    updateTimer = setTimeout(waitForRestart, 3000);
  }

  async function waitForRestart() {
    try {
      const r = await fetch('/api/info', { cache: 'no-store' });
      if (r.ok) return location.reload();
    } catch { }
    updateTimer = setTimeout(waitForRestart, 3000);
  }

  $('updCheck').onclick = checkUpdate;
  $('updInstall').onclick = installUpdate;
})();
