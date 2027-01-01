// Tabela za unos redova (segmenti naloga): izbor iz šifarnika ili broj u svakoj ćeliji.
import { Button, NativeSelect, Table, TextInput } from '@mantine/core'
import type { Option } from './FieldForm'
import { t } from '../i18n'

export type RowField<R> = {
  k: keyof R & string
  label: string
  /** Sa spiskom je ćelija izbor (šifra), bez njega unos broja. */
  options?: () => Option[]
  /** Posle izbora: dopuna reda (npr. količina iz izabrane porudžbine). */
  onPick?: (row: R) => R
}

type NumericRow = Partial<Record<string, number | null>>

type Props<R extends NumericRow> = {
  fields: RowField<R>[]
  rows: R[]
  onChange: (rows: R[]) => void
  /** Novi red; dobija koliko redova već postoji. */
  create: (count: number) => R
  addLabel: string
}

export function RowsEditor<R extends NumericRow>({ fields, rows, onChange, create, addLabel }: Props<R>) {
  const update = (index: number, field: RowField<R>, text: string) => {
    let row = { ...rows[index], [field.k]: text === '' ? null : Number(text) } as R
    if (field.options && field.onPick) row = field.onPick(row)
    onChange(rows.map((r, i) => (i === index ? row : r)))
  }
  return (
    <div>
      <div className="scroll">
        <Table className="data" verticalSpacing={7} horizontalSpacing={10}>
          <Table.Thead>
            <Table.Tr>
              {fields.map((field) => (
                <Table.Th key={field.k}>{field.label}</Table.Th>
              ))}
              <Table.Th />
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {rows.map((row, index) => (
              <Table.Tr key={index}>
                {fields.map((field) => {
                  const value = row[field.k]
                  return (
                    <Table.Td key={field.k}>
                      {field.options ? (
                        <NativeSelect
                          aria-label={field.label}
                          value={value === null || value === undefined ? '' : String(value)}
                          onChange={(e) => update(index, field, e.currentTarget.value)}
                          data={[{ value: '', label: '–' }, ...field.options().map(([v, label]) => ({ value: String(v), label }))]}
                        />
                      ) : (
                        <TextInput aria-label={field.label} type="number" step="any" value={value === null || value === undefined ? '' : String(value)} onChange={(e) => update(index, field, e.currentTarget.value)} />
                      )}
                    </Table.Td>
                  )
                })}
                <Table.Td>
                  <Button size="compact-sm" aria-label={t('Ukloni red')} onClick={() => onChange(rows.filter((_, i) => i !== index))}>
                    ×
                  </Button>
                </Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </div>
      <div className="row" style={{ marginTop: 8 }}>
        <Button size="compact-sm" onClick={() => onChange([...rows, create(rows.length)])}>
          {addLabel}
        </Button>
      </div>
    </div>
  )
}
