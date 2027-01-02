// Oznake, prava i male funkcije zajedničke karticama ekrana za mešanje.
import type { Option } from '../../components/FieldForm'
import { t } from '../../i18n'
import type { Tone } from '../../lib/format'
import { useLookups } from '../../lib/lookups'
import { ask, Cancelled } from '../../lib/prompts'
import type { Verdict } from './types'

export const MANAGE = 'blending.manage'
export const APPROVE = 'blending.approve'
export const VERDICT: Record<Verdict, [string, Tone]> = { Allowed: [t('dozvoljeno'), 'ok'], AfterCleaning: [t('uz čišćenje'), 'warn'], Forbidden: [t('zabranjeno'), 'bad'] }

/** Razlog je obavezan: prazno ili odustajanje prekida radnju. */
export async function askReason(): Promise<string> {
  const answer = (await ask(t('Razlog:')))?.trim()
  if (!answer) throw new Cancelled()
  return answer
}
export const daysAgo = (n: number) => new Date(Date.now() - n * 86400000).toLocaleDateString('sv-SE')
export const today = () => daysAgo(0)
export const nowIso = () => new Date().toISOString()
export const inFuture = (iso: string | null) => iso !== null && new Date(iso) > new Date()

export function useChoices() {
  const L = useLookups()
  const names = (list: { id: number; name?: string | null }[]): Option[] => list.map((x) => [x.id, x.name ?? `#${x.id}`])
  return { tanks: () => names(L.tanks), materials: () => names(L.materials), owners: () => names(L.companies) }
}
