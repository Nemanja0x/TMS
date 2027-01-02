import { useQuery } from '@tanstack/react-query'
import { TextInput } from '@mantine/core'
import { Link, useSearchParams } from 'react-router'
import { api } from '../../api/client'
import { PageState } from '../../components/PageState'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import type { Guide } from './types'

const ROLES = [
  ['sve', t('Sve')],
  ['operater', t('Operater')],
  ['vozac', t('Vozač')],
  ['administrator', t('Administrator')],
] as const
type Role = (typeof ROLES)[number][0]

/** Kratka uputstva po poslovima, sa pretragom i vezom na ekran na kome se posao radi. */
export function GuidesPage() {
  const [params, setParams] = useSearchParams()
  const q = params.get('trazi') ?? ''
  const open = params.get('strana')
  const role: Role = ROLES.find(([k]) => k === params.get('za'))?.[0] ?? 'sve'
  const set = (next: Record<string, string>) => setParams(Object.fromEntries(Object.entries({ trazi: q, za: role, ...next }).filter(([, v]) => v && v !== 'sve')), { replace: true })
  const all = useQuery({ queryKey: ['guides'], queryFn: () => api<Guide[]>('GET', '/guides'), staleTime: Infinity })
  const found = useQuery({ queryKey: ['guides', q], queryFn: () => api<Guide[]>('GET', `/guides?q=${encodeURIComponent(q)}`), enabled: q.trim() !== '', placeholderData: (before) => before })
  const page = all.data?.find((g) => g.id === open)
  const list = (q.trim() === '' ? all.data : found.data)?.filter((g) => role === 'sve' || g.role === role)
  return (
    <>
      <PageHeader title={t('Uputstva')} middle={<TabBar tabs={ROLES} value={role} onChange={(k) => set({ za: k, strana: '' })} />} />
      {page ? (
        <article className="card">
          <p><Link to="/uputstva">{t('Sva uputstva')}</Link></p>
          <h2>{page.title}</h2>
          <p className="muted">{page.when}</p>
          <ol>{page.steps.map((s) => <li key={s} style={{ margin: '8px 0' }}>{s}</li>)}</ol>
          <p className="notice-line">{page.watch}</p>
          {page.route && <Link to={page.route}>{t('Otvori ekran')}</Link>}
        </article>
      ) : (
        <>
          <div className="card"><TextInput type="search" label={t('Šta hoćete da uradite?')} value={q} onChange={(e) => set({ trazi: e.currentTarget.value })} /></div>
          {!list ? (
            <PageState queries={[all, found]} />
          ) : list.length === 0 ? (
            <p className="empty">{t('Nema uputstva za to. Pokušajte drugim rečima.')}</p>
          ) : (
            <div className="grid g2">
              {list.map((g) => (
                <section key={g.id} className="card">
                  <h3><Link to={`/uputstva?strana=${g.id}`}>{g.title}</Link></h3>
                  <p className="muted">{g.when}</p>
                </section>
              ))}
            </div>
          )}
        </>
      )}
    </>
  )
}
