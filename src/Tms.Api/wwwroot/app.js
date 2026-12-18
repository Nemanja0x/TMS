'use strict';
// Web ekrani za operatera. Bez spoljnih biblioteka; sve ide kroz /api.

const $ = (s, el = document) => el.querySelector(s);
function h(tag, attrs, ...kids) {
  const el = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs || {})) {
    if (v === null || v === undefined || v === false) continue;
    if (k === 'class') el.className = v;
    else if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
    else if (k === 'value') el.value = v;
    else if (k === 'checked' || k === 'disabled' || k === 'selected') el[k] = !!v;
    else el.setAttribute(k, v);
  }
  for (const kid of kids.flat(Infinity)) if (kid !== null && kid !== undefined && kid !== false) el.append(kid.nodeType ? kid : document.createTextNode(String(kid)));
  return el;
}

// ---------- API ----------
async function api(method, path, body) {
  const headers = { 'Content-Type': 'application/json', 'X-Tms-Client': 'web' };
  const res = await fetch('/api' + path, { method, headers, credentials: 'same-origin', body: body === undefined ? undefined : JSON.stringify(body) });
  const text = await res.text();
  let data = null;
  try { data = text ? JSON.parse(text) : null; } catch { data = { error: `Greška ${res.status}` }; }
  if (res.status === 401 && !path.startsWith('/auth/login')) showLogin();
  // Lozinka je istekla ili ju je administrator promenio dok je korisnik radio: otvara se obavezna promena.
  if (res.status === 403 && data?.details?.includes('PASSWORD_CHANGE_REQUIRED') && ME && !ME.mustChangePassword) { ME.mustChangePassword = true; passwordForm(true); }
  if (!res.ok) { const e = new Error(data?.error || `Greška ${res.status}`); e.details = data?.details || []; throw e; }
  return data;
}
function toast(message, details, isError) {
  const t = h('div', { class: 'toast' + (isError ? ' err' : '') }, message, details?.length ? h('ul', {}, details.filter(d => d !== 'OVERRIDE_REQUIRED' && d !== 'PASSWORD_CHANGE_REQUIRED').map(d => h('li', {}, d))) : null);
  $('#toasts').append(t); setTimeout(() => t.remove(), isError ? 9000 : 4000);
}
/** Izvršava akciju, prikazuje grešku i osvežava stranu. */
async function run(fn, okMessage) {
  try { const r = await fn(); if (okMessage) toast(typeof okMessage === 'function' ? okMessage(r) : okMessage); await refresh(); return r; }
  catch (e) { toast(e.message, e.details, true); return undefined; }
}

