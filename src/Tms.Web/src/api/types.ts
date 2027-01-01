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
export type Role = S['Tms.Domain.Role']
export type RailSummary = S['Tms.Application.RailSummary']
export type RailWagonRow = S['Tms.Application.RailWagonRow']
export type WeighingKind = S['Tms.Domain.WeighingKind']
export type QueueSettings = S['Tms.Domain.QueueSettings']
export type KioskShipment = S['Tms.Application.KioskShipment']
export type KioskConfirmation = S['Tms.Application.KioskConfirmation']
export type AutomationStatus = S['Tms.Infrastructure.OpcUa.OpcUaStatusInfo']
export type DisplayContent = S['Tms.Application.DisplayContent']
export type TankOverview = S['Tms.Application.TankOverview']
export type Sublot = S['Tms.Domain.Sublot']
export type StockAdjustment = S['Tms.Domain.StockAdjustment']
export type TankTransfer = S['Tms.Domain.TankTransfer']
export type AdditiveReceipt = S['Tms.Domain.AdditiveReceipt']
export type ArmLiveStatus = S['Tms.Application.ArmLiveStatus']
export type MeterAuthorization = S['Tms.Domain.MeterAuthorization']
export type SimulationSettings = S['Tms.Infrastructure.Simulation.SimulationSettings']
export type DeviceEvent = S['Tms.Infrastructure.Simulation.DeviceEvent']
export type ErpMessage = S['Tms.Infrastructure.Simulation.ErpMessage']
export type ClaimKind = S['Tms.Domain.ClaimKind']
export type TerminalSettings = S['Tms.Domain.TerminalSettings']
export type QualitySpec = S['Tms.Domain.QualitySpec']
export type QualityLimit = S['Tms.Domain.QualityLimit']
export type QualityTest = S['Tms.Domain.QualityTest']
export type Attachment = S['Tms.Domain.Attachment']
export type AttachmentKind = S['Tms.Domain.AttachmentKind']
export type Quota = S['Tms.Domain.Quota']
export type QuotaPeriod = S['Tms.Domain.QuotaPeriod']
export type CreditAccount = S['Tms.Domain.CreditAccount']
export type SlotSchedule = S['Tms.Domain.SlotSchedule']
export type AuditEntry = S['Tms.Domain.AuditEntry']
export type SignInEvent = S['Tms.Domain.SignInEvent']
export type TankSnapshot = S['Tms.Domain.TankSnapshot']
export type TankQuality = S['Tms.Application.TankQuality']
export type QualityCheck = S['Tms.Application.QualityCheck']
export type LiftingCheck = S['Tms.Application.LiftingCheck']
export type QuotaUsage = S['Tms.Application.QuotaUsage']
export type CreditUsage = S['Tms.Application.CreditUsage']
export type Slot = S['Tms.Application.Slot']
export type AppointmentView = S['Tms.Application.AppointmentView']
export type Report = S['Tms.Application.Report']

export type ReportInfo = { id: string; title: string; description: string; hasPeriod: boolean }

