// Ekrani portala. Servis šalje samo podatke kompanije prijavljenog korisnika, pa ovde nema nikakvog izbora kompanije.
import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Modal, TextInput } from '@mantine/core'
import { api } from '../api/client'
import type { AppointmentView, LoadRequest, OwnerBalance, PortalFleet, PortalHome, PortalLimits, PortalMovement, PortalOrder, PortalShipment, PortalSlot, PortalStock, QuotaPeriod, ServiceStatement } from '../api/types'
import { ActionButton } from '../components/ActionButton'
import { BalanceTable } from '../components/BalanceTable'
import { DataTable } from '../components/DataTable'
import { FieldForm } from '../components/FieldForm'
import type { Values } from '../components/fields'
import { PageState } from '../components/PageState'
import { Pill, StatusPill } from '../components/Pill'
import { StatementView } from '../components/StatementView'
import { language, t } from '../i18n'
import { PageHeader } from '../layout/PageHeader'
import { fmt, money, type Tone } from '../lib/format'
import { REQUEST_STATUS } from '../lib/loadRequests'
import { MOVEMENT } from '../lib/movements'
import { Cancelled, confirmAction } from '../lib/prompts'
import { terminalDateTime, terminalDay, terminalTime } from '../lib/terminal'
import { useRun } from '../lib/useRun'

type Props = { home: PortalHome }
const PERIOD: Record<QuotaPeriod, string> = { Day: t('Dan'), Week: t('Nedelja'), Month: t('Mesec'), Total: t('Ceo period važenja') }
const APPOINTMENT: Record<AppointmentView['status'], [string, Tone]> = { Booked: [t('Zakazan'), 'info'], Arrived: [t('Stigao'), 'ok'], Completed: [t('Završeno'), 'ok'], Missed: [t('Propušten'), 'bad'], Cancelled: [t('Otkazan'), ''] }

const useStock = (enabled: boolean) => useQuery({ queryKey: ['portal', 'stock'], queryFn: () => api<PortalStock[]>('GET', '/portal/stock'), enabled })
const useShipments = () => useQuery({ queryKey: ['portal', 'shipments'], queryFn: () => api<PortalShipment[]>('GET', '/portal/shipments'), refetchInterval: 30000 })

function StockTable({ rows }: { rows: PortalStock[] }) {
  return (
    <DataTable<PortalStock>
      rows={rows}
      rowKey={(s) => s.material}
      columns={[
        { title: t('Materijal'), render: (s) => s.material },
        { title: t('Na stanju L15'), num: true, render: (s) => fmt(s.quantity) },
        { title: t('Čeka utovar L15'), num: true, render: (s) => fmt(s.reserved) },
        { title: t('Slobodno L15'), num: true, render: (s) => <strong>{fmt(s.available)}</strong> },
      ]}
    />
  )
}

function ShipmentTable({ rows, zone }: { rows: PortalShipment[]; zone?: string | null }) {
  return (
    <DataTable<PortalShipment>
      rows={rows}
      rowKey={(s) => s.id}
      columns={[
        { title: t('Nalog'), render: (s) => s.number },
        { title: t('Status'), render: (s) => <><StatusPill status={s.status} />{s.loadedUtc && <span className="sub">{terminalDateTime(s.loadedUtc, zone)}</span>}</> },
        { title: t('Vozilo'), render: (s) => <>{s.registration ?? '–'}<span className="sub">{s.driver}</span></> },
        { title: t('Roba'), render: (s) => s.items.map((x, i) => <div key={i}>{x.goods}: {x.loaded > 0 ? fmt(x.loaded) : t('naručeno {quantity}', { quantity: fmt(x.ordered) })} L<span className="sub">{x.deliveryAddress}</span></div>) },
        { title: t('Termin'), render: (s) => terminalDateTime(s.appointmentUtc, zone) },
        { title: t('Dokumenta'), render: (s) => (s.documents.length ? s.documents.map((d) => <div key={d.id}><a href={`/api/portal/documents/${d.id}`} target="_blank" rel="noreferrer">{d.title}</a></div>) : '–') },
      ]}
    />
  )
}

