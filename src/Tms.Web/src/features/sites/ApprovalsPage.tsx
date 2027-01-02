import { useQuery } from '@tanstack/react-query'
import { api } from '../../api/client'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { dt, type Tone } from '../../lib/format'
import { ask, Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { readable } from './fields'
import type { Approval } from './types'

const STATUS: Record<Approval['status'], [string, Tone]> = { Waiting: [t('čeka odluku'), 'warn'], Approved: [t('odobreno'), 'ok'], Refused: [t('odbijeno'), 'bad'], Withdrawn: [t('povučeno'), ''], Expired: [t('isteklo'), ''] }

function Changes({ of }: { of: Approval }) {
  const rows = of.changes.map((c) => readable(of.kind, c))
  return rows.length === 0 ? null : (
    <ul className="findings">{rows.map((c, i) => <li key={i}><strong>{c.field}</strong>: {c.old ?? '–'} → {c.new ?? '–'}</li>)}</ul>
  )
}

/** Izmene koje čekaju drugog čoveka: šta se menja, ko je predložio i dokle važi. */
export function ApprovalsPage() {
  const run = useRun()
  const data = useQuery({ queryKey: ['approvals'], queryFn: () => api<Approval[]>('GET', '/approvals'), refetchInterval: 15000 })
  if (!data.data) return <><PageHeader title={t('Odobrenja')} /><PageState queries={[data]} /></>
  const waiting = data.data.filter((a) => a.status === 'Waiting')
  const approve = (a: Approval) =>
    run(async () => {
      if (!(await confirmAction(t('Odobriti: {title}? Izmena važi odmah.', { title: a.title })))) throw new Cancelled()
      return api('POST', `/approvals/${a.id}/decide`, { approve: true, reason: null })
    }, t('Izmena je odobrena i sprovedena.'))
  const refuse = (a: Approval) =>
    run(async () => {
      const reason = await ask(t('Razlog odbijanja:'))
      if (reason === null) throw new Cancelled()
      return api('POST', `/approvals/${a.id}/decide`, { approve: false, reason })
    }, t('Predlog je odbijen.'))
  return (
    <>
      <PageHeader title={t('Odobrenja')} />
      <div className="card">
        {waiting.length === 0 && <div className="empty">{t('Ništa ne čeka odobrenje.')}</div>}
        {waiting.map((a) => (
          <section key={a.id} aria-label={a.title}>
            <h3>{a.title}</h3>
            <p className="muted">{t('Predložio {name}, {time}. Važi do {until}.', { name: a.proposedBy ?? '–', time: dt(a.createdUtc), until: dt(a.expiresUtc) })}</p>
            <Changes of={a} />
            <div className="row">
              {a.canDecide && <ActionButton small primary onClick={() => approve(a)}>{t('Odobri')}</ActionButton>}
              {a.canDecide && <ActionButton small danger onClick={() => refuse(a)}>{t('Odbij')}</ActionButton>}
              {a.mine && <ActionButton small onClick={() => run(() => api('POST', `/approvals/${a.id}/withdraw`), t('Predlog je povučen.'))}>{t('Povuci')}</ActionButton>}
              {a.mine && <span className="muted">{t('Svoj predlog odobrava neko drugi.')}</span>}
            </div>
          </section>
        ))}
      </div>
      <div className="card">
        <h2>{t('Ranije odluke')}</h2>
        <DataTable<Approval>
          rows={data.data.filter((a) => a.status !== 'Waiting')}
          rowKey={(a) => a.id}
          columns={[
            { title: t('Izmena'), render: (a) => <>{a.title}<Changes of={a} /></> },
            { title: t('Status'), render: (a) => <><Pill tone={STATUS[a.status][1]}>{STATUS[a.status][0]}</Pill>{a.reason && <span className="sub">{a.reason}</span>}</> },
            { title: t('Predložio'), render: (a) => <>{a.proposedBy}<span className="sub">{dt(a.createdUtc)}</span></> },
            { title: t('Odlučio'), render: (a) => <>{a.decidedBy ?? '–'}<span className="sub">{dt(a.decidedUtc)}</span></> },
          ]}
        />
      </div>
    </>
  )
}
