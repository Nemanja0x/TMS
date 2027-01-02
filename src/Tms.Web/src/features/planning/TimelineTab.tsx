import { useState, type ReactNode } from 'react'
import { Link } from 'react-router'
import { NativeSelect } from '@mantine/core'
import { DataTable } from '../../components/DataTable'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { fmt } from '../../lib/format'
import { planDay, usePlanTime } from './dates'
import type { PlanClosure, PlanIssue, PlanMove, PlanResult } from './types'

const HOUR = 3600000

/** Brodovi, cevovod, vozovi, kamioni i prepumpavanja na istoj liniji, pa zauzetost rezervoara po danima. */
export function TimelineTab({ plan }: { plan: PlanResult }) {
  const time = usePlanTime()
  const [span, setSpan] = useState(7)
  const days = plan.days.slice(0, span)
  const from = new Date(plan.nowUtc).getTime()
  const to = from + days.length * 24 * HOUR
  const lanes = [...new Map(plan.moves.map((m) => [`${m.source} ${m.lane}`, m.lane]))]
  const place = (start: string, end: string) => {
    const a = Math.max(from, new Date(start).getTime()), b = Math.min(to, new Date(end).getTime())
    return b <= a ? null : { left: `${((a - from) / (to - from)) * 100}%`, width: `${Math.max(0.6, ((b - a) / (to - from)) * 100)}%` }
  }
  const goods = (id: number) => plan.goods.find((g) => g.materialId === id)?.name ?? ''
  const tanks = plan.tanks.filter((k) => k.closeL.some((v) => v > 0))
  return (
    <>
      <div className="card">
        <div className="row">
          <NativeSelect label={t('Prikaži')} value={span} onChange={(e) => setSpan(Number(e.currentTarget.value))} data={[3, 7, 14, plan.days.length].filter((n, i, all) => n <= plan.days.length && all.indexOf(n) === i).map((n) => ({ value: String(n), label: t('{n} dana', { n }) }))} />
          <span className="muted">{t('Crveno sa znakom ! je sudar. Linija počinje od trenutka računa.')}</span>
        </div>
        <Row label=""><div style={{ display: 'flex' }}>{days.map((d, i) => <span key={d} className="muted" style={{ flex: 1, fontSize: 12, borderLeft: '1px solid var(--line)', paddingLeft: 4 }}>{t('+{n} d', { n: i })}</span>)}</div></Row>
        {lanes.map(([key, lane]) => (
          <Row key={key} label={lane}>
            <Track moves={plan.moves.filter((m) => `${m.source} ${m.lane}` === key)} place={place} title={(m) => `${m.label}: ${goods(m.materialId)}, ${fmt(m.quantityL)} L, ${time(m.startUtc)} – ${time(m.endUtc)}`} />
          </Row>
        ))}
        {[...new Set(plan.closures.map((c) => c.place))].map((name) => (
          <Row key={`z ${name}`} label={t('{name}, zatvoreno', { name })}>
            <Closed items={plan.closures.filter((c) => c.place === name)} place={place} title={(c) => `${c.label}: ${time(c.fromUtc)} – ${time(c.toUtc)}`} />
          </Row>
        ))}
        {plan.slots.length > 0 && (
          <Row label={t('Termini kamiona')}>
            <div style={{ position: 'relative', height: 26 }}>
              {plan.slots.map((s) => { const at = place(s.startUtc, s.endUtc); return at && <span key={s.startUtc} title={t('{time}: {n} vozila, a mesta ima za {capacity}', { time: time(s.startUtc), n: s.vehicles, capacity: fmt(s.capacity) })} style={{ ...bar(s.conflict), ...at }}>{s.conflict && '!'}{s.vehicles}</span> })}
            </div>
          </Row>
        )}
      </div>
      <div className="card">
        <h2>{t('Zauzetost rezervoara na kraju dana')}</h2>
        <div className="scroll">
          <table className="data">
            <thead><tr><th>{t('Rezervoar')}</th>{days.map((d) => <th key={d} className="num">{planDay(d)}</th>)}</tr></thead>
            <tbody>{tanks.map((k) => (
              <tr key={k.tankId}><td>{k.name}<span className="sub">{goods(k.materialId)}{k.active && ` · ${t('iz njega se toči')}`}{!k.inService && ` · ${t('van upotrebe')}`}</span></td>
                {days.map((d, i) => { const share = k.capacityL > 0 ? (k.closeL[i] / k.capacityL) * 100 : 0; return <td key={d} className="num" title={`${fmt(k.closeL[i])} L`} style={{ background: `color-mix(in srgb, var(--pri) ${Math.round(Math.min(100, share) * 0.35)}%, transparent)` }}>{fmt(share)} %</td> })}</tr>
            ))}</tbody>
          </table>
        </div>
      </div>
      <div className="card">
        <h2>{t('Sudari u planu')}</h2>
        <Issues issues={plan.issues} empty={t('Plan nema sudara.')} />
      </div>
      <div className="card">
        <h2>{t('Vozila po danima')}</h2>
        <DataTable rows={plan.load} rowKey={(l) => l.day} columns={[
          { title: t('Dan'), render: (l) => planDay(l.day) },
          { title: t('Očekivano vozila'), num: true, render: (l) => (l.vehicles > 0 ? fmt(l.vehicles) : '–') },
          { title: t('Ostrva mogu da prime'), num: true, render: (l) => fmt(Math.floor(l.capacity)) },
          { title: t('Opterećenje'), num: true, render: (l) => l.capacity > 0 && l.vehicles > 0 ? <Pill tone={l.vehicles > l.capacity ? 'bad' : ''}>{fmt((l.vehicles / l.capacity) * 100)} %</Pill> : '–' },
        ]} />
      </div>
    </>
  )
}