export function HomePage({ home }: Props) {
  const stock = useStock(home.holdsStock)
  const shipments = useShipments()
  return (
    <>
      <PageHeader title={home.company} />
      {home.notices.length > 0 && (
        <div className="card">
          <h2>{t('Obratite pažnju')}</h2>
          {home.notices.map((n, i) => <p key={i} style={{ margin: '6px 0' }}><Pill tone={n.urgent ? 'bad' : 'warn'}>{n.urgent ? t('Važno') : t('Uskoro')}</Pill> {n.text}</p>)}
        </div>
      )}
      {home.holdsStock && <div className="card"><h2>{t('Roba na terminalu')}</h2>{stock.data ? <StockTable rows={stock.data} /> : <PageState queries={[stock]} />}</div>}
      <div className="card">
        <h2>{t('Poslednji nalozi')}</h2>
        {shipments.data ? <ShipmentTable rows={shipments.data.slice(0, 8)} zone={home.timeZone} /> : <PageState queries={[shipments]} />}
      </div>
    </>
  )
}

export function StockPage({ home }: Props) {
  const zone = home.timeZone
  const [from, setFrom] = useState(() => terminalDay(zone, -30))
  const [to, setTo] = useState(() => terminalDay(zone))
  const stock = useStock(true)
  const balance = useQuery({ queryKey: ['portal', 'balance', from, to], queryFn: () => api<OwnerBalance[]>('GET', `/portal/balance?from=${from}&to=${to}`) })
  const movements = useQuery({ queryKey: ['portal', 'movements', from, to], queryFn: () => api<PortalMovement[]>('GET', `/portal/movements?from=${from}&to=${to}`) })
  return (
    <>
      <PageHeader title={t('Moja roba')} />
      <div className="card"><h2>{t('Stanje robe')}</h2>{stock.data ? <StockTable rows={stock.data} /> : <PageState queries={[stock]} />}</div>
      <div className="card">
        <h2>{t('Promet L15')}</h2>
        <div className="row" style={{ alignItems: 'flex-end', marginBottom: 12 }}>
          <TextInput type="date" label={t('Od')} value={from} onChange={(e) => e.currentTarget.value && setFrom(e.currentTarget.value)} />
          <TextInput type="date" label={t('Do (uključivo)')} value={to} onChange={(e) => e.currentTarget.value && setTo(e.currentTarget.value)} />
        </div>
        {balance.data ? <BalanceTable rows={balance.data} /> : <PageState queries={[balance]} />}
      </div>
      <div className="card">
        <h2>{t('Promene')}</h2>
        {movements.data ? (
          <DataTable<PortalMovement>
            rows={movements.data}
            rowKey={(_, i) => i}
            columns={[
              { title: t('Vreme'), render: (m) => terminalDateTime(m.atUtc, zone) },
              { title: t('Promena'), render: (m) => MOVEMENT[m.kind] },
              { title: t('Materijal'), render: (m) => m.material },
              { title: t('Količina L15'), num: true, render: (m) => fmt(m.quantity, 1) },
              { title: t('Oznaka'), render: (m) => m.reference },
            ]}
          />
        ) : <PageState queries={[movements]} />}
      </div>
    </>
  )
}

