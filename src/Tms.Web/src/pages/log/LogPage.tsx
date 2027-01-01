import { useQuery } from '@tanstack/react-query'
import { useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { LogEntry } from '../../api/types'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { dt } from '../../lib/format'

const CATEGORIES: [key: string, label: string][] = [
  ['', t('Sve')],
  ['Operator', t('Operater')],
  ['Workflow', t('Tok rada')],
  ['Queue', t('Red čekanja')],
  ['Stock', t('Zalihe')],
  ['Erp', t('ERP')],
  ['Device', t('Uređaji')],
  ['Override', t('Premošćenja')],
  ['System', t('Sistem')],
]

/** Dnevnik događaja: poslednjih 300 zapisa, po kategoriji. */
export function LogPage() {
  const [params, setParams] = useSearchParams()
  const requested = params.get('kategorija') ?? ''
  const category = CATEGORIES.some(([key]) => key === requested) ? requested : ''
  const log = useQuery({ queryKey: ['log', category], queryFn: () => api<LogEntry[]>('GET', '/log?take=300' + (category ? '&category=' + category : '')) })
  return (
    <>
      <PageHeader title={t('Dnevnik događaja')} />
      <TabBar tabs={CATEGORIES} value={category ?? ''} onChange={(key) => setParams(key ? { kategorija: key } : {})} />
      {log.data ? (
        <div className="card">
          <DataTable<LogEntry>
            rows={log.data}
            rowKey={(l) => l.id}
            columns={[
              { title: t('Vreme'), render: (l) => dt(l.atUtc) },
              { title: t('Kategorija'), render: (l) => CATEGORIES.find(([key]) => key === l.category)?.[1] || l.category },
              { title: t('Događaj'), render: (l) => l.message },
              { title: t('Operater'), render: (l) => l.operator || '–' },
            ]}
          />
        </div>
      ) : (
        <PageState queries={[log]} />
      )}
    </>
  )
}
