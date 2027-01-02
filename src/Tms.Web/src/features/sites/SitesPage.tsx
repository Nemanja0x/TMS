import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { useLocation, useNavigate } from 'react-router'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { dt, fmt, type Tone } from '../../lib/format'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { OrderForm } from './OrderForm'
import type { Reroute, SiteOrder, SiteOrders, SiteRow, SitesComparison, SitesView, Suggestion } from './types'

type Tab = 'terminali' | 'poredjenje' | 'nalozi'
const ORDER: Record<SiteOrder['status'], [string, Tone]> = { Waiting: [t('čeka terminal'), 'warn'], Accepted: [t('prihvaćen'), 'ok'], Refused: [t('odbijen'), 'bad'] }
const REROUTE: Record<Reroute['status'], [string, Tone]> = { Cancelling: [t('čeka poništavanje'), 'warn'], Sent: [t('poslat'), 'ok'], Failed: [t('ostao na starom'), 'bad'], Dismissed: [t('predlog odbijen'), ''] }
const METRIC = { load: t('Utovar'), wait: t('Čekanje'), loss: t('Gubici') }

/** Centar: svi terminali na jednom mestu, poređenje i nalozi. */
export function SitesPage() {
  const { can } = useAuth()
  const navigate = useNavigate()
  const last = useLocation().pathname.split('/').pop()
  const tab: Tab = last === 'poredjenje' || last === 'nalozi' ? last : 'terminali'
  const manage = can('sites.manage')
  const [entering, setEntering] = useState(false)
  const view = useQuery({ queryKey: ['sites'], queryFn: () => api<SitesView>('GET', '/sites'), refetchInterval: 15000 })
  return (
    <>
      <PageHeader
        title={t('Terminali')}
        middle={<TabBar<Tab> tabs={[['terminali', t('Stanje')], ['poredjenje', t('Poređenje')], ...(manage ? ([['nalozi', t('Nalozi')]] as const) : [])]} value={tab} onChange={(k) => void navigate(k === 'terminali' ? '/terminali' : `/terminali/${k}`)} />}
        actions={tab === 'nalozi' && manage && !entering && (view.data?.sites.length ?? 0) > 0 ? <ActionButton primary onClick={() => setEntering(true)}>{t('Nov nalog')}</ActionButton> : undefined}
      />
      {!view.data ? <PageState queries={[view]} /> : view.data.sites.length === 0 ? <div className="card"><p className="muted">{t('Nijedan terminal se ne javlja ovom serveru. Kako se terminal povezuje sa centrom piše u uputstvu za postavljanje, odeljak „Centar“.')}</p></div> : (
        <>
          {tab === 'terminali' && <State view={view.data} manage={manage} />}
          {tab === 'poredjenje' && <Comparison />}
          {tab === 'nalozi' && manage && (
            <>
              {entering && <OrderForm sites={view.data.sites} onDone={() => setEntering(false)} />}
              <Orders sites={view.data.sites} />
            </>
          )}
        </>
      )}
    </>
  )
}