export function OrdersPage({ home }: Props) {
  const run = useRun()
  const zone = home.timeZone
  const requests = useQuery({ queryKey: ['portal', 'requests'], queryFn: () => api<LoadRequest[]>('GET', '/portal/requests'), refetchInterval: 30000 })
  const orders = useQuery({ queryKey: ['portal', 'orders'], queryFn: () => api<PortalOrder[]>('GET', '/portal/orders') })
  const [open, setOpen] = useState(false)
  const product = (id: number) => home.products.find((p) => p.id === id)?.name ?? '–'
  const send = async (values: Values) => {
    if (await run(() => api<LoadRequest>('POST', '/portal/requests', values), (r) => t('Zahtev {number} je poslat terminalu.', { number: r.number }))) setOpen(false)
  }
  return (
    <>
      <PageHeader title={t('Porudžbine')} actions={<Button variant="filled" onClick={() => setOpen(true)}>{t('Zatraži utovar')}</Button>} />
      <div className="card">
        <h2>{t('Moji zahtevi')}</h2>
        {requests.data ? (
          <DataTable<LoadRequest>
            rows={requests.data}
            rowKey={(r) => r.id}
            columns={[
              { title: t('Broj'), render: (r) => <>{r.number}<span className="sub">{terminalDateTime(r.createdUtc, zone)}</span></> },
              { title: t('Proizvod'), render: (r) => <>{product(r.productId)}{r.fromOwnStock && <span className="sub">{t('iz svoje zalihe')}</span>}</> },
              { title: t('Količina L15'), num: true, render: (r) => fmt(r.quantity) },
              { title: t('Željeni dan'), render: (r) => r.wantedDay },
              { title: t('Vaš broj'), render: (r) => r.reference ?? '–' },
              { title: t('Status'), render: (r) => <><Pill tone={REQUEST_STATUS[r.status][1]}>{REQUEST_STATUS[r.status][0]}</Pill><span className="sub">{r.reason}</span></> },
              { title: '', render: (r) => r.status === 'Submitted' && <ActionButton small danger onClick={() => run(async () => { if (!(await confirmAction(t('Povući zahtev {number}?', { number: r.number })))) throw new Cancelled(); return api('POST', `/portal/requests/${r.id}/withdraw`) }, t('Zahtev je povučen.'))}>{t('Povuci')}</ActionButton> },
            ]}
          />
        ) : <PageState queries={[requests]} />}
      </div>
      <div className="card">
        <h2>{t('Porudžbine na terminalu')}</h2>
        {orders.data ? (
          <DataTable<PortalOrder>
            rows={orders.data}
            rowKey={(o) => o.id}
            columns={[
              { title: t('Broj'), render: (o) => o.number },
              { title: t('Proizvod'), render: (o) => o.product },
              { title: t('Količina L15'), num: true, render: (o) => (o.contract ? t('ugovorna') : fmt(o.quantity)) },
              { title: t('Preuzeto L15'), num: true, render: (o) => fmt(o.processed) },
              { title: t('Važi do'), render: (o) => terminalDateTime(o.validTo, zone) },
              { title: t('Adresa isporuke'), render: (o) => o.deliveryAddress ?? '–' },
              { title: t('Status'), render: (o) => <StatusPill status={o.status} /> },
            ]}
          />
        ) : <PageState queries={[orders]} />}
      </div>
      {open && (
        <Modal opened onClose={() => setOpen(false)} size={900} title={t('Zahtev za utovar')}>
          <FieldForm
            initial={{ wantedDay: terminalDay(zone, 1), fromOwnStock: home.holdsStock }}
            submitLabel={t('Pošalji zahtev')}
            fields={[
              { k: 'productId', label: t('Proizvod *'), type: 'select', required: true, options: () => home.products.map((p) => [p.id, p.name]) },
              { k: 'quantity', label: t('Količina L15 *'), type: 'number' },
              { k: 'wantedDay', label: t('Željeni dan *'), type: 'day' },
              { k: 'reference', label: t('Vaš broj porudžbine') },
              { k: 'deliveryAddress', label: t('Adresa isporuke') },
              ...(home.holdsStock ? [{ k: 'fromOwnStock', label: t('Iz robe koju već držim na terminalu'), type: 'check' as const }] : []),
              { k: 'note', label: t('Napomena'), wide: true },
            ]}
            onSubmit={send}
          />
        </Modal>
      )}
    </>
  )
}

export function ShipmentsPage({ home }: Props) {
  const shipments = useShipments()
  return (
    <>
      <PageHeader title={t('Utovari i dokumenta')} />
      <div className="card">{shipments.data ? <ShipmentTable rows={shipments.data} zone={home.timeZone} /> : <PageState queries={[shipments]} />}</div>
    </>
  )
}

const adr = (until: string | null | undefined, zone?: string | null) => {
  if (!until) return <span className="muted">{t('nije upisan')}</span>
  const days = (new Date(until).getTime() - Date.now()) / 86400000
  return <Pill tone={days < 0 ? 'bad' : days < 30 ? 'warn' : 'ok'}>{terminalDateTime(until, zone).slice(0, 10)}</Pill>
}

