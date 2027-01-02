import type { Lookups } from '../../api/types'
import type { Option } from '../../components/fields'
import { t } from '../../i18n'
import type { Tone } from '../../lib/format'
import type { AssetKind, PermitKind, PermitStatus, PlanState, WorkOrder, WorkOrderStatus, WorkPlace } from './types'

export const MANAGE = 'maintenance.manage'
export const REPORT = 'maintenance.report'
export const REQUEST = 'workpermits.request'
export const APPROVE = 'workpermits.approve'

export const ASSET: Record<AssetKind, string> = {
  Tank: t('Rezervoar'), Arm: t('Ruka'), Bay: t('Ostrvo'), Meter: t('Merilo'), Device: t('Uređaj'), Pump: t('Pumpa'), Filter: t('Filter'), Hose: t('Crevo'), Compressor: t('Kompresor'), Other: t('Drugo'),
}
export const FROM_MASTER: AssetKind[] = ['Tank', 'Arm', 'Bay', 'Meter', 'Device']
export const ORDER_KIND: Record<WorkOrder['kind'], string> = { Fault: t('kvar'), Inspection: t('pregled'), Repair: t('popravka') }
export const ORDER: Record<WorkOrderStatus, [string, Tone]> = { Open: [t('otvoren'), 'info'], InProgress: [t('radi se'), 'warn'], Waiting: [t('čeka se'), 'warn'], Closed: [t('zatvoren'), 'ok'], Cancelled: [t('otkazan'), ''] }
export const PLAN: Record<PlanState, [string, Tone]> = { Ok: [t('u roku'), 'ok'], DueSoon: [t('uskoro'), 'warn'], Overdue: [t('kasni'), 'bad'], Inactive: [t('isključen'), ''] }
export const PERMIT_KIND: Record<PermitKind, string> = {
  General: t('Opšti radovi'), HotWork: t('Vrući radovi'), ConfinedSpace: t('Ulazak u zatvoren prostor'), Height: t('Rad na visini'), Isolation: t('Isključenje energije'), Excavation: t('Iskop'),
}
export const PERMIT: Record<PermitStatus, [string, Tone]> = {
  Requested: [t('čeka odobrenje'), 'warn'], Approved: [t('odobrena'), 'info'], Active: [t('rad u toku'), 'ok'], Suspended: [t('rad prekinut'), 'bad'], Closed: [t('zatvorena'), ''], Rejected: [t('odbijena'), ''], Cancelled: [t('otkazana'), ''],
}

/** Mesta se u izboru pišu kao „Arm:3“, jer iste šifre postoje i među rezervoarima i među rukama. */
export const placeKey = (p: WorkPlace) => `${p.kind}:${p.placeId}`
export const readPlaces = (keys: unknown): WorkPlace[] => (Array.isArray(keys) ? keys : []).map((key) => { const [kind, id] = String(key).split(':'); return { kind: kind as WorkPlace['kind'], placeId: Number(id) } })
export const placeOptions = (L: Lookups): Option[] => [
  ...L.bays.map((x): Option => [`Bay:${x.id}`, t('Ostrvo {name}', { name: x.name })]),
  ...L.arms.map((x): Option => [`Arm:${x.id}`, t('Ruka {name}', { name: x.name })]),
  ...L.tanks.map((x): Option => [`Tank:${x.id}`, t('Rezervoar {name}', { name: x.name })]),
]
export const lines = (text: string) => text.split('\n').map((x) => x.trim()).filter(Boolean)
