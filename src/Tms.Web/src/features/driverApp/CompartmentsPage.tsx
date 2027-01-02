import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Checkbox, Modal, NativeSelect } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm, type Field, type Option } from '../../components/FieldForm'
import type { Values } from '../../components/fields'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { RowsEditor } from '../../components/RowsEditor'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { fmt, type Tone } from '../../lib/format'
import { nm, useLookups } from '../../lib/lookups'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import type { CargoPlan, Declared, LoadLimit, MixBan, Proposal, TripRow } from './types'

const TABS = [['plan', t('Predlog')], ['limits', t('Granice vozila')], ['bans', t('Zabrane mešanja')]] as const
const FINDING: Record<CargoPlan['findings'][number]['kind'], [string, Tone]> = { Blocks: [t('ne može'), 'bad'], NotChecked: [t('nije provereno'), 'warn'], Note: [t('napomena'), 'info'] }
const BAN: Record<MixBan['kind'], string> = { AfterInCompartment: t('druga ne sme posle prve u istu komoru'), SameVehicle: t('ne smeju zajedno na isto vozilo') }

/** Raspored robe po komorama: predlog po pravilima, koji operater prihvata u nalog. */
export function CompartmentsPage() {
  const [tab, setTab] = useState<(typeof TABS)[number][0]>('plan')
  return (
    <>
      <PageHeader title={t('Raspored po komorama')} middle={<TabBar tabs={TABS} value={tab} onChange={setTab} />} />
      {tab === 'plan' ? <Plan /> : tab === 'limits' ? <Limits /> : <Bans />}
    </>
  )
}

function Plan() {
  const L = useLookups()
  const run = useRun()
  const [id, setId] = useState<number | null>(null)
  const [declared, setDeclared] = useState<Declared[]>([])
  const [result, setResult] = useState<Proposal | null>(null)
  const trips = useQuery({ queryKey: ['driver-app', 'trips'], queryFn: () => api<TripRow[]>('GET', '/driver-app/trips') })
  if (!trips.data) return <PageState queries={[trips]} />
  const open = trips.data.filter((r) => r.shipmentId && r.type === 'TruckLoading' && r.status === 'Created')
  const load = async (shipment: number, said: Declared[]) => setResult((await run(() => api<Proposal>('POST', `/driver-app/compartments/${shipment}`, { declared: said }))) ?? null)
  const choose = (value: string) => {
    const shipment = value ? Number(value) : null
    setId(shipment)
    setDeclared([])
    setResult(null)
    if (shipment) void load(shipment, [])
  }
  const say = (no: number, change: Partial<Declared>) => setDeclared((all) => [...all.filter((d) => d.compartmentNo !== no), { productId: null, cleaned: false, ...all.find((d) => d.compartmentNo === no), ...change, compartmentNo: no }])
  const accept = async () => {
    if (await run(() => api('POST', `/driver-app/compartments/${id}/accept`, { version: result!.version, fills: result!.proposal.fills, declared }), t('Raspored je upisan u nalog.'))) await load(id!, declared)
  }
  return (
    <>
      <div className="card">
        <NativeSelect label={t('Nalog')} value={id ?? ''} onChange={(e) => choose(e.currentTarget.value)} data={[{ value: '', label: '–' }, ...open.map((r) => ({ value: String(r.shipmentId), label: `${r.number} · ${r.vehicle}` }))]} style={{ maxWidth: 360 }} />
        <p className="muted">{t('Predlog pravi servis po pravilima, bez AI modela. U nalog ulazi tek kada ga prihvatite.')}</p>
      </div>
      {result && (
        <>
          <div className="card">
            <h2>{t('Predlog')}</h2>
            <PlanView p={result} plan={result.proposal} />
            {result.editable ? <div className="row" style={{ marginTop: 10 }}>{result.proposal.acceptable && <ActionButton primary onClick={accept}>{t('Prihvati raspored')}</ActionButton>}</div> : <p className="notice-line">{t('Nalog je u redu ili je počeo, pa se raspored ne menja.')}</p>}
          </div>
          <div className="card"><h2>{t('Sada na nalogu')}</h2><PlanView p={result} plan={result.current} /></div>
          <div className="card">
            <h2>{t('Šta je bilo u komorama')}</h2>
            <p className="muted">{t('Iz servisa se zna samo poslednji utovar na ovom terminalu. Ako je vozilo u međuvremenu vozilo nešto drugo, upišite to.')}</p>
            <DataTable
              rows={result.compartments}
              rowKey={(c) => c.number}
              columns={[
                { title: t('Komora'), render: (c) => <>{c.number}<span className="sub">{c.unit}</span></> },
                { title: t('Kapacitet L'), num: true, render: (c) => fmt(c.capacityL) },
                { title: t('Poslednja roba'), render: (c) => <>{c.previous ?? t('nepoznato')}{c.fromHistory && <span className="sub">{t('iz istorije servisa')}</span>}</> },
                { title: t('Po izjavi vozača'), render: (c) => <NativeSelect aria-label={t('Prethodna roba u komori {n}', { n: c.number })} value={declared.find((d) => d.compartmentNo === c.number)?.productId ?? ''} onChange={(e) => say(c.number, { productId: e.currentTarget.value ? Number(e.currentTarget.value) : null })} data={[{ value: '', label: '–' }, ...L.products.map((p) => ({ value: String(p.id), label: p.name ?? '' }))]} /> },
                { title: t('Oprana'), render: (c) => <Checkbox aria-label={t('Komora {n} je oprana', { n: c.number })} checked={declared.find((d) => d.compartmentNo === c.number)?.cleaned ?? false} onChange={(e) => say(c.number, { cleaned: e.currentTarget.checked })} /> },
              ]}
            />
            <div className="row" style={{ marginTop: 10 }}><ActionButton onClick={() => load(id!, declared)}>{t('Izračunaj ponovo')}</ActionButton></div>
          </div>
        </>
      )}
    </>
  )
}

