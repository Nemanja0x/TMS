import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Modal } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm, type Field, type Option } from '../../components/FieldForm'
import type { Values } from '../../components/fields'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { dt, fmt } from '../../lib/format'
import { ofType, useLookups } from '../../lib/lookups'
import { ask, askNumber, Cancelled, confirmAction } from '../../lib/prompts'
import { terminalDateTime, useTerminal } from '../../lib/terminal'
import { useRun } from '../../lib/useRun'
import type { Unattended, UnattendedPlan } from './types'

const DAYS: Option[] = [['Monday', t('ponedeljak')], ['Tuesday', t('utorak')], ['Wednesday', t('sreda')], ['Thursday', t('četvrtak')], ['Friday', t('petak')], ['Saturday', t('subota')], ['Sunday', t('nedelja')]]
const clock = (minute: number) => `${String(Math.floor(minute / 60)).padStart(2, '0')}:${String(minute % 60).padStart(2, '0')}`
const minutes = (text: unknown) => {
  const match = /^(\d{1,2}):(\d{2})$/.exec(String(text ?? '').trim())
  return match ? Number(match[1]) * 60 + Number(match[2]) : -1
}

/** Kada terminal radi bez operatera, šta tada sme i ko je dežuran. */
export function UnattendedPage() {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const manage = can('unattended.manage')
  const stop = manage || can('queue.manage')
  const zone = useTerminal().data?.timeZone
  const [editing, setEditing] = useState<Values | null>(null)
  const state = useQuery({ queryKey: ['unattended'], queryFn: () => api<Unattended>('GET', '/unattended'), refetchInterval: 15_000 })
  const header = <PageHeader title={t('Rad bez posade')} />
  if (!state.data) return <>{header}<PageState queries={[state]} /></>
  const { plans, current, alerts } = state.data
  const fields: Field[] = [
    { k: 'name', label: t('Naziv') }, { k: 'active', label: t('Uključen'), type: 'check' },
    { k: 'days', label: t('Dani'), type: 'multi', list: true, options: DAYS, wide: true },
    { k: 'from', label: t('Početak (hh:mm)') }, { k: 'to', label: t('Kraj (hh:mm)'), hint: t('Kraj pre početka znači naredni dan.') },
    { k: 'stopBeforeEndMinutes', label: t('Bez novih odobravanja, minuta pre kraja'), type: 'number' }, { k: 'maxQuantityL15', label: t('Najveća količina po nalogu L15'), type: 'number' },
    { k: 'productIds', label: t('Dozvoljeni proizvodi'), type: 'multi', numbers: true, wide: true, options: L.products.map((p): Option => [p.id, p.name ?? '']) },
    { k: 'carrierIds', label: t('Dozvoljeni prevoznici'), type: 'multi', numbers: true, wide: true, options: ofType(L, 'Carrier').map((c): Option => [c.id, c.name ?? '']) },
    { k: 'requireAppointment', label: t('Obavezan termin'), type: 'check' }, { k: 'requirePin', label: t('Obavezan PIN vozača'), type: 'check' }, { k: 'requireSafety', label: t('Obavezna potvrda bezbednosnog obaveštenja'), type: 'check' }, { k: 'requireTruckCheck', label: t('Obavezan pregled cisterne'), type: 'check' },
    { k: 'dutyName', label: t('Dežurna osoba') }, { k: 'dutyPhone', label: t('Telefon dežurne osobe') }, { k: 'escalationName', label: t('Ako se ne javi: ime') }, { k: 'escalationPhone', label: t('Ako se ne javi: telefon') },
    { k: 'escalateAfterMinutes', label: t('Prosledi dalje posle minuta'), type: 'number' }, { k: 'stuckMinutes', label: t('Upozori kada vozilo stoji duže od minuta'), type: 'number' },
  ]
  const save = async ({ from, to, ...values }: Values) => {
    const body = { ...values, name: values.name ?? '', dutyName: values.dutyName ?? '', dutyPhone: values.dutyPhone ?? '', startMinute: minutes(from), endMinute: minutes(to) }
    if (await run(() => api(values.id ? 'PUT' : 'POST', '/unattended/plans' + (values.id ? `/${values.id as number}` : ''), body), t('Sačuvano.'))) setEditing(null)
  }
  const act = (p: UnattendedPlan, what: string, body: object = {}) => api('POST', `/unattended/plans/${p.id}/${what}`, { version: p.version, ...body })
  const halt = (p: UnattendedPlan) => run(async () => { const reason = await ask(t('Zašto se obustavljaju nova odobravanja?')); if (reason === null) throw new Cancelled(); return act(p, 'stop', { reason }) }, t('Nova odobravanja su obustavljena.'))
  const crew = (p: UnattendedPlan) => run(async () => act(p, 'crew', { minutes: (await askNumber(t('Koliko minuta je posada na terminalu? (0: odlazi)'), 60)) ?? 0 }), t('Sačuvano.'))
  const open = alerts.filter((a) => !a.takenUtc)
  return (
    <>
      {header}
      <div className="card">
        {current ? <p role="status"><Pill tone={current.stopping ? 'bad' : 'warn'}>{t('Terminal sada radi bez posade')}</Pill> {current.stopping ? t('Nova odobravanja su zaustavljena.') : t('Nova odobravanja do {stop}, kraj {end}.', { stop: terminalDateTime(current.stopUtc, zone), end: terminalDateTime(current.endUtc, zone) })}</p> : <p role="status"><Pill tone="ok">{t('Važi običan rad sa posadom')}</Pill></p>}
        <p className="muted">{t('Servis zaustavlja samo svoja odobravanja. Uzemljenje, prepunjavanje i hitno zaustavljanje ostaju u automatici terminala.')}</p>
      </div>
      {open.length > 0 && (
        <div className="card">
          <h2>{t('Upozorenja')}</h2>
          <ul className="attention">{open.map((a) => <li key={a.id}><Pill tone={a.escalatedUtc ? 'bad' : 'warn'}>{a.escalatedUtc ? t('prosleđeno dalje') : t('čeka dežurnog')}</Pill><div style={{ flex: 1 }}>{a.text}<span className="sub">{dt(a.raisedUtc)}</span></div>{stop && <ActionButton small primary onClick={() => run(() => api('POST', `/unattended/alerts/${a.id}/take`, { version: a.version }))}>{t('Preuzimam')}</ActionButton>}</li>)}</ul>
        </div>
      )}
      <div className="card">
        <h2>{t('Planovi')}</h2>
        <DataTable<UnattendedPlan>
          rows={plans}
          rowKey={(p) => p.id}
          rowClass={(p) => (p.active ? undefined : 'dim')}
          columns={[
            { title: t('Naziv'), render: (p) => <>{p.name} <Pill tone={p.active ? 'ok' : ''}>{p.active ? t('uključen') : t('isključen')}</Pill>{p.stoppedUtc && <span className="sub">{t('Obustavljeno: {reason}', { reason: p.stopReason ?? '' })}</span>}{p.crewUntilUtc && new Date(p.crewUntilUtc) > new Date() && <span className="sub">{t('Posada je tu do {time}', { time: terminalDateTime(p.crewUntilUtc, zone) })}</span>}</> },
            { title: t('Kada'), render: (p) => <>{clock(p.startMinute)} – {clock(p.endMinute)}<span className="sub">{DAYS.filter(([d]) => p.days.includes(String(d))).map(([, name]) => name).join(', ')}</span></> },
            { title: t('Najviše L15'), num: true, render: (p) => fmt(p.maxQuantityL15) },
            { title: t('Dežurna osoba'), render: (p) => <>{p.dutyName}<span className="sub">{p.dutyPhone}</span></> },
            {
              title: '',
              render: (p) => (
                <div className="row">
                  {stop && p.active && !p.stoppedUtc && <ActionButton small danger onClick={() => halt(p)}>{t('Obustavi')}</ActionButton>}
                  {manage && p.stoppedUtc && <ActionButton small onClick={() => run(() => act(p, 'resume'))}>{t('Nastavi')}</ActionButton>}
                  {manage && p.active && <ActionButton small onClick={() => crew(p)}>{t('Posada je tu')}</ActionButton>}
                  {manage && <ActionButton small onClick={() => setEditing({ ...p, from: clock(p.startMinute), to: clock(p.endMinute) })}>{t('Izmeni')}</ActionButton>}
                  {manage && <ActionButton small danger onClick={() => run(async () => { if (!(await confirmAction(t('Obrisati zapis?')))) throw new Cancelled(); return api('DELETE', `/unattended/plans/${p.id}`) }, t('Obrisano.'))}>{t('Obriši')}</ActionButton>}
                </div>
              ),
            },
          ]}
        />
        {manage && <Button mt={10} onClick={() => setEditing({ active: false, from: '22:00', to: '06:00', stopBeforeEndMinutes: 30, escalateAfterMinutes: 15, stuckMinutes: 60, requireAppointment: true, requirePin: true, requireSafety: true, requireTruckCheck: true })}>{t('+ Dodaj')}</Button>}
      </div>
      {editing && <Modal opened size={900} onClose={() => setEditing(null)} title={t('Plan rada bez posade')}><FieldForm fields={fields} initial={editing} onSubmit={save} /></Modal>}
    </>
  )
}
