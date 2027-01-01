import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, FileButton, Modal, Textarea, TextInput } from '@mantine/core'
import { api, upload } from '../../api/client'
import type { AiTask, DeviceSignal, DeviceValue, EquipmentPoint, EquipmentReading, EquipmentView } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { ASSISTANT, useAssistantState } from '../../lib/assistant'
import { COMPARE, PROTOCOL, withFixes } from '../../lib/devices'
import { dt } from '../../lib/format'
import { useRun } from '../../lib/useRun'
import { TaskCard } from '../assistant/TaskCard'
import { PointsEditor } from './PointsEditor'

type Tab = 'signali' | 'uputstvo' | 'provera'

/** Povezivanje jednog uređaja: gde je koji signal, šta se čita i potvrda prema pokazivaču. */
export function DeviceModal({ view, onClose }: { view: EquipmentView; onClose: () => void }) {
  const { can } = useAuth()
  const { equipment: e } = view
  const modbus = e.protocol === 'ModbusTcp'
  const [tab, setTab] = useState<Tab>(modbus && view.missing.length > 0 ? 'signali' : 'provera')
  const tabs: [Tab, string][] = [...(modbus ? ([['signali', t('Signali')]] as [Tab, string][]) : []), ...(modbus && can(ASSISTANT) ? ([['uputstvo', t('Pročitaj iz uputstva')]] as [Tab, string][]) : []), ['provera', t('Očitavanje i potvrda')]]
  return (
    <Modal opened onClose={onClose} size={1160} title={e.name}>
      <p className="muted">{PROTOCOL[e.protocol]} · {e.host}:{e.port}</p>
      <TabBar tabs={tabs} value={tab} onChange={setTab} />
      {tab === 'signali' ? <Signals key={e.version} view={view} /> : tab === 'uputstvo' ? <Manual id={e.id} /> : <Check view={view} />}
    </Modal>
  )
}

function Signals({ view: { equipment: e } }: { view: EquipmentView }) {
  const run = useRun()
  const signals = useQuery({ queryKey: ['equipment', 'signals', e.target, e.protocol], queryFn: () => api<DeviceSignal[]>('GET', `/equipment/signals?target=${e.target}&protocol=${e.protocol}`) })
  const [points, setPoints] = useState<EquipmentPoint[]>(e.points)
  if (!signals.data) return <PageState queries={[signals]} />
  return (
    <>
      <p className="muted">{t('Uputstva često broje registre od jedan: 40001 je adresa 0 u registrima Holding. Ako se pogreši, očitavanje to pokaže i ponudi ispravku.')}</p>
      <PointsEditor points={points} signals={signals.data} onChange={setPoints} />
      <div className="row pad"><ActionButton primary onClick={() => run(() => api('PUT', `/equipment/${e.id}`, { ...e, points }), t('Sačuvano.'))}>{t('Sačuvaj')}</ActionButton></div>
      <details className="source">
        <summary>{t('Šta koji signal znači')}</summary>
        <DataTable rows={signals.data} rowKey={(s) => s.signal} columns={[{ title: t('Signal'), render: (s) => s.signal }, { title: t('Smer'), render: (s) => (s.writes ? t('servis upisuje') : t('servis čita')) }, { title: t('Obavezan'), render: (s) => (s.required ? t('da') : '') }, { title: t('Značenje'), render: (s) => s.description }]} />
      </details>
    </>
  )
}

/** Tabela registara iz uputstva postaje predlog opisa; upisuje se tek kada se prihvati. */
function Manual({ id }: { id: number }) {
  const run = useRun()
  const state = useAssistantState()
  const [text, setText] = useState('')
  const [task, setTask] = useState<number | null>(null)
  const start = async (job: () => Promise<AiTask>) => {
    const created = await run(job)
    if (created) setTask(created.id)
  }
  return (
    <>
      <p className="muted">{t('Dodajte stranu uputstva sa tabelom registara ili nalepite tabelu. Pomoćnik pronalazi adrese, a vi ih proverite; uređaj se i posle toga potvrđuje prema pokazivaču.')}</p>
      <div className="row pad">
        <FileButton onChange={(file) => file && void start(() => upload<AiTask>('/assistant/files?' + new URLSearchParams({ kind: 'Registers', fileName: file.name, subjectId: String(id) }), file))} accept="application/pdf,image/png,image/jpeg">
          {(props) => <Button {...props} disabled={!state.data?.ready} title={state.data?.ready ? undefined : t('Za PDF i slike je potreban AI model.')}>{t('Dodaj fajl (PDF, PNG, JPEG)')}</Button>}
        </FileButton>
      </div>
      <Textarea label={t('Tabela iz uputstva')} autosize minRows={4} maxRows={12} value={text} onChange={(e) => setText(e.currentTarget.value)} />
      <div className="row pad"><Button variant="filled" disabled={!text.trim()} onClick={() => void start(() => api<AiTask>('POST', '/assistant/tasks', { kind: 'Registers', subjectId: id, text }))}>{t('Pročitaj tabelu')}</Button></div>
      {task !== null && <TaskCard key={task} id={task} title={t('Pročitani signali')} />}
    </>
  )
}

