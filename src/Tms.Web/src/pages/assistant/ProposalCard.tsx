import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, NativeSelect, TextInput } from '@mantine/core'
import { Link } from 'react-router'
import { api } from '../../api/client'
import type { AiProposal, CredentialType, DeviceSignal, EquipmentPoint, EquipmentView, Lookups, LossCause, ShipmentRow } from '../../api/types'
import { ActionButton } from '../../components/ActionButton'
import { FieldForm, type Field, type Option } from '../../components/FieldForm'
import { Pill } from '../../components/Pill'
import { RowsEditor } from '../../components/RowsEditor'
import { t } from '../../i18n'
import { SetupListForm } from '../../features/onboarding/SetupListForm'
import { DECISION, PROPOSAL } from '../../lib/assistant'
import { CAUSE } from '../../lib/balance'
import { dt } from '../../lib/format'
import { nm, ofType, useLookups } from '../../lib/lookups'
import { ask, Cancelled } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { PointsEditor } from '../devices/PointsEditor'

type Payload = AiProposal['payload']
type FormProps = { payload: Payload; onSubmit: (payload: Payload) => Promise<void> }
const ACCEPT = t('Proveri i prihvati')
const named = (list: { id: number; name?: string | null }[]): Option[] => list.map((x) => [x.id, x.name ?? `#${x.id}`])

const orderFields = (L: Lookups): Field[] => [
  { k: 'type', label: t('Vrsta'), type: 'select', raw: true, required: true, options: () => [['Sales', t('Prodajna porudžbina')], ['Purchase', t('Porudžbenica')]] },
  { k: 'partnerId', label: t('Partner *'), type: 'select', options: () => named(L.companies) },
  { k: 'productId', label: t('Proizvod (prodaja)'), type: 'select', options: () => named(L.products) },
  { k: 'materialId', label: t('Materijal (nabavka)'), type: 'select', options: () => named(L.materials) },
  { k: 'quantity', label: t('Količina L15 *'), type: 'number' },
  { k: 'externalId', label: t('Oznaka porudžbine') },
  { k: 'validFrom', label: t('Važi od'), type: 'date' },
  { k: 'validTo', label: t('Važi do'), type: 'date' },
  { k: 'deliveryAddress', label: t('Mesto isporuke'), wide: true },
  { k: 'note', label: t('Napomena'), wide: true },
]

function TicketForm({ payload, onSubmit }: FormProps) {
  const L = useLookups()
  type Line = { segmentNumber?: number | null; armId?: number | null; netVolumeL15?: number | null; densityKgM3?: number | null; temperatureC?: number | null }
  const shipments = useQuery({ queryKey: ['shipments', 'TruckLoading'], queryFn: () => api<ShipmentRow[]>('GET', '/shipments?type=TruckLoading') })
  const moment = (key: string) => (String(payload[key]).startsWith('0001') ? '' : String(payload[key]).slice(0, 16))
  const [id, setId] = useState(Number(payload.shipmentId))
  const [time, setTime] = useState({ started: moment('started'), ended: moment('ended') })
  const [lines, setLines] = useState(payload.lines as Line[])
  const open = (shipments.data ?? []).filter((r) => r.shipment.id === id || r.shipment.status === 'Created' || r.shipment.status === 'PartiallyLoaded')
  const segments = open.find((r) => r.shipment.id === id)?.shipment.segments.filter((x) => x.isControl || x.controlNumber == null) ?? []
  return (
    <FieldForm
      initial={payload}
      fields={[{ k: 'paperNumber', label: t('Broj papirnog listića *') }, { k: 'reason', label: t('Zašto je rađeno bez sistema *'), wide: true }]}
      submitLabel={ACCEPT}
      onSubmit={(v) => onSubmit({ ...v, shipmentId: id, started: time.started || '0001-01-01T00:00', ended: time.ended || '0001-01-01T00:00', lines: lines.map((l) => ({ ...l, segmentNumber: l.segmentNumber ?? 0, armId: l.armId ?? 0, netVolumeL15: l.netVolumeL15 ?? 0, densityKgM3: l.densityKgM3 ?? 0, temperatureC: l.temperatureC ?? 15 })) })}
    >
      <div className="row">
        <NativeSelect label={t('Nalog *')} value={id || ''} onChange={(e) => setId(Number(e.currentTarget.value))} data={[{ value: '', label: '–' }, ...open.map((r) => ({ value: String(r.shipment.id), label: `${r.shipment.number} · ${r.registration}` }))]} />
        <TextInput type="datetime-local" label={t('Početak utovara *')} value={time.started} onChange={(e) => setTime({ ...time, started: e.currentTarget.value })} />
        <TextInput type="datetime-local" label={t('Kraj utovara *')} value={time.ended} onChange={(e) => setTime({ ...time, ended: e.currentTarget.value })} />
      </div>
      <RowsEditor<Line>
        rows={lines}
        onChange={setLines}
        create={() => ({ temperatureC: 15 })}
        addLabel={t('+ Dodaj komoru')}
        fields={[
          { k: 'segmentNumber', label: t('Komora'), options: () => segments.map((x) => [x.number, `${x.compartmentNo} · ${nm(L.products, x.productId)}`]) },
          { k: 'armId', label: t('Ruka'), options: () => L.arms.filter((a) => a.productId != null).map((a) => [a.id, a.name ?? '']) },
          { k: 'netVolumeL15', label: t('Utočeno L15') },
          { k: 'densityKgM3', label: t('Gustina na 15 °C') },
          { k: 'temperatureC', label: t('Temperatura, °C') },
        ]}
      />
    </FieldForm>
  )
}

