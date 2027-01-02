import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { fmt } from '../../lib/format'
import { ask, Cancelled } from '../../lib/prompts'
import { terminalDateTime, useTerminal } from '../../lib/terminal'
import { useRun } from '../../lib/useRun'
import { between, isSilent, KIND, OPERATE, PRIORITY, span } from './labels'
import type { TankAlarm, TankEvent, TankFit, TankLive, TankWatchView } from './types'

export function LiveTab() {
  const view = useQuery({ queryKey: ['tank-watch'], queryFn: () => api<TankWatchView>('GET', '/tank-watch'), refetchInterval: 5000 })
  const [shelving, setShelving] = useState<TankAlarm | null>(null)
  if (!view.data) return <PageState queries={[view]} />
  const { events, tanks, fits, simulated, flood, newAlarms } = view.data
  const tight = fits.filter((f) => f.overL > 0)
  return (
    <div className="grid">
      {simulated && <p className="muted"><Pill tone="info">{t('simulacija')}</Pill> {t('Merenja dolaze iz simulacije, a ne sa pravih rezervoara.')}</p>}
      {flood && <p className="notice-line">{t('Mnogo alarma odjednom ({n}). Obaveštenja se sada šalju zbirno; krenite od prvog događaja.', { n: newAlarms })}</p>}
      <div className="card">
        <h2>{t('Alarmi')}</h2>
        {events.length === 0 ? <p className="muted">{t('Nijedan alarm ne traje i nijedan ne čeka potvrdu.')}</p> : (
          <ul className="attention">{events.map((e) => <EventItem key={e.key} event={e} onShelve={setShelving} />)}</ul>
        )}
        {events.length > 0 && <p className="muted">{t('Povezani alarmi su spojeni u jedan događaj. Uzrok je procena po pravilima, bez AI modela; odluka je vaša.')}</p>}
      </div>
      {tight.length > 0 && <Fits fits={tight} />}
      <div className="card">
        <h2>{t('Rezervoari')}</h2>
        <DataTable<TankLive>
          rows={tanks}
          rowKey={(x) => x.tankId}
          columns={[
            { title: t('Rezervoar'), render: (x) => <>{x.tank} {x.worst && <Pill tone={PRIORITY[x.worst][1]}>{t('alarm')}</Pill>}<span className="sub">{x.material}</span></> },
            { title: t('Izmereno, L'), num: true, render: (x) => <Volume tank={x} /> },
            { title: t('Protok, L/h'), num: true, render: (x) => <Flow tank={x} /> },
            { title: t('Do granice'), render: (x) => x.hoursToNext !== null && x.nextKind ? <>{span(x.hoursToNext * 60)}<span className="sub">{t('{kind}: {n} L', { kind: KIND[x.nextKind], n: fmt(x.nextLimitL) })}</span></> : x.hasLimits ? '–' : <span className="muted">{t('granice nisu unete')}</span> },
            { title: t('Do punog ili praznog'), render: (x) => x.hoursToFull !== null ? t('pun za {time}', { time: span(x.hoursToFull * 60) }) : x.hoursToEmpty !== null ? t('prazan za {time}', { time: span(x.hoursToEmpty * 60) }) : x.flowLph === 0 ? t('miruje') : t('ne zna se') },
            { title: t('U toku'), render: (x) => x.operations.join(', ') || '–' },
          ]}
        />
        <p className="muted">{t('Vreme važi samo ako protok ostane kakav je sada.')}</p>
      </div>
      {shelving && <ShelveModal alarm={shelving} onClose={() => setShelving(null)} />}
    </div>
  )
}

function Volume({ tank: x }: { tank: TankLive }) {
  const terminal = useTerminal()
  if (x.volumeL === null) return <>{t('ne zna se')}<span className="sub">{x.unknown}</span>{x.measuredUtc && <span className="sub">{t('poslednje {time}', { time: terminalDateTime(x.measuredUtc, terminal.data?.timeZone) })}</span>}</>
  return <>{fmt(x.volumeL)}<span className="sub">{t('{p} % od {n} L, {c} °C', { p: fmt((x.volumeL / x.capacityL) * 100), n: fmt(x.capacityL), c: fmt(x.temperatureC, 1) })}</span><span className="slot-fill"><i style={{ width: `${Math.min(100, (x.volumeL / x.capacityL) * 100)}%` }} /></span></>
}
function Flow({ tank: x }: { tank: TankLive }) {
  if (x.flowLph === null) return <>{t('ne zna se')}{x.flowUnknown && <span className="sub">{x.flowUnknown}</span>}</>
  return <>{x.flowLph > 0 ? '+' : ''}{fmt(x.flowLph)}</>
}

