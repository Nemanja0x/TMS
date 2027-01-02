import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, FileButton, NativeSelect, Textarea } from '@mantine/core'
import { Link, useSearchParams } from 'react-router'
import { api, upload } from '../../api/client'
import type { AiTask, ImportKindInfo, ImportResult, ImportRow } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { language, t } from '../../i18n'
import { ASSISTANT } from '../../lib/assistant'
import type { Tone } from '../../lib/format'
import { useRefreshLookups, useRun } from '../../lib/useRun'
import { TaskCard } from '../../pages/assistant/TaskCard'
import type { ImportColumn, ImportColumns } from './types'

const SETUP = ['materials', 'products', 'tanks', 'bays', 'arms', 'movements']
const ACTION: Record<ImportRow['action'], [string, Tone]> = { New: [t('novo'), 'ok'], Update: [t('menja se'), 'info'], Same: [t('isto'), ''], Error: [t('greška'), 'bad'] }

/** Uvoz postojećih tabela: šta je koja kolona, pregled, pa upis. Sa greškom se ne upisuje ništa. */
export function TablesTab() {
  const run = useRun()
  const refreshLookups = useRefreshLookups()
  const { can } = useAuth()
  const [params, setParams] = useSearchParams()
  const kinds = useQuery({ queryKey: ['import-kinds'], queryFn: () => api<ImportKindInfo[]>('GET', '/import/kinds'), staleTime: Infinity })
  const [file, setFile] = useState<File | null>(null)
  const [columns, setColumns] = useState<ImportColumns | null>(null)
  const [result, setResult] = useState<ImportResult | null>(null)
  if (!kinds.data) return <PageState queries={[kinds]} />
  const mine = kinds.data.filter((k) => SETUP.includes(k.key))
  const wanted = params.get('vrsta')
  const kind = mine.find((k) => k.key === wanted) ?? mine[0]
  const other = kinds.data.find((k) => k.key === wanted && !SETUP.includes(k.key))

  const query = (name: string, map?: Record<string, string>, apply?: boolean) => new URLSearchParams({ fileName: name, ...(map && { map: JSON.stringify(map) }), ...(apply !== undefined && { apply: String(apply) }) })
  /** Posle ispravke se šalje ceo izbor, pa servis više ništa ne pogađa sam. */
  const mapOf = (list: ImportColumn[]) => ({ ...Object.fromEntries(kind.fields.map((f) => [f.key, ''])), ...Object.fromEntries(list.filter((c) => c.field).map((c) => [c.field!, c.header])) })
  const read = (f: File, map?: Record<string, string>) =>
    run(async () => {
      setResult(null)
      const found = await upload<ImportColumns>(`/setup/import/${kind.key}/columns?${query(f.name, map)}`, f)
      setColumns(found)
      if (found.missing.length === 0) setResult(await upload<ImportResult>(`/setup/import/${kind.key}?${query(f.name, map ?? mapOf(found.columns), false)}`, f))
    })
  const choose = (f: File | null) => {
    setFile(f)
    setColumns(null)
    setResult(null)
    if (f) void read(f)
  }
  const correct = (header: string, field: string) => {
    const list = columns!.columns.map((c) => (c.header === header ? { ...c, field: field || null } : c.field === field ? { ...c, field: null } : c))
    void read(file!, mapOf(list))
  }
  const write = async () => {
    const r = await run(() => upload<ImportResult>(`/setup/import/${kind.key}?${query(file!.name, mapOf(columns!.columns), true)}`, file!), t('Uvezeno.'))
    if (r) { setResult(r); void refreshLookups() }
  }
  const changes = result ? result.new + result.updated : 0
  return (
    <>
      <div className="card">
        {other && <p className="notice-line">{t('{title}: ovaj spisak se uvozi na ekranu Uvoz iz tabele.', { title: other.title })} <Link to="/uvoz">{t('Otvori ekran')}</Link></p>}
        <div className="row" style={{ alignItems: 'flex-end' }}>
          <NativeSelect label={t('Šta se uvozi')} value={kind.key} onChange={(e) => { setParams({ vrsta: e.currentTarget.value }); choose(null) }} data={mine.map((k) => ({ value: k.key, label: k.title }))} />
          <FileButton key={kind.key} onChange={choose} accept=".xlsx,.csv">
            {(props) => <Button {...props} variant="filled">{t('Izaberi fajl (.xlsx ili .csv)')}</Button>}
          </FileButton>
          <a className="download" href={`/api/import/${kind.key}/template?lang=${language()}`}>{t('Prazna tabela')}</a>
        </div>
        <p className="muted" style={{ margin: '12px 0 0' }}>{t('Tabela ne mora da ima iste nazive kolona. Posle izbora vidite šta je prepoznato i možete da ispravite.')}</p>
      </div>
      {file && columns && (
        <div className="card">
          <h2>{t('Šta je koja kolona')}</h2>
          {columns.missing.length > 0 && <p className="notice-line">{t('Izaberite kolonu za: {list}', { list: columns.missing.join(', ') })}</p>}
          <DataTable<ImportColumn>
            rows={columns.columns}
            rowKey={(c) => c.header}
            columns={[
              { title: t('Kolona u tabeli'), render: (c) => c.header },
              { title: t('Primer'), render: (c) => c.samples.join(', ') },
              { title: t('Upisuje se kao'), render: (c) => <NativeSelect aria-label={t('Upisuje se kao: {header}', { header: c.header })} value={c.field ?? ''} onChange={(e) => correct(c.header, e.currentTarget.value)} data={[{ value: '', label: t('ne uvozi se') }, ...kind.fields.map((f) => ({ value: f.key, label: f.label }))]} /> },
              { title: t('Jedinica'), render: (c) => c.unit ?? '' },
              { title: '', render: (c) => (c.field && !c.certain ? <Pill tone="warn">{t('proverite')}</Pill> : null) },
            ]}
          />
        </div>
      )}
      {file && result && (
        <div className="card">
          <h2>{t('Šta će biti upisano')}</h2>
          <p>
            <Pill tone="ok">{t('novih {n}', { n: result.new })}</Pill> <Pill tone="info">{t('izmenjenih {n}', { n: result.updated })}</Pill> <Pill>{t('istih {n}', { n: result.same })}</Pill> {result.errors > 0 && <Pill tone="bad">{t('sa greškom {n}', { n: result.errors })}</Pill>}
          </p>
          {result.applied ? <p>{t('Uvoz je završen.')}</p> : result.errors > 0 ? <p>{t('Ispravite greške u tabeli i izaberite je ponovo. Dok ima grešaka, ništa se ne upisuje.')}</p> : changes > 0 ? <ActionButton primary onClick={write}>{t('Uvezi {n} zapisa', { n: changes })}</ActionButton> : <p>{t('Sve iz tabele je već upisano.')}</p>}
          <DataTable<ImportRow>
            rows={result.rows}
            rowKey={(r) => r.row}
            columns={[
              { title: t('Red'), num: true, render: (r) => r.row },
              { title: t('Zapis'), render: (r) => r.name },
              { title: t('Ishod'), render: (r) => <Pill tone={ACTION[r.action][1]}>{ACTION[r.action][0]}</Pill> },
              { title: t('Greške'), render: (r) => r.errors.map((e) => <div key={e}>{e}</div>) },
            ]}
          />
        </div>
      )}
      {can(ASSISTANT) && <ReadList />}
    </>
  )
}

