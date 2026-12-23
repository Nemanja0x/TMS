import { Fragment, useState, type ReactNode } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Button, Loader, Modal, NativeSelect } from '@mantine/core'
import { Navigate, useNavigate, useParams, useSearchParams } from 'react-router'
import { api, ApiError, OVERRIDE_REQUIRED } from '../../api/client'
import type { ErpPosting, LogEntry, RailSummary, Segment, ShipmentDetail, ShipmentStatus, TankMeasurement, Transaction } from '../../api/types'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { Pill, StatusPill } from '../../components/Pill'
import { dt, fmt, statusLabel } from '../../lib/format'
import { byId, goodsName, nm, useLookups } from '../../lib/lookups'
import { notifyError, notifyOk } from '../../lib/notify'
import { ask } from '../../lib/prompts'
import { refreshData, useRun } from '../../lib/useRun'
import { DeviationText } from './DeviationText'
import { RailPanel } from './RailPanel'

/** Nalog otvoren sa liste; adresa nosi broj naloga, pa se može poslati kolegi ili osvežiti. */
export function ShipmentDetailRoute() {
  const { id } = useParams()
  const navigate = useNavigate()
  const [params] = useSearchParams()
  const list = { pathname: '/nalozi', search: params.toString() }
  const shipmentId = Number(id)
  if (!Number.isInteger(shipmentId) || shipmentId <= 0) return <Navigate to={list} replace />
  return <ShipmentDetailModal id={shipmentId} onClose={() => navigate(list)} />
}

export function ShipmentDetailModal({ id, onClose }: { id: number; onClose: () => void }) {
  const detail = useQuery({ queryKey: ['shipment', id], queryFn: () => api<ShipmentDetail>('GET', '/shipments/' + id) })
  const title = detail.data ? (
    <>
      Nalog {detail.data.shipment.number} <StatusPill status={detail.data.shipment.status} />
    </>
  ) : (
    'Nalog'
  )
  return (
    <Modal opened onClose={onClose} size={1280} title={title} yOffset={40}>
      {detail.isPending ? <Loader size="sm" /> : detail.isError ? <>Greška pri učitavanju: {detail.error.message}</> : <ShipmentDetailBody d={detail.data} onClose={onClose} />}
    </Modal>
  )
}

/** Ručna promena statusa koju operater sme da uradi iz datog statusa. */
const MANUAL: Partial<Record<ShipmentStatus, ShipmentStatus[]>> = {
  Created: ['Cancelled'],
  InProgress: ['Created'],
  PartiallyLoaded: ['Created', 'Loaded'],
  Loaded: ['PartiallyLoaded', 'Processed'],
  Processed: ['Loaded'],
  Error: ['PartiallyLoaded'],
}

const measurement = (m: TankMeasurement | null | undefined) => (m ? `${fmt(m.volumeL)} L · ${fmt(m.levelMm)} mm · ${fmt(m.temperatureC, 1)} °C` : '–')

