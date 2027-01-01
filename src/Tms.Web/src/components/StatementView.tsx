import type { ServiceStatement } from '../api/types'
import { t } from '../i18n'
import { fmt, money } from '../lib/format'
import { SERVICE } from '../lib/services'
import { DataTable } from './DataTable'

type Line = ServiceStatement['lines'][number]

/** Stavke i zbir obračuna usluga. */
export function StatementView({ statement: s, material }: { statement: ServiceStatement; material?: (id: number) => string }) {
  return (
    <>
      <DataTable<Line>
        rows={s.lines}
        rowKey={(_, i) => i}
        columns={[
          { title: t('Usluga'), render: (l) => <>{SERVICE[l.service][0]}{(l.tierFrom ?? 0) > 0 && <span className="sub">{t('količina iznad {from}', { from: fmt(l.tierFrom) })}</span>}</> },
          ...(material ? [{ title: t('Materijal'), render: (l: Line) => (l.materialId ? material(l.materialId) : '–') }] : []),
          { title: t('Količina'), num: true, render: (l) => `${fmt(l.quantity, 3)} ${SERVICE[l.service][1]}` },
          { title: t('Cena'), num: true, render: (l) => fmt(l.price, 4) },
          { title: t('Iznos {currency}', { currency: s.currency }), num: true, render: (l) => money(l.amount) },
        ]}
      />
      <p style={{ textAlign: 'right', margin: '12px 0 0' }}>
        {t('Bez poreza {net}, porez {percent} % {tax}', { net: money(s.net), percent: fmt(s.taxPercent, 2), tax: money(s.tax) })} · <strong>{t('Za naplatu {total} {currency}', { total: money(s.total), currency: s.currency })}</strong>
      </p>
    </>
  )
}
