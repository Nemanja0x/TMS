// Ekrani koraka iz plana toka (flow/plan.ts): po jedan ekran za svaki korak. Koji ekran ide uz koji korak piše u registry.ts.
import { useEffect, useState } from 'react'
import type { KioskShipment } from '../api/types'
import type { Note } from '../flow/machine'
import { PIN_MAX, PIN_MIN, type Session } from '../flow/plan'
import { useTexts } from '../i18n'
import { AlertIcon } from '../ui/art'
import { Frame, type ProgressStep } from '../ui/Frame'
import { Keypad } from '../ui/Keypad'
import { Tanker } from '../ui/Tanker'

export interface StepProps {
  session: Session
  note?: Note
  /** Postoji korak pre ovog na koji vozač može da se vrati. */
  canGoBack: boolean
  answer(value: unknown): void
  back(): void
  cancel(): void
  frame: { terminal: string; simulation: boolean; steps: ProgressStep[] }
  /** Tastatura računara sme da unosi PIN: samo dok se čitač simulira, jer pravi čitač i sam „kuca". */
  keyboard: boolean
}

function LeftActions({ canGoBack, back, cancel }: Pick<StepProps, 'canGoBack' | 'back' | 'cancel'>) {
  const { t } = useTexts()
  return (
    <>
      <button type="button" className="btn" onClick={cancel}>
        {t('action.cancel')}
      </button>
      {canGoBack ? (
        <button type="button" className="btn" onClick={back}>
          {t('action.back')}
        </button>
      ) : null}
    </>
  )
}

const total = (shipment: KioskShipment) => shipment.segments.reduce((sum, s) => sum + s.quantityL15, 0)

export function OrderStep({ session, answer, cancel, frame }: StepProps) {
  const { t, liters } = useTexts()
  return (
    <Frame {...frame} progress="order" left={<LeftActions canGoBack={false} back={cancel} cancel={cancel} />}>
      <div className="sheet">
        <h1>{t('order.title')}</h1>
        <p className="lead">{t('order.text', { vehicle: session.shipments[0]?.vehicle ?? '' })}</p>
        <ul className="choices">
          {session.shipments.map((s) => (
            <li key={s.shipmentId}>
              <button type="button" className="choice" onClick={() => answer(s.shipmentId)}>
                <strong>{t('order.number', { number: s.number })}</strong>
                <span>{t('order.summary', { count: new Set(s.segments.map((x) => x.compartment)).size, quantity: liters(total(s)) })}</span>
                <span className="choice-products">{[...new Set(s.segments.map((x) => x.product))].join(', ')}</span>
                {s.problems.length > 0 ? <span className="choice-flag">{t('order.blocked')}</span> : null}
              </button>
            </li>
          ))}
        </ul>
      </div>
    </Frame>
  )
}

export function DetailsStep({ session, answer, back, cancel, canGoBack, frame }: StepProps) {
  const { t, liters } = useTexts()
  const shipment = session.shipment
  if (!shipment) return null
  const blocked = shipment.problems.length > 0
  return (
    <Frame
      {...frame}
      progress="order"
      left={<LeftActions canGoBack={canGoBack} back={back} cancel={cancel} />}
      right={
        blocked ? null : (
          <button type="button" className="btn primary" onClick={() => answer(true)}>
            {t('details.accept')}
          </button>
        )
      }
    >
      <div className="sheet">
        <h1>{blocked ? t('details.blocked.title') : t('details.title')}</h1>
        {blocked ? (
          <div className="blocked" role="alert">
            <AlertIcon />
            <div>
              <ul>
                {shipment.problems.map((p) => (
                  <li key={p}>{p}</li>
                ))}
              </ul>
              <p>{t('details.blocked.help')}</p>
            </div>
          </div>
        ) : null}
        <dl className="facts">
          <div>
            <dt>{t('details.order')}</dt>
            <dd>{shipment.number}</dd>
          </div>
          <div>
            <dt>{t('details.vehicle')}</dt>
            <dd>{shipment.vehicle}</dd>
          </div>
          <div>
            <dt>{t('details.driver')}</dt>
            <dd>{shipment.driver ?? t('details.noDriver')}</dd>
          </div>
        </dl>
        <Tanker segments={shipment.segments} />
        <section className="delivery">
          <h2>{t('details.delivery')}</h2>
          {/* Red po stavci naloga: komora može biti podeljena na više kupaca, pa svaka stavka nosi svoju količinu. */}
          <ul>
            {shipment.segments.map((s, index) => (
              <li key={index}>
                <span className="delivery-which">{t('details.compartment', { n: s.compartment })}</span>
                <span className="delivery-who">
                  <strong>{s.customer}</strong>
                  {s.address ? <span>{s.address}</span> : null}
                </span>
                <span className="delivery-what">{s.product}</span>
                <span className="delivery-qty">{liters(s.quantityL15)}</span>
              </li>
            ))}
          </ul>
        </section>
        {blocked ? null : <p className="hint">{t('details.help')}</p>}
      </div>
    </Frame>
  )
}

export function PinStep({ session, note, answer, back, cancel, canGoBack, frame, keyboard }: StepProps) {
  const { t } = useTexts()
  const [pin, setPin] = useState('')
  const canConfirm = pin.length >= PIN_MIN
  const digit = (d: string) => setPin((p) => (p.length < PIN_MAX ? p + d : p))
  const erase = () => setPin((p) => p.slice(0, -1))
  const confirm = () => {
    if (canConfirm) answer(pin)
  }
  useEffect(() => {
    if (!keyboard) return
    const onKey = (event: KeyboardEvent) => {
      if (/^\d$/.test(event.key)) digit(event.key)
      else if (event.key === 'Backspace') erase()
      else if (event.key === 'Enter') {
        event.preventDefault()
        confirm()
      }
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  })
  const driver = session.shipment?.driver
  const dots = Math.max(PIN_MIN, pin.length)
  return (
    <Frame {...frame} progress="pin" left={<LeftActions canGoBack={canGoBack} back={back} cancel={cancel} />}>
      <div className="pin">
        <div className="pin-side">
          <h1>{t('pin.title')}</h1>
          <p className="lead">{driver ? t('pin.text', { driver, min: PIN_MIN, max: PIN_MAX }) : t('pin.textNoDriver', { min: PIN_MIN, max: PIN_MAX })}</p>
          <div className="pin-dots" role="status" aria-label={t('pin.entered', { n: pin.length })}>
            {Array.from({ length: dots }, (_, i) => (
              <span key={i} className={i < pin.length ? 'on' : undefined} />
            ))}
          </div>
          {note?.kind === 'pinInvalid' && pin.length === 0 ? (
            <p className="pin-note" role="alert">
              {note.left === undefined ? t('pin.invalid') : t('pin.invalidLeft', { left: note.left })}
            </p>
          ) : null}
        </div>
        <Keypad onDigit={digit} onErase={erase} onConfirm={confirm} canConfirm={canConfirm} canErase={pin.length > 0} />
      </div>
    </Frame>
  )
}
