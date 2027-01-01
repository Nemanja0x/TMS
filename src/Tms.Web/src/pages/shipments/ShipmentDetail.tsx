import { useEffect, useState, type ReactNode } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Button, Loader, Modal, NativeSelect, Tabs } from '@mantine/core'
import { Navigate, useNavigate, useOutletContext, useParams, useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { ErpPosting, LogEntry, PrinterDevice, RailSummary, Segment, ShipmentDetail, ShipmentStatus, TankMeasurement, Transaction } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { ReadinessPanel } from '../../components/ReadinessPanel'
import { Pill, StatusPill } from '../../components/Pill'
import { t } from '../../i18n'
import { dt, fmt, statusLabel } from '../../lib/format'
import { byId, goodsName, nm, useLookups } from '../../lib/lookups'
import { ask } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { useRunWithOverride } from '../../lib/useRunWithOverride'
import { DeviationText } from './DeviationText'
import { LIVE } from '../../lib/live'
import { LiftingPanel } from './LiftingPanel'
import { RailPanel } from './RailPanel'
import { SHIPMENT_TABS } from './tabs'

/** Nalog otvoren sa liste, pored nje; adresa nosi broj naloga, pa se može poslati kolegi ili osvežiti. */
export function ShipmentDetailRoute() {
  const { id } = useParams()
  const navigate = useNavigate()
  const [params] = useSearchParams()
  const list = { pathname: '/nalozi', search: params.toString() }
  const shipmentId = Number(id)
  if (!Number.isInteger(shipmentId) || shipmentId <= 0) return <Navigate to={list} replace />
  return <ShipmentDetailPanel key={shipmentId} id={shipmentId} onClose={() => navigate(list)} />
}

/**
 * Čitanje naloga. Dok nalog nije završen, čita se ponovo na 2 sekunde: točenje i vaganje menjaju nalog bez radnje na ekranu,
 * pa bi otvoren nalog inače ostao na stanju od pre točenja.
 */
function useShipmentDetail(id: number) {
  return useQuery({
    queryKey: ['shipment', id],
    queryFn: () => api<ShipmentDetail>('GET', '/shipments/' + id),
    refetchInterval: (query) => (['Processed', 'Cancelled'].includes(query.state.data?.shipment.status ?? '') ? false : LIVE.refetchInterval),
  })
}

/** Šta lista naloga daje otvorenom nalogu: da li je raširen preko liste i prekidač za to. */
export type SplitContext = { wide: boolean; setWide: (wide: boolean) => void }

const ExpandIcon = () => (
  <svg aria-hidden="true" width="13" height="13" viewBox="0 0 13 13" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round">
    <path d="M7.5 1.5h4v4M5.5 11.5h-4v-4M11.5 1.5l-4 4M1.5 11.5l4-4" />
  </svg>
)
const CloseIcon = () => (
  <svg aria-hidden="true" width="12" height="12" viewBox="0 0 12 12" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round">
    <path d="M1.5 1.5l9 9m0-9l-9 9" />
  </svg>
)

/** Izabrani nalog na ekranu Nalozi: stoji pored liste, pa lista ostaje vidljiva dok se radi sa nalogom. */
function ShipmentDetailPanel({ id, onClose }: { id: number; onClose: () => void }) {
  const [params, setParams] = useSearchParams()
  const { wide, setWide } = useOutletContext<SplitContext>()
  const detail = useShipmentDetail(id)
  const s = detail.data?.shipment
  // Nalog otvoren sa drugog ekrana (npr. sa Pregleda) može biti druge vrste od liste; lista tada prelazi na njegovu vrstu.
  const type = s?.type
  const listed = params.get('vrsta') ?? 'TruckLoading'
  useEffect(() => {
    if (type && type !== listed) setParams({ vrsta: type }, { replace: true })
  }, [type, listed, setParams])
  return (
    <section className="card detail" aria-label={s ? t('Nalog {number}', { number: s.number }) : t('Nalog')}>
      <div className="detail-head">
        <h2>{s ? s.number : t('Nalog')}</h2>
        {s && <StatusPill status={s.status} />}
        {s && <span className="muted">{SHIPMENT_TABS.find(([key]) => key === s.type)?.[1]}</span>}
        <div className="detail-tools">
          {/* Široke tabele (vagoni, segmenti) ne staju pored liste na manjem ekranu; nalog se tada raširi preko nje. */}
          <button type="button" className="icon-btn expand-btn" aria-pressed={wide} aria-label={t('Raširi nalog preko liste')} title={wide ? t('Prikaži listu') : t('Raširi nalog preko liste')} onClick={() => setWide(!wide)}>
            <ExpandIcon />
          </button>
          <button type="button" className="icon-btn" aria-label={t('Zatvori nalog')} title={t('Zatvori nalog')} onClick={onClose}>
            <CloseIcon />
          </button>
        </div>
      </div>
      {/* Posle prvog čitanja uvek se crta poslednje stanje; neuspelo osvežavanje ne prazni nalog. */}
      {detail.data ? <ShipmentDetailBody d={detail.data} onClose={onClose} /> : detail.isPending ? <Loader size="sm" /> : <>{t('Greška pri učitavanju: {error}', { error: detail.error.message })}</>}
    </section>
  )
}

/** Isti nalog u prozoru, za ekrane sa kojih se nalog samo pogleda (red čekanja, tok vozila). */

export function ShipmentDetailModal({ id, onClose }: { id: number; onClose: () => void }) {
  const detail = useShipmentDetail(id)
  const title = detail.data ? (
    <>
      {t('Nalog {number}', { number: detail.data.shipment.number })} <StatusPill status={detail.data.shipment.status} />
    </>
  ) : (
    t('Nalog')
  )
  return (
    <Modal opened onClose={onClose} size={1280} title={title} yOffset={40}>
      {detail.data ? <ShipmentDetailBody d={detail.data} onClose={onClose} /> : detail.isPending ? <Loader size="sm" /> : <>{t('Greška pri učitavanju: {error}', { error: detail.error.message })}</>}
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
  const runWithOverride = useRunWithOverride()
  const { can } = useAuth()
  const printers = useQuery({ queryKey: ['printers'], queryFn: () => api<PrinterDevice[]>('GET', '/printers'), enabled: d.documents.length > 0 })
  const s = d.shipment
  const id = s.id
  const isRail = s.type === 'RailLoading' || s.type === 'RailReceipt'
  const isLoad = s.type === 'TruckLoading' || s.type === 'RailLoading'
  // Vagoni i obračun se čitaju posebno, pa se i oni osvežavaju dok je nalog otvoren: inače bi red vagona ostao na „Toči se" i kad je pretakanje gotovo.
  const settled = s.status === 'Processed' || s.status === 'Cancelled'
  const rail = useQuery({ queryKey: ['rail', id], queryFn: () => api<RailSummary>('GET', `/rail/${id}/summary`), enabled: isRail, refetchInterval: settled ? false : LIVE.refetchInterval })
  // Izabrana ruka za istovar, po broju segmenta.
  const [armChoice, setArmChoice] = useState<Record<number, string>>({})

  const post = (path: string, body?: unknown) => () => api('POST', path, body)
  const open = s.status === 'Created' || s.status === 'PartiallyLoaded'
  const manual = (MANUAL[s.status] ?? []).filter((next) => s.type === 'TruckLoading' || (next !== 'Processed' && s.status !== 'Processed'))
  const unloadArms = L.arms.filter((a) => byId(L.bays, a.bayId)?.kind === 'TruckUnloading')

  const enterDetails = async () => {
    const number = await ask(s.type === 'Return' ? t('Interni broj povraćaja:') : t('Interni broj prijema:'), s.internalNumber || '')
    if (number === null) return
    const leader = (await ask(t('VSPO (vođa smene):'), s.shiftLeader || '')) ?? ''
    await run(post(`/receipts/${id}/details`, { internalNumber: number, shiftLeader: leader, grossKg: s.grossWeighedKg, tareKg: s.tareWeighedKg }))
  }
  // Istovar može biti blokiran (npr. rezervoar nije spreman); operater sa pravom premošćenja unosi razlog i nastavlja.
  const startUnloading = (segment: Segment, armId: number) =>
    runWithOverride((overrideReason) => api('POST', `/receipts/${id}/start`, { segmentNumber: segment.number, armId, tankId: segment.tankId, overrideReason }), t('Istovar pokrenut.'), t('Blokada premošćena; istovar pokrenut.'))
  const enterWeights = async () => {
    const gross = await ask(t('BRUTO kg:'), s.grossWeighedKg ?? '')
    if (gross === null) return
    const tare = await ask(t('TARA kg:'), s.tareWeighedKg ?? '')
    if (tare === null) return
    await run(post(`/receipts/${id}/details`, { grossKg: gross === '' ? null : Number(gross), tareKg: tare === '' ? null : Number(tare) }))
  }
  const postByClaim = async () => {
    const volume = await ask(t('Zapremina L15 za knjiženje:'))
    if (!volume) return
    const mass = await ask(t('Masa kg za knjiženje:'))
    if (!mass) return
    await run(post(`/receipts/${id}/post`, { mode: 'Claim', volumeL15: Number(volume), massKg: Number(mass) }))
  }

  const actions: ReactNode[] = []
  if (isLoad && !isRail && open && !d.queue)
    actions.push(
      <ActionButton key="enqueue" primary onClick={() => run(post(`/shipments/${id}/enqueue`, { priority: false }))}>
        {t('Dodaj u red')}
      </ActionButton>,
      <ActionButton key="enqueue-priority" onClick={() => run(post(`/shipments/${id}/enqueue`, { priority: true }))}>
        {t('Dodaj prioritetno')}
      </ActionButton>,
    )
  if (!isLoad && !isRail && open) {
    actions.push(
      <ActionButton key="details" onClick={enterDetails}>
        {t('Unesi interni broj i VSPO')}
      </ActionButton>,
    )
    for (const segment of s.segments.filter((x) => x.status !== 'Done')) {
      const options = unloadArms.filter((a) => !a.materialId || a.materialId === segment.materialId)
      const chosen = armChoice[segment.number] ?? String(options[0]?.id ?? '')
      actions.push(
        <span key={`unload-${segment.number}`} className="row">
          <NativeSelect aria-label={t('Ruka za istovar, segment {segment}', { segment: segment.number })} value={chosen} onChange={(e) => setArmChoice({ ...armChoice, [segment.number]: e.currentTarget.value })} data={options.map((a) => ({ value: String(a.id), label: a.name }))} />
          <ActionButton primary onClick={() => startUnloading(segment, Number(chosen))}>{t('Pokreni istovar (segment {segment})', { segment: segment.number })}</ActionButton>
        </span>,
      )
    }
  }
  if (!isLoad && !isRail && (s.status === 'Loaded' || s.status === 'PartiallyLoaded'))
    actions.push(
      <ActionButton key="final" onClick={() => run(post(`/receipts/${id}/final-measurement`))}>
        {t('Preuzmi završne mere rezervoara')}
      </ActionButton>,
    )
  if (s.type === 'TruckReceipt' && s.status === 'Loaded')
    actions.push(
      <ActionButton key="weights" onClick={enterWeights}>
        {t('Unesi vagu (bruto/tara)')}
      </ActionButton>,
      <ActionButton key="post" primary onClick={() => run(post(`/receipts/${id}/post`, { mode: 'Declared' }))}>
        {t('Knjiži po deklarisanoj količini')}
      </ActionButton>,
      <ActionButton key="post-no-erp" onClick={() => run(post(`/receipts/${id}/post`, { mode: 'Declared', skipErp: true }))}>
        {t('Knjiži bez slanja u ERP')}
      </ActionButton>,
      <ActionButton key="post-claim" onClick={postByClaim}>
        {t('Knjiži po reklamaciji')}
      </ActionButton>,
    )
  if (s.type === 'Return' && s.status === 'Loaded') {
    actions.push(
      <ActionButton key="settle-reverse" primary onClick={() => run(post(`/returns/${id}/settle`, { reverseStock: true, requeueOriginal: false }))}>
        {t('Zaključi: storno razduženja')}
      </ActionButton>,
      <ActionButton key="settle-keep" onClick={() => run(post(`/returns/${id}/settle`, { reverseStock: false, requeueOriginal: false }))}>
        {t('Zaključi: bez promene stanja')}
      </ActionButton>,
    )
    if (s.originalShipmentId)
      actions.push(
        <ActionButton key="settle-requeue" onClick={() => run(post(`/returns/${id}/settle`, { reverseStock: true, requeueOriginal: true }))}>
          {t('Storno + ponovni utovar po prioritetu')}
        </ActionButton>,
      )
  }

  const posting =
    s.posting === 'NotPosted'
      ? s.type === 'Return' && s.status === 'Processed'
        ? s.stockReversed
          ? t('storno razduženja')
          : t('bez promene stanja')
        : '–'
      : `${s.posting === 'Claim' ? t('reklamacija') : t('deklarisano')} · ${fmt(s.bookedVolumeL15)} L15 · ${fmt(s.bookedMassKg)} kg`
  const facts: [label: string, value: ReactNode][] = [
    [t('Vozilo / vozač'), `${d.registration} · ${d.driver}`],
    [t('Prevoznik'), d.carrier],
    [t('ERP broj'), s.externalId || '–'],
  ]
  if (d.queue)
    facts.push([
      t('Red čekanja'),
      <>
        {t('red. br. {number}', { number: d.queue.queueNumber })} · <StatusPill status={d.queue.status} />
        {d.queue.bayId ? ` · ${t('ostrvo {bay}', { bay: nm(L.bays, d.queue.bayId) })}` : ''}
      </>,
    ])
  if (!isLoad) {
    facts.push([t('Interni broj'), s.internalNumber || '–'], [t('Početne mere'), measurement(s.startMeasurement)], [t('Završne mere'), measurement(s.endMeasurement)], [t('Kontrolna količina'), d.controlQuantityL === null ? '–' : fmt(d.controlQuantityL) + ' L'])
    if (d.comparison)
      facts.push([
        t('Merilo / deklarisano'),
        <>
          <DeviationText d={d.comparison.meter} />
          {` · ${t('dozvoljeno {quantity} L15 ({percent} %)', { quantity: fmt(d.comparison.allowedL15, 1), percent: d.comparison.allowedPercent })}`}
        </>,
      ])
    facts.push([t('Knjiženje'), posting])
  }
  if (s.note) facts.push([t('Napomena'), s.note])

  const segments = [...s.segments].sort((a, b) => a.compartmentNo - b.compartmentNo || a.number - b.number)
  const sublots = (tx: Transaction) => tx.draws.map((x) => `#${x.sublotId}: ${fmt(x.quantity, 1)}`).join('; ') + (tx.unassigned.length ? ` · ${t('NEDODELJENO')}` : '') || (tx.createdSublotId ? t('novi #{id}', { id: tx.createdSublotId }) : '–')
  const remarks = (tx: Transaction) => [tx.manual ? t('ručni unos') : null, tx.measurementValid ? null : t('merenje nevalidno'), tx.completedNormally ? null : t('prekinuto'), tx.reversed ? t('PONIŠTENA') : null].filter(Boolean).join(', ') || '–'

  return (
    <div>
      {s.errorText && <Pill tone="bad">{s.errorText}</Pill>}
      {isLoad && open && !d.queue && <LiftingPanel id={id} />}
      {!isRail && !settled && <ReadinessPanel id={id} open={!settled} />}
      <dl className="facts">
        {facts.map(([label, value]) => (
          <div key={label}>
            <dt>{label}</dt>
            <dd>{value}</dd>
          </div>
        ))}
      </dl>
      <div className="row detail-actions">
        {actions}
        {manual.length > 0 && <span className="muted">{t('Ručno u status:')}</span>}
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
            {t('Obriši')}
          </ActionButton>
        )}
      </div>
      {isRail && (rail.isPending ? <Loader size="sm" /> : rail.isError ? <div className="empty">{t('Greška pri učitavanju: {error}', { error: rail.error.message })}</div> : <RailPanel shipment={s} rail={rail.data} />)}
      <Tabs defaultValue="segments" className="detail-tabs">
        <Tabs.List>
          <Tabs.Tab value="segments">{t('Segmenti')}</Tabs.Tab>
          <Tabs.Tab value="transactions">{t('Transakcije ({count})', { count: d.transactions.length })}</Tabs.Tab>
          <Tabs.Tab value="documents">{t('Dokumenti ({count})', { count: d.documents.length })}</Tabs.Tab>
          {d.erp.length > 0 && <Tabs.Tab value="erp">{t('ERP poruke ({count})', { count: d.erp.length })}</Tabs.Tab>}
          <Tabs.Tab value="log">{t('Dnevnik naloga')}</Tabs.Tab>
        </Tabs.List>
        <Tabs.Panel value="segments" className="detail-panel">
      <DataTable<Segment>
        rows={segments}
        rowKey={(x) => x.number}
        rowClass={(x) => (x.isControl ? 'control' : undefined)}
        columns={[
          { title: t('Br.'), render: (x) => (x.isControl ? t('{number} (kontrolni)', { number: x.number }) : x.number) },
          { title: t('Komora'), render: (x) => x.compartmentNo },
          { title: t('Roba'), render: (x) => goodsName(L, x) },
          { title: isLoad ? t('Kupac') : t('Dobavljač'), render: (x) => (x.isControl ? '–' : nm(L.companies, x.partnerId) + (x.exactQuantity ? ' · VIP' : '')) },
          { title: t('Naručeno L15'), num: true, render: (x) => fmt(x.orderedQuantity) },
          { title: t('Realizovano L15'), num: true, render: (x) => fmt(x.loadedQuantity) },
          { title: t('Masa kg'), num: true, render: (x) => fmt(x.loadedMassKg) },
          { title: t('Ruka / mesto'), render: (x) => (x.armId ? nm(L.arms, x.armId) : '–') },
          { title: t('Rezervoar'), render: (x) => (x.tankId ? nm(L.tanks, x.tankId) : '–') },
          { title: t('Status'), render: (x) => <StatusPill status={x.status} /> },
        ]}
      />
        </Tabs.Panel>
        <Tabs.Panel value="transactions" className="detail-panel">
      <DataTable<Transaction>
        rows={d.transactions}
        rowKey={(tx) => tx.id}
        rowClass={(tx) => (tx.reversed ? 'dim' : undefined)}
        columns={[
          { title: t('Referenca'), render: (tx) => tx.reference },
          { title: t('Seg.'), render: (tx) => tx.segmentNumber },
          { title: 'L15', num: true, render: (tx) => fmt(tx.netVolumeL15) },
          { title: 'L', num: true, render: (tx) => fmt(tx.grossVolumeL) },
          { title: 'kg', num: true, render: (tx) => fmt(tx.massKg) },
          { title: '°C', num: true, render: (tx) => fmt(tx.temperatureC, 1) },
          { title: t('Kraj'), render: (tx) => dt(tx.endedUtc) },
          { title: t('Sublot'), render: sublots },
          { title: t('Napomena'), render: remarks },
          {
            title: '',
            render: (tx) =>
              tx.reversed || s.status === 'Processed' ? (
                ''
              ) : (
                <ActionButton small danger onClick={() => run(() => api('DELETE', '/transactions/' + tx.id))}>
                  {t('Poništi')}
                </ActionButton>
              ),
          },
        ]}
      />
        </Tabs.Panel>
        <Tabs.Panel value="documents" className="detail-panel">
      {d.documents.length > 0 ? (
        <div className="row">
          {d.documents.map((x) => (
            <div key={x.id} className="row">
              <Button component="a" href={`/api/documents/${x.id}/html`} target="_blank" rel="noopener">
                {x.title + (x.printed ? ' ✓' : '')}
              </Button>
              {!x.attachmentId && <a href={`/api/documents/${x.id}/pdf`} target="_blank" rel="noopener" aria-label={t('{title} u PDF-u', { title: x.title })}>PDF</a>}
              {!x.attachmentId && (can('loading.operate') || can('receipts.operate')) && printers.data?.filter((p) => p.active).map((p) => (
                <ActionButton key={p.id} small onClick={() => run(() => api('POST', `/documents/${x.id}/print`, { printerId: p.id }), t('Poslato na štampu.'))}>{t('Štampaj: {printer}', { printer: p.name })}</ActionButton>
              ))}
            </div>
          ))}
        </div>
      ) : (
        <div className="empty">{t('Nema dokumenata.')}</div>
      )}
        </Tabs.Panel>
        {d.erp.length > 0 && (
          <Tabs.Panel value="erp" className="detail-panel">
          <DataTable<ErpPosting>
            rows={d.erp}
            rowKey={(p) => p.id}
            columns={[
              { title: t('Vrsta'), render: (p) => p.kind },
              { title: t('Status'), render: (p) => <StatusPill status={p.status} /> },
              { title: t('Greška'), render: (p) => p.error || '–' },
              {
                title: '',
                render: (p) =>
                  p.status === 'Failed' ? (
                    <ActionButton small onClick={() => run(post(`/erp/postings/${p.id}/retry`))}>
                      {t('Pošalji ponovo')}
                    </ActionButton>
                  ) : (
                    ''
                  ),
              },
            ]}
          />
          </Tabs.Panel>
        )}
        <Tabs.Panel value="log" className="detail-panel">
      <DataTable<LogEntry>
        rows={d.log}
        rowKey={(l) => l.id}
        columns={[
          { title: t('Vreme'), render: (l) => dt(l.atUtc) },
          { title: t('Događaj'), render: (l) => l.message },
          { title: t('Operater'), render: (l) => l.operator || '–' },
        ]}
      />
        </Tabs.Panel>
      </Tabs>
    </div>
  )
}