export type SystemInfo = {
  /** Prijava karticom je uključena u podešavanjima servisa. */
  cardSignIn?: boolean
  cardNeedsPin?: boolean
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

export type DocumentInfo = { id: number; type: S['Tms.Domain.DocumentType']; title: string; createdUtc: string; printed: boolean; attachmentId?: number | null }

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

/** Vozilo u redu čekanja, sa podacima naloga i planom ruku po komorama. */
export type QueueRow = {
  entry: QueueEntry
  shipmentNumber: string | null
  shipmentStatus: string | null
  registration: string
  bay: string | null
  /** Utovarenost naloga u procentima. */
  progress: number
  /** Plan ruku po komorama; `quantity` i `status` su naručena količina i stanje segmenta koji se toči u tu komoru. */
  plan: { compartmentNo: number; segmentNumber: number; sequence: number; arm: string; armId: number; quantity: number | null; status: string | null }[]
}

export type QueueView = { settings: QueueSettings; entries: QueueRow[] }

/** Ruka sa stanjem točenja (ako se toči) i otvorenim odobrenjem merila. */
export type ArmState = { arm: Arm; live: ArmLiveStatus | null; authorization: MeterAuthorization | null }

export type LightColor = 'Red' | 'Green'

/** Stanje simulatora opreme; postoji samo kada je bar jedan priključak u simulaciji. */
export type SimulatorView = {
  settings: SimulationSettings
  events: DeviceEvent[]
  erpMessages: ErpMessage[]
  lights: { bayId: number; bay: string; entry: LightColor; exit: LightColor }[]
  runs: { armId: number; armName: string; reference: string; target: number; loaded: number }[]
}

/** Pravo koje se dodeljuje ulozi. */
export type Permission = { key: string; description: string }

export type OwnerStock = S['Tms.Application.OwnerStock']
export type OwnerTankStock = S['Tms.Application.OwnerTankStock']
export type OwnerBalance = S['Tms.Application.OwnerBalance']
export type OwnershipTransfer = S['Tms.Domain.OwnershipTransfer']
export type DifferenceShare = S['Tms.Application.DifferenceShare']
export type StockMovementKind = S['Tms.Application.StockMovementKind']
export type ServiceKind = S['Tms.Domain.ServiceKind']
export type ServiceInfo = S['Tms.Api.ServiceInfo']
export type ServicePrice = S['Tms.Domain.ServicePrice']
export type ServiceContract = S['Tms.Domain.ServiceContract']
export type ServiceStatement = S['Tms.Domain.ServiceStatement']
export type StatementCheck = S['Tms.Application.StatementCheck']
export type LoadRequest = S['Tms.Domain.LoadRequest']
export type LoadRequestStatus = S['Tms.Domain.LoadRequestStatus']
export type PortalHome = S['Tms.Application.PortalHome']
export type PortalStock = S['Tms.Application.PortalStock']
export type PortalMovement = S['Tms.Application.PortalMovement']
export type PortalOrder = S['Tms.Application.PortalOrder']
export type PortalShipment = S['Tms.Application.PortalShipment']
export type PortalSlot = S['Tms.Application.PortalSlot']
export type PortalFleet = S['Tms.Application.PortalFleet']
export type PortalLimits = S['Tms.Application.PortalLimits']

export type DailyBalance = S['Tms.Domain.DailyBalance']
export type BalanceDay = S['Tms.Application.BalanceDay']
export type MaterialBalance = S['Tms.Application.MaterialBalance']
export type BalanceRule = S['Tms.Domain.BalanceRule']
export type BalanceTrend = S['Tms.Application.BalanceTrend']
export type BalancePattern = S['Tms.Application.BalancePattern']
export type LossCause = S['Tms.Domain.LossCause']
export type Meter = S['Tms.Domain.Meter']
export type MeterView = S['Tms.Application.MeterView']
export type MeterCalibration = S['Tms.Domain.MeterCalibration']
export type CalibrationPreview = S['Tms.Application.CalibrationPreview']

export type NotificationKind = S['Tms.Domain.NotificationKind']
export type NotificationRule = S['Tms.Domain.NotificationRule']
export type OutboundChannel = S['Tms.Domain.OutboundChannel']
export type OutboundStatus = S['Tms.Domain.OutboundStatus']
export type OutboundMessage = S['Tms.Domain.OutboundMessage']
export type PrinterDevice = S['Tms.Domain.PrinterDevice']
export type DocumentType = S['Tms.Domain.DocumentType']
export type ImportResult = S['Tms.Application.ImportResult']
export type ImportRow = S['Tms.Application.ImportRow']
/** Opis vrste uvoza (`GET /import/kinds`). */
export type ImportKindInfo = { key: string; title: string; fields: { key: string; label: string; required: boolean; hint: string | null }[] }

export type Vessel = S['Tms.Domain.Vessel']
export type Berth = S['Tms.Domain.Berth']
export type VesselCall = S['Tms.Domain.VesselCall']
export type VesselCargo = S['Tms.Domain.VesselCargo']
export type VesselCallRow = S['Tms.Api.VesselCallRow']
export type VesselCallView = S['Tms.Application.VesselCallView']
export type VesselStep = S['Tms.Application.VesselStep']
export type Laytime = S['Tms.Domain.Rules.LaytimeResult']
export type ChecklistTemplate = S['Tms.Domain.ChecklistTemplate']
export type CheckAnswer = S['Tms.Domain.CheckAnswer']
export type BulkMovement = S['Tms.Domain.BulkMovement']
export type BulkProgress = S['Tms.Application.BulkProgress']
export type BulkFinding = S['Tms.Application.BulkFinding']
export type Pipeline = S['Tms.Domain.Pipeline']
export type PipelineBatch = S['Tms.Domain.PipelineBatch']
export type BatchView = S['Tms.Application.BatchView']
export type RailBoard = S['Tms.Application.RailBoard']
export type RailWagonSpot = S['Tms.Application.RailWagonSpot']

export type CredentialType = S['Tms.Domain.CredentialType']
export type Credential = S['Tms.Domain.Credential']
export type CredentialView = S['Tms.Application.CredentialView']
export type Readiness = S['Tms.Api.Readiness']
export type CountryPack = S['Tms.Domain.Rules.CountryPack']
export type ExciseDocument = S['Tms.Domain.ExciseDocument']
export type ExciseRate = S['Tms.Domain.ExciseRate']
export type ExciseReturn = S['Tms.Application.ExciseReturn']
export type ExciseLine = S['Tms.Application.ExciseLine']
export type BioLot = S['Tms.Domain.BioLot']
export type BioLotView = S['Tms.Application.BioLotView']
export type BioClaim = S['Tms.Domain.BioClaim']
export type BioBalance = S['Tms.Application.BioBalance']
export type Document = S['Tms.Domain.Document']

export type LateEntry = S['Tms.Domain.LateEntry']
export type CenterInbox = S['Tms.Domain.CenterInbox']
export type CenterOrder = S['Tms.Domain.CenterOrder']
export type CenterSite = S['Tms.Domain.CenterSite']
export type CenterOverview = S['Tms.Api.CenterOverview']
export type CenterSummary = S['Tms.Api.CenterSummary']
export type CenterStatus = S['Tms.Application.CenterStatus']
export type NodeStatus = S['Tms.Application.NodeStatus']
export type NodePeer = S['Tms.Application.NodePeer']
export type NodeSwitch = S['Tms.Application.NodeSwitch']

export type Equipment = S['Tms.Domain.Equipment']
export type EquipmentPoint = S['Tms.Domain.EquipmentPoint']
export type DeviceProtocol = S['Tms.Domain.DeviceProtocol']
export type EquipmentView = S['Tms.Application.EquipmentView']
export type EquipmentReading = S['Tms.Application.EquipmentReading']
export type DeviceSignal = S['Tms.Application.DeviceSignal']
export type DeviceValue = S['Tms.Application.DeviceValue']
export type SlotSuggestion = S['Tms.Application.SlotSuggestion']

export type AiKind = S['Tms.Domain.AiKind']
export type AiTask = S['Tms.Api.AiTaskView']
export type AiTable = S['Tms.Api.AiTable']
export type AiProposal = Omit<S['Tms.Api.AiProposalView'], 'payload'> & { payload: Record<string, unknown> }
export type AiState = S['Tms.Application.AiState']
export type AiAccuracy = S['Tms.Application.AiAccuracy']
export type AttentionItem = S['Tms.Application.AttentionItem']
export type QueueProposal = Omit<S['Tms.Api.QueueProposal'], 'proposal'> & { proposal?: AiProposal | null }
export type QueueStep = S['Tms.Application.QueueStep']
export type ShiftHandover = S['Tms.Domain.ShiftHandover']
