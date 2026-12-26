// Podaci za testove: nalozi kakve vraća servis.
import type { KioskInfo, KioskShipment } from '../api/types'

export const info: KioskInfo = {
  terminal: 'Terminal Niš',
  simulation: true,
  cardReader: 'Simulation',
  idleSeconds: 60,
  resultSeconds: 20,
  demoCards: [
    { tagSerial: 'TAG-1001', registration: 'NI 123-AA' },
    { tagSerial: 'TAG-1003', registration: 'NI 789-CC' },
  ],
}

export const order = (over: Partial<KioskShipment> = {}): KioskShipment => ({
  shipmentId: 1,
  number: 'U-000001',
  status: 'Created',
  driver: 'Marko Petrović',
  pinRequired: true,
  vehicle: 'NI 123-AA',
  segments: [
    { compartment: 1, product: 'Evro dizel (ED)', quantityL15: 8000, customer: 'Maloprodaja', address: 'Bulevar Nemanjića 12, Niš' },
    { compartment: 2, product: 'Evro dizel (ED)', quantityL15: 5000, customer: 'Jug Petrol d.o.o.', address: null },
    { compartment: 2, product: 'Evro dizel (ED)', quantityL15: 3000, customer: 'VIP kupac d.o.o.', address: null },
    { compartment: 3, product: 'Evro premijum BMB-95', quantityL15: 6000, customer: 'Maloprodaja', address: 'Vizantijski bulevar 40, Niš' },
  ],
  problems: [],
  ...over,
})
