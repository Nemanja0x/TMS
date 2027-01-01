import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Modal, TextInput } from '@mantine/core'
import { useNavigate, useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { AppointmentView, ShipmentRow, Slot, SlotSchedule, SlotSuggestion } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import type { Values } from '../../components/fields'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import type { Tone } from '../../lib/format'
import { ofType, useLookups, vehicleLabel } from '../../lib/lookups'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { terminalDateTime, terminalDay, terminalTime, useTerminal } from '../../lib/terminal'
import { useRun } from '../../lib/useRun'

const STATUS: Record<AppointmentView['status'], [string, Tone]> = {
  Booked: [t('Zakazan'), 'info'],
  Arrived: [t('Stigao'), 'ok'],
  Completed: [t('Završeno'), 'ok'],
  Missed: [t('Propušten'), 'bad'],
  Cancelled: [t('Otkazan'), ''],
}
const DAYS: [string, string][] = [
  ['Monday', t('ponedeljak')],
  ['Tuesday', t('utorak')],
  ['Wednesday', t('sreda')],
  ['Thursday', t('četvrtak')],
  ['Friday', t('petak')],
  ['Saturday', t('subota')],
  ['Sunday', t('nedelja')],
]
const clock = (minute: number) => `${String(Math.floor(minute / 60)).padStart(2, '0')}:${String(minute % 60).padStart(2, '0')}`
const minutes = (text: unknown) => {
  const found = /^(\d{1,2}):(\d{2})$/.exec(String(text ?? '').trim())
  return found ? Number(found[1]) * 60 + Number(found[2]) : -1 // servis odbija vreme van dana, sa porukom
}

/** Zakazivanje dolazaka: slobodni termini za dan, spisak zakazanih i raspored po kom termini nastaju. */
export function AppointmentsPage() {
  const terminal = useTerminal()
  if (!terminal.data) return <><PageHeader title={t('Termini')} /><PageState queries={[terminal]} /></>
  return <Appointments zone={terminal.data.timeZone} required={terminal.data.appointmentRequired ?? false} />
}

function Appointments({ zone, required }: { zone?: string | null; required: boolean }) {
  const run = useRun()
  const navigate = useNavigate()
  const { can } = useAuth()
  const [params, setParams] = useSearchParams()
  const requested = params.get('dan') ?? ''
  const day = /^\d{4}-\d{2}-\d{2}$/.test(requested) ? requested : terminalDay(zone)
  const slots = useQuery({ queryKey: ['appointments', 'slots', day], queryFn: () => api<Slot[]>('GET', '/appointments/slots?day=' + day) })
  const list = useQuery({ queryKey: ['appointments', 'list', day], queryFn: () => api<AppointmentView[]>('GET', '/appointments?day=' + day) })
  const schedules = useQuery({ queryKey: ['appointments', 'schedules'], queryFn: () => api<SlotSchedule[]>('GET', '/appointments/schedules') })
  const [booking, setBooking] = useState<Slot | null>(null)
  const [editing, setEditing] = useState<Partial<SlotSchedule> | null>(null)
  const move = (offset: number) => {
    const date = new Date(day + 'T00:00:00Z')
    date.setUTCDate(date.getUTCDate() + offset)
    setParams({ dan: date.toISOString().slice(0, 10) })
  }
  const header = (
    <PageHeader
      title={t('Termini')}
      middle={
        <div className="row">
          <Button aria-label={t('Prethodni dan')} onClick={() => move(-1)}>‹</Button>
          <TextInput type="date" aria-label={t('Dan')} value={day} onChange={(e) => e.currentTarget.value && setParams({ dan: e.currentTarget.value })} />
          <Button aria-label={t('Sledeći dan')} onClick={() => move(1)}>›</Button>
          <Button onClick={() => setParams({})}>{t('Danas')}</Button>
        </div>
      }
    />
  )
  if (!slots.data || !list.data || !schedules.data) return <>{header}<PageState queries={[slots, list, schedules]} /></>
  const names = [...new Map(slots.data.map((s) => [s.scheduleId, s.schedule]))]
  const canBook = can('appointments.manage')
  return (
    <>
      {header}
      {required && <p className="muted">{t('Vozilo bez termina ne može samo da stane u red.')}</p>}
      {names.length === 0 && <div className="card empty">{t('Za ovaj dan nema termina.')}</div>}
      {names.map(([id, name]) => (
        <div className="card" key={id}>
          <h2>{name}</h2>
          <div className="slots">
            {slots.data
              .filter((s) => s.scheduleId === id)
              .map((s) => (
                <button key={s.startUtc} type="button" className="slot" disabled={!s.open || !canBook} onClick={() => setBooking(s)}>
                  <strong>{terminalTime(s.startUtc!, zone)}</strong>
                  <span className="muted">{t('{booked} od {capacity}', { booked: s.booked ?? 0, capacity: s.capacity ?? 0 })}</span>
                  <span className="slot-fill"><i style={{ width: `${Math.min(100, (100 * (s.booked ?? 0)) / Math.max(1, s.capacity ?? 1))}%` }} /></span>
                </button>
              ))}
          </div>
        </div>
      ))}
      {canBook && <Suggestions zone={zone} />}
      <div className="card">
        <h2>{t('Zakazano')}</h2>
        <DataTable<AppointmentView>
          rows={list.data}
          rowKey={(a) => a.id!}
          rowClass={(a) => (a.status === 'Cancelled' ? 'dim' : undefined)}
          columns={[
            { title: t('Vreme'), render: (a) => `${terminalTime(a.startUtc!, zone)} – ${terminalTime(a.endUtc!, zone)}` },
            { title: t('Broj'), render: (a) => a.number },
            { title: t('Prevoznik'), render: (a) => a.carrier },
            { title: t('Vozilo'), render: (a) => a.registration ?? '–' },
            { title: t('Nalog'), render: (a) => (a.shipmentId ? <button type="button" className="link" onClick={() => navigate('/nalozi/' + a.shipmentId)}>{a.shipmentNumber}</button> : '–') },
            { title: t('Status'), render: (a) => <><Pill tone={STATUS[a.status!][1]}>{STATUS[a.status!][0]}</Pill>{a.arrivedUtc && <span className="sub">{terminalDateTime(a.arrivedUtc, zone)}</span>}</> },
            { title: t('Napomena'), render: (a) => a.note ?? '' },
            {
              title: '',
              render: (a) =>
                canBook &&
                (a.status === 'Booked' || a.status === 'Missed') && (
                  <ActionButton small danger onClick={() => run(async () => { if (!(await confirmAction(t('Otkazati termin {number}?', { number: a.number ?? '' })))) throw new Cancelled(); return api('POST', `/appointments/${a.id}/cancel`) }, t('Termin je otkazan.'))}>
                    {t('Otkaži')}
                  </ActionButton>
                ),
            },
          ]}
        />
      </div>
      <div className="card">
        <h2>{t('Raspored')}</h2>
        <DataTable<SlotSchedule>
          rows={schedules.data}
          rowKey={(s) => s.id!}
          rowClass={(s) => (s.active ? undefined : 'dim')}
          columns={[
            { title: t('Naziv'), render: (s) => s.name },
            { title: t('Dani'), render: (s) => (s.days?.length === 7 ? t('svaki dan') : DAYS.filter(([k]) => (s.days as string[] | undefined)?.includes(k)).map(([, label]) => label).join(', ')) },
            { title: t('Radno vreme'), render: (s) => `${clock(s.startMinute!)} – ${clock(s.endMinute!)}` },
            { title: t('Trajanje (min)'), num: true, render: (s) => s.slotMinutes },
            { title: t('Vozila po terminu'), num: true, render: (s) => s.capacity },
            {
              title: '',
              render: (s) =>
                can('master.edit') && (
                  <div className="row">
                    <ActionButton small onClick={() => setEditing(s)}>{t('Izmeni')}</ActionButton>
                    <ActionButton small danger onClick={() => run(async () => { if (!(await confirmAction(t('Obrisati zapis?')))) throw new Cancelled(); return api('DELETE', `/appointments/schedules/${s.id}`) }, t('Obrisano.'))}>{t('Obriši')}</ActionButton>
                  </div>
                ),
            },
          ]}
        />
        {can('master.edit') && <Button mt={10} onClick={() => setEditing({ active: true, startMinute: 360, endMinute: 1320, slotMinutes: 60, capacity: 4, days: ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday'] })}>{t('+ Dodaj')}</Button>}
      </div>
      {booking && <BookModal slot={booking} zone={zone} onClose={() => setBooking(null)} />}
      {editing && <ScheduleModal schedule={editing} onClose={() => setEditing(null)} />}
    </>
  )
}

/** Nalozi bez termina i termin koji se za svaki predlaže; zakazuje se klikom, kroz iste provere kao i ručno. */
function Suggestions({ zone }: { zone?: string | null }) {
  const run = useRun()
  const list = useQuery({ queryKey: ['appointments', 'suggestions'], queryFn: () => api<SlotSuggestion[]>('GET', '/appointments/suggestions') })
  if (!list.data?.length) return null
  const book = (s: SlotSuggestion) => api('POST', '/appointments', { scheduleId: s.scheduleId, startUtc: s.startUtc, carrierId: s.carrierId, vehicleId: s.vehicleId, shipmentId: s.shipmentId, note: null })
  return (
    <div className="card">
      <h2>{t('Nalozi bez termina')}</h2>
      <DataTable<SlotSuggestion>
        rows={list.data}
        rowKey={(s) => s.shipmentId}
        columns={[
          { title: t('Nalog'), render: (s) => <>{s.shipmentNumber}<span className="sub">{[s.registration, s.carrier].filter(Boolean).join(' · ')}</span></> },
          { title: t('Predlog termina'), render: (s) => <>{terminalDateTime(s.startUtc, zone)}<span className="sub">{t('{booked} od {capacity}', { booked: s.booked, capacity: s.capacity })}</span></> },
          { title: t('Zašto'), render: (s) => <>{s.reason}{s.problem && <span className="sub"><Pill tone="warn">{t('proverite')}</Pill> {s.problem}</span>}</> },
          { title: '', render: (s) => <ActionButton small onClick={() => run(() => book(s), t('Termin je zakazan.'))}>{t('Zakaži')}</ActionButton> },
        ]}
      />
    </div>
  )
}

function BookModal({ slot, zone, onClose }: { slot: Slot; zone?: string | null; onClose: () => void }) {
  const L = useLookups()
  const run = useRun()
  const shipments = useQuery({ queryKey: ['shipments', 'TruckLoading', 'open'], queryFn: () => api<ShipmentRow[]>('GET', '/shipments?type=TruckLoading') })
  const open = shipments.data?.filter((x) => x.shipment.status === 'Created') ?? []
  const save = async (values: Values) => {
    // Kada je izabran nalog, prevoznik i vozilo su sa njega.
    const row = open.find((x) => x.shipment.id === values.shipmentId)
    const body = { ...values, carrierId: row?.shipment.carrierId ?? values.carrierId, vehicleId: row?.shipment.vehicleId ?? values.vehicleId, scheduleId: slot.scheduleId, startUtc: slot.startUtc }
    if (await run(() => api('POST', '/appointments', body), t('Termin je zakazan.'))) onClose()
  }
  return (
    <Modal opened onClose={onClose} size={800} title={t('Termin {time}', { time: terminalDateTime(slot.startUtc, zone) })}>
      {shipments.data ? (
        <FieldForm
          initial={{}}
          submitLabel={t('Zakaži')}
          fields={[
            { k: 'shipmentId', label: t('Nalog'), hint: t('Prevoznik i vozilo se uzimaju sa naloga.'), type: 'select', wide: true, options: () => open.map((x) => [x.shipment.id!, `${x.shipment.number} · ${x.registration} · ${x.carrier}`]) },
            { k: 'carrierId', label: t('Prevoznik'), type: 'select', required: true, options: () => ofType(L, 'Carrier').map((c) => [c.id!, c.name ?? '']) },
            { k: 'vehicleId', label: t('Vozilo'), type: 'select', options: () => L.vehicles.map((v) => [v.id!, vehicleLabel(L, v)]) },
            { k: 'note', label: t('Napomena'), wide: true },
          ]}
          onSubmit={save}
        />
      ) : (
        <PageState queries={[shipments]} />
      )}
    </Modal>
  )
}

function ScheduleModal({ schedule, onClose }: { schedule: Partial<SlotSchedule>; onClose: () => void }) {
  const run = useRun()
  const save = async ({ from, to, days, ...values }: Values) => {
    const body = { ...values, startMinute: minutes(from), endMinute: minutes(to), days: String(days).split(', ').filter((d) => d !== 'None') }
    if (await run(() => api(schedule.id ? 'PUT' : 'POST', '/appointments/schedules' + (schedule.id ? '/' + schedule.id : ''), body), t('Sačuvano.'))) onClose()
  }
  return (
    <Modal opened onClose={onClose} size={800} title={t('Raspored')}>
      <FieldForm
        initial={{ ...schedule, from: clock(schedule.startMinute ?? 0), to: clock(schedule.endMinute ?? 0), days: (schedule.days ?? []).join(',') }}
        fields={[
          { k: 'name', label: t('Naziv') },
          { k: 'days', label: t('Dani'), type: 'multi', options: DAYS },
          { k: 'from', label: t('Od (hh:mm)') },
          { k: 'to', label: t('Do (hh:mm)') },
          { k: 'slotMinutes', label: t('Trajanje (min)'), type: 'number' },
          { k: 'capacity', label: t('Vozila po terminu'), type: 'number' },
          { k: 'active', label: t('Aktivan'), type: 'check' },
        ]}
        onSubmit={save}
      />
    </Modal>
  )
}
