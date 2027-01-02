// Tipovi odgovora za funkciju, pisani ručno.
export type DriverLinkView = { id: number; version: number; createdUtc: string; createdBy: string | null; expiresUtc: string; lastUsedUtc: string | null }
export type TripRow = {
  shipmentId: number | null
  appointmentId: number | null
  number: string | null
  type: string | null
  vehicle: string
  carrier: string
  driver: string | null
  status: string | null
  startUtc: string | null
  link: DriverLinkView | null
  safetyConfirmed: boolean
  check: 'None' | 'Open' | 'Done'
}
export type CreatedLink = { id: number; url: string; expiresUtc: string; qrSize: number; qrPath: string }
export type DriverSettings = { id: number; version: number; publicUrl: string | null; linkHours: number; checkInFromPhone: boolean; safetyText: string | null; safetyTextEn: string | null; safetyVersion: number }
export type SignatureRow = { signature: { id: number; shipmentId: number; documentTitle: string; signerName: string; drawing: string; contentHash: string; atUtc: string; pinChecked: boolean }; matches: boolean }

export type Answer = 'Open' | 'Yes' | 'No' | 'NotApplicable'
export type Trip = {
  terminal: string
  number: string | null
  type: string | null
  status: string | null
  vehicle: string
  carrier: string
  driver: string | null
  pinRequired: boolean
  linkUntil: string
  appointment: { from: string; to: string; status: string } | null
  permits: { type: string; name: string; state: 'Valid' | 'DueSoon' | 'Expired' | 'Missing'; validUntil: string | null; blocking: boolean }[]
  problems: string[]
  queue: { number: number; status: string; ahead: number; waitMinutes: number | null; bay: string | null; reason: string | null } | null
  canCheckIn: boolean
  cargo: { compartment: number; product: string; quantityL15: number; loadedL15: number; status: string; customer: string; address: string | null }[]
  safety: { version: number; text: string; confirmedAt: string | null } | null
  check: { name: string; items: { no: number; text: string; answer: Answer; note: string | null }[] } | null
  checkAvailable: boolean
  checkRequired: boolean
  documents: { id: number; title: string; canSign: boolean; signedAt: string | null }[]
  duty: { name: string; phone: string } | null
}
export type TripDocument = { id: number; title: string; html: string | null; contentHash: string | null }

export type Fill = { compartmentNo: number; orderId: number; productId: number; quantityL15: number }
export type CargoPlan = {
  fills: Fill[]
  findings: { kind: 'Blocks' | 'NotChecked' | 'Note'; text: string }[]
  axles: { unit: string; frontKg: number; rearKg: number; frontMaxKg: number | null; rearMaxKg: number | null }[]
  cargoKg: number | null
  acceptable: boolean
}
export type Proposal = {
  shipmentId: number
  version: number
  number: string
  vehicle: string
  editable: boolean
  compartments: { number: number; unit: string; capacityL: number; previous: string | null; fromHistory: boolean }[]
  current: CargoPlan
  proposal: CargoPlan
  products: Record<string, string>
  orders: Record<string, string>
}
export type Declared = { compartmentNo: number; productId: number | null; cleaned: boolean }
export type LoadLimit = { id: number; version: number; unitId: number; maxFillPercent: number | null; noFillFromPercent: number | null; noFillToPercent: number | null; loadTemperatureC: number | null; frontMaxKg: number | null; rearMaxKg: number | null; positions: { compartmentNo: number; centerM: number }[]; note: string | null }
export type MixBan = { id: number; version: number; kind: 'AfterInCompartment' | 'SameVehicle'; firstProductId: number; secondProductId: number; allowedAfterCleaning: boolean; reason: string | null }

export type UnattendedPlan = {
  id: number
  version: number
  name: string
  active: boolean
  days: string[]
  startMinute: number
  endMinute: number
  stopBeforeEndMinutes: number
  maxQuantityL15: number
  dutyName: string
  dutyPhone: string
  escalationName: string | null
  escalationPhone: string | null
  stoppedUtc: string | null
  stopReason: string | null
  crewUntilUtc: string | null
}
export type Unattended = {
  plans: UnattendedPlan[]
  current: { planId: number; endUtc: string; stopUtc: string; stopping: boolean } | null
  alerts: { id: number; version: number; shipmentId: number | null; text: string; raisedUtc: string; escalatedUtc: string | null; takenUtc: string | null; takenBy: string | null }[]
}
