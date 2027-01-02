// Tipovi odgovora za više terminala i bezbednost, pisani ručno uz rute u SitesEndpoints.cs.
export type SiteGoods = { code: string; name: string; availableL15: number }
export type SiteReport = {
  atUtc: string
  days: number
  loads: number
  loadMinutes: number | null
  waitMinutes: number | null
  interrupted: number
  lossL: number | null
  throughputL: number | null
  unmeasuredDays: number
  problemsNow: number
  problemsToday: number
  problems: string[]
  goods: SiteGoods[]
  demo: boolean
}
export type SiteTank = { name: string; material: string | null; volumeL: number; capacityL: number }
export type SiteRow = {
  site: { code: string; name: string; lastSeenUtc: string | null; openShipments: number; inQueue: number; loadsToday: number; loadedTodayL15: number; tanks: SiteTank[] }
  online: boolean
  minutesAgo: number | null
  report: SiteReport | null
  shipped7: number
  received7: number
  waitingOrders: number
  refusedOrders: number
}
export type SiteRules = { id: number; version: number; lateMinutes: number; maxQueue: number }
export type SitesView = { sites: SiteRow[]; rules: SiteRules; suggestions: number }
export type SiteFinding = { metric: 'load' | 'wait' | 'loss'; site: string; text: string; evidence: string[] }
export type SitesComparison = { findings: SiteFinding[]; missing: string[]; days: number; note: string }
export type OrderItem = { orderNumber: string; customerCode: string; receiverCode: string | null; address: string | null; productCode: string; quantityL15: number; compartment: number; exactQuantity: boolean }
export type LoadingOrder = { shipmentNumber: string; invalid: boolean; carrierCode: string; vehicleRegistration: string; driverName: string | null; validTo: string | null; items: OrderItem[] }
export type SiteOrder = { id: number; site: string; siteName: string; shipmentNumber: string; status: 'Waiting' | 'Accepted' | 'Refused'; result: string | null; createdUtc: string; answeredUtc: string | null; cancels: boolean; latest: boolean; done: boolean; order: LoadingOrder }
export type SiteOption = { code: string; name: string; inQueue: number; waitMinutes: number | null }
export type Suggestion = { orderId: number; shipmentNumber: string; from: string; fromName: string; status: SiteOrder['status']; reasons: string[]; options: SiteOption[]; needsCancel: boolean }
export type Reroute = { id: number; shipmentNumber: string; fromSite: string; toSite: string | null; reasons: string[]; status: 'Cancelling' | 'Sent' | 'Failed' | 'Dismissed'; result: string | null; decidedBy: string | null; atUtc: string }
export type SiteOrders = { orders: SiteOrder[]; suggestions: Suggestion[]; reroutes: Reroute[] }
export type OrderCheck = { problems: string[]; options: SiteOption[] }

export type FactorState = { needs: 'Code' | 'Setup' | null; active: boolean; activatedUtc: string | null; codesLeft: number; required: boolean }
export type Finding = { code: string; level: 'High' | 'Medium' | 'Low'; text: string; advice: string; route: string | null; items: string[] }
export type ChainCheck = { ok: boolean; checked: number; firstProblem: number | null; text: string; sealedFromUtc: string | null; lastHash: string | null }
export type SecurityOverview = { atUtc: string; findings: Finding[]; users: number; withSecondFactor: number; companySignIn: boolean; chain: ChainCheck }
export type GroupRole = { group: string; roleId: number; note: string | null }
export type SecuritySettings = {
  id: number
  version: number
  secondFactorRoles: number[]
  secondFactorPortal: boolean
  approvals: string[]
  approvalHours: number
  inactiveDays: number
  keyMaxAgeDays: number
  groups: GroupRole[]
  localRestricted: boolean
  localUsers: number[]
}
export type Named = { id: number; name: string }
export type SettingsView = { settings: SecuritySettings; kinds: { key: string; title: string; holders: number }[]; roles: Named[]; employees: Named[] }
export type CompanyIdentity = { id: number; version: number; issuer: string; subject: string; userId: number | null; email: string | null; name: string | null; groups: string[]; lastSeenUtc: string; linkedBy: string | null }
export type Approval = {
  id: number
  title: string
  kind: string
  changes: { field: string; old: string | null; new: string | null }[]
  proposedBy: string | null
  createdUtc: string
  expiresUtc: string
  status: 'Waiting' | 'Approved' | 'Refused' | 'Withdrawn' | 'Expired'
  decidedBy: string | null
  decidedUtc: string | null
  reason: string | null
  mine: boolean
  canDecide: boolean
}
