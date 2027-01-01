import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, FileButton, NativeSelect, Textarea, TextInput } from '@mantine/core'
import { useSearchParams } from 'react-router'
import { api, upload } from '../../api/client'
import type { AiAccuracy, AiKind, AiProposal, AiTask, ShiftHandover } from '../../api/types'
import { ActionButton } from '../../components/ActionButton'
import { AttentionList } from '../../components/AttentionList'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { PROPOSAL, READING, useAssistantState, useTask } from '../../lib/assistant'
import { dt, fmt } from '../../lib/format'
import { useLookups } from '../../lib/lookups'
import { ask, Cancelled } from '../../lib/prompts'
import { terminalDateTime, useTerminal } from '../../lib/terminal'
import { useRun } from '../../lib/useRun'
import { ProposalCard } from './ProposalCard'
import { TaskCard } from './TaskCard'

const TABS = [
  ['pitanja', t('Pitanja')],
  ['papiri', t('Čitanje papira')],
  ['predlozi', t('Predlozi')],
  ['smena', t('Primopredaja smene')],
  ['pregled', t('Dnevni pregled')],
  ['odgovor', t('Odgovor firmi')],
  ['tacnost', t('Tačnost')],
] as const
type Tab = (typeof TABS)[number][0]

/** AI pomoćnik: čita, objašnjava i predlaže; upisuje se samo ono što čovek prihvati. */
export function AssistantPage() {
  const [params, setParams] = useSearchParams()
  const tab = (TABS.find(([k]) => k === params.get('strana'))?.[0] ?? 'pitanja') as Tab
  const state = useAssistantState()
  return (
    <>
      <PageHeader title={t('Pomoćnik')} middle={<TabBar tabs={TABS} value={tab} onChange={(k) => setParams(k === 'pitanja' ? {} : { strana: k })} />} />
      {state.data && !state.data.ready && <div className="card"><p className="muted">{state.data.reason} {t('Pomoćnik dotle radi po pravilima: prepoznaje česta pitanja, čita tekst i sastavlja preglede, a slike i PDF ne čita.')}</p></div>}
      {tab === 'pitanja' ? <Questions /> : tab === 'papiri' ? <Reading /> : tab === 'predlozi' ? <Proposals /> : tab === 'smena' ? <Shift /> : tab === 'pregled' ? <Daily /> : tab === 'odgovor' ? <Reply /> : <Accuracy />}
    </>
  )
}

const create = (kind: AiKind, more: Partial<{ text: string; parentId: number; subjectId: number; companyId: number; fromUtc: string; toUtc: string }>) => api<AiTask>('POST', '/assistant/tasks', { kind, ...more })
const EXAMPLES = [t('Šta sada traži pažnju?'), t('Koliko je utovareno juče po kupcu?'), t('Ko čeka u redu?'), t('Kome ističu dozvole?')]

