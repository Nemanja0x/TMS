import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { api } from '../../api/client'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { t } from '../../i18n'
import { fmt } from '../../lib/format'
import { planDay } from './dates'
import type { Accuracy } from './types'

const percent = (v: number | null) => (v == null ? '–' : `${fmt(v, 1)} %`)

/** Koliko su ranije prognoze bile tačne. Proba unazad je odvojena od prognoza koje su zaista napravljene unapred. */
export function AccuracyTab() {
  const query = useQuery({ queryKey: ['planning', 'accuracy'], queryFn: () => api<Accuracy>('GET', '/planning/accuracy') })
  const [picked, setPicked] = useState<number | null>(null)
  if (!query.data) return <PageState queries={[query]} />
  const { goods, days } = query.data
  if (goods.length === 0) return <div className="card empty">{t('Još nema prognoza koje mogu da se uporede sa stvarnom otpremom.')}</div>
  const id = picked ?? goods[0].materialId
  return (
    <>
      <div className="card">
        <p className="muted">{t('Svaka prognoza se čuva i poredi sa otpremom kada dan prođe. Proba unazad je isti račun pušten nad prošlim danima, samo sa podacima koji su tada postojali.')}</p>
        <DataTable rows={goods} rowKey={(g) => `${g.materialId}:${g.daysAhead}`} rowClass={(g) => (g.materialId === id ? 'selected' : undefined)} columns={[
          { title: t('Roba'), render: (g) => <button type="button" className="link" onClick={() => setPicked(g.materialId)}>{g.name}</button> },
          { title: t('Dana unapred'), num: true, render: (g) => g.daysAhead },
          { title: t('Prosečna greška'), num: true, render: (g) => <>{percent(g.errorPercent)}<span className="sub">{fmt(g.averageErrorL)} L</span></> },
          { title: t('Stalno odstupanje'), num: true, render: (g) => <>{percent(g.biasPercent)}{g.biasPercent != null && Math.abs(g.biasPercent) >= 5 && <span className="sub">{g.biasPercent > 0 ? t('prognoza je veća od stvarne') : t('prognoza je manja od stvarne')}</span>}</> },
          { title: t('U rasponu'), num: true, render: (g) => percent(g.inRangePercent) },
          { title: t('Poređenja'), num: true, render: (g) => <>{g.count}{g.trials > 0 && <span className="sub">{t('proba unazad: {n}', { n: g.trials })}</span>}</> },
        ]} />
      </div>
      <div className="card">
        <h2>{t('{name}: prognoza od dan ranije i stvarna otprema', { name: goods.find((g) => g.materialId === id)?.name ?? '' })}</h2>
        <DataTable rows={[...(days[id] ?? [])].reverse()} rowKey={(d) => d.day} columns={[
          { title: t('Dan'), render: (d) => <>{planDay(d.day)}{d.trial && <span className="sub">{t('proba unazad')}</span>}</> },
          { title: t('Prognoza L'), num: true, render: (d) => <>{fmt(d.expectedL)}<span className="sub">{fmt(d.lowL)} – {fmt(d.highL)}</span></> },
          { title: t('Stvarno L'), num: true, render: (d) => fmt(d.actualL) },
          { title: t('Greška'), num: true, render: (d) => (d.actualL > 0 ? percent(((d.expectedL - d.actualL) / d.actualL) * 100) : '–') },
        ]} />
      </div>
    </>
  )
}