function EventItem({ event: e, onShelve }: { event: TankEvent; onShelve: (alarm: TankAlarm) => void }) {
  const { can } = useAuth()
  const run = useRun()
  const terminal = useTerminal()
  const zone = terminal.data?.timeZone
  const waiting = e.alarms.filter((a) => !a.ackUtc)
  const ack = async () => {
    const note = await ask(t('Šta je preduzeto (nije obavezno)'))
    if (note === null) throw new Cancelled()
    return api('POST', '/tank-watch/alarms/ack', { ids: waiting.map((a) => a.id), note })
  }
  return (
    <li>
      <Pill tone={e.shelved ? '' : PRIORITY[e.priority][1]}>{e.shelved ? t('utišan') : PRIORITY[e.priority][0]}</Pill>
      <div>
        <strong>{e.title}</strong>
        <span className="sub">{t('od {time}', { time: terminalDateTime(e.sinceUtc, zone) })}, {e.waiting ? t('čeka potvrdu {time}', { time: between(e.sinceUtc, null) }) : t('potvrđen')}</span>
        <p>{e.cause}</p>
        {e.checks.length > 0 && <p><strong>{t('Prvo proverite:')}</strong> {e.checks.join(' ')}</p>}
        <details>
          <summary>{t('Dokazi i alarmi ({n})', { n: e.alarms.length })}</summary>
          <ul>{e.evidence.map((x) => <li key={x}>{x}</li>)}</ul>
          <DataTable<TankAlarm>
            rows={e.alarms}
            rowKey={(a) => a.id}
            columns={[
              { title: t('Alarm'), render: (a) => <>{a.text}{a.repeats > 0 && <span className="sub">{t('vratio se {n} puta', { n: a.repeats })}</span>}</> },
              { title: t('Traje'), render: (a) => <>{between(a.raisedUtc, a.clearedUtc)}<span className="sub">{a.clearedUtc ? t('prestao') : t('traje')}</span></> },
              { title: t('Potvrda'), render: (a) => a.ackUtc ? <>{a.ackBy ?? '–'}, {terminalDateTime(a.ackUtc, zone)}<span className="sub">{a.ackNote}</span></> : t('čeka potvrdu') },
              { title: '', render: (a) => <Silence alarm={a} onShelve={onShelve} /> },
            ]}
          />
        </details>
        {can(OPERATE) && waiting.length > 0 && <div className="row"><ActionButton small primary onClick={() => run(ack, t('Alarm je potvrđen.'))}>{t('Potvrdi')}</ActionButton></div>}
      </div>
    </li>
  )
}

function Silence({ alarm: a, onShelve }: { alarm: TankAlarm; onShelve: (alarm: TankAlarm) => void }) {
  const { can } = useAuth()
  const run = useRun()
  const terminal = useTerminal()
  const silent = isSilent(a.shelvedUntilUtc)
  if (silent) return <>{t('utišan do {time}', { time: terminalDateTime(a.shelvedUntilUtc, terminal.data?.timeZone) })}<span className="sub">{a.shelvedBy}: {a.shelveReason}</span>{can(OPERATE) && <ActionButton small onClick={() => run(() => api('POST', `/tank-watch/alarms/${a.id}/unshelve`), t('Alarm je vraćen.'))}>{t('Vrati')}</ActionButton>}</>
  if (!can(OPERATE) || a.clearedUtc || a.kind === 'Critical') return null
  return <ActionButton small onClick={() => onShelve(a)}>{t('Utišaj')}</ActionButton>
}

function ShelveModal({ alarm, onClose }: { alarm: TankAlarm; onClose: () => void }) {
  const run = useRun()
  return (
    <Modal opened onClose={onClose} title={t('Utišaj alarm')}>
      <p>{alarm.text}</p>
      <p className="muted">{t('Alarm ostaje na spisku i u istoriji, ali do isteka roka ne šalje obaveštenja.')}</p>
      <FieldForm
        initial={{ minutes: 60, reason: '' }}
        fields={[{ k: 'minutes', label: t('Koliko minuta *'), type: 'number' }, { k: 'reason', label: t('Razlog *'), wide: true }]}
        submitLabel={t('Utišaj alarm')}
        onSubmit={async (values) => { if (await run(() => api('POST', `/tank-watch/alarms/${alarm.id}/shelve`, values), t('Alarm je utišan.'))) onClose() }}
      />
    </Modal>
  )
}

function Fits({ fits }: { fits: TankFit[] }) {
  const terminal = useTerminal()
  return (
    <div className="card">
      <h2>{t('Najavljeno, a ne staje')}</h2>
      <DataTable<TankFit>
        rows={fits}
        rowKey={(_, i) => i}
        columns={[
          { title: t('Rezervoar'), render: (f) => <>{f.tank ?? t('nije izabran')}{!f.tank && <span className="sub">{t('svi rezervoari za tu robu')}</span>}</> },
          { title: t('Prijem'), render: (f) => <>{f.operation} {f.running && <Pill tone="bad">{t('u toku')}</Pill>}<span className="sub">{terminalDateTime(f.whenUtc, terminal.data?.timeZone)}</span></> },
          { title: t('Najavljeno, L'), num: true, render: (f) => fmt(f.amountL) },
          { title: t('Slobodno do granice, L'), num: true, render: (f) => <>{fmt(f.freeL)}{f.fromBooks && <span className="sub">{t('po knjigama, merenja nema')}</span>}</> },
          { title: t('Višak, L'), num: true, render: (f) => <>{fmt(f.overL)}{f.together && <span className="sub">{t('zajedno sa ranijim prijemima')}</span>}</> },
        ]}
      />
      <p className="muted">{t('Izdavanja do prijema se ne računaju, a najavljena količina je uglavnom na 15 °C, pa je poređenje približno.')}</p>
    </div>
  )
}
