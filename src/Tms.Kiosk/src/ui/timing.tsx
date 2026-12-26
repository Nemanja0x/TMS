// Vreme na kiosku: prekid prijave kada vozač ode i povratak na početak posle ishoda.
import { useEffect, useRef, useState } from 'react'
import { useTexts } from '../i18n'

/** Odbrojava sekunde do nule i tada jednom pozove `onDone`. */
function useCountdown(seconds: number, onDone: () => void, restartOnTouch: boolean) {
  const [left, setLeft] = useState(seconds)
  const done = useRef(onDone)
  useEffect(() => {
    done.current = onDone
  })
  useEffect(() => {
    let deadline = Date.now() + seconds * 1000
    let fired = false
    const tick = () => {
      const remaining = Math.max(0, Math.ceil((deadline - Date.now()) / 1000))
      setLeft(remaining)
      if (remaining === 0 && !fired) {
        fired = true
        done.current()
      }
    }
    const touch = () => {
      deadline = Date.now() + seconds * 1000
      setLeft(seconds)
    }
    const timer = window.setInterval(tick, 250)
    if (restartOnTouch) {
      window.addEventListener('pointerdown', touch, true)
      window.addEventListener('keydown', touch, true)
    }
    return () => {
      window.clearInterval(timer)
      window.removeEventListener('pointerdown', touch, true)
      window.removeEventListener('keydown', touch, true)
    }
  }, [seconds, restartOnTouch])
  return left
}

/**
 * Čuva prijavu od napuštenog ekrana: posle `seconds` bez dodira prijava se prekida i podaci vozača nestaju sa ekrana.
 * Poslednjih desetak sekundi vozač vidi upozorenje i može da nastavi.
 */
export function IdleGuard({ seconds, onTimeout }: { seconds: number; onTimeout: () => void }) {
  const { t } = useTexts()
  const left = useCountdown(seconds, onTimeout, true)
  const warnAt = Math.min(10, Math.floor(seconds / 2))
  if (left > warnAt) return null
  return (
    <div className="veil" role="alertdialog" aria-modal="true" aria-labelledby="timeout-title">
      <div className="veil-box">
        <h2 id="timeout-title">{t('timeout.title')}</h2>
        <p aria-live="polite">{t('timeout.text', { n: left })}</p>
        {/* Sam dodir vraća odbrojavanje na početak (videti useCountdown), pa dugmetu ne treba radnja. */}
        <button type="button" className="btn primary">
          {t('timeout.continue')}
        </button>
      </div>
    </div>
  )
}

/** Odbrojavanje na ekranu ishoda: posle `seconds` kiosk se vraća na početak i bez dodira. */
export function ReturnCountdown({ seconds, onDone }: { seconds: number; onDone: () => void }) {
  const { t } = useTexts()
  const left = useCountdown(seconds, onDone, false)
  return <span className="return-in">{t('return.in', { n: left })}</span>
}