function Check({ view: { equipment: e, missing } }: { view: EquipmentView }) {
  const run = useRun()
  const [reading, setReading] = useState<EquipmentReading | null>(null)
  const [seen, setSeen] = useState<Record<string, string>>({})
  const [note, setNote] = useState('')
  const read = async () => { const r = await run(() => api<EquipmentReading>('POST', `/equipment/${e.id}/read`)); if (r) setReading(r) }
  const apply = async (fixes: EquipmentPoint[]) => { if (await run(() => api('PUT', `/equipment/${e.id}`, { ...e, points: withFixes(e.points, fixes) }), t('Opis je ispravljen.'))) await read() }
  const verify = () => run(() => api('POST', `/equipment/${e.id}/verify`, { seen: Object.entries(seen).filter(([, v]) => v !== '').map(([signal, v]) => ({ signal, value: Number(v) })), note: note || null }), t('Uređaj je potvrđen.'))
  // Zajedno se primenjuju samo signali za koje postoji jedno objašnjenje; između dva bira čovek.
  const fixes = reading?.hints.flatMap((h) => (h.fix && reading.hints.filter((x) => x.signal === h.signal).length === 1 ? [h.fix] : [])) ?? []
  const ready = reading?.snapshot.online && missing.length === 0
  return (
    <>
      {e.verifiedUtc && <p><Pill tone="ok">{t('potvrđen')}</Pill> {e.verifiedBy}, {dt(e.verifiedUtc)}. {e.verifiedNote} <ActionButton small danger onClick={() => run(() => api('POST', `/equipment/${e.id}/suspend`), t('Uređaj se više ne koristi.'))}>{t('Povuci iz rada')}</ActionButton></p>}
      {missing.length > 0 && <p className="notice-line">{t('Pre potvrde opišite i: {signals}.', { signals: missing.join(', ') })}</p>}
      <div className="row pad"><ActionButton primary onClick={read}>{reading ? t('Očitaj ponovo') : t('Očitaj uređaj')}</ActionButton>{reading && <span className="muted">{dt(reading.snapshot.atUtc)}</span>}</div>
      {reading && !reading.snapshot.online && <p className="notice-line">{reading.snapshot.error}</p>}
      {reading && reading.hints.length > 0 && (
        <section aria-label={t('Šta verovatno nije u redu')}>
          <h3>{t('Šta verovatno nije u redu')}</h3>
          <ul className="findings">{reading.hints.map((h) => <li key={h.text}><Pill tone="warn">{h.signal}</Pill> {h.text} {h.fix && <ActionButton small onClick={() => apply([h.fix!])}>{t('Primeni')}</ActionButton>}</li>)}</ul>
          {fixes.length > 1 && <ActionButton small onClick={() => apply(fixes)}>{t('Primeni sve ispravke')}</ActionButton>}
        </section>
      )}
      {reading?.snapshot.online && (
        <DataTable<DeviceValue>
          rows={reading.snapshot.values}
          rowKey={(v) => v.signal}
          columns={[
            { title: t('Signal'), render: (v) => <>{v.signal}{COMPARE[v.signal] && <span className="sub">{COMPARE[v.signal]}</span>}</> },
            { title: t('Vrednost'), num: true, render: (v) => v.value ?? '–' },
            { title: t('Primljeno'), render: (v) => <code>{v.raw}</code> },
            { title: '', render: (v) => v.problem && <><Pill tone="bad">{t('ne koristi se')}</Pill><span className="sub">{v.problem}</span></> },
          ]}
        />
      )}
      {ready && (
        <section aria-label={t('Potvrda')}>
          <h3>{t('Potvrda')}</h3>
          <p className="muted">{reading.compare.length > 0 ? t('Upišite šta u ovom trenutku piše na pokazivaču samog uređaja. Servis ga odmah ponovo čita i prihvata potvrdu samo ako se slaže.') : t('Opišite šta je na licu mesta provereno: koja komanda, šta je uređaj uradio i da li blokade rade. To servis ne može sam da vidi.')}</p>
          <div className="row">
            {reading.compare.map((signal) => <TextInput key={signal} type="number" step="any" label={COMPARE[signal] ?? signal} value={seen[signal] ?? ''} onChange={(ev) => { const value = ev.currentTarget.value; setSeen((s) => ({ ...s, [signal]: value })) }} />)}
          </div>
          <Textarea label={reading.compare.length > 0 ? t('Napomena') : t('Šta je provereno *')} autosize minRows={2} value={note} onChange={(ev) => setNote(ev.currentTarget.value)} />
          <div className="row pad"><ActionButton primary onClick={verify}>{t('Potvrdi uređaj')}</ActionButton></div>
        </section>
      )}
    </>
  )
}
