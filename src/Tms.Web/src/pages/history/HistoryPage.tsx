import { useQuery } from '@tanstack/react-query'
import { NativeSelect } from '@mantine/core'
import { useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { AuditEntry, SignInEvent, TankSnapshot } from '../../api/types'
import { useAuth } from '../../auth/context'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { fmt, type Tone } from '../../lib/format'
import { useLookups } from '../../lib/lookups'
import { terminalDateTime, useTerminal } from '../../lib/terminal'

const ACTION: Record<AuditEntry['action'], [string, Tone]> = { Created: [t('Dodato'), 'ok'], Updated: [t('Izmenjeno'), 'info'], Deleted: [t('Obrisano'), 'bad'] }
const SIGN_IN: Record<SignInEvent['kind'], [string, Tone]> = { SignedIn: [t('Prijava'), 'ok'], SignedOut: [t('Odjava'), ''], Failed: [t('Neuspela prijava'), 'warn'], LockedOut: [t('Nalog zaključan'), 'bad'] }
const SOURCE: Record<TankSnapshot['source'], string> = { Periodic: t('Redovno'), Operation: t('Uz radnju'), Manual: t('Ručno') }

/** Ko je šta izmenio, ko se prijavljivao i kako se menjalo stanje rezervoara. */
export function HistoryPage() {
  const { can } = useAuth()
  const [params, setParams] = useSearchParams()
  const zone = useTerminal().data?.timeZone
  const tabs: [string, string][] = [['izmene', t('Izmene podataka')], ['merenja', t('Merenja rezervoara')], ...(can('users.manage') ? [['prijave', t('Prijave')] as [string, string]] : [])]
  const requested = params.get('strana')
  const tab = tabs.some(([k]) => k === requested) ? requested! : 'izmene'
  return (
    <>
      <PageHeader title={t('Istorija izmena')} middle={<TabBar tabs={tabs} value={tab} onChange={(k) => setParams({ strana: k })} />} />
      {tab === 'izmene' ? <Changes zone={zone} /> : tab === 'merenja' ? <Measurements zone={zone} /> : <SignIns zone={zone} />}
    </>
  )
}

type Zone = { zone?: string | null }

function Changes({ zone }: Zone) {
  const audit = useQuery({ queryKey: ['audit'], queryFn: () => api<AuditEntry[]>('GET', '/audit?take=300') })
  if (!audit.data) return <PageState queries={[audit]} />
  return (
    <div className="card">
      <DataTable<AuditEntry>
        rows={audit.data}
        rowKey={(a) => a.id!}
        columns={[
          { title: t('Vreme'), render: (a) => terminalDateTime(a.atUtc, zone) },
          { title: t('Ko'), render: (a) => a.operator || '–' },
          { title: t('Radnja'), render: (a) => <Pill tone={ACTION[a.action!][1]}>{ACTION[a.action!][0]}</Pill> },
          { title: t('Zapis'), render: (a) => <>{a.label || '#' + a.entityId}<span className="sub">{a.entityType}</span></> },
          { title: t('Izmene'), render: (a) => a.changes?.map((c, i) => <div key={i}>{c.field}: <span className="muted">{c.old || '–'}</span> → {c.new || '–'}</div>) },
        ]}
      />
    </div>
  )
}

function SignIns({ zone }: Zone) {
  const list = useQuery({ queryKey: ['sign-ins'], queryFn: () => api<SignInEvent[]>('GET', '/sign-ins?take=300') })
  if (!list.data) return <PageState queries={[list]} />
  return (
    <div className="card">
      <DataTable<SignInEvent>
        rows={list.data}
        rowKey={(s) => s.id!}
        columns={[
          { title: t('Vreme'), render: (s) => terminalDateTime(s.atUtc, zone) },
          { title: t('Korisnik'), render: (s) => s.username },
          { title: t('Događaj'), render: (s) => <Pill tone={SIGN_IN[s.kind!][1]}>{SIGN_IN[s.kind!][0]}</Pill> },
          { title: t('Razlog'), render: (s) => s.reason ?? '' },
          { title: t('Adresa'), render: (s) => s.clientAddress ?? '–' },
        ]}
      />
    </div>
  )
}

function Measurements({ zone }: Zone) {
  const L = useLookups()
  const [params, setParams] = useSearchParams()
  const tankId = Number(params.get('rezervoar')) || L.tanks[0]?.id
  const list = useQuery({ queryKey: ['snapshots', tankId], queryFn: () => api<TankSnapshot[]>('GET', `/tanks/${tankId}/snapshots?take=500`), enabled: !!tankId })
  return (
    <div className="card">
      <NativeSelect mb={12} maw={320} label={t('Rezervoar')} value={String(tankId ?? '')} onChange={(e) => setParams({ strana: 'merenja', rezervoar: e.currentTarget.value })} data={L.tanks.map((x) => ({ value: String(x.id), label: x.name ?? '' }))} />
      {list.data ? (
        <DataTable<TankSnapshot>
          rows={list.data}
          rowKey={(s) => s.id!}
          columns={[
            { title: t('Vreme'), render: (s) => terminalDateTime(s.atUtc, zone) },
            { title: t('Povod'), render: (s) => <>{SOURCE[s.source!]}<span className="sub">{s.note}</span></> },
            { title: t('Nivo mm'), num: true, render: (s) => fmt(s.levelMm, 1) },
            { title: t('Temperatura °C'), num: true, render: (s) => fmt(s.temperatureC, 1) },
            { title: t('Gustina 15 °C'), num: true, render: (s) => fmt(s.density15, 1) },
            { title: t('Izmereno L'), num: true, render: (s) => fmt(s.volumeL) },
            { title: t('Knjiženo L'), num: true, render: (s) => fmt((s.bookedL ?? 0) - (s.unassignedL ?? 0)) },
            { title: t('Razlika L'), num: true, render: (s) => fmt((s.volumeL ?? 0) - (s.bookedL ?? 0) + (s.unassignedL ?? 0)) },
          ]}
        />
      ) : (
        <PageState queries={[list]} />
      )}
    </div>
  )
}
