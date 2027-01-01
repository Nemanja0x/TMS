import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Link, useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { CenterInbox, CenterOrder, CenterOverview, CenterSite, CenterStatus, CenterSummary, LateEntry, NodePeer, NodeStatus, NodeSwitch } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { WAY } from '../../lib/bulk'
import { dt, fmt, type Tone } from '../../lib/format'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { terminalDateTime, terminalDay, useTerminal } from '../../lib/terminal'
import { useRun } from '../../lib/useRun'
import { LateEntryForm } from './LateEntryForm'

type Tab = 'server' | 'unos' | 'centar' | 'terminali'
const ROLE: Record<NodeStatus['role'], [string, Tone]> = { Single: [t('jedini server'), 'info'], Active: [t('radi'), 'ok'], Standby: [t('rezervni, čeka'), 'warn'], Starting: [t('preuzima posao'), 'warn'], Stopping: [t('predaje posao'), 'warn'] }
const ORDER: Record<CenterOrder['status'], [string, Tone]> = { Waiting: [t('čeka terminal'), 'warn'], Accepted: [t('prihvaćen'), 'ok'], Refused: [t('odbijen'), 'bad'] }

/** Rad bez prekida: rezervni server, rad po papiru, veza sa centrom i pregled terminala u centru. */
export function ContinuityPage() {
  const run = useRun()
  const { can } = useAuth()
  const terminal = useTerminal()
  const zone = terminal.data?.timeZone
  const [params, setParams] = useSearchParams()
  const tab = (params.get('deo') as Tab | null) ?? 'server'
  const [entering, setEntering] = useState(false)
  const node = useQuery({ queryKey: ['node'], queryFn: () => api<NodeStatus>('GET', '/node'), refetchInterval: 5000 })
  const entries = useQuery({ queryKey: ['late-entries'], queryFn: () => api<LateEntry[]>('GET', '/late-entries'), enabled: tab === 'unos' })
  const center = useQuery({ queryKey: ['center', 'status'], queryFn: () => api<CenterStatus>('GET', '/center/status'), enabled: tab === 'centar', refetchInterval: 10000 })
  const overview = useQuery({ queryKey: ['center', 'overview'], queryFn: () => api<CenterOverview>('GET', '/center/overview'), enabled: tab === 'terminali', refetchInterval: 10000 })
  const today = terminal.data ? terminalDay(zone) : null
  const summary = useQuery({ queryKey: ['center', 'summary', today], queryFn: () => api<CenterSummary[]>('GET', `/center/summary?from=${today?.slice(0, 8)}01&to=${today}`), enabled: tab === 'terminali' && !!today, refetchInterval: 30000 })
  const handover = () =>
    run(async () => {
      if (!(await confirmAction(t('Predati posao rezervnom serveru? Ekrani neće raditi dok ga on ne preuzme, obično manje od minuta.')))) throw new Cancelled()
      return api('POST', '/node/handover')
    }, t('Predaja je počela. Otvorite adresu drugog servera ako se ekran ne javi sam.'))
  const info = node.data?.info
  return (
    <>
      <PageHeader
        title={t('Rad bez prekida')}
        middle={<TabBar<Tab> tabs={[['server', t('Server')], ['unos', t('Rad po papiru')], ['centar', t('Veza sa centrom')], ['terminali', t('Terminali')]]} value={tab} onChange={(value) => setParams({ deo: value })} />}
        actions={
          tab === 'unos' ? (
            <div className="row">
              <ActionButton onClick={() => void window.open('/api/outage-list', '_blank', 'noopener')}>{t('Spisak za rad bez sistema')}</ActionButton>
              {can('transactions.manual') && <ActionButton primary onClick={() => setEntering(true)}>{t('Unesi listić')}</ActionButton>}
            </div>
          ) : tab === 'server' && node.data?.role === 'Active' && can('node.manage') ? (
            <ActionButton onClick={handover}>{t('Predaj posao rezervnom')}</ActionButton>
          ) : undefined
        }
      />
      {tab === 'server' &&
        (!node.data ? (
          <PageState queries={[node]} />
        ) : (
          <div className="card">
            <dl className="facts">
              <div><dt>{t('Ovaj server')}</dt><dd>{node.data.name} <Pill tone={ROLE[node.data.role][1]}>{ROLE[node.data.role][0]}</Pill></dd></div>
              <div><dt>{t('Od')}</dt><dd>{dt(node.data.sinceUtc)}</dd></div>
              {info && <div><dt>{t('Poslednje javljanje')}</dt><dd>{dt(info.renewedUtc)}</dd></div>}
            </dl>
            {!info ? (
              <p className="muted">{t('Rezervni server nije uključen. Kako se postavlja piše u uputstvu za postavljanje, odeljak „Rezervni server“.')}</p>
            ) : (
              <>
                <h2>{t('Serveri')}</h2>
                <DataTable<NodePeer>
                  rows={info.peers}
                  rowKey={(p) => p.name}
                  columns={[
                    { title: t('Server'), render: (p) => <>{p.name} {p.name === info.holder && <Pill tone="ok">{t('radi')}</Pill>}</> },
                    { title: t('Poslednje javljanje'), render: (p) => dt(p.seenUtc) },
                    { title: t('Verzija'), render: (p) => p.version },
                  ]}
                />
                <h2>{t('Prelasci')}</h2>
                <DataTable<NodeSwitch>
                  rows={info.switches}
                  rowKey={(s) => s.atUtc}
                  columns={[
                    { title: t('Kada'), render: (s) => dt(s.atUtc) },
                    { title: t('Sa servera'), render: (s) => s.from ?? '–' },
                    { title: t('Na server'), render: (s) => s.to },
                    { title: t('Razlog'), render: (s) => (s.planned ? t('planirana predaja') : t('prethodni se nije javljao')) },
                    { title: t('Prekid, s'), num: true, render: (s) => fmt(s.gapSeconds, 1) },
                  ]}
                />
              </>
            )}
          </div>
        ))}
      {tab === 'unos' &&
        (!entries.data ? (
          <PageState queries={[entries]} />
        ) : (
          <div className="card">
            <p className="muted">{t('Spisak odštampajte unapred ili podesite folder u koji ga servis sam upisuje. Kada sistem ponovo proradi, ovde unesite šta je utočeno.')}</p>
            <DataTable<LateEntry>
              rows={entries.data}
              rowKey={(e) => e.id}
              columns={[
                { title: t('Listić'), render: (e) => <>{e.paperNumber}<span className="sub"><Link to={`/nalozi/${e.shipmentId}`}>{t('nalog')}</Link></span></> },
                { title: t('Utovar'), render: (e) => <>{terminalDateTime(e.startedUtc, zone)}<span className="sub">{t('do {time}', { time: terminalDateTime(e.endedUtc, zone) })}</span></> },
                { title: t('Količina L15'), num: true, render: (e) => fmt(e.quantityL15) },
                { title: t('Razlog'), render: (e) => e.reason },
                { title: t('Uneto'), render: (e) => <>{e.enteredBy}<span className="sub">{dt(e.enteredUtc)}</span></> },
                { title: t('Šta bi sistem zaustavio'), render: (e) => (e.findings.length ? <ul className="findings">{e.findings.map((f) => <li key={f}><Pill tone="warn">{t('upozorenje')}</Pill> {f}</li>)}</ul> : '–') },
              ]}
            />
          </div>
        ))}
      {tab === 'centar' &&
        (!center.data ? (
          <PageState queries={[center]} />
        ) : !center.data.enabled ? (
          <div className="card empty">{t('Terminal radi samostalno: adresa centra nije podešena.')}</div>
        ) : (
          <div className="card">
            <dl className="facts">
              <div><dt>{t('Centar')}</dt><dd>{center.data.url}</dd></div>
              <div><dt>{t('Veza')}</dt><dd><Pill tone={center.data.lastError ? 'bad' : center.data.lastOkUtc ? 'ok' : 'warn'}>{center.data.lastError ? t('nema veze') : center.data.lastOkUtc ? t('radi') : t('još se nije javio')}</Pill> {center.data.lastError}</dd></div>
              <div><dt>{t('Poslednje javljanje')}</dt><dd>{dt(center.data.lastOkUtc)}</dd></div>
              <div><dt>{t('Poruka čeka')}</dt><dd>{center.data.waiting}</dd></div>
            </dl>
            <p className="muted">{t('Terminal radi i bez centra. Poruke se skupljaju i šalju kada se veza vrati.')}</p>
            <h2>{t('Nalozi iz centra')}</h2>
            <DataTable<CenterInbox>
              rows={center.data.orders}
              rowKey={(o) => o.id}
              columns={[
                { title: t('Primljen'), render: (o) => dt(o.atUtc) },
                { title: t('Stanje'), render: (o) => <Pill tone={o.ok ? 'ok' : 'bad'}>{o.ok ? t('prihvaćen') : t('odbijen')}</Pill> },
                { title: t('Nalog ili razlog'), render: (o) => o.result },
                { title: t('Javljeno centru'), render: (o) => (o.reported ? t('da') : t('čeka')) },
              ]}
            />
          </div>
        ))}
      {tab === 'terminali' &&
        (!overview.data || !summary.data ? (
          <PageState queries={[overview, summary, terminal]} />
        ) : overview.data.sites.length === 0 ? (
          <div className="card empty">{t('Ovom servisu se ne javlja nijedan terminal. Kako se servis postavlja kao centar piše u uputstvu za postavljanje.')}</div>
        ) : (
          <div className="card">
            <DataTable<CenterSite>
              rows={overview.data.sites}
              rowKey={(s) => s.id}
              columns={[
                { title: t('Terminal'), render: (s) => <>{s.name}<span className="sub">{s.code}</span></> },
                { title: t('Poslednje javljanje'), render: (s) => dt(s.lastSeenUtc) },
                { title: t('Otvorenih naloga'), num: true, render: (s) => <>{s.openShipments}<span className="sub">{t('u redu {n}', { n: s.inQueue })}</span></> },
                { title: t('Utovara danas'), num: true, render: (s) => <>{s.loadsToday}<span className="sub">{fmt(s.loadedTodayL15)} L15</span></> },
                { title: t('Rezervoari'), render: (s) => s.tanks.map((x) => <span key={x.name} className="sub">{x.name} · {x.material}: {fmt(x.volumeL)} L ({fmt(x.capacityL > 0 ? (x.volumeL / x.capacityL) * 100 : 0)} %)</span>) },
              ]}
            />
            <h2>{t('Promet ovog meseca')}</h2>
            <DataTable<CenterSummary>
              rows={summary.data}
              rowKey={(_, i) => i}
              columns={[
                { title: t('Terminal'), render: (s) => s.site },
                { title: t('Roba'), render: (s) => s.goods },
                { title: t('Smer'), render: (s) => WAY[s.direction] },
                { title: t('Stavki'), num: true, render: (s) => s.lines },
                { title: t('Količina L15'), num: true, render: (s) => fmt(s.quantityL15) },
                { title: t('Masa kg'), num: true, render: (s) => fmt(s.massKg) },
              ]}
            />
            <h2>{t('Nalozi poslati terminalima')}</h2>
            <DataTable<CenterOrder>
              rows={overview.data.orders}
              rowKey={(o) => o.id}
              columns={[
                { title: t('Nalog'), render: (o) => o.shipmentNumber },
                { title: t('Terminal'), render: (o) => o.site },
                { title: t('Poslat'), render: (o) => dt(o.createdUtc) },
                { title: t('Stanje'), render: (o) => <><Pill tone={ORDER[o.status][1]}>{ORDER[o.status][0]}</Pill><span className="sub">{o.result}</span></> },
              ]}
            />
          </div>
        ))}
      {entering && <LateEntryForm onClose={() => setEntering(false)} />}
    </>
  )
}
