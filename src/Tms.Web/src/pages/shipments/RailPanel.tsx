import { Fragment, useState, type ReactNode } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { NativeSelect } from '@mantine/core'
import { api, ApiError, OVERRIDE_REQUIRED } from '../../api/client'
import type { Bay, ClaimKind, RailSummary, RailWagonRow, Shipment, WeighingKind } from '../../api/types'
import { ActionButton } from '../../components/ActionButton'
import { DataTable, type Column } from '../../components/DataTable'
import { StatusPill } from '../../components/Pill'
import { fmt } from '../../lib/format'
import { byId, useLookups } from '../../lib/lookups'
import { notifyError, notifyOk } from '../../lib/notify'
import { ask, askNumber, Cancelled, confirmAction } from '../../lib/prompts'
import { refreshData, useRun } from '../../lib/useRun'
import { DeviationText } from './DeviationText'

const CLAIM_LABEL: Record<ClaimKind, string> = { None: 'bez', Theft: 'otuđenje', Supplier: 'prema isporučiocu' }

/** Železnički nalog: vaganja, pretakanje, tri merenja (vaga, merni skid, rezervoar), reklamacije i obračun. */
export function RailPanel({ shipment: s, rail }: { shipment: Shipment; rail: RailSummary }) {
  const L = useLookups()
  const run = useRun()
  const queryClient = useQueryClient()
  const id = s.id
  const loading = s.type === 'RailLoading'
  const open = s.status !== 'Processed' && s.status !== 'Cancelled'
  const armsAt = (kind: Bay['kind']) => L.arms.filter((a) => byId(L.bays, a.bayId)?.kind === kind)
  const control = s.segments.find((x) => x.isControl)
  const unloadArms = armsAt('RailUnloading').filter((a) => !a.materialId || a.materialId === control?.materialId)
  const [armChoice, setArmChoice] = useState('')
  const unloadArm = armChoice || String(unloadArms[0]?.id ?? '')

  // Prvo vaganje vagona traži i njegovu poziciju na pretakalištu: tara pri utovaru, bruto pri istovaru.
  const weigh = (w: RailWagonRow, kind: WeighingKind) =>
    run(async () => {
      const first = loading ? kind === 'Tare' : kind === 'Gross'
      let track: number | null = null
      let place: number | null = null
      if (first) {
        const position = await ask(`Pozicija vagona ${w.wagon} na pretakalištu (kolosek/mesto, npr. 1/3):`, w.position || `1/${w.sequence}`)
        if (position === null) throw new Cancelled()
        ;[track, place] = position.split('/').map(Number)
      }
      return api('POST', `/rail/${id}/weigh`, { segmentNumber: w.segmentNumber, kind, track, place })
    })
  const enterReceiptNumber = () =>
    run(async () => {
      const number = await ask('Broj prijema:')
      if (number === null) throw new Cancelled()
      if (!number) throw new Error('Broj prijema nije unet.')
      return api('POST', `/receipts/${id}/details`, { internalNumber: number })
    })
  const startUnloading = async () => {
    if (!control) return
    const start = (reason: string | null) => api('POST', `/rail/${id}/start-unloading`, { segmentNumber: control.number, armId: Number(unloadArm), overrideReason: reason })
    try {
      await start(null)
      notifyOk('Istovar pokrenut.')
      await refreshData(queryClient)
    } catch (error) {
      if (!(error instanceof ApiError) || !error.details.includes(OVERRIDE_REQUIRED)) return notifyError(error)
      const reason = await ask(error.message + '\n\nRazlog premošćenja:')
      if (!reason) return
      await run(() => start(reason), 'Blokada premošćena.')
    }
  }
  const enterDensity = () =>
    run(async () => {
      const answer = await ask('Gustina na 15 °C (kg/m3); prazno briše unos:', s.labDensity15 ?? '')
      if (answer === null) throw new Cancelled()
      return api('POST', `/rail/${id}/density`, { density15: answer.trim() === '' ? null : Number(answer.replace(',', '.')) })
    })
  const finalize = () =>
    run(async () => {
      if (!(await confirmAction(`U ERP ide ukupno ${fmt(rail.postMassTotalKg)} kg i ${fmt(rail.postVolumeTotalL15)} L15. Nastaviti?`))) throw new Cancelled()
      return api('POST', `/rail/${id}/finalize`)
    })
  const claim = (w: RailWagonRow) =>
    run(async () => {
      const kind = await ask('Vrsta: 0 = bez reklamacije, 1 = otuđenje, 2 = reklamacija prema isporučiocu', '2')
      if (kind === null) throw new Cancelled()
      if (kind === '0') return api('POST', `/rail/${id}/claim`, { segmentNumber: w.segmentNumber, claim: 'None' })
      const massKg = await askNumber('Masa za knjiženje (kg):', w.weighedNetKg ?? w.declaredNetKg)
      const volumeL15 = await askNumber('Zapremina za knjiženje (L15):', w.weighedVolumeL15 ?? w.orderedL15)
      const comment = await ask('Komentar (ostaje u arhivi, ne ide u ERP):', '')
      // Odustajanje u bilo kom koraku prekida celu reklamaciju; ništa se ne upisuje.
      if (comment === null) throw new Cancelled()
      return api('POST', `/rail/${id}/claim`, { segmentNumber: w.segmentNumber, claim: kind === '1' ? 'Theft' : 'Supplier', massKg, volumeL15, comment })
    })

  const top: ReactNode[] = []
  if (open && !loading && !s.internalNumber)
    top.push(
      <ActionButton key="number" onClick={enterReceiptNumber}>
        Unesi broj prijema
      </ActionButton>,
    )
  if (open && !loading && control && (control.status === 'Pending' || control.status === 'Partial'))
    top.push(
      <span key="unload" className="row">
        <NativeSelect aria-label="Ruka za istovar kompozicije" value={unloadArm} onChange={(e) => setArmChoice(e.currentTarget.value)} data={unloadArms.map((a) => ({ value: String(a.id), label: a.name }))} />
        <ActionButton primary onClick={startUnloading}>{`Pokreni istovar kompozicije (zbirni segment ${control.number})`}</ActionButton>
      </span>,
    )
  if (open && s.measuredTankId)
    top.push(
      <ActionButton key="final" onClick={() => run(() => api('POST', `/rail/${id}/final-measurement`))}>
        Preuzmi završne mere rezervoara
      </ActionButton>,
    )
  if (open)
    top.push(
      <ActionButton key="density" onClick={enterDensity}>
        Laboratorijska gustina
      </ActionButton>,
    )
  if (s.status === 'Loaded')
    top.push(
      <ActionButton key="finalize" primary onClick={finalize}>
        Obračun i knjiženje
      </ActionButton>,
    )

  const wagonActions = (w: RailWagonRow) => {
    if (!open) return ''
    const buttons: ReactNode[] = []
    const weighButton = (kind: WeighingKind) => (
      <ActionButton key={kind} small onClick={() => weigh(w, kind)}>
        {kind === 'Tare' ? 'Vaga: tara' : 'Vaga: bruto'}
      </ActionButton>
    )
    if (w.status === 'Pending') buttons.push(weighButton(loading ? 'Tare' : 'Gross'))
    if (w.status === 'Done') buttons.push(weighButton(loading ? 'Gross' : 'Tare'))
    if (loading && (w.status === 'Pending' || w.status === 'Partial') && w.weighedTareKg) {
      const segment = s.segments.find((x) => x.number === w.segmentNumber)
      for (const arm of armsAt('RailLoading').filter((a) => a.productId === segment?.productId))
        buttons.push(
          <ActionButton key={`load-${arm.id}`} small primary onClick={() => run(() => api('POST', `/rail/${id}/start-loading`, { segmentNumber: w.segmentNumber, armId: arm.id }))}>
            {`Utovar na ${arm.name}`}
          </ActionButton>,
        )
    }
    if (!loading && s.status === 'Loaded')
      buttons.push(
        <ActionButton key="claim" small onClick={() => claim(w)}>
          Reklamacija
        </ActionButton>,
      )
    return (
      <div className="row" style={{ flexWrap: 'nowrap' }}>
        {buttons}
      </div>
    )
  }

  const columns: Column<RailWagonRow>[] = [
    { title: 'Red.', render: (w) => w.sequence },
    { title: 'Vagon', render: (w) => w.wagon },
    { title: 'Pozicija', render: (w) => w.position || '–' },
    { title: 'Naručeno / dekl. L15', num: true, render: (w) => fmt(w.orderedL15) },
    { title: 'Dekl. neto kg', num: true, render: (w) => fmt(w.declaredNetKg) },
    { title: 'Bruto kg', num: true, render: (w) => fmt(w.weighedGrossKg) },
    { title: 'Tara kg', num: true, render: (w) => fmt(w.weighedTareKg) },
    { title: 'Neto kg (vaga)', num: true, render: (w) => fmt(w.weighedNetKg) },
    { title: 'L15 (vaga)', num: true, render: (w) => fmt(w.weighedVolumeL15) },
    ...(loading
      ? ([{ title: 'Merilo L15', num: true, render: (w) => fmt(w.meteredL15) }] satisfies Column<RailWagonRow>[])
      : ([
          { title: 'Reklamacija', render: (w) => CLAIM_LABEL[w.claim] + (w.claimComment ? `: ${w.claimComment}` : '') },
          { title: 'Knjiži se kg / L15', num: true, render: (w) => `${fmt(w.postMassKg)} / ${fmt(w.postVolumeL15)}` },
        ] satisfies Column<RailWagonRow>[])),
    { title: 'Status', render: (w) => <StatusPill status={w.status} /> },
    { title: '', render: wagonActions },
  ]

  const totals: [label: string, value: ReactNode][] = [
    [loading ? 'Naručeno' : 'Deklarisano', `${fmt(rail.declaredTotalL15)} L15${rail.declaredTotalKg === null || rail.declaredTotalKg === undefined ? '' : ' · ' + fmt(rail.declaredTotalKg) + ' kg'} · dozvoljeno odstupanje ${fmt(rail.allowedL15, 1)} L15`],
    [
      '1. Vaga (fiskalno)',
      rail.allWeighed ? (
        <>
          {`${fmt(rail.weighedNetTotalKg)} kg · ${fmt(rail.weighedVolumeTotalL15)} L15 · `}
          <DeviationText d={rail.scale} />
        </>
      ) : (
        'čeka se vaganje svih vagona'
      ),
    ],
    [
      '2. Merni skid (kontrolno)',
      <>
        {`${fmt(rail.meteredTotalL15)} L15 · `}
        <DeviationText d={rail.meter} />
      </>,
    ],
    ['3. Rezervoar (kontrolno)', rail.tankControlL === null || rail.tankControlL === undefined ? 'čekaju se završne mere' : `${fmt(rail.tankControlL)} L`],
  ]
  if (rail.tankDensityAfterComputed) totals.push(['Gustina u rezervoaru', `pre prijema ${fmt(rail.tankDensityBefore, 1)} · računska posle prijema ${fmt(rail.tankDensityAfterComputed, 1)} kg/m3`])
  totals.push(['Gustina na 15 °C', rail.density15 ? `${fmt(rail.density15, 1)} kg/m3 (${rail.densitySource})` : '–'])
  totals.push(['Za knjiženje u ERP', rail.postMassTotalKg === null || rail.postMassTotalKg === undefined ? '–' : `${fmt(rail.postMassTotalKg)} kg · ${fmt(rail.postVolumeTotalL15)} L15`])

  return (
    <div>
      <h3>Vagoni i vaganje</h3>
      <div className="row" style={{ marginBottom: 10 }}>
        {top}
      </div>
      <DataTable columns={columns} rows={rail.wagons} rowKey={(w) => w.segmentNumber} noWrap />
      <dl className="kv" style={{ marginTop: 12 }}>
        {totals.map(([label, value]) => (
          <Fragment key={label}>
            <dt>{label}</dt>
            <dd>{value}</dd>
          </Fragment>
        ))}
      </dl>
    </div>
  )
}
