import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Checkbox, Modal } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { day } from '../../lib/compliance'
import { dt, fmt, money } from '../../lib/format'
import { ask, Cancelled } from '../../lib/prompts'
import { useRunClosing } from './useRunClosing'
import { FaultModal } from './FaultModal'
import { MANAGE, ORDER, ORDER_KIND, REPORT } from './labels'
import { OrderModal } from './OrderModal'
import type { Overview, Signal, WorkOrderResult, WorkOrderView } from './types'

/** Radni nalozi: najpre šta je hitno i šta program predlaže, pa spisak naloga. */
export function OrdersTab() {
  const { can } = useAuth()
  const [done, setDone] = useState(false)
  const [reporting, setReporting] = useState(false)
  const [openId, setOpen] = useState<number | null>(null)
  const [warnings, setWarnings] = useState<string[]>([])
  const overview = useQuery({ queryKey: ['maintenance', 'overview'], queryFn: () => api<Overview>('GET', '/maintenance/overview'), refetchInterval: 30000 })
  const orders = useQuery({ queryKey: ['maintenance', 'orders', done], queryFn: () => api<WorkOrderView[]>('GET', `/maintenance/orders?open=${!done}`), refetchInterval: 15000 })
  const show = (id: number, w: string[] = []) => { setWarnings(w); setOpen(id) }
  const opened = orders.data?.find((v) => v.order.id === openId)
  const o = overview.data
  return (
    <>
      <div className="row pad spread">
        <div className="row">
          {o && <><Pill tone={o.outOfService ? 'bad' : 'ok'}>{t('van rada: {n}', { n: o.outOfService })}</Pill><Pill tone={o.overdueInspections ? 'bad' : 'ok'}>{t('pregledi kasne: {n}', { n: o.overdueInspections })}</Pill><Pill tone={o.dueSoon ? 'warn' : ''}>{t('pregledi uskoro: {n}', { n: o.dueSoon })}</Pill><Pill tone={o.lowParts ? 'warn' : ''}>{t('malo delova: {n}', { n: o.lowParts })}</Pill></>}
        </div>
        {(can(MANAGE) || can(REPORT)) && <ActionButton primary onClick={() => setReporting(true)}>{t('Prijavi kvar')}</ActionButton>}
      </div>
      {o && o.signals.length > 0 && <Signals signals={o.signals} onOpened={(r) => show(r.order.id, r.warnings)} />}
      <div className="card">
        <div className="row spread"><h2>{done ? t('Završeni nalozi') : t('Otvoreni nalozi')}</h2><Checkbox label={t('Završeni')} checked={done} onChange={(e) => setDone(e.currentTarget.checked)} /></div>
        {!orders.data ? <PageState queries={[orders]} /> : (
          <DataTable<WorkOrderView>
            rows={orders.data}
            rowKey={(v) => v.order.id}
            columns={[
              { title: t('Nalog'), render: ({ order: x }) => <><button type="button" className="link" onClick={() => show(x.id)}>{x.number}</button><span className="sub">{ORDER_KIND[x.kind]}</span></> },
              { title: t('Oprema'), render: (v) => <>{v.assetName}{v.places.length > 0 && <span className="sub">{v.places.join(', ')}</span>}</> },
              { title: t('Posao'), render: ({ order: x }) => <>{x.title}<span className="sub">{x.reportedBy}, {dt(x.reportedUtc)}</span></> },
              { title: t('Stanje'), render: ({ order: x }) => <><Pill tone={ORDER[x.status][1]}>{ORDER[x.status][0]}</Pill>{x.outOfService && !done && <Pill tone="bad">{t('van rada')}</Pill>}{x.waitingFor && <span className="sub">{x.waitingFor}</span>}</> },
              { title: t('Ko radi'), render: ({ order: x }) => x.assignedTo ?? '–' },
              { title: done ? t('Zatvoren') : t('Rok'), render: (v) => done ? dt(v.order.closedUtc) : <>{day(v.order.dueOn)}{v.late && <> <Pill tone="bad">{t('kasni')}</Pill></>}</> },
              { title: t('Sati'), num: true, render: (v) => fmt(v.hours, 1) },
              { title: t('Trošak'), num: true, render: (v) => money(v.cost) },
            ]}
          />
        )}
      </div>
      {reporting && <FaultModal onClose={() => setReporting(false)} onOpened={(r) => { setReporting(false); setDone(false); show(r.order.id, r.warnings) }} />}
      {opened && <OrderModal view={opened} warnings={warnings} onWarnings={setWarnings} onClose={() => setOpen(null)} />}
    </>
  )
}

function Signals({ signals, onOpened }: { signals: Signal[]; onOpened: (r: WorkOrderResult) => void }) {
  const run = useRunClosing()
  const { can } = useAuth()
  const [accepting, setAccepting] = useState<Signal | null>(null)
  const dismiss = async (s: Signal) => {
    const reason = await ask(t('Zašto upozorenje nije važno? Miruje 30 dana.'))
    if (reason === null) throw new Cancelled()
    return api('POST', '/maintenance/signals/dismiss', { key: s.key, reason, days: 30 })
  }
  return (
    <div className="card">
      <h2>{t('Oprema koja možda slabi')}</h2>
      <p className="muted">{t('Izračunato po pravilima iz podataka terminala, bez AI modela. Ništa se ne menja dok ne otvorite nalog.')}</p>
      {signals.map((s) => (
        <div key={s.key} className="proposal">
          <h3>{s.title}</h3>
          {s.evidence.map((e) => <div key={e}>{e}</div>)}
          <div className="muted">{s.advice}</div>
          {can(MANAGE) && <div className="row pad"><ActionButton small primary onClick={() => setAccepting(s)}>{t('Otvori nalog')}</ActionButton><ActionButton small onClick={() => run(() => dismiss(s), t('Sačuvano.'))}>{t('Nije važno')}</ActionButton></div>}
        </div>
      ))}
      {accepting && (
        <Modal opened onClose={() => setAccepting(null)} size={700} title={t('Nalog iz upozorenja')}>
          <FieldForm
            submitLabel={t('Otvori nalog')}
            initial={{ title: accepting.title, assignedTo: '', dueOn: null, outOfService: false }}
            fields={[{ k: 'title', label: t('Naslov *'), wide: true }, { k: 'assignedTo', label: t('Ko radi') }, { k: 'dueOn', label: t('Rok'), type: 'day' }, { k: 'outOfService', label: t('Oprema je van rada dok se nalog ne zatvori'), type: 'check' }]}
            onSubmit={async (v) => { const r = await run(() => api<WorkOrderResult>('POST', '/maintenance/signals/accept', { ...v, key: accepting.key }), t('Nalog je otvoren.')); if (r) { setAccepting(null); onOpened(r) } }}
          />
        </Modal>
      )}
    </div>
  )
}
