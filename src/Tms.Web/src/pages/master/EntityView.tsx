import { useState, type ReactNode } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Modal } from '@mantine/core'
import { useSearchParams } from 'react-router'
import { api } from '../../api/client'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { PageHeader } from '../../layout/PageHeader'
import { useLookups } from '../../lib/lookups'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRefreshLookups, useRun } from '../../lib/useRun'
import { entityDefs, MASTER_KEYS, type EntityDef, type MasterKey } from './entities'

type Row = { id: number }

/** Tabela i forma za jednu vrstu zapisa (porudžbine ili jedna vrsta master podataka). */
function EntityView({ pageTitle, def, tabs }: { pageTitle: string; def: EntityDef; tabs?: ReactNode }) {
  const run = useRun()
  const refreshLookups = useRefreshLookups()
  const list = useQuery({ queryKey: ['entity', def.path], queryFn: () => api<Row[]>('GET', def.path) })
  // Zapis u izmeni; nov zapis nema šifru.
  const [editing, setEditing] = useState<Record<string, unknown> | null>(null)
  const afterChange = async () => {
    if (def.inLookups) await refreshLookups()
  }

  const save = async (values: Record<string, unknown>) => {
    const saved = await run(async () => {
      const result = await (editing?.id ? api('PUT', `${def.path}/${editing.id as number}`, values) : api('POST', def.path, values))
      await afterChange()
      return result ?? true
    }, 'Sačuvano.')
    if (saved) setEditing(null)
  }
  const remove = (row: Row) =>
    run(async () => {
      if (!(await confirmAction('Obrisati zapis?'))) throw new Cancelled()
      await api('DELETE', `${def.path}/${row.id}`)
      await afterChange()
    }, 'Obrisano.')

  return (
    <>
      <PageHeader
        title={pageTitle}
        actions={
          <Button variant="filled" onClick={() => setEditing({ ...def.blank })}>
            + Dodaj
          </Button>
        }
      />
      {tabs}
      {list.data ? (
        <div className="card">
          <DataTable
            rows={list.data}
            rowKey={(row) => row.id}
            columns={[
              ...def.columns.map(([title, render]) => ({ title, render })),
              {
                title: '',
                render: (row: Row) => (
                  <div className="row">
                    <ActionButton small onClick={() => setEditing({ ...row })}>
                      Izmeni
                    </ActionButton>
                    {def.extra?.(row, { run, refreshLookups })}
                    <ActionButton small danger onClick={() => remove(row)}>
                      Obriši
                    </ActionButton>
                  </div>
                ),
              },
            ]}
          />
        </div>
      ) : (
        <PageState queries={[list]} />
      )}
      {editing && (
        <Modal opened onClose={() => setEditing(null)} size={1280} title={(editing.id ? 'Izmena – ' : 'Novo – ') + def.title} yOffset={40}>
          <FieldForm fields={def.fields} initial={editing} onSubmit={save} />
        </Modal>
      )}
    </>
  )
}

/** Prodajne porudžbine i porudžbenice. */
export function OrdersPage() {
  const defs = entityDefs(useLookups())
  return <EntityView pageTitle="Porudžbine" def={defs.orders} />
}

const isMasterKey = (value: string | null): value is MasterKey => (MASTER_KEYS as readonly string[]).includes(value ?? '')

/** Master podaci i oprema: kompanije, roba, osoblje, vozila, rezervoari i utakačke ruke. */
export function MasterDataPage() {
  const defs = entityDefs(useLookups())
  const [params, setParams] = useSearchParams()
  const requested = params.get('vrsta')
  const key: MasterKey = isMasterKey(requested) ? requested : 'companies'
  const tabs = (
    <div className="tabs" role="tablist">
      {MASTER_KEYS.map((k) => (
        <Button key={k} role="tab" aria-selected={k === key} variant={k === key ? 'filled' : 'default'} color={k === key ? '#16202a' : undefined} onClick={() => setParams({ vrsta: k })}>
          {defs[k].title}
        </Button>
      ))}
    </div>
  )
  // Svaka vrsta ima svoj spisak i svoju formu, pa se pri promeni kartice ekran pravi iznova.
  return <EntityView key={key} pageTitle="Master podaci i oprema" def={defs[key]} tabs={tabs} />
}
