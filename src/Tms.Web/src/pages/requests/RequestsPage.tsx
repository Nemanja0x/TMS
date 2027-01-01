import { useQuery } from '@tanstack/react-query'
import { api } from '../../api/client'
import type { LoadRequest } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { fmt } from '../../lib/format'
import { REQUEST_STATUS } from '../../lib/loadRequests'
import { nm, useLookups } from '../../lib/lookups'
import { ask, Cancelled } from '../../lib/prompts'
import { terminalDateTime, useTerminal } from '../../lib/terminal'
import { useRun } from '../../lib/useRun'

/** Zahtevi koje kupci šalju preko portala; prihvaćen zahtev postaje porudžbina. */
export function RequestsPage() {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const zone = useTerminal().data?.timeZone
  const list = useQuery({ queryKey: ['load-requests'], queryFn: () => api<LoadRequest[]>('GET', '/load-requests'), refetchInterval: 30000 })
  const reject = (r: LoadRequest) =>
    run(async () => {
      const reason = await ask(t('Zašto se zahtev {number} odbija? Kupac vidi ovaj razlog.', { number: r.number }))
      if (reason === null) throw new Cancelled()
      return api('POST', `/load-requests/${r.id}/reject`, { reason })
    }, t('Zahtev je odbijen.'))
  return (
    <>
      <PageHeader title={t('Zahtevi za utovar')} />
      {list.data ? (
        <div className="card">
          <DataTable<LoadRequest>
            rows={[...list.data].sort((a, b) => Number(b.status === 'Submitted') - Number(a.status === 'Submitted') || b.id - a.id)}
            rowKey={(r) => r.id}
            rowClass={(r) => (r.status === 'Submitted' ? undefined : 'dim')}
            columns={[
              { title: t('Broj'), render: (r) => <>{r.number}<span className="sub">{terminalDateTime(r.createdUtc, zone)}</span></> },
              { title: t('Kupac'), render: (r) => <>{nm(L.companies, r.companyId)}<span className="sub">{r.createdBy}</span></> },
              { title: t('Proizvod'), render: (r) => <>{nm(L.products, r.productId)}{r.fromOwnStock && <span className="sub">{t('iz svoje zalihe')}</span>}</> },
              { title: t('Količina L15'), num: true, render: (r) => fmt(r.quantity) },
              { title: t('Željeni dan'), render: (r) => r.wantedDay },
              { title: t('Isporuka'), render: (r) => <>{r.deliveryAddress ?? '–'}<span className="sub">{r.note}</span></> },
              { title: t('Broj kupca'), render: (r) => r.reference ?? '–' },
              { title: t('Status'), render: (r) => <><Pill tone={REQUEST_STATUS[r.status][1]}>{REQUEST_STATUS[r.status][0]}</Pill><span className="sub">{r.reason ?? r.decidedBy}</span></> },
              {
                title: '',
                render: (r) =>
                  r.status === 'Submitted' &&
                  can('orders.edit') && (
                    <div className="row">
                      <ActionButton small primary onClick={() => run(() => api('POST', `/load-requests/${r.id}/accept`), t('Zahtev je prihvaćen i napravljena je porudžbina.'))}>{t('Prihvati')}</ActionButton>
                      <ActionButton small danger onClick={() => reject(r)}>{t('Odbij')}</ActionButton>
                    </div>
                  ),
              },
            ]}
          />
        </div>
      ) : <PageState queries={[list]} />}
    </>
  )
}
