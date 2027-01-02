import { useState } from 'react'
import { Table, TextInput } from '@mantine/core'
import { ActionButton } from '../../components/ActionButton'
import { t } from '../../i18n'

type Payload = Record<string, unknown>

/** Pročitan spisak kao tabela u kojoj se svaka ćelija može ispraviti pre upisa. Upisuje se sve ili ništa. */
export function SetupListForm({ payload, onSubmit }: { payload: Payload; onSubmit: (payload: Payload) => Promise<void> }) {
  const [columns, setColumns] = useState(payload.columns as string[])
  const [rows, setRows] = useState(payload.rows as string[][])
  const change = (r: number, c: number, value: string) => setRows(rows.map((row, i) => (i === r ? columns.map((_, j) => (j === c ? value : (row[j] ?? ''))) : row)))
  return (
    <>
      <Table.ScrollContainer minWidth={500}>
        <Table>
          <Table.Thead><Table.Tr>{columns.map((h, c) => <Table.Th key={c}><TextInput aria-label={t('Kolona {n}', { n: c + 1 })} value={h} onChange={(e) => { const value = e.currentTarget.value; setColumns(columns.map((x, i) => (i === c ? value : x))) }} /></Table.Th>)}<Table.Th /></Table.Tr></Table.Thead>
          <Table.Tbody>
            {rows.map((row, r) => (
              <Table.Tr key={r}>
                {columns.map((h, c) => <Table.Td key={c}><TextInput aria-label={t('{column}, red {n}', { column: h, n: r + 1 })} value={row[c] ?? ''} onChange={(e) => change(r, c, e.currentTarget.value)} /></Table.Td>)}
                <Table.Td><ActionButton small danger onClick={() => setRows(rows.filter((_, i) => i !== r))} label={t('Izbaci red {n}', { n: r + 1 })}>{t('Izbaci')}</ActionButton></Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
      <div className="row pad"><ActionButton primary onClick={() => onSubmit({ ...payload, columns, rows })}>{t('Prihvati i upiši')}</ActionButton></div>
    </>
  )
}
