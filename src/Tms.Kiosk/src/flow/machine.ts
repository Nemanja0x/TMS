// Tok prijave kao čista funkcija: (stanje, događaj) -> novo stanje i radnje koje treba izvršiti.
// Ovde nema ni mreže, ni sata, ni ekrana, pa se ceo tok proverava testovima bez pregledača (machine.test.ts).
// Radnje (poziv servisa, štampa listića) izvršava runner.ts i ishod vraća kao događaj.
import type { ApiFailure } from '../api/client'
import type { KioskConfirmation, KioskShipment } from '../api/types'
import { PLAN, stepsFor, type Session, type Step } from './plan'

/** Poruke kojima se tok završava bez rednog broja. */
export type MessageKind = 'unknownCard' | 'noOrders' | 'pinLocked' | 'alreadyQueued' | 'rejected' | 'unavailable'
export interface Message {
  kind: MessageKind
  /** Razlozi koje je naveo servis (npr. "Vozaču je istekao ADR."). */
  reasons: string[]
  /** Uz blokiran PIN: koliko minuta blokada još traje. */
  minutes?: number
}

/** Napomena uz korak na koji je vozač vraćen. */
export interface Note {
  kind: 'pinInvalid'
  /** Koliko pokušaja je ostalo do blokade. */
  left?: number
}

export type State =
  /** Čeka se kartica. */
  | { at: 'idle'; seq: number }
  /** Kartica je očitana, servis traži naloge vozila. */
  | { at: 'reading'; seq: number; tag: string }
  /** Vozač odgovara na korak plana. */
  | { at: 'step'; seq: number; step: string; session: Session; note?: Note }
  /** Potvrda je poslata servisu. */
  | { at: 'confirming'; seq: number; session: Session }
  /** Nalog je u redu čekanja. */
  | { at: 'done'; seq: number; shipment: KioskShipment; confirmation: KioskConfirmation }
  | { at: 'message'; seq: number; message: Message }
  /** Servis ne poznaje ovaj kiosk; čeka se serviser. */
  | { at: 'notConnected'; seq: number }

export type Event =
  /** Čitač je očitao karticu. */
  | { type: 'card'; tag: string }
  | { type: 'checkedIn'; seq: number; shipments: KioskShipment[] }
  | { type: 'answer'; value: unknown }
  | { type: 'back' }
  | { type: 'confirmed'; seq: number; confirmation: KioskConfirmation }
  | { type: 'failed'; seq: number; failure: ApiFailure }
  /** Odustajanje, istek vremena ili kraj prikaza ishoda: nazad na početak, bez tragova prethodnog vozača. */
  | { type: 'reset' }
  /** Kiosk je povezan (unet je ključ ili se servis ponovo javio). */
  | { type: 'connected' }
  /** Servis više ne poznaje kiosk (ključ je povučen ili zamenjen). */
  | { type: 'disconnected' }

export type Effect =
  | { type: 'checkIn'; seq: number; tag: string }
  | { type: 'confirm'; seq: number; shipmentId: number; tag: string; pin: string | null }
  /** Listić sa rednim brojem. Štampač koji ne postoji ga preskače (devices/ticketPrinter.ts). */
  | { type: 'ticket'; shipment: KioskShipment; confirmation: KioskConfirmation }

export type Transition = [State, Effect[]]

/**
 * `seq` je redni broj prijave na ovom kiosku i samo raste. Ishod poziva servisa nosi broj prijave za koju je poslat,
 * pa odgovor koji stigne kasno (vozač je odustao, očitana je druga kartica) ne može da završi u tuđoj prijavi.
 */
export const INITIAL: State = { at: 'idle', seq: 0 }

const stay = (state: State): Transition => [state, []]

/** Prelazi na prvi korak plana posle `after` koji se odnosi na prijavu; kada ih nema, šalje potvrdu. */
function advance(plan: readonly Step<never>[], seq: number, session: Session, after: string | null): Transition {
  const steps = stepsFor(plan, session)
  const next = after === null ? steps[0] : steps[steps.findIndex((s) => s.id === after) + 1]
  if (next) return [{ at: 'step', seq, step: next.id, session }, []]
  if (!session.shipment) return [{ at: 'message', seq, message: { kind: 'rejected', reasons: [] } }, []]
  return [
    { at: 'confirming', seq, session },
    [{ type: 'confirm', seq, shipmentId: session.shipment.shipmentId, tag: session.tag, pin: session.shipment.pinRequired ? (session.pin ?? '') : null }],
  ]
}

