import { useQuery } from '@tanstack/react-query'
import { Loader } from '@mantine/core'
import { Link } from 'react-router'
import { api } from '../../api/client'
import type { AiProposal, AiTable } from '../../api/types'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { useTask } from '../../lib/assistant'
import { notifyOk } from '../../lib/notify'
import { ProposalCard } from './ProposalCard'

function Source({ table }: { table: AiTable }) {
  return (
    <details className="source">
      <summary>{t('{title} ({n})', { title: table.title, n: table.rows.length })}</summary>
      <DataTable rows={table.rows} rowKey={(_, i) => i} columns={table.head.map((title, i) => ({ title, render: (row: string[]) => row[i] }))} />
      {table.note && <p className="muted">{table.note}</p>}
      {table.route && <Link to={table.route}>{t('Otvori ekran')}</Link>}
    </details>
  )
}

/** Jedan zadatak pomoćnika: odgovor, upozorenja, podaci iz kojih je nastao i predlozi koji čekaju odluku. */
export function TaskCard({ id, title, copy }: { id: number; title?: string; copy?: boolean }) {
  const task = useTask(id)
  const done = task.data?.status === 'Done'
  const proposals = useQuery({ queryKey: ['assistant', 'proposals', id], queryFn: () => api<AiProposal[]>('GET', `/assistant/proposals?taskId=${id}`), enabled: done })
  if (!task.data) return <div className="card"><PageState queries={[task]} /></div>
  const x = task.data
  return (
    <div className="card" aria-live="polite">
      <div className="row">
        <h2>{title ?? (x.text || x.fileName)}</h2>
        {done && <Pill tone={x.byRules ? '' : 'info'}>{x.byRules ? t('po pravilima') : t('AI')}</Pill>}
      </div>
      {x.status === 'Failed' ? (
        <p className="notice-line">{x.error}</p>
      ) : !done ? (
        <p className="row"><Loader size="xs" /> {t('Pomoćnik radi. Možete slobodno preći na drugi ekran.')}</p>
      ) : (
        <>
          <p className="answer">{x.answer}</p>
          {copy && x.answer && <ActionButton small onClick={() => navigator.clipboard.writeText(x.answer ?? '').then(() => notifyOk(t('Tekst je kopiran.')))}>{t('Kopiraj')}</ActionButton>}
          {x.warnings.map((w) => <p key={w} className="notice-line">{w}</p>)}
          {x.sources.length > 0 && (
            <>
              <h3>{t('Podaci iz kojih je odgovor nastao')}</h3>
              {x.sources.map((s, i) => <Source key={i} table={s} />)}
            </>
          )}
          {(proposals.data ?? []).toReversed().map((p) => <ProposalCard key={p.id} proposal={p} />)}
        </>
      )}
    </div>
  )
}