export function FleetPage({ home }: Props) {
  const run = useRun()
  const zone = home.timeZone
  const [day, setDay] = useState(() => terminalDay(zone, 1))
  const [slot, setSlot] = useState<PortalSlot | null>(null)
  const slots = useQuery({ queryKey: ['portal', 'slots', day], queryFn: () => api<PortalSlot[]>('GET', '/portal/slots?day=' + day) })
  const booked = useQuery({ queryKey: ['portal', 'appointments'], queryFn: () => api<AppointmentView[]>('GET', '/portal/appointments') })
  const fleet = useQuery({ queryKey: ['portal', 'fleet'], queryFn: () => api<PortalFleet>('GET', '/portal/fleet') })
  const shipments = useShipments()
  const header = <PageHeader title={t('Termini i vozila')} />
  if (!booked.data || !fleet.data || !shipments.data) return <>{header}<PageState queries={[booked, fleet, shipments]} /></>
  const book = async (values: Values) => {
    if (await run(async () => (await api('POST', '/portal/appointments', { ...values, scheduleId: slot!.scheduleId, startUtc: slot!.startUtc })) ?? true, t('Termin je zakazan.'))) setSlot(null)
  }
  return (
    <>
      {header}
      <div className="card">
        <h2>{t('Zakaži termin')}</h2>
        <TextInput type="date" label={t('Dan')} value={day} onChange={(e) => e.currentTarget.value && setDay(e.currentTarget.value)} style={{ maxWidth: 200, marginBottom: 12 }} />
        {!slots.data ? <PageState queries={[slots]} /> : slots.data.length === 0 ? <div className="empty">{t('Za ovaj dan nema termina.')}</div> : [...new Map(slots.data.map((s) => [s.scheduleId, s.schedule]))].map(([id, name]) => (
          <div key={id} style={{ marginBottom: 12 }}>
            <p className="muted" style={{ margin: '0 0 6px' }}>{name}</p>
            <div className="slots">
              {slots.data.filter((s) => s.scheduleId === id).map((s) => (
                <button key={s.startUtc} type="button" className="slot" disabled={!s.open} onClick={() => setSlot(s)}>
                  <strong>{terminalTime(s.startUtc, zone)}</strong>
                  <span className="muted">{s.open ? t('slobodno') : t('zauzeto')}</span>
                </button>
              ))}
            </div>
          </div>
        ))}
      </div>
      <div className="card">
        <h2>{t('Zakazano')}</h2>
        <DataTable<AppointmentView>
          rows={booked.data}
          rowKey={(a) => a.id}
          rowClass={(a) => (a.status === 'Cancelled' ? 'dim' : undefined)}
          columns={[
            { title: t('Vreme'), render: (a) => terminalDateTime(a.startUtc, zone) },
            { title: t('Broj'), render: (a) => a.number },
            { title: t('Vozilo'), render: (a) => a.registration ?? '–' },
            { title: t('Nalog'), render: (a) => a.shipmentNumber ?? '–' },
            { title: t('Status'), render: (a) => <Pill tone={APPOINTMENT[a.status][1]}>{APPOINTMENT[a.status][0]}</Pill> },
            { title: '', render: (a) => a.status === 'Booked' && <ActionButton small danger onClick={() => run(async () => { if (!(await confirmAction(t('Otkazati termin {number}?', { number: a.number })))) throw new Cancelled(); return api('POST', `/portal/appointments/${a.id}/cancel`) }, t('Termin je otkazan.'))}>{t('Otkaži')}</ActionButton> },
          ]}
        />
      </div>
      <div className="grid g2">
        <div className="card">
          <h2>{t('Vozila')}</h2>
          <DataTable
            rows={fleet.data.vehicles}
            rowKey={(v) => v.id}
            columns={[
              { title: t('Registracija'), render: (v) => v.units.map((u) => <div key={u.id}>{u.registration} {u.blocked && <Pill tone="bad">{t('blokirano')}</Pill>}</div>) },
              { title: t('ADR važi do'), render: (v) => v.units.map((u) => <div key={u.id}>{adr(u.adrValidUntil, zone)}</div>) },
            ]}
          />
        </div>
        <div className="card">
          <h2>{t('Vozači')}</h2>
          <DataTable
            rows={fleet.data.drivers}
            rowKey={(d) => d.id}
            columns={[
              { title: t('Ime i prezime'), render: (d) => <>{d.name} {d.blocked && <Pill tone="bad">{t('blokiran')}</Pill>}</> },
              { title: t('ADR važi do'), render: (d) => adr(d.adrValidUntil, zone) },
            ]}
          />
        </div>
      </div>
      {slot && (
        <Modal opened onClose={() => setSlot(null)} size={700} title={t('Termin {time}', { time: terminalDateTime(slot.startUtc, zone) })}>
          <FieldForm
            initial={{}}
            submitLabel={t('Zakaži')}
            fields={[
              { k: 'shipmentId', label: t('Nalog'), hint: t('Uz nalog se vozilo uzima sa naloga.'), type: 'select', options: () => shipments.data.filter((s) => s.canBook).map((s) => [s.id, `${s.number} · ${s.registration ?? ''}`]) },
              { k: 'vehicleId', label: t('Vozilo (bez naloga)'), type: 'select', options: () => fleet.data.vehicles.map((v) => [v.id, v.registration]) },
              { k: 'note', label: t('Napomena'), wide: true },
            ]}
            onSubmit={book}
          />
        </Modal>
      )}
    </>
  )
}

