// Oblici podataka za održavanje i dozvole za rad; odgovaraju zapisima iz Tms.Domain/Features/Maintenance.

export type AssetKind = 'Tank' | 'Arm' | 'Bay' | 'Meter' | 'Device' | 'Pump' | 'Filter' | 'Hose' | 'Compressor' | 'Other'
export type WorkPlace = { kind: 'Tank' | 'Arm' | 'Bay'; placeId: number }
export type MaintenanceAsset = {
  id: number; version: number; name: string; kind: AssetKind; targetId: number | null; location: string | null; manufacturer: string | null; model: string | null
  serialNumber: string | null; installedOn: string | null; affects: WorkPlace[]; active: boolean; note: string | null
}
export type PlanState = 'Ok' | 'DueSoon' | 'Overdue' | 'Inactive'
export type AssetView = { asset: MaintenanceAsset; places: string[]; closed: boolean; openOrder: string | null; openOrders: number; worst: PlanState | null }
export type MaintenancePlan = {
  id: number; version: number; assetId: number; name: string; everyDays: number; everyVolumeL: number; everyLoads: number; warnDays: number; needsShutdown: boolean
  checklist: string[]; lastDoneUtc: string; active: boolean; note: string | null
}
export type PlanView = {
  plan: MaintenancePlan; assetName: string; openOrder: string | null; counted: boolean
  due: { state: PlanState; dueOn: string | null; daysLeft: number | null; liters: number; litersLeft: number | null; loads: number; loadsLeft: number | null }
}
export type WorkOrderStatus = 'Open' | 'InProgress' | 'Waiting' | 'Closed' | 'Cancelled'
export type WorkCheck = { text: string; ok: boolean | null; note: string | null }
export type WorkOrder = {
  id: number; version: number; number: string; kind: 'Fault' | 'Inspection' | 'Repair'; status: WorkOrderStatus; assetId: number; title: string; description: string | null
  reportedBy: string | null; reportedUtc: string; assignedTo: string | null; dueOn: string | null; startedUtc: string | null; closedUtc: string | null; closedBy: string | null
  outOfService: boolean; waitingFor: string | null; finding: string | null; otherCost: number; checks: WorkCheck[]
  entries: { atUtc: string; by: string | null; hours: number; note: string | null }[]; parts: { partId: number; name: string; quantity: number; unitPrice: number }[]
}
export type WorkOrderView = { order: WorkOrder; assetName: string; cost: number; late: boolean; places: string[]; hours: number; evidence: string[] }
export type WorkOrderResult = { order: WorkOrder; warnings: string[] }
export type SparePart = { id: number; version: number; name: string; code: string | null; unit: string; stock: number; minimum: number; unitPrice: number; shelf: string | null; active: boolean; note: string | null }
export type PartView = { part: SparePart; low: boolean }
export type Signal = { key: string; kind: string; assetName: string; title: string; evidence: string[]; advice: string }
export type Overview = { signals: Signal[]; openOrders: number; outOfService: number; overdueInspections: number; dueSoon: number; lowParts: number }
export type FaultChoice = { kind: AssetKind; assetId: number | null; targetId: number | null; name: string; within: string | null }
export type FaultReading = { asset: FaultChoice | null; candidates: FaultChoice[]; title: string; description: string; suggestOutOfService: boolean; findings: string[]; byRules: boolean; jobId: string | null; noModel: string | null }
export type MaintenanceSettings = { id: number; version: number; hourlyRate: number; flowDropPercent: number; flowLoads: number; interruptions: number; balanceDays: number; repeatedFaults: number }
export type AssetReport = {
  assetId: number; name: string; orders: number; lateInspections: number; partsCost: number; hours: number; cost: number
  reliability: { downHours: number; availabilityPercent: number | null; faults: number; hoursBetweenFaults: number | null; hoursToRepair: number | null }
}
export type MaintenanceReport = { assets: AssetReport[]; lateInspections: number; cost: number; faults: number }

export type PermitKind = 'General' | 'HotWork' | 'ConfinedSpace' | 'Height' | 'Isolation' | 'Excavation'
export type PermitStatus = 'Requested' | 'Approved' | 'Active' | 'Suspended' | 'Closed' | 'Rejected' | 'Cancelled'
export type GasLimit = { gas: string; unit: string; min: number | null; max: number | null }
export type PermitType = {
  id: number; version: number; name: string; kind: PermitKind; measures: string[]; gasRequired: boolean; gasLimits: GasLimit[]; gasRepeatMinutes: number
  isolationRequired: boolean; maxHours: number; active: boolean; note: string | null
}
export type WorkPermit = {
  id: number; version: number; number: string; typeId: number; status: PermitStatus; workOrderId: number | null; work: string; location: string; places: WorkPlace[]
  contractor: string | null; responsible: string | null; validFromUtc: string; validToUtc: string; requestedBy: string | null; approvedBy: string | null; conflictNote: string | null; note: string | null
  measures: { text: string; doneUtc: string | null; doneBy: string | null }[]
  gas: { atUtc: string; gas: string; unit: string; value: number; min: number | null; max: number | null; ok: boolean; instrument: string | null; by: string | null }[]
  isolations: { point: string; method: string | null; lockNumber: string | null; isolatedUtc: string | null; isolatedBy: string | null; restoredUtc: string | null; restoredBy: string | null }[]
  events: { atUtc: string; status: PermitStatus; by: string | null; note: string | null }[]
}
export type PermitView = {
  permit: WorkPermit; typeName: string; kind: PermitKind; places: string[]; areaClosed: boolean; expired: boolean; gasProblem: string | null; conflicts: string[]; running: string[]
  mayApprove: boolean; orderNumber: string | null; gasLimits: GasLimit[]
}
