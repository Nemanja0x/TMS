// Okvir svakog ekrana: gore naziv i koraci prijave, u sredini jedan zadatak, dole radnje (uvek na istom mestu).
import { useEffect, useState, type ReactNode } from 'react'
import { useTexts, type TextKey } from '../i18n'

export type ProgressStep = 'card' | 'order' | 'pin' | 'number'
const LABELS: Record<ProgressStep, TextKey> = { card: 'progress.card', order: 'progress.order', pin: 'progress.pin', number: 'progress.number' }

function Clock() {
  const [now, setNow] = useState(() => new Date())
  useEffect(() => {
    const timer = window.setInterval(() => setNow(new Date()), 10_000)
    return () => window.clearInterval(timer)
  }, [])
  const text = `${String(now.getHours()).padStart(2, '0')}:${String(now.getMinutes()).padStart(2, '0')}`
  return <time className="clock">{text}</time>
}

export interface FrameProps {
  terminal?: string
  simulation?: boolean
  /** Na kom je koraku vozač; izostavljeno kada ekran nije deo prijave (poruka, podešavanje). */
  progress?: ProgressStep
  /** Koraci koji se prikazuju (PIN se izostavlja kada ga vozač nema). */
  steps?: ProgressStep[]
  /** Radnje u dnu: levo odustajanje i povratak, desno glavna radnja. */
  left?: ReactNode
  right?: ReactNode
  children: ReactNode
}

export function Frame({ terminal, simulation, progress, steps = ['card', 'order', 'pin', 'number'], left, right, children }: FrameProps) {
  const { t } = useTexts()
  const at = progress ? steps.indexOf(progress) : -1
  return (
    <div className="kiosk">
      <header className="bar">
        <div className="bar-name">
          <strong>{t('app.title')}</strong>
          {terminal ? <span>{terminal}</span> : null}
        </div>
        {progress ? (
          <ol className="progress" aria-label={t('progress.label')}>
            {steps.map((step, index) => (
              <li key={step} className={index < at ? 'past' : index === at ? 'now' : undefined} aria-current={index === at ? 'step' : undefined}>
                <span className="progress-dot" aria-hidden="true" />
                {t(LABELS[step])}
              </li>
            ))}
          </ol>
        ) : (
          <span />
        )}
        <div className="bar-right">
          {simulation ? <span className="badge">{t('app.simulation')}</span> : null}
          <Clock />
        </div>
      </header>
      <main className="stage">{children}</main>
      {left || right ? (
        <footer className="actions">
          <div className="actions-left">{left}</div>
          <div className="actions-right">{right}</div>
        </footer>
      ) : null}
    </div>
  )
}
