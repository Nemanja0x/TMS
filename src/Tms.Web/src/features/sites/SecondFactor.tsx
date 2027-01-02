import { useState, type FormEvent, type ReactNode } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Group, Stack, Text, TextInput } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { Brand } from '../../layout/Brand'
import { dt } from '../../lib/format'
import { notifyOk } from '../../lib/notify'
import type { FactorState } from './types'

const post = <T,>(step: string, code: string | null) => api<T>('POST', `/auth/second-factor/${step}`, { code })

/** Unos koda; greška ostaje uz polje, a kod se posle svakog pokušaja briše. */
function CodeForm({ label, hint, button, onCode, extra }: { label: string; hint?: string; button: string; onCode: (code: string) => Promise<void>; extra?: ReactNode }) {
  const [code, setCode] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const submit = async (event: FormEvent) => {
    event.preventDefault()
    setBusy(true)
    setError('')
    try {
      await onCode(code)
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
    } finally {
      setCode('')
      setBusy(false)
    }
  }
  return (
    <form onSubmit={submit}>
      <Stack gap="sm">
        <TextInput label={label} description={hint} error={error} autoComplete="one-time-code" required withAsterisk={false} autoFocus value={code} onChange={(e) => setCode(e.currentTarget.value)} />
        <Group gap="xs">
          <Button type="submit" variant="filled" loading={busy}>
            {button}
          </Button>
          {extra}
        </Group>
      </Stack>
    </form>
  )
}

function Codes({ codes, onDone }: { codes: string[]; onDone: () => void }) {
  return (
    <Stack gap="sm">
      <Text size="sm">{t('Sačuvajte rezervne kodove na sigurnom mestu. Svaki važi jednom, kada telefon nije pri ruci. Više se neće prikazati.')}</Text>
      <pre className="card pad" aria-label={t('Rezervni kodovi')}>{codes.join('\n')}</pre>
      <Group gap="xs">
        <Button variant="filled" onClick={onDone}>
          {t('Sačuvao sam kodove')}
        </Button>
      </Group>
    </Stack>
  )
}

/** Podešavanje u dva koraka: tajna u aplikaciju, pa prvi kod kao dokaz da radi. */
function Setup({ current, onDone, extra }: { current: string | null; onDone: () => void; extra?: ReactNode }) {
  const [setup, setSetup] = useState<{ secret: string; uri: string } | null>(null)
  const [codes, setCodes] = useState<string[] | null>(null)
  const [error, setError] = useState('')
  if (codes) return <Codes codes={codes} onDone={onDone} />
  if (!setup)
    return (
      <Stack gap="sm">
        <Text size="sm">{t('Treba vam aplikacija za kodove na telefonu, na primer Microsoft Authenticator ili Google Authenticator.')}</Text>
        {error && <div role="alert" className="login-error">{error}</div>}
        <Group gap="xs">
          <Button variant="filled" onClick={() => void post<{ secret: string; uri: string }>('setup', current).then(setSetup, (e: Error) => setError(e.message))}>
            {t('Počni podešavanje')}
          </Button>
          {extra}
        </Group>
      </Stack>
    )
  return (
    <Stack gap="sm">
      <Text size="sm">{t('U aplikaciji izaberite ručni unos ključa i prepišite ovaj ključ. Prikazuje se samo sada.')}</Text>
      <code className="card pad" aria-label={t('Ključ za aplikaciju')}>{setup.secret.match(/.{1,4}/g)!.join(' ')}</code>
      <a href={setup.uri}>{t('Otvori u aplikaciji na ovom uređaju')}</a>
      <CodeForm label={t('Kod iz aplikacije')} button={t('Uključi')} onCode={async (code) => setCodes((await post<{ codes: string[] }>('enable', code)).codes)} extra={extra} />
    </Stack>
  )
}

/** Prijava koja čeka drugu potvrdu, ili je korisnik tek podešava jer je njegovoj ulozi obavezna. */
export function SecondFactorPage({ needs }: { needs: 'Code' | 'Setup' }) {
  const { reload, logout } = useAuth()
  const leave = (
    <Button variant="default" onClick={() => void logout()}>
      {t('Odjava')}
    </Button>
  )
  return (
    <div className="login">
      <div className="login-box wide">
        <Brand full />
        {needs === 'Code' ? (
          <>
            <h2>{t('Druga potvrda')}</h2>
            <CodeForm
              label={t('Kod iz aplikacije')}
              hint={t('Ako telefon nije pri ruci, unesite jedan od rezervnih kodova.')}
              button={t('Nastavi prijavu')}
              onCode={async (code) => {
                await post('verify', code)
                await reload()
              }}
              extra={leave}
            />
          </>
        ) : (
          <>
            <h2>{t('Podesite drugu potvrdu')}</h2>
            <p>{t('Za vaš nalog je obavezna. Posle podešavanja se uz lozinku unosi i kod sa telefona.')}</p>
            <Setup current={null} onDone={() => void reload()} extra={leave} />
          </>
        )}
      </div>
    </div>
  )
}

/** Druga potvrda na svom nalogu: uključivanje, nova aplikacija, novi rezervni kodovi i isključivanje. */
export function SecondFactorCard() {
  const state = useQuery({ queryKey: ['second-factor'], queryFn: () => api<FactorState>('GET', '/auth/second-factor'), retry: false })
  const [step, setStep] = useState<'setup' | 'change' | 'codes' | 'disable' | null>(null)
  const [code, setCode] = useState<string | null>(null)
  const [codes, setCodes] = useState<string[] | null>(null)
  const close = () => {
    setStep(null)
    setCode(null)
    setCodes(null)
    void state.refetch()
  }
  if (!state.data) return null
  const cancel = (
    <Button variant="default" onClick={close}>
      {t('Otkaži')}
    </Button>
  )
  return (
    <section aria-label={t('Druga potvrda pri prijavi')}>
      <h3>
        {t('Druga potvrda pri prijavi')} {state.data.active ? <Pill tone="ok">{t('uključena')}</Pill> : <Pill>{t('isključena')}</Pill>}
      </h3>
      {codes ? (
        <Codes codes={codes} onDone={close} />
      ) : step === 'setup' ? (
        <Setup current={code} onDone={close} extra={cancel} />
      ) : step ? (
        <CodeForm
          label={t('Kod iz aplikacije')}
          button={step === 'disable' ? t('Isključi') : t('Nastavi')}
          extra={cancel}
          onCode={async (value) => {
            if (step === 'codes') return setCodes((await post<{ codes: string[] }>('codes', value)).codes)
            if (step === 'disable') {
              await post('disable', value)
              notifyOk(t('Druga potvrda je isključena.'))
              return close()
            }
            setCode(value)
            setStep('setup')
          }}
        />
      ) : state.data.active ? (
        <>
          <p className="muted">{t('Uključena {time}. Preostalo rezervnih kodova: {count}.', { time: dt(state.data.activatedUtc), count: state.data.codesLeft })}</p>
          <Group gap="xs">
            <Button variant="default" onClick={() => setStep('change')}>{t('Nova aplikacija')}</Button>
            <Button variant="default" onClick={() => setStep('codes')}>{t('Novi rezervni kodovi')}</Button>
            {!state.data.required && <Button variant="default" className="danger" onClick={() => setStep('disable')}>{t('Isključi')}</Button>}
          </Group>
        </>
      ) : (
        <>
          <p className="muted">{t('Uz lozinku se unosi i kod sa telefona, pa ukradena lozinka nije dovoljna.')}</p>
          <Button variant="default" onClick={() => setStep('setup')}>{t('Uključi')}</Button>
        </>
      )}
    </section>
  )
}
