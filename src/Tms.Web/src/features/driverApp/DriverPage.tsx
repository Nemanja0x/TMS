// Strana vozača na telefonu: bez prijave i bez okvira aplikacije. Prvo ono što vozač sada treba da uradi, pa ostalo.
import { useEffect, useState, type FormEvent } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Loader, PasswordInput, TextInput } from '@mantine/core'
import { ApiError } from '../../api/client'
import { ActionButton } from '../../components/ActionButton'
import { Pill, StatusPill } from '../../components/Pill'
import { t } from '../../i18n'
import { ANSWER } from '../../lib/bulk'
import { CREDENTIAL, day } from '../../lib/compliance'
import { fmt } from '../../lib/format'
import { clock, driverApi, driverFile } from './driverApi'
import { PublicFrame, SignaturePad } from './parts'
import type { Answer, Trip, TripDocument } from './types'

export function DriverPage() {
  const trip = useQuery({ queryKey: ['driver-trip'], queryFn: () => driverApi<Trip>('GET', '/trip'), refetchInterval: (q) => (q.state.error instanceof ApiError && q.state.error.status === 401 ? false : 15_000) })
  const [pin, setPin] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [open, setOpen] = useState<TripDocument | null>(null)
  // Ista strana otvorena novom vezom: pregledač menja samo deo iza #, pa se strana učitava ponovo.
  useEffect(() => {
    const again = () => window.location.reload()
    window.addEventListener('hashchange', again)
    return () => window.removeEventListener('hashchange', again)
  }, [])

  const refused = trip.error instanceof ApiError && trip.error.status === 401
  const v = refused ? undefined : trip.data
  if (!v) return <PublicFrame title={t('Vaša vožnja')}><div className="card">{trip.error ? <p role="alert">{trip.error.message}</p> : <Loader size="sm" />}</div></PublicFrame>

  const act = async (action: () => Promise<unknown>): Promise<boolean> => {
    setError(null)
    try {
      await action()
      await trip.refetch()
      return true
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
      window.scrollTo?.({ top: 0 })
      return false
    }
  }
  const post = (path: string, body: object = {}) => act(() => driverApi('POST', path, { pin: pin || null, ...body }))
  const answer = (no: number, value: Answer, note: string | null) => post(`/truck-check/${no}`, { answer: value, note })
  const download = (id: number, title: string) =>
    act(async () => {
      const file = await driverFile(id)
      const url = URL.createObjectURL(file)
      const a = document.createElement('a')
      a.href = url
      a.download = title.replace(/[\\/:*?"<>|]/g, '-') + (file.type.startsWith('application/pdf') && !title.toLowerCase().endsWith('.pdf') ? '.pdf' : '')
      a.click()
      setTimeout(() => URL.revokeObjectURL(url), 60_000)
    })

  return (
    <PublicFrame title={v.terminal}>
      {error && <p className="notice-line" role="alert">{error}</p>}
      {trip.error && <p className="notice-line">{t('Nema veze sa terminalom. Prikazano je poslednje stanje.')}</p>}
      <QueueCard v={v} onCheckIn={() => post('/check-in')} />
      {v.duty && <div className="card"><h2>{t('Terminal radi bez posade')}</h2><p>{t('Ako nešto nije u redu, pozovite dežurnog:')} <b>{v.duty.name}</b>, <a href={`tel:${v.duty.phone.replace(/[^\d+]/g, '')}`}>{v.duty.phone}</a></p></div>}
      {v.pinRequired && (v.canCheckIn || v.checkAvailable || v.safety || v.documents.length > 0) && (
        <div className="card"><PasswordInput label="PIN" description={t('Traži se pre svake radnje. Ne čuva se na telefonu.')} inputMode="numeric" autoComplete="off" value={pin} onChange={(e) => setPin(e.currentTarget.value)} /></div>
      )}
      {v.safety && (
        <div className="card">
          <h2>{t('Bezbednosno obaveštenje')}</h2>
          <p style={{ whiteSpace: 'pre-line' }}>{v.safety.text}</p>
          {v.safety.confirmedAt ? <Pill tone="ok">{t('Potvrđeno {time}', { time: clock(v.safety.confirmedAt) })}</Pill> : <ActionButton primary onClick={() => post('/safety', { version: v.safety!.version })}>{t('Pročitao sam i razumem')}</ActionButton>}
        </div>
      )}
      <div className="card">
        <h2>{t('Vožnja {number}', { number: v.number ?? '–' })} {v.status && <StatusPill status={v.status} />}</h2>
        <dl className="facts">
          <div><dt>{t('Termin')}</dt><dd>{v.appointment ? `${clock(v.appointment.from)} – ${v.appointment.to.slice(11)}` : t('nije zakazan')}</dd></div>
          <div><dt>{t('Vozilo')}</dt><dd>{v.vehicle || '–'}</dd></div>
          <div><dt>{t('Prevoznik')}</dt><dd>{v.carrier}</dd></div>
          {v.driver && <div><dt>{t('Vozač')}</dt><dd>{v.driver}</dd></div>}
        </dl>
      </div>
      {v.cargo.length > 0 && (
        <div className="card">
          <h2>{t('Roba po komorama')}</h2>
          <ul className="attention">
            {v.cargo.map((c, i) => <li key={i}><Pill>{c.compartment}</Pill><div><b>{c.product}</b>, {fmt(c.quantityL15)} L15 {c.loadedL15 > 0 && <Pill tone="ok">{t('utočeno {n}', { n: fmt(c.loadedL15) })}</Pill>}<span className="sub">{[c.customer, c.address].filter(Boolean).join(', ')}</span></div></li>)}
          </ul>
        </div>
      )}
      {(v.permits.length > 0 || v.problems.length > 0) && (
        <div className="card">
          <h2>{t('Šta da ponesete')}</h2>
          {v.problems.map((p) => <p key={p} className="notice-line">{p}</p>)}
          <ul className="attention">
            {v.permits.map((p, i) => <li key={i}><Pill tone={CREDENTIAL[p.state][1]}>{CREDENTIAL[p.state][0]}</Pill><div>{p.type}<span className="sub">{p.name}{p.validUntil && `, ${t('važi do {day}', { day: day(p.validUntil) })}`}</span></div></li>)}
          </ul>
        </div>
      )}
      {(v.check || v.checkAvailable) && (
        <div className="card">
          <h2>{v.check?.name ?? t('Pregled cisterne')}</h2>
          {v.check ? v.check.items.map((q) => <Question key={q.no} q={q} disabled={!v.checkAvailable} onAnswer={answer} />) : <ActionButton primary onClick={() => post('/truck-check')}>{t('Počni pregled cisterne')}</ActionButton>}
        </div>
      )}
      {v.documents.length > 0 && (
        <div className="card">
          <h2>{t('Dokumenti')}</h2>
          {v.documents.map((d) => (
            <div key={d.id} className="row" style={{ padding: '6px 0' }}>
              <span style={{ flex: 1, minWidth: 180 }}>{d.title}{d.signedAt && <span className="sub">{t('potpisano {time}', { time: clock(d.signedAt) })}</span>}</span>
              {d.canSign && <ActionButton small onClick={() => act(async () => setOpen(await driverApi<TripDocument>('GET', `/documents/${d.id}`)))}>{d.signedAt ? t('Prikaži') : t('Pročitaj i potpiši')}</ActionButton>}
              <ActionButton small onClick={() => download(d.id, d.title)}>{t('Preuzmi')}</ActionButton>
            </div>
          ))}
          {open && (
            <div style={{ marginTop: 10 }}>
              <div className="row"><h3 style={{ flex: 1 }}>{open.title}</h3><Button size="compact-sm" onClick={() => setOpen(null)}>{t('Zatvori')}</Button></div>
              <iframe title={open.title} sandbox="" srcDoc={`<meta name="viewport" content="width=device-width"><style>body{font:14px sans-serif}th,td{text-align:left;padding:3px 8px 3px 0;vertical-align:top}</style>${open.html ?? ''}`} style={{ width: '100%', height: 380, border: '1px solid var(--line)', background: '#fff' }} />
              {!v.documents.find((d) => d.id === open.id)?.signedAt && <SignaturePad onSign={async (strokes) => { if (await post(`/documents/${open.id}/sign`, { contentHash: open.contentHash, strokes })) setOpen(null) }} />}
            </div>
          )}
        </div>
      )}
      <Ask />
      <p className="muted">{t('Veza važi do {time}. Ne šaljite je drugima.', { time: clock(v.linkUntil) })}</p>
    </PublicFrame>
  )
}

function QueueCard({ v, onCheckIn }: { v: Trip; onCheckIn: () => Promise<unknown> }) {
  const q = v.queue
  if (q?.bay) return <div className="card" role="status"><h2>{t('Idite na ostrvo')}</h2><p style={{ fontSize: 40, fontWeight: 800, margin: 0 }}>{q.bay}</p><StatusPill status={q.status} /></div>
  if (q)
    return (
      <div className="card" role="status">
        <h2>{t('Vaš broj u redu: {n}', { n: q.number })}</h2>
        <p>{q.ahead === 0 ? t('Vi ste sledeći.') : t('Ispred vas je vozila: {n}', { n: q.ahead })}{q.waitMinutes !== null && ` ${t('Procena čekanja: oko {n} min.', { n: q.waitMinutes })}`}</p>
        {q.reason && <span className="sub">{q.reason}</span>}
      </div>
    )
  if (v.canCheckIn) return <div className="card"><h2>{t('Stigli ste na terminal?')}</h2><ActionButton primary onClick={onCheckIn}>{t('Prijavi dolazak')}</ActionButton></div>
  if (v.type === 'TruckLoading' && (v.status === 'Created' || v.status === 'PartiallyLoaded')) return <div className="card"><p>{t('Kada stignete, prijavite se karticom u čekaonici.')}</p></div>
  return null
}

function Question({ q, disabled, onAnswer }: { q: NonNullable<Trip['check']>['items'][number]; disabled: boolean; onAnswer: (no: number, value: Answer, note: string | null) => Promise<unknown> }) {
  const [bad, setBad] = useState(false)
  const [note, setNote] = useState('')
  return (
    <div style={{ padding: '8px 0', borderTop: '1px solid var(--line)' }}>
      <p style={{ margin: '0 0 6px' }}>{q.text} <Pill tone={ANSWER[q.answer][1]}>{ANSWER[q.answer][0]}</Pill>{q.note && <span className="sub">{q.note}</span>}</p>
      {!disabled && <div className="row"><ActionButton small onClick={() => onAnswer(q.no, 'Yes', null)}>{t('Da')}</ActionButton><ActionButton small onClick={() => setBad(!bad)}>{t('Ne')}</ActionButton><ActionButton small onClick={() => onAnswer(q.no, 'NotApplicable', null)}>{t('Ne odnosi se')}</ActionButton></div>}
      {bad && !disabled && <div className="row" style={{ marginTop: 6 }}><TextInput aria-label={t('Šta nije u redu?')} placeholder={t('Šta nije u redu?')} value={note} onChange={(e) => setNote(e.currentTarget.value)} style={{ flex: 1 }} /><ActionButton small primary onClick={async () => { await onAnswer(q.no, 'No', note); setBad(false) }}>{t('Sačuvaj')}</ActionButton></div>}
    </div>
  )
}

function Ask() {
  const [question, setQuestion] = useState('')
  const [lines, setLines] = useState<string[]>([])
  const [busy, setBusy] = useState(false)
  const submit = async (e: FormEvent) => {
    e.preventDefault()
    if (!question.trim()) return
    setBusy(true)
    try {
      setLines((await driverApi<{ lines: string[] }>('POST', '/ask', { question })).lines)
    } catch (error) {
      setLines([error instanceof Error ? error.message : String(error)])
    } finally {
      setBusy(false)
    }
  }
  return (
    <form className="card" onSubmit={submit}>
      <TextInput label={t('Pitajte o svojoj vožnji')} description={t('Odgovor nastaje samo iz podataka o vašoj vožnji, po pravilima.')} placeholder={t('npr. Koliko još čekam?')} value={question} onChange={(e) => setQuestion(e.currentTarget.value)} />
      <div className="row" style={{ marginTop: 8 }}><Button type="submit" loading={busy}>{t('Pitaj')}</Button></div>
      <div role="status">{lines.map((l) => <p key={l} style={{ margin: '8px 0 0' }}>{l}</p>)}</div>
    </form>
  )
}