function State({ view, manage }: { view: SitesView; manage: boolean }) {
  const run = useRun()
  const [editing, setEditing] = useState(false)
  return (
    <>
      <div className="card">
        <DataTable<SiteRow>
          rows={view.sites}
          rowKey={(s) => s.site.code}
          columns={[
            { title: t('Terminal'), render: (s) => <>{s.site.name}<span className="sub">{s.report?.demo ? <Pill tone="info">{t('primer, ne javlja se')}</Pill> : s.online ? <Pill tone="ok">{t('javlja se')}</Pill> : <Pill tone="bad">{t('ne javlja se')}</Pill>} {!s.report?.demo && s.minutesAgo !== null && t('pre {minutes} min', { minutes: s.minutesAgo })}</span></> },
            { title: t('Problemi'), render: (s) => (!s.report ? <span className="muted">{t('starija verzija')}</span> : s.report.problemsNow + s.report.problemsToday === 0 ? <Pill tone="ok">{t('nema')}</Pill> : <><Pill tone={s.report.problemsNow ? 'bad' : 'warn'}>{t('odmah {now}, danas {today}', { now: s.report.problemsNow, today: s.report.problemsToday })}</Pill>{s.report.problems.length > 0 && <ul className="findings">{s.report.problems.map((p) => <li key={p}>{p}</li>)}</ul>}</>) },
            { title: t('U redu'), num: true, render: (s) => <>{fmt(s.site.inQueue)}<span className="sub">{t('čekanje {minutes} min', { minutes: fmt(s.report?.waitMinutes) })}</span></> },
            { title: t('Danas'), num: true, render: (s) => <>{fmt(s.site.loadedTodayL15)} L<span className="sub">{t('utovara {count}', { count: s.site.loadsToday })}</span></> },
            { title: t('Otpremljeno za 7 dana, L15'), num: true, render: (s) => fmt(s.shipped7) },
            { title: t('Roba u rezervoarima'), render: (s) => s.site.tanks.map((k) => <span key={k.name} className="sub">{k.name} {k.material}: {fmt(k.volumeL)} / {fmt(k.capacityL)} L</span>) },
            { title: t('Razlika za 7 dana, L'), num: true, render: (s) => <>{fmt(s.report?.lossL)}{!!s.report?.unmeasuredDays && <span className="sub">{t('bez merenja {days} dana', { days: s.report.unmeasuredDays })}</span>}</> },
          ]}
        />
        {view.suggestions > 0 && <p>{t('Predloga za preusmeravanje: {count}. Pogledajte karticu Nalozi.', { count: view.suggestions })}</p>}
      </div>
      {manage && (
        <div className="card">
          <h2>{t('Granice')} {!editing && <ActionButton small onClick={() => setEditing(true)}>{t('Izmeni')}</ActionButton>}</h2>
          {editing ? (
            <FieldForm
              initial={view.rules}
              fields={[{ k: 'lateMinutes', label: t('Posle koliko minuta bez javljanja je terminal nedostupan'), type: 'number' }, { k: 'maxQueue', label: t('Od koliko vozila u redu nema mesta za još'), type: 'number' }]}
              onSubmit={async (values) => { if (await run(() => api('PUT', '/sites/rules', values), t('Sačuvano.'))) setEditing(false) }}
            />
          ) : (
            <p className="muted">{t('Nedostupan posle {late} min bez javljanja; pun kada u redu čeka {queue} vozila.', { late: view.rules.lateMinutes, queue: view.rules.maxQueue })}</p>
          )}
        </div>
      )}
    </>
  )
}

function Comparison() {
  const data = useQuery({ queryKey: ['sites', 'comparison'], queryFn: () => api<SitesComparison>('GET', '/sites/comparison') })
  if (!data.data) return <PageState queries={[data]} />
  return (
    <div className="card">
      <p className="muted">{t('Poslednjih {days} dana.', { days: data.data.days })} {data.data.note}</p>
      {data.data.findings.length === 0 && <div className="empty">{t('Nema značajnih razlika.')}</div>}
      {data.data.findings.map((f) => (
        <section key={f.metric + f.site}>
          <h3><Pill tone="warn">{METRIC[f.metric]}</Pill> {f.text}</h3>
          <ul className="findings">{f.evidence.map((e) => <li key={e}>{e}</li>)}</ul>
        </section>
      ))}
      {data.data.missing.length > 0 && <><h3>{t('Šta nedostaje za poređenje')}</h3><ul className="findings">{data.data.missing.map((m) => <li key={m}>{m}</li>)}</ul></>}
    </div>
  )
}

