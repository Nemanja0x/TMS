import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Modal } from '@mantine/core'
import { api } from '../../api/client'
import type { CreditUsage, QuotaPeriod, QuotaUsage } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm, type Field, type Option } from '../../components/FieldForm'
import type { Values } from '../../components/fields'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { dt, fmt } from '../../lib/format'
import { ofType, useLookups } from '../../lib/lookups'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useTerminal } from '../../lib/terminal'
import { useRun } from '../../lib/useRun'

const PERIOD: [QuotaPeriod, string][] = [
  ['Day', t('Dan')],
  ['Week', t('Nedelja')],
  ['Month', t('Mesec')],
  ['Total', t('Ceo period važenja')],
]
type Editing = { path: '/lifting/quotas' | '/lifting/credit'; values: Values }

/** Koliko kupac sme da preuzme: kvote po količini i kredit po vrednosti. */
export function LiftingPage() {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const manage = can('credit.manage')
  const terminal = useTerminal()
  const quotas = useQuery({ queryKey: ['lifting', 'quotas'], queryFn: () => api<QuotaUsage[]>('GET', '/lifting/quotas') })
  const credit = useQuery({ queryKey: ['lifting', 'credit'], queryFn: () => api<CreditUsage[]>('GET', '/lifting/credit'), enabled: manage })
  const [editing, setEditing] = useState<Editing | null>(null)
  const header = <PageHeader title={t('Kvote i kredit')} />
  if (!quotas.data || (manage && !credit.data)) return <>{header}<PageState queries={[quotas, credit]} /></>

  const customers = (): Option[] => ofType(L, 'Customer').map((c) => [c.id, c.name ?? ''])
  const fields: Record<Editing['path'], Field[]> = {
    '/lifting/quotas': [
      { k: 'customerId', label: t('Kupac'), type: 'select', options: customers, required: true },
      { k: 'productId', label: t('Proizvod'), hint: t('Prazno: svi proizvodi zajedno.'), type: 'select', options: () => L.products.map((p) => [p.id, p.name ?? '']) },
      { k: 'quantityL15', label: t('Količina L15'), type: 'number' },
      { k: 'period', label: t('Period'), type: 'select', raw: true, required: true, options: () => PERIOD },
      { k: 'validFrom', label: t('Važi od'), type: 'date' },
      { k: 'validTo', label: t('Važi do'), type: 'date' },
      { k: 'blocking', label: t('Zaustavlja utovar (inače samo upozorava)'), type: 'check' },
      { k: 'active', label: t('Aktivan'), type: 'check' },
      { k: 'note', label: t('Napomena'), wide: true },
    ],
    '/lifting/credit': [
      { k: 'customerId', label: t('Kupac'), type: 'select', options: customers, required: true },
      { k: 'limit', label: t('Kreditni limit'), type: 'number' },
      { k: 'exposure', label: t('Dugovanje iz ERP-a'), type: 'number' },
      { k: 'onHold', label: t('Kupac je zaustavljen'), type: 'check' },
      { k: 'holdReason', label: t('Razlog zaustavljanja'), wide: true },
    ],
  }
  const save = async (values: Values) => {
    const { path, values: record } = editing!
    if (await run(() => api(record.id ? 'PUT' : 'POST', path + (record.id ? `/${record.id as number}` : ''), values), t('Sačuvano.'))) setEditing(null)
  }
  const actions = (path: Editing['path'], record: { id: number }) =>
    manage && (
      <div className="row">
        <ActionButton small onClick={() => setEditing({ path, values: { ...record } })}>{t('Izmeni')}</ActionButton>
        <ActionButton small danger onClick={() => run(async () => { if (!(await confirmAction(t('Obrisati zapis?')))) throw new Cancelled(); return api('DELETE', `${path}/${record.id}`) }, t('Obrisano.'))}>{t('Obriši')}</ActionButton>
      </div>
    )
  const currency = terminal.data?.currency ?? ''
  const left = (n: number, text: string) => <Pill tone={n < 0 ? 'bad' : n === 0 ? 'warn' : 'ok'}>{text}</Pill>
  return (
    <>
      {header}
      <div className="card">
        <h2>{t('Kvote')}</h2>
        <DataTable<QuotaUsage>
          rows={quotas.data}
          rowKey={(u) => u.quota.id}
          rowClass={(u) => (u.quota.active ? undefined : 'dim')}
          columns={[
            { title: t('Kupac'), render: (u) => u.customer },
            { title: t('Proizvod'), render: (u) => u.product ?? t('Svi proizvodi') },
            { title: t('Period'), render: (u) => PERIOD.find(([k]) => k === u.quota.period)?.[1] },
            { title: t('Kvota L15'), num: true, render: (u) => fmt(u.quota.quantityL15) },
            { title: t('Utovareno L15'), num: true, render: (u) => fmt(u.loadedL15) },
            { title: t('Rezervisano L15'), num: true, render: (u) => fmt(u.reservedL15) },
            { title: t('Preostalo L15'), num: true, render: (u) => left(u.remainingL15, fmt(u.remainingL15)) },
            { title: t('Prekoračenje'), render: (u) => (u.quota.blocking ? t('zaustavlja utovar') : t('samo upozorava')) },
            { title: '', render: (u) => actions('/lifting/quotas', u.quota) },
          ]}
        />
        {manage && <Button mt={10} onClick={() => setEditing({ path: '/lifting/quotas', values: { period: 'Month', blocking: true, active: true } })}>{t('+ Dodaj')}</Button>}
      </div>
      {manage && credit.data && (
        <div className="card">
          <h2>{t('Kredit')}</h2>
          <DataTable<CreditUsage>
            rows={credit.data}
            rowKey={(u) => u.account.id}
            columns={[
              { title: t('Kupac'), render: (u) => <>{u.customer} {u.account.onHold && <Pill tone="bad">{t('zaustavljen')}</Pill>}<span className="sub">{u.account.holdReason}</span></> },
              { title: t('Limit {currency}', { currency }), num: true, render: (u) => fmt(u.account.limit, 2) },
              { title: t('Dugovanje'), num: true, render: (u) => <>{fmt(u.account.exposure, 2)}<span className="sub">{dt(u.account.exposureAtUtc)}</span></> },
              { title: t('Utovareno posle toga'), num: true, render: (u) => fmt(u.loadedValue, 2) },
              { title: t('Rezervisano'), num: true, render: (u) => fmt(u.reservedValue, 2) },
              { title: t('Raspoloživo'), num: true, render: (u) => left(u.available, fmt(u.available, 2)) },
              { title: '', render: (u) => actions('/lifting/credit', u.account) },
            ]}
          />
          <Button mt={10} onClick={() => setEditing({ path: '/lifting/credit', values: { onHold: false } })}>{t('+ Dodaj')}</Button>
        </div>
      )}
      {editing && (
        <Modal opened onClose={() => setEditing(null)} size={900} title={editing.path === '/lifting/quotas' ? t('Kvota') : t('Kreditni račun')}>
          <FieldForm fields={fields[editing.path]} initial={editing.values} onSubmit={save} />
        </Modal>
      )}
    </>
  )
}