// ---------- Pomoćne funkcije ----------
let L = { companies: [], materials: [], products: [], persons: [], transportUnits: [], vehicles: [], consists: [], tanks: [], bays: [], arms: [] };
let SYS = { ports: {}, simulation: true };
let ME = null;
const can = p => !!ME?.permissions?.includes(p);
const loadLookups = async () => { L = await api('GET', '/lookups'); };
const byId = (list, id) => list.find(x => x.id === id);
const nm = (list, id) => { const x = byId(list, id); return x ? (x.name ?? x.fullName ?? x.registrationNumber ?? `#${id}`) : (id ? `#${id}` : '–'); };
const fmt = (n, d = 0) => (n === null || n === undefined || n === '') ? '–' : Number(n).toLocaleString('sr-Latn-RS', { maximumFractionDigits: d });
const dt = s => s ? new Date(s).toLocaleString('sr-Latn-RS', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit' }) : '–';
const vehicleLabel = v => { const t = byId(L.transportUnits, v.truckId); return t ? t.registrationNumber : `#${v.id}`; };
const hasType = (c, t) => (c.types || '').split(',').map(x => x.trim()).includes(t);
const ofType = t => L.companies.filter(c => hasType(c, t));
const STATUS = {
  Created: ['Kreirano', ''], InProgress: ['U toku', 'info'], PartiallyLoaded: ['Delimično utovareno', 'warn'], Loaded: ['Utovareno', 'ok'], Processed: ['Obrađeno', 'ok'],
  Error: ['Greška', 'bad'], Cancelled: ['Poništeno', 'bad'], Waiting: ['Čeka', 'warn'], Called: ['Pozvan', 'ok'], Entered: ['Ušao', 'info'], AtBay: ['Na ostrvu', 'info'],
  Loading: ['Utovar u toku', 'info'], DocumentsIssued: ['Dokumenta izdata', 'ok'], Completed: ['Završeno', 'ok'], Pending: ['Čeka', ''], Active: ['Toči se', 'info'],
  Partial: ['Delimično', 'warn'], Done: ['Gotovo', 'ok'], Valid: ['Važeći', 'ok'], Sent: ['Poslato', 'ok'], Failed: ['Neuspelo', 'bad']
};
const pill = s => h('span', { class: 'pill ' + (STATUS[s]?.[1] || '') }, STATUS[s]?.[0] || s);
function table(cols, rows, rowClass) {
  if (!rows.length) return h('div', { class: 'empty' }, 'Nema podataka.');
  return h('div', { class: 'scroll' }, h('table', {},
    h('thead', {}, h('tr', {}, cols.map(c => h('th', { class: c.num ? 'num' : null }, c.t)))),
    h('tbody', {}, rows.map(r => h('tr', { class: rowClass ? rowClass(r) : null }, cols.map(c => h('td', { class: c.num ? 'num' : null }, c.v(r))))))));
}
const btn = (label, onclick, cls) => h('button', { class: cls || '', onclick, type: 'button' }, label);
function modal(...content) { $('#modal-body').replaceChildren(h('div', {}, ...content)); $('#modal').classList.remove('hidden'); }
let onModalClose = null;      // šta sledi ako se dijalog zatvori bez završene radnje (obavezna promena lozinke: nazad na prijavu)
function closeModal() { $('#modal').classList.add('hidden'); modalRefresh = null; const then = onModalClose; onModalClose = null; then?.(); }
let modalRefresh = null;

/** Formular iz opisa polja. type: text | number | select | check | date | json | multi */
function form(fields, initial, onSubmit, submitLabel = 'Sačuvaj') {
  const inputs = {};
  const f = h('form', { class: 'f', onsubmit: async ev => {
    ev.preventDefault();
    const out = { ...initial };
    try {
      for (const fd of fields) {
        const el = inputs[fd.k];
        if (fd.type === 'check') out[fd.k] = el.checked;
        else if (fd.type === 'number') out[fd.k] = el.value === '' ? (fd.nullable ? null : 0) : Number(el.value);
        else if (fd.type === 'select') out[fd.k] = el.value === '' ? null : (fd.raw ? el.value : Number(el.value));
        else if (fd.type === 'json') out[fd.k] = JSON.parse(el.value || '[]');
        else if (fd.type === 'multi') out[fd.k] = [...el.selectedOptions].map(o => o.value).join(', ') || 'None';
        else if (fd.type === 'date') out[fd.k] = el.value ? new Date(el.value).toISOString() : null;
        else out[fd.k] = el.value === '' ? null : el.value;
      }
    } catch (e) { toast('Neispravan unos: ' + e.message, null, true); return; }
    await onSubmit(out);
  } });
  for (const fd of fields) {
    const v = initial?.[fd.k];
    let el;
    if (fd.type === 'select') el = h('select', {}, fd.required ? null : h('option', { value: '' }, '–'), fd.options().map(o => h('option', { value: o[0], selected: String(o[0]) === String(v) }, o[1])));
    else if (fd.type === 'multi') { const cur = (v || '').split(',').map(x => x.trim()); el = h('select', { multiple: 'multiple', size: fd.options.length }, fd.options.map(o => h('option', { value: o[0], selected: cur.includes(o[0]) }, o[1]))); }
    else if (fd.type === 'check') el = h('input', { type: 'checkbox', checked: !!v });
    else if (fd.type === 'json') el = h('textarea', { spellcheck: 'false' }, JSON.stringify(v ?? [], null, 1));
    else if (fd.type === 'date') el = h('input', { type: 'datetime-local', value: v ? new Date(new Date(v).getTime() - new Date().getTimezoneOffset() * 60000).toISOString().slice(0, 16) : '' });
    else el = h('input', { type: fd.type === 'number' ? 'number' : fd.type === 'password' ? 'password' : 'text', step: 'any', value: v ?? '', autocomplete: fd.type === 'password' ? 'new-password' : null });
    inputs[fd.k] = el;
    f.append(fd.type === 'check' ? h('label', { class: 'check' }, el, fd.label) : h('label', { class: fd.type === 'json' || fd.wide ? 'wide' : null }, fd.label, el, fd.hint ? h('span', { class: 'muted' }, ' ' + fd.hint) : null));
  }
  f.append(h('div', { class: 'wide row' }, h('button', { class: 'primary', type: 'submit' }, submitLabel)));
  return f;
}
/** Tabela za unos redova (segmenti naloga). */
function rowsEditor(fields, rows) {
  const state = rows;
  const body = h('tbody');
  const draw = () => body.replaceChildren(...state.map((r, i) => h('tr', {}, fields.map(fd => {
    const el = fd.options
      ? h('select', { class: 'in', onchange: e => { r[fd.k] = e.target.value === '' ? null : Number(e.target.value); fd.onpick?.(r); draw(); } }, h('option', { value: '' }, '–'), fd.options().map(o => h('option', { value: o[0], selected: o[0] === r[fd.k] }, o[1])))
      : h('input', { class: 'in', type: 'number', step: 'any', value: r[fd.k] ?? '', oninput: e => { r[fd.k] = e.target.value === '' ? null : Number(e.target.value); } });
    return h('td', {}, el);
  }), h('td', {}, btn('×', () => { state.splice(i, 1); draw(); }, 'small')))));
  draw();
  return h('div', {}, h('div', { class: 'scroll' }, h('table', {}, h('thead', {}, h('tr', {}, fields.map(fd => h('th', {}, fd.label)), h('th', {}, ''))), body)),
    h('div', { class: 'row', style: 'margin-top:8px' }, btn('+ Dodaj segment', () => { state.push({ compartmentNo: state.length + 1 }); draw(); }, 'small')));
}

// ---------- Strane ----------
const pages = {};
let current = 'pregled', timer = null;

pages.pregled = { title: 'Pregled pretakališta', live: true, async render() {
  const [arms, q, sim] = await Promise.all([api('GET', '/loading/arms'), api('GET', '/queue'), SYS.simulation ? api('GET', '/sim') : null]);
  const lights = Object.fromEntries((sim?.lights || []).map(l => [l.bayId, l]));
  const bayCard = b => {
    const here = q.entries.filter(e => e.entry.bayId === b.id && !['Waiting'].includes(e.entry.status));
    return h('div', { class: 'card bay' },
      h('h2', {}, h('span', {}, `${b.name} `, h('span', { class: 'muted' }, b.station)),
        lights[b.id] && b.kind === 'TruckLoading' ? h('span', { class: 'lights' }, h('span', {}, h('i', { class: 'light ' + lights[b.id].entry }), 'ulaz'), h('span', {}, h('i', { class: 'light ' + lights[b.id].exit }), 'izlaz')) : null),
      here.length ? here.map(e => h('div', { class: 'row' }, h('strong', {}, e.registration), pill(e.entry.status), h('span', { class: 'muted' }, e.shipmentNumber))) : h('div', { class: 'muted' }, ({ TruckLoading: 'Slobodno', TruckUnloading: 'Istovarno mesto', RailLoading: 'Utovar vagon cisterni', RailUnloading: 'Istovar vagon cisterni' })[b.kind]),
      arms.filter(a => a.arm.bayId === b.id).map(a => {
        const pct = a.live ? Math.min(100, Math.round(a.live.loadedQuantity / Math.max(1, a.live.presetQuantity) * 100)) : 0;
        return h('div', { class: 'arm' },
          h('span', {}, h('strong', {}, a.arm.name), ' ', h('span', { class: 'muted' }, a.arm.productId ? nm(L.products, a.arm.productId) : (a.arm.materialId ? nm(L.materials, a.arm.materialId) : 'sva roba'))),
          h('span', { class: 'muted' }, a.live ? `${fmt(a.live.loadedQuantity)} / ${fmt(a.live.presetQuantity)} L` : (a.arm.active && a.arm.recipeActive && a.arm.controllerActive ? 'spremna' : 'isključena')),
          a.live ? h('div', { class: 'bar' }, h('i', { style: `width:${pct}%` })) : null,
          a.live ? h('div', { class: 'row' }, btn('Prekini', () => run(() => api('POST', '/loading/abort', { armId: a.arm.id, reason: 'operater' }), 'Poslat prekid.'), 'small danger')) : null);
      }));
  };
  const waiting = q.entries.filter(e => e.entry.status === 'Waiting');
  return h('div', {},
    h('div', { class: 'grid g4' }, L.bays.map(bayCard)),
    h('div', { class: 'card' }, h('h2', {}, `Čekaju na poziv (${waiting.length})`),
      table([{ t: 'Red. br.', v: e => e.entry.queueNumber }, { t: 'Vozilo', v: e => e.registration }, { t: 'Nalog', v: e => e.shipmentNumber }, { t: 'Razlog čekanja', v: e => e.entry.waitingReason || '–' }], waiting)));
} };

// ----- Nalozi -----
let shipmentTab = 'TruckLoading';
const SHIP_TABS = [['TruckLoading', 'Utovar autocisterni'], ['TruckReceipt', 'Prijem (istovar AC)'], ['Return', 'Povraćaj robe'], ['RailLoading', 'Utovar vagon cisterni'], ['RailReceipt', 'Istovar vagon cisterni']];
pages.nalozi = { title: 'Nalozi', async render() {
  const list = await api('GET', '/shipments?type=' + shipmentTab);
  $('#actions').replaceChildren(btn('+ Novi nalog', () => shipmentForm(shipmentTab), 'primary'));
  return h('div', {},
    h('div', { class: 'tabs' }, SHIP_TABS.map(([k, t]) => btn(t, () => { shipmentTab = k; refresh(); }, k === shipmentTab ? 'on' : ''))),
    h('div', { class: 'card' }, table([
      { t: 'Broj', v: r => h('a', { href: '#', onclick: e => { e.preventDefault(); shipmentDetail(r.shipment.id); } }, r.shipment.number) },
      { t: 'ERP', v: r => r.shipment.externalId || '–' }, { t: 'Status', v: r => pill(r.shipment.status) }, { t: 'Vozilo', v: r => r.registration }, { t: 'Vozač', v: r => r.driver },
      { t: 'Prevoznik', v: r => r.carrier },
      { t: 'Roba', v: r => [...new Set(r.shipment.segments.filter(s => !s.isControl).map(s => s.productId ? nm(L.products, s.productId) : nm(L.materials, s.materialId)))].join(', ') },
      { t: 'Naručeno L15', num: true, v: r => fmt(r.shipment.segments.filter(s => !s.isControl).reduce((a, s) => a + s.orderedQuantity, 0)) },
      { t: 'Realizovano L15', num: true, v: r => fmt(r.shipment.segments.filter(s => !s.isControl).reduce((a, s) => a + s.loadedQuantity, 0)) },
      { t: '', v: r => btn('Otvori', () => shipmentDetail(r.shipment.id), 'small') }], list)));
} };

async function shipmentForm(type) {
  const orders = await api('GET', '/orders?type=' + (['TruckReceipt', 'RailReceipt'].includes(type) ? 'Purchase' : 'Sales'));
  const openOrders = orders.filter(o => ['Created', 'InProgress'].includes(o.status));
  const orderLabel = o => `#${o.id} ${o.externalId || ''} · ${nm(L.companies, o.partnerId)} · ${o.productId ? nm(L.products, o.productId) : nm(L.materials, o.materialId)} · ${fmt(o.quantity)} L${o.exactQuantity ? ' · VIP' : ''}`;
  const segments = [{ compartmentNo: 1 }];
  const vehicles = () => L.vehicles.map(v => [v.id, `${vehicleLabel(v)} (${nm(L.companies, v.carrierId)})`]);
  const drivers = () => L.persons.filter(p => p.type === 'TruckDriver').map(p => [p.id, `${p.firstName} ${p.lastName}`]);
  let fields, segFields, initial = { type, segments };
  if (type === 'TruckLoading') {
    fields = [{ k: 'carrierId', label: 'Prevoznik *', type: 'select', options: () => ofType('Carrier').map(c => [c.id, c.name]) }, { k: 'vehicleId', label: 'Vozilo *', type: 'select', options: vehicles },
      { k: 'driverId', label: 'Vozač', type: 'select', options: drivers }, { k: 'validTo', label: 'Važi do', type: 'date' }, { k: 'note', label: 'Napomena', wide: true }];
    segFields = [{ k: 'compartmentNo', label: 'Komora' }, { k: 'orderId', label: 'Prodajna porudžbina', options: () => openOrders.map(o => [o.id, orderLabel(o)]), onpick: r => { r.orderedQuantity ??= byId(openOrders, r.orderId)?.quantity; } }, { k: 'orderedQuantity', label: 'Količina L15' }];
  } else if (type === 'RailLoading' || type === 'RailReceipt') {
    const receipt = type === 'RailReceipt';
    const wagons = () => L.transportUnits.filter(u => u.kind === 'Wagon').map(u => [u.id, u.registrationNumber]);
    const tankOptions = () => L.tanks.map(t => [t.id, `${t.name} · ${nm(L.materials, t.materialId)}`]);
    fields = [{ k: 'consistId', label: 'Kompozicija *', type: 'select', options: () => L.consists.map(c => [c.id, `${c.name} (${c.wagons.length} VC)`]) },
      ...(receipt ? [{ k: 'supplierDocumentNumber', label: 'Broj otpremnice isporučioca' }, { k: 'internalNumber', label: 'Broj prijema' }] : []), { k: 'note', label: 'Napomena', wide: true }];
    segFields = [{ k: 'wagonId', label: 'Vagon (jedan segment = jedan vagon)', options: wagons }, { k: 'orderId', label: receipt ? 'Porudžbenica' : 'Prodajna porudžbina', options: () => openOrders.map(o => [o.id, orderLabel(o)]) },
      { k: 'orderedQuantity', label: receipt ? 'Deklarisano L15' : 'Količina L15' },
      ...(receipt ? [{ k: 'declaredMassKg', label: 'Deklarisano neto kg' }, { k: 'declaredDensity', label: 'Gustina kg/m3' }, { k: 'tankId', label: 'Prijemni rezervoar', options: tankOptions }] : [])];
  } else if (type === 'TruckReceipt') {
    fields = [{ k: 'carrierId', label: 'Prevoznik *', type: 'select', options: () => ofType('Carrier').map(c => [c.id, c.name]) }, { k: 'vehicleId', label: 'Vozilo *', type: 'select', options: vehicles },
      { k: 'driverId', label: 'Vozač', type: 'select', options: drivers }, { k: 'supplierDocumentNumber', label: 'Broj otpremnice isporučioca' }, { k: 'internalNumber', label: 'Interni broj prijema' }, { k: 'note', label: 'Napomena', wide: true }];
    segFields = [{ k: 'compartmentNo', label: 'Komora' }, { k: 'orderId', label: 'Porudžbenica', options: () => openOrders.map(o => [o.id, orderLabel(o)]), onpick: r => { r.orderedQuantity ??= byId(openOrders, r.orderId)?.quantity; } },
      { k: 'orderedQuantity', label: 'Deklarisano L15' }, { k: 'declaredMassKg', label: 'Deklarisana masa kg' }, { k: 'declaredDensity', label: 'Gustina kg/m3' }, { k: 'tankId', label: 'Prijemni rezervoar', options: () => L.tanks.map(t => [t.id, `${t.name} · ${nm(L.materials, t.materialId)}`]) }];
  } else {
    const loads = (await api('GET', '/shipments?type=TruckLoading')).filter(r => ['PartiallyLoaded', 'Loaded', 'Processed', 'Error'].includes(r.shipment.status));
    initial.returnCase = 'LoadedGoods';
    fields = [{ k: 'returnCase', label: 'Slučaj *', type: 'select', raw: true, required: true, options: () => [['LoadedGoods', 'Povraćaj utovarene robe'], ['Calibration', 'Baždarenje mernog sistema']] },
      { k: 'internalNumber', label: 'Interni broj povraćaja *' }, { k: 'originalShipmentId', label: 'Nalog za utovar (povraćaj robe)', type: 'select', options: () => loads.map(r => [r.shipment.id, `${r.shipment.number} · ${r.registration}`]) },
      { k: 'vehicleText', label: 'Vozilo (baždarenje)', hint: 'npr. baždarna cisterna' }, { k: 'note', label: 'Napomena', wide: true }];
    segFields = [{ k: 'compartmentNo', label: 'Komora' }, { k: 'materialId', label: 'Vrsta robe', options: () => L.materials.map(m => [m.id, m.name]) }, { k: 'orderedQuantity', label: 'Količina L15' },
      { k: 'tankId', label: 'Prijemni rezervoar', options: () => L.tanks.map(t => [t.id, `${t.name} · ${nm(L.materials, t.materialId)}`]) }];
  }
  const editor = rowsEditor(segFields, segments);
  const f = form(fields, initial, async out => {
    out.segments = segments.filter(s => s.orderedQuantity).map(s => ({ ...s, compartmentNo: s.compartmentNo || 1 }));
    const created = await run(() => api('POST', '/shipments', out), r => `Kreiran nalog ${r.number}.`);
    if (created) closeModal();
  }, 'Kreiraj nalog');
  f.lastChild.before(h('div', { class: 'wide' }, h('h3', {}, 'Segmenti'), editor));
  modal(h('h2', {}, 'Novi nalog – ' + SHIP_TABS.find(t => t[0] === type)[1]), f);
}

async function shipmentDetail(id) {
  modalRefresh = () => shipmentDetail(id);
  const d = await api('GET', '/shipments/' + id);
  const s = d.shipment, isRail = s.type === 'RailLoading' || s.type === 'RailReceipt', isLoad = s.type === 'TruckLoading' || s.type === 'RailLoading';
  const rail = isRail ? await api('GET', `/rail/${id}/summary`) : null;
  const act = (label, fn, cls) => btn(label, () => run(fn).then(() => modalRefresh && shipmentDetail(id)), cls);
  const status = t => act(STATUS[t][0], () => api('POST', `/shipments/${id}/status`, { status: t }), 'small');
  const manual = ({ Created: ['Cancelled'], InProgress: ['Created'], PartiallyLoaded: ['Created', 'Loaded'], Loaded: ['PartiallyLoaded', 'Processed'], Processed: ['Loaded'], Error: ['PartiallyLoaded'] }[s.status] || [])
    .filter(t => s.type === 'TruckLoading' || (t !== 'Processed' && s.status !== 'Processed'));
  const unloadArms = L.arms.filter(a => byId(L.bays, a.bayId)?.kind === 'TruckUnloading');
  const actions = [];
  if (isLoad && !isRail && ['Created', 'PartiallyLoaded'].includes(s.status) && !d.queue) actions.push(act('Dodaj u red', () => api('POST', `/shipments/${id}/enqueue`, { priority: false }), 'primary'), act('Dodaj prioritetno', () => api('POST', `/shipments/${id}/enqueue`, { priority: true })));
  if (!isLoad && !isRail && ['Created', 'PartiallyLoaded'].includes(s.status)) {
    actions.push(btn('Unesi interni broj i VSPO', async () => {
      const n = prompt(s.type === 'Return' ? 'Interni broj povraćaja:' : 'Interni broj prijema:', s.internalNumber || ''); if (n === null) return;
      const v = prompt('VSPO (vođa smene):', s.shiftLeader || '') ?? '';
      await run(() => api('POST', `/receipts/${id}/details`, { internalNumber: n, shiftLeader: v, grossKg: s.grossWeighedKg, tareKg: s.tareWeighedKg })); shipmentDetail(id);
    }));
    for (const seg of s.segments.filter(x => x.status !== 'Done')) {
      const sel = h('select', { class: 'in', style: 'width:auto' }, unloadArms.filter(a => !a.materialId || a.materialId === seg.materialId).map(a => h('option', { value: a.id }, a.name)));
      actions.push(h('span', { class: 'row' }, sel, btn(`Pokreni istovar (segment ${seg.number})`, async () => {
        const start = reason => api('POST', `/receipts/${id}/start`, { segmentNumber: seg.number, armId: Number(sel.value), tankId: seg.tankId, overrideReason: reason });
        try { await start(null); toast('Istovar pokrenut.'); }
        catch (e) {
          if (!e.details.includes('OVERRIDE_REQUIRED')) { toast(e.message, e.details, true); return; }
          const reason = prompt(e.message + '\n\nRazlog premošćenja:'); if (!reason) return;
          await run(() => start(reason), 'Blokada premošćena; istovar pokrenut.');
        }
        refresh(); shipmentDetail(id);
      }, 'primary')));
    }
  }
  if (!isLoad && !isRail && ['Loaded', 'PartiallyLoaded'].includes(s.status)) actions.push(act('Preuzmi završne mere rezervoara', () => api('POST', `/receipts/${id}/final-measurement`)));
  if (s.type === 'TruckReceipt' && s.status === 'Loaded') {
    actions.push(btn('Unesi vagu (bruto/tara)', async () => { const g = prompt('BRUTO kg:', s.grossWeighedKg ?? ''); if (g === null) return; const t = prompt('TARA kg:', s.tareWeighedKg ?? ''); if (t === null) return;
      await run(() => api('POST', `/receipts/${id}/details`, { grossKg: g === '' ? null : Number(g), tareKg: t === '' ? null : Number(t) })); shipmentDetail(id); }));
    actions.push(act('Knjiži po deklarisanoj količini', () => api('POST', `/receipts/${id}/post`, { mode: 'Declared' }), 'primary'));
    actions.push(act('Knjiži bez slanja u ERP', () => api('POST', `/receipts/${id}/post`, { mode: 'Declared', skipErp: true })));
    actions.push(btn('Knjiži po reklamaciji', async () => { const v = prompt('Zapremina L15 za knjiženje:'); if (!v) return; const m = prompt('Masa kg za knjiženje:'); if (!m) return;
      await run(() => api('POST', `/receipts/${id}/post`, { mode: 'Claim', volumeL15: Number(v), massKg: Number(m) })); shipmentDetail(id); }));
  }
  if (s.type === 'Return' && s.status === 'Loaded') {
    const re = !!s.originalShipmentId;
    actions.push(act('Zaključi: storno razduženja', () => api('POST', `/returns/${id}/settle`, { reverseStock: true, requeueOriginal: false }), 'primary'));
    actions.push(act('Zaključi: bez promene stanja', () => api('POST', `/returns/${id}/settle`, { reverseStock: false, requeueOriginal: false })));
    if (re) actions.push(act('Storno + ponovni utovar po prioritetu', () => api('POST', `/returns/${id}/settle`, { reverseStock: true, requeueOriginal: true })));
  }
  const meas = m => m ? `${fmt(m.volumeL)} L · ${fmt(m.levelMm)} mm · ${fmt(m.temperatureC, 1)} °C` : '–';
  modal(
    h('h2', {}, `Nalog ${s.number} `, pill(s.status)),
    s.errorText ? h('div', { class: 'pill bad' }, s.errorText) : null,
    h('dl', { class: 'kv' },
      h('dt', {}, 'Vozilo / vozač'), h('dd', {}, `${d.registration} · ${d.driver}`), h('dt', {}, 'Prevoznik'), h('dd', {}, d.carrier), h('dt', {}, 'ERP broj'), h('dd', {}, s.externalId || '–'),
      d.queue ? [h('dt', {}, 'Red čekanja'), h('dd', {}, `red. br. ${d.queue.queueNumber} · `, pill(d.queue.status), d.queue.bayId ? ` · ostrvo ${nm(L.bays, d.queue.bayId)}` : '')] : null,
      !isLoad ? [h('dt', {}, 'Interni broj'), h('dd', {}, s.internalNumber || '–'), h('dt', {}, 'Početne mere'), h('dd', {}, meas(s.startMeasurement)), h('dt', {}, 'Završne mere'), h('dd', {}, meas(s.endMeasurement)),
        h('dt', {}, 'Kontrolna količina'), h('dd', {}, d.controlQuantityL === null ? '–' : fmt(d.controlQuantityL) + ' L'),
        d.comparison ? [h('dt', {}, 'Merilo / deklarisano'), h('dd', {}, devText(d.comparison.meter), ` · dozvoljeno ${fmt(d.comparison.allowedL15, 1)} L15 (${d.comparison.allowedPercent} %)`)] : null,
        h('dt', {}, 'Knjiženje'), h('dd', {}, s.posting === 'NotPosted' ? (s.type === 'Return' && s.status === 'Processed' ? (s.stockReversed ? 'storno razduženja' : 'bez promene stanja') : '–') : `${s.posting === 'Claim' ? 'reklamacija' : 'deklarisano'} · ${fmt(s.bookedVolumeL15)} L15 · ${fmt(s.bookedMassKg)} kg`)] : null,
      s.note ? [h('dt', {}, 'Napomena'), h('dd', {}, s.note)] : null),
    h('div', { class: 'row', style: 'margin:14px 0' }, actions, manual.length ? h('span', { class: 'muted' }, 'Ručno u status:') : null, manual.map(status),
      s.status === 'Created' && !d.queue ? act('Obriši', async () => { await api('DELETE', '/shipments/' + id); closeModal(); }, 'small danger') : null),
    isRail ? railPanel(s, rail, id, act) : null,
    h('h3', {}, 'Segmenti'),
    table([{ t: 'Br.', v: x => x.number + (x.isControl ? ' (kontrolni)' : '') }, { t: 'Komora', v: x => x.compartmentNo }, { t: 'Roba', v: x => x.productId ? nm(L.products, x.productId) : nm(L.materials, x.materialId) },
      { t: isLoad ? 'Kupac' : 'Dobavljač', v: x => x.isControl ? '–' : nm(L.companies, x.partnerId) + (x.exactQuantity ? ' · VIP' : '') }, { t: 'Naručeno L15', num: true, v: x => fmt(x.orderedQuantity) },
      { t: 'Realizovano L15', num: true, v: x => fmt(x.loadedQuantity) }, { t: 'Masa kg', num: true, v: x => fmt(x.loadedMassKg) }, { t: 'Ruka / mesto', v: x => x.armId ? nm(L.arms, x.armId) : '–' },
      { t: 'Rezervoar', v: x => x.tankId ? nm(L.tanks, x.tankId) : '–' }, { t: 'Status', v: x => pill(x.status) }], [...s.segments].sort((a, b) => a.compartmentNo - b.compartmentNo || a.number - b.number), x => x.isControl ? 'control' : null),
    h('h3', {}, 'Transakcije'),
    table([{ t: 'Referenca', v: t => t.reference }, { t: 'Seg.', v: t => t.segmentNumber }, { t: 'L15', num: true, v: t => fmt(t.netVolumeL15) }, { t: 'L', num: true, v: t => fmt(t.grossVolumeL) }, { t: 'kg', num: true, v: t => fmt(t.massKg) },
      { t: '°C', num: true, v: t => fmt(t.temperatureC, 1) }, { t: 'Kraj', v: t => dt(t.endedUtc) },
      { t: 'Sublot', v: t => t.draws.map(x => `#${x.sublotId}: ${fmt(x.quantity, 1)}`).join('; ') + (t.unassigned.length ? ' · NEDODELJENO' : '') || (t.createdSublotId ? `novi #${t.createdSublotId}` : '–') },
      { t: 'Napomena', v: t => [t.manual ? 'ručni unos' : null, t.measurementValid ? null : 'merenje nevalidno', t.completedNormally ? null : 'prekinuto', t.reversed ? 'PONIŠTENA' : null].filter(Boolean).join(', ') || '–' },
      { t: '', v: t => t.reversed || s.status === 'Processed' ? '' : act('Poništi', () => api('DELETE', '/transactions/' + t.id), 'small danger') }], d.transactions, t => t.reversed ? 'dim' : null),
    h('h3', {}, 'Dokumenti'),
    d.documents.length ? h('div', { class: 'row' }, d.documents.map(x => h('a', { class: 'btn', href: `/api/documents/${x.id}/html`, target: '_blank', rel: 'noopener' }, x.title + (x.printed ? ' ✓' : '')))) : h('div', { class: 'empty' }, 'Nema dokumenata.'),
    d.erp.length ? [h('h3', {}, 'ERP poruke'), table([{ t: 'Vrsta', v: p => p.kind }, { t: 'Status', v: p => pill(p.status) }, { t: 'Greška', v: p => p.error || '–' },
      { t: '', v: p => p.status === 'Failed' ? act('Pošalji ponovo', () => api('POST', `/erp/postings/${p.id}/retry`), 'small') : '' }], d.erp)] : null,
    h('h3', {}, 'Dnevnik naloga'),
    table([{ t: 'Vreme', v: l => dt(l.atUtc) }, { t: 'Događaj', v: l => l.message }, { t: 'Operater', v: l => l.operator || '–' }], d.log));
}

/** Razlika izmerenog i deklarisanog; crveno ako prelazi dozvoljeno odstupanje. */
const devText = d => d?.diffL15 === null || d?.diffL15 === undefined ? '–' : h('span', { class: d.exceedsAllowed ? 'pill bad' : 'pill ok' }, `razlika ${fmt(d.diffL15, 1)} L15${d.diffKg === null ? '' : ' / ' + fmt(d.diffKg) + ' kg'} (${fmt(d.percent, 2)} %)`);

/** Železnički nalog: vaganja, pretakanje, tri merenja, reklamacije i obračun. */
function railPanel(s, rail, id, act) {
  const loading = s.type === 'RailLoading', open = !['Processed', 'Cancelled'].includes(s.status);
  const num = (label, def) => { const v = prompt(label, def ?? ''); return v === null || v === '' ? null : Number(v.replace(',', '.')); };
  const arms = kind => L.arms.filter(a => byId(L.bays, a.bayId)?.kind === kind);
  const weigh = (w, kind) => act(kind === 'Tare' ? 'Vaga: tara' : 'Vaga: bruto', async () => {
    const first = loading ? kind === 'Tare' : kind === 'Gross';
    let track = null, place = null;
    if (first) { const p = prompt(`Pozicija vagona ${w.wagon} na pretakalištu (kolosek/mesto, npr. 1/3):`, w.position || `1/${w.sequence}`); if (p === null) throw new Error('Vaganje otkazano.'); [track, place] = p.split('/').map(Number); }
    return api('POST', `/rail/${id}/weigh`, { segmentNumber: w.segmentNumber, kind, track, place });
  }, 'small');
  const control = s.segments.find(x => x.isControl);
  const unloadArms = arms('RailUnloading').filter(a => !a.materialId || a.materialId === control?.materialId);
  const unloadSel = h('select', { class: 'in', style: 'width:auto' }, unloadArms.map(a => h('option', { value: a.id }, a.name)));
  const top = [];
  if (open && !loading && !s.internalNumber) top.push(act('Unesi broj prijema', async () => { const n = prompt('Broj prijema:'); if (!n) throw new Error('Broj prijema nije unet.'); return api('POST', `/receipts/${id}/details`, { internalNumber: n }); }));
  if (open && !loading && control && ['Pending', 'Partial'].includes(control.status)) top.push(h('span', { class: 'row' }, unloadSel, btn(`Pokreni istovar kompozicije (zbirni segment ${control.number})`, async () => {
    const start = reason => api('POST', `/rail/${id}/start-unloading`, { segmentNumber: control.number, armId: Number(unloadSel.value), overrideReason: reason });
    try { await start(null); toast('Istovar pokrenut.'); }
    catch (e) { if (!e.details.includes('OVERRIDE_REQUIRED')) return toast(e.message, e.details, true); const r = prompt(e.message + '\n\nRazlog premošćenja:'); if (!r) return; await run(() => start(r), 'Blokada premošćena.'); }
    refresh(); shipmentDetail(id);
  }, 'primary')));
  if (open && s.measuredTankId) top.push(act('Preuzmi završne mere rezervoara', () => api('POST', `/rail/${id}/final-measurement`)));
  if (open) top.push(act('Laboratorijska gustina', async () => { const v = num('Gustina na 15 °C (kg/m3); prazno briše unos:', s.labDensity15); return api('POST', `/rail/${id}/density`, { density15: v }); }));
  if (s.status === 'Loaded') top.push(act('Obračun i knjiženje', async () => {
    if (!confirm(`U ERP ide ukupno ${fmt(rail.postMassTotalKg)} kg i ${fmt(rail.postVolumeTotalL15)} L15. Nastaviti?`)) throw new Error('Obračun otkazan.');
    return api('POST', `/rail/${id}/finalize`);
  }, 'primary'));
  const claimLabel = { None: 'bez', Theft: 'otuđenje', Supplier: 'prema isporučiocu' };
  return h('div', {},
    h('h3', {}, 'Vagoni i vaganje'),
    h('div', { class: 'row', style: 'margin-bottom:10px' }, top),
    h('div', { class: 'nowrap' }, table([{ t: 'Red.', v: w => w.sequence }, { t: 'Vagon', v: w => w.wagon }, { t: 'Pozicija', v: w => w.position || '–' }, { t: 'Naručeno / dekl. L15', num: true, v: w => fmt(w.orderedL15) },
      { t: 'Dekl. neto kg', num: true, v: w => fmt(w.declaredNetKg) }, { t: 'Bruto kg', num: true, v: w => fmt(w.weighedGrossKg) }, { t: 'Tara kg', num: true, v: w => fmt(w.weighedTareKg) },
      { t: 'Neto kg (vaga)', num: true, v: w => fmt(w.weighedNetKg) }, { t: 'L15 (vaga)', num: true, v: w => fmt(w.weighedVolumeL15) },
      ...(loading ? [{ t: 'Merilo L15', num: true, v: w => fmt(w.meteredL15) }] : [{ t: 'Reklamacija', v: w => claimLabel[w.claim] + (w.claimComment ? `: ${w.claimComment}` : '') }, { t: 'Knjiži se kg / L15', num: true, v: w => `${fmt(w.postMassKg)} / ${fmt(w.postVolumeL15)}` }]),
      { t: 'Status', v: w => pill(w.status) },
      { t: '', v: w => { if (!open) return ''; const b = [];
        if (w.status === 'Pending') b.push(weigh(w, loading ? 'Tare' : 'Gross'));
        if (w.status === 'Done') b.push(weigh(w, loading ? 'Gross' : 'Tare'));
        if (loading && ['Pending', 'Partial'].includes(w.status) && w.weighedTareKg) { const seg = s.segments.find(x => x.number === w.segmentNumber);
          for (const a of arms('RailLoading').filter(a => a.productId === seg.productId)) b.push(act(`Utovar na ${a.name}`, () => api('POST', `/rail/${id}/start-loading`, { segmentNumber: w.segmentNumber, armId: a.id }), 'small primary')); }
        if (!loading && s.status === 'Loaded') b.push(act('Reklamacija', async () => {
          const kind = prompt('Vrsta: 0 = bez reklamacije, 1 = otuđenje, 2 = reklamacija prema isporučiocu', '2'); if (kind === null) throw new Error('Otkazano.');
          if (kind === '0') return api('POST', `/rail/${id}/claim`, { segmentNumber: w.segmentNumber, claim: 'None' });
          const m = num('Masa za knjiženje (kg):', w.weighedNetKg ?? w.declaredNetKg), v = num('Zapremina za knjiženje (L15):', w.weighedVolumeL15 ?? w.orderedL15), c = prompt('Komentar (ostaje u arhivi, ne ide u ERP):', '');
          return api('POST', `/rail/${id}/claim`, { segmentNumber: w.segmentNumber, claim: kind === '1' ? 'Theft' : 'Supplier', massKg: m, volumeL15: v, comment: c });
        }, 'small'));
        return h('div', { class: 'row', style: 'flex-wrap:nowrap' }, b); } }], rail.wagons)),
    h('dl', { class: 'kv', style: 'margin-top:12px' },
      h('dt', {}, loading ? 'Naručeno' : 'Deklarisano'), h('dd', {}, `${fmt(rail.declaredTotalL15)} L15${rail.declaredTotalKg === null ? '' : ' · ' + fmt(rail.declaredTotalKg) + ' kg'} · dozvoljeno odstupanje ${fmt(rail.allowedL15, 1)} L15`),
      h('dt', {}, '1. Vaga (fiskalno)'), h('dd', {}, rail.allWeighed ? [`${fmt(rail.weighedNetTotalKg)} kg · ${fmt(rail.weighedVolumeTotalL15)} L15 · `, devText(rail.scale)] : 'čeka se vaganje svih vagona'),
      h('dt', {}, '2. Merni skid (kontrolno)'), h('dd', {}, `${fmt(rail.meteredTotalL15)} L15 · `, devText(rail.meter)),
      h('dt', {}, '3. Rezervoar (kontrolno)'), h('dd', {}, rail.tankControlL === null ? 'čekaju se završne mere' : `${fmt(rail.tankControlL)} L`),
      rail.tankDensityAfterComputed ? [h('dt', {}, 'Gustina u rezervoaru'), h('dd', {}, `pre prijema ${fmt(rail.tankDensityBefore, 1)} · računska posle prijema ${fmt(rail.tankDensityAfterComputed, 1)} kg/m3`)] : null,
      h('dt', {}, 'Gustina na 15 °C'), h('dd', {}, rail.density15 ? `${fmt(rail.density15, 1)} kg/m3 (${rail.densitySource})` : '–'),
      h('dt', {}, 'Za knjiženje u ERP'), h('dd', {}, rail.postMassTotalKg === null ? '–' : `${fmt(rail.postMassTotalKg)} kg · ${fmt(rail.postVolumeTotalL15)} L15`)));
}

// ----- Red čekanja -----
pages.red = { title: 'Red čekanja', live: true, async render() {
  const q = await api('GET', '/queue');
  const waiting = q.entries.filter(e => e.entry.status === 'Waiting');
  const loadBays = L.bays.filter(b => b.kind === 'TruckLoading');
  const settings = form([
    { k: 'running', label: 'Automatski red čekanja uključen', type: 'check' }, { k: 'priorityEnabled', label: 'Prioritet kompanija uključen', type: 'check' },
    { k: 'nextCallSignal', label: 'Sledeće vozilo se poziva', type: 'select', raw: true, required: true, options: () => [['ShipmentLoaded', 'kada nalog pređe u Utovareno'], ['DocumentDeskCardRead', 'po očitavanju kartice na mestu štampe'], ['ExitGateCardRead', 'po očitavanju kartice na izlazu']] },
    { k: 'thresholdPercent', label: 'Prag utovarenosti %', type: 'number', hint: '0 = ne koristi se' }, { k: 'callTimeoutMinutes', label: 'Rok za javljanje na rampi (min)', type: 'number', hint: '0 = bez provere' },
    { k: 'displayMessage', label: 'Poruka vozačima na displeju', wide: true }], q.settings, out => run(() => api('PUT', '/queue/settings', out), 'Podešavanja sačuvana.'));
  return h('div', {},
    h('div', { class: 'card' }, table([
      { t: 'Red. br.', v: e => e.entry.queueNumber }, { t: 'Vozilo', v: e => h('a', { href: '#', onclick: ev => { ev.preventDefault(); shipmentDetail(e.entry.shipmentId); } }, e.registration) }, { t: 'Nalog', v: e => e.shipmentNumber },
      { t: 'Prioritet', v: e => e.entry.priority === 0 ? 'operater' : e.entry.priority === 9 ? '–' : e.entry.priority }, { t: 'Status', v: e => pill(e.entry.status) }, { t: 'Ostrvo', v: e => e.bay || '–' },
      { t: 'Redosled ruku', v: e => e.plan.map(p => `K${p.compartmentNo}→${p.arm}`).join(', ') || (e.entry.waitingReason || '–') },
      { t: 'Napredak', v: e => h('div', { class: 'row' }, h('div', { class: 'bar' }, h('i', { style: `width:${e.progress}%` })), `${e.progress}%`) },
      { t: '', v: e => { const i = waiting.indexOf(e); return h('div', { class: 'row' },
        e.entry.status === 'Waiting' ? [btn('↑', () => run(() => api('POST', `/queue/${e.entry.id}/move`, { position: Math.max(0, i - 1) })), 'small'), btn('↓', () => run(() => api('POST', `/queue/${e.entry.id}/move`, { position: i + 1 })), 'small'),
          h('select', { class: 'in', style: 'width:auto', onchange: ev => { if (ev.target.value) run(() => api('POST', `/queue/${e.entry.id}/assign`, { bayId: Number(ev.target.value) }), 'Ostrvo dodeljeno.'); } }, h('option', { value: '' }, 'Dodeli ostrvo…'), loadBays.map(b => h('option', { value: b.id }, b.name)))] : null,
        !['Waiting', 'Completed'].includes(e.entry.status) && !e.entry.slotReleased ? btn('Oslobodi ostrvo', () => run(() => api('POST', `/queue/${e.entry.id}/release`), 'Ostrvo oslobođeno.'), 'small') : null,
        e.entry.status !== 'Loading' ? btn('Ukloni', () => { const r = prompt('Razlog uklanjanja iz reda:', 'vozač odustao'); if (r !== null) run(() => api('DELETE', `/queue/${e.entry.id}?reason=${encodeURIComponent(r)}`), 'Uklonjeno iz reda.'); }, 'small danger') : null); } }], q.entries)),
    h('div', { class: 'card' }, h('h2', {}, 'Podešavanja'), settings),
    h('div', { class: 'card' }, h('h2', {}, 'Ostrva u automatskom redu'),
      table([{ t: 'Ostrvo', v: b => b.name }, { t: 'U redu', v: b => h('input', { type: 'checkbox', checked: b.queueEnabled, onchange: ev => run(() => api('PUT', '/bays/' + b.id, { ...b, queueEnabled: ev.target.checked }).then(loadLookups)) }) },
        { t: 'Najviše vozila', v: b => h('input', { class: 'in', style: 'width:80px', type: 'number', min: 1, value: b.maxVehicles, onchange: ev => run(() => api('PUT', '/bays/' + b.id, { ...b, maxVehicles: Number(ev.target.value) }).then(loadLookups)) }) },
        { t: 'Ruke (aktivna / recept)', v: b => h('div', { class: 'row' }, L.arms.filter(a => a.bayId === b.id).map(a => h('label', { class: 'pill' + (a.active && a.recipeActive ? ' ok' : ' bad') },
          h('input', { type: 'checkbox', checked: a.active && a.recipeActive, onchange: ev => run(() => api('PUT', '/arms/' + a.id, { ...a, active: ev.target.checked, recipeActive: ev.target.checked }).then(loadLookups)) }), ` ${a.name} · ${nm(L.products, a.productId)}`))) }], loadBays)));
} };

// ----- Vozač: simulacija toka -----
let driverTag = 'TAG-1001';
pages.vozac = { title: 'Tok vozila (čekaonica i uređaji)', live: true, async render() {
  const tagged = L.transportUnits.filter(u => u.tagSerial);
  const q = await api('GET', '/queue');
  const unit = tagged.find(u => u.tagSerial === driverTag) || tagged[0];
  if (unit) driverTag = unit.tagSerial;
  const mine = q.entries.find(e => e.registration.includes(unit?.registrationNumber));
  let kiosk = [];
  if (!mine && unit) { try { kiosk = await api('POST', '/kiosk/check-in', { tagSerial: driverTag }); } catch { kiosk = []; } }
  const card = (reader, label, extra) => btn(label, () => run(() => api('POST', '/devices/card', { reader, tagSerial: driverTag, ...extra }), r => r.message));
  const steps = [];
  if (!mine) {
    steps.push(h('h2', {}, '1. Čekaonica: kartica vozila i PIN vozača'));
    steps.push(kiosk.length ? kiosk.map(k => h('div', { class: 'card' },
      h('div', { class: 'row' }, h('strong', {}, k.number), pill(k.status), h('span', {}, `${k.vehicle} · ${k.driver || 'vozač nije unet'}`)),
      table([{ t: 'Komora', v: s => s.compartment }, { t: 'Proizvod', v: s => s.product }, { t: 'Količina L15', num: true, v: s => fmt(s.quantityL15) }, { t: 'Kupac', v: s => s.customer }, { t: 'Adresa', v: s => s.address || '–' }], k.segments),
      k.problems.length ? h('div', {}, k.problems.map(p => h('div', { class: 'pill bad', style: 'margin:6px 6px 0 0' }, p))) : null,
      h('div', { class: 'row', style: 'margin-top:10px' }, h('input', { class: 'in', style: 'width:120px', placeholder: 'PIN', id: 'pin-' + k.shipmentId, inputmode: 'numeric' }),
        btn('Potvrđujem podatke', () => run(() => api('POST', '/kiosk/confirm', { shipmentId: k.shipmentId, pin: $('#pin-' + k.shipmentId).value }), r => `Redni broj ${r.queueNumber}.`), 'primary'),
        h('span', { class: 'muted' }, k.pinRequired ? 'PIN vozača se ne prikazuje; demo PIN-ovi su u README-u.' : 'Vozač nema PIN.')))) : h('div', { class: 'empty' }, 'Za ovo vozilo nema naloga koji čekaju.'));
  } else {
    const e = mine.entry, st = e.status;
    steps.push(h('div', { class: 'card' }, h('div', { class: 'row' }, h('strong', {}, `Red. br. ${e.queueNumber}`), pill(st), h('span', {}, `nalog ${mine.shipmentNumber}`), mine.bay ? h('span', {}, `ostrvo ${mine.bay}`) : h('span', { class: 'muted' }, e.waitingReason || 'čeka dodelu ostrva')),
      h('div', { class: 'row', style: 'margin-top:8px' }, h('div', { class: 'bar', style: 'flex:1' }, h('i', { style: `width:${mine.progress}%` })), `${mine.progress}%`)));
    if (st === 'Called') steps.push(h('div', { class: 'card' }, h('h2', {}, '2. Ulazna rampa'), h('div', { class: 'row' },
      btn('LPR kamera očitava tablice', () => run(() => api('POST', '/devices/plate', { registration: unit.registrationNumber }), r => r.message), 'primary'), card('EntryBarrier', 'Kartica na čitaču rampe'))));
    if (['Called', 'Entered'].includes(st)) steps.push(h('div', { class: 'card' }, h('h2', {}, '3. Ostrvo: uzemljenje i kartica vozila'), card('Island', `Kartica na ostrvu ${mine.bay}`, { bayId: e.bayId })));
    if (['AtBay', 'Loading'].includes(st)) steps.push(h('div', { class: 'card' }, h('h2', {}, '4. Računar protoka: izbor komore'),
      h('div', { class: 'row' }, mine.plan.map(p => btn(`Komora ${p.compartmentNo} → ${p.arm}`, () => run(() => api('POST', '/loading/start', { bayId: e.bayId, compartmentNo: p.compartmentNo, shipmentId: e.shipmentId }), 'Utovar odobren.'), 'primary'))),
      h('p', { class: 'muted' }, 'Komore na različitim rukama mogu da se toče istovremeno.')));
    if (st === 'Loaded') steps.push(h('div', { class: 'card' }, h('h2', {}, '5. Mesto štampe: preuzimanje otpremnice'), card('DocumentDesk', 'Kartica na mestu štampe')));
    if (['Loaded', 'DocumentsIssued', 'AtBay', 'Entered'].includes(st)) steps.push(h('div', { class: 'card' }, h('h2', {}, '6. Izlaz'), card('ExitGate', 'Kartica na izlaznoj rampi')));
    steps.push(btn('Otvori nalog', () => shipmentDetail(e.shipmentId)));
  }
  return h('div', {},
    h('div', { class: 'card row' }, h('span', {}, 'Vozilo (kartica):'), h('select', { class: 'in', style: 'width:auto', onchange: ev => { driverTag = ev.target.value; refresh(); } },
      tagged.map(u => h('option', { value: u.tagSerial, selected: u.tagSerial === driverTag }, `${u.registrationNumber} · ${u.tagSerial}`))),
      h('span', { class: 'muted' }, 'Ova strana zamenjuje kiosk u čekaonici i čitače na terenu, da se tok može proći bez opreme.')),
    steps);
} };

pages.monitor = { title: 'Monitor za vozače', live: true, async render() {
  const d = await api('GET', '/queue/monitor');
  return h('div', { class: 'board' }, d.message ? h('div', { class: 'msg' }, d.message) : null,
    d.rows.length ? h('table', {}, h('thead', {}, h('tr', {}, ['Red. br.', 'Vozilo', 'Ostrvo', 'Status', 'Utakačke ruke', 'Napredak'].map(t => h('th', {}, t)))),
      h('tbody', {}, d.rows.map(r => h('tr', { class: r.status }, h('td', {}, r.queueNumber), h('td', {}, r.registration), h('td', {}, r.bay || '–'), h('td', {}, STATUS[r.status]?.[0] || r.status), h('td', {}, r.arms || '–'), h('td', {}, r.progressPercent + '%')))))
      : h('div', { class: 'empty' }, 'Red čekanja je prazan.'));
} };

// ----- Zalihe -----
let stockTank = null;
pages.zalihe = { title: 'Zalihe i poravnanje', async render() {
  const [tanks, sublots, unassigned, adjustments, transfers, additives] = await Promise.all([api('GET', '/stock/tanks'), api('GET', '/stock/sublots'), api('GET', '/stock/unassigned'), api('GET', '/stock/adjustments'), api('GET', '/transfers'), api('GET', '/additive-receipts')]);
  const internal = ofType('Internal')[0];
  const shown = sublots.filter(s => stockTank === null || s.tankId === stockTank);
  const ask = (label, def) => { const v = prompt(label, def); return v === null || v === '' ? null : Number(v); };
  return h('div', {},
    h('div', { class: 'card' }, h('h2', {}, 'Rezervoari: knjiženo i izmereno'), table([
      { t: 'Rezervoar', v: t => h('a', { href: '#', onclick: e => { e.preventDefault(); stockTank = stockTank === t.tankId ? null : t.tankId; refresh(); } }, t.name) }, { t: 'Materijal', v: t => t.material },
      { t: 'Knjiženo L15', num: true, v: t => fmt(t.bookedL, 1) }, { t: 'Bez sublot-a', num: true, v: t => t.unassignedL ? fmt(t.unassignedL, 1) : '–' }, { t: 'Izmereno L', num: true, v: t => fmt(t.measuredL) },
      { t: 'Razlika L', num: true, v: t => h('span', { class: Math.abs(t.differenceL) >= 1 ? (t.differenceL < 0 ? 'pill bad' : 'pill warn') : 'muted' }, fmt(t.differenceL, 1)) },
      { t: 'Nivo mm', num: true, v: t => fmt(t.levelMm) }, { t: 'Sublot-ova', num: true, v: t => t.openSublots },
      { t: 'Poravnanje', v: t => h('div', { class: 'row' },
        t.differenceL <= -1 ? btn('Gubitak', () => { const sub = sublots.filter(s => s.tankId === t.tankId && s.active && !s.closed).sort((a, b) => b.remainingQuantity - a.remainingQuantity)[0]; if (!sub) return toast('Nema aktivnog sublot-a.', null, true);
          const qv = ask(`Gubitak u ${t.name} sa sublot-a ${sub.number} (L15):`, Math.abs(t.differenceL)); if (qv) run(() => api('POST', '/stock/reconcile/loss', { sublotId: sub.id, quantity: qv, partnerId: internal.id, note: 'poravnanje' }), 'Gubitak proknjižen.'); }, 'small') : null,
        t.differenceL >= 1 ? btn('Dobitak', () => { const qv = ask(`Dobitak u ${t.name} (L15):`, t.differenceL); if (qv) run(() => api('POST', '/stock/reconcile/gain', { tankId: t.tankId, quantity: qv, note: 'poravnanje' }), 'Dobitak proknjižen.'); }, 'small') : null) }], tanks)),
    h('div', { class: 'card' }, h('h2', {}, 'Sublot-ovi' + (stockTank ? ` – ${nm(L.tanks, stockTank)}` : ''), stockTank ? h('span', {}, ' ', btn('svi rezervoari', () => { stockTank = null; refresh(); }, 'small')) : null), table([
      { t: 'Broj', v: s => s.number }, { t: 'Rezervoar', v: s => nm(L.tanks, s.tankId) }, { t: 'Materijal', v: s => nm(L.materials, s.materialId) }, { t: 'Nastao', v: s => dt(s.createdUtc) }, { t: 'Poreklo', v: s => s.origin || '–' },
      { t: 'Primljeno', num: true, v: s => fmt(s.receivedQuantity, 1) }, { t: 'Preostalo', num: true, v: s => fmt(s.remainingQuantity, 1) },
      { t: 'Stanje', v: s => s.closed ? h('span', { class: 'pill' }, 'zatvoren') : s.active ? h('span', { class: 'pill ok' }, 'aktivan') : h('span', { class: 'pill warn' }, 'neaktivan') },
      { t: '', v: s => s.closed ? '' : h('div', { class: 'row' }, btn(s.active ? 'Deaktiviraj' : 'Aktiviraj', () => run(() => api('POST', `/stock/sublots/${s.id}/active`, { active: !s.active })), 'small'),
        btn('Zatvori', () => { if (confirm(`Zatvoriti sublot ${s.number}? Ostatak ${fmt(s.remainingQuantity, 1)} L15 se knjiži na internu kompaniju.`)) run(() => api('POST', `/stock/sublots/${s.id}/close`, { partnerId: internal.id, note: 'zatvaranje' }), 'Sublot zatvoren.'); }, 'small danger')) }], shown, s => s.closed ? 'dim' : null)),
    unassigned.length ? h('div', { class: 'card' }, h('h2', {}, 'Transakcije bez sublot-a'), table([{ t: 'Transakcija', v: t => t.reference }, { t: 'Nedodeljeno', v: t => t.unassigned.map(u => `${nm(L.materials, u.materialId)} ${fmt(u.quantity, 1)} L (${nm(L.tanks, u.tankId)})`).join('; ') },
      { t: '', v: t => t.unassigned.map(u => { const options = sublots.filter(s => s.materialId === u.materialId && s.active && !s.closed && s.remainingQuantity >= u.quantity);
        return h('select', { class: 'in', style: 'width:auto', onchange: ev => { if (ev.target.value) run(() => api('POST', `/stock/transactions/${t.id}/assign`, { materialId: u.materialId, sublotId: Number(ev.target.value) }), 'Sublot dodeljen.'); } },
          h('option', { value: '' }, options.length ? 'Dodeli sublot…' : 'nema sublot-a sa dovoljno količine'), options.map(s => h('option', { value: s.id }, `${s.number} (${fmt(s.remainingQuantity)})`))); }) }], unassigned)) : null,
    h('div', { class: 'card' }, h('h2', {}, 'Transferi iz rezervoara u rezervoar ', btn('+ Novi transfer', () => transferForm(sublots), 'small')), table([
      { t: 'Broj', v: t => t.number }, { t: 'Status', v: t => pill(t.status) }, { t: 'Materijal', v: t => nm(L.materials, t.materialId) },
      { t: 'Izvor', v: t => `${nm(L.tanks, t.sourceTankId)} · ${sublots.find(x => x.id === t.sourceSublotId)?.number || '#' + t.sourceSublotId}` }, { t: 'Odredište', v: t => nm(L.tanks, t.destinationTankId) },
      { t: 'Naručeno L15', num: true, v: t => fmt(t.orderedQuantity) }, { t: 'Preneto L15', num: true, v: t => fmt(t.transferredQuantity, 1) },
      { t: 'Knjiženo po', v: t => t.status !== 'Completed' ? '–' : t.manual ? 'ručnom unosu' : (t.reference === 'Source' ? 'izvornom rezervoaru' : 'odredišnom rezervoaru') },
      { t: '', v: t => { const manual = () => { const q = ask(`Preneta količina za ${t.number} (L15):`, t.orderedQuantity); if (q) run(() => api('POST', `/transfers/${t.id}/manual`, { quantity: q }), 'Transfer zaključen.'); };
        const startTransfer = async () => { try { await api('POST', `/transfers/${t.id}/start`, {}); toast('Transfer pokrenut; preuzeta početna merenja.'); }
          catch (e) { if (!e.details.includes('OVERRIDE_REQUIRED')) return toast(e.message, e.details, true); const r = prompt(e.message + '\n\nRazlog premošćenja:'); if (!r) return; await run(() => api('POST', `/transfers/${t.id}/start`, { overrideReason: r }), 'Blokada premošćena.'); }
          refresh(); };
        return h('div', { class: 'row' },
          t.status === 'Created' ? [btn('Start', startTransfer, 'small primary'), btn('Ručni unos', manual, 'small'), btn('Obriši', () => run(() => api('DELETE', '/transfers/' + t.id), 'Obrisano.'), 'small danger')] : null,
          t.status === 'InProgress' ? [btn('Stop', () => run(() => api('POST', `/transfers/${t.id}/stop`), r => `Preneto ${fmt(r.transferredQuantity, 1)} L15.`), 'small primary'), btn('Ručni unos', manual, 'small'), btn('Otkaži', () => run(() => api('POST', `/transfers/${t.id}/cancel`), 'Otkazano.'), 'small danger')] : null); } }], transfers)),
    h('div', { class: 'card' }, h('h2', {}, 'Prijem aditiva iz IBC kontejnera ', btn('+ Novi prijem', () => additiveForm(), 'small')), table([
      { t: 'Broj', v: r => r.number }, { t: 'Status', v: r => pill(r.status) }, { t: 'Aditiv', v: r => nm(L.materials, r.materialId) }, { t: 'Rezervoar', v: r => nm(L.tanks, r.tankId) },
      { t: 'Deklarisano L', num: true, v: r => fmt(r.declaredVolumeL) }, { t: 'Primljeno L', num: true, v: r => fmt(r.receivedVolumeL, 1) },
      { t: 'Razlika L', num: true, v: r => r.receivedVolumeL === null ? '–' : fmt(r.declaredVolumeL - r.receivedVolumeL, 1) },
      { t: '', v: r => h('div', { class: 'row' },
        r.status === 'Created' ? btn('Start', () => run(() => api('POST', `/additive-receipts/${r.id}/start`), 'Preuzete početne mere.'), 'small primary') : null,
        r.status === 'InProgress' ? btn('Stop', () => run(() => api('POST', `/additive-receipts/${r.id}/stop`), x => `Primljeno ${fmt(x.receivedVolumeL, 1)} L.`), 'small primary') : null,
        ['Created', 'InProgress'].includes(r.status) ? btn('Otkaži', () => run(() => api('POST', `/additive-receipts/${r.id}/cancel`), 'Otkazano.'), 'small danger') : null,
        r.documentId ? h('a', { class: 'btn small', href: `/api/documents/${r.documentId}/html`, target: '_blank', rel: 'noopener' }, 'Izveštaj') : null) }], additives)),
    h('div', { class: 'card' }, h('h2', {}, 'Poravnanja i zatvaranja'), table([{ t: 'Vreme', v: a => dt(a.atUtc) }, { t: 'Vrsta', v: a => ({ ReconciliationLoss: 'Gubitak', ReconciliationGain: 'Dobitak', SublotClosing: 'Zatvaranje sublot-a' })[a.kind] },
      { t: 'Rezervoar', v: a => nm(L.tanks, a.tankId) }, { t: 'Količina L15', num: true, v: a => fmt(a.quantity, 1) }, { t: 'Na teret', v: a => a.partnerId ? nm(L.companies, a.partnerId) : '–' }, { t: 'Operater', v: a => a.operator || '–' }], adjustments)));
} };

function additiveForm() {
  const additiveMaterials = L.materials.filter(m => ['Additive', 'Marker'].includes(m.group));
  modal(h('h2', {}, 'Novi prijem aditiva iz IBC kontejnera'), form([
    { k: 'materialId', label: 'Aditiv *', type: 'select', options: () => additiveMaterials.map(m => [m.id, m.name]) },
    { k: 'tankId', label: 'Rezervoar (prazno = automatska dodela)', type: 'select', options: () => L.tanks.filter(t => additiveMaterials.some(m => m.id === t.materialId)).map(t => [t.id, `${t.name} · ${nm(L.materials, t.materialId)}`]) },
    { k: 'declaredVolumeL', label: 'Deklarisana zapremina L *', type: 'number' }, { k: 'declaredMassKg', label: 'Deklarisana masa kg', type: 'number', nullable: true },
    { k: 'supplierDocumentNumber', label: 'Broj otpremnice' }, { k: 'note', label: 'Napomena', wide: true }], {}, async out => {
      const ok = await run(() => api('POST', '/additive-receipts', { ...out, materialId: out.materialId ?? 0, tankId: out.tankId ?? 0 }), r => `Kreiran prijem ${r.number} u ${nm(L.tanks, r.tankId)}.`); if (ok) closeModal();
    }, 'Kreiraj prijem'));
}

function transferForm(sublots) {
  const open = sublots.filter(x => x.active && !x.closed && x.remainingQuantity > 0);
  modal(h('h2', {}, 'Novi transfer iz rezervoara u rezervoar'), form([
    { k: 'sourceSublotId', label: 'Izvorni sublot *', type: 'select', options: () => open.map(x => [x.id, `${nm(L.tanks, x.tankId)} · ${x.number} · ${nm(L.materials, x.materialId)} · ${fmt(x.remainingQuantity)} L15`]) },
    { k: 'destinationTankId', label: 'Odredišni rezervoar *', type: 'select', options: () => L.tanks.map(t => [t.id, `${t.name} · ${nm(L.materials, t.materialId)}`]) },
    { k: 'orderedQuantity', label: 'Naručena količina L15 *', type: 'number' },
    { k: 'reference', label: 'Knjiženje po merenju', type: 'select', raw: true, required: true, options: () => [['Destination', 'odredišnog rezervoara'], ['Source', 'izvornog rezervoara']] },
    { k: 'note', label: 'Napomena', wide: true }], { reference: 'Destination' }, async out => {
      // Izvorni rezervoar, materijal i vlasnik slede iz izabranog sublot-a.
      const sub = open.find(x => x.id === out.sourceSublotId);
      const body = { ...out, sourceTankId: sub?.tankId ?? 0, materialId: sub?.materialId ?? 0, ownerId: sub?.ownerId ?? 0, sourceSublotId: out.sourceSublotId ?? 0, destinationTankId: out.destinationTankId ?? 0 };
      const ok = await run(() => api('POST', '/transfers', body), r => `Kreiran transfer ${r.number}.`); if (ok) closeModal();
    }, 'Kreiraj transfer'));
}

// ----- Porudžbine i master podaci (generički) -----
const company = t => () => ofType(t).map(c => [c.id, c.name]);
const KINDS = [['Liquid', 'Tečnost'], ['Gas', 'Gas'], ['Solid', 'Čvrsto']];
const ENT = {
  orders: { title: 'Porudžbine', path: '/orders', reload: false,
    cols: [['#', o => o.id], ['Vrsta', o => o.type === 'Sales' ? 'Prodajna' : 'Porudžbenica'], ['ERP', o => o.externalId || '–'], ['Partner', o => nm(L.companies, o.partnerId)],
      ['Roba', o => o.productId ? nm(L.products, o.productId) : nm(L.materials, o.materialId)], ['Količina', o => o.contract ? 'ugovorna' : fmt(o.quantity)], ['Realizovano', o => fmt(o.processedQuantity)], ['VIP', o => o.exactQuantity ? 'da' : '–'], ['Status', o => pill(o.status === 'Loaded' ? 'Loaded' : o.status)]],
    fields: [{ k: 'type', label: 'Vrsta *', type: 'select', raw: true, required: true, options: () => [['Sales', 'Prodajna porudžbina'], ['Purchase', 'Porudžbenica (kupovna)']] }, { k: 'externalId', label: 'Broj iz ERP-a' },
      { k: 'partnerId', label: 'Kupac / dobavljač *', type: 'select', options: () => L.companies.filter(c => hasType(c, 'Customer') || hasType(c, 'Supplier')).map(c => [c.id, c.name]) },
      { k: 'productId', label: 'Proizvod (prodaja)', type: 'select', options: () => L.products.map(p => [p.id, p.name]) }, { k: 'materialId', label: 'Materijal (kupovina)', type: 'select', options: () => L.materials.map(m => [m.id, m.name]) },
      { k: 'quantity', label: 'Količina *', type: 'number' }, { k: 'uom', label: 'Jedinica mere *' }, { k: 'deliveryAddress', label: 'Adresa isporuke' }, { k: 'validTo', label: 'Važi do', type: 'date' },
      { k: 'contract', label: 'Ugovorna (neograničena količina)', type: 'check' }, { k: 'exactQuantity', label: 'VIP / avansni: tačna količina', type: 'check' }, { k: 'internalProcurement', label: 'Interna nabavka (knjiži se u ERP)', type: 'check' }],
    blank: { type: 'Sales', uom: 'L15', quantity: 0 }, extra: o => o.status !== 'Loaded' ? btn('Učitana', () => run(() => api('POST', `/orders/${o.id}/loaded`)), 'small') : null },
  companies: { title: 'Kompanije', path: '/companies', cols: [['Naziv', c => c.name], ['Tipovi', c => c.types], ['ERP šifra', c => c.externalId || '–'], ['Prioritet', c => c.priority ?? '–'], ['Lokacije', c => c.locations.map(l => l.name).join(', ') || '–']],
    fields: [{ k: 'name', label: 'Naziv *' }, { k: 'types', label: 'Tipovi *', type: 'multi', options: [['Supplier', 'Snabdevač'], ['Carrier', 'Prevoznik'], ['Customer', 'Kupac'], ['Receiver', 'Primalac'], ['Internal', 'Interni']] },
      { k: 'externalId', label: 'ERP šifra' }, { k: 'priority', label: 'Prioritet u redu (1–3)', type: 'number', nullable: true }, { k: 'locations', label: 'Lokacije primaoca (JSON: name, address)', type: 'json' }], blank: { types: 'Customer', locations: [] } },
  materials: { title: 'Materijali', path: '/materials', cols: [['Naziv', m => m.name], ['Šifra', m => m.code || '–'], ['Grupa', m => m.group], ['Gustina 15°C', m => fmt(m.density15, 1)], ['Vlasnik', m => nm(L.companies, m.ownerId)], ['Stanje', m => pill(m.state)]],
    fields: [{ k: 'name', label: 'Naziv *' }, { k: 'code', label: 'Šifra' }, { k: 'ownerId', label: 'Dobavljač *', type: 'select', options: company('Supplier') }, { k: 'uom', label: 'Jedinica mere *' }, { k: 'densityUom', label: 'JM gustine *' },
      { k: 'density15', label: 'Gustina na 15 °C', type: 'number' }, { k: 'kind', label: 'Tip', type: 'select', raw: true, required: true, options: () => KINDS },
      { k: 'group', label: 'Grupa', type: 'select', raw: true, required: true, options: () => ['Diesel', 'Gasoline', 'Additive', 'Biocomponent', 'Marker', 'JetFuel', 'HeatingOil'].map(x => [x, x]) },
      { k: 'state', label: 'Stanje', type: 'select', raw: true, required: true, options: () => [['Created', 'Kreiran'], ['Valid', 'Važeći'], ['Cancelled', 'Otkazan'], ['Deleted', 'Obrisan']] }], blank: { uom: 'L15', densityUom: 'kg/m3', kind: 'Liquid', group: 'Diesel', state: 'Valid' } },
  products: { title: 'Proizvodi', path: '/products', cols: [['Naziv', p => p.name], ['Šifra', p => p.code || '–'], ['Recept', p => p.recipeNumber], ['Sastav', p => p.components.map(c => `${nm(L.materials, c.materialId)} ${c.isAdditive ? c.dosageMlPerM3 + ' ml/m3' : c.percent + ' %'}`).join(' + ')]],
    fields: [{ k: 'name', label: 'Naziv *' }, { k: 'code', label: 'Šifra' }, { k: 'ownerId', label: 'Dobavljač *', type: 'select', options: company('Supplier') }, { k: 'density15', label: 'Gustina *', type: 'number' }, { k: 'uom', label: 'Jedinica mere *' },
      { k: 'recipeNumber', label: 'Broj recepta', type: 'number' }, { k: 'kind', label: 'Tip', type: 'select', raw: true, required: true, options: () => KINDS },
      { k: 'components', label: 'Sastav (JSON: materialId, percent, isAdditive, dosageMlPerM3) – zbir udela 100 %, aditivi se ne računaju', type: 'json' }], blank: { uom: 'L15', kind: 'Liquid', state: 'Valid', components: [] } },
  persons: { title: 'Osoblje', path: '/persons', cols: [['Ime i prezime', p => `${p.firstName} ${p.lastName}`], ['Prevoznik', p => nm(L.companies, p.carrierId)], ['ADR važi do', p => p.adrValidUntil ? h('span', { class: new Date(p.adrValidUntil) < new Date() ? 'pill bad' : '' }, new Date(p.adrValidUntil).toLocaleDateString('sr-Latn-RS')) : '–'], ['PIN', p => !p.hasPin ? '–' : pinLocked(p) ? h('span', { class: 'pill bad' }, `blokiran do ${new Date(p.pinLockedUntilUtc).toLocaleTimeString('sr-Latn-RS', { hour: '2-digit', minute: '2-digit' })}`) : 'postavljen'], ['Blokiran', p => p.blocked ? 'da' : '–']],
    extra: p => pinLocked(p) ? btn('Odblokiraj PIN', () => run(() => api('POST', `/persons/${p.id}/pin/unlock`), 'Blokada PIN-a je skinuta.'), 'small') : null,
    fields: [{ k: 'firstName', label: 'Ime *' }, { k: 'lastName', label: 'Prezime *' }, { k: 'carrierId', label: 'Prevoznik *', type: 'select', options: company('Carrier') },
      { k: 'type', label: 'Vrsta', type: 'select', raw: true, required: true, options: () => [['TruckDriver', 'Vozač kamiona'], ['TrainOperator', 'Operater voza'], ['ShipOperator', 'Operater broda'], ['TerminalOperator', 'Operater terminala']] },
      { k: 'adrValidUntil', label: 'ADR važi do', type: 'date' }, { k: 'pin', label: 'Novi PIN (prazno = bez promene)' }, { k: 'clearPin', label: 'Ukloni PIN', type: 'check' }, { k: 'blocked', label: 'Blokiran', type: 'check' }], blank: { type: 'TruckDriver' } },
  'transport-units': { title: 'Jedinice drumskog transporta', path: '/transport-units', cols: [['Registracija', u => u.registrationNumber], ['Naziv', u => u.name], ['Prevoznik', u => nm(L.companies, u.carrierId)], ['Punjenje', u => [u.topLoading ? 'gornje' : null, u.bottomLoading ? 'donje' : null].filter(Boolean).join(' + ')],
      ['Komore L', u => u.compartments.map(c => fmt(c.capacityL)).join(' / ')], ['Kartica', u => u.tagSerial || '–'], ['Stanje', u => u.blocked ? h('span', { class: 'pill bad' }, 'blokirano') : h('span', { class: 'pill ok' }, 'u redu')]],
    fields: [{ k: 'name', label: 'Ime *' }, { k: 'registrationNumber', label: 'Registracioni broj *' }, { k: 'carrierId', label: 'Prevoznik *', type: 'select', options: company('Carrier') },
      { k: 'kind', label: 'Vrsta', type: 'select', raw: true, required: true, options: () => [['Truck', 'Kamion'], ['Trailer', 'Prikolica'], ['SemiTrailer', 'Poluprikolica'], ['Locomotive', 'Lokomotiva'], ['Wagon', 'Vagon cisterna']] }, { k: 'tareKg', label: 'Tara kg *', type: 'number' }, { k: 'grossKg', label: 'Bruto kg *', type: 'number' },
      { k: 'massUom', label: 'JM mase *' }, { k: 'productKind', label: 'Vrsta proizvoda', type: 'select', raw: true, required: true, options: () => KINDS }, { k: 'adrValidUntil', label: 'ADR važi do', type: 'date' }, { k: 'tagSerial', label: 'Serijski broj kartice' },
      { k: 'topLoading', label: 'Gornje punjenje', type: 'check' }, { k: 'bottomLoading', label: 'Donje punjenje', type: 'check' }, { k: 'compartments', label: 'Komore (JSON: number, capacityL, minQuantityL)', type: 'json' }],
    blank: { kind: 'Truck', massUom: 'kg', productKind: 'Liquid', bottomLoading: true, compartments: [] },
    extra: u => btn(u.blocked ? 'Odblokiraj' : 'Blokiraj', () => { const r = u.blocked ? '' : prompt('Razlog blokade:', 'kvar'); if (r !== null) run(() => api('POST', `/transport-units/${u.id}/block`, { blocked: !u.blocked, reason: r }).then(loadLookups)); }, 'small') },
  vehicles: { title: 'Drumska vozila', path: '/vehicles', cols: [['Kamion', v => vehicleLabel(v)], ['Prikolica', v => v.trailerId ? nm(L.transportUnits, v.trailerId) : '–'], ['Poluprikolica', v => v.semiTrailerId ? nm(L.transportUnits, v.semiTrailerId) : '–'], ['Prevoznik', v => nm(L.companies, v.carrierId)]],
    fields: [{ k: 'carrierId', label: 'Prevoznik *', type: 'select', options: company('Carrier') }, { k: 'truckId', label: 'Kamion *', type: 'select', options: () => L.transportUnits.filter(u => u.kind === 'Truck').map(u => [u.id, u.registrationNumber]) },
      { k: 'trailerId', label: 'Prikolica', type: 'select', options: () => L.transportUnits.filter(u => u.kind === 'Trailer').map(u => [u.id, u.registrationNumber]) },
      { k: 'semiTrailerId', label: 'Poluprikolica', type: 'select', options: () => L.transportUnits.filter(u => u.kind === 'SemiTrailer').map(u => [u.id, u.registrationNumber]) }], blank: {} },
  consists: { title: 'Železničke kompozicije', path: '/consists', cols: [['Naziv', c => c.name], ['Lokomotiva', c => nm(L.transportUnits, c.locomotiveId)], ['Vagoni', c => c.wagons.map(w => `${w.sequence}. ${nm(L.transportUnits, w.unitId)}`).join(', ')], ['Prevoznik', c => nm(L.companies, c.carrierId)]],
    fields: [{ k: 'name', label: 'Naziv' }, { k: 'carrierId', label: 'Prevoznik *', type: 'select', options: company('Carrier') },
      { k: 'locomotiveId', label: 'Lokomotiva *', type: 'select', options: () => L.transportUnits.filter(u => u.kind === 'Locomotive').map(u => [u.id, u.registrationNumber]) },
      { k: 'wagons', label: 'Vagoni po rednom broju (JSON: sequence, unitId) – bar jedan', type: 'json' }], blank: { wagons: [] } },
  tanks: { title: 'Rezervoari', path: '/tanks', cols: [['Naziv', t => t.name], ['Materijal', t => nm(L.materials, t.materialId)], ['Kapacitet L', t => fmt(t.capacityL)], ['U radu', t => t.inService ? 'da' : 'ne']],
    fields: [{ k: 'name', label: 'Naziv *' }, { k: 'materialId', label: 'Materijal *', type: 'select', options: () => L.materials.map(m => [m.id, m.name]) }, { k: 'ownerId', label: 'Vlasnik', type: 'select', options: company('Internal') }, { k: 'capacityL', label: 'Kapacitet L *', type: 'number' }, { k: 'inService', label: 'U radu', type: 'check' }], blank: { inService: true } },
  arms: { title: 'Utakačke ruke i dodela rezervoara', path: '/arms', cols: [['Naziv', a => a.name], ['Ostrvo', a => nm(L.bays, a.bayId)], ['Punjenje', a => ({ Bottom: 'donje', Top: 'gornje', Hose: 'crevo' })[a.fill]], ['Roba', a => a.productId ? nm(L.products, a.productId) : (a.materialId ? nm(L.materials, a.materialId) : 'sva roba')],
      ['Dodeljeni rezervoari', a => a.tanks.map(t => `${nm(L.materials, t.materialId)} → ${nm(L.tanks, t.tankId)}`).join('; ') || '–'], ['Aktivna', a => a.active && a.recipeActive && a.controllerActive ? 'da' : 'ne']],
    fields: [{ k: 'name', label: 'Naziv *' }, { k: 'bayId', label: 'Ostrvo *', type: 'select', options: () => L.bays.map(b => [b.id, b.name]) }, { k: 'fill', label: 'Punjenje', type: 'select', raw: true, required: true, options: () => [['Bottom', 'donje'], ['Top', 'gornje'], ['Hose', 'fleksibilno crevo']] },
      { k: 'meteringSystem', label: 'Merni sistem' }, { k: 'productId', label: 'Proizvod (utovar)', type: 'select', options: () => L.products.map(p => [p.id, p.name]) }, { k: 'materialId', label: 'Materijal (istovar)', type: 'select', options: () => L.materials.map(m => [m.id, m.name]) },
      { k: 'active', label: 'Ruka aktivna', type: 'check' }, { k: 'controllerActive', label: 'Kontroler aktivan', type: 'check' }, { k: 'recipeActive', label: 'Recept aktivan', type: 'check' },
      { k: 'tanks', label: 'Dodela rezervoara po komponenti (JSON: materialId, tankId) – bez dodele utovar nije dozvoljen', type: 'json' }], blank: { fill: 'Bottom', active: true, controllerActive: true, recipeActive: true, tanks: [] } }
};
const pinLocked = p => p.pinLockedUntilUtc && new Date(p.pinLockedUntilUtc) > new Date();
let masterTab = 'companies';
function entityPage(key) {
  const e = ENT[key];
  return async () => {
    const list = await api('GET', e.path);
    const edit = item => modal(h('h2', {}, (item.id ? 'Izmena – ' : 'Novo – ') + e.title), form(e.fields, item, async out => {
      const saved = await run(() => (item.id ? api('PUT', `${e.path}/${item.id}`, out) : api('POST', e.path, out)).then(async r => { await loadLookups(); return r; }), 'Sačuvano.');
      if (saved) closeModal();
    }));
    $('#actions').replaceChildren(btn('+ Dodaj', () => edit({ ...e.blank }), 'primary'));
    return h('div', { class: 'card' }, table([...e.cols.map(([t, v]) => ({ t, v })), { t: '', v: x => h('div', { class: 'row' }, btn('Izmeni', () => edit(x), 'small'), e.extra?.(x),
      btn('Obriši', () => { if (confirm('Obrisati zapis?')) run(() => api('DELETE', `${e.path}/${x.id}`).then(loadLookups), 'Obrisano.'); }, 'small danger')) }], list));
  };
}
pages.porudzbine = { title: 'Porudžbine', render: entityPage('orders') };
pages.maticni = { title: 'Master podaci i oprema', async render() {
  const keys = Object.keys(ENT).filter(k => k !== 'orders');
  const body = await entityPage(masterTab)();
  return h('div', {}, h('div', { class: 'tabs' }, keys.map(k => btn(ENT[k].title, () => { masterTab = k; refresh(); }, k === masterTab ? 'on' : ''))), body);
} };

// ----- Simulator -----
pages.simulator = { title: 'Simulator opreme', live: true, async render() {
  if (!SYS.simulation) return h('div', { class: 'card' }, 'Svi portovi su u produkcionom režimu; simulator je isključen.');
  const [sim, postings] = await Promise.all([api('GET', '/sim'), api('GET', '/erp/postings')]);
  const sample = () => ({ shipmentNumber: 'SAP-' + Math.floor(71000 + Math.random() * 9000), invalid: false, carrierCode: '3002', vehicleRegistration: 'NI 456-BB', driverName: 'Jovan Ilić',
    items: [{ orderNumber: 'SO-' + Math.floor(10000 + Math.random() * 89999), customerCode: '2002', address: 'Niš', productCode: 'ED', quantityL15: 9000, compartment: 1, exactQuantity: false },
      { orderNumber: 'SO-' + Math.floor(10000 + Math.random() * 89999), customerCode: '2003', address: 'Niš', productCode: 'BMB95', quantityL15: 4000, compartment: 2, exactQuantity: true }] });
  const erpBox = h('textarea', { class: 'in', style: 'min-height:170px;font-family:ui-monospace,monospace;font-size:12px', spellcheck: 'false' }, JSON.stringify(sample(), null, 1));
  return h('div', {},
    h('div', { class: 'grid g2' },
      h('div', { class: 'card' }, h('h2', {}, 'Podešavanja simulacije'), form([
        { k: 'flowLitersPerSecond', label: 'Brzina točenja (L/s)', type: 'number' }, { k: 'temperatureC', label: 'Temperatura robe °C', type: 'number' },
        { k: 'receiptDeviationPercent', label: 'Odstupanje istovara od deklarisanog %', type: 'number' }, { k: 'tankDeviationPercent', label: 'Razlika merilo / rezervoar pri prijemu %', type: 'number' },
        { k: 'erpOnline', label: 'ERP dostupan', type: 'check' }], sim.settings, out => run(() => api('PUT', '/sim/settings', out), 'Sačuvano.'))),
      h('div', { class: 'card' }, h('h2', {}, 'Točenja u toku'), table([{ t: 'Ruka', v: r => r.armName }, { t: 'Referenca', v: r => r.reference }, { t: 'Utočeno', num: true, v: r => `${fmt(r.loaded)} / ${fmt(r.target)}` },
        { t: '', v: r => h('div', { class: 'row' }, btn('Vozač staje', () => run(() => api('POST', `/sim/arms/${r.armId}/fault`, {}), 'Točenje zaustavljeno.'), 'small'),
          btn('Kvar', () => run(() => api('POST', `/sim/arms/${r.armId}/fault`, { text: 'Gubitak uzemljenja', invalidMeasurement: false }), 'Simuliran kvar.'), 'small danger'),
          btn('Kvar + nevalidno merenje', () => run(() => api('POST', `/sim/arms/${r.armId}/fault`, { text: 'Kvar mernog sistema', invalidMeasurement: true }), 'Simuliran kvar.'), 'small danger')) }], sim.runs),
        h('h3', {}, 'Pomeri izmereno stanje rezervoara'), h('div', { class: 'row' }, h('select', { class: 'in', style: 'width:auto', id: 'off-tank' }, L.tanks.map(t => h('option', { value: t.id }, t.name))),
          h('input', { class: 'in', style: 'width:110px', id: 'off-l', type: 'number', value: -200 }), btn('Primeni (L)', () => run(() => api('POST', `/sim/tanks/${$('#off-tank').value}/offset`, { deltaL: Number($('#off-l').value) }), 'Izmereno stanje pomereno.'))))),
    h('div', { class: 'card' }, h('h2', {}, 'ERP šalje nalog za utovar'), erpBox,
      h('div', { class: 'row', style: 'margin-top:8px' }, btn('Pošalji u TMS', () => { let body; try { body = JSON.parse(erpBox.value); } catch (e) { return toast('Neispravan JSON: ' + e.message, null, true); } run(() => api('POST', '/erp/loading-orders', body), r => `Primljen nalog ${r.number} (${STATUS[r.status][0]}).`); }, 'primary'),
        h('span', { class: 'muted' }, 'Polje invalid=true poništava nalog sa istim brojem.'))),
    h('div', { class: 'grid g2' },
      h('div', { class: 'card' }, h('h2', {}, 'Događaji na uređajima'), table([{ t: 'Vreme', v: e => dt(e.atUtc) }, { t: 'Uređaj', v: e => e.device }, { t: 'Događaj', v: e => e.text }], sim.events.slice(0, 40))),
      h('div', { class: 'card' }, h('h2', {}, 'Poruke prema ERP-u'), table([{ t: 'Vreme', v: p => dt(p.createdUtc) }, { t: 'Vrsta', v: p => p.kind }, { t: 'Status', v: p => pill(p.status) }, { t: 'Pokušaja', v: p => p.attempts },
        { t: '', v: p => h('div', { class: 'row' }, btn('Sadržaj', () => modal(h('h2', {}, p.kind), h('pre', {}, p.payload)), 'small'), p.status === 'Failed' ? btn('Ponovi', () => run(() => api('POST', `/erp/postings/${p.id}/retry`), 'Poslato.'), 'small') : null) }], postings))));
} };

let logCategory = '';
pages.dnevnik = { title: 'Dnevnik događaja', async render() {
  const log = await api('GET', '/log?take=300' + (logCategory ? '&category=' + logCategory : ''));
  const cats = [['', 'Sve'], ['Operator', 'Operater'], ['Workflow', 'Tok rada'], ['Queue', 'Red čekanja'], ['Stock', 'Zalihe'], ['Erp', 'ERP'], ['Device', 'Uređaji'], ['Override', 'Premošćenja'], ['System', 'Sistem']];
  return h('div', {}, h('div', { class: 'tabs' }, cats.map(([k, t]) => btn(t, () => { logCategory = k; refresh(); }, k === logCategory ? 'on' : ''))),
    h('div', { class: 'card' }, table([{ t: 'Vreme', v: l => dt(l.atUtc) }, { t: 'Kategorija', v: l => cats.find(c => c[0] === l.category)?.[1] || l.category }, { t: 'Događaj', v: l => l.message }, { t: 'Operater', v: l => l.operator || '–' }], log)));
} };

// ----- Korisnici i role -----
pages.korisnici = { title: 'Korisnici i role', async render() {
  const [users, roles, perms] = await Promise.all([api('GET', '/users'), api('GET', '/roles'), api('GET', '/permissions')]);
  const editUser = u => modal(h('h2', {}, u.id ? `Korisnik ${u.username}` : 'Novi korisnik'), form([
    { k: 'username', label: 'Korisničko ime *' }, { k: 'firstName', label: 'Ime *' }, { k: 'lastName', label: 'Prezime *' },
    { k: 'roleId', label: 'Uloga *', type: 'select', required: true, options: () => roles.map(r => [r.id, r.name]) },
    { k: 'password', type: 'password', label: u.id ? 'Nova lozinka (prazno = bez promene; korisnik je menja pri prvoj prijavi)' : 'Početna lozinka * (korisnik je menja pri prvoj prijavi)' }, { k: 'active', label: 'Aktivan', type: 'check' }], u,
    async out => { const ok = await run(() => u.id ? api('PUT', '/users/' + u.id, out) : api('POST', '/users', out), 'Sačuvano.'); if (ok) closeModal(); }));
  const editRole = r => {
    const boxes = perms.map(p => ({ p, el: h('input', { type: 'checkbox', checked: r.permissions.includes(p.key) }) }));
    const name = h('input', { class: 'in', value: r.name || '' }), desc = h('input', { class: 'in', value: r.description || '' });
    modal(h('h2', {}, r.id ? `Uloga ${r.name}` : 'Nova uloga'), h('div', { class: 'grid g2' }, h('label', {}, 'Naziv *', name), h('label', {}, 'Opis', desc)), h('h3', {}, 'Prava'),
      h('div', { class: 'checks' }, boxes.map(b => h('label', {}, b.el, b.p.description))),
      h('div', { class: 'row', style: 'margin-top:16px' }, btn('Sačuvaj', async () => {
        const body = { name: name.value, description: desc.value || null, permissions: boxes.filter(b => b.el.checked).map(b => b.p.key), version: r.version };
        const ok = await run(() => r.id ? api('PUT', '/roles/' + r.id, body) : api('POST', '/roles', body), 'Sačuvano.'); if (ok) closeModal();
      }, 'primary')));
  };
  $('#actions').replaceChildren(btn('+ Korisnik', () => editUser({ active: true, roleId: roles[0]?.id }), 'primary'), btn('+ Uloga', () => editRole({ permissions: [] })));
  return h('div', {},
    h('div', { class: 'card' }, h('h2', {}, 'Korisnici'), table([{ t: 'Korisničko ime', v: u => u.username }, { t: 'Ime i prezime', v: u => `${u.firstName} ${u.lastName}` }, { t: 'Uloga', v: u => u.role },
      { t: 'Stanje', v: u => u.active ? h('span', { class: 'pill ok' }, 'aktivan') : h('span', { class: 'pill' }, 'neaktivan') }, { t: 'Poslednja prijava', v: u => dt(u.lastLoginUtc) },
      { t: 'Lozinka', v: u => u.mustChangePassword ? h('span', { class: 'pill bad' }, 'mora da je promeni') : u.passwordExpiresUtc ? `važi do ${new Date(u.passwordExpiresUtc).toLocaleDateString('sr-Latn-RS')}` : '–' },
      { t: '', v: u => btn('Izmeni', () => editUser(u), 'small') }], users)),
    h('div', { class: 'card' }, h('h2', {}, 'Uloge'), table([{ t: 'Naziv', v: r => r.name }, { t: 'Opis', v: r => r.description || '–' },
      { t: 'Prava', v: r => r.permissions.length === perms.length ? 'sva' : r.permissions.length ? r.permissions.map(k => perms.find(p => p.key === k)?.description || k).join('; ') : 'samo čitanje' },
      { t: '', v: r => h('div', { class: 'row' }, btn('Izmeni', () => editRole(r), 'small'), btn('Obriši', () => { if (confirm(`Obrisati ulogu ${r.name}?`)) run(() => api('DELETE', '/roles/' + r.id), 'Obrisano.'); }, 'small danger')) }], roles)));
} };

// ---------- Okvir ----------
const NAV = [['pregled', 'Pregled'], ['nalozi', 'Nalozi'], ['red', 'Red čekanja'], ['vozac', 'Tok vozila'], ['monitor', 'Monitor za vozače'], ['zalihe', 'Zalihe i poravnanje'], ['porudzbine', 'Porudžbine'], ['maticni', 'Master podaci'], ['simulator', 'Simulator'], ['dnevnik', 'Dnevnik']];
let rendering = false;
async function refresh(fromTimer) {
  if (rendering) return;
  // Automatsko osvežavanje ne dira stranu dok je otvoren prozor ili dok korisnik kuca.
  if (fromTimer && (!$('#modal').classList.contains('hidden') || ['INPUT', 'SELECT', 'TEXTAREA'].includes(document.activeElement?.tagName))) return;
  rendering = true;
  try {
    const page = pages[current];
    if (!fromTimer) { $('#title').textContent = page.title; $('#actions').replaceChildren(); }
    const node = await page.render();
    $('#page').replaceChildren(node);
  } catch (e) { if (!fromTimer) $('#page').replaceChildren(h('div', { class: 'card' }, 'Greška pri učitavanju: ' + e.message)); }
  finally { rendering = false; }
}
function go(name) {
  current = pages[name] ? name : 'pregled';
  for (const a of document.querySelectorAll('#nav a')) a.classList.toggle('on', a.dataset.page === current);
  clearInterval(timer);
  if (pages[current].live) timer = setInterval(() => refresh(true), 2000);
  refresh();
}
function showLogin() {
  clearInterval(timer); closeModal();
  $('#login').classList.remove('hidden'); $('#login-pass').value = ''; $('#login-user').focus();
}
function drawFrame() {
  const nav = NAV.filter(([k]) => (k !== 'simulator' || SYS.simulation));
  if (can('users.manage')) nav.push(['korisnici', 'Korisnici i role']);
  $('#nav').replaceChildren(...nav.map(([k, t]) => h('a', { href: '#' + k, 'data-page': k }, t)));
  $('#user').replaceChildren(h('strong', {}, `${ME.firstName} ${ME.lastName}`), h('span', {}, ME.role), h('div', { class: 'row' },
    btn('Lozinka', () => passwordForm(false)),
    btn('Odjava', async () => { await api('POST', '/auth/logout'); ME = null; showLogin(); })));
  const prod = Object.entries(SYS.ports).filter(([, m]) => m === 'Production').map(([p]) => p);
  $('#mode').textContent = prod.length === 0 ? 'Režim: simulacija' : SYS.simulation ? `Mešovito: produkcija za ${prod.join(', ')}` : 'Režim: produkcija';
  $('#mode').classList.toggle('prod', !SYS.simulation);
}
/** Promena lozinke. Obavezna (forced): korisnik ne može dalje dok je ne promeni, jer su mu ostale rute zatvorene. */
async function passwordForm(forced) {
  if (forced) { clearInterval(timer); try { ME = await api('GET', '/auth/me'); } catch { return; } }
  let policy = null;
  try { policy = await api('GET', '/auth/password-policy'); } catch { /* pravila će stići u poruci o grešci */ }
  modal(h('h2', {}, forced ? 'Lozinka mora biti promenjena' : 'Promena lozinke'),
    forced ? h('p', {}, ME.passwordNotice || 'Pre nastavka rada postavite novu lozinku.') : null,
    policy ? h('p', { class: 'muted' }, `Pravila: ${policy.description}.`) : null,
    form([{ k: 'current', type: 'password', label: 'Trenutna lozinka' }, { k: 'new', type: 'password', label: 'Nova lozinka' }], {}, async out => {
      try { await api('POST', '/auth/password', out); } catch (e) { toast(e.message, e.details, true); return; }
      onModalClose = null; toast('Lozinka je promenjena.'); closeModal();
      if (forced) await enter();
    }, 'Promeni'));
  // Prijava stoji iznad svega, pa se sklanja dok je dijalog otvoren; ako se dijalog zatvori bez promene, korisnik se vraća na prijavu.
  if (forced) { $('#login').classList.add('hidden'); onModalClose = showLogin; }
}
async function enter() {
  ME = await api('GET', '/auth/me');
  if (ME.mustChangePassword) { await passwordForm(true); return; }
  $('#login').classList.add('hidden');
  await loadLookups(); drawFrame();
  if (ME.passwordNotice) toast(ME.passwordNotice);
  go(location.hash.slice(1) || 'pregled');
}
async function start() {
  $('#modal-x').addEventListener('click', closeModal);
  $('#modal').addEventListener('click', e => { if (e.target.id === 'modal') closeModal(); });
  document.addEventListener('keydown', e => { if (e.key === 'Escape') closeModal(); });
  window.addEventListener('hashchange', () => { if (ME) go(location.hash.slice(1)); });
  $('#login-form').addEventListener('submit', async e => {
    e.preventDefault(); $('#login-error').textContent = '';
    try { await api('POST', '/auth/login', { username: $('#login-user').value, password: $('#login-pass').value }); await enter(); }
    catch (err) { $('#login-error').textContent = err.message; }
  });
  try { SYS = await api('GET', '/system'); } catch (e) { toast('Servis nije dostupan: ' + e.message, null, true); return; }
  try { await enter(); } catch { /* nije prijavljen: prikazana je prijava */ }
}
start();
