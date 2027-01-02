import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { usePlanTime } from './dates'
import { MANAGE, type DayPlan, type PlanTask, type PlanTaskKind } from './types'

/** Šta prihvatanje zaista radi, da niko ne pomisli da se time pokreće oprema. */
const KIND: Record<PlanTaskKind, [label: string, effect: string]> = {
  Transfer: [t('Prepumpavanje'), t('Pravi se nalog za transfer. Pumpu pokreće rukovalac.')],
  Appointment: [t('Termin'), t('Termin se pomera. Prevoznika obaveštavate vi.')],
  BatchOrder: [t('Redosled serija'), t('Serija ide jedno mesto ranije u redu cevovoda.')],
  People: [t('Ljudi'), t('Savet: prihvatanje samo beleži odluku.')],
  Purchase: [t('Nabavka'), t('Savet: prihvatanje samo beleži odluku.')],
  Advice: [t('Savet'), t('Savet: prihvatanje samo beleži odluku.')],
}

export function DayPlanTab() {
  const { can } = useAuth()
  const run = useRun()
  const time = usePlanTime()
  const plan = useQuery({ queryKey: ['planning', 'day'], queryFn: () => api<DayPlan>('GET', '/planning/day'), refetchInterval: 60000 })
  if (!plan.data) return <PageState queries={[plan]} />
  const { version, tasks } = plan.data
  const decide = (task: PlanTask, how: 'accept' | 'reject') => run(async () => {
    if (how === 'accept' && !(await confirmAction(t('{text} {effect}', { text: task.text, effect: KIND[task.kind][1] })))) throw new Cancelled()
    return api('POST', `/planning/day/${how}`, { version, key: task.key, note: null })
  }, how === 'accept' ? t('Stavka je prihvaćena.') : t('Stavka je odbijena.'))
  if (tasks.length === 0) return <div className="card empty">{t('Za danas nema predloga: plan nema sudara koji traže radnju.')}</div>
  return (
    <div className="card">
      <p className="muted">{t('Predlog je napravljen po pravilima. Svaku stavku prihvata čovek, kroz iste provere i ista prava kao ručni unos.')}</p>
      <DataTable
        rows={tasks}
        rowKey={({ task }) => task.key}
        rowClass={({ task }) => (task.status === 'Rejected' ? 'dim' : undefined)}
        columns={[
          { title: t('Do kada'), render: ({ task }) => time(task.dueUtc) },
          { title: t('Predlog'), render: ({ task }) => <><Pill>{KIND[task.kind][0]}</Pill> {task.text}<span className="sub">{KIND[task.kind][1]}</span></> },
          { title: t('Razlog'), render: ({ task }) => task.reason },
          { title: t('Ušteda'), render: ({ task }) => task.saving },
          { title: t('Odluka'), render: ({ task, permission }) => task.status !== 'Open' ? <><Pill tone={task.status === 'Accepted' ? 'ok' : ''}>{task.status === 'Accepted' ? t('prihvaćeno') : t('odbijeno')}</Pill>{task.result && <span className="sub">{task.result}</span>}<span className="sub">{task.decidedBy}, {time(task.decidedUtc)}</span></> : (
            <div className="row">
              {can(MANAGE) && (!permission || can(permission)) && <ActionButton small primary onClick={() => decide(task, 'accept')}>{t('Prihvati')}</ActionButton>}
              {can(MANAGE) && <ActionButton small onClick={() => decide(task, 'reject')}>{t('Odbij')}</ActionButton>}
              <Link to={task.route}>{t('Otvori')}</Link>
              {can(MANAGE) && permission && !can(permission) && <span className="sub">{t('Za ovu radnju nemate pravo.')}</span>}
            </div>
          ) },
        ]}
      />
    </div>
  )
}
