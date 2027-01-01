import type { ReactNode } from 'react'
import { Table } from '@mantine/core'
import { t } from '../i18n'

export type Column<T> = {
  title: string
  /** Brojčana kolona: desno poravnanje, cifre jednake širine. */
  num?: boolean
  render: (row: T) => ReactNode
}

type Props<T> = {
  columns: Column<T>[]
  rows: T[]
  rowKey: (row: T, index: number) => string | number
  /** Dodatna klasa reda: `control` za kontrolni segment, `dim` za poništeno. */
  rowClass?: (row: T) => string | undefined
  noWrap?: boolean
}

export function DataTable<T>({ columns, rows, rowKey, rowClass, noWrap }: Props<T>) {
  if (rows.length === 0) return <div className="empty">{t('Nema podataka.')}</div>
  return (
    <div className={noWrap ? 'scroll nowrap' : 'scroll'}>
      <Table className="data" verticalSpacing={7} horizontalSpacing={10}>
        <Table.Thead>
          <Table.Tr>
            {columns.map((column, i) => (
              <Table.Th key={i} className={column.num ? 'num' : undefined}>
                {column.title}
              </Table.Th>
            ))}
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {rows.map((row, r) => (
            <Table.Tr key={rowKey(row, r)} className={rowClass?.(row)}>
              {columns.map((column, i) => (
                <Table.Td key={i} className={column.num ? 'num' : undefined}>
                  {column.render(row)}
                </Table.Td>
              ))}
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </div>
  )
}
