import { Fragment, useState, type ReactNode } from 'react'
import { NativeSelect } from '@mantine/core'
import { api } from '../../api/client'
import type { Bay, ClaimKind, RailSummary, RailWagonRow, Shipment, WeighingKind } from '../../api/types'
import { ActionButton } from '../../components/ActionButton'
import { DataTable, type Column } from '../../components/DataTable'
import { StatusPill } from '../../components/Pill'
import { t } from '../../i18n'
import { fmt } from '../../lib/format'
import { byId, useLookups } from '../../lib/lookups'
import { ask, askNumber, Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { useRunWithOverride } from '../../lib/useRunWithOverride'
import { DeviationText } from './DeviationText'

const CLAIM_LABEL: Record<ClaimKind, string> = { None: t('bez'), Theft: t('otuđenje'), Supplier: t('prema isporučiocu') }

/** Železnički nalog: vaganja, pretakanje, tri merenja (vaga, merni skid, rezervoar), reklamacije i obračun. */
export function RailPanel({ shipment: s, rail }: { shipment: Shipment; rail: RailSummary }) {
  const L = useLookups()
  const run = useRun()
  const runWithOverride = useRunWithOverride()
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
        const position = await ask(t('Pozicija vagona {wagon} na pretakalištu (kolosek/mesto, npr. 1/3):', { wagon: w.wagon }), w.position || `1/${w.sequence}`)
        if (position === null) throw new Cancelled()
        ;[track, place] = position.split('/').map(Number)
      }
      return api('POST', `/rail/${id}/weigh`, { segmentNumber: w.segmentNumber, kind, track, place })
    })
  const enterReceiptNumber = () =>
    run(async () => {
      const number = await ask(t('Broj prijema:'))
      if (number === null) throw new Cancelled()
      if (!number) throw new Error(t('Broj prijema nije unet.'))
      return api('POST', `/receipts/${id}/details`, { internalNumber: number })
    })
  const startUnloading = async () => {
    if (!control) return
    await runWithOverride((overrideReason) => api('POST', `/rail/${id}/start-unloading`, { segmentNumber: control.number, armId: Number(unloadArm), overrideReason }), t('Istovar pokrenut.'), t('Blokada premošćena.'))
  }
  const enterDensity = () =>
    run(async () => {
      const answer = await ask(t('Gustina na 15 °C (kg/m3); prazno briše unos:'), s.labDensity15 ?? '')
      if (answer === null) throw new Cancelled()
      return api('POST', `/rail/${id}/density`, { density15: answer.trim() === '' ? null : Number(answer.replace(',', '.')) })
    })
  const finalize = () =>
    run(async () => {
      if (!(await confirmAction(t('U ERP ide ukupno {mass} kg i {volume} L15. Nastaviti?', { mass: fmt(rail.postMassTotalKg), volume: fmt(rail.postVolumeTotalL15) })))) throw new Cancelled()
      return api('POST', `/rail/${id}/finalize`)
    })
  const claim = (w: RailWagonRow) =>
    run(async () => {
      const kind = await ask(t('Vrsta: 0 = bez reklamacije, 1 = otuđenje, 2 = reklamacija prema isporučiocu'), '2')
      if (kind === null) throw new Cancelled()
      if (kind === '0') return api('POST', `/rail/${id}/claim`, { segmentNumber: w.segmentNumber, claim: 'None' })
      const massKg = await askNumber(t('Masa za knjiženje (kg):'), w.weighedNetKg ?? w.declaredNetKg)
      const volumeL15 = await askNumber(t('Zapremina za knjiženje (L15):'), w.weighedVolumeL15 ?? w.orderedL15)
      const comment = await ask(t('Komentar (ostaje u arhivi, ne ide u ERP):'), '')
      // Odustajanje u bilo kom koraku prekida celu reklamaciju; ništa se ne upisuje.
      if (comment === null) throw new Cancelled()
      return api('POST', `/rail/${id}/claim`, { segmentNumber: w.segmentNumber, claim: kind === '1' ? 'Theft' : 'Supplier', massKg, volumeL15, comment })
    })

  const top: ReactNode[] = []
  if (open && !loading && !s.internalNumber)
    top.push(
      <ActionButton key="number" onClick={enterReceiptNumber}>
        {t('Unesi broj prijema')}
      </ActionButton>,
    )
  if (open && !loading && control && (control.status === 'Pending' || control.status === 'Partial'))
    top.push(
      <span key="unload" className="row">
        <NativeSelect aria-label={t('Ruka za istovar kompozicije')} value={unloadArm} onChange={(e) => setArmChoice(e.currentTarget.value)} data={unloadArms.map((a) => ({ value: String(a.id), label: a.name }))} />
        <ActionButton primary onClick={startUnloading}>{t('Pokreni istovar kompozicije (zbirni segment {segment})', { segment: control.number })}</ActionButton>
      </span>,
    )
  if (open && s.measuredTankId)
    top.push(
      <ActionButton key="final" onClick={() => run(() => api('POST', `/rail/${id}/final-measurement`))}>
        {t('Preuzmi završne mere rezervoara')}
      </ActionButton>,
    )
  if (open)
    top.push(
      <ActionButton key="density" onClick={enterDensity}>
        {t('Laboratorijska gustina')}
      </ActionButton>,
    )
  if (s.status === 'Loaded')
    top.push(
      <ActionButton key="finalize" primary onClick={finalize}>
        {t('Obračun i knjiženje')}
      </ActionButton>,
    )

  const wagonActions = (w: RailWagonRow) => {
    if (!open) return ''
    const buttons: ReactNode[] = []
    const weighButton = (kind: WeighingKind) => (
      <ActionButton key={kind} small onClick={() => weigh(w, kind)}>
        {kind === 'Tare' ? t('Vaga: tara') : t('Vaga: bruto')}
      </ActionButton>
    )
    if (w.status === 'Pending') buttons.push(weighButton(loading ? 'Tare' : 'Gross'))
    if (w.status === 'Done') buttons.push(weighButton(loading ? 'Gross' : 'Tare'))
    if (loading && (w.status === 'Pending' || w.status === 'Partial') && w.weighedTareKg) {
      const segment = s.segments.find((x) => x.number === w.segmentNumber)
      for (const arm of armsAt('RailLoading').filter((a) => a.productId === segment?.productId))
        buttons.push(
          <ActionButton key={`load-${arm.id}`} small primary onClick={() => run(() => api('POST', `/rail/${id}/start-loading`, { segmentNumber: w.segmentNumber, armId: arm.id }))}>
            {t('Utovar na {arm}', { arm: arm.name })}
          </ActionButton>,
        )
    }
    if (!loading && s.status === 'Loaded')
      buttons.push(
        <ActionButton key="claim" small onClick={() => claim(w)}>
          {t('Reklamacija')}
        </ActionButton>,
      )
    return (
      <div className="row" style={{ flexWrap: 'nowrap' }}>
        {buttons}
      </div>
    )
  }

  const columns: Column<RailWagonRow>[] = [
    { title: t('Red.'), render: (w) => w.sequence },
    { title: t('Vagon'), render: (w) => w.wagon },
    { title: t('Pozicija'), render: (w) => w.position || '–' },
    { title: t('Naručeno / dekl. L15'), num: true, render: (w) => fmt(w.orderedL15) },
    { title: t('Dekl. neto kg'), num: true, render: (w) => fmt(w.declaredNetKg) },
    { title: t('Bruto kg'), num: true, render: (w) => fmt(w.weighedGrossKg) },
    { title: t('Tara kg'), num: true, render: (w) => fmt(w.weighedTareKg) },
    { title: t('Neto kg (vaga)'), num: true, render: (w) => fmt(w.weighedNetKg) },
    { title: t('L15 (vaga)'), num: true, render: (w) => fmt(w.weighedVolumeL15) },
    ...(loading
      ? ([{ title: t('Merilo L15'), num: true, render: (w) => fmt(w.meteredL15) }] satisfies Column<RailWagonRow>[])
      : ([
          { title: t('Reklamacija'), render: (w) => CLAIM_LABEL[w.claim] + (w.claimComment ? `: ${w.claimComment}` : '') },
          { title: t('Knjiži se kg / L15'), num: true, render: (w) => `${fmt(w.postMassKg)} / ${fmt(w.postVolumeL15)}` },
        ] satisfies Column<RailWagonRow>[])),
    { title: t('Status'), render: (w) => <StatusPill status={w.status} /> },
    { title: '', render: wagonActions },
  ]

  const totals: [label: string, value: ReactNode][] = [
    [loading ? t('Naručeno') : t('Deklarisano'), `${fmt(rail.declaredTotalL15)} L15${rail.declaredTotalKg === null || rail.declaredTotalKg === undefined ? '' : ' · ' + fmt(rail.declaredTotalKg) + ' kg'} · ${t('dozvoljeno odstupanje {quantity} L15', { quantity: fmt(rail.allowedL15, 1) })}`],
    [
      t('1. Vaga (fiskalno)'),
      rail.allWeighed ? (
        <>
          {`${fmt(rail.weighedNetTotalKg)} kg · ${fmt(rail.weighedVolumeTotalL15)} L15 · `}
          <DeviationText d={rail.scale} />
        </>
      ) : (
        t('čeka se vaganje svih vagona')
      ),
    ],
    [
      t('2. Merni skid (kontrolno)'),
      <>
        {`${fmt(rail.meteredTotalL15)} L15 · `}
        <DeviationText d={rail.meter} />
      </>,
    ],
    [t('3. Rezervoar (kontrolno)'), rail.tankControlL === null || rail.tankControlL === undefined ? t('čekaju se završne mere') : `${fmt(rail.tankControlL)} L`],
  ]
  if (rail.tankDensityAfterComputed) totals.push([t('Gustina u rezervoaru'), t('pre prijema {before} · računska posle prijema {after} kg/m3', { before: fmt(rail.tankDensityBefore, 1), after: fmt(rail.tankDensityAfterComputed, 1) })])
  totals.push([t('Gustina na 15 °C'), rail.density15 ? `${fmt(rail.density15, 1)} kg/m3 (${rail.densitySource})` : '–'])
  totals.push([t('Za knjiženje u ERP'), rail.postMassTotalKg === null || rail.postMassTotalKg === undefined ? '–' : `${fmt(rail.postMassTotalKg)} kg · ${fmt(rail.postVolumeTotalL15)} L15`])

  return (
    <div>
      <h3>{t('Vagoni i vaganje')}</h3>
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
