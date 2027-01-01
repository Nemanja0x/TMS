import type { OwnerBalance } from '../api/types'
import { t } from '../i18n'
import { fmt } from '../lib/format'
import { DataTable } from './DataTable'

/** Promet robe u periodu: početno stanje sa svim promenama daje završno. */
export function BalanceTable({ rows, owners }: { rows: OwnerBalance[]; owners?: boolean }) {
  return (
    <DataTable<OwnerBalance>
      rows={rows}
      rowKey={(b) => `${b.ownerId}-${b.materialId}`}
      columns={[
        ...(owners ? [{ title: t('Vlasnik'), render: (b: OwnerBalance) => b.owner }] : []),
        { title: t('Materijal'), render: (b) => b.material },
        { title: t('Početno stanje'), num: true, render: (b) => fmt(b.opening) },
        { title: t('Prijem'), num: true, render: (b) => fmt(b.receipts) },
        { title: t('Povraćaj'), num: true, render: (b) => fmt(b.returns) },
        { title: t('Otprema'), num: true, render: (b) => fmt(b.dispatches) },
        { title: t('Prenos vlasništva'), num: true, render: (b) => fmt(b.ownership) },
        { title: t('Poravnanja'), num: true, render: (b) => fmt(b.adjustments) },
        { title: t('Završno stanje'), num: true, render: (b) => <strong>{fmt(b.closing)}</strong> },
      ]}
    />
  )
}