function Orders({ sites }: { sites: SiteRow[] }) {
  const run = useRun()
  const data = useQuery({ queryKey: ['sites', 'orders'], queryFn: () => api<SiteOrders>('GET', '/sites/orders'), refetchInterval: 15000 })
  if (!data.data) return <PageState queries={[data]} />
  const name = (code: string | null) => sites.find((s) => s.site.code === code)?.site.name ?? code ?? '–'
  const reroute = (s: Suggestion, to: string) =>
    run(async () => {
      const question = s.needsCancel ? t('Preusmeriti nalog {number} na terminal {name}? Prvo se poništava na starom, a na novi se šalje tek kada stari to potvrdi.', { number: s.shipmentNumber, name: name(to) }) : t('Poslati nalog {number} na terminal {name}?', { number: s.shipmentNumber, name: name(to) })
      if (!(await confirmAction(question))) throw new Cancelled()
      return api('POST', `/sites/orders/${s.orderId}/reroute`, { toSite: to })
    }, t('Preusmeravanje je počelo.'))
  const cancel = (o: SiteOrder) =>
    run(async () => {
      if (!(await confirmAction(t('Tražiti od terminala da poništi nalog {number}?', { number: o.shipmentNumber })))) throw new Cancelled()
      return api('POST', `/sites/orders/${o.id}/cancel`)
    }, t('Zahtev za poništavanje je poslat.'))
  return (
    <>
      {data.data.suggestions.length > 0 && (
        <div className="card">
          <h2>{t('Predlozi za preusmeravanje')}</h2>
          {data.data.suggestions.map((s) => (
            <section key={s.orderId} aria-label={t('Predlog za nalog {number}', { number: s.shipmentNumber })}>
              <h3>{s.shipmentNumber} <span className="muted">{s.fromName}</span></h3>
              <ul className="findings">{s.reasons.map((r) => <li key={r}>{r}</li>)}</ul>
              <div className="row">
                {s.options.map((o, i) => <ActionButton key={o.code} small primary={i === 0} onClick={() => reroute(s, o.code)}>{t('Preusmeri na {name} (u redu {queue})', { name: o.name, queue: o.inQueue })}</ActionButton>)}
                <ActionButton small onClick={() => run(() => api('POST', `/sites/orders/${s.orderId}/dismiss`), t('Predlog je odbijen.'))}>{t('Ostavi kako jeste')}</ActionButton>
              </div>
            </section>
          ))}
          <p className="muted">{t('Predlog gleda robu, red i javljanje. Da li drugi terminal poznaje prevoznika i vozilo proverava sam terminal kada primi nalog.')}</p>
        </div>
      )}
      <div className="card">
        <h2>{t('Poslati nalozi')}</h2>
        <DataTable<SiteOrder>
          rows={data.data.orders}
          rowKey={(o) => o.id}
          rowClass={(o) => (o.latest ? undefined : 'dim')}
          columns={[
            { title: t('Nalog'), render: (o) => <>{o.shipmentNumber}{o.cancels && <span className="sub">{t('poništavanje')}</span>}</> },
            { title: t('Terminal'), render: (o) => o.siteName },
            { title: t('Vozilo'), render: (o) => o.order.vehicleRegistration },
            { title: t('Roba'), render: (o) => (o.order.items ?? []).map((i) => <span key={i.compartment} className="sub">{i.productCode}: {fmt(i.quantityL15)} L15</span>) },
            { title: t('Status'), render: (o) => <><Pill tone={o.done ? 'ok' : ORDER[o.status][1]}>{o.done ? t('utovaren') : ORDER[o.status][0]}</Pill>{o.result && <span className="sub">{o.result}</span>}</> },
            { title: t('Poslato'), render: (o) => dt(o.createdUtc) },
            { title: '', render: (o) => (o.latest && !o.cancels && !o.done && o.status !== 'Refused' ? <ActionButton small danger onClick={() => cancel(o)}>{t('Poništi')}</ActionButton> : null) },
          ]}
        />
      </div>
      {data.data.reroutes.length > 0 && (
        <div className="card">
          <h2>{t('Preusmeravanja')}</h2>
          <DataTable<Reroute>
            rows={data.data.reroutes}
            rowKey={(r) => r.id}
            columns={[
              { title: t('Nalog'), render: (r) => r.shipmentNumber },
              { title: t('Sa terminala'), render: (r) => name(r.fromSite) },
              { title: t('Na terminal'), render: (r) => name(r.toSite) },
              { title: t('Status'), render: (r) => <><Pill tone={REROUTE[r.status][1]}>{REROUTE[r.status][0]}</Pill>{r.result && <span className="sub">{r.result}</span>}</> },
              { title: t('Razlog'), render: (r) => r.reasons.map((x) => <span key={x} className="sub">{x}</span>) },
              { title: t('Odlučio'), render: (r) => <>{r.decidedBy}<span className="sub">{dt(r.atUtc)}</span></> },
            ]}
          />
        </div>
      )}
    </>
  )
}
