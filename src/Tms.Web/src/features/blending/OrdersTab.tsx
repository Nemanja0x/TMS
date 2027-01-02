import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { RowsEditor } from '../../components/RowsEditor'
import { t } from '../../i18n'
import { dt, fmt, type Tone } from '../../lib/format'
import { nm, useLookups } from '../../lib/lookups'
import { askNumber, Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { APPROVE, askReason, inFuture, MANAGE, useChoices } from './common'
import { Estimates, Findings } from './shared'
import type { BlendInput, BlendLine, BlendOrder, BlendStatus, BlendView } from './types'

const STATUS: Record<BlendStatus, [string, Tone]> = {
  Draft: [t('nacrt'), ''], Approved: [t('odobren'), 'info'], InProgress: [t('prepumpava se'), 'warn'], Mixing: [t('meša se'), 'warn'], AwaitingSample: [t('čeka uzorak'), 'warn'], Released: [t('pušten'), 'ok'], Cancelled: [t('otkazan'), ''],
}
const total = (o: BlendOrder) => o.components.reduce((sum, c) => sum + (c.actualL15 ?? c.plannedL15), 0)

export function OrdersTab() {
  const { can } = useAuth()
  const L = useLookups()
  const list = useQuery({ queryKey: ['blending', 'orders'], queryFn: () => api<BlendOrder[]>('GET', '/blending/orders'), refetchInterval: 10000 })
  const [openId, setOpen] = useState<number | null>(null)
  const [editing, setEditing] = useState<BlendOrder | null | undefined>(undefined)
  return (
    <>
      <div className="row"><p className="muted">{t('Roba iz više rezervoara ide u jedan. Svaka upisana količina se odmah knjiži, a iz rezervoara se ne toči dok laboratorija ne pusti uzorak uzet posle mešanja.')}</p>{can(MANAGE) && <ActionButton primary onClick={() => setEditing(null)}>{t('Nov nalog za mešanje')}</ActionButton>}</div>
      {!list.data ? <PageState queries={[list]} /> : (
        <div className="card">
          <DataTable rows={list.data} rowKey={(o) => o.id} rowClass={(o) => (o.status === 'Cancelled' ? 'dim' : undefined)} columns={[
            { title: t('Nalog'), render: (o) => <button type="button" className="link" onClick={() => setOpen(o.id)}>{o.number}</button> },
            { title: t('Stanje'), render: (o) => <Pill tone={STATUS[o.status][1]}>{STATUS[o.status][0]}</Pill> },
            { title: t('Odredište'), render: (o) => <>{nm(L.tanks, o.tankId)}<span className="sub">{nm(L.materials, o.materialId)}</span></> },
            { title: t('Sastojci'), render: (o) => o.components.map((c) => `${nm(L.tanks, c.sourceTankId)}: ${fmt(c.actualL15 ?? c.plannedL15)}`).join(', ') },
            { title: t('Ukupno, L na 15 °C'), num: true, render: (o) => fmt(total(o)) },
            { title: t('Napravljen'), render: (o) => <>{dt(o.createdUtc)}<span className="sub">{o.createdBy}</span></> },
          ]} />
        </div>
      )}
      {openId !== null && <OrderModal id={openId} onClose={() => setOpen(null)} onEdit={(o) => { setOpen(null); setEditing(o) }} />}
      {editing !== undefined && <OrderForm order={editing} onClose={(id) => { setEditing(undefined); if (id) setOpen(id) }} />}
    </>
  )
}

function OrderForm({ order, onClose }: { order: BlendOrder | null; onClose: (id?: number) => void }) {
  const run = useRun()
  const pick = useChoices()
  const [lines, setLines] = useState<Partial<BlendLine>[]>(order?.components ?? [{}])
  const [preview, setPreview] = useState<BlendView | null>(null)
  const body = (v: Record<string, unknown>): BlendInput => ({ tankId: Number(v.tankId), mixingMinutes: Number(v.mixingMinutes), note: (v.note as string) || null, version: order?.version ?? 0, components: lines.map((c) => ({ sourceTankId: c.sourceTankId ?? 0, ownerId: c.ownerId ?? 0, plannedL15: c.plannedL15 ?? 0 })) })
  const [values, setValues] = useState<Record<string, unknown> | null>(null)
  const check = async (v: Record<string, unknown>) => { const r = await run(() => api<BlendView>('POST', '/blending/orders/preview', body(v))); if (r) { setPreview(r); setValues(v) } }
  const save = () => run(() => api<BlendOrder>(order ? 'PUT' : 'POST', order ? `/blending/orders/${order.id}` : '/blending/orders', body(values!)), t('Nacrt je sačuvan.')).then((r) => r && onClose(r.id))
  return (
    <Modal opened onClose={() => onClose()} size={900} title={order ? order.number : t('Nov nalog za mešanje')}>
      <FieldForm submitLabel={t('Proveri i izračunaj')} onSubmit={check} initial={{ tankId: order?.tankId ?? null, mixingMinutes: order?.mixingMinutes ?? 60, note: order?.note ?? '' }} fields={[
        { k: 'tankId', label: t('Odredišni rezervoar *'), type: 'select', options: pick.tanks },
        { k: 'mixingMinutes', label: t('Koliko se meša, minuta'), type: 'number' },
        { k: 'note', label: t('Napomena'), wide: true },
      ]}>
        <RowsEditor<Partial<BlendLine>> rows={lines} onChange={(r) => { setLines(r); setPreview(null) }} create={() => ({})} addLabel={t('Dodaj sastojak')} fields={[
          { k: 'sourceTankId', label: t('Iz rezervoara'), options: pick.tanks }, { k: 'ownerId', label: t('Čija roba'), options: pick.owners }, { k: 'plannedL15', label: t('Količina, L na 15 °C') },
        ]} />
      </FieldForm>
      {preview && <><Findings list={preview.findings} /><Estimates list={preview.estimates} /><div className="row"><ActionButton primary onClick={save}>{t('Sačuvaj nacrt')}</ActionButton></div></>}
    </Modal>
  )
}

function OrderModal({ id, onClose, onEdit }: { id: number; onClose: () => void; onEdit: (o: BlendOrder) => void }) {
  const { can } = useAuth()
  const L = useLookups()
  const run = useRun()
  const q = useQuery({ queryKey: ['blending', 'order', id], queryFn: () => api<BlendView>('GET', `/blending/orders/${id}`), refetchInterval: 10000 })
  if (!q.data) return <Modal opened onClose={onClose} size={980} title={t('Nalog za mešanje')}><PageState queries={[q]} /></Modal>
  const { order: o, findings, estimates, trace, bio, notes } = q.data
  const needsReason = findings.some((f) => f.level === 'Reason'); const stopped = findings.some((f) => f.level === 'Stop')
  const step = (action: string, ok: string, more: () => Promise<object> = async () => ({})) => run(async () => api('POST', `/blending/orders/${o.id}/${action}`, { version: o.version, ...(await more()) }), ok)
  const reason = async () => ({ reason: await askReason() })
  const early = inFuture(q.data.mixedFromUtc)
  return (
    <Modal opened onClose={onClose} size={980} title={`${o.number} · ${q.data.tank} · ${q.data.material}`}>
      <div className="row">
        <Pill tone={STATUS[o.status][1]}>{STATUS[o.status][0]}</Pill>
        {o.status === 'Draft' && can(MANAGE) && <ActionButton onClick={() => onEdit(o)}>{t('Izmeni')}</ActionButton>}
        {o.status === 'Draft' && can(APPROVE) && !stopped && <ActionButton primary onClick={() => step('approve', t('Nalog je odobren.'), needsReason ? reason : undefined)}>{t('Odobri')}</ActionButton>}
        {o.status === 'Approved' && can(MANAGE) && <><ActionButton primary onClick={() => step('start', t('Mešanje je počelo.'))}>{t('Počni')}</ActionButton><ActionButton onClick={() => step('reopen', t('Nalog je vraćen u nacrt.'))}>{t('Vrati u nacrt')}</ActionButton></>}
        {o.status === 'InProgress' && can(MANAGE) && <ActionButton primary onClick={() => step('finish-pumping', t('Prepumpavanje je završeno.'), o.components.some((c) => c.actualL15 === null) ? reason : undefined)}>{t('Prepumpavanje je gotovo')}</ActionButton>}
        {o.status === 'Mixing' && can(MANAGE) && <ActionButton primary onClick={() => step('finish-mixing', t('Rezervoar čeka uzorak.'), early ? reason : undefined)}>{t('Mešanje je gotovo')}</ActionButton>}
        {o.status !== 'Cancelled' && can(APPROVE) && <ActionButton danger onClick={() => step('cancel', t('Nalog je otkazan.'), async () => {
          if (o.components.some((c) => c.actualL15) && !(await confirmAction(t('Otkazivanje vraća sve knjižene količine na izvorne rezervoare. To je za pogrešan unos, a ne za robu koja je stvarno pomešana. Nastaviti?')))) throw new Cancelled()
          return reason()
        })}>{t('Otkaži nalog')}</ActionButton>}
      </div>
      {o.status === 'AwaitingSample' && <p className="notice-line">{t('Uzmite uzorak i unesite ga na ekranu Kvalitet. Kada ga laboratorija pusti, nalog se zatvara sam i točenje je opet moguće.')}</p>}
      <p className="muted">{t('U rezervoaru pre mešanja: {heel} L. Slobodno mesta: {room} L.', { heel: fmt(q.data.heelL15), room: fmt(q.data.roomL) })}{o.measuredStartL !== null && <> {t('Merač na početku: {n} L.', { n: fmt(o.measuredStartL) })}</>}{o.measuredEndL !== null && <> {t('Merač na kraju: {n} L.', { n: fmt(o.measuredEndL) })}</>}{early && <> {t('Mešanje traje do {time}.', { time: dt(q.data.mixedFromUtc) })}</>}</p>
      <DataTable rows={o.components} rowKey={(c) => c.line} columns={[
        { title: t('Iz rezervoara'), render: (c) => <>{nm(L.tanks, c.sourceTankId)}<span className="sub">{nm(L.materials, c.materialId)}</span></> },
        { title: t('Čija roba'), render: (c) => nm(L.companies, c.ownerId) },
        { title: t('Zadato'), num: true, render: (c) => fmt(c.plannedL15) },
        { title: t('Stvarno'), num: true, render: (c) => fmt(c.actualL15) },
        { title: t('Upisao'), render: (c) => c.bookedUtc ? <>{dt(c.bookedUtc)}<span className="sub">{c.bookedBy}</span></> : '–' },
        { title: '', render: (c) => o.status !== 'InProgress' ? null : c.actualL15 === null ? can(MANAGE) && <ActionButton small primary onClick={() => step('pumped', t('Proknjiženo.'), async () => ({ line: c.line, quantity: await askNumber(t('Stvarno prepumpano, L na 15 °C:'), c.plannedL15) }))}>{t('Upiši količinu')}</ActionButton> : can(APPROVE) && <ActionButton small danger onClick={() => step('undo-line', t('Unos je poništen.'), async () => ({ line: c.line, ...(await reason()) }))}>{t('Poništi unos')}</ActionButton> },
      ]} />
      {['Draft', 'Approved', 'InProgress'].includes(o.status) && <Findings list={findings} />}
      <Estimates list={estimates} />
      {trace.length > 0 && <><h3>{t('Odakle je koja količina')}</h3><DataTable rows={trace} rowKey={(x) => x.transfer} columns={[{ title: t('Izvorni sublot'), render: (x) => `${x.sourceTank} · ${x.sourceSublot}` }, { title: t('Vlasnik'), render: (x) => x.owner }, { title: t('Količina'), num: true, render: (x) => fmt(x.quantityL15, 1) }, { title: t('Nastao sublot'), render: (x) => x.sublot }, { title: t('Transfer'), render: (x) => x.transfer }]} /></>}
      {bio.length > 0 && <p className="muted">{t('Biogorivo u sastojcima: {a} L; po matičnim podacima mešavine: {b} L.', { a: fmt(bio.reduce((s, b) => s + b.sourceL15, 0)), b: fmt(bio.reduce((s, b) => s + b.bookedL15, 0)) })}</p>}
      {o.approvalReason && <p className="muted">{t('Razlog odobrenja: {text}', { text: o.approvalReason })}</p>}
      {o.cancelReason && <p className="muted">{t('Razlog otkazivanja: {text}', { text: o.cancelReason })}</p>}
      {notes.map((n) => <p key={n} className="muted">{n}</p>)}
    </Modal>
  )
}
