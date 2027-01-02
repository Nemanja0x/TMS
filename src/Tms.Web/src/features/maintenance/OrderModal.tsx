import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal, NativeSelect, TextInput } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { dt, fmt, money } from '../../lib/format'
import { ask, Cancelled } from '../../lib/prompts'
import { useRunClosing } from './useRunClosing'
import { Files } from './Files'
import { MANAGE, ORDER, ORDER_KIND } from './labels'
import type { PartView, WorkCheck, WorkOrderResult, WorkOrderView } from './types'

/** Jedan radni nalog: stanje i šta sledi na vrhu, zatim delovi, sati, kontrolna lista i fajlovi. */
export function OrderModal({ view, warnings, onWarnings, onClose }: { view: WorkOrderView; warnings: string[]; onWarnings: (w: string[]) => void; onClose: () => void }) {
  const run = useRunClosing()
  const { can } = useAuth()
  const o = view.order
  const open = o.status === 'Open' || o.status === 'InProgress' || o.status === 'Waiting'
  const edit = can(MANAGE) && open
  const post = <T,>(path: string, body: object = {}) => api<T>('POST', `/maintenance/orders/${o.id}/${path}`, { version: o.version, ...body })
  const withNote = async (label: string, path: string) => {
    const note = await ask(label)
    if (note === null) throw new Cancelled()
    return post(path, { note })
  }
  const start = async () => { const r = await run(() => post<WorkOrderResult>('start'), t('Rad je počeo.')); if (r) onWarnings(r.warnings) }
  return (
    <Modal opened onClose={onClose} size={900} title={`${o.number} · ${o.title}`}>
      <div className="row">
        <Pill tone={ORDER[o.status][1]}>{ORDER[o.status][0]}</Pill>
        {open && o.outOfService && <Pill tone="bad">{t('oprema je van rada')}</Pill>}
        {view.late && <Pill tone="bad">{t('kasni')}</Pill>}
        <b>{view.assetName}</b>
        <span className="muted">{ORDER_KIND[o.kind]} · {t('prijavio {name}, {time}', { name: o.reportedBy ?? '–', time: dt(o.reportedUtc) })} · {t('trošak {cost}', { cost: money(view.cost) })}</span>
      </div>
      {warnings.length > 0 && <div className="card">{warnings.map((w) => <div key={w} className="notice-line">{w}</div>)}</div>}
      {o.waitingFor && <p>{t('Čeka se: {reason}', { reason: o.waitingFor })}</p>}
      {o.finding && <p><b>{t('Nalaz')}:</b> {o.finding} <span className="muted">{o.closedBy}, {dt(o.closedUtc)}</span></p>}
      {view.evidence.length > 0 && <div className="card"><b>{t('Iz čega je predlog nastao')}</b>{view.evidence.map((e) => <div key={e}>{e}</div>)}</div>}
      {edit && (
        <div className="row pad">
          {o.status !== 'InProgress' && <ActionButton primary onClick={start}>{o.status === 'Waiting' ? t('Nastavi rad') : t('Počni rad')}</ActionButton>}
          {o.status === 'InProgress' && <ActionButton primary onClick={() => run(() => withNote(t('Nalaz: šta je nađeno i šta je urađeno'), 'close'), t('Nalog je zatvoren.'))}>{t('Zatvori nalog')}</ActionButton>}
          {o.status !== 'Waiting' && <ActionButton onClick={() => run(() => withNote(t('Na šta se čeka'), 'wait'), t('Sačuvano.'))}>{t('Čeka se')}</ActionButton>}
          <ActionButton danger onClick={() => run(() => withNote(t('Razlog otkazivanja'), 'cancel'), t('Nalog je otkazan.'))}>{t('Otkaži nalog')}</ActionButton>
        </div>
      )}
      {o.checks.length > 0 && <Checklist key={o.version} view={view} edit={edit} />}
      {edit && (
        <FieldForm
          initial={{ ...o }}
          fields={[
            { k: 'title', label: t('Naslov *') },
            { k: 'assignedTo', label: t('Ko radi') },
            { k: 'dueOn', label: t('Rok'), type: 'day' },
            { k: 'otherCost', label: t('Drugi troškovi'), type: 'number' },
            { k: 'description', label: t('Opis'), wide: true },
            ...(o.outOfService ? [] : [{ k: 'outOfService', label: t('Oprema je van rada dok se nalog ne zatvori'), type: 'check' as const }]),
          ]}
          onSubmit={async (v) => { const r = await run(() => api<WorkOrderResult>('PUT', `/maintenance/orders/${o.id}`, { version: v.version, title: v.title, description: v.description, assignedTo: v.assignedTo, dueOn: v.dueOn, otherCost: v.otherCost, outOfService: v.outOfService, checks: null }), t('Sačuvano.')); if (r) onWarnings(r.warnings) }}
        />
      )}
      {!edit && o.description && <p>{o.description}</p>}
      <PartsAndHours view={view} edit={edit} />
      <Files entityType="WorkOrder" entityId={o.id} />
    </Modal>
  )
}