function fail(plan: readonly Step<never>[], state: State, failure: ApiFailure): Transition {
  const seq = state.seq
  if (failure.kind === 'notConnected') return [{ at: 'notConnected', seq }, []]
  // Pogrešan PIN nije kraj: vozač se vraća na unos, bez onoga što je upisao.
  if (failure.kind === 'pinInvalid' && state.at === 'confirming' && plan.some((s) => s.id === 'pin')) {
    return [{ at: 'step', seq, step: 'pin', session: { ...state.session, pin: undefined }, note: { kind: 'pinInvalid', left: failure.left } }, []]
  }
  const kind: MessageKind = failure.kind === 'pinInvalid' ? 'rejected' : failure.kind
  return [{ at: 'message', seq, message: { kind, reasons: failure.reasons, minutes: failure.minutes } }, []]
}

export function transition(state: State, event: Event, plan: readonly Step<never>[] = PLAN): Transition {
  switch (event.type) {
    case 'card': {
      // Dok se potvrda šalje, kartica se ne čita: ishod te potvrde pripada vozaču koji ju je dao.
      // Kiosk koji nije povezan kartice ne prima.
      if (state.at === 'confirming' || state.at === 'notConnected') return stay(state)
      const tag = event.tag.trim()
      if (!tag) return stay(state)
      // Nova kartica uvek počinje novu prijavu; sve što je prethodni vozač ostavio na ekranu nestaje.
      const seq = state.seq + 1
      return [{ at: 'reading', seq, tag }, [{ type: 'checkIn', seq, tag }]]
    }
    case 'checkedIn': {
      if (state.at !== 'reading' || event.seq !== state.seq) return stay(state)
      if (event.shipments.length === 0) return [{ at: 'message', seq: state.seq, message: { kind: 'noOrders', reasons: [] } }, []]
      const session: Session = { tag: state.tag, shipments: event.shipments, shipment: event.shipments.length === 1 ? event.shipments[0] : undefined }
      return advance(plan, state.seq, session, null)
    }
    case 'answer': {
      if (state.at !== 'step') return stay(state)
      const step = plan.find((s) => s.id === state.step)
      const session = step?.answer(state.session, event.value as never)
      return session ? advance(plan, state.seq, session, state.step) : stay(state)
    }
    case 'back': {
      if (state.at !== 'step') return stay(state)
      const steps = stepsFor(plan, state.session)
      const previous = steps[steps.findIndex((s) => s.id === state.step) - 1]
      // Sa prvog koraka nema nazad: vozač odustaje (događaj reset).
      if (!previous) return stay(state)
      const current = plan.find((s) => s.id === state.step)
      const cleared = previous.clear(current ? current.clear(state.session) : state.session)
      return [{ at: 'step', seq: state.seq, step: previous.id, session: cleared }, []]
    }
    case 'confirmed': {
      if (state.at !== 'confirming' || event.seq !== state.seq || !state.session.shipment) return stay(state)
      const shipment = state.session.shipment
      return [
        { at: 'done', seq: state.seq, shipment, confirmation: event.confirmation },
        [{ type: 'ticket', shipment, confirmation: event.confirmation }],
      ]
    }
    case 'failed': {
      if ((state.at !== 'reading' && state.at !== 'confirming') || event.seq !== state.seq) return stay(state)
      return fail(plan, state, event.failure)
    }
    case 'reset':
      // Potvrda koja je u toku se ne napušta, a nepovezan kiosk se ne vraća na početak dok ga serviser ne poveže.
      if (state.at === 'confirming' || state.at === 'notConnected' || state.at === 'idle') return stay(state)
      return [{ at: 'idle', seq: state.seq }, []]
    case 'connected':
      return state.at === 'notConnected' ? [{ at: 'idle', seq: state.seq }, []] : stay(state)
    case 'disconnected':
      // Potvrda koja je u toku dobija svoj ishod; ako je i ona odbijena, taj ishod vodi ovamo.
      return state.at === 'confirming' ? stay(state) : [{ at: 'notConnected', seq: state.seq }, []]
  }
}
