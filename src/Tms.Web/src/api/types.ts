// Tipovi API-ja. Zapisi iz domena dolaze iz schema.d.ts, koji se pravi iz Swagger opisa servisa (`npm run gen:api`).
// Ovde su samo kratka imena i omotači koje servis vraća kao bezimene objekte.
import type { components } from './schema'

type S = components['schemas']

export type Shipment = S['Tms.Domain.Shipment']
export type Segment = S['Tms.Domain.Segment']
export type ShipmentType = S['Tms.Domain.ShipmentType']
export type ShipmentStatus = S['Tms.Domain.ShipmentStatus']
export type SegmentStatus = S['Tms.Domain.SegmentStatus']
export type TankMeasurement = S['Tms.Domain.TankMeasurement']
export type Transaction = S['Tms.Domain.Transaction']
export type QueueEntry = S['Tms.Domain.QueueEntry']
export type ErpPosting = S['Tms.Domain.ErpPosting']
export type LogEntry = S['Tms.Domain.LogEntry']
export type Deviation = S['Tms.Domain.Rules.Deviation']
export type Order = S['Tms.Domain.Order']
export type Company = S['Tms.Domain.Company']
export type Material = S['Tms.Domain.Material']
export type Product = S['Tms.Domain.Product']
export type Person = S['Tms.Domain.Person']
export type TransportUnit = S['Tms.Domain.TransportUnit']
export type Vehicle = S['Tms.Domain.Vehicle']
export type Consist = S['Tms.Domain.Consist']
export type Tank = S['Tms.Domain.Tank']
export type Bay = S['Tms.Domain.Bay']
export type Arm = S['Tms.Domain.Arm']
export type UserInfo = S['Tms.Application.UserInfo']
export type RailSummary = S['Tms.Application.RailSummary']
export type RailWagonRow = S['Tms.Application.RailWagonRow']
export type WeighingKind = S['Tms.Domain.WeighingKind']
export type ClaimKind = S['Tms.Domain.ClaimKind']

export type SystemInfo = {
  name: string
  version: string
  ports: Record<string, 'Simulation' | 'Production'>
  simulation: boolean
}

export type PasswordPolicy = { description: string }

export type Lookups = {
  companies: Company[]
  materials: Material[]
  products: Product[]
  persons: Person[]
  transportUnits: TransportUnit[]
  vehicles: Vehicle[]
  consists: Consist[]
  tanks: Tank[]
  bays: Bay[]
  arms: Arm[]
}

export type ShipmentRow = { shipment: Shipment; registration: string; driver: string; carrier: string }

export type DocumentInfo = { id: number; type: S['Tms.Domain.DocumentType']; title: string; createdUtc: string; printed: boolean }

export type ReceiptComparison = {
  declaredL15: number
  declaredKg: number | null
  allowedL15: number
  allowedPercent: number
  meter: Deviation
}

export type ShipmentDetail = ShipmentRow & {
  transactions: Transaction[]
  documents: DocumentInfo[]
  comparison: ReceiptComparison | null
  queue: QueueEntry | null
  erp: ErpPosting[]
  controlQuantityL: number | null
  log: LogEntry[]
}
