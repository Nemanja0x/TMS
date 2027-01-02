import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { NativeSelect, TextInput } from '@mantine/core'
import { api } from '../../api/client'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { useLookups } from '../../lib/lookups'
import { terminalDateTime, terminalDay, useTerminal } from '../../lib/terminal'
import { between, KIND, PRIORITY, span } from './labels'
import type { AlarmMonth, TankAlarm } from './types'

export function HistoryTab() {
  const L = useLookups()
  const terminal = useTerminal()
  const zone = terminal.data?.timeZone
  const [chosen, setMonth] = useState('')
  const [tankId, setTank] = useState('')
  const month = chosen || terminalDay(zone).slice(0, 7)
  const summary = useQuery({ queryKey: ['tank-watch', 'month', month], queryFn: () => api<AlarmMonth>('GET', `/tank-watch/month?month=${month}`) })
  const list = useQuery({ queryKey: ['tank-watch', 'alarms', tankId], queryFn: () => api<TankAlarm[]>('GET', `/tank-watch/alarms${tankId ? `?tankId=${tankId}` : ''}`) })
  const s = summary.data
  return (
    <div className="grid">
      <div className="card">
        <div className="row"><h2>{t('Mesečni pregled')}</h2><TextInput type="month" aria-label={t('Mesec')} value={month} onChange={(e) => e.currentTarget.value && setMonth(e.currentTarget.value)} /></div>
        {!s ? <PageState queries={[summary]} /> : s.count === 0 ? <p className="muted">{t('U ovom mesecu nije bilo alarma.')}</p> : (
          <>
            <p>{t('Alarma: {n}, bez potvrde: {w}, utišanih: {s}.', { n: s.count, w: s.waiting, s: s.shelved })}</p>
            <p>{t('Do potvrde prosečno {avg}, najduže {max}. Alarm traje prosečno {active}.', { avg: span(s.averageAckMinutes ?? 0), max: span(s.longestAckMinutes ?? 0), active: span(s.averageActiveMinutes ?? 0) })}</p>
            <h3>{t('Najčešći')}</h3>
            <DataTable rows={s.mostFrequent} rowKey={(x) => `${x.tankId} ${x.kind}`} columns={[{ title: t('Rezervoar'), render: (x) => x.tank }, { title: t('Alarm'), render: (x) => KIND[x.kind] }, { title: t('Puta'), num: true, render: (x) => x.count }]} />
            <p className="muted">{t('Alarm koji se stalno vraća obično traži popravku ili drugačiju granicu, a ne još jednu potvrdu.')}</p>
          </>
        )}
      </div>
      <div className="card">
        <div className="row"><h2>{t('Svi alarmi')}</h2><NativeSelect aria-label={t('Rezervoar')} value={tankId} onChange={(e) => setTank(e.currentTarget.value)} data={[{ value: '', label: t('Svi rezervoari') }, ...L.tanks.map((x) => ({ value: String(x.id), label: x.name }))]} /></div>
        {!list.data ? <PageState queries={[list]} /> : (
          <DataTable<TankAlarm>
            rows={list.data}
            rowKey={(a) => a.id}
            columns={[
              { title: t('Nastao'), render: (a) => terminalDateTime(a.raisedUtc, zone) },
              { title: t('Alarm'), render: (a) => <>{a.text}{a.repeats > 0 && <span className="sub">{t('vratio se {n} puta', { n: a.repeats })}</span>}</> },
              { title: t('Prioritet'), render: (a) => <Pill tone={PRIORITY[a.priority][1]}>{PRIORITY[a.priority][0]}</Pill> },
              { title: t('Traje'), render: (a) => <>{between(a.raisedUtc, a.clearedUtc)}<span className="sub">{a.clearedUtc ? t('prestao') : t('traje')}</span></> },
              { title: t('Do potvrde'), render: (a) => a.ackUtc ? <>{between(a.raisedUtc, a.ackUtc)}<span className="sub">{[a.ackBy, a.ackNote].filter(Boolean).join(': ')}</span></> : t('čeka potvrdu') },
              { title: t('Utišavanje'), render: (a) => a.shelveReason ? <>{a.shelveReason}<span className="sub">{a.shelvedBy}, {t('do {time}', { time: terminalDateTime(a.shelvedUntilUtc, zone) })}</span></> : '–' },
            ]}
          />
        )}
      </div>
    </div>
  )
}