function TestForm({ payload, onSubmit }: FormProps) {
  const L = useLookups()
  const [results, setResults] = useState((payload.results ?? []) as { property: string; value?: number | null }[])
  return (
    <FieldForm
      initial={payload}
      fields={[
        { k: 'tankId', label: t('Rezervoar *'), type: 'select', options: () => named(L.tanks) },
        { k: 'sampledUtc', label: t('Uzorak uzet'), type: 'date' },
        { k: 'laboratory', label: t('Laboratorija') },
        { k: 'certificateNumber', label: t('Broj izveštaja') },
        { k: 'validUntilUtc', label: t('Važi do'), type: 'date' },
        { k: 'note', label: t('Napomena'), wide: true },
      ]}
      submitLabel={ACCEPT}
      onSubmit={(v) => onSubmit({ ...v, tankId: v.tankId ?? 0, results })}
    >
      <div className="grid g4">
        {results.map((r, i) => (
          <TextInput key={i} type="number" step="any" label={r.property} value={r.value ?? ''} onChange={(e) => { const value = e.currentTarget.value === '' ? null : Number(e.currentTarget.value); setResults((all) => all.map((x, j) => (j === i ? { ...x, value } : x))) }} />
        ))}
      </div>
      <p className="muted">{t('Prihvatanjem se upisuju rezultati. Puštanje robe ostaje posebna odluka na ekranu Kvalitet robe.')}</p>
    </FieldForm>
  )
}

function CredentialForm({ payload, onSubmit }: FormProps) {
  const L = useLookups()
  const types = useQuery({ queryKey: ['credential-types'], queryFn: () => api<CredentialType[]>('GET', '/credential-types') })
  const [typeId, setType] = useState(Number(payload.typeId))
  if (!types.data) return null
  const subject = types.data.find((x) => x.id === typeId)?.subject
  const subjects = (): Option[] => (subject === 'Driver' ? L.persons.map((p) => [p.id, p.fullName ?? `#${p.id}`]) : subject === 'TransportUnit' ? L.transportUnits.map((u) => [u.id, u.registrationNumber ?? `#${u.id}`]) : subject ? named(ofType(L, 'Carrier')) : [])
  return (
    <>
      <NativeSelect label={t('Vrsta dozvole *')} value={typeId || ''} onChange={(e) => setType(Number(e.currentTarget.value))} data={[{ value: '', label: '–' }, ...types.data.map((x) => ({ value: String(x.id), label: x.name ?? '' }))]} />
      <FieldForm
        key={typeId}
        initial={payload}
        fields={[
          { k: 'subjectId', label: t('Na koga se odnosi *'), type: 'select', options: subjects },
          { k: 'number', label: t('Broj') },
          { k: 'issuedBy', label: t('Ko je izdao') },
          { k: 'issuedOn', label: t('Izdato'), type: 'day' },
          { k: 'validUntil', label: t('Važi do'), type: 'day' },
        ]}
        submitLabel={ACCEPT}
        onSubmit={(v) => onSubmit({ ...v, typeId, subjectId: v.subjectId ?? 0 })}
      />
    </>
  )
}

function PointsForm({ payload, onSubmit }: FormProps) {
  const [points, setPoints] = useState(payload.points as EquipmentPoint[])
  const devices = useQuery({ queryKey: ['equipment'], queryFn: () => api<EquipmentView[]>('GET', '/equipment') })
  const device = devices.data?.find((d) => d.equipment.id === payload.equipmentId)?.equipment
  const signals = useQuery({ queryKey: ['equipment', 'signals', device?.target, device?.protocol], enabled: !!device, queryFn: () => api<DeviceSignal[]>('GET', `/equipment/signals?target=${device?.target}&protocol=${device?.protocol}`) })
  if (devices.data && !device) return <p className="notice-line">{t('Uređaj više ne postoji.')}</p>
  if (!signals.data) return null
  return (
    <>
      <PointsEditor points={points} signals={signals.data} onChange={setPoints} />
      <div className="row pad"><ActionButton primary onClick={() => onSubmit({ ...payload, points })}>{ACCEPT}</ActionButton></div>
      <p className="muted">{t('Prihvatanjem se upisuju adrese. Uređaj se koristi tek kada se očitavanje potvrdi prema pokazivaču.')}</p>
    </>
  )
}

