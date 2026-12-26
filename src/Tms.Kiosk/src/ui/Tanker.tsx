// Cisterna sa komorama, onako kako je vozač vidi sa strane: kabina levo, komore redom iza nje.
// Vozač podatke naloga poredi sa svojim vozilom komoru po komoru, pa je crtež tu da to poređenje bude jedan pogled.
import type { KioskSegment } from '../api/types'
import { useTexts } from '../i18n'
import { chambers } from './chambers'

export function Tanker({ segments }: { segments: KioskSegment[] }) {
  const { t, liters } = useTexts()
  const list = chambers(segments)
  const spoken = list.map((c) => `${t('details.compartment', { n: c.compartment })}: ${c.loads.map((l) => `${l.product}, ${liters(l.quantityL15)}`).join(' + ')}`).join('; ')
  return (
    // Više od šest komora ne staje jedna pored druge čitljivo, pa se ređaju kao spisak (videti kiosk.css).
    <div className={list.length > 6 ? 'tanker stacked' : 'tanker'}>
      <div className="tanker-cab" aria-hidden="true">
        <span className="tanker-window" />
      </div>
      <ol className="tanker-tank" aria-label={t('details.tanker', { list: spoken })}>
        {list.map((c) => (
          <li key={c.compartment} className="chamber">
            <span className="chamber-no">{t('details.compartment', { n: c.compartment })}</span>
            {c.loads.map((l) => (
              <span key={l.product} className="chamber-load">
                <strong className="chamber-product">{l.product}</strong>
                <span className="chamber-qty">{liters(l.quantityL15)}</span>
              </span>
            ))}
          </li>
        ))}
      </ol>
      <div className="tanker-wheels" aria-hidden="true">
        <span />
        <span />
        <span />
      </div>
    </div>
  )
}