function Questions() {
  const run = useRun()
  const [text, setText] = useState('')
  const [thread, setThread] = useState<number[]>([])
  const history = useQuery({ queryKey: ['assistant', 'tasks', 'Question'], queryFn: () => api<AiTask[]>('GET', '/assistant/tasks?kind=Question&take=50') })
  const send = async (question: string) => {
    const task = await run(() => create('Question', { text: question, parentId: thread.at(-1) }))
    if (!task) return
    setText('')
    setThread([...thread, task.id])
  }
  const reopen = (id: number) => {
    const chain: number[] = []
    for (let next: number | null | undefined = id; next; next = history.data?.find((x) => x.id === next)?.parentId) chain.unshift(next)
    setThread(chain)
  }
  return (
    <div className="overview">
      <div className="talk">
        {thread.map((id) => <TaskCard key={id} id={id} />)}
        <form className="card" onSubmit={(e) => { e.preventDefault(); if (text.trim()) void send(text) }}>
          <Textarea label={thread.length ? t('Nastavite razgovor') : t('Pitajte svojim rečima')} description={t('Odgovor uvek nosi podatke iz kojih je nastao.')} autosize minRows={2} value={text} onChange={(e) => setText(e.currentTarget.value)} onKeyDown={(e) => { if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) { e.preventDefault(); if (text.trim()) void send(text) } }} />
          <div className="row pad">
            <Button type="submit" variant="filled" disabled={!text.trim()}>{t('Pitaj')}</Button>
            {thread.length > 0 && <Button onClick={() => setThread([])}>{t('Novo pitanje')}</Button>}
            {thread.length === 0 && EXAMPLES.map((q) => <Button key={q} size="compact-sm" onClick={() => void send(q)}>{q}</Button>)}
          </div>
        </form>
      </div>
      <div className="side">
        <section className="card"><h2>{t('Šta sada traži pažnju')}</h2><AttentionList limit={8} /></section>
        {!!history.data?.length && (
          <section className="card">
            <h2>{t('Ranija pitanja')}</h2>
            <ul className="attention">{history.data.slice(0, 15).map((x) => <li key={x.id}><div><button type="button" className="link" onClick={() => reopen(x.id)}>{x.text}</button><span className="sub">{dt(x.createdUtc)}</span></div></li>)}</ul>
          </section>
        )}
      </div>
    </div>
  )
}

function Reading() {
  const run = useRun()
  const state = useAssistantState()
  const [kind, setKind] = useState<AiKind>('Order')
  const [text, setText] = useState('')
  const [id, setId] = useState<number | null>(null)
  const start = async (job: () => Promise<AiTask>) => {
    const task = await run(job)
    if (task) { setId(task.id); setText('') }
  }
  return (
    <>
      <div className="card">
        <p className="muted">{t('Dodajte PDF ili sliku, ili nalepite tekst iz mejla. Pomoćnik popunjava formu, a vi je proveravate; ništa se ne upisuje dok ne prihvatite.')}</p>
        <div className="row pad">
          <NativeSelect label={t('Šta se čita')} value={kind} onChange={(e) => setKind(e.currentTarget.value as AiKind)} data={READING.map(([value, label]) => ({ value, label }))} />
          <FileButton onChange={(file) => file && void start(() => upload<AiTask>('/assistant/files?' + new URLSearchParams({ kind, fileName: file.name }), file))} accept="application/pdf,image/png,image/jpeg">
            {(props) => <Button {...props} disabled={!state.data?.ready} title={state.data?.ready ? undefined : t('Za PDF i slike je potreban AI model.')}>{t('Dodaj fajl (PDF, PNG, JPEG)')}</Button>}
          </FileButton>
        </div>
        <Textarea label={t('Tekst')} autosize minRows={4} value={text} onChange={(e) => setText(e.currentTarget.value)} />
        <div className="row pad"><Button variant="filled" disabled={!text.trim()} onClick={() => void start(() => create(kind, { text }))}>{t('Pročitaj tekst')}</Button></div>
      </div>
      {id !== null && <TaskCard key={id} id={id} />}
    </>
  )
}

function Proposals() {
  const [status, setStatus] = useState<AiProposal['status']>('Open')
  const list = useQuery({ queryKey: ['assistant', 'proposals', status], queryFn: () => api<AiProposal[]>('GET', `/assistant/proposals?status=${status}`), refetchInterval: 15000 })
  return (
    <div className="card">
      <TabBar<AiProposal['status']> tabs={[['Open', t('Čekaju odluku')], ['Accepted', t('Prihvaćeni')], ['Rejected', t('Odbijeni')], ['Expired', t('Istekli')]]} value={status} onChange={setStatus} />
      {!list.data ? <PageState queries={[list]} /> : list.data.length === 0 ? <div className="empty">{t('Nema predloga.')}</div> : list.data.map((p) => <ProposalCard key={p.id} proposal={p} />)}
    </div>
  )
}

