// Pitanje i potvrda u prozoru aplikacije, umesto prompt() i confirm() pregledača.
// Pozivaju se kao obične funkcije i vraćaju odgovor: tekst (null ako je korisnik odustao) ili da/ne.
// Prozor crta PromptHost, koji stoji jednom u korenu aplikacije.
import { t } from '../i18n'

export type Pending =
  | { id: number; kind: 'ask'; label: string; initial: string; resolve: (answer: string | null) => void }
  | { id: number; kind: 'confirm'; label: string; resolve: (answer: boolean) => void }

let queue: Pending[] = []
let sequence = 0
const listeners = new Set<() => void>()
const emit = () => listeners.forEach((listener) => listener())
export const subscribe = (listener: () => void) => {
  listeners.add(listener)
  return () => {
    listeners.delete(listener)
  }
}
export const snapshot = () => queue
const push = (item: Pending) => {
  queue = [...queue, item]
  emit()
}
export const settle = (item: Pending) => {
  queue = queue.filter((x) => x !== item)
  emit()
}

/** Traži unos jedne vrednosti. Vraća uneti tekst (može biti prazan) ili null ako je korisnik odustao. */
export function ask(label: string, initial: string | number | null | undefined = ''): Promise<string | null> {
  return new Promise((resolve) => push({ id: ++sequence, kind: 'ask', label, initial: initial == null ? '' : String(initial), resolve }))
}

/** Traži potvrdu radnje. */
export function confirmAction(label: string): Promise<boolean> {
  return new Promise((resolve) => push({ id: ++sequence, kind: 'confirm', label, resolve }))
}

/** Unos broja; prazno daje null, a odustajanje prekida radnju (baca Cancelled). Prihvata i zarez kao decimalni znak. */
export async function askNumber(label: string, initial?: number | null): Promise<number | null> {
  const answer = await ask(label, initial ?? '')
  if (answer === null) throw new Cancelled()
  return answer.trim() === '' ? null : Number(answer.replace(',', '.'))
}

/** Radnja od koje je korisnik odustao: prekida se bez poruke o grešci. */
export class Cancelled extends Error {
  constructor() {
    super(t('Otkazano.'))
    this.name = 'Cancelled'
  }
}