function PlanView({ p, plan }: { p: Proposal; plan: CargoPlan }) {
  return (
    <>
      {plan.fills.length > 0 && (
        <DataTable
          rows={plan.fills}
          rowKey={(_, i) => i}
          columns={[
            { title: t('Komora'), render: (f) => f.compartmentNo },
            { title: t('Proizvod'), render: (f) => p.products[f.productId] },
            { title: t('Porudžbina'), render: (f) => p.orders[f.orderId] },
            { title: t('Količina L15'), num: true, render: (f) => fmt(f.quantityL15) },
          ]}
        />
      )}
      {plan.cargoKg !== null && <p>{t('Masa robe: {n} kg', { n: fmt(plan.cargoKg) })}</p>}
      {plan.axles.map((a) => <p key={a.unit}>{t('{unit}: prednji oslonac {front} kg, zadnji {rear} kg', { unit: a.unit, front: fmt(a.frontKg), rear: fmt(a.rearKg) })}</p>)}
      <ul className="attention">{plan.findings.map((f, i) => <li key={i}><Pill tone={FINDING[f.kind][1]}>{FINDING[f.kind][0]}</Pill><div>{f.text}</div></li>)}</ul>
    </>
  )
}

type Position = { compartmentNo: number | null; centerM: number | null }
function Limits() {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const [editing, setEditing] = useState<{ values: Values; positions: Position[] } | null>(null)
  const list = useQuery({ queryKey: ['driver-app', 'limits'], queryFn: () => api<LoadLimit[]>('GET', '/driver-app/load-limits') })
  if (!list.data) return <PageState queries={[list]} />
  const number = (k: string, label: string): Field => ({ k, label, type: 'number', nullable: true })
  const fields: Field[] = [
    { k: 'unitId', label: t('Vozilo'), type: 'select', required: true, options: () => L.transportUnits.filter((u) => (u.compartments ?? []).length > 0).map((u): Option => [u.id, u.registrationNumber ?? '']) },
    number('maxFillPercent', t('Najveće punjenje %')), number('noFillFromPercent', t('Zabranjeno punjenje od %')), number('noFillToPercent', t('Zabranjeno punjenje do %')), number('loadTemperatureC', t('Temperatura robe °C')),
    number('frontPositionM', t('Položaj prednjeg oslonca m')), number('rearPositionM', t('Položaj zadnjeg oslonca m')), number('frontEmptyKg', t('Prednji oslonac, prazno kg')), number('rearEmptyKg', t('Zadnji oslonac, prazno kg')), number('frontMaxKg', t('Prednji oslonac, najviše kg')), number('rearMaxKg', t('Zadnji oslonac, najviše kg')),
    { k: 'note', label: t('Napomena'), wide: true },
  ]
  const save = async (values: Values) => {
    const body = { ...values, positions: editing!.positions.filter((p) => p.compartmentNo !== null && p.centerM !== null) }
    if (await run(() => api(values.id ? 'PUT' : 'POST', '/driver-app/load-limits' + (values.id ? `/${values.id as number}` : ''), body), t('Sačuvano.'))) setEditing(null)
  }
  return (
    <div className="card">
      <p className="muted">{t('Podatke unosite iz papira vozila. Prazno polje znači da se to ne proverava.')}</p>
      <DataTable<LoadLimit>
        rows={list.data}
        rowKey={(l) => l.id}
        columns={[
          { title: t('Vozilo'), render: (l) => <>{nm(L.transportUnits.map((u) => ({ id: u.id, name: u.registrationNumber })), l.unitId)}<span className="sub">{l.note}</span></> },
          { title: t('Najveće punjenje %'), num: true, render: (l) => fmt(l.maxFillPercent, 1) },
          { title: t('Zabranjeno punjenje'), render: (l) => (l.noFillFromPercent === null ? '–' : `${fmt(l.noFillFromPercent, 1)} – ${fmt(l.noFillToPercent, 1)} %`) },
          { title: t('Oslonci, najviše kg'), render: (l) => `${fmt(l.frontMaxKg)} / ${fmt(l.rearMaxKg)}` },
          { title: '', render: (l) => can('master.edit') && <Actions onEdit={() => setEditing({ values: { ...l }, positions: l.positions })} path={`/driver-app/load-limits/${l.id}`} /> },
        ]}
      />
      {can('master.edit') && <Button mt={10} onClick={() => setEditing({ values: {}, positions: [] })}>{t('+ Dodaj')}</Button>}
      {editing && (
        <Modal opened size={900} onClose={() => setEditing(null)} title={t('Granice vozila')}>
          <FieldForm fields={fields} initial={editing.values} onSubmit={save}>
            <h3>{t('Položaj komora')}</h3>
            <RowsEditor<Position> fields={[{ k: 'compartmentNo', label: t('Komora') }, { k: 'centerM', label: t('Sredina komore m') }]} rows={editing.positions} onChange={(positions) => setEditing({ ...editing, positions })} create={(n) => ({ compartmentNo: n + 1, centerM: null })} addLabel={t('+ Dodaj')} />
          </FieldForm>
        </Modal>
      )}
    </div>
  )
}

