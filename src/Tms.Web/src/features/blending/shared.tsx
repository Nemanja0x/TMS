// Zajednički delovi ekrana za mešanje: oznake, spisak primedbi, izračunate osobine i jednostavan spisak zapisa sa formom.
import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal } from '@mantine/core'
import { api } from '../../api/client'
import { ActionButton } from '../../components/ActionButton'
import { DataTable, type Column } from '../../components/DataTable'
import { FieldForm, type Field } from '../../components/FieldForm'
import type { Values } from '../../components/fields'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { RowsEditor, type RowField } from '../../components/RowsEditor'
import { t } from '../../i18n'
import { fmt, type Tone } from '../../lib/format'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import type { Estimate, Finding } from './types'

const LEVEL: Record<Finding['level'], [string, Tone]> = { Stop: [t('zaustavlja'), 'bad'], Reason: [t('traži razlog'), 'warn'], Warning: [t('upozorenje'), 'info'] }
const ESTIMATE: Record<Estimate['state'], [string, Tone]> = { Ok: [t('u granicama po računu'), 'ok'], Below: [t('ispod granice'), 'bad'], Above: [t('iznad granice'), 'bad'], Unknown: [t('ne ocenjuje se'), 'warn'], NoLimit: [t('nema granice'), ''] }

export function Findings({ list }: { list: Finding[] }) {
  if (list.length === 0) return <p className="muted">{t('Provera nema primedbi.')}</p>
  return <DataTable rows={list} rowKey={(_, i) => i} columns={[{ title: t('Provera'), render: (f) => <Pill tone={LEVEL[f.level][1]}>{LEVEL[f.level][0]}</Pill> }, { title: t('Šta je nađeno'), render: (f) => <>{f.text}{f.advice && <span className="sub">{f.advice}</span>}</> }]} />
}

/** Računate osobine. Naslov i oznaka uvek kažu da je to račun, a ne rezultat laboratorije. */
export function Estimates({ list }: { list: Estimate[] }) {
  if (list.length === 0) return null
  const lab = list.some((e) => e.labValue !== null)
  return (
    <>
      <h3>{t('Račun osobina (nije rezultat laboratorije)')}</h3>
      <DataTable rows={list} rowKey={(e) => e.property} columns={[
        { title: t('Svojstvo'), render: (e) => <>{e.property}<span className="sub">{e.note}</span></> },
        { title: t('Račun'), num: true, render: (e) => e.value === null ? '–' : <>{e.approximate && '≈ '}{fmt(e.value, 2)} {e.unit}</> },
        ...(lab ? [{ title: t('Laboratorija'), num: true, render: (e: Estimate) => fmt(e.labValue, 2) }] : []),
        { title: t('Granice'), num: true, render: (e) => `${e.min === null ? '–' : fmt(e.min, 2)} / ${e.max === null ? '–' : fmt(e.max, 2)}` },
        { title: t('Ocena'), render: (e) => e.labValue !== null ? '' : <Pill tone={ESTIMATE[e.state][1]}>{ESTIMATE[e.state][0]}</Pill> },
      ]} />
    </>
  )
}

type Row = Partial<Record<string, number | null>>
type ListProps<T extends { id: number; version: number }> = {
  title: string
  path: string
  columns: Column<T>[]
  fields: Field[]
  initial: Values
  addLabel: string
  canEdit: boolean
  help?: string
  /** Redovi unutar zapisa (sastojci, tačke tabele). */
  rows?: { k: keyof T & string; fields: RowField<Row>[]; addLabel: string; create: () => Row }
  toForm?: (row: T) => Values
  toBody?: (values: Values) => Values
}
/** Spisak zapisa sa dodavanjem, izmenom i brisanjem. */
export function RecordList<T extends { id: number; version: number }>(p: ListProps<T>) {
  const run = useRun()
  const list = useQuery({ queryKey: ['blending', p.path], queryFn: () => api<T[]>('GET', p.path) })
  const [editing, setEditing] = useState<Values | null>(null)
  const [inner, setInner] = useState<Row[]>([])
  const open = (values: Values) => { setInner(p.rows ? ((values[p.rows.k] as Row[] | undefined) ?? []) : []); setEditing(values) }
  const remove = (row: T) => run(async () => { if (!(await confirmAction(t('Obrisati ovaj zapis?')))) throw new Cancelled(); return api('DELETE', `${p.path}/${row.id}`) }, t('Obrisano.'))
  const save = async (values: Values) => {
    const body = { ...(p.toBody ? p.toBody(values) : values), ...(p.rows ? { [p.rows.k]: inner } : {}) }
    if (await run(() => api(values.id ? 'PUT' : 'POST', values.id ? `${p.path}/${values.id}` : p.path, body), t('Sačuvano.'))) setEditing(null)
  }
  return (
    <div className="card">
      <div className="row"><h3>{p.title}</h3>{p.canEdit && <ActionButton small onClick={() => open(p.initial)}>{p.addLabel}</ActionButton>}</div>
      {p.help && <p className="muted">{p.help}</p>}
      {!list.data ? <PageState queries={[list]} /> : (
        <DataTable<T> rows={list.data} rowKey={(r) => r.id} columns={[...p.columns, ...(p.canEdit ? [{ title: '', render: (r: T) => <div className="row"><ActionButton small onClick={() => open(p.toForm ? p.toForm(r) : (r as Values))}>{t('Izmeni')}</ActionButton><ActionButton small danger onClick={() => remove(r)}>{t('Obriši')}</ActionButton></div> }] : [])]} />
      )}
      {editing && (
        <Modal opened onClose={() => setEditing(null)} size={860} title={p.title}>
          <FieldForm initial={editing} fields={p.fields} onSubmit={save}>
            {p.rows && <RowsEditor<Row> fields={p.rows.fields} rows={inner} onChange={setInner} create={p.rows.create} addLabel={p.rows.addLabel} />}
          </FieldForm>
        </Modal>
      )}
    </div>
  )
}
