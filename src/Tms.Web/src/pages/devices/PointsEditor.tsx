import { Button, NativeSelect, Table, TextInput } from '@mantine/core'
import type { DeviceSignal, EquipmentPoint } from '../../api/types'
import { t } from '../../i18n'

const AREAS: [EquipmentPoint['area'], string][] = [['Holding', 'Holding'], ['Input', 'Input'], ['Coil', 'Coil'], ['Discrete', 'Discrete']]
const TYPES: EquipmentPoint['type'][] = ['Int16', 'UInt16', 'Int32', 'UInt32', 'Float32', 'Float64', 'Bool', 'Text', 'Pulse']
const ORDERS: EquipmentPoint['order'][] = ['ABCD', 'CDAB', 'BADC', 'DCBA']
const fresh = (signal: string): EquipmentPoint => ({ signal, area: 'Holding', address: 0, type: 'Float32', order: 'ABCD', length: 0, scale: 1, offset: 0, bit: null, match: null })

/** Gde je u uređaju koji signal. Adrese idu od nule, kako putuju kroz mrežu. */
export function PointsEditor({ points, signals, onChange }: { points: EquipmentPoint[]; signals: DeviceSignal[]; onChange: (points: EquipmentPoint[]) => void }) {
  const set = (index: number, change: Partial<EquipmentPoint>) => onChange(points.map((p, i) => (i === index ? { ...p, ...change } : p)))
  const number = (index: number, key: 'address' | 'scale' | 'offset' | 'length' | 'bit' | 'match', label: string, nullable = false) => (
    <TextInput type="number" step="any" aria-label={label} w={84} value={points[index][key] ?? ''} onChange={(e) => set(index, { [key]: e.currentTarget.value === '' ? (nullable ? null : 0) : Number(e.currentTarget.value) })} />
  )
  const free = signals.find((s) => !points.some((p) => p.signal === s.signal))
  const columns = [t('Signal'), t('Vrsta registra'), t('Adresa (od 0)'), t('Vrsta podatka'), t('Redosled bajtova'), t('Faktor'), t('Pomeraj'), t('Dužina teksta'), t('Bit'), t('Važi za vrednost')]
  return (
    <>
      <div className="scroll">
        <Table className="data" verticalSpacing={5} horizontalSpacing={6}>
          <Table.Thead><Table.Tr>{columns.map((c) => <Table.Th key={c}>{c}</Table.Th>)}<Table.Th /></Table.Tr></Table.Thead>
          <Table.Tbody>
            {points.map((p, i) => (
              <Table.Tr key={i}>
                <Table.Td title={signals.find((s) => s.signal === p.signal)?.description}><NativeSelect aria-label={columns[0]} value={p.signal} onChange={(e) => set(i, { signal: e.currentTarget.value })} data={signals.map((s) => ({ value: s.signal, label: s.required ? `${s.signal} *` : s.signal }))} /></Table.Td>
                <Table.Td><NativeSelect aria-label={columns[1]} value={p.area} onChange={(e) => set(i, { area: e.currentTarget.value as EquipmentPoint['area'] })} data={AREAS.map(([value, label]) => ({ value, label }))} /></Table.Td>
                <Table.Td>{number(i, 'address', columns[2])}</Table.Td>
                <Table.Td><NativeSelect aria-label={columns[3]} value={p.type} onChange={(e) => set(i, { type: e.currentTarget.value as EquipmentPoint['type'] })} data={TYPES} /></Table.Td>
                <Table.Td><NativeSelect aria-label={columns[4]} value={p.order} onChange={(e) => set(i, { order: e.currentTarget.value as EquipmentPoint['order'] })} data={ORDERS} /></Table.Td>
                <Table.Td>{number(i, 'scale', columns[5])}</Table.Td>
                <Table.Td>{number(i, 'offset', columns[6])}</Table.Td>
                <Table.Td>{p.type === 'Text' && number(i, 'length', columns[7])}</Table.Td>
                <Table.Td>{p.type === 'Bool' && number(i, 'bit', columns[8], true)}</Table.Td>
                <Table.Td>{p.type === 'Bool' && number(i, 'match', columns[9], true)}</Table.Td>
                <Table.Td><Button size="compact-sm" aria-label={t('Ukloni {signal}', { signal: p.signal })} onClick={() => onChange(points.filter((_, j) => j !== i))}>×</Button></Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </div>
      <div className="row pad">
        <Button disabled={signals.length === 0} onClick={() => onChange([...points, fresh((free ?? signals[0]).signal)])}>{t('+ Dodaj signal')}</Button>
        {signals.some((s) => s.required && !points.some((p) => p.signal === s.signal)) && (
          <Button onClick={() => onChange([...points, ...signals.filter((s) => s.required && !points.some((p) => p.signal === s.signal)).map((s) => ({ ...fresh(s.signal), type: s.type === 'String' ? ('Text' as const) : s.type === 'Bool' ? ('Bool' as const) : ('Float32' as const), length: s.type === 'String' ? 8 : 0 }))])}>{t('Dodaj sve obavezne')}</Button>
        )}
      </div>
    </>
  )
}
