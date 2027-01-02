import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Link, useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { AiTask } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { ASSISTANT } from '../../lib/assistant'
import { dt, type Tone } from '../../lib/format'
import { useRun } from '../../lib/useRun'
import { TaskCard } from '../../pages/assistant/TaskCard'
import { switchTraining, trainingId } from './session'
import type { TrainingCurrent, TrainingOverview, TrainingRun } from './types'

const STATUS: Record<TrainingRun['status'], [string, Tone]> = { Passed: [t('položeno'), 'ok'], Failed: [t('nije položeno'), 'bad'], Abandoned: [t('prekinuto'), ''], Running: [t('u toku'), 'info'] }

/** Vežbe na probnom terminalu i zapis ko je šta položio. */
export function TrainingPage() {
  const run = useRun()
  const [params] = useSearchParams()
  const q = useQuery({ queryKey: ['training'], queryFn: () => api<TrainingOverview>('GET', '/training') })
  if (!q.data) return <><PageHeader title={t('Obuka')} /><PageState queries={[q]} /></>
  const { refusal, exercises, runningId, runs } = q.data
  const last = runs.find((r) => r.id === Number(params.get('zapis')))
  const active = trainingId()
  const start = async (exercise: string) => {
    const r = await run(() => api<TrainingCurrent>('POST', '/training', { exercise }))
    if (r) switchTraining(r.runId, '/nalozi')
  }
  return (
    <>
      <PageHeader title={t('Obuka')} />
      {refusal && <p className="notice-line">{refusal}</p>}
      {runningId && !active && <div className="card row spread"><strong>{t('Imate vežbu u toku.')}</strong><ActionButton primary onClick={() => switchTraining(runningId, '/nalozi')}>{t('Nastavi vežbu')}</ActionButton></div>}
      {last && <Outcome run={last} />}
      <div className="grid g2">
        {exercises.map((e) => (
          <section key={e.key} className="card" aria-label={e.title}>
            <div className="row spread"><h2>{e.title}</h2>{e.passed ? <Pill tone="ok">{t('položeno')}</Pill> : e.bestScore !== null && <Pill tone="warn">{t('nije položeno')}</Pill>}</div>
            <p>{e.about}</p>
            <p className="muted">{t('Oko {minutes} min, koraka: {steps}.', { minutes: e.minutes, steps: e.steps })} {e.bestScore !== null && t('Najbolja ocena: {score}.', { score: e.bestScore })}</p>
            {!refusal && !runningId && <ActionButton primary={!e.passed} onClick={() => start(e.key)} label={t('Počni vežbu: {title}', { title: e.title })}>{e.passed ? t('Ponovi') : t('Počni')}</ActionButton>}
          </section>
        ))}
      </div>
      <p className="muted">{t('Vežba radi na probnom terminalu sa izmišljenim podacima. Pravi podaci i oprema se ne menjaju.')}</p>
      <div className="card">
        <h2>{t('Ko je šta vežbao')}</h2>
        {runs.length === 0 ? <p className="empty">{t('Još nema nijedne vežbe.')}</p> : (
          <DataTable<TrainingRun>
            rows={runs}
            rowKey={(r) => r.id}
            columns={[
              { title: t('Kada'), render: (r) => dt(r.startedUtc) },
              { title: t('Ko'), render: (r) => r.person },
              { title: t('Vežba'), render: (r) => <Link to={`/obuka?zapis=${r.id}`}>{r.title}</Link> },
              { title: t('Ishod'), render: (r) => <Pill tone={STATUS[r.status][1]}>{STATUS[r.status][0]}</Pill> },
              { title: t('Ocena'), num: true, render: (r) => (r.status === 'Running' ? '' : r.score) },
              { title: t('Koraci'), num: true, render: (r) => `${r.stepsDone}/${r.steps}` },
            ]}
          />
        )}
      </div>
    </>
  )
}

/** Ishod jedne vežbe i šta da se ponovi. Savet je po pravilima; pomoćnik na istim podacima objašnjava opširnije. */
function Outcome({ run: r }: { run: TrainingRun }) {
  const run = useRun()
  const { can } = useAuth()
  const [task, setTask] = useState<number | null>(null)
  const askMore = async () => {
    const x = await run(() => api<AiTask>('POST', '/assistant/tasks', { kind: 'Question', text: t('Šta da ponovim posle vežbe? Zapis o vežbi {id}.', { id: r.id }) }))
    if (x) setTask(x.id)
  }
  return (
    <>
      <div className="card" aria-live="polite">
        <div className="row"><h2>{r.title}</h2><Pill tone={STATUS[r.status][1]}>{STATUS[r.status][0]}</Pill><strong>{t('Ocena {score}', { score: r.score })}</strong></div>
        <ul className="findings">{r.advice.map((a) => <li key={a.text}>{a.text} {a.guide && <Link to={`/uputstva?strana=${a.guide}`}>{t('Otvori uputstvo')}</Link>}</li>)}</ul>
        {can(ASSISTANT) && r.status !== 'Running' && <div className="row pad"><ActionButton small onClick={askMore}>{t('Pitaj pomoćnika šta da ponovim')}</ActionButton></div>}
      </div>
      {task !== null && <TaskCard id={task} title={t('Šta da ponovim')} />}
    </>
  )
}
