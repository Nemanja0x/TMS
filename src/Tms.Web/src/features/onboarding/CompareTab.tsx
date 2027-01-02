import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Checkbox, TextInput } from '@mantine/core'
import { Link } from 'react-router'
import { api } from '../../api/client'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { fmt, type Tone } from '../../lib/format'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import type { CompareRow, CompareTotal, Comparison } from './types'

const STATE: Record<CompareRow['state'], [string, Tone]> = { Match: [t('slaže se'), 'ok'], Explained: [t('objašnjeno'), 'info'], Open: [t('otvoreno'), 'bad'] }
const DIRECTION: Record<CompareRow['direction'], string> = { Dispatch: t('izdavanje'), Receipt: t('prijem') }
const day = (d: Date) => d.toISOString().slice(0, 10)
const show = (d: string) => d.split('-').toReversed().join('.') + '.'

/** Promet starog sistema i TMS-a, jedan pored drugog, dok oba rade. */
export function CompareTab() {
  const run = useRun()
  const [to, setTo] = useState(() => day(new Date()))
  const [from, setFrom] = useState(() => day(new Date(Date.now() - 6 * 86400000)))
  const [tolerance, setTolerance] = useState('0.1')
  const [openOnly, setOpenOnly] = useState(true)
  const q = useQuery({ queryKey: ['setup', 'compare', from, to, tolerance], queryFn: () => api<Comparison>('GET', `/setup/compare?from=${from}&to=${to}&tolerance=${tolerance || 0}`), enabled: !!from && !!to })
  const clear = (d: string) =>
    run(async () => {
      if (!(await confirmAction(t('Obrisati uvezen promet starog sistema za {day}? Podaci TMS-a se ne menjaju.', { day: show(d) })))) throw new Cancelled()
      return api('DELETE', `/setup/legacy/${d}`)
    }, t('Obrisano.'))
  return (
    <>
      <div className="card">
        <div className="row" style={{ alignItems: 'flex-end' }}>
          <TextInput type="date" label={t('Od')} value={from} onChange={(e) => setFrom(e.currentTarget.value)} />
          <TextInput type="date" label={t('Do (uključivo)')} value={to} onChange={(e) => setTo(e.currentTarget.value)} />
          <TextInput type="number" step="0.05" min="0" max="5" label={t('Dozvoljena razlika, %')} value={tolerance} onChange={(e) => setTolerance(e.currentTarget.value)} />
          <Link to="/postavljanje/tabele?vrsta=movements">{t('Uvezi promet starog sistema')}</Link>
        </div>
        {q.data && q.data.legacyRows === 0 && <p className="notice-line" style={{ marginTop: 12 }}>{t('Za ovaj period nije uvezen promet starog sistema, pa nema sa čim da se poredi.')}</p>}
      </div>
      {!q.data ? (
        <PageState queries={[q]} />
      ) : (
        q.data.legacyRows > 0 && (
          <>
            <div className="card">
              <p><Pill tone="ok">{t('slaže se {n}', { n: q.data.matched })}</Pill> <Pill tone="info">{t('objašnjeno {n}', { n: q.data.explained })}</Pill> <Pill tone={q.data.open > 0 ? 'bad' : ''}>{t('otvoreno {n}', { n: q.data.open })}</Pill></p>
              <DataTable<CompareTotal>
                rows={q.data.totals}
                rowKey={(r) => r.day + r.goods + r.direction}
                columns={[
                  { title: t('Dan'), render: (r) => show(r.day) },
                  { title: t('Roba'), render: (r) => <>{r.goods} <span className="sub">{DIRECTION[r.direction]}</span></> },
                  { title: t('Stari sistem, L'), num: true, render: (r) => fmt(r.legacyL) },
                  { title: t('TMS L15'), num: true, render: (r) => fmt(r.tmsL15) },
                  { title: t('Razlika L'), num: true, render: (r) => fmt(r.difference) },
                  { title: t('Otvoreno'), num: true, render: (r) => (r.open > 0 ? <Pill tone="bad">{r.open}</Pill> : '') },
                ]}
              />
            </div>
            <div className="card">
              <div className="row spread"><h2>{t('Po nalogu')}</h2><Checkbox label={t('Samo otvorene razlike')} checked={openOnly} onChange={(e) => setOpenOnly(e.currentTarget.checked)} /></div>
              <DataTable<CompareRow>
                rows={q.data.rows.filter((r) => !openOnly || r.state === 'Open')}
                rowKey={(r, i) => `${r.day}${r.number}${i}`}
                columns={[
                  { title: t('Dan'), render: (r) => show(r.day) },
                  { title: t('Nalog'), render: (r) => (r.shipmentId ? <Link to={`/nalozi/${r.shipmentId}`}>{r.number}</Link> : r.number) },
                  { title: t('Roba'), render: (r) => r.goods },
                  { title: t('Stari sistem, L'), num: true, render: (r) => fmt(r.legacyL) },
                  { title: t('TMS L15'), num: true, render: (r) => fmt(r.tmsL15) },
                  { title: t('Razlika L'), num: true, render: (r) => fmt(r.difference) },
                  { title: t('Objašnjenje'), render: (r) => <><Pill tone={STATE[r.state][1]}>{STATE[r.state][0]}</Pill> {r.explanation}</> },
                ]}
              />
              <div className="row pad">{[...new Set(q.data.totals.filter((x) => x.legacyL > 0).map((x) => x.day))].slice(0, 10).map((d) => <ActionButton key={d} small danger onClick={() => clear(d)}>{t('Obriši uvoz za {day}', { day: show(d) })}</ActionButton>)}</div>
            </div>
          </>
        )
      )}
    </>
  )
}