/** Predlog teksta koji onaj ko predaje smenu dopunjava i potpisuje. */
function ShiftDraft({ id, onDone }: { id: number; onDone: () => void }) {
  const run = useRun()
  const task = useTask(id)
  const [edited, setEdited] = useState<string | null>(null)
  const text = edited ?? task.data?.answer ?? ''
  return (
    <>
      <TaskCard id={id} title={t('Predlog pomoćnika')} />
      {task.data?.status === 'Done' && (
        <div className="card">
          <Textarea label={t('Tekst koji predajete')} autosize minRows={6} value={text} onChange={(e) => setEdited(e.currentTarget.value)} />
          <div className="row pad">
            <ActionButton primary onClick={async () => { if (await run(() => api('POST', '/handovers', { fromUtc: task.data?.fromUtc, toUtc: task.data?.toUtc, text }), t('Smena je predata.'))) onDone() }}>{t('Predaj smenu')}</ActionButton>
          </div>
        </div>
      )}
    </>
  )
}

function Shift() {
  const run = useRun()
  const terminal = useTerminal()
  const zone = terminal.data?.timeZone
  const [hours, setHours] = useState('8')
  const [note, setNote] = useState('')
  const [id, setId] = useState<number | null>(null)
  const list = useQuery({ queryKey: ['handovers'], queryFn: () => api<ShiftHandover[]>('GET', '/handovers') })
  const prepare = async () => {
    const to = new Date()
    const task = await run(() => create('Shift', { text: note, fromUtc: new Date(to.getTime() - Number(hours) * 3600000).toISOString(), toUtc: to.toISOString() }))
    if (task) setId(task.id)
  }
  const take = (h: ShiftHandover) =>
    run(async () => {
      const reason = await ask(t('Napomena pri preuzimanju (nije obavezna):'), '')
      if (reason === null) throw new Cancelled()
      return api('POST', `/handovers/${h.id}/take`, { reason })
    }, t('Smena je preuzeta.'))
  return (
    <>
      <div className="card">
        <div className="row">
          <NativeSelect label={t('Koliko sati unazad')} value={hours} onChange={(e) => setHours(e.currentTarget.value)} data={['6', '8', '12', '24']} />
          <TextInput style={{ flex: 1 }} label={t('Šta još sledeća smena treba da zna')} value={note} onChange={(e) => setNote(e.currentTarget.value)} />
        </div>
        <div className="row pad"><ActionButton primary onClick={prepare}>{t('Pripremi primopredaju')}</ActionButton></div>
      </div>
      {id !== null && <ShiftDraft key={id} id={id} onDone={() => { setId(null); setNote('') }} />}
      <div className="card">
        <h2>{t('Ranije primopredaje')}</h2>
        {!list.data ? <PageState queries={[list]} /> : (
          <DataTable<ShiftHandover>
            rows={list.data}
            rowKey={(h) => h.id}
            columns={[
              { title: t('Smena'), render: (h) => <>{terminalDateTime(h.fromUtc, zone)}<span className="sub">{t('do {time}', { time: terminalDateTime(h.toUtc, zone) })}</span></> },
              { title: t('Tekst'), render: (h) => <span className="answer">{h.text}</span> },
              { title: t('Predao'), render: (h) => <>{h.givenBy}<span className="sub">{dt(h.givenUtc)}</span></> },
              { title: t('Preuzeo'), render: (h) => (h.takenUtc ? <>{h.takenBy}<span className="sub">{dt(h.takenUtc)} {h.takenNote}</span></> : <ActionButton small onClick={() => take(h)}>{t('Preuzmi smenu')}</ActionButton>) },
            ]}
          />
        )}
      </div>
    </>
  )
}

