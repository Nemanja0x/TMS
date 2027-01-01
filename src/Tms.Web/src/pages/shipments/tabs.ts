import type { ShipmentType } from '../../api/types'
import { t } from '../../i18n'

export const SHIPMENT_TABS: [type: ShipmentType, label: string][] = [
  ['TruckLoading', t('Utovar autocisterni')],
  ['TruckReceipt', t('Prijem (istovar AC)')],
  ['Return', t('Povraćaj robe')],
  ['RailLoading', t('Utovar vagon cisterni')],
  ['RailReceipt', t('Istovar vagon cisterni')],
]

export const isShipmentType = (value: string | null): value is ShipmentType => SHIPMENT_TABS.some(([type]) => type === value)
