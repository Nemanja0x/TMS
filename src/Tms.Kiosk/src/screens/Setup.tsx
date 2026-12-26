// Podešavanje kioska: radi ga serviser pri postavljanju, sa tastaturom. Vozač ovaj ekran ne vidi u redovnom radu:
// otvara se sam kada servis ne poznaje kiosk, ili adresom /kiosk/#podesavanje.
import { useState, type FormEvent } from 'react'
import { useTexts } from '../i18n'
import { Frame } from '../ui/Frame'
import type { Theme } from '../ui/theme'

export type ConnectResult = 'ok' | 'refused' | 'unavailable'

export interface SetupProps {
  /** Kako je kiosk sada povezan. */
  connection: 'none' | 'key' | 'login'
  theme: Theme
  onTheme(theme: Theme): void
  /** Proverava ključ kod servisa i, ako ga servis prihvati, čuva ga. */
  onConnect(key: string): Promise<ConnectResult>
  onForget(): void
  /** Zatvaranje je moguće samo kada je kiosk povezan. */
  onClose?: () => void
}

export function SetupScreen({ connection, theme, onTheme, onConnect, onForget, onClose }: SetupProps) {
  const { t } = useTexts()
  const [key, setKey] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<ConnectResult | null>(null)
  const submit = async (event: FormEvent) => {
    event.preventDefault()
    if (!key.trim() || busy) return
    setBusy(true)
    setError(null)
    const result = await onConnect(key.trim())
    setBusy(false)
    if (result === 'ok') setKey('')
    else setError(result)
  }
  return (
    <Frame>
      <form className="setup" onSubmit={submit}>
        <h1>{t('setup.title')}</h1>
        <p className={connection === 'none' ? 'setup-state bad' : 'setup-state'}>
          {connection === 'none' ? t('setup.notConnected') : connection === 'key' ? t('setup.connectedKey') : t('setup.connectedLogin')}
        </p>
        <p className="hint">{t('setup.text')}</p>
        <label className="field">
          <span>{t('setup.key')}</span>
          {/* Polje je lozinka: uneti ključ se ne vidi, a sačuvani se nikad ne prikazuje. */}
          <input type="password" value={key} onChange={(e) => setKey(e.currentTarget.value)} autoComplete="off" spellCheck={false} />
        </label>
        {error === 'refused' ? <p className="setup-error" role="alert">{t('setup.refused')}</p> : null}
        {error === 'unavailable' ? <p className="setup-error" role="alert">{t('setup.unavailable')}</p> : null}
        <div className="setup-row">
          <button type="submit" className="btn primary" disabled={!key.trim() || busy}>
            {busy ? t('setup.checking') : t('setup.connect')}
          </button>
          {connection === 'key' ? (
            <button type="button" className="btn" onClick={onForget}>
              {t('setup.forget')}
            </button>
          ) : null}
        </div>
        <fieldset className="setup-theme">
          <legend>{t('setup.theme')}</legend>
          {(['light', 'dark'] as const).map((value) => (
            <label key={value}>
              <input type="radio" name="tema" checked={theme === value} onChange={() => onTheme(value)} />
              {t(value === 'light' ? 'setup.theme.light' : 'setup.theme.dark')}
            </label>
          ))}
        </fieldset>
        {onClose ? (
          <button type="button" className="btn" onClick={onClose}>
            {t('setup.close')}
          </button>
        ) : null}
      </form>
    </Frame>
  )
}
