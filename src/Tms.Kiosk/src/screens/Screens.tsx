// Ekrani koji nisu koraci plana: početni, čekanje servisa, ishod i poruke.
import type { KioskCard, KioskConfirmation, KioskShipment } from '../api/types'
import type { Message } from '../flow/machine'
import { useTexts, type TextKey } from '../i18n'
import { AlertIcon, CardArt, CheckIcon } from '../ui/art'
import { Frame, type ProgressStep } from '../ui/Frame'
import { LanguageSwitch } from '../ui/LanguageSwitch'
import { ReturnCountdown } from '../ui/timing'

export interface FrameInfo {
  terminal: string
  simulation: boolean
  steps: ProgressStep[]
}

export function IdleScreen({ frame, online, demoCards, onPresent }: { frame: FrameInfo; online: boolean; demoCards: KioskCard[] | null; onPresent(tag: string): void }) {
  const { t } = useTexts()
  if (!online) {
    return (
      <Frame {...frame}>
        <div className="notice bad" role="alert">
          <span className="notice-icon">
            <AlertIcon />
          </span>
          <h1>{t('idle.offline.title')}</h1>
          <p>{t('idle.offline.text')}</p>
          <LanguageSwitch />
        </div>
      </Frame>
    )
  }
  return (
    <Frame {...frame} progress="card">
      <div className="hero">
        <LanguageSwitch />
        <CardArt />
        <h1>{t('idle.title')}</h1>
        <p className="lead">{t('idle.text')}</p>
        {demoCards ? (
          <div className="demo">
            <p>{t('idle.simulated')}</p>
            <div className="demo-cards">
              {demoCards.map((card) => (
                <button key={card.tagSerial} type="button" className="demo-card" onClick={() => onPresent(card.tagSerial)}>
                  <strong>{card.registration}</strong>
                  <span>{t('idle.card', { tag: card.tagSerial })}</span>
                </button>
              ))}
            </div>
          </div>
        ) : null}
      </div>
    </Frame>
  )
}

export function BusyScreen({ frame, progress, title }: { frame: FrameInfo; progress: ProgressStep; title: TextKey }) {
  const { t } = useTexts()
  return (
    <Frame {...frame} progress={progress}>
      <div className="busy" role="status">
        <span className="spinner" aria-hidden="true" />
        <h1>{t(title)}</h1>
      </div>
    </Frame>
  )
}

export function DoneScreen({ frame, shipment, confirmation, seconds, onFinish }: { frame: FrameInfo; shipment: KioskShipment; confirmation: KioskConfirmation; seconds: number; onFinish(): void }) {
  const { t } = useTexts()
  const called = confirmation.status !== 'Waiting'
  return (
    <Frame
      {...frame}
      progress="number"
      left={<ReturnCountdown seconds={seconds} onDone={onFinish} />}
      right={
        <button type="button" className="btn primary" onClick={onFinish}>
          {t('action.finish')}
        </button>
      }
    >
      <div className="ticket" role="status">
        <p className="ticket-state">
          <span className="ticket-check">
            <CheckIcon />
          </span>
          {t('done.title')}
        </p>
        <p className="ticket-label">{t('done.number')}</p>
        <p className="ticket-number">{confirmation.queueNumber}</p>
        <p className="ticket-order">{t('done.order', { number: shipment.number, vehicle: shipment.vehicle })}</p>
        <p className="ticket-next">{called ? (confirmation.bay ? t('done.called', { bay: confirmation.bay }) : t('done.calledNoBay')) : t('done.wait')}</p>
      </div>
    </Frame>
  )
}

export function MessageScreen({ frame, message, seconds, onFinish }: { frame: FrameInfo; message: Message; seconds: number; onFinish(): void }) {
  const { t } = useTexts()
  const text =
    message.kind === 'pinLocked' && message.minutes !== undefined ? t('message.pinLocked.textMinutes', { minutes: message.minutes }) : t(`message.${message.kind}.text` as TextKey)
  // Već prijavljen nalog i vozilo bez naloga nisu greška vozača: poruka je obaveštenje, ne upozorenje.
  const calm = message.kind === 'alreadyQueued' || message.kind === 'noOrders'
  return (
    <Frame
      {...frame}
      left={<ReturnCountdown seconds={seconds} onDone={onFinish} />}
      right={
        <button type="button" className="btn primary" onClick={onFinish}>
          {t('action.ok')}
        </button>
      }
    >
      <div className={calm ? 'notice' : 'notice bad'} role="alert">
        <span className="notice-icon">
          <AlertIcon />
        </span>
        <h1>{t(`message.${message.kind}.title` as TextKey)}</h1>
        {message.reasons.length > 0 ? (
          <ul>
            {message.reasons.map((reason) => (
              <li key={reason}>{reason}</li>
            ))}
          </ul>
        ) : null}
        <p>{text}</p>
      </div>
    </Frame>
  )
}
