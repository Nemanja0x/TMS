// Šifarnici (kompanije, roba, vozila, rezervoari, ostrva, ruke) i kratke funkcije za nazive.
import { createContext, useContext } from 'react'
import type { Company, Lookups, Vehicle } from '../api/types'
import { t } from '../i18n'

type Named = { id: number; name?: string | null; fullName?: string | null; registrationNumber?: string | null }

export const byId = <T extends { id: number }>(list: T[], id: number | null | undefined): T | undefined =>
  list.find((x) => x.id === id)

/** Naziv zapisa po šifri; crtica kada šifre nema, #broj kada zapis nije u šifarniku. */
export const nm = (list: Named[], id: number | null | undefined): string => {
  const x = byId(list, id)
  return x ? (x.name ?? x.fullName ?? x.registrationNumber ?? `#${id}`) : id ? `#${id}` : '–'
}

export const hasType = (c: Company, type: string): boolean =>
  (c.types || '')
    .split(',')
    .map((x) => x.trim())
    .includes(type)

export const ofType = (L: Lookups, type: string): Company[] => L.companies.filter((c) => hasType(c, type))

export const vehicleLabel = (L: Lookups, v: Vehicle): string => byId(L.transportUnits, v.truckId)?.registrationNumber ?? `#${v.id}`

/** Roba segmenta: proizvod pri utovaru, materijal pri prijemu. */
export const goodsName = (L: Lookups, x: { productId?: number | null; materialId?: number | null }): string =>
  x.productId ? nm(L.products, x.productId) : nm(L.materials, x.materialId)

export const LookupsContext = createContext<Lookups | null>(null)

/** Šifarnici su učitani pre nego što se prikaže ijedan ekran, pa ih ekrani čitaju bez provere. */
export function useLookups(): Lookups {
  const L = useContext(LookupsContext)
  if (!L) throw new Error(t('Šifarnici nisu učitani.'))
  return L
}