export function AccountPage({ home }: Props) {
  const limits = useQuery({ queryKey: ['portal', 'limits'], queryFn: () => api<PortalLimits>('GET', '/portal/limits'), enabled: home.customer })
  const statements = useQuery({ queryKey: ['portal', 'statements'], queryFn: () => api<ServiceStatement[]>('GET', '/portal/statements') })
  const [shown, setShown] = useState<ServiceStatement | null>(null)
  const credit = limits.data?.credit
  return (
    <>
      <PageHeader title={t('Kvote i obračuni')} />
      {home.customer && (
        <div className="card">
          <h2>{t('Kvote')}</h2>
          {credit && <p>{t('Kreditni limit {limit}, raspoloživo {available} {currency}', { limit: money(credit.limit), available: money(credit.available), currency: home.currency })} {credit.onHold && <Pill tone="bad">{t('isporuke su zaustavljene')}</Pill>}</p>}
          {limits.data ? (
            <DataTable
              rows={limits.data.quotas}
              rowKey={(_, i) => i}
              columns={[
                { title: t('Proizvod'), render: (q) => q.product ?? t('Svi proizvodi') },
                { title: t('Period'), render: (q) => PERIOD[q.period] },
                { title: t('Kvota L15'), num: true, render: (q) => fmt(q.quantity) },
                { title: t('Preuzeto L15'), num: true, render: (q) => fmt(q.loaded) },
                { title: t('Čeka utovar L15'), num: true, render: (q) => fmt(q.reserved) },
                { title: t('Preostalo L15'), num: true, render: (q) => <strong>{fmt(q.remaining)}</strong> },
              ]}
            />
          ) : <PageState queries={[limits]} />}
        </div>
      )}
      <div className="card">
        <h2>{t('Obračuni usluga')}</h2>
        {statements.data ? (
          <DataTable<ServiceStatement>
            rows={statements.data}
            rowKey={(s) => s.id}
            columns={[
              { title: t('Broj'), render: (s) => <button type="button" className="link" onClick={() => setShown(s)}>{s.number}</button> },
              { title: t('Period'), render: (s) => `${s.periodFrom} – ${s.periodTo}` },
              { title: t('Bez poreza'), num: true, render: (s) => `${money(s.net)} ${s.currency}` },
              { title: t('Za naplatu'), num: true, render: (s) => `${money(s.total)} ${s.currency}` },
              { title: '', render: (s) => <a className="download" href={`/api/portal/statements/${s.id}/xlsx?lang=${language()}`}>{t('Excel')}</a> },
            ]}
          />
        ) : <PageState queries={[statements]} />}
      </div>
      {shown && <Modal opened onClose={() => setShown(null)} size={900} title={t('Obračun {number}', { number: shown.number })}><StatementView statement={shown} /></Modal>}
    </>
  )
}
