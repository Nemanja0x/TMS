// Nazivi i izbori za uređaje koji se povezuju neposredno (docs/oprema.md).
import type { DeviceProtocol, Equipment, EquipmentPoint, EquipmentView, Lookups } from '../api/types'
import type { Option } from '../components/FieldForm'
import { t } from '../i18n'
import type { Tone } from './format'

type Target = Equipment['target']
export const TARGET: Record<Target, string> = { Tank: t('Rezervoar'), Scale: t('Vaga'), Arm: t('Ruka'), Bay: t('Ostrvo'), Gate: t('Rampa') }
export const PROTOCOL: Record<DeviceProtocol, string> = {
  ModbusTcp: t('Modbus TCP'),
  AccuLoad: t('AccuLoad III (računar protoka)'),
  MtSics: t('MT-SICS (vaga odgovara na upit)'),
  ToledoContinuous: t('Toledo continuous (vaga sama šalje)'),
  VeederRoot: t('Veeder-Root TLS (konzola nivoa)'),
}
export const PROTOCOLS: Record<Target, DeviceProtocol[]> = { Tank: ['ModbusTcp', 'VeederRoot'], Scale: ['MtSics', 'ToledoContinuous', 'ModbusTcp'], Arm: ['AccuLoad', 'ModbusTcp'], Bay: ['ModbusTcp'], Gate: ['ModbusTcp'] }
/** Uobičajen port; za serijske uređaje zavisi od pretvarača, pa se proverava. */
export const PORT: Record<DeviceProtocol, number> = { ModbusTcp: 502, AccuLoad: 502, MtSics: 8000, ToledoContinuous: 8000, VeederRoot: 10001 }
/** Veličine koje se upoređuju sa pokazivačem uređaja. */
export const COMPARE: Record<string, string> = { Level: t('Nivo, mm'), Temperature: t('Temperatura, °C'), Volume: t('Zapremina, L'), Weight: t('Masa, kg') }

const named = (list: { id: number; name?: string | null }[]): Option[] => list.map((x) => [x.id, x.name ?? `#${x.id}`])
export const places = (L: Lookups, target: Target): Option[] =>
  target === 'Tank' ? named(L.tanks) : target === 'Arm' ? named(L.arms) : target === 'Bay' ? named(L.bays) : target === 'Gate' ? [[0, t('Ulazna rampa')], [2, t('Čitač kod dokumenata')], [3, t('Izlazna rampa')]] : []

export const deviceState = (d: EquipmentView): [string, Tone] =>
  !d.equipment.active ? [t('isključen'), ''] : !d.live ? [t('priključak je u simulaciji'), 'info'] : !d.state || (!d.state.online && !d.state.error) ? [t('povezuje se'), 'warn'] : d.state.online ? [t('na vezi'), 'ok'] : [t('ne javlja se'), 'bad']

/** Opis sa ispravljenim tačkama; ostale tačke ostaju kako su bile. */
export const withFixes = (points: EquipmentPoint[], fixes: EquipmentPoint[]) => points.map((p) => fixes.find((f) => f.signal === p.signal) ?? p)
