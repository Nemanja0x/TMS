import { useQuery } from '@tanstack/react-query'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { fmt } from '../../lib/format'
import { nm, useLookups } from '../../lib/lookups'
import { useRun } from '../../lib/useRun'
import { APPROVE, useChoices, VERDICT } from './common'
import { RecordList } from './shared'
import type { BlendSettings, Compatibility, Formula, PropertyRule, RuleKind } from './types'

const KIND: Record<RuleKind, string> = { Volume: t('po zapremini'), Mass: t('po masi'), Index: t('po unetom indeksu'), Approximate: t('samo približno') }
const SCOPE: Record<Compatibility['scope'], string> = { Both: t('rezervoar i cisterna'), Tank: t('rezervoar'), Compartment: t('cisterna') }

export function RulesTab() {
  const { can } = useAuth()
  const L = useLookups()
  const run = useRun()
  const pick = useChoices()
  const edit = can(APPROVE)
  const settings = useQuery({ queryKey: ['blending', 'settings'], queryFn: () => api<BlendSettings>('GET', '/blending/settings') })
  const s = settings.data
  return (
    <>
      <div className="card">
        <h3>{t('Podešavanja')}</h3>
        {!s ? <PageState queries={[settings]} /> : edit ? (
          <FieldForm initial={s} onSubmit={async (v) => { await run(() => api('PUT', '/blending/settings', v), t('Sačuvano.')) }} fields={[
            { k: 'separateApprover', label: t('Odobrava neko drugi, a ne onaj ko je nalog napravio'), type: 'check' }, { k: 'previousCargoCheck', label: t('Pre utovara proveri prethodni teret komore'), type: 'check' },
            { k: 'lineShareTolerance', label: t('Mešanje na liniji: dozvoljeno odstupanje udela, procentnih poena'), type: 'number', nullable: true }, { k: 'additiveTolerancePercent', label: t('Mešanje na liniji: dozvoljeno odstupanje aditiva, %'), type: 'number', nullable: true },
          ]} />
        ) : <p className="muted">{s.previousCargoCheck ? t('Provera prethodnog tereta je uključena.') : t('Provera prethodnog tereta je isključena.')}</p>}
      </div>
      <RecordList<Formula> title={t('Šta sme da se meša')} path="/blending/formulas" canEdit={edit} addLabel={t('Dodaj robu')} initial={{}} help={t('Za svaku robu: šta sme u nju i u kom udelu dodate količine. Ista roba sme uvek.')}
        columns={[{ title: t('Roba'), render: (f) => nm(L.materials, f.materialId) }, { title: t('Sastojci'), render: (f) => f.parts.map((p) => `${nm(L.materials, p.materialId)} ${p.minPercent ?? 0}–${p.maxPercent ?? 100} %`).join(', ') }, { title: t('Napomena'), render: (f) => f.note }]}
        fields={[{ k: 'materialId', label: t('Roba *'), type: 'select', options: pick.materials }, { k: 'note', label: t('Napomena'), wide: true }]}
        rows={{ k: 'parts', addLabel: t('Dodaj sastojak'), create: () => ({ materialId: null, minPercent: null, maxPercent: null }), fields: [{ k: 'materialId', label: t('Sastojak'), options: pick.materials }, { k: 'minPercent', label: t('Najmanje, %') }, { k: 'maxPercent', label: t('Najviše, %') }] }} />
      <RecordList<PropertyRule> title={t('Kako se računa koje svojstvo')} path="/blending/rules" canEdit={edit} addLabel={t('Dodaj svojstvo')} initial={{ kind: 'Approximate' }} help={t('Bez upisanog pravila gustina i sadržaj se računaju po zapremini, a sumpor po masi; sve ostalo je približno i ne poredi se sa granicom. Za tačku paljenja, viskoznost, oktanski broj i napon pare upišite tabelu indeksa koju koristite.')}
        columns={[{ title: t('Svojstvo'), render: (r) => r.property }, { title: t('Računa se'), render: (r) => KIND[r.kind] }, { title: t('Tabela indeksa'), render: (r) => r.points.map((p) => `${fmt(p.value, 2)} → ${fmt(p.index, 2)}`).join('; ') || '–' }, { title: t('Izvor'), render: (r) => r.source }]}
        fields={[{ k: 'property', label: t('Svojstvo *'), hint: t('Isti naziv kao u zahtevu kvaliteta.') }, { k: 'kind', label: t('Računa se'), type: 'select', raw: true, required: true, options: () => Object.entries(KIND) }, { k: 'source', label: t('Izvor'), wide: true }]}
        rows={{ k: 'points', addLabel: t('Dodaj red tabele'), create: () => ({ value: null, index: null }), fields: [{ k: 'value', label: t('Vrednost') }, { k: 'index', label: t('Indeks') }] }} />
      <RecordList<Compatibility> title={t('Matrica spojivosti')} path="/blending/compatibility" canEdit={edit} addLabel={t('Dodaj par')} initial={{ scope: 'Both', verdict: 'AfterCleaning' }} help={t('Šta sme posle čega. Par koji nije upisan nije dozvoljen sam po sebi.')}
        toForm={(r) => ({ ...r, steps: r.steps.join('; ') })} toBody={(v) => ({ ...v, steps: String(v.steps ?? '').split(';').map((x) => x.trim()).filter(Boolean) })}
        columns={[{ title: t('Prethodna roba'), render: (r) => nm(L.materials, r.previousMaterialId) }, { title: t('Nova roba'), render: (r) => nm(L.materials, r.nextMaterialId) }, { title: t('Važi za'), render: (r) => SCOPE[r.scope] }, { title: t('Ocena'), render: (r) => <Pill tone={VERDICT[r.verdict][1]}>{VERDICT[r.verdict][0]}</Pill> }, { title: t('Koraci'), render: (r) => r.steps.join('; ') || '–' }]}
        fields={[{ k: 'previousMaterialId', label: t('Prethodna roba *'), type: 'select', options: pick.materials }, { k: 'nextMaterialId', label: t('Nova roba *'), type: 'select', options: pick.materials }, { k: 'scope', label: t('Važi za'), type: 'select', raw: true, required: true, options: () => Object.entries(SCOPE) }, { k: 'verdict', label: t('Ocena'), type: 'select', raw: true, required: true, options: () => Object.entries(VERDICT).map(([k, [label]]) => [k, label]) }, { k: 'steps', label: t('Koraci čišćenja, odvojeni tačkom i zarezom'), wide: true }, { k: 'note', label: t('Napomena'), wide: true }]} />
    </>
  )
}