function Daily() {
  const terminal = useTerminal()
  const list = useQuery({ queryKey: ['assistant', 'tasks', 'Daily'], queryFn: () => api<AiTask[]>('GET', '/assistant/tasks?kind=Daily&take=30') })
  const [chosen, setChosen] = useState<number | null>(null)
  if (!list.data) return <div className="card"><PageState queries={[list]} /></div>
  const id = chosen ?? list.data[0]?.id
  const title = (x?: AiTask) => t('Pregled za {day}', { day: x?.fromUtc ? terminalDateTime(x.fromUtc, terminal.data?.timeZone).split(',')[0].replace(/ \d\d:\d\d$/, '') : '' })
  return (
    <>
      <div className="card">
        <p className="muted">{t('Servis svakog jutra sam sastavlja pregled prethodnog dana. Da stiže i mejlom, dodajte pravilo „Dnevni pregled terminala“ na ekranu Obaveštenja i štampa.')}</p>
        {list.data.length > 1 && <NativeSelect label={t('Dan')} value={String(id)} onChange={(e) => setChosen(Number(e.currentTarget.value))} data={list.data.map((x) => ({ value: String(x.id), label: title(x) }))} />}
      </div>
      {id ? <TaskCard key={id} id={id} title={title(list.data.find((x) => x.id === id))} /> : <div className="card empty">{t('Još nema nijednog pregleda.')}</div>}
    </>
  )
}

function Reply() {
  const L = useLookups()
  const run = useRun()
  const state = useAssistantState()
  const [companyId, setCompany] = useState('')
  const [text, setText] = useState('')
  const [id, setId] = useState<number | null>(null)
  return (
    <>
      <div className="card">
        <p className="muted">{t('Nalepite poruku firme. Pomoćnik piše odgovor samo iz podataka te firme; poruku šaljete sami.')}</p>
        <NativeSelect label={t('Firma')} value={companyId} onChange={(e) => setCompany(e.currentTarget.value)} data={[{ value: '', label: '–' }, ...L.companies.map((c) => ({ value: String(c.id), label: c.name ?? '' }))]} />
        <Textarea label={t('Poruka firme i vaše napomene')} autosize minRows={4} value={text} onChange={(e) => setText(e.currentTarget.value)} />
        <div className="row pad"><Button variant="filled" disabled={!companyId || !text.trim() || !state.data?.ready} onClick={async () => { const task = await run(() => create('Reply', { text, companyId: Number(companyId) })); if (task) setId(task.id) }}>{t('Napiši odgovor')}</Button>{state.data && !state.data.ready && <span className="muted">{t('Za pisanje odgovora je potreban AI model.')}</span>}</div>
      </div>
      {id !== null && <TaskCard key={id} id={id} title={t('Predlog odgovora')} copy />}
    </>
  )
}

function Accuracy() {
  const state = useAssistantState()
  const list = useQuery({ queryKey: ['assistant', 'accuracy'], queryFn: () => api<AiAccuracy[]>('GET', '/assistant/accuracy?days=90') })
  if (!list.data || !state.data) return <div className="card"><PageState queries={[list, state]} /></div>
  const all = (a: AiAccuracy) => a.accepted + a.edited + a.rejected
  return (
    <div className="card">
      <h2>{t('Koliko predlozi pogađaju, poslednjih 90 dana')}</h2>
      <DataTable<AiAccuracy>
        rows={list.data}
        rowKey={(a) => `${a.kind}-${a.byRules}`}
        columns={[
          { title: t('Predlog'), render: (a) => <>{PROPOSAL[a.kind]} <Pill tone={a.byRules ? '' : 'info'}>{a.byRules ? t('po pravilima') : t('AI')}</Pill></> },
          { title: t('Prihvaćeno bez izmene'), num: true, render: (a) => a.accepted },
          { title: t('Ispravljeno pa prihvaćeno'), num: true, render: (a) => a.edited },
          { title: t('Odbijeno'), num: true, render: (a) => a.rejected },
          { title: t('Tačno iz prve'), num: true, render: (a) => `${fmt((a.accepted / Math.max(1, all(a))) * 100)} %` },
        ]}
      />
      {state.data.model && <p className="muted">{t('Model: {model}. Danas potrošeno {used} od {limit} tokena.', { model: state.data.model, used: fmt(state.data.tokensToday), limit: fmt(state.data.dailyLimit) })}</p>}
    </div>
  )
}