function Bans() {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const [editing, setEditing] = useState<Values | null>(null)
  const list = useQuery({ queryKey: ['driver-app', 'bans'], queryFn: () => api<MixBan[]>('GET', '/driver-app/mix-bans') })
  if (!list.data) return <PageState queries={[list]} />
  const products = (): Option[] => L.products.map((p) => [p.id, p.name ?? ''])
  const save = async (values: Values) => {
    if (await run(() => api(values.id ? 'PUT' : 'POST', '/driver-app/mix-bans' + (values.id ? `/${values.id as number}` : ''), values), t('Sačuvano.'))) setEditing(null)
  }
  return (
    <div className="card">
      <p className="muted">{t('Zabrane unosite po pravilima svog terminala. Servis nema ugrađen spisak.')}</p>
      <DataTable<MixBan>
        rows={list.data}
        rowKey={(b) => b.id}
        columns={[
          { title: t('Prva roba'), render: (b) => nm(L.products, b.firstProductId) },
          { title: t('Druga roba'), render: (b) => nm(L.products, b.secondProductId) },
          { title: t('Zabrana'), render: (b) => <>{BAN[b.kind]}{b.kind === 'AfterInCompartment' && b.allowedAfterCleaning && <span className="sub">{t('osim ako je komora oprana')}</span>}</> },
          { title: t('Razlog'), render: (b) => b.reason },
          { title: '', render: (b) => can('master.edit') && <Actions onEdit={() => setEditing({ ...b })} path={`/driver-app/mix-bans/${b.id}`} /> },
        ]}
      />
      {can('master.edit') && <Button mt={10} onClick={() => setEditing({ kind: 'AfterInCompartment', allowedAfterCleaning: true })}>{t('+ Dodaj')}</Button>}
      {editing && (
        <Modal opened size={700} onClose={() => setEditing(null)} title={t('Zabrana mešanja')}>
          <FieldForm
            initial={editing}
            onSubmit={save}
            fields={[
              { k: 'kind', label: t('Zabrana'), type: 'select', raw: true, required: true, options: () => Object.entries(BAN) },
              { k: 'firstProductId', label: t('Prva roba'), type: 'select', required: true, options: products },
              { k: 'secondProductId', label: t('Druga roba'), type: 'select', required: true, options: products },
              { k: 'allowedAfterCleaning', label: t('Dozvoljeno posle pranja komore'), type: 'check' },
              { k: 'reason', label: t('Razlog'), wide: true },
            ]}
          />
        </Modal>
      )}
    </div>
  )
}

function Actions({ onEdit, path }: { onEdit: () => void; path: string }) {
  const run = useRun()
  return (
    <div className="row">
      <ActionButton small onClick={onEdit}>{t('Izmeni')}</ActionButton>
      <ActionButton small danger onClick={() => run(async () => { if (!(await confirmAction(t('Obrisati zapis?')))) throw new Cancelled(); return api('DELETE', path) }, t('Obrisano.'))}>{t('Obriši')}</ActionButton>
    </div>
  )
}
