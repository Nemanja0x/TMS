import type { ReactNode } from 'react'
import { STATUS, type Tone } from '../lib/format'

/** Obojena oznaka: zeleno je u redu, žuto traži pažnju, crveno je problem, plavo je u toku. */
export function Pill({ tone = '', children }: { tone?: Tone; children: ReactNode }) {
  return <span className={tone ? `pill ${tone}` : 'pill'}>{children}</span>
}

/** Oznaka statusa naloga, segmenta, reda čekanja ili poruke ka ERP-u. */
export function StatusPill({ status }: { status: string }) {
  const [label, tone] = STATUS[status] ?? [status, '' as Tone]
  return <Pill tone={tone}>{label}</Pill>
}
