import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { fmt, money } from '../../lib/format'
import { ask, askNumber, Cancelled } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { MANAGE } from './labels'
import type { PartView, SparePart } from './types'

/** Rezervni delovi: koliko ih ima i čega je malo. */
export function PartsTab() {
  const run = useRun()
  const { can } = useAuth()
  const [editing, setEditing] = useState<Partial<SparePart> | null>(null)
  const parts = useQuery({ queryKey: ['maintenance', 'parts'], queryFn: () => api<PartView[]>('GET', '/maintenance/parts') })
  const change = async (p: SparePart) => {
    const amount = await askNumber(t('Promena stanja za {name}: plus je prijem, minus je manjak', { name: p.name }))
    if (amount === null) throw new Cancelled()
    const note = await ask(t('Napomena'))
    if (note === null) throw new Cancelled()
    return api('POST', `/maintenance/parts/${p.id}/stock`, { version: p.version, change: amount, note })
  }
  return (
    <div className="card">
      {can(MANAGE) && <div className="row pad"><ActionButton primary onClick={() => setEditing({ active: true, stock: 0, minimum: 0, unitPrice: 0, unit: t('kom') })}>{t('Novi deo')}</ActionButton></div>}
      {!parts.data ? <PageState queries={[parts]} /> : (
        <DataTable<PartView>
          rows={parts.data}
          rowKey={(v) => v.part.id}
          rowClass={(v) => (v.part.active ? undefined : 'dim')}
          columns={[
            { title: t('Deo'), render: ({ part: p }) => <>{p.name}<span className="sub">{p.code}</span></> },
            { title: t('Na stanju'), num: true, render: (v) => <>{fmt(v.part.stock, 2)} {v.part.unit}{v.low && <> <Pill tone="bad">{t('malo')}</Pill></>}</> },
            { title: t('Najmanje'), num: true, render: ({ part: p }) => fmt(p.minimum, 2) },
            { title: t('Cena'), num: true, render: ({ part: p }) => money(p.unitPrice) },
            { title: t('Polica'), render: ({ part: p }) => p.shelf ?? '–' },
            { title: '', render: ({ part: p }) => can(MANAGE) && <div className="row"><ActionButton small onClick={() => run(() => change(p), t('Sačuvano.'))}>{t('Promeni stanje')}</ActionButton><ActionButton small onClick={() => setEditing(p)}>{t('Izmeni')}</ActionButton></div> },
          ]}
        />
      )}
      {editing && (
        <Modal opened onClose={() => setEditing(null)} size={700} title={editing.id ? editing.name : t('Novi deo')}>
          <FieldForm
            initial={{ ...editing }}
            fields={[
              { k: 'name', label: t('Naziv *') }, { k: 'code', label: t('Oznaka') }, { k: 'unit', label: t('Jedinica *') }, ...(editing.id ? [] : [{ k: 'stock', label: t('Na stanju'), type: 'number' as const }]),
              { k: 'minimum', label: t('Najmanje'), type: 'number' }, { k: 'unitPrice', label: t('Cena'), type: 'number' }, { k: 'shelf', label: t('Polica') }, { k: 'active', label: t('U upotrebi'), type: 'check' }, { k: 'note', label: t('Napomena'), wide: true },
            ]}
            onSubmit={async (v) => { if (await run(() => api(editing.id ? 'PUT' : 'POST', '/maintenance/parts' + (editing.id ? `/${editing.id}` : ''), v), t('Sačuvano.'))) setEditing(null) }}
          />
        </Modal>
      )}
    </div>
  )
}
