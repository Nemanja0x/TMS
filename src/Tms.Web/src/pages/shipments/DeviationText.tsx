import type { Deviation } from '../../api/types'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { fmt } from '../../lib/format'

/** Razlika izmerenog i deklarisanog; crveno ako prelazi dozvoljeno odstupanje. */
export function DeviationText({ d }: { d: Deviation | null | undefined }) {
  if (d?.diffL15 === null || d?.diffL15 === undefined) return <>–</>
  const mass = d.diffKg === null || d.diffKg === undefined ? '' : ` / ${fmt(d.diffKg)} kg`
  return <Pill tone={d.exceedsAllowed ? 'bad' : 'ok'}>{t('razlika {volume} L15{mass} ({percent} %)', { volume: fmt(d.diffL15, 1), mass, percent: fmt(d.percent, 2) })}</Pill>
}