function ShipmentDetailBody({ d, onClose }: { d: ShipmentDetail; onClose: () => void }) {
  const L = useLookups()
  const run = useRun()
  const queryClient = useQueryClient()
  const s = d.shipment
  const id = s.id
  const isRail = s.type === 'RailLoading' || s.type === 'RailReceipt'
  const isLoad = s.type === 'TruckLoading' || s.type === 'RailLoading'
  const rail = useQuery({ queryKey: ['rail', id], queryFn: () => api<RailSummary>('GET', `/rail/${id}/summary`), enabled: isRail })
  // Izabrana ruka za istovar, po broju segmenta.
  const [armChoice, setArmChoice] = useState<Record<number, string>>({})

  const post = (path: string, body?: unknown) => () => api('POST', path, body)
  const open = s.status === 'Created' || s.status === 'PartiallyLoaded'
  const manual = (MANUAL[s.status] ?? []).filter((t) => s.type === 'TruckLoading' || (t !== 'Processed' && s.status !== 'Processed'))
  const unloadArms = L.arms.filter((a) => byId(L.bays, a.bayId)?.kind === 'TruckUnloading')

  const enterDetails = async () => {
    const number = await ask(s.type === 'Return' ? 'Interni broj povraćaja:' : 'Interni broj prijema:', s.internalNumber || '')
    if (number === null) return
    const leader = (await ask('VSPO (vođa smene):', s.shiftLeader || '')) ?? ''
    await run(post(`/receipts/${id}/details`, { internalNumber: number, shiftLeader: leader, grossKg: s.grossWeighedKg, tareKg: s.tareWeighedKg }))
  }
  // Istovar može biti blokiran (npr. rezervoar nije spreman); operater sa pravom premošćenja unosi razlog i nastavlja.
  const startUnloading = async (segment: Segment, armId: number) => {
    const start = (reason: string | null) => api('POST', `/receipts/${id}/start`, { segmentNumber: segment.number, armId, tankId: segment.tankId, overrideReason: reason })
    try {
      await start(null)
      notifyOk('Istovar pokrenut.')
      await refreshData(queryClient)
    } catch (error) {
      if (!(error instanceof ApiError) || !error.details.includes(OVERRIDE_REQUIRED)) return notifyError(error)
      const reason = await ask(error.message + '\n\nRazlog premošćenja:')
      if (!reason) return
      await run(() => start(reason), 'Blokada premošćena; istovar pokrenut.')
    }
  }
  const enterWeights = async () => {
    const gross = await ask('BRUTO kg:', s.grossWeighedKg ?? '')
    if (gross === null) return
    const tare = await ask('TARA kg:', s.tareWeighedKg ?? '')
    if (tare === null) return
    await run(post(`/receipts/${id}/details`, { grossKg: gross === '' ? null : Number(gross), tareKg: tare === '' ? null : Number(tare) }))
  }
  const postByClaim = async () => {
    const volume = await ask('Zapremina L15 za knjiženje:')
    if (!volume) return
    const mass = await ask('Masa kg za knjiženje:')
    if (!mass) return
    await run(post(`/receipts/${id}/post`, { mode: 'Claim', volumeL15: Number(volume), massKg: Number(mass) }))
  }

  const actions: ReactNode[] = []
  if (isLoad && !isRail && open && !d.queue)
    actions.push(
      <ActionButton key="enqueue" primary onClick={() => run(post(`/shipments/${id}/enqueue`, { priority: false }))}>
        Dodaj u red
      </ActionButton>,
      <ActionButton key="enqueue-priority" onClick={() => run(post(`/shipments/${id}/enqueue`, { priority: true }))}>
        Dodaj prioritetno
      </ActionButton>,
    )
  if (!isLoad && !isRail && open) {
    actions.push(
      <ActionButton key="details" onClick={enterDetails}>
        Unesi interni broj i VSPO
      </ActionButton>,
    )
    for (const segment of s.segments.filter((x) => x.status !== 'Done')) {
      const options = unloadArms.filter((a) => !a.materialId || a.materialId === segment.materialId)
      const chosen = armChoice[segment.number] ?? String(options[0]?.id ?? '')
      actions.push(
        <span key={`unload-${segment.number}`} className="row">
          <NativeSelect aria-label={`Ruka za istovar, segment ${segment.number}`} value={chosen} onChange={(e) => setArmChoice({ ...armChoice, [segment.number]: e.currentTarget.value })} data={options.map((a) => ({ value: String(a.id), label: a.name }))} />
          <ActionButton primary onClick={() => startUnloading(segment, Number(chosen))}>{`Pokreni istovar (segment ${segment.number})`}</ActionButton>
        </span>,
      )
    }
  }
  if (!isLoad && !isRail && (s.status === 'Loaded' || s.status === 'PartiallyLoaded'))
    actions.push(
      <ActionButton key="final" onClick={() => run(post(`/receipts/${id}/final-measurement`))}>
        Preuzmi završne mere rezervoara
      </ActionButton>,
    )
  if (s.type === 'TruckReceipt' && s.status === 'Loaded')
    actions.push(
      <ActionButton key="weights" onClick={enterWeights}>
        Unesi vagu (bruto/tara)
      </ActionButton>,
      <ActionButton key="post" primary onClick={() => run(post(`/receipts/${id}/post`, { mode: 'Declared' }))}>
        Knjiži po deklarisanoj količini
      </ActionButton>,
      <ActionButton key="post-no-erp" onClick={() => run(post(`/receipts/${id}/post`, { mode: 'Declared', skipErp: true }))}>
        Knjiži bez slanja u ERP
      </ActionButton>,
      <ActionButton key="post-claim" onClick={postByClaim}>
        Knjiži po reklamaciji
      </ActionButton>,
    )
  if (s.type === 'Return' && s.status === 'Loaded') {
    actions.push(
      <ActionButton key="settle-reverse" primary onClick={() => run(post(`/returns/${id}/settle`, { reverseStock: true, requeueOriginal: false }))}>
        Zaključi: storno razduženja
      </ActionButton>,
      <ActionButton key="settle-keep" onClick={() => run(post(`/returns/${id}/settle`, { reverseStock: false, requeueOriginal: false }))}>
        Zaključi: bez promene stanja
      </ActionButton>,
    )
    if (s.originalShipmentId)
      actions.push(
        <ActionButton key="settle-requeue" onClick={() => run(post(`/returns/${id}/settle`, { reverseStock: true, requeueOriginal: true }))}>
          Storno + ponovni utovar po prioritetu
        </ActionButton>,
      )
  }

  const posting =
    s.posting === 'NotPosted'
      ? s.type === 'Return' && s.status === 'Processed'
        ? s.stockReversed
          ? 'storno razduženja'
          : 'bez promene stanja'
        : '–'
      : `${s.posting === 'Claim' ? 'reklamacija' : 'deklarisano'} · ${fmt(s.bookedVolumeL15)} L15 · ${fmt(s.bookedMassKg)} kg`
  const facts: [label: string, value: ReactNode][] = [
    ['Vozilo / vozač', `${d.registration} · ${d.driver}`],
    ['Prevoznik', d.carrier],
    ['ERP broj', s.externalId || '–'],
  ]
  if (d.queue)
    facts.push([
      'Red čekanja',
      <>
        red. br. {d.queue.queueNumber} · <StatusPill status={d.queue.status} />
        {d.queue.bayId ? ` · ostrvo ${nm(L.bays, d.queue.bayId)}` : ''}
      </>,
    ])
  if (!isLoad) {
    facts.push(['Interni broj', s.internalNumber || '–'], ['Početne mere', measurement(s.startMeasurement)], ['Završne mere', measurement(s.endMeasurement)], ['Kontrolna količina', d.controlQuantityL === null ? '–' : fmt(d.controlQuantityL) + ' L'])
    if (d.comparison)
      facts.push([
        'Merilo / deklarisano',
        <>
          <DeviationText d={d.comparison.meter} />
          {` · dozvoljeno ${fmt(d.comparison.allowedL15, 1)} L15 (${d.comparison.allowedPercent} %)`}
        </>,
      ])
    facts.push(['Knjiženje', posting])
  }
  if (s.note) facts.push(['Napomena', s.note])

  const segments = [...s.segments].sort((a, b) => a.compartmentNo - b.compartmentNo || a.number - b.number)
  const sublots = (t: Transaction) => t.draws.map((x) => `#${x.sublotId}: ${fmt(x.quantity, 1)}`).join('; ') + (t.unassigned.length ? ' · NEDODELJENO' : '') || (t.createdSublotId ? `novi #${t.createdSublotId}` : '–')
  const remarks = (t: Transaction) => [t.manual ? 'ručni unos' : null, t.measurementValid ? null : 'merenje nevalidno', t.completedNormally ? null : 'prekinuto', t.reversed ? 'PONIŠTENA' : null].filter(Boolean).join(', ') || '–'

  return (
    <div>
      {s.errorText && <Pill tone="bad">{s.errorText}</Pill>}
      <dl className="kv">
        {facts.map(([label, value]) => (
          <Fragment key={label}>
            <dt>{label}</dt>
            <dd>{value}</dd>
          </Fragment>
        ))}
      </dl>
      <div className="row detail-actions">
        {actions}
        {manual.length > 0 && <span className="muted">Ručno u status:</span>}
        {manual.map((status) => (
          <ActionButton key={status} small onClick={() => run(post(`/shipments/${id}/status`, { status }))}>
            {statusLabel(status)}
          </ActionButton>
        ))}
        {s.status === 'Created' && !d.queue && (
          <ActionButton
            small
            danger
            onClick={() =>
              run(async () => {
                await api('DELETE', '/shipments/' + id)
                // Naloga više nema: njegovi podaci se izbacuju, da osvežavanje posle radnje ne bi tražilo obrisan nalog.
                queryClient.removeQueries({ queryKey: ['shipment', id] })
                queryClient.removeQueries({ queryKey: ['rail', id] })
                onClose()
              })
            }
          >
            Obriši
          </ActionButton>
        )}
      </div>
      {isRail && (rail.isPending ? <Loader size="sm" /> : rail.isError ? <div className="empty">Greška pri učitavanju: {rail.error.message}</div> : <RailPanel shipment={s} rail={rail.data} />)}
      <h3>Segmenti</h3>
      <DataTable<Segment>
        rows={segments}
        rowKey={(x) => x.number}
        rowClass={(x) => (x.isControl ? 'control' : undefined)}
        columns={[
          { title: 'Br.', render: (x) => x.number + (x.isControl ? ' (kontrolni)' : '') },
          { title: 'Komora', render: (x) => x.compartmentNo },
          { title: 'Roba', render: (x) => goodsName(L, x) },
          { title: isLoad ? 'Kupac' : 'Dobavljač', render: (x) => (x.isControl ? '–' : nm(L.companies, x.partnerId) + (x.exactQuantity ? ' · VIP' : '')) },
          { title: 'Naručeno L15', num: true, render: (x) => fmt(x.orderedQuantity) },
          { title: 'Realizovano L15', num: true, render: (x) => fmt(x.loadedQuantity) },
          { title: 'Masa kg', num: true, render: (x) => fmt(x.loadedMassKg) },
          { title: 'Ruka / mesto', render: (x) => (x.armId ? nm(L.arms, x.armId) : '–') },
          { title: 'Rezervoar', render: (x) => (x.tankId ? nm(L.tanks, x.tankId) : '–') },
          { title: 'Status', render: (x) => <StatusPill status={x.status} /> },
        ]}
      />
      <h3>Transakcije</h3>
      <DataTable<Transaction>
        rows={d.transactions}
        rowKey={(t) => t.id}
        rowClass={(t) => (t.reversed ? 'dim' : undefined)}
        columns={[
          { title: 'Referenca', render: (t) => t.reference },
          { title: 'Seg.', render: (t) => t.segmentNumber },
          { title: 'L15', num: true, render: (t) => fmt(t.netVolumeL15) },
          { title: 'L', num: true, render: (t) => fmt(t.grossVolumeL) },
          { title: 'kg', num: true, render: (t) => fmt(t.massKg) },
          { title: '°C', num: true, render: (t) => fmt(t.temperatureC, 1) },
          { title: 'Kraj', render: (t) => dt(t.endedUtc) },
          { title: 'Sublot', render: sublots },
          { title: 'Napomena', render: remarks },
          {
            title: '',
            render: (t) =>
              t.reversed || s.status === 'Processed' ? (
                ''
              ) : (
                <ActionButton small danger onClick={() => run(() => api('DELETE', '/transactions/' + t.id))}>
                  Poništi
                </ActionButton>
              ),
          },
        ]}
      />
      <h3>Dokumenti</h3>
      {d.documents.length > 0 ? (
        <div className="row">
          {d.documents.map((x) => (
            <Button key={x.id} component="a" href={`/api/documents/${x.id}/html`} target="_blank" rel="noopener">
              {x.title + (x.printed ? ' ✓' : '')}
            </Button>
          ))}
        </div>
      ) : (
        <div className="empty">Nema dokumenata.</div>
      )}
      {d.erp.length > 0 && (
        <>
          <h3>ERP poruke</h3>
          <DataTable<ErpPosting>
            rows={d.erp}
            rowKey={(p) => p.id}
            columns={[
              { title: 'Vrsta', render: (p) => p.kind },
              { title: 'Status', render: (p) => <StatusPill status={p.status} /> },
              { title: 'Greška', render: (p) => p.error || '–' },
              {
                title: '',
                render: (p) =>
                  p.status === 'Failed' ? (
                    <ActionButton small onClick={() => run(post(`/erp/postings/${p.id}/retry`))}>
                      Pošalji ponovo
                    </ActionButton>
                  ) : (
                    ''
                  ),
              },
            ]}
          />
        </>
      )}
      <h3>Dnevnik naloga</h3>
      <DataTable<LogEntry>
        rows={d.log}
        rowKey={(l) => l.id}
        columns={[
          { title: 'Vreme', render: (l) => dt(l.atUtc) },
          { title: 'Događaj', render: (l) => l.message },
          { title: 'Operater', render: (l) => l.operator || '–' },
        ]}
      />
    </div>
  )
}
