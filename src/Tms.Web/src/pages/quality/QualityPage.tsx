import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Checkbox, Modal, NativeSelect, Table, TextInput } from '@mantine/core'
import { useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { QualityCheck, QualityLimit, QualitySpec, QualityTest, TankQuality } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { Attachments } from '../../components/Attachments'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import type { Values } from '../../components/fields'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { dt, fmt, type Tone } from '../../lib/format'
import { byId, nm, useLookups } from '../../lib/lookups'
import { ask, Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'

const STATE: Record<TankQuality['state'], [string, Tone]> = {
  NotRequired: [t('Provera se ne traži'), ''],
  Released: [t('Odobreno'), 'ok'],
  AwaitingSample: [t('Čeka uzorak'), 'warn'],
  AwaitingDecision: [t('Čeka odluku'), 'warn'],
  Expired: [t('Rok je istekao'), 'bad'],
  Rejected: [t('Odbijeno'), 'bad'],
}
const VERDICT: Record<QualityTest['verdict'], [string, Tone]> = { Pending: [t('Čeka odluku'), 'warn'], Released: [t('Odobreno'), 'ok'], Rejected: [t('Odbijeno'), 'bad'] }
const CHECK: Record<QualityCheck['state'], [string, Tone]> = {
  Ok: [t('U granicama'), 'ok'],
  BelowMin: [t('Ispod granice'), 'bad'],
  AboveMax: [t('Iznad granice'), 'bad'],
  Missing: [t('Nije izmereno'), 'warn'],
  NoLimit: [t('Bez granice'), ''],
}
const mark = ([label, tone]: [string, Tone]) => <Pill tone={tone}>{label}</Pill>
const limits = (x: { min?: number | null; max?: number | null }) => `${x.min == null ? '' : '≥ ' + fmt(x.min, 4)} ${x.max == null ? '' : '≤ ' + fmt(x.max, 4)}`.trim() || '–'
const num = (text: string) => (text.trim() === '' ? null : Number(text))

const TABS = [
  ['stanje', t('Rezervoari i ispitivanja')],
  ['zahtevi', t('Zahtevi kvaliteta')],
] as const

/** Kvalitet robe: šta sme da se toči, ispitivanja i granice po kojima se rezultati ocenjuju. */
export function QualityPage() {
  const [params, setParams] = useSearchParams()
  const tab = params.get('strana') === 'zahtevi' ? 'zahtevi' : 'stanje'
  return (
    <>
      <PageHeader title={t('Kvalitet robe')} middle={<TabBar tabs={TABS} value={tab} onChange={(k) => setParams(k === 'stanje' ? {} : { strana: k })} />} />
      {tab === 'stanje' ? <TanksAndTests /> : <Specs />}
    </>
  )
}

function TanksAndTests() {
  const L = useLookups()
  const { can } = useAuth()
  const manage = can('quality.manage')
  const states = useQuery({ queryKey: ['quality', 'tanks'], queryFn: () => api<TankQuality[]>('GET', '/quality/tanks') })
  const tests = useQuery({ queryKey: ['quality', 'tests'], queryFn: () => api<QualityTest[]>('GET', '/quality/tests') })
  const [editing, setEditing] = useState<Partial<QualityTest> | null>(null)
  const [openId, setOpenId] = useState<number | null>(null)
  const [filesOf, setFilesOf] = useState<number | null>(null)
  if (!states.data || !tests.data) return <PageState queries={[states, tests]} />
  const opened = tests.data.find((x) => x.id === openId)
  return (
    <>
      <div className="card">
        <h2>{t('Šta sme da se toči')}</h2>
        <DataTable<TankQuality>
          rows={states.data}
          rowKey={(s) => s.tankId}
          columns={[
            { title: t('Rezervoar'), render: (s) => nm(L.tanks, s.tankId) },
            { title: t('Roba'), render: (s) => nm(L.materials, byId(L.tanks, s.tankId)?.materialId) },
            { title: t('Stanje'), render: (s) => mark(STATE[s.state]) },
            { title: t('Utovar'), render: (s) => (s.canLoad ? t('dozvoljen') : <Pill tone="bad">{t('zaustavljen')}</Pill>) },
            { title: t('Ispitivanje'), render: (s) => (s.testId ? <button type="button" className="link" onClick={() => setOpenId(s.testId!)}>{s.testNumber}</button> : '–') },
            { title: t('Važi do'), render: (s) => dt(s.validUntilUtc) },
            {
              title: '',
              render: (s) => (
                <div className="row">
                  {manage && <ActionButton small onClick={() => setEditing({ tankId: s.tankId, sampledUtc: new Date().toISOString() })}>{t('Nov uzorak')}</ActionButton>}
                  <ActionButton small onClick={() => setFilesOf(s.tankId)}>{t('Fajlovi')}</ActionButton>
                </div>
              ),
            },
          ]}
        />
      </div>
      <div className="card">
        <h2>{t('Ispitivanja')}</h2>
        <DataTable<QualityTest>
          rows={tests.data}
          rowKey={(x) => x.id}
          columns={[
            { title: t('Broj'), render: (x) => <button type="button" className="link" onClick={() => setOpenId(x.id)}>{x.number}</button> },
            { title: t('Rezervoar'), render: (x) => nm(L.tanks, x.tankId) },
            { title: t('Roba'), render: (x) => nm(L.materials, x.materialId) },
            { title: t('Uzorak uzet'), render: (x) => dt(x.sampledUtc) },
            { title: t('Laboratorija'), render: (x) => <>{x.laboratory || '–'}<span className="sub">{x.certificateNumber}</span></> },
            { title: t('Odluka'), render: (x) => <>{mark(VERDICT[x.verdict])}<span className="sub">{x.decidedBy}</span></> },
          ]}
        />
      </div>
      {opened && <TestModal test={opened} onClose={() => setOpenId(null)} onEdit={() => { setOpenId(null); setEditing(opened) }} />}
      {editing && <TestForm test={editing} onClose={() => setEditing(null)} onSaved={(id) => { setEditing(null); setOpenId(id) }} />}
      {filesOf !== null && (
        <Modal opened onClose={() => setFilesOf(null)} size={980} title={t('Fajlovi – {name}', { name: nm(L.tanks, filesOf) })}>
          <Attachments entityType="Tank" entityId={filesOf} />
        </Modal>
      )}
    </>
  )
}

/** Rezultati prema granicama i odluka. Odobrenje van granica servis dozvoljava samo uz posebno pravo i razlog. */
function TestModal({ test, onClose, onEdit }: { test: QualityTest; onClose: () => void; onEdit: () => void }) {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const checks = useQuery({ queryKey: ['quality', 'checks', test.id, test.version], queryFn: () => api<QualityCheck[]>('GET', `/quality/tests/${test.id}/checks`) })
  const deviates = checks.data?.some((c) => c.state !== 'Ok' && c.state !== 'NoLimit') ?? false
  const decide = (release: boolean) =>
    run(async () => {
      let reason: string | null = null
      if (!release || deviates) {
        reason = await ask(release ? t('Rezultati nisu u granicama ili nisu potpuni. Razlog odobrenja:') : t('Razlog odbijanja:'))
        if (!reason) throw new Cancelled()
      }
      return api('POST', `/quality/tests/${test.id}/decide`, { release, reason })
    }, release ? t('Roba je odobrena za utovar.') : t('Roba je odbijena; utovar iz rezervoara je zaustavljen.'))
  return (
    <Modal opened onClose={onClose} size={980} title={<>{t('Ispitivanje {number}', { number: test.number })} {mark(VERDICT[test.verdict])}</>}>
      <p className="muted">
        {nm(L.tanks, test.tankId)} · {nm(L.materials, test.materialId)} · {dt(test.sampledUtc)}
      </p>
      {checks.data ? (
        <DataTable<QualityCheck>
          rows={checks.data}
          rowKey={(c) => c.property}
          columns={[
            { title: t('Osobina'), render: (c) => <>{c.property}<span className="sub">{c.method}</span></> },
            { title: t('Vrednost'), num: true, render: (c) => `${fmt(c.value, 4)} ${c.unit ?? ''}` },
            { title: t('Granice'), render: limits },
            { title: t('Ocena'), render: (c) => mark(CHECK[c.state]) },
          ]}
        />
      ) : (
        <PageState queries={[checks]} />
      )}
      {test.deviationReason && <p className="notice-line">{test.deviationReason}</p>}
      {test.note && <p>{test.note}</p>}
      <h3>{t('Fajlovi')}</h3>
      <Attachments entityType="QualityTest" entityId={test.id} />
      {test.verdict === 'Pending' && can('quality.manage') && (
        <div className="row" style={{ marginTop: 16 }}>
          <ActionButton primary onClick={() => decide(true)}>{t('Odobri za utovar')}</ActionButton>
          <ActionButton danger onClick={() => decide(false)}>{t('Odbij')}</ActionButton>
          <ActionButton onClick={onEdit}>{t('Izmeni')}</ActionButton>
        </div>
      )}
    </Modal>
  )
}

function TestForm({ test, onClose, onSaved }: { test: Partial<QualityTest>; onClose: () => void; onSaved: (id: number) => void }) {
  const L = useLookups()
  const run = useRun()
  const specs = useQuery({ queryKey: ['quality', 'specs'], queryFn: () => api<QualitySpec[]>('GET', '/quality/specs') })
  const materialId = byId(L.tanks, test.tankId)?.materialId
  const asked = specs.data?.find((s) => s.active && s.materialId === materialId)?.limits ?? []
  const [entered, setEntered] = useState<Record<string, string>>(() => Object.fromEntries((test.results ?? []).map((r) => [r.property, r.value == null ? '' : String(r.value)])))
  // Osobine koje traži zahtev, i one koje su već upisane a u zahtevu ih više nema.
  const rows: Partial<QualityLimit>[] = [...asked, ...Object.keys(entered).filter((p) => !asked.some((l) => l.property === p)).map((property) => ({ property }))]
  const save = async (values: Values) => {
    const results = rows.map((l) => ({ property: l.property, value: num(entered[l.property!] ?? '') })).filter((r) => r.value !== null)
    const saved = await run(() => api<QualityTest>(test.id ? 'PUT' : 'POST', '/quality/tests' + (test.id ? '/' + test.id : ''), { ...values, tankId: test.tankId, sublotId: test.sublotId, version: test.version ?? 0, results }), t('Sačuvano.'))
    if (saved) onSaved(saved.id)
  }
  return (
    <Modal opened onClose={onClose} size={980} title={test.id ? t('Ispitivanje {number}', { number: test.number ?? '' }) : t('Nov uzorak – {name}', { name: nm(L.tanks, test.tankId) })}>
      {specs.data ? (
        <FieldForm
          initial={{ sampledUtc: test.sampledUtc, laboratory: test.laboratory, certificateNumber: test.certificateNumber, validUntilUtc: test.validUntilUtc, note: test.note }}
          fields={[
            { k: 'sampledUtc', label: t('Uzorak uzet'), type: 'date' },
            { k: 'validUntilUtc', label: t('Rezultat važi do'), hint: t('Prazno: dok u rezervoar ne stigne nova roba.'), type: 'date' },
            { k: 'laboratory', label: t('Laboratorija') },
            { k: 'certificateNumber', label: t('Broj izveštaja') },
            { k: 'note', label: t('Napomena'), wide: true },
          ]}
          onSubmit={save}
        >
          <h3>{t('Rezultati')}</h3>
          {rows.length === 0 && <p className="muted">{t('Za ovu robu nema zahteva kvaliteta, pa nema šta da se poredi.')}</p>}
          {rows.map((l) => (
            <div key={l.property} className="row" style={{ marginBottom: 8 }}>
              <span style={{ minWidth: 260 }}>{l.property} <span className="muted">{limits(l)} {l.unit}</span></span>
              <TextInput type="number" step="any" aria-label={l.property} value={entered[l.property!] ?? ''} onChange={(e) => { const v = e.currentTarget.value; setEntered((x) => ({ ...x, [l.property!]: v })) }} />
            </div>
          ))}
        </FieldForm>
      ) : (
        <PageState queries={[specs]} />
      )}
    </Modal>
  )
}

function Specs() {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const manage = can('quality.manage')
  const specs = useQuery({ queryKey: ['quality', 'specs'], queryFn: () => api<QualitySpec[]>('GET', '/quality/specs') })
  const [editing, setEditing] = useState<Partial<QualitySpec> | null>(null)
  if (!specs.data) return <PageState queries={[specs]} />
  const remove = (s: QualitySpec) =>
    run(async () => {
      if (!(await confirmAction(t('Obrisati zapis?')))) throw new Cancelled()
      return api('DELETE', `/quality/specs/${s.id}`)
    }, t('Obrisano.'))
  return (
    <div className="card">
      <p className="muted">{t('Granice unosite iz standarda ili ugovora koji za vas važi. Program ih ne propisuje.')}</p>
      <DataTable<QualitySpec>
        rows={specs.data}
        rowKey={(s) => s.id}
        rowClass={(s) => (s.active ? undefined : 'dim')}
        columns={[
          { title: t('Naziv'), render: (s) => s.name },
          { title: t('Roba'), render: (s) => nm(L.materials, s.materialId) },
          { title: t('Granice'), render: (s) => s.limits?.map((l) => <div key={l.property}>{l.property}: {limits(l)} {l.unit}</div>) },
          { title: t('Aktivan'), render: (s) => (s.active ? t('da') : t('ne')) },
          { title: '', render: (s) => manage && <div className="row"><ActionButton small onClick={() => setEditing(s)}>{t('Izmeni')}</ActionButton><ActionButton small danger onClick={() => remove(s)}>{t('Obriši')}</ActionButton></div> },
        ]}
      />
      {manage && <Button mt={10} onClick={() => setEditing({ active: true, materialId: L.materials[0]?.id, limits: [] })}>{t('+ Dodaj')}</Button>}
      {editing && <SpecForm spec={editing} onClose={() => setEditing(null)} />}
    </div>
  )
}

type LimitDraft = { property: string; unit: string; method: string; min: string; max: string; required: boolean }

function SpecForm({ spec, onClose }: { spec: Partial<QualitySpec>; onClose: () => void }) {
  const L = useLookups()
  const run = useRun()
  const [name, setName] = useState(spec.name ?? '')
  const [materialId, setMaterialId] = useState(String(spec.materialId ?? ''))
  const [active, setActive] = useState(spec.active ?? true)
  const [rows, setRows] = useState<LimitDraft[]>(() => (spec.limits ?? []).map((l) => ({ property: l.property ?? '', unit: l.unit ?? '', method: l.method ?? '', min: l.min == null ? '' : String(l.min), max: l.max == null ? '' : String(l.max), required: l.required ?? true })))
  const set = (i: number, patch: Partial<LimitDraft>) => setRows(rows.map((r, n) => (n === i ? { ...r, ...patch } : r)))
  const save = async () => {
    const body = { ...spec, name, active, materialId: Number(materialId), limits: rows.map((r) => ({ ...r, unit: r.unit || null, method: r.method || null, min: num(r.min), max: num(r.max) })) }
    if (await run(() => api(spec.id ? 'PUT' : 'POST', '/quality/specs' + (spec.id ? '/' + spec.id : ''), body), t('Sačuvano.'))) onClose()
  }
  const text = (i: number, k: 'property' | 'unit' | 'method' | 'min' | 'max', label: string) => (
    <TextInput aria-label={label} type={k === 'min' || k === 'max' ? 'number' : 'text'} step="any" value={rows[i][k]} onChange={(e) => set(i, { [k]: e.currentTarget.value })} />
  )
  const heads = [t('Osobina'), t('Jedinica'), t('Metoda'), t('Najmanje'), t('Najviše'), t('Obavezno'), '']
  return (
    <Modal opened onClose={onClose} size={1100} title={t('Zahtev kvaliteta')}>
      <div className="row" style={{ alignItems: 'flex-end', marginBottom: 14 }}>
        <TextInput label={t('Naziv')} value={name} onChange={(e) => setName(e.currentTarget.value)} />
        <NativeSelect label={t('Roba')} value={materialId} onChange={(e) => setMaterialId(e.currentTarget.value)} data={L.materials.map((m) => ({ value: String(m.id), label: m.name ?? '' }))} />
        <Checkbox mb={8} label={t('Aktivan')} checked={active} onChange={(e) => setActive(e.currentTarget.checked)} />
      </div>
      <Table className="data">
        <Table.Thead><Table.Tr>{heads.map((h, i) => <Table.Th key={i}>{h}</Table.Th>)}</Table.Tr></Table.Thead>
        <Table.Tbody>
          {rows.map((r, i) => (
            <Table.Tr key={i}>
              <Table.Td>{text(i, 'property', heads[0])}</Table.Td>
              <Table.Td>{text(i, 'unit', heads[1])}</Table.Td>
              <Table.Td>{text(i, 'method', heads[2])}</Table.Td>
              <Table.Td>{text(i, 'min', heads[3])}</Table.Td>
              <Table.Td>{text(i, 'max', heads[4])}</Table.Td>
              <Table.Td><Checkbox aria-label={heads[5]} checked={r.required} onChange={(e) => set(i, { required: e.currentTarget.checked })} /></Table.Td>
              <Table.Td><Button size="compact-sm" aria-label={t('Ukloni red')} onClick={() => setRows(rows.filter((_, n) => n !== i))}>×</Button></Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
      <div className="row" style={{ marginTop: 12 }}>
        <Button onClick={() => setRows([...rows, { property: '', unit: '', method: '', min: '', max: '', required: true }])}>{t('+ Osobina')}</Button>
        <ActionButton primary onClick={save}>{t('Sačuvaj')}</ActionButton>
      </div>
    </Modal>
  )
}
