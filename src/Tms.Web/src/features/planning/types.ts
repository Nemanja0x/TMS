// Oblici koje vraća servis za planiranje. Pisani su ručno; `schema.d.ts` se pravi jednom, na kraju.
export type PlanSource = 'Vessel' | 'Pipeline' | 'Rail' | 'Truck' | 'Transfer' | 'Blend'
export type PlanIssue = { key: string; kind: string; atUtc: string; untilUtc: string | null; text: string; advice: string; route: string; quantityL: number | null; materialId: number | null; moves: string[]; visits: number[] }
export type PlanGoodsDay = { day: string; expected: number; low: number; high: number; known: number; inL: number; outL: number; closeL: number; highDemandCloseL: number }
export type PlanOrder = { needDay: string; latestDay: string | null; late: boolean; quantityL: number; reasons: string[] }
export type PlanArrival = { label: string; atUtc: string; quantityL: number; missingRoomL: number; roomFromUtc: string | null }
export type PlanGoods = {
  materialId: number; name: string; stockL: number; notReleasedL: number; capacityL: number; safetyL: number; undatedInL: number; leadDays: number | null
  basis: 'None' | 'Average' | 'Weekly'; historyDays: number; dailyL: number; trendPercent: number | null; checks: number
  days: PlanGoodsDay[]; lowUtc: string | null; outUtc: string | null; earliestOutUtc: string | null; order: PlanOrder | null; nextArrival: PlanArrival | null; explanation: string[]
}
export type PlanTank = { tankId: number; name: string; materialId: number; capacityL: number; inService: boolean; active: boolean; closeL: number[] }
export type PlanMove = { key: string; source: PlanSource; sourceId: number; label: string; lane: string; direction: 'Receipt' | 'Dispatch'; materialId: number; quantityL: number; startUtc: string; endUtc: string; route: string; tanks: { tankId: number; quantityL: number }[]; conflict: boolean }
export type PlanSlot = { startUtc: string; endUtc: string; vehicles: number; capacity: number; conflict: boolean }
export type PlanClosure = { key: string; kind: 'Permit' | 'Blend'; place: string; label: string; fromUtc: string; toUtc: string; route: string; conflict: boolean }
export type PlanLoad = { day: string; vehicles: number; capacity: number }
export type PlanResult = { nowUtc: string; days: string[]; goods: PlanGoods[]; tanks: PlanTank[]; moves: PlanMove[]; slots: PlanSlot[]; load: PlanLoad[]; issues: PlanIssue[]; closures: PlanClosure[] }
export type Place = { id: number; name: string }
export type Board = { computedUtc: string | null; error: string | null; plan: PlanResult | null; arms: Place[]; bays: Place[] }

export type PlanTaskKind = 'Transfer' | 'Appointment' | 'BatchOrder' | 'People' | 'Purchase' | 'Advice'
export type PlanTask = { key: string; kind: PlanTaskKind; status: 'Open' | 'Accepted' | 'Rejected'; dueUtc: string; text: string; reason: string; saving: string; route: string; decidedBy: string | null; decidedUtc: string | null; note: string | null; result: string | null }
export type DayPlan = { version: number; day: string | null; computedUtc: string | null; tasks: { task: PlanTask; permission: string | null }[] }

export type GoodsChange = { materialId: number; name: string; lowBefore: string | null; lowAfter: string | null; outBefore: string | null; outAfter: string | null; orderBefore: string | null; orderAfter: string | null; lowestBeforeL: number; lowestAfterL: number }
export type WhatIf = { difference: { goods: GoodsChange[]; added: PlanIssue[]; removed: PlanIssue[]; peakLoadBefore: number | null; peakLoadAfter: number | null }; plan: PlanResult }

export type Accuracy = {
  goods: { materialId: number; name: string; daysAhead: number; count: number; trials: number; averageErrorL: number; errorPercent: number | null; biasPercent: number | null; inRangePercent: number }[]
  days: Record<string, { day: string; actualL: number; expectedL: number; lowL: number; highL: number; trial: boolean }[]>
}
export type SupplyRule = { id: number; version: number; materialId: number; leadDays: number | null; safetyStockL: number | null; lotL: number | null; note: string | null }
export type PlanSettings = { settings: Record<string, unknown>; rules: SupplyRule[] }

/** Pravo za podešavanja, račun i odluke o planu dana. */
export const MANAGE = 'planning.manage'
