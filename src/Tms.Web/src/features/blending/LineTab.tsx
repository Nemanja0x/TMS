import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal, TextInput } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { signed } from '../../lib/balance'
import { dt, fmt } from '../../lib/format'
import { useRun } from '../../lib/useRun'
import { daysAgo, MANAGE, today } from './common'
import { Findings } from './shared'
import type { LineRow, LineShare, RecipeRow } from './types'

const unit = (s: LineShare) => (s.isAdditive ? 'ml/m³' : '%')

export function LineTab() {
  const { can } = useAuth()
  const run = useRun()
  const [from, setFrom] = useState(daysAgo(7))
  const [to, setTo] = useState(today())
  const [entering, setEntering] = useState<LineRow | null>(null)
  const recipes = useQuery({ queryKey: ['blending', 'recipes'], queryFn: () => api<RecipeRow[]>('GET', '/blending/line/recipes') })
  const loadings = useQuery({ queryKey: ['blending', 'loadings', from, to], queryFn: () => api<LineRow[]>('GET', `/blending/line/loadings?from=${from}&to=${to}`), enabled: !!from && !!to })
  return (
    <>
      <div className="card">
        <h3>{t('Recepture')}</h3>
        {!recipes.data ? <PageState queries={[recipes]} /> : <DataTable rows={recipes.data} rowKey={(r) => r.productId} columns={[{ title: t('Proizvod'), render: (r) => r.product }, { title: t('Receptura'), render: (r) => r.recipe }, { title: t('Ruke'), render: (r) => r.arms.join(', ') || '–' }, { title: t('Provera'), render: (r) => r.findings.length === 0 ? <Pill tone="ok">{t('u redu')}</Pill> : <Findings list={r.findings} /> }]} />}
      </div>
      <div className="card">
        <h3>{t('Zadati i stvarni odnos')}</h3>
        <p className="muted">{t('Poređenje ne menja zalihe. Dozvoljeno odstupanje upisuje terminal u pravilima; bez njega se ništa ne ocenjuje.')}</p>
        <div className="row"><TextInput type="date" label={t('Od')} value={from} onChange={(e) => setFrom(e.currentTarget.value)} /><TextInput type="date" label={t('Do')} value={to} onChange={(e) => setTo(e.currentTarget.value)} /></div>
        {!loadings.data ? <PageState queries={[loadings]} /> : <DataTable rows={loadings.data} rowKey={(r) => r.transactionId} columns={[
          { title: t('Točenje'), render: (r) => <>{r.shipment}<span className="sub">{r.arm}, {dt(r.endedUtc)}</span></> },
          { title: t('Proizvod'), render: (r) => <>{r.product}<span className="sub">{fmt(r.netVolumeL15)} L</span></> },
          { title: t('Zadato'), render: (r) => r.shares.map((s) => <div key={s.materialId}>{s.material}: {fmt(s.planned, 2)} {unit(s)}</div>) },
          { title: t('Stvarno'), render: (r) => <>{r.shares.map((s) => <div key={s.materialId}>{s.actual === null ? '–' : `${!r.measured ? '≈ ' : ''}${fmt(s.actual, 2)} ${unit(s)}`}</div>)}<span className="sub">{r.note}</span></> },
          { title: t('Odstupanje'), render: (r) => r.shares.map((s) => <div key={s.materialId}>{signed(s.deviation, 2)}{s.deviation !== null && (s.isAdditive ? ' %' : ` ${t('p.p.')}`)}</div>) },
          { title: t('Ocena'), render: (r) => r.outside === null ? t('ne ocenjuje se') : r.outside ? <Pill tone="bad">{t('van odstupanja')}</Pill> : <Pill tone="ok">{t('u redu')}</Pill> },
          { title: '', render: (r) => can(MANAGE) && <ActionButton small onClick={() => setEntering(r)}>{t('Upiši očitavanje')}</ActionButton> },
        ]} />}
      </div>
      {entering && (
        <Modal opened onClose={() => setEntering(null)} size={720} title={`${entering.shipment} · ${entering.product}`}>
          <FieldForm
            initial={{ note: entering.reading?.note ?? '', ...Object.fromEntries(entering.shares.map((s) => [`m${s.materialId}`, entering.reading?.parts.find((p) => p.materialId === s.materialId)?.measuredL ?? null])) }}
            fields={[...entering.shares.map((s) => ({ k: `m${s.materialId}`, label: t('{name}, litara', { name: s.material }), type: 'number' as const })), { k: 'note', label: t('Napomena'), wide: true }]}
            onSubmit={async (v) => { if (await run(() => api('POST', `/blending/line/loadings/${entering.transactionId}`, { parts: entering.shares.map((s) => ({ materialId: s.materialId, measuredL: v[`m${s.materialId}`] })), note: v.note || null, version: entering.reading?.version ?? 0 }), t('Sačuvano.'))) setEntering(null) }}
          />
        </Modal>
      )}
    </>
  )
}
