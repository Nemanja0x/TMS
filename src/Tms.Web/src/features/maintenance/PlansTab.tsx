import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal, Textarea } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { day } from '../../lib/compliance'
import { dt, fmt } from '../../lib/format'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { lines, MANAGE, PLAN } from './labels'
import type { AssetView, MaintenancePlan, PlanView, WorkOrderResult } from './types'

/** Redovni pregledi: šta kasni, šta uskoro dolazi i zašto. */
export function PlansTab() {
  const run = useRun()
  const { can } = useAuth()
  const [editing, setEditing] = useState<Partial<MaintenancePlan> | null>(null)
  const plans = useQuery({ queryKey: ['maintenance', 'plans'], queryFn: () => api<PlanView[]>('GET', '/maintenance/plans') })
  const remove = async (p: MaintenancePlan) => {
    if (!(await confirmAction(t('Obrisati plan {name}?', { name: p.name })))) throw new Cancelled()
    return api('DELETE', `/maintenance/plans/${p.id}`)
  }
  return (
    <div className="card">
      <div className="row spread"><p className="muted">{t('Pregled dospeva po prvom uslovu koji se ispuni: vreme, količina ili broj točenja.')}</p>{can(MANAGE) && <ActionButton primary onClick={() => setEditing({ active: true, warnDays: 14, everyDays: 0, everyLoads: 0, everyVolumeL: 0, checklist: [] })}>{t('Novi plan')}</ActionButton>}</div>
      {!plans.data ? <PageState queries={[plans]} /> : (
        <DataTable<PlanView>
          rows={plans.data}
          rowKey={(v) => v.plan.id}
          rowClass={(v) => (v.plan.active ? undefined : 'dim')}
          columns={[
            { title: t('Pregled'), render: (v) => <>{v.plan.name}<span className="sub">{v.assetName}</span></> },
            { title: t('Stanje'), render: (v) => <Pill tone={PLAN[v.due.state][1]}>{PLAN[v.due.state][0]}</Pill> },
            { title: t('Sledeći rok'), render: ({ due }) => <>{due.dueOn && <div>{day(due.dueOn)} <span className="muted">{due.daysLeft! < 0 ? t('kasni {n} dana', { n: -due.daysLeft! }) : t('za {n} dana', { n: due.daysLeft! })}</span></div>}{due.litersLeft !== null && <div>{t('još {n} L', { n: fmt(Math.max(0, due.litersLeft)) })}</div>}{due.loadsLeft !== null && <div>{t('još {n} točenja', { n: Math.max(0, due.loadsLeft) })}</div>}</> },
            { title: t('Poslednji pregled'), render: (v) => dt(v.plan.lastDoneUtc) },
            { title: t('Nalog'), render: (v) => v.openOrder ?? (can(MANAGE) && v.plan.active ? <ActionButton small primary={v.due.state !== 'Ok'} onClick={() => run(() => api<WorkOrderResult>('POST', `/maintenance/plans/${v.plan.id}/order`, {}), (r) => t('Otvoren je nalog {number}.', { number: r.order.number }))}>{t('Otvori nalog')}</ActionButton> : '–') },
            { title: '', render: (v) => can(MANAGE) && <div className="row"><ActionButton small onClick={() => setEditing(v.plan)}>{t('Izmeni')}</ActionButton><ActionButton small danger onClick={() => run(() => remove(v.plan), t('Obrisano.'))}>{t('Obriši')}</ActionButton></div> },
          ]}
        />
      )}
      {editing && <PlanModal plan={editing} onClose={() => setEditing(null)} />}
    </div>
  )
}

function PlanModal({ plan, onClose }: { plan: Partial<MaintenancePlan>; onClose: () => void }) {
  const run = useRun()
  const assets = useQuery({ queryKey: ['maintenance', 'assets'], queryFn: () => api<AssetView[]>('GET', '/maintenance/assets') })
  const [checklist, setChecklist] = useState((plan.checklist ?? []).join('\n'))
  return (
    <Modal opened onClose={onClose} size={800} title={plan.id ? plan.name : t('Novi plan')}>
      {!assets.data ? <PageState queries={[assets]} /> : (
        <FieldForm
          initial={{ ...plan }}
          fields={[
            { k: 'assetId', label: t('Oprema *'), type: 'select', options: () => assets.data.filter((a) => a.asset.active || a.asset.id === plan.assetId).map((a) => [a.asset.id, a.asset.name]) },
            { k: 'name', label: t('Naziv *') },
            { k: 'everyDays', label: t('Na koliko dana'), type: 'number', hint: t('0: ne prati se') },
            { k: 'everyVolumeL', label: t('Na koliko litara'), type: 'number', hint: t('0: ne prati se') },
            { k: 'everyLoads', label: t('Na koliko točenja'), type: 'number', hint: t('0: ne prati se') },
            { k: 'warnDays', label: t('Upozori dana ranije'), type: 'number' },
            { k: 'lastDoneUtc', label: t('Poslednji pregled'), type: 'date' },
            { k: 'needsShutdown', label: t('Oprema je van rada dok pregled traje'), type: 'check' },
            { k: 'active', label: t('U upotrebi'), type: 'check' },
            { k: 'note', label: t('Napomena'), wide: true },
          ]}
          onSubmit={async (v) => { const { lastDoneUtc, ...rest } = v; if (await run(() => api(plan.id ? 'PUT' : 'POST', '/maintenance/plans' + (plan.id ? `/${plan.id}` : ''), { ...rest, assetId: v.assetId ?? 0, ...(lastDoneUtc ? { lastDoneUtc } : {}), checklist: lines(checklist) }), t('Sačuvano.'))) onClose() }}
        >
          <Textarea label={t('Kontrolna lista')} description={t('Jedna stavka u redu.')} autosize minRows={3} value={checklist} onChange={(e) => setChecklist(e.currentTarget.value)} />
        </FieldForm>
      )}
    </Modal>
  )
}
