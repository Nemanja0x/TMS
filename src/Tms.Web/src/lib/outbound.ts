import type { DocumentType, NotificationKind, OutboundChannel, OutboundStatus } from '../api/types'
import { t } from '../i18n'
import type { Tone } from './format'

export const NOTICE: Record<NotificationKind, string> = {
  ShipmentCompleted: t('Nalog je završen'),
  ShipmentCancelled: t('Nalog je otkazan'),
  VehicleCalled: t('Vozilo je pozvano'),
  StatementIssued: t('Izdat je obračun'),
  StatementCancelled: t('Obračun je poništen'),
  BalanceExceeded: t('Dnevna razlika je preko dozvoljene'),
  MeterDue: t('Merilu ističe baždarenje'),
  // Kroz spread, jer ga tipovi iz schema.d.ts dobijaju tek pri sledećem generisanju.
  ...{ TankAlarm: t('Alarm rezervoara') },
  ErpFailed: t('ERP ne prima poruke'),
  DeadlineDue: t('Ističe dozvola ili rok za izveštaj'),
  DailyReport: t('Dnevni pregled terminala'),
  BulkCompleted: t('Završen je brod ili serija u cevovodu'),
}
export const CHANNEL: Record<OutboundChannel, string> = { Webhook: t('Webhook'), Email: t('E-pošta'), Print: t('Štampa') }
export const SENDING: Record<OutboundStatus, [string, Tone]> = { Pending: [t('čeka'), 'info'], Sent: [t('poslato'), 'ok'], Failed: [t('ponavlja se'), 'warn'], GivenUp: [t('odustalo se'), 'bad'] }
export const DOCUMENT: Partial<Record<DocumentType, string>> = {
  LoadingPlan: t('Plan utovara'),
  DeliveryNote: t('Otpremnica'),
  AdditiveStatement: t('Izjava o aditiviranju'),
  MarkingReport: t('Izveštaj o markiranju'),
  ReceiptReport: t('Izveštaj o prijemu'),
  ReturnReport: t('Izveštaj o povraćaju'),
  RailReport: t('Izveštaj o vagonima'),
  AdditiveReceiptReport: t('Prijem aditiva'),
  ExciseDocument: t('Akcizni dokument'),
  BioCertificate: t('Potvrda o poreklu biogoriva'),
  VesselReport: t('Zapisnik o pristajanju'),
  BatchReport: t('Predaja robe cevovodom'),
}
