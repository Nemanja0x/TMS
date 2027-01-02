// Tipovi odgovora servisa za mešanje i druge vrste robe (src/Tms.Application/Features/Blending).
export type BlendStatus = 'Draft' | 'Approved' | 'InProgress' | 'Mixing' | 'AwaitingSample' | 'Released' | 'Cancelled'
export type RuleKind = 'Volume' | 'Mass' | 'Index' | 'Approximate'
export type Verdict = 'Allowed' | 'AfterCleaning' | 'Forbidden'
type Rec = { id: number; version: number }

export type BlendSettings = Rec & { separateApprover: boolean; previousCargoCheck: boolean; lineShareTolerance: number | null; additiveTolerancePercent: number | null }
export type PropertyRule = Rec & { property: string; kind: RuleKind; points: { value: number; index: number }[]; source: string | null }
export type Formula = Rec & { materialId: number; parts: { materialId: number; minPercent: number | null; maxPercent: number | null }[]; note: string | null }

export type BlendComponent = { line: number; sourceTankId: number; materialId: number; ownerId: number; plannedL15: number; actualL15: number | null; bookedUtc: string | null; bookedBy: string | null }
export type BlendOrder = Rec & {
  number: string; status: BlendStatus; tankId: number; materialId: number; components: BlendComponent[]; mixingMinutes: number; note: string | null; createdUtc: string; createdBy: string | null
  approvedUtc: string | null; approvedBy: string | null; approvalReason: string | null; measuredStartL: number | null; measuredEndL: number | null; cancelReason: string | null
}
export type BlendLine = { sourceTankId: number; ownerId: number; plannedL15: number }
export type BlendInput = { tankId: number; components: BlendLine[]; mixingMinutes: number; note: string | null; version: number }
export type Finding = { level: 'Stop' | 'Reason' | 'Warning'; text: string; advice: string | null }
export type Estimate = { property: string; unit: string | null; value: number | null; kind: RuleKind; hasRule: boolean; approximate: boolean; min: number | null; max: number | null; state: 'Ok' | 'Below' | 'Above' | 'Unknown' | 'NoLimit'; note: string; labValue: number | null }
export type BlendView = {
  order: BlendOrder; tank: string; material: string; heelL15: number; roomL: number; findings: Finding[]; estimates: Estimate[]; notes: string[]; mixedFromUtc: string | null
  trace: { sourceTank: string; sourceSublot: string; owner: string; material: string; quantityL15: number; sublot: string; transfer: string }[]
  bio: { kind: string; sourceL15: number; bookedL15: number }[]
}

export type OptimizeSource = { tankId: number | null; ownerId: number | null; maxL15: number | null; pricePer1000: number | null }
export type OptimizeResult = {
  feasible: boolean; summary: string; cost: number | null; currency: string; estimates: Estimate[]; conflicts: string[]; warnings: string[]; draft: BlendInput | null
  items: { tankId: number; tank: string; ownerId: number; owner: string; material: string; quantityL15: number; sharePercent: number; pricePer1000: number; cost: number }[]
  binding: { text: string; value: number | null; limit: number | null; saving: number | null }[]
}
export type ConversionKind = 'Downgrade' | 'Rework'
export type ConversionInput = { kind: ConversionKind; sourceTankId: number; targetTankId: number; targetMaterialId: number; ownerId: number | null; quantityL15: number; reason: string | null; testId: number | null; sampleRequired: boolean }
export type Idea = { tankId: number; tank: string; material: string; problem: string; kind: 'Blend' | 'Downgrade' | 'Laboratory'; text: string; reason: string; saving: number | null; currency: string; estimates: Estimate[]; draft: BlendInput | null; conversion: ConversionInput | null }
export type Conversion = Rec & {
  number: string; kind: ConversionKind; status: 'Requested' | 'Booked' | 'Rejected' | 'Reversed'; sourceTankId: number; sourceMaterialId: number; targetTankId: number; targetMaterialId: number; ownerId: number | null; quantityL15: number
  reason: string; sampleRequired: boolean; requestedUtc: string; requestedBy: string | null; decidedUtc: string | null; decidedBy: string | null; decisionNote: string | null
}

export type Compatibility = Rec & { previousMaterialId: number; nextMaterialId: number; scope: 'Both' | 'Tank' | 'Compartment'; verdict: Verdict; steps: string[]; note: string | null }
export type Changeover = Rec & { number: string; status: 'Open' | 'Done' | 'Cancelled'; tankId: number; steps: { text: string; doneUtc: string | null; doneBy: string | null }[]; verdict: Verdict | null; certificateNumber: string | null; certificateBy: string | null; certificateDate: string | null; startedUtc: string; finishedUtc: string | null }
export type ChangeoverView = { changeover: Changeover; tank: string; from: string; to: string; lastGoods: { materialId: number; material: string; firstUtc: string; lastUtc: string }[] }
export type CargoDeclaration = Rec & { unitId: number; compartmentNo: number; materialId: number | null; cargo: string | null; unloadedUtc: string | null; cleaningCertificate: string | null; cleanedUtc: string | null; atUtc: string; declaredBy: string | null }
export type CargoCheck = { compartment: number; unit: string | null; product: string; last: { name: string; atUtc: string; source: string; certificate: string | null; cleanedUtc: string | null } | null; verdict: Verdict | null; problem: string | null }

export type GoodsProfile = Rec & {
  materialId: number; unNumber: string | null; hazardClass: string | null; packingGroup: string | null; minTemperatureC: number | null; maxTemperatureC: number | null; heatingRequired: boolean; nitrogenRequired: boolean
  minPressureBar: number | null; maxPressureBar: number | null; maxFillPercent: number | null; pricePer1000: number | null; downgradeToMaterialId: number | null; note: string | null
}
export type ConditionRow = {
  tankId: number; tank: string; materialId: number; material: string; profile: GoodsProfile | null; temperatureC: number | null; temperatureUtc: string | null; pressureBar: number | null; pressureUtc: string | null
  fillPercent: number; fillEntered: boolean; nitrogenOn: boolean | null; heatingOn: boolean | null; warnings: string[]
}

export type RecipeRow = { productId: number; product: string; recipe: string; arms: string[]; findings: Finding[] }
export type LineShare = { materialId: number; material: string; isAdditive: boolean; planned: number; actual: number | null; deviation: number | null; outside: boolean | null }
export type LineRow = { transactionId: number; reference: string; shipment: string; product: string; arm: string | null; endedUtc: string; netVolumeL15: number; shares: LineShare[]; measured: boolean; outside: boolean | null; note: string; reading: (Rec & { parts: { materialId: number; measuredL: number }[]; note: string | null }) | null }

export type VapourFactor = Rec & { materialId: number; loadingGPerM3: number; receiptGPerM3: number; standingGPerDay: number; recoveryPercent: number; source: string }
export type VapourRun = Rec & { unit: string; state: 'Running' | 'Stopped' | 'Fault'; fromUtc: string; toUtc: string | null; recoveredL: number | null; note: string | null; operator: string | null }
export type VapourReport = {
  from: string; to: string; missing: string[]; notes: string[]
  rows: { materialId: number; material: string; loadedL: number; receivedL: number; emittedKg: number; recoveredKg: number; standingKg: number; remainingKg: number; source: string }[]
  units: { unit: string; runningHours: number; faultHours: number; unknownHours: number; recoveredL: number }[]
}
