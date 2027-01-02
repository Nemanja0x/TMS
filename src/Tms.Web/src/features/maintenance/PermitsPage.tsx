import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { useSearchParams } from 'react-router'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { dt } from '../../lib/format'
import { PERMIT, REQUEST } from './labels'
import { PermitForm } from './PermitForm'
import { PermitModal } from './PermitModal'
import { PermitTypes } from './PermitTypes'
import type { PermitView, WorkPermit } from './types'

const TABS = [['otvorene', t('Otvorene')], ['zavrsene', t('Završene')], ['vrste', t('Vrste dozvola')]] as const
type Tab = (typeof TABS)[number][0]

/** Dozvole za rad: šta je otvoreno, šta je zbog toga zatvoreno i šta traži odluku. */
export function PermitsPage() {
  const { can } = useAuth()
  const [params, setParams] = useSearchParams()
  const tab: Tab = TABS.find(([k]) => k === params.get('strana'))?.[0] ?? 'otvorene'
  const [openId, setOpen] = useState<number | null>(null)
  const [editing, setEditing] = useState<Partial<WorkPermit> | null>(null)
  const permits = useQuery({ queryKey: ['work-permits', tab], queryFn: () => api<PermitView[]>('GET', `/work-permits?open=${tab === 'otvorene'}`), enabled: tab !== 'vrste', refetchInterval: 15000 })
  const opened = permits.data?.find((v) => v.permit.id === openId)
  return (
    <>
      <PageHeader title={t('Dozvole za rad')} middle={<TabBar tabs={TABS} value={tab} onChange={(k) => setParams(k === 'otvorene' ? {} : { strana: k })} />} actions={can(REQUEST) && <ActionButton primary onClick={() => setEditing({})}>{t('Nova dozvola')}</ActionButton>} />
      {tab === 'vrste' ? <PermitTypes /> : (
        <>
          <p className="muted">{t('Program beleži dozvole i ne odobrava nova točenja na zatvorenom mestu. Gas mere i energiju isključuju ljudi na terenu.')}</p>
          {!permits.data ? <PageState queries={[permits]} /> : (
            <div className="card">
              <DataTable<PermitView>
                rows={permits.data}
                rowKey={(v) => v.permit.id}
                columns={[
                  { title: t('Dozvola'), render: (v) => <><button type="button" className="link" onClick={() => setOpen(v.permit.id)}>{v.permit.number}</button><span className="sub">{v.typeName}</span></> },
                  { title: t('Radovi'), render: ({ permit: p }) => <>{p.work}<span className="sub">{p.contractor}</span></> },
                  { title: t('Mesto'), render: (v) => <>{v.permit.location}{v.areaClosed && <span className="sub">{t('zatvoreno: {places}', { places: v.places.join(', ') })}</span>}</> },
                  { title: t('Stanje'), render: (v) => <><Pill tone={PERMIT[v.permit.status][1]}>{PERMIT[v.permit.status][0]}</Pill>{v.expired && <Pill tone="bad">{t('istekla')}</Pill>}{v.conflicts.length > 0 && <Pill tone="warn">{t('sudar radova')}</Pill>}{v.permit.status === 'Active' && v.gasProblem && <span className="sub">{v.gasProblem}</span>}</> },
                  { title: t('Važi'), render: ({ permit: p }) => <>{dt(p.validFromUtc)}<span className="sub">{t('do {time}', { time: dt(p.validToUtc) })}</span></> },
                  { title: t('Zatražio / odobrio'), render: ({ permit: p }) => <>{p.requestedBy ?? '–'}<span className="sub">{p.approvedBy ?? '–'}</span></> },
                  { title: '', render: ({ permit: p }) => <a href={`/api/work-permits/${p.id}/pdf`} target="_blank" rel="noopener">{t('PDF')}</a> },
                ]}
              />
            </div>
          )}
        </>
      )}
      {opened && <PermitModal view={opened} onEdit={() => { setOpen(null); setEditing(opened.permit) }} onClose={() => setOpen(null)} />}
      {editing && <PermitForm permit={editing} onClose={(id) => { setEditing(null); if (id) { setParams({}); setOpen(id) } }} />}
    </>
  )
}
