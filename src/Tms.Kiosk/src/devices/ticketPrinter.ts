// Štampač listića iza jednog sloja. Kiosk danas ne štampa: redni broj stoji na ekranu i na displeju čekaonice.
// Kada se štampa uvede, ovde se dodaje pravi štampač (štampa iz pregledača ili preko servisa); tok prijave već traži listić
// posle svake potvrde, pa se u njemu ništa ne menja.
import type { KioskConfirmation, KioskShipment } from '../api/types'

export interface Ticket {
  shipment: KioskShipment
  confirmation: KioskConfirmation
}

export interface TicketPrinter {
  /** Da li listić postoji; ekran po ovome zna da li da ga pomene vozaču. */
  readonly available: boolean
  print(ticket: Ticket): Promise<void>
}

export const noPrinter: TicketPrinter = { available: false, print: async () => {} }
