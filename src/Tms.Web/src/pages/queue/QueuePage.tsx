import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Checkbox, NativeSelect } from '@mantine/core'
import { Link } from 'react-router'
import { api, ApiError } from '../../api/client'
import type { Arm, Bay, QueueRow, QueueView } from '../../api/types'
import { ActionButton } from '../../components/ActionButton'
import { CommitNumberInput } from '../../components/CommitNumberInput'
import { DataTable, type Column } from '../../components/DataTable'
import { FieldForm, type Field } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { StatusPill } from '../../components/Pill'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { LIVE } from '../../lib/live'
import { nm, useLookups } from '../../lib/lookups'
import { useAuth } from '../../auth/context'
import { ask, Cancelled } from '../../lib/prompts'
import { useRefreshLookups, useRun } from '../../lib/useRun'
import { QueueAdvice } from './QueueAdvice'
import { ShipmentDetailModal } from '../shipments/ShipmentDetail'

const SETTINGS: Field[] = [
  { k: 'running', label: t('Automatski red čekanja uključen'), type: 'check' },
  { k: 'priorityEnabled', label: t('Prioritet kompanija uključen'), type: 'check' },
  {
    k: 'nextCallSignal',
    label: t('Sledeće vozilo se poziva'),
    type: 'select',
    raw: true,
    required: true,
    options: () => [
      ['ShipmentLoaded', t('kada nalog pređe u Utovareno')],
      ['DocumentDeskCardRead', t('po očitavanju kartice na mestu štampe')],
      ['ExitGateCardRead', t('po očitavanju kartice na izlazu')],
    ],
  },
  { k: 'thresholdPercent', label: t('Prag utovarenosti %'), type: 'number', hint: t('0 = ne koristi se') },
  { k: 'callTimeoutMinutes', label: t('Rok za javljanje na rampi (min)'), type: 'number', hint: t('0 = bez provere') },
  { k: 'displayMessage', label: t('Poruka vozačima na displeju'), wide: true },
]

