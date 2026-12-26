import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, NativeSelect } from '@mantine/core'
import { useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { AdditiveReceipt, StockAdjustment, Sublot, TankOverview, TankTransfer, Transaction } from '../../api/types'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill, StatusPill } from '../../components/Pill'
import { PageHeader } from '../../layout/PageHeader'
import { dt, fmt } from '../../lib/format'
import { nm, ofType, useLookups } from '../../lib/lookups'
import { notifyError } from '../../lib/notify'
import { askNumber, Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { useRunWithOverride } from '../../lib/useRunWithOverride'
import { AdditiveForm, TransferForm } from './StockForms'

const ADJUSTMENT: Record<StockAdjustment['kind'], string> = { ReconciliationLoss: 'Gubitak', ReconciliationGain: 'Dobitak', SublotClosing: 'Zatvaranje sublot-a' }

/** Zalihe po rezervoarima i sublot-ovima, poravnanje knjiženog sa izmerenim, transferi i prijem aditiva. */
export function StockPage() {
  const L = useLookups()
  const run = useRun()
  const runWithOverride = useRunWithOverride()
  const [params, setParams] = useSearchParams()
  const [form, setForm] = useState<'transfer' | 'additive' | null>(null)
  const tanks = useQuery({ queryKey: ['stock', 'tanks'], queryFn: () => api<TankOverview[]>('GET', '/stock/tanks') })
  const sublots = useQuery({ queryKey: ['stock', 'sublots'], queryFn: () => api<Sublot[]>('GET', '/stock/sublots') })
  const unassigned = useQuery({ queryKey: ['stock', 'unassigned'], queryFn: () => api<Transaction[]>('GET', '/stock/unassigned') })
  const adjustments = useQuery({ queryKey: ['stock', 'adjustments'], queryFn: () => api<StockAdjustment[]>('GET', '/stock/adjustments') })
  const transfers = useQuery({ queryKey: ['transfers'], queryFn: () => api<TankTransfer[]>('GET', '/transfers') })
  const additives = useQuery({ queryKey: ['additive-receipts'], queryFn: () => api<AdditiveReceipt[]>('GET', '/additive-receipts') })

  const header = <PageHeader title="Zalihe i poravnanje" />
  if (!tanks.data || !sublots.data || !unassigned.data || !adjustments.data || !transfers.data || !additives.data)
    return (
      <>
        {header}
        <PageState queries={[tanks, sublots, unassigned, adjustments, transfers, additives]} />
      </>
    )

  // Izabran rezervoar sužava spisak sublot-ova; ponovni klik na isti rezervoar vraća sve.
  const tankId = Number(params.get('rezervoar')) || null
  const showTank = (id: number | null) => setParams(id === null ? {} : { rezervoar: String(id) })
  const shown = sublots.data.filter((s) => tankId === null || s.tankId === tankId)
  // Gubici i ostaci zatvorenih sublot-ova knjiže se na teret interne kompanije.
  const internal = ofType(L, 'Internal')[0]
  const post = (path: string, body?: unknown) => () => api('POST', path, body)
  /** Pita za količinu; bez unosa ili uz odustajanje radnja se ne izvršava. */
  const quantity = async (label: string, initial: number) => {
    const value = await askNumber(label, initial)
    if (!value) throw new Cancelled()
    return value
  }

  const loss = (t: TankOverview) => {
    const sublot = sublots.data.filter((s) => s.tankId === t.tankId && s.active && !s.closed).sort((a, b) => b.remainingQuantity - a.remainingQuantity)[0]
    if (!sublot) return notifyError(new Error('Nema aktivnog sublot-a.'))
    if (!internal) return notifyError(new Error('Nema interne kompanije na čiji teret se gubitak knjiži.'))
    return run(async () => api('POST', '/stock/reconcile/loss', { sublotId: sublot.id, quantity: await quantity(`Gubitak u ${t.name} sa sublot-a ${sublot.number} (L15):`, Math.abs(t.differenceL ?? 0)), partnerId: internal.id, note: 'poravnanje' }), 'Gubitak proknjižen.')
  }
  const gain = (t: TankOverview) => run(async () => api('POST', '/stock/reconcile/gain', { tankId: t.tankId, quantity: await quantity(`Dobitak u ${t.name} (L15):`, t.differenceL ?? 0), note: 'poravnanje' }), 'Dobitak proknjižen.')
  const closeSublot = (s: Sublot) => {
    if (!internal) return notifyError(new Error('Nema interne kompanije na koju se ostatak knjiži.'))
    return run(async () => {
      if (!(await confirmAction(`Zatvoriti sublot ${s.number}? Ostatak ${fmt(s.remainingQuantity, 1)} L15 se knjiži na internu kompaniju.`))) throw new Cancelled()
      return api('POST', `/stock/sublots/${s.id}/close`, { partnerId: internal.id, note: 'zatvaranje' })
    }, 'Sublot zatvoren.')
  }
  const manualTransfer = (t: TankTransfer) => run(async () => api('POST', `/transfers/${t.id}/manual`, { quantity: await quantity(`Preneta količina za ${t.number} (L15):`, t.orderedQuantity) }), 'Transfer zaključen.')
  const startTransfer = (t: TankTransfer) =>
    runWithOverride((overrideReason) => api('POST', `/transfers/${t.id}/start`, overrideReason ? { overrideReason } : {}), 'Transfer pokrenut; preuzeta početna merenja.', 'Blokada premošćena.')

  // Rezervoar bez merenja (neispravan merač, prekid veze sa automatikom) nema razliku: knjiženo stanje ostaje, poravnanje se ne nudi.
  const diff = (t: TankOverview) => t.differenceL ?? null
  const difference = (t: TankOverview) => {
    const d = diff(t)
    if (d === null) return <span className="muted" title={t.measurementError ?? undefined}>–</span>
    return Math.abs(d) >= 1 ? <Pill tone={d < 0 ? 'bad' : 'warn'}>{fmt(d, 1)}</Pill> : <span className="muted">{fmt(d, 1)}</span>
  }
  const unmeasured = tanks.data.filter((t) => t.measurementError)
  const sublotNumber = (id: number) => sublots.data.find((x) => x.id === id)?.number || '#' + id
  const assignOptions = (materialId: number, needed: number) => sublots.data.filter((s) => s.materialId === materialId && s.active && !s.closed && s.remainingQuantity >= needed)

  return (
    <>
      {header}
      <div className="card">
        <h2>Rezervoari: knjiženo i izmereno</h2>
        {unmeasured.length > 0 && (
          <p className="notice-line" role="alert" title={unmeasured[0].measurementError ?? undefined}>
            {/* Kada nema nijednog merenja, uzrok je veza sa automatikom i piše u gornjoj traci; kada nema nekih, uzrok se ispisuje ovde. */}
            {unmeasured.length === tanks.data.length
              ? 'Merenja rezervoara trenutno nisu dostupna.'
              : `Merenje nije dostupno za: ${unmeasured.map((t) => t.name).join(', ')}. ${[...new Set(unmeasured.map((t) => t.measurementError))].join(' ')}`}{' '}
            Knjiženo stanje je prikazano; poravnanje se nudi tek kada merenje postoji.
          </p>
        )}
        <DataTable<TankOverview>
          rows={tanks.data}
          rowKey={(t) => t.tankId}
          columns={[
            {
              title: 'Rezervoar',
              render: (t) => (
                <a
                  href="#"
                  aria-current={tankId === t.tankId ? 'true' : undefined}
                  onClick={(event) => {
                    event.preventDefault()
                    showTank(tankId === t.tankId ? null : t.tankId)
                  }}
                >
                  {t.name}
                </a>
              ),
            },
            { title: 'Materijal', render: (t) => t.material },
            { title: 'Knjiženo L15', num: true, render: (t) => fmt(t.bookedL, 1) },
            { title: 'Bez sublot-a', num: true, render: (t) => (t.unassignedL ? fmt(t.unassignedL, 1) : '–') },
            { title: 'Izmereno L', num: true, render: (t) => fmt(t.measuredL) },
            { title: 'Razlika L', num: true, render: difference },
            { title: 'Nivo mm', num: true, render: (t) => fmt(t.levelMm) },
            { title: 'Sublot-ova', num: true, render: (t) => t.openSublots },
            {
              title: 'Poravnanje',
              render: (t) => (
                <div className="row">
                  {(diff(t) ?? 0) <= -1 && (
                    <ActionButton small onClick={() => loss(t)}>
                      Gubitak
                    </ActionButton>
                  )}
                  {(diff(t) ?? 0) >= 1 && (
                    <ActionButton small onClick={() => gain(t)}>
                      Dobitak
                    </ActionButton>
                  )}
                </div>
              ),
            },
          ]}
        />
      </div>
      <div className="card">
        <h2>
          Sublot-ovi{tankId ? ` – ${nm(L.tanks, tankId)}` : ''}
          {tankId && (
            <span>
              {' '}
              <ActionButton small onClick={() => showTank(null)}>
                svi rezervoari
              </ActionButton>
            </span>
          )}
        </h2>
        <DataTable<Sublot>
          rows={shown}
          rowKey={(s) => s.id}
          rowClass={(s) => (s.closed ? 'dim' : undefined)}
          columns={[
            { title: 'Broj', render: (s) => s.number },
            { title: 'Rezervoar', render: (s) => nm(L.tanks, s.tankId) },
            { title: 'Materijal', render: (s) => nm(L.materials, s.materialId) },
            { title: 'Nastao', render: (s) => dt(s.createdUtc) },
            { title: 'Poreklo', render: (s) => s.origin || '–' },
            { title: 'Primljeno', num: true, render: (s) => fmt(s.receivedQuantity, 1) },
            { title: 'Preostalo', num: true, render: (s) => fmt(s.remainingQuantity, 1) },
            { title: 'Stanje', render: (s) => (s.closed ? <Pill>zatvoren</Pill> : s.active ? <Pill tone="ok">aktivan</Pill> : <Pill tone="warn">neaktivan</Pill>) },
            {
              title: '',
              render: (s) =>
                s.closed ? (
                  ''
                ) : (
                  <div className="row">
                    <ActionButton small onClick={() => run(post(`/stock/sublots/${s.id}/active`, { active: !s.active }))}>
                      {s.active ? 'Deaktiviraj' : 'Aktiviraj'}
                    </ActionButton>
                    <ActionButton small danger label={`Zatvori sublot ${s.number}`} onClick={() => closeSublot(s)}>
                      Zatvori
                    </ActionButton>
                  </div>
                ),
            },
          ]}
        />
      </div>
      {unassigned.data.length > 0 && (
        <div className="card">
          <h2>Transakcije bez sublot-a</h2>
          <DataTable<Transaction>
            rows={unassigned.data}
            rowKey={(t) => t.id}
            columns={[
              { title: 'Transakcija', render: (t) => t.reference },
              { title: 'Nedodeljeno', render: (t) => t.unassigned.map((u) => `${nm(L.materials, u.materialId)} ${fmt(u.quantity, 1)} L (${nm(L.tanks, u.tankId)})`).join('; ') },
              {
                title: '',
                render: (t) =>
                  t.unassigned.map((u) => {
                    const options = assignOptions(u.materialId, u.quantity)
                    return (
                      <NativeSelect
                        key={u.materialId}
                        aria-label={`Sublot za ${nm(L.materials, u.materialId)}, transakcija ${t.reference}`}
                        w="auto"
                        display="inline-block"
                        value=""
                        onChange={(event) => {
                          const sublotId = Number(event.currentTarget.value)
                          if (sublotId) void run(post(`/stock/transactions/${t.id}/assign`, { materialId: u.materialId, sublotId }), 'Sublot dodeljen.')
                        }}
                        data={[{ value: '', label: options.length ? 'Dodeli sublot…' : 'nema sublot-a sa dovoljno količine' }, ...options.map((s) => ({ value: String(s.id), label: `${s.number} (${fmt(s.remainingQuantity)})` }))]}
                      />
                    )
                  }),
              },
            ]}
          />
        </div>
      )}
      <div className="card">
        <h2>
          Transferi iz rezervoara u rezervoar{' '}
          <ActionButton small onClick={() => setForm('transfer')}>
            + Novi transfer
          </ActionButton>
        </h2>
        <DataTable<TankTransfer>
          rows={transfers.data}
          rowKey={(t) => t.id}
          columns={[
            { title: 'Broj', render: (t) => t.number },
            { title: 'Status', render: (t) => <StatusPill status={t.status} /> },
            { title: 'Materijal', render: (t) => nm(L.materials, t.materialId) },
            { title: 'Izvor', render: (t) => `${nm(L.tanks, t.sourceTankId)} · ${sublotNumber(t.sourceSublotId)}` },
            { title: 'Odredište', render: (t) => nm(L.tanks, t.destinationTankId) },
            { title: 'Naručeno L15', num: true, render: (t) => fmt(t.orderedQuantity) },
            { title: 'Preneto L15', num: true, render: (t) => fmt(t.transferredQuantity, 1) },
            { title: 'Knjiženo po', render: (t) => (t.status !== 'Completed' ? '–' : t.manual ? 'ručnom unosu' : t.reference === 'Source' ? 'izvornom rezervoaru' : 'odredišnom rezervoaru') },
            {
              title: '',
              render: (t) => (
                <div className="row">
                  {t.status === 'Created' && (
                    <>
                      <ActionButton small primary onClick={() => startTransfer(t)}>
                        Start
                      </ActionButton>
                      <ActionButton small onClick={() => manualTransfer(t)}>
                        Ručni unos
                      </ActionButton>
                      <ActionButton small danger onClick={() => run(() => api('DELETE', '/transfers/' + t.id), 'Obrisano.')}>
                        Obriši
                      </ActionButton>
                    </>
                  )}
                  {t.status === 'InProgress' && (
                    <>
                      <ActionButton small primary onClick={() => run(() => api<TankTransfer>('POST', `/transfers/${t.id}/stop`), (r) => `Preneto ${fmt(r.transferredQuantity, 1)} L15.`)}>
                        Stop
                      </ActionButton>
                      <ActionButton small onClick={() => manualTransfer(t)}>
                        Ručni unos
                      </ActionButton>
                      <ActionButton small danger onClick={() => run(post(`/transfers/${t.id}/cancel`), 'Otkazano.')}>
                        Otkaži
                      </ActionButton>
                    </>
                  )}
                </div>
              ),
            },
          ]}
        />
      </div>
      <div className="card">
        <h2>
          Prijem aditiva iz IBC kontejnera{' '}
          <ActionButton small onClick={() => setForm('additive')}>
            + Novi prijem
          </ActionButton>
        </h2>
        <DataTable<AdditiveReceipt>
          rows={additives.data}
          rowKey={(r) => r.id}
          columns={[
            { title: 'Broj', render: (r) => r.number },
            { title: 'Status', render: (r) => <StatusPill status={r.status} /> },
            { title: 'Aditiv', render: (r) => nm(L.materials, r.materialId) },
            { title: 'Rezervoar', render: (r) => nm(L.tanks, r.tankId) },
            { title: 'Deklarisano L', num: true, render: (r) => fmt(r.declaredVolumeL) },
            { title: 'Primljeno L', num: true, render: (r) => fmt(r.receivedVolumeL, 1) },
            { title: 'Razlika L', num: true, render: (r) => (r.receivedVolumeL === null || r.receivedVolumeL === undefined ? '–' : fmt(r.declaredVolumeL - r.receivedVolumeL, 1)) },
            {
              title: '',
              render: (r) => (
                <div className="row">
                  {r.status === 'Created' && (
                    <ActionButton small primary onClick={() => run(post(`/additive-receipts/${r.id}/start`), 'Preuzete početne mere.')}>
                      Start
                    </ActionButton>
                  )}
                  {r.status === 'InProgress' && (
                    <ActionButton small primary onClick={() => run(() => api<AdditiveReceipt>('POST', `/additive-receipts/${r.id}/stop`), (x) => `Primljeno ${fmt(x.receivedVolumeL, 1)} L.`)}>
                      Stop
                    </ActionButton>
                  )}
                  {(r.status === 'Created' || r.status === 'InProgress') && (
                    <ActionButton small danger onClick={() => run(post(`/additive-receipts/${r.id}/cancel`), 'Otkazano.')}>
                      Otkaži
                    </ActionButton>
                  )}
                  {r.documentId && (
                    <Button component="a" size="compact-sm" fz="xs" href={`/api/documents/${r.documentId}/html`} target="_blank" rel="noopener">
                      Izveštaj
                    </Button>
                  )}
                </div>
              ),
            },
          ]}
        />
      </div>
      <div className="card">
        <h2>Poravnanja i zatvaranja</h2>
        <DataTable<StockAdjustment>
          rows={adjustments.data}
          rowKey={(a) => a.id}
          columns={[
            { title: 'Vreme', render: (a) => dt(a.atUtc) },
            { title: 'Vrsta', render: (a) => ADJUSTMENT[a.kind] },
            { title: 'Rezervoar', render: (a) => nm(L.tanks, a.tankId) },
            { title: 'Količina L15', num: true, render: (a) => fmt(a.quantity, 1) },
            { title: 'Na teret', render: (a) => (a.partnerId ? nm(L.companies, a.partnerId) : '–') },
            { title: 'Operater', render: (a) => a.operator || '–' },
          ]}
        />
      </div>
      {form === 'transfer' && <TransferForm sublots={sublots.data} onClose={() => setForm(null)} />}
      {form === 'additive' && <AdditiveForm onClose={() => setForm(null)} />}
    </>
  )
}
