import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal, Textarea, TextInput } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { APPROVE, lines, PERMIT_KIND } from './labels'
import type { GasLimit, PermitType } from './types'

/** Vrste dozvola: mere, granice za gas i trajanje. Sve unosi terminal. */
export function PermitTypes() {
  const run = useRun()
  const { can } = useAuth()
  const [editing, setEditing] = useState<Partial<PermitType> | null>(null)
  const types = useQuery({ queryKey: ['work-permits', 'types'], queryFn: () => api<PermitType[]>('GET', '/work-permits/types') })
  const remove = async (x: PermitType) => {
    if (!(await confirmAction(t('Obrisati vrstu dozvole {name}?', { name: x.name })))) throw new Cancelled()
    return api('DELETE', `/work-permits/types/${x.id}`)
  }
  return (
    <div className="card">
      <p className="muted">{t('Mere i granice za gas unosi terminal po svojim propisima. Program ne predlaže granice.')}</p>
      {can(APPROVE) && <div className="row pad"><ActionButton primary onClick={() => setEditing({ kind: 'General', active: true, measures: [], gasLimits: [], gasRepeatMinutes: 0, maxHours: 0 })}>{t('Nova vrsta')}</ActionButton><ActionButton onClick={() => run(() => api<{ added: number }>('POST', '/work-permits/types/examples'), (r) => t('Dodato primera: {n}. Proverite ih pre upotrebe.', { n: r.added }))}>{t('Dodaj primere')}</ActionButton></div>}
      {!types.data ? <PageState queries={[types]} /> : (
        <DataTable<PermitType>
          rows={types.data}
          rowKey={(x) => x.id}
          rowClass={(x) => (x.active ? undefined : 'dim')}
          columns={[
            { title: t('Vrsta'), render: (x) => <>{x.name}<span className="sub">{PERMIT_KIND[x.kind]}</span></> },
            { title: t('Mere'), render: (x) => <ul>{x.measures.map((m) => <li key={m}>{m}</li>)}</ul> },
            { title: t('Gas'), render: (x) => !x.gasRequired ? '–' : x.gasLimits.length === 0 ? <Pill tone="bad">{t('unesite granice')}</Pill> : x.gasLimits.map((l) => l.gas).join(', ') },
            { title: t('Isključenja'), render: (x) => (x.isolationRequired ? t('obavezna') : '–') },
            { title: t('Najduže, h'), num: true, render: (x) => x.maxHours || '–' },
            { title: '', render: (x) => can(APPROVE) && <div className="row"><ActionButton small onClick={() => setEditing(x)}>{t('Izmeni')}</ActionButton><ActionButton small danger onClick={() => run(() => remove(x), t('Obrisano.'))}>{t('Obriši')}</ActionButton></div> },
          ]}
        />
      )}
      {editing && <TypeModal type={editing} onClose={() => setEditing(null)} />}
    </div>
  )
}

type Draft = { gas: string; unit: string; min: string; max: string }
const number = (s: string) => (s === '' ? null : Number(s))

function TypeModal({ type, onClose }: { type: Partial<PermitType>; onClose: () => void }) {
  const run = useRun()
  const [measures, setMeasures] = useState((type.measures ?? []).join('\n'))
  const [gas, setGas] = useState<Draft[]>(() => (type.gasLimits ?? []).map((l) => ({ gas: l.gas, unit: l.unit, min: l.min === null ? '' : String(l.min), max: l.max === null ? '' : String(l.max) })))
  const change = (i: number, next: Partial<Draft>) => setGas(gas.map((g, n) => (n === i ? { ...g, ...next } : g)))
  return (
    <Modal opened onClose={onClose} size={820} title={type.id ? type.name : t('Nova vrsta')}>
      <FieldForm
        initial={{ ...type }}
        fields={[
          { k: 'name', label: t('Naziv *') },
          { k: 'kind', label: t('Vrsta'), type: 'select', raw: true, required: true, options: () => Object.entries(PERMIT_KIND) },
          { k: 'maxHours', label: t('Najduže trajanje, h'), type: 'number', hint: t('0: bez ograničenja') },
          { k: 'gasRepeatMinutes', label: t('Gas se meri ponovo na, min'), type: 'number', hint: t('0: dovoljno je jednom pre početka') },
          { k: 'gasRequired', label: t('Obavezno merenje gasa'), type: 'check' },
          { k: 'isolationRequired', label: t('Obavezno isključenje energije'), type: 'check' },
          { k: 'active', label: t('U upotrebi'), type: 'check' },
          { k: 'note', label: t('Napomena'), wide: true },
        ]}
        onSubmit={async (v) => {
          const gasLimits: GasLimit[] = gas.map((g) => ({ gas: g.gas, unit: g.unit, min: number(g.min), max: number(g.max) }))
          if (await run(() => api(type.id ? 'PUT' : 'POST', '/work-permits/types' + (type.id ? `/${type.id}` : ''), { ...v, measures: lines(measures), gasLimits }), t('Sačuvano.'))) onClose()
        }}
      >
        <Textarea label={t('Mere pre početka *')} description={t('Jedna stavka u redu.')} autosize minRows={3} value={measures} onChange={(e) => setMeasures(e.currentTarget.value)} />
        {gas.map((g, i) => (
          <div key={i} className="row">
            <TextInput label={t('Gas')} value={g.gas} onChange={(e) => change(i, { gas: e.currentTarget.value })} />
            <TextInput label={t('Jedinica')} value={g.unit} onChange={(e) => change(i, { unit: e.currentTarget.value })} />
            <TextInput label={t('Najmanje')} type="number" step="any" value={g.min} onChange={(e) => change(i, { min: e.currentTarget.value })} />
            <TextInput label={t('Najviše')} type="number" step="any" value={g.max} onChange={(e) => change(i, { max: e.currentTarget.value })} />
            <ActionButton small danger onClick={() => setGas(gas.filter((_, n) => n !== i))}>{t('Ukloni')}</ActionButton>
          </div>
        ))}
        <div className="row pad"><ActionButton small onClick={() => setGas([...gas, { gas: '', unit: '', min: '', max: '' }])}>{t('Dodaj granicu za gas')}</ActionButton></div>
      </FieldForm>
    </Modal>
  )
}
