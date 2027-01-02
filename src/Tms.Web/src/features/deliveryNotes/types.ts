// Tipovi za otpremnice, pisani rukom po DeliveryNote.cs i DeliveryNoteService.cs.
export type NoteStatus = 'Draft' | 'Sending' | 'Sent' | 'Received' | 'Accepted' | 'Partial' | 'Rejected' | 'Error' | 'Paper' | 'Cancelled'
export type Direction = 'Dispatch' | 'Receipt'
export type Transport = 'Own' | 'Carrier' | 'ReceiverTransport' | 'PersonalPickup' | 'PersonalDelivery'
export type PartyData = { name: string; taxId: string | null; registrationNumber: string | null; publicSectorId: string | null; street: string | null; city: string | null; postalCode: string | null; country: string; phone: string | null; email: string | null }
export type Place = { street: string | null; city: string | null; postalCode: string | null; country: string; note: string | null }
export type HazardData = { hazardous: boolean | null; unNumber: string | null; shippingName: string | null; hazardClass: string | null; packingGroup: string | null; tunnelCode: string | null; hazardNumber: string | null; confirmed: boolean }
export type Hazard = { id: number; version: number; productId: number | null; materialId: number | null; data: HazardData; source: string | null; example: boolean; confirmedBy: string | null; confirmedUtc: string | null }
export type HazardView = { hazard: Hazard; name: string; code: string | null; used: boolean }
export type NoteLine = { number: number; productId: number | null; materialId: number | null; name: string; code: string | null; quantity: number; massKg: number; density15: number | null; excise: boolean; hazard: HazardData | null; received: number | null; rejected: number | null; remark: string | null }
export type Step = { atUtc: string; by: string | null; status: NoteStatus; text: string }
export type Note = {
  id: number
  version: number
  number: string
  direction: Direction
  mode: 'Truck' | 'Rail'
  shipmentId: number | null
  partnerId: number | null
  status: NoteStatus
  sender: PartyData
  receiver: PartyData
  carrier: PartyData | null
  from: Place
  to: Place
  transport: Transport
  vehicle: string | null
  driverFirstName: string | null
  driverLastName: string | null
  orderReference: string | null
  remark: string | null
  lines: NoteLine[]
  hazardText: string | null
  createdUtc: string
  plannedStartUtc: string | null
  plannedEndUtc: string | null
  sentUtc: string | null
  startedUtc: string | null
  receiptStartedUtc: string | null
  confirmedUtc: string | null
  receiptNumber: string | null
  receiptUtc: string | null
  officialId: string | null
  simulated: boolean
  paperNumber: string | null
  errorCode: string | null
  errorText: string | null
  viewAttachmentId: number | null
  history: Step[]
}
export type NoteRow = { id: number; number: string; direction: Direction; mode: 'Truck' | 'Rail'; status: NoteStatus; partner: string; goods: string; quantity: number; vehicle: string | null; shipmentId: number | null; shipment: string | null; createdUtc: string; officialId: string | null; simulated: boolean; missing: number; dueOn: string | null; due: string | null; late: boolean; waiting: boolean; problem: boolean }
export type Gap = { field: string; text: string }
export type NoteAction = 'edit' | 'send' | 'paper' | 'start' | 'answer' | 'confirm' | 'receipt' | 'cancel' | 'trial'
export type NoteView = { note: Note; shipment: string | null; gaps: Gap[]; deadline: { kind: string; dueOn: string; text: string } | null; late: boolean; explanation: { why: string; advice: string } | null; waiting: string | null; measured: { line: number; quantityL15: number }[]; actions: NoteAction[]; remarks: string[] }
export type NoteSettings = { id: number; version: number; enabled: boolean; autoSend: boolean; exitWaits: boolean; confirmWorkingDays: number; receiptDays: number; answerDays: number; paperWorkingDays: number; validityDays: number; warnDays: number; startMinutes: number; travelHours: number }
export type NoteState = { simulated: boolean; problem: string | null; readError: string | null; readUtc: string | null; settings: NoteSettings }
export type PartyView = { id: number; version: number; companyId: number | null; data: PartyData; used: boolean }
export type EmcsSource = { id: number; number: string; direction: Direction; partner: string; goods: string; quantityL15: number; officialNumber: string | null; draftId: number | null }
export type EmcsDraft = { id: number; version: number; kind: 'Ie815' | 'Ie818'; reference: string; goods: string; quantity: number } & Record<string, unknown>
export type EmcsView = { draft: EmcsDraft; document: string; officialNumber: string | null; gaps: Gap[] }
