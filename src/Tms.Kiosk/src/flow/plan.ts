// Plan toka: koraci kroz koje vozač prolazi od očitane kartice do potvrde, redom.
//
// Korak je jedno pitanje vozaču. Mašina toka (machine.ts) ne zna koje korake plan ima: posle svakog odgovora uzima sledeći
// korak koji se odnosi na ovu prijavu, a kada ih više nema šalje potvrdu servisu. Nov korak (izbor jezika, potvrda
// bezbednosnog obaveštenja) zato je jedan unos ovde, jedan ekran u screens/steps.tsx i njegovi tekstovi u rečniku.
import type { KioskShipment } from '../api/types'

/** Šta se o prijavi zna dok vozač prolazi korake. */
export interface Session {
  /** Kartica koja je očitana. */
  tag: string
  /** Nalozi koji čekaju vozilo sa te kartice. */
  shipments: KioskShipment[]
  /** Nalog koji vozač prijavljuje. */
  shipment?: KioskShipment
  /** Vozač je pregledao podatke naloga i potvrdio da su tačni. */
  accepted?: boolean
  /** PIN koji je vozač uneo; živi samo do slanja potvrde. */
  pin?: string
}

export interface Step<Answer = unknown> {
  id: string
  /** Da li se korak odnosi na ovu prijavu (npr. PIN samo kada vozač ima PIN). */
  applies(session: Session): boolean
  /** Upisuje odgovor u prijavu. Vraća null kada odgovor nije prihvatljiv; vozač tada ostaje na koraku. */
  answer(session: Session, value: Answer): Session | null
  /** Briše odgovor kada se vozač vrati na korak. */
  clear(session: Session): Session
}

/** PIN je 4 do 8 cifara (isto pravilo kao u servisu). */
export const PIN_MIN = 4
export const PIN_MAX = 8

const order: Step<number> = {
  id: 'order',
  // Jedan nalog je izabran samim očitavanjem kartice.
  applies: (s) => s.shipments.length > 1,
  answer: (s, shipmentId) => {
    const shipment = s.shipments.find((x) => x.shipmentId === shipmentId)
    return shipment ? { ...s, shipment } : null
  },
  clear: (s) => ({ ...s, shipment: undefined }),
}

const details: Step<true> = {
  id: 'details',
  applies: () => true,
  // Nalog koji servis ne bi otvorio (istekao ADR, blokada) vozač ne može da potvrdi: ekran mu kaže razlog i upućuje ga dispečeru.
  answer: (s) => (s.shipment && s.shipment.problems.length === 0 ? { ...s, accepted: true } : null),
  clear: (s) => ({ ...s, accepted: undefined }),
}

const pin: Step<string> = {
  id: 'pin',
  applies: (s) => s.shipment?.pinRequired === true,
  answer: (s, value) => (new RegExp(`^\\d{${PIN_MIN},${PIN_MAX}}$`).test(value) ? { ...s, pin: value } : null),
  clear: (s) => ({ ...s, pin: undefined }),
}

export const PLAN: readonly Step<never>[] = [order, details, pin]

/** Koraci koji se odnose na ovu prijavu, redom. */
export const stepsFor = (plan: readonly Step<never>[], session: Session) => plan.filter((step) => step.applies(session))
