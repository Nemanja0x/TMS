// Komore cisterne izvedene iz stavki naloga.
import type { KioskSegment } from '../api/types'

export interface Chamber {
  compartment: number
  /** Šta se toči u komoru. Redovno jedan proizvod; količine više stavki istog proizvoda se sabiraju. */
  loads: { product: string; quantityL15: number }[]
}

/** Jedna komora može biti podeljena na više stavki naloga (više kupaca): na cisterni je to i dalje jedna komora. */
export function chambers(segments: KioskSegment[]): Chamber[] {
  const byNumber = new Map<number, Chamber>()
  for (const s of segments) {
    const chamber = byNumber.get(s.compartment) ?? { compartment: s.compartment, loads: [] }
    const load = chamber.loads.find((l) => l.product === s.product)
    if (load) load.quantityL15 += s.quantityL15
    else chamber.loads.push({ product: s.product, quantityL15: s.quantityL15 })
    byNumber.set(s.compartment, chamber)
  }
  return [...byNumber.values()].sort((a, b) => a.compartment - b.compartment)
}