function Form({ kind, payload, onSubmit }: FormProps & { kind: AiProposal['kind'] }) {
  const L = useLookups()
  const simple = (fields: Field[], fix: (v: Payload) => Payload = (v) => v) => <FieldForm initial={payload} fields={fields} submitLabel={ACCEPT} onSubmit={(v) => onSubmit(fix(v))} />
  if ((kind as string) === 'SetupImport') return <SetupListForm payload={payload} onSubmit={onSubmit} />
  switch (kind) {
    case 'Order':
      return simple(orderFields(L), (v) => ({ ...v, partnerId: v.partnerId ?? 0 }))
    case 'LateEntry':
      return <TicketForm payload={payload} onSubmit={onSubmit} />
    case 'QualityTest':
      return <TestForm payload={payload} onSubmit={onSubmit} />
    case 'Credential':
      return <CredentialForm payload={payload} onSubmit={onSubmit} />
    case 'Note':
      return simple([{ k: 'text', label: t('Zapis'), wide: true }])
    case 'BlockUnit':
      return simple([{ k: 'unitId', label: t('Vozilo *'), type: 'select', options: () => L.transportUnits.map((u) => [u.id, u.registrationNumber ?? `#${u.id}`]) }, { k: 'reason', label: t('Razlog blokade'), wide: true }], (v) => ({ ...v, unitId: v.unitId ?? 0 }))
    case 'LossReview':
      return simple([{ k: 'cause', label: t('Uzrok razlike'), type: 'select', raw: true, required: true, options: () => (Object.keys(CAUSE) as LossCause[]).map((c) => [c, CAUSE[c]]) }, { k: 'note', label: t('Šta je provereno'), wide: true }])
    case 'DevicePoints':
      return <PointsForm payload={payload} onSubmit={onSubmit} />
    case 'QueueOrder':
      return <Button variant="filled" onClick={() => void onSubmit(payload)}>{t('Primeni redosled')}</Button>
  }
}

const RESULT: Record<string, (id: number) => string> = { Order: () => '/porudzbine', Shipment: (id) => `/nalozi/${id}`, QualityTest: () => '/kvalitet', Credential: () => '/dozvole', TransportUnit: () => '/maticni', DailyBalance: () => '/bilans', Equipment: () => '/uredjaji' }

/** Jedan predlog: šta je pročitano, šta nije sigurno i forma u kojoj se sve može ispraviti pre upisa. */
export function ProposalCard({ proposal: p }: { proposal: AiProposal }) {
  const run = useRun()
  const accept = async (payload: Payload) => { await run(() => api('POST', `/assistant/proposals/${p.id}/accept`, { payload }), t('Predlog je prihvaćen i upisan.')) }
  const reject = () =>
    run(async () => {
      const reason = await ask(t('Zašto se predlog odbija?'), '')
      if (reason === null) throw new Cancelled()
      return api('POST', `/assistant/proposals/${p.id}/reject`, { reason })
    }, t('Predlog je odbijen.'))
  return (
    <section className="proposal" aria-label={p.title}>
      <div className="row">
        <h3>{p.title}</h3>
        <Pill tone={DECISION[p.status][1]}>{DECISION[p.status][0]}</Pill>
        <Pill tone={p.byRules ? '' : 'info'}>{p.byRules ? t('po pravilima') : t('AI')}</Pill>
        {p.edited && <Pill tone="info">{t('ispravljen')}</Pill>}
      </div>
      <p className="muted">{PROPOSAL[p.kind]} · {dt(p.createdUtc)}{p.hasFile && <> · <a href={`/api/assistant/proposals/${p.id}/file`} target="_blank" rel="noopener">{t('Otvori papir')}</a></>}</p>
      <p>{p.reason}</p>
      {p.findings.length > 0 && <ul className="findings">{p.findings.map((f) => <li key={f}><Pill tone="warn">{t('proverite')}</Pill> {f}</li>)}</ul>}
      {p.status === 'Open' ? (
        <>
          {p.mayAccept ? <Form kind={p.kind} payload={p.payload} onSubmit={accept} /> : <p className="notice-line">{t('Nemate pravo da prihvatite ovaj predlog. Prihvata ga neko ko tu radnju sme da uradi i ručno.')}</p>}
          <div className="row pad"><ActionButton small danger onClick={reject}>{t('Odbij predlog')}</ActionButton></div>
        </>
      ) : (
        p.decidedBy && (
          <p className="muted">
            {t('Odlučio {name}, {time}.', { name: p.decidedBy, time: dt(p.decidedUtc) })} {p.note} {p.resultType && p.resultId && RESULT[p.resultType] && <Link to={RESULT[p.resultType](p.resultId)}>{t('Otvori upisano')}</Link>}
          </p>
        )
      )}
    </section>
  )
}