export function Issues({ issues, empty }: { issues: PlanIssue[]; empty: string }) {
  const time = usePlanTime()
  if (issues.length === 0) return <p className="muted">{empty}</p>
  return (
    <DataTable<PlanIssue> rows={issues} rowKey={(i) => i.key} columns={[
      { title: t('Kada'), render: (i) => time(i.atUtc) },
      { title: t('Šta se dešava'), render: (i) => i.text },
      { title: t('Šta može da se uradi'), render: (i) => i.advice },
      { title: '', render: (i) => <Link to={i.route}>{t('Otvori')}</Link> },
    ]} />
  )
}

const bar = (conflict: boolean) => ({ position: 'absolute', height: 22, top: 2, padding: '0 5px', fontSize: 12, lineHeight: '22px', borderRadius: 6, overflow: 'hidden', whiteSpace: 'nowrap', textOverflow: 'ellipsis', background: conflict ? 'var(--bad-bg)' : 'var(--pri-bg)', color: conflict ? 'var(--bad)' : 'var(--pri)', border: '1px solid currentColor' }) as const

const Row = ({ label, children }: { label: string; children: ReactNode }) => (
  <div style={{ display: 'grid', gridTemplateColumns: '180px 1fr', alignItems: 'center', borderBottom: '1px solid var(--line)' }}><span>{label}</span><div>{children}</div></div>
)

/** Radovi po dozvoli i mešanja na jednom mestu: dok traju, iz njega se ne toči. */
function Closed({ items, place, title }: { items: PlanClosure[]; place: (a: string, b: string) => { left: string; width: string } | null; title: (c: PlanClosure) => string }) {
  return (
    <div style={{ position: 'relative', height: items.length * 26 }}>
      {items.map((c, i) => { const at = place(c.fromUtc, c.toUtc); return at && <Link key={c.key} to={c.route} title={title(c)} style={{ ...bar(c.conflict), ...at, top: 2 + i * 26, textDecoration: 'none' }}>{c.conflict && '! '}{c.label}</Link> })}
    </div>
  )
}

/** Pretovari koji se preklapaju idu jedan ispod drugog, da se nijedan ne sakrije. */
function Track({ moves, place, title }: { moves: PlanMove[]; place: (a: string, b: string) => { left: string; width: string } | null; title: (m: PlanMove) => string }) {
  const ends: string[] = []
  const rows = moves.map((m) => { const free = ends.findIndex((e) => e <= m.startUtc); const row = free < 0 ? ends.length : free; ends[row] = m.endUtc; return row })
  return (
    <div style={{ position: 'relative', height: Math.max(1, ends.length) * 26 }}>
      {moves.map((m, i) => { const at = place(m.startUtc, m.endUtc); return at && <Link key={m.key} to={m.route} title={title(m)} style={{ ...bar(m.conflict), ...at, top: 2 + rows[i] * 26, textDecoration: 'none' }}>{m.conflict && '! '}{m.direction === 'Dispatch' ? '↑ ' : '↓ '}{m.label}</Link> })}
    </div>
  )
}
