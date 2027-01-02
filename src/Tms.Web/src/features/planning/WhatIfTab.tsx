import { useState } from 'react'
import { api } from '../../api/client'
import { DataTable } from '../../components/DataTable'
import { FieldForm, type Option } from '../../components/FieldForm'
import { t } from '../../i18n'
import { fmt } from '../../lib/format'
import { notifyError } from '../../lib/notify'
import { planDay, usePlanTime } from './dates'
import { Issues } from './TimelineTab'
import type { Board, GoodsChange, PlanResult, WhatIf } from './types'

/** Račun nad kopijom: poredi sadašnji plan sa onim koji bi nastao, a ne menja nijedan podatak. */
export function WhatIfTab({ plan, board }: { plan: PlanResult; board: Board }) {
  const time = usePlanTime()
  const [result, setResult] = useState<WhatIf | null>(null)
  const moves: Option[] = [...new Map(plan.moves.filter((m) => m.source !== 'Transfer').map((m) => [`${m.source}:${m.sourceId}`, `${m.label}, ${time(m.startUtc)}`]))]
  const places = (list: { id: number; name: string }[]): Option[] => list.map((p) => [p.id, p.name])
  const count = async (v: Record<string, unknown>) => {
    const [source, id] = String(v.move ?? '').split(':')
    try {
      setResult(await api<WhatIf>('POST', '/planning/what-if', { delays: id ? [{ source, sourceId: Number(id), hours: v.hours }] : [], tanksOut: v.tanks, armsOut: v.arms, baysOut: v.bays, demandPercent: v.demand }))
    } catch (error) {
      notifyError(error)
    }
  }
  const change = (before: string, after: string) => (before === after ? before : `${before} → ${after}`)
  const d = result?.difference
  return (
    <>
      <div className="card">
        <p className="muted">{t('Račun nad kopijom podataka. Ništa se ne upisuje i nijedan nalog, termin ni rezervoar se ne menja.')}</p>
        <FieldForm
          initial={{ hours: 0, demand: 0 }}
          submitLabel={t('Izračunaj')}
          onSubmit={count}
          fields={[
            { k: 'move', label: t('Brod, serija, kompozicija ili mešanje'), type: 'select', raw: true, options: () => moves },
            { k: 'hours', label: t('Kasni, sati (minus: dolazi ranije)'), type: 'number' },
            { k: 'demand', label: t('Potražnja, promena u %'), type: 'number' },
            { k: 'tanks', label: t('Rezervoari van upotrebe'), type: 'multi', options: places(plan.tanks.filter((k) => k.inService).map((k) => ({ id: k.tankId, name: k.name }))), numbers: true },
            { k: 'arms', label: t('Ruke u kvaru'), type: 'multi', options: places(board.arms), numbers: true },
            { k: 'bays', label: t('Ostrva u kvaru'), type: 'multi', options: places(board.bays), numbers: true },
          ]}
        />
      </div>
      {d && (
        <div className="card">
          <h2>{t('U odnosu na sadašnji plan')}</h2>
          {d.goods.length + d.added.length + d.removed.length === 0 && <p>{t('Plan se ne menja.')}</p>}
          {d.peakLoadBefore != null && d.peakLoadBefore !== d.peakLoadAfter && <p>{t('Najveće opterećenje ostrva: {before} % → {after}', { before: d.peakLoadBefore, after: d.peakLoadAfter == null ? t('nijedno ostrvo ne radi') : `${d.peakLoadAfter} %` })}</p>}
          {d.goods.length > 0 && (
            <DataTable<GoodsChange> rows={d.goods} rowKey={(g) => g.materialId} columns={[
              { title: t('Roba'), render: (g) => g.name },
              { title: t('Kada robe nestaje'), render: (g) => change(time(g.outBefore), time(g.outAfter)) },
              { title: t('Ispod sigurnosne zalihe'), render: (g) => change(time(g.lowBefore), time(g.lowAfter)) },
              { title: t('Naručiti najkasnije'), render: (g) => change(planDay(g.orderBefore), planDay(g.orderAfter)) },
              { title: t('Najmanja zaliha L'), num: true, render: (g) => change(fmt(g.lowestBeforeL), fmt(g.lowestAfterL)) },
            ]} />
          )}
          <h3>{t('Novi sudari')}</h3>
          <Issues issues={d.added} empty={t('Nema novih sudara.')} />
          <h3>{t('Sudari kojih više nema')}</h3>
          <Issues issues={d.removed} empty={t('Svi dosadašnji sudari ostaju.')} />
        </div>
      )}
    </>
  )
}
