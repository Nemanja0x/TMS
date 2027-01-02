import { useState } from 'react'
import { DataTable } from '../../components/DataTable'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { fmt } from '../../lib/format'
import { planDay, usePlanTime } from './dates'
import type { PlanGoods, PlanResult } from './types'

/** Stanje po robi unapred; za izabranu robu prognoza po danima i kako je nastala. */
export function GoodsTab({ plan }: { plan: PlanResult }) {
  const time = usePlanTime()
  const [picked, setPicked] = useState<number | null>(null)
  const first = plan.goods.find((g) => g.outUtc || g.lowUtc) ?? plan.goods[0]
  const goods = plan.goods.find((g) => g.materialId === picked) ?? first
  return (
    <>
      <div className="card">
        <DataTable<PlanGoods>
          rows={plan.goods}
          rowKey={(g) => g.materialId}
          rowClass={(g) => (g.materialId === goods?.materialId ? 'selected' : undefined)}
          columns={[
            { title: t('Roba'), render: (g) => <><button type="button" className="link" onClick={() => setPicked(g.materialId)}>{g.name}</button>{g.basis === 'None' && <span className="sub">{t('istorije nema dovoljno')}</span>}</> },
            { title: t('Zaliha L15'), num: true, render: (g) => <>{fmt(g.stockL)}{g.notReleasedL > 0 && <span className="sub">{t('nije puštena: {l}', { l: fmt(g.notReleasedL) })}</span>}</> },
            { title: t('Sledećih 7 dana, L'), num: true, render: (g) => { const week = g.days.slice(0, 7); return <>{fmt(week.reduce((s, d) => s + d.expected, 0))}<span className="sub">{t('po danu {low} – {high}', { low: fmt(Math.min(...week.map((d) => d.low))), high: fmt(Math.max(...week.map((d) => d.high))) })}</span></> } },
            { title: t('Kada robe nestaje'), render: (g) => g.outUtc ? <><Pill tone="bad">{time(g.outUtc)}</Pill>{g.earliestOutUtc && <span className="sub">{t('uz najveću potražnju {time}', { time: time(g.earliestOutUtc) })}</span>}</> : g.lowUtc ? <><Pill tone="warn">{t('malo')}</Pill><span className="sub">{t('ispod sigurnosne od {time}', { time: time(g.lowUtc) })}</span></> : <Pill tone="ok">{t('ima do kraja plana')}</Pill> },
            { title: t('Naručiti najkasnije'), render: (g) => !g.order ? '–' : <>{g.order.latestDay ? planDay(g.order.latestDay) : t('upišite rok isporuke')}{g.order.late && <> <Pill tone="bad">{t('kasni')}</Pill></>}{g.order.quantityL > 0 && <span className="sub">{fmt(g.order.quantityL)} L</span>}</> },
            { title: t('Sledeći prijem'), render: (g) => !g.nextArrival ? '–' : <>{g.nextArrival.label}<span className="sub">{time(g.nextArrival.atUtc)}, {fmt(g.nextArrival.quantityL)} L</span>{g.nextArrival.missingRoomL > 0 && <><Pill tone="bad">{t('nema mesta za {l} L', { l: fmt(g.nextArrival.missingRoomL) })}</Pill><span className="sub">{g.nextArrival.roomFromUtc ? t('mesta ima od {time}', { time: time(g.nextArrival.roomFromUtc) }) : t('mesta nema do kraja plana')}</span></>}</> },
          ]}
        />
      </div>
      {goods && <GoodsDetail goods={goods} />}
    </>
  )
}

function GoodsDetail({ goods }: { goods: PlanGoods }) {
  return (
    <div className="card">
      <h2>{goods.name}</h2>
      <Chart goods={goods} />
      <h3>{t('Kako je prognoza nastala')}</h3>
      <ul>{goods.explanation.map((text) => <li key={text}>{text}</li>)}</ul>
      {goods.order && <><h3>{t('Predlog porudžbine')}</h3><ul>{goods.order.reasons.map((text) => <li key={text}>{text}</li>)}</ul></>}
      <DataTable
        rows={goods.days}
        rowKey={(d) => d.day}
        columns={[
          { title: t('Dan'), render: (d) => planDay(d.day) },
          { title: t('Očekivana otprema L'), num: true, render: (d) => fmt(d.expected) },
          { title: t('Raspon L'), num: true, render: (d) => `${fmt(d.low)} – ${fmt(d.high)}` },
          { title: t('Zakazano i naručeno L'), num: true, render: (d) => fmt(d.known) },
          { title: t('Prijem L'), num: true, render: (d) => fmt(d.inL) },
          { title: t('Zaliha na kraju dana L'), num: true, render: (d) => <span className={d.closeL < goods.safetyL ? 'bad' : undefined}>{fmt(d.closeL)}</span> },
          { title: t('Uz najveću potražnju L'), num: true, render: (d) => fmt(d.highDemandCloseL) },
        ]}
      />
    </div>
  )
}

/** Stubići su očekivana otprema, crta preko njih raspon, a linija zaliha na kraju dana u odnosu na mesto u rezervoarima. */
function Chart({ goods }: { goods: PlanGoods }) {
  const step = 760 / goods.days.length
  const top = Math.max(1, ...goods.days.map((d) => d.high), ...goods.days.map((d) => d.known))
  const room = Math.max(1, goods.capacityL, ...goods.days.map((d) => d.closeL))
  const y = (v: number) => 130 - (v / top) * 120
  const level = (v: number) => 260 - (v / room) * 110
  return (
    <svg viewBox="0 0 760 290" width="100%" role="img" aria-label={t('Otprema i zaliha po danima')}>
      <text x="0" y="9" fontSize="10" fill="currentColor" opacity="0.7">{t('Otprema, do {l} L', { l: fmt(top) })}</text>
      <text x="0" y="146" fontSize="10" fill="currentColor" opacity="0.7">{t('Zaliha na kraju dana, mesta {l} L; isprekidano je sigurnosna', { l: fmt(goods.capacityL) })}</text>
      {goods.days.map((d, i) => (
        <g key={d.day}>
          <title>{`${planDay(d.day)}: ${fmt(d.expected)} L (${fmt(d.low)} – ${fmt(d.high)})`}</title>
          <rect x={i * step + step * 0.2} width={step * 0.6} y={y(d.expected)} height={130 - y(d.expected)} fill="var(--pri)" fillOpacity="0.55" />
          <line x1={i * step + step / 2} x2={i * step + step / 2} y1={y(d.high)} y2={y(d.low)} stroke="currentColor" strokeWidth="1.5" />
          <text x={i * step + step / 2} y="282" fontSize="9" textAnchor="middle" fill="currentColor" opacity="0.7">{d.day.slice(8)}.{d.day.slice(5, 7)}.</text>
        </g>
      ))}
      <line x1="0" x2="760" y1="260" y2="260" stroke="currentColor" strokeOpacity="0.35" />
      <line x1="0" x2="760" y1={level(goods.safetyL)} y2={level(goods.safetyL)} stroke="var(--bad)" strokeDasharray="5 4" />
      <polyline fill="none" stroke="var(--pri)" strokeWidth="2" points={goods.days.map((d, i) => `${i * step + step / 2},${level(d.closeL)}`).join(' ')} />
    </svg>
  )
}
