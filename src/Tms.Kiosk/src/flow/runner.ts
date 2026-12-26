// Izvršava radnje koje tok zatraži i ishod vraća toku kao događaj.
import { ApiFailure, type KioskApi } from '../api/client'
import type { TicketPrinter } from '../devices/ticketPrinter'
import type { Effect, Event } from './machine'

export interface Devices {
  api: KioskApi
  printer: TicketPrinter
}

const asFailure = (error: unknown) => (error instanceof ApiFailure ? error : new ApiFailure('unavailable', String(error)))

export function run(effect: Effect, devices: Devices, dispatch: (event: Event) => void) {
  switch (effect.type) {
    case 'checkIn':
      devices.api.checkIn(effect.tag).then(
        (shipments) => dispatch({ type: 'checkedIn', seq: effect.seq, shipments }),
        (error) => dispatch({ type: 'failed', seq: effect.seq, failure: asFailure(error) }),
      )
      return
    case 'confirm':
      devices.api.confirm(effect.shipmentId, effect.tag, effect.pin).then(
        (confirmation) => dispatch({ type: 'confirmed', seq: effect.seq, confirmation }),
        (error) => dispatch({ type: 'failed', seq: effect.seq, failure: asFailure(error) }),
      )
      return
    case 'ticket':
      // Listić je dodatak: nalog je već u redu, pa greška štampe ne menja ishod prijave.
      devices.printer.print({ shipment: effect.shipment, confirmation: effect.confirmation }).catch(() => {})
      return
  }
}
