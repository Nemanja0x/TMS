import type { ShipmentType } from '../../api/types'

export const SHIPMENT_TABS: [type: ShipmentType, label: string][] = [
  ['TruckLoading', 'Utovar autocisterni'],
  ['TruckReceipt', 'Prijem (istovar AC)'],
  ['Return', 'Povraćaj robe'],
  ['RailLoading', 'Utovar vagon cisterni'],
  ['RailReceipt', 'Istovar vagon cisterni'],
]

export const isShipmentType = (value: string | null): value is ShipmentType => SHIPMENT_TABS.some(([type]) => type === value)