function Checklist({ view: { order: o }, edit }: { view: WorkOrderView; edit: boolean }) {
  const run = useRunClosing()
  const [checks, setChecks] = useState<WorkCheck[]>(o.checks)
  const change = (i: number, next: Partial<WorkCheck>) => setChecks(checks.map((c, n) => (n === i ? { ...c, ...next } : c)))
  const save = () => run(() => api('PUT', `/maintenance/orders/${o.id}`, { version: o.version, title: o.title, description: o.description, assignedTo: o.assignedTo, dueOn: o.dueOn, otherCost: o.otherCost, outOfService: o.outOfService, checks }), t('Sačuvano.'))
  return (
    <>
      <h3>{t('Kontrolna lista')}</h3>
      {checks.map((c, i) => (
        <div key={i} className="row">
          <NativeSelect aria-label={c.text} disabled={!edit} value={c.ok === null ? '' : c.ok ? 'yes' : 'no'} onChange={(e) => change(i, { ok: e.currentTarget.value === '' ? null : e.currentTarget.value === 'yes' })} data={[{ value: '', label: '–' }, { value: 'yes', label: t('ispravno') }, { value: 'no', label: t('neispravno') }]} />
          <span>{c.text}</span>
          {c.ok === false && <TextInput aria-label={t('Napomena')} placeholder={t('Napomena')} disabled={!edit} value={c.note ?? ''} onChange={(e) => change(i, { note: e.currentTarget.value })} />}
        </div>
      ))}
      {edit && <div className="row pad"><ActionButton onClick={save}>{t('Sačuvaj listu')}</ActionButton></div>}
    </>
  )
}

function PartsAndHours({ view: { order: o, hours }, edit }: { view: WorkOrderView; edit: boolean }) {
  const run = useRunClosing()
  const parts = useQuery({ queryKey: ['maintenance', 'parts'], queryFn: () => api<PartView[]>('GET', '/maintenance/parts'), enabled: edit })
  const use = (partId: unknown, quantity: unknown) => run(() => api('POST', `/maintenance/orders/${o.id}/parts`, { version: o.version, partId, quantity }), t('Sačuvano.'))
  const available = (parts.data ?? []).filter((p) => p.part.active)
  return (
    <>
      <h3>{t('Delovi i sati')}</h3>
      {o.parts.length > 0 && (
        <DataTable
          rows={o.parts}
          rowKey={(p) => p.partId}
          columns={[
            { title: t('Deo'), render: (p) => p.name },
            { title: t('Količina'), num: true, render: (p) => fmt(p.quantity, 2) },
            { title: t('Cena'), num: true, render: (p) => money(p.unitPrice) },
            { title: '', render: (p) => edit && <ActionButton small onClick={() => use(p.partId, -p.quantity)}>{t('Vrati na stanje')}</ActionButton> },
          ]}
        />
      )}
      {o.entries.map((e, i) => <div key={i}>{t('{hours} h', { hours: fmt(e.hours, 2) })} · {e.by} · {dt(e.atUtc)}{e.note && ` · ${e.note}`}</div>)}
      {o.entries.length > 1 && <b>{t('Ukupno {hours} h', { hours: fmt(hours, 2) })}</b>}
      {edit && available.length > 0 && <FieldForm key={`p${o.version}`} submitLabel={t('Skini sa stanja')} initial={{ partId: null, quantity: 1 }} fields={[{ k: 'partId', label: t('Deo'), type: 'select', options: () => available.map(({ part: p }) => [p.id, t('{name} (na stanju {stock} {unit})', { name: p.name, stock: fmt(p.stock, 2), unit: p.unit })]) }, { k: 'quantity', label: t('Količina'), type: 'number' }]} onSubmit={async (v) => { await use(v.partId ?? 0, v.quantity) }} />}
      {edit && <FieldForm key={`h${o.version}`} submitLabel={t('Upiši sate')} initial={{ hours: null, note: '' }} fields={[{ k: 'hours', label: t('Sati'), type: 'number' }, { k: 'note', label: t('Napomena') }]} onSubmit={async (v) => { await run(() => api('POST', `/maintenance/orders/${o.id}/hours`, { version: o.version, hours: v.hours, note: v.note }), t('Sačuvano.')) }} />}
    </>
  )
}
