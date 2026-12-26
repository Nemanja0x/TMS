// Tastatura za PIN na ekranu. Cifre se ne prikazuju: vozač iza sebe ima čekaonicu.
import { useTexts } from '../i18n'
import { CheckIcon, EraseIcon } from './art'

export interface KeypadProps {
  onDigit(digit: string): void
  onErase(): void
  onConfirm(): void
  canConfirm: boolean
  canErase: boolean
}

export function Keypad({ onDigit, onErase, onConfirm, canConfirm, canErase }: KeypadProps) {
  const { t } = useTexts()
  return (
    <div className="keypad">
      {['1', '2', '3', '4', '5', '6', '7', '8', '9'].map((d) => (
        <button key={d} type="button" className="key" aria-label={t('pin.digit', { d })} onClick={() => onDigit(d)}>
          {d}
        </button>
      ))}
      <button type="button" className="key key-erase" onClick={onErase} disabled={!canErase}>
        <EraseIcon />
        <span>{t('pin.erase')}</span>
      </button>
      <button type="button" className="key" aria-label={t('pin.digit', { d: '0' })} onClick={() => onDigit('0')}>
        0
      </button>
      <button type="button" className="key key-confirm" onClick={onConfirm} disabled={!canConfirm}>
        <CheckIcon />
        <span>{t('pin.confirm')}</span>
      </button>
    </div>
  )
}
