import { useQuery } from '@tanstack/react-query'
import { Button } from '@mantine/core'
import { useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { LogEntry } from '../../api/types'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { PageHeader } from '../../layout/PageHeader'
import { dt } from '../../lib/format'

const CATEGORIES: [key: string, label: string][] = [
  ['', 'Sve'],
  ['Operator', 'Operater'],
  ['Workflow', 'Tok rada'],
  ['Queue', 'Red čekanja'],
  ['Stock', 'Zalihe'],
  ['Erp', 'ERP'],
  ['Device', 'Uređaji'],
  ['Override', 'Premošćenja'],
  ['System', 'Sistem'],
]

/** Dnevnik događaja: poslednjih 300 zapisa, po kategoriji. */
export function LogPage() {
  const [params, setParams] = useSearchParams()
  const requested = params.get('kategorija') ?? ''
  const category = CATEGORIES.some(([key]) => key === requested) ? requested : ''
  const log = useQuery({ queryKey: ['log', category], queryFn: () => api<LogEntry[]>('GET', '/log?take=300' + (category ? '&category=' + category : '')) })
  return (
    <>
      <PageHeader title="Dnevnik događaja" />
      <div className="tabs" role="tablist">
        {CATEGORIES.map(([key, label]) => (
          <Button key={key} role="tab" aria-selected={key === category} variant={key === category ? 'filled' : 'default'} color={key === category ? '#16202a' : undefined} onClick={() => setParams(key ? { kategorija: key } : {})}>
            {label}
          </Button>
        ))}
      </div>
      {log.data ? (
        <div className="card">
          <DataTable<LogEntry>
            rows={log.data}
            rowKey={(l) => l.id}
            columns={[
              { title: 'Vreme', render: (l) => dt(l.atUtc) },
              { title: 'Kategorija', render: (l) => CATEGORIES.find(([key]) => key === l.category)?.[1] || l.category },
              { title: 'Događaj', render: (l) => l.message },
              { title: 'Operater', render: (l) => l.operator || '–' },
            ]}
          />
        </div>
      ) : (
        <PageState queries={[log]} />
      )}
    </>
  )
}