/** Spisak koji nije u tabeli: pomoćnik ga prepiše i napravi predlog, a čovek ga proveri i prihvati. */
function ReadList() {
  const run = useRun()
  const [text, setText] = useState('')
  const [task, setTask] = useState<number | null>(null)
  const start = async (action: () => Promise<AiTask>) => {
    const r = await run(action)
    if (r) setTask(r.id)
  }
  return (
    <>
      <div className="card">
        <h2>{t('Spisak nije u tabeli?')}</h2>
        <p className="muted">{t('Nalepite ga ovde, ili dodajte PDF ili sliku. Pomoćnik pravi predlog, a upisuje se tek kada ga prihvatite. Bez AI modela se čita samo nalepljena tabela.')}</p>
        <Textarea label={t('Nalepljen spisak')} autosize minRows={4} value={text} onChange={(e) => setText(e.currentTarget.value)} />
        <div className="row pad">
          <ActionButton primary onClick={() => start(() => api<AiTask>('POST', '/assistant/tasks', { kind: 'SetupList', text }))}>{t('Pročitaj spisak')}</ActionButton>
          <FileButton accept="application/pdf,image/png,image/jpeg" onChange={(f) => { if (f) void start(() => upload<AiTask>('/assistant/files?' + new URLSearchParams({ kind: 'SetupList', fileName: f.name }), f)) }}>
            {(props) => <Button {...props} variant="default">{t('Dodaj fajl (PDF, PNG, JPEG)')}</Button>}
          </FileButton>
        </div>
      </div>
      {task !== null && <TaskCard id={task} title={t('Pročitan spisak')} />}
    </>
  )
}
