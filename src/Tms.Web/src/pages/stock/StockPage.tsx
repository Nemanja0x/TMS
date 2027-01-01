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
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { dt, fmt } from '../../lib/format'
import { nm, ofType, useLookups } from '../../lib/lookups'
import { notifyError } from '../../lib/notify'
import { askNumber, Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { useRunWithOverride } from '../../lib/useRunWithOverride'
import { AdditiveForm, TransferForm } from './StockForms'

const ADJUSTMENT: Record<StockAdjustment['kind'], string> = { ReconciliationLoss: t('Gubitak'), ReconciliationGain: t('Dobitak'), SublotClosing: t('Zatvaranje sublot-a') }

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

  const header = <PageHeader title={t('Zalihe i poravnanje')} />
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

  const loss = (tank: TankOverview) => {
    const sublot = sublots.data.filter((s) => s.tankId === tank.tankId && s.active && !s.closed).sort((a, b) => b.remainingQuantity - a.remainingQuantity)[0]
    if (!sublot) return notifyError(new Error(t('Nema aktivnog sublot-a.')))
    if (!internal) return notifyError(new Error(t('Nema interne kompanije na čiji teret se gubitak knjiži.')))
    return run(async () => api('POST', '/stock/reconcile/loss', { sublotId: sublot.id, quantity: await quantity(t('Gubitak u {tank} sa sublot-a {batch} (L15):', { tank: tank.name, batch: sublot.number }), Math.abs(tank.differenceL ?? 0)), partnerId: internal.id, note: t('poravnanje') }), t('Gubitak proknjižen.'))
  }
  const gain = (tank: TankOverview) => run(async () => api('POST', '/stock/reconcile/gain', { tankId: tank.tankId, quantity: await quantity(t('Dobitak u {tank} (L15):', { tank: tank.name }), tank.differenceL ?? 0), note: t('poravnanje') }), t('Dobitak proknjižen.'))
  const closeSublot = (s: Sublot) => {
    if (!internal) return notifyError(new Error(t('Nema interne kompanije na koju se ostatak knjiži.')))
    return run(async () => {
      if (!(await confirmAction(t('Zatvoriti sublot {batch}? Ostatak {quantity} L15 se knjiži na internu kompaniju.', { batch: s.number, quantity: fmt(s.remainingQuantity, 1) })))) throw new Cancelled()
      return api('POST', `/stock/sublots/${s.id}/close`, { partnerId: internal.id, note: t('zatvaranje') })
    }, t('Sublot zatvoren.'))
  }
  const manualTransfer = (transfer: TankTransfer) => run(async () => api('POST', `/transfers/${transfer.id}/manual`, { quantity: await quantity(t('Preneta količina za {number} (L15):', { number: transfer.number }), transfer.orderedQuantity) }), t('Transfer zaključen.'))
  const startTransfer = (transfer: TankTransfer) =>
    runWithOverride((overrideReason) => api('POST', `/transfers/${transfer.id}/start`, overrideReason ? { overrideReason } : {}), t('Transfer pokrenut; preuzeta početna merenja.'), t('Blokada premošćena.'))

  // Rezervoar bez merenja (neispravan merač, prekid veze sa automatikom) nema razliku: knjiženo stanje ostaje, poravnanje se ne nudi.
  const diff = (tank: TankOverview) => tank.differenceL ?? null
  const difference = (tank: TankOverview) => {
    const d = diff(tank)
    if (d === null) return <span className="muted" title={tank.measurementError ?? undefined}>–</span>
    return Math.abs(d) >= 1 ? <Pill tone={d < 0 ? 'bad' : 'warn'}>{fmt(d, 1)}</Pill> : <span className="muted">{fmt(d, 1)}</span>
  }
  const unmeasured = tanks.data.filter((tank) => tank.measurementError)
  const sublotNumber = (id: number) => sublots.data.find((x) => x.id === id)?.number || '#' + id
  const assignOptions = (materialId: number, needed: number) => sublots.data.filter((s) => s.materialId === materialId && s.active && !s.closed && s.remainingQuantity >= needed)

  return (
    <>
      {header}
      <div className="card">
        <h2>{t('Rezervoari: knjiženo i izmereno')}</h2>
        {unmeasured.length > 0 && (
          <p className="notice-line" role="alert" title={unmeasured[0].measurementError ?? undefined}>
            {/* Kada nema nijednog merenja, uzrok je veza sa automatikom i piše u gornjoj traci; kada nema nekih, uzrok se ispisuje ovde. */}
            {unmeasured.length === tanks.data.length
              ? t('Merenja rezervoara trenutno nisu dostupna.')
              : t('Merenje nije dostupno za: {tanks}. {reasons}', { tanks: unmeasured.map((tank) => tank.name).join(', '), reasons: [...new Set(unmeasured.map((tank) => tank.measurementError))].join(' ') })}{' '}
            {t('Knjiženo stanje je prikazano; poravnanje se nudi tek kada merenje postoji.')}
          </p>
        )}
        <DataTable<TankOverview>
          rows={tanks.data}
          rowKey={(tank) => tank.tankId}
          columns={[
            {
              title: t('Rezervoar'),
              render: (tank) => (
                <a
                  href="#"
                  aria-current={tankId === tank.tankId ? 'true' : undefined}
                  onClick={(event) => {
                    event.preventDefault()
                    showTank(tankId === tank.tankId ? null : tank.tankId)
                  }}
                >
                  {tank.name}
                </a>
              ),
            },
            { title: t('Materijal'), render: (tank) => tank.material },
            { title: t('Knjiženo L15'), num: true, render: (tank) => fmt(tank.bookedL, 1) },
            { title: t('Bez sublot-a'), num: true, render: (tank) => (tank.unassignedL ? fmt(tank.unassignedL, 1) : '–') },
            { title: t('Izmereno L'), num: true, render: (tank) => fmt(tank.measuredL) },
            { title: t('Razlika L'), num: true, render: difference },
            { title: t('Nivo mm'), num: true, render: (tank) => fmt(tank.levelMm) },
            { title: t('Sublot-ova'), num: true, render: (tank) => tank.openSublots },
            {
              title: t('Poravnanje'),
              render: (tank) => (
                <div className="row">
                  {(diff(tank) ?? 0) <= -1 && (
                    <ActionButton small onClick={() => loss(tank)}>
                      {t('Gubitak')}
                    </ActionButton>
                  )}
                  {(diff(tank) ?? 0) >= 1 && (
                    <ActionButton small onClick={() => gain(tank)}>
                      {t('Dobitak')}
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
          {tankId ? t('Sublot-ovi – {tank}', { tank: nm(L.tanks, tankId) }) : t('Sublot-ovi')}
          {tankId && (
            <span>
              {' '}
              <ActionButton small onClick={() => showTank(null)}>
                {t('svi rezervoari')}
              </ActionButton>
            </span>
          )}
        </h2>
        <DataTable<Sublot>
          rows={shown}
          rowKey={(s) => s.id}
          rowClass={(s) => (s.closed ? 'dim' : undefined)}
          columns={[
            { title: t('Broj'), render: (s) => s.number },
            { title: t('Rezervoar'), render: (s) => nm(L.tanks, s.tankId) },
            { title: t('Materijal'), render: (s) => nm(L.materials, s.materialId) },
            { title: t('Nastao'), render: (s) => dt(s.createdUtc) },
            { title: t('Poreklo'), render: (s) => s.origin || '–' },
            { title: t('Primljeno'), num: true, render: (s) => fmt(s.receivedQuantity, 1) },
            { title: t('Preostalo'), num: true, render: (s) => fmt(s.remainingQuantity, 1) },
            { title: t('Stanje'), render: (s) => (s.closed ? <Pill>{t('zatvoren')}</Pill> : s.active ? <Pill tone="ok">{t('aktivan')}</Pill> : <Pill tone="warn">{t('neaktivan')}</Pill>) },
            {
              title: '',
              render: (s) =>
                s.closed ? (
                  ''
                ) : (
                  <div className="row">
                    <ActionButton small onClick={() => run(post(`/stock/sublots/${s.id}/active`, { active: !s.active }))}>
                      {s.active ? t('Deaktiviraj') : t('Aktiviraj')}
                    </ActionButton>
                    <ActionButton small danger label={t('Zatvori sublot {batch}', { batch: s.number })} onClick={() => closeSublot(s)}>
                      {t('Zatvori')}
                    </ActionButton>
                  </div>
                ),
            },
          ]}
        />
      </div>
      {unassigned.data.length > 0 && (
        <div className="card">
          <h2>{t('Transakcije bez sublot-a')}</h2>
          <DataTable<Transaction>
            rows={unassigned.data}
            rowKey={(tx) => tx.id}
            columns={[
              { title: t('Transakcija'), render: (tx) => tx.reference },
              { title: t('Nedodeljeno'), render: (tx) => tx.unassigned.map((u) => `${nm(L.materials, u.materialId)} ${fmt(u.quantity, 1)} L (${nm(L.tanks, u.tankId)})`).join('; ') },
              {
                title: '',
                render: (tx) =>
                  tx.unassigned.map((u) => {
                    const options = assignOptions(u.materialId, u.quantity)
                    return (
                      <NativeSelect
                        key={u.materialId}
                        aria-label={t('Sublot za {material}, transakcija {transaction}', { material: nm(L.materials, u.materialId), transaction: tx.reference })}
                        w="auto"
                        display="inline-block"
                        value=""
                        onChange={(event) => {
                          const sublotId = Number(event.currentTarget.value)
                          if (sublotId) void run(post(`/stock/transactions/${tx.id}/assign`, { materialId: u.materialId, sublotId }), t('Sublot dodeljen.'))
                        }}
                        data={[{ value: '', label: options.length ? t('Dodeli sublot…') : t('nema sublot-a sa dovoljno količine') }, ...options.map((s) => ({ value: String(s.id), label: `${s.number} (${fmt(s.remainingQuantity)})` }))]}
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
          {t('Transferi iz rezervoara u rezervoar')}{' '}
          <ActionButton small onClick={() => setForm('transfer')}>
            {t('+ Novi transfer')}
          </ActionButton>
        </h2>
        <DataTable<TankTransfer>
          rows={transfers.data}
          rowKey={(transfer) => transfer.id}
          columns={[
            { title: t('Broj'), render: (transfer) => transfer.number },
            { title: t('Status'), render: (transfer) => <StatusPill status={transfer.status} /> },
            { title: t('Materijal'), render: (transfer) => nm(L.materials, transfer.materialId) },
            { title: t('Izvor'), render: (transfer) => `${nm(L.tanks, transfer.sourceTankId)} · ${sublotNumber(transfer.sourceSublotId)}` },
            { title: t('Odredište'), render: (transfer) => nm(L.tanks, transfer.destinationTankId) },
            { title: t('Naručeno L15'), num: true, render: (transfer) => fmt(transfer.orderedQuantity) },
            { title: t('Preneto L15'), num: true, render: (transfer) => fmt(transfer.transferredQuantity, 1) },
            { title: t('Knjiženo po'), render: (transfer) => (transfer.status !== 'Completed' ? '–' : transfer.manual ? t('ručnom unosu') : transfer.reference === 'Source' ? t('izvornom rezervoaru') : t('odredišnom rezervoaru')) },
            {
              title: '',
              render: (transfer) => (
                <div className="row">
                  {transfer.status === 'Created' && (
                    <>
                      <ActionButton small primary onClick={() => startTransfer(transfer)}>
                        {t('Start')}
                      </ActionButton>
                      <ActionButton small onClick={() => manualTransfer(transfer)}>
                        {t('Ručni unos')}
                      </ActionButton>
                      <ActionButton small danger onClick={() => run(() => api('DELETE', '/transfers/' + transfer.id), t('Obrisano.'))}>
                        {t('Obriši')}
                      </ActionButton>
                    </>
                  )}
                  {transfer.status === 'InProgress' && (
                    <>
                      <ActionButton small primary onClick={() => run(() => api<TankTransfer>('POST', `/transfers/${transfer.id}/stop`), (r) => t('Preneto {quantity} L15.', { quantity: fmt(r.transferredQuantity, 1) }))}>
                        {t('Stop')}
                      </ActionButton>
                      <ActionButton small onClick={() => manualTransfer(transfer)}>
                        {t('Ručni unos')}
                      </ActionButton>
                      <ActionButton small danger onClick={() => run(post(`/transfers/${transfer.id}/cancel`), t('Otkazano.'))}>
                        {t('Otkaži')}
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
          {t('Prijem aditiva iz IBC kontejnera')}{' '}
          <ActionButton small onClick={() => setForm('additive')}>
            {t('+ Novi prijem')}
          </ActionButton>
        </h2>
        <DataTable<AdditiveReceipt>
          rows={additives.data}
          rowKey={(r) => r.id}
          columns={[
            { title: t('Broj'), render: (r) => r.number },
            { title: t('Status'), render: (r) => <StatusPill status={r.status} /> },
            { title: t('Aditiv'), render: (r) => nm(L.materials, r.materialId) },
            { title: t('Rezervoar'), render: (r) => nm(L.tanks, r.tankId) },
            { title: t('Deklarisano L'), num: true, render: (r) => fmt(r.declaredVolumeL) },
            { title: t('Primljeno L'), num: true, render: (r) => fmt(r.receivedVolumeL, 1) },
            { title: t('Razlika L'), num: true, render: (r) => (r.receivedVolumeL === null || r.receivedVolumeL === undefined ? '–' : fmt(r.declaredVolumeL - r.receivedVolumeL, 1)) },
            {
              title: '',
              render: (r) => (
                <div className="row">
                  {r.status === 'Created' && (
                    <ActionButton small primary onClick={() => run(post(`/additive-receipts/${r.id}/start`), t('Preuzete početne mere.'))}>
                      {t('Start')}
                    </ActionButton>
                  )}
                  {r.status === 'InProgress' && (
                    <ActionButton small primary onClick={() => run(() => api<AdditiveReceipt>('POST', `/additive-receipts/${r.id}/stop`), (x) => t('Primljeno {quantity} L.', { quantity: fmt(x.receivedVolumeL, 1) }))}>
                      {t('Stop')}
                    </ActionButton>
                  )}
                  {(r.status === 'Created' || r.status === 'InProgress') && (
                    <ActionButton small danger onClick={() => run(post(`/additive-receipts/${r.id}/cancel`), t('Otkazano.'))}>
                      {t('Otkaži')}
                    </ActionButton>
                  )}
                  {r.documentId && (
                    <Button component="a" size="compact-sm" fz="xs" href={`/api/documents/${r.documentId}/html`} target="_blank" rel="noopener">
                      {t('Izveštaj')}
                    </Button>
                  )}
                </div>
              ),
            },
          ]}
        />
      </div>
      <div className="card">
        <h2>{t('Poravnanja i zatvaranja')}</h2>
        <DataTable<StockAdjustment>
          rows={adjustments.data}
          rowKey={(a) => a.id}
          columns={[
            { title: t('Vreme'), render: (a) => dt(a.atUtc) },
            { title: t('Vrsta'), render: (a) => ADJUSTMENT[a.kind] },
            { title: t('Rezervoar'), render: (a) => nm(L.tanks, a.tankId) },
            { title: t('Količina L15'), num: true, render: (a) => fmt(a.quantity, 1) },
            { title: t('Na teret'), render: (a) => (a.partnerId ? nm(L.companies, a.partnerId) : '–') },
            { title: t('Operater'), render: (a) => a.operator || '–' },
          ]}
        />
      </div>
      {form === 'transfer' && <TransferForm sublots={sublots.data} onClose={() => setForm(null)} />}
      {form === 'additive' && <AdditiveForm onClose={() => setForm(null)} />}
    </>
  )
}