/** Red čekanja za utovar autocisterni: redosled vozila, podešavanja automatskog reda i ostrva koja u njemu učestvuju. */
export function QueuePage() {
  const L = useLookups()
  const run = useRun()
  const refreshLookups = useRefreshLookups()
  const { can } = useAuth()
  const queue = useQuery({ queryKey: ['queue'], queryFn: () => api<QueueView>('GET', '/queue'), ...LIVE })
  const [openShipment, setOpenShipment] = useState<number | null>(null)
  // Menja se kada čuvanje podešavanja odbije servis jer ih je neko u međuvremenu izmenio; forma tada kreće od novih vrednosti.
  const [settingsRound, setSettingsRound] = useState(0)

  const header = <PageHeader title={t('Red čekanja')} />
  if (!queue.data)
    return (
      <>
        {header}
        <PageState queries={[queue]} />
      </>
    )

  const { entries, settings } = queue.data
  const waiting = entries.filter((e) => e.entry.status === 'Waiting')
  const loadBays = L.bays.filter((b) => b.kind === 'TruckLoading')

  const post = (path: string, body?: unknown) => () => api('POST', path, body)
  // Ostrvo i ruka su u šifarnicima, pa se posle izmene oni čitaju ponovo (sa novom verzijom zapisa).
  const saveBay = (bay: Bay) =>
    run(async () => {
      await api('PUT', '/bays/' + bay.id, bay)
      await refreshLookups()
    })
  const saveArm = (arm: Arm) =>
    run(async () => {
      await api('PUT', '/arms/' + arm.id, arm)
      await refreshLookups()
    })
  const remove = (e: QueueRow) =>
    run(async () => {
      const reason = await ask(t('Razlog uklanjanja iz reda:'), t('vozač odustao'))
      if (reason === null) throw new Cancelled()
      return api('DELETE', `/queue/${e.entry.id}?reason=${encodeURIComponent(reason)}`)
    }, t('Uklonjeno iz reda.'))
  const saveSettings = (values: Record<string, unknown>) =>
    run(
      () => api('PUT', '/queue/settings', values),
      t('Podešavanja sačuvana.'),
      (error) => {
        if (error instanceof ApiError && error.status === 409) setSettingsRound((n) => n + 1)
      },
    ).then(() => undefined)

  const rowActions = (e: QueueRow) => {
    const status = e.entry.status
    const position = waiting.indexOf(e)
    return (
      <div className="row">
        {status === 'Waiting' && (
          <>
            <ActionButton small label={t('Pomeri {vehicle} napred', { vehicle: e.registration })} onClick={() => run(post(`/queue/${e.entry.id}/move`, { position: Math.max(0, position - 1) }))}>
              ↑
            </ActionButton>
            <ActionButton small label={t('Pomeri {vehicle} nazad', { vehicle: e.registration })} onClick={() => run(post(`/queue/${e.entry.id}/move`, { position: position + 1 }))}>
              ↓
            </ActionButton>
            <NativeSelect
              aria-label={t('Dodeli ostrvo vozilu {vehicle}', { vehicle: e.registration })}
              value=""
              onChange={(event) => {
                const bayId = Number(event.currentTarget.value)
                if (bayId) void run(post(`/queue/${e.entry.id}/assign`, { bayId }), t('Ostrvo dodeljeno.'))
              }}
              data={[{ value: '', label: t('Dodeli ostrvo…') }, ...loadBays.map((b) => ({ value: String(b.id), label: b.name }))]}
            />
          </>
        )}
        {status !== 'Waiting' && status !== 'Completed' && !e.entry.slotReleased && (
          <ActionButton small onClick={() => run(post(`/queue/${e.entry.id}/release`), t('Ostrvo oslobođeno.'))}>
            {t('Oslobodi ostrvo')}
          </ActionButton>
        )}
        {status !== 'Loading' && (
          <ActionButton small danger onClick={() => remove(e)}>
            {t('Ukloni')}
          </ActionButton>
        )}
      </div>
    )
  }

  const columns: Column<QueueRow>[] = [
    { title: t('Red. br.'), render: (e) => e.entry.queueNumber },
    {
      title: t('Vozilo'),
      render: (e) => (
        // Klik otvara nalog ovde, preko reda čekanja; ista veza u novoj kartici vodi na ekran Nalozi.
        <Link
          to={`/nalozi/${e.entry.shipmentId}`}
          onClick={(event) => {
            event.preventDefault()
            setOpenShipment(e.entry.shipmentId)
          }}
        >
          {e.registration}
        </Link>
      ),
    },
    { title: t('Nalog'), render: (e) => e.shipmentNumber },
    { title: t('Prioritet'), render: (e) => (e.entry.priority === 0 ? t('operater') : e.entry.priority === 9 ? '–' : e.entry.priority) },
    { title: t('Status'), render: (e) => <StatusPill status={e.entry.status} /> },
    { title: t('Ostrvo'), render: (e) => e.bay || '–' },
    { title: t('Redosled ruku'), render: (e) => e.plan.map((p) => t('K{compartment}→{arm}', { compartment: p.compartmentNo, arm: p.arm })).join(', ') || e.entry.waitingReason || '–' },
    {
      title: t('Napredak'),
      render: (e) => (
        <div className="row">
          <div className="bar" role="progressbar" aria-label={t('Utovarenost vozila {vehicle}', { vehicle: e.registration })} aria-valuenow={e.progress} aria-valuemin={0} aria-valuemax={100}>
            <i style={{ width: `${e.progress}%` }} />
          </div>
          {e.progress}%
        </div>
      ),
    },
    { title: '', render: rowActions },
  ]

  const bayColumns: Column<Bay>[] = [
    { title: t('Ostrvo'), render: (b) => b.name },
    { title: t('U redu čekanja'), render: (b) => <Checkbox aria-label={t('Ostrvo {bay} u automatskom redu', { bay: b.name })} checked={b.queueEnabled} onChange={(event) => void saveBay({ ...b, queueEnabled: event.currentTarget.checked })} /> },
    { title: t('Najviše vozila'), render: (b) => <CommitNumberInput label={t('Najviše vozila na ostrvu {bay}', { bay: b.name })} min={1} value={b.maxVehicles} onCommit={(maxVehicles) => void saveBay({ ...b, maxVehicles })} /> },
    {
      title: t('Ruke (aktivna / recept)'),
      render: (b) => (
        <div className="row">
          {L.arms
            .filter((a) => a.bayId === b.id)
            .map((a) => {
              const on = a.active && a.recipeActive
              return (
                <label key={a.id} className={on ? 'pill ok' : 'pill bad'}>
                  <input type="checkbox" checked={on} onChange={(event) => void saveArm({ ...a, active: event.currentTarget.checked, recipeActive: event.currentTarget.checked })} />
                  {` ${a.name} · ${nm(L.products, a.productId)}`}
                </label>
              )
            })}
        </div>
      ),
    },
  ]

  return (
    <>
      {header}
      <div className="card">
        <DataTable columns={columns} rows={entries} rowKey={(e) => e.entry.id} />
      </div>
      {waiting.length > 1 && can('queue.manage') && <QueueAdvice />}
      <div className="card">
        <h2>{t('Podešavanja')}</h2>
        <FieldForm key={settingsRound} fields={SETTINGS} initial={settings} onSubmit={saveSettings} />
      </div>
      <div className="card">
        <h2>{t('Ostrva u automatskom redu')}</h2>
        <DataTable columns={bayColumns} rows={loadBays} rowKey={(b) => b.id} />
      </div>
      {openShipment !== null && <ShipmentDetailModal id={openShipment} onClose={() => setOpenShipment(null)} />}
    </>
  )
}
