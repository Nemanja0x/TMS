import type { ReactElement } from 'react'

/** Grupe glavnog menija u koje funkcija može da doda svoje ekrane. */
export type MenuGroup = 'transport' | 'goods' | 'compliance' | 'system'

/** Zaokružena funkcija: njeni ekrani i mesto u meniju. Tekst stavke prolazi kroz t() u samoj funkciji. */
export type Feature = {
  menu: { group: MenuGroup; label: string; to: string; permission?: string }[]
  routes: { path: string; element: ReactElement; permission?: string }[]
}
