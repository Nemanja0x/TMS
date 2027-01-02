import { useState } from 'react'
import { Checkbox, Modal } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { Link, useNavigate, useParams } from 'react-router'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm, type Field } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { nowIso } from '../../lib/bulk'
import { day } from '../../lib/compliance'
import { dt, fmt } from '../../lib/format'
import { useRun } from '../../lib/useRun'
import { PortalLine } from './DeliveryNotesPage'
import type { NoteAction, NoteLine, NoteState, NoteView, PartyData, Place } from './types'
import { deep, flat, hazardWords, NOTE, noteWord, TRANSPORT, TRANSPORT_CHOICES, type Values } from './words'

type Dialog = 'edit' | 'send' | 'cancel' | 'paper' | 'start' | 'accept' | 'refuse' | 'confirm' | 'receipt'
const Party = ({ title, party, place }: { title: string; party: PartyData | null; place?: Place }) => (
  <div>
    <dt>{title}</dt>
    <dd>
      {party?.name ?? '–'}
      <span className="sub">{party?.taxId ? t('PIB {n}', { n: party.taxId }) : t('bez PIB-a')}</span>
      {place && <span className="sub">{[place.street, place.city, place.note].filter(Boolean).join(', ') || t('bez adrese')}</span>}
    </dd>
  </div>
)

/** Šta za ovu robu ide uz otpremnicu. */
function HazardCell({ line }: { line: NoteLine }) {
  const h = line.hazard
  if (!h || h.hazardous === null) return <Link to="/e-otpremnice?deo=opasna"><Pill tone="warn">{t('nije rečeno')}</Pill></Link>
  if (!h.hazardous) return <>{t('nije opasna')}</>
  return <><Pill tone={h.confirmed ? 'info' : 'warn'}>{h.confirmed ? t('opasna') : t('nije potvrđeno')}</Pill><span className="sub">{hazardWords(h)}</span></>
}

/** Jedna otpremnica: šta sledi, šta nedostaje i šta se do sada desilo. */
export function DeliveryNotePage() {
  const { id } = useParams()
  const run = useRun()
  const go = useNavigate()
  const { can } = useAuth()
  const may = can('compliance.manage')
  const path = '/delivery-notes/' + id
  const view = useQuery({ queryKey: ['delivery-notes', 'one', id], queryFn: () => api<NoteView>('GET', path), refetchInterval: 3000 })
  const state = useQuery({ queryKey: ['delivery-notes', 'state'], queryFn: () => api<NoteState>('GET', '/delivery-notes/state') })
  const [dialog, setDialog] = useState<Dialog | null>(null)
  if (!view.data) return <PageState queries={[view]} />
  const v = view.data
  const n = v.note
  const incoming = n.direction === 'Receipt'
  const offers = (a: NoteAction) => may && v.actions.includes(a)
  const post = async (step: string, body: object, done: string) => { if (await run(() => api('POST', path + '/' + step, body), done)) setDialog(null) }
  const question = () => run(async () => { await api('POST', '/assistant/tasks', { kind: 'Question', text: t('Zašto je otpremnica {number} u stanju „{state}“ i šta da uradim?', { number: n.number, state: NOTE[n.status][0] }) }); void go('/pomocnik') })
  const ready = v.gaps.length === 0
  return (
    <>
      <PageHeader
        title={t('Otpremnica {number}', { number: n.number })}
        middle={<Pill tone={noteWord(n.status, incoming)[1]}>{noteWord(n.status, incoming)[0]}</Pill>}
        actions={
          <>
            {offers('send') && <ActionButton primary={ready || n.mode === 'Rail'} onClick={() => setDialog('send')}>{n.status === 'Error' ? t('Pošalji ponovo') : n.paperNumber ? t('Unesi u portal') : t('Pošalji')}</ActionButton>}
            {offers('confirm') && <ActionButton primary onClick={() => setDialog('confirm')}>{t('Potvrdi fizički prijem')}</ActionButton>}
            {offers('receipt') && <ActionButton primary onClick={() => setDialog('receipt')}>{t('Prijemnica')}</ActionButton>}
            {offers('answer') && <ActionButton primary onClick={() => setDialog('accept')}>{t('Prihvati delimično')}</ActionButton>}
            {offers('answer') && <ActionButton danger onClick={() => setDialog('refuse')}>{t('Ne prihvataj')}</ActionButton>}
            {offers('edit') && <ActionButton primary={!ready && n.mode !== 'Rail'} onClick={() => setDialog('edit')}>{t('Izmeni')}</ActionButton>}
            {offers('start') && <ActionButton onClick={() => setDialog('start')}>{t('Početak prevoza')}</ActionButton>}
            {offers('paper') && <ActionButton onClick={() => setDialog('paper')}>{t('Papirna zamena')}</ActionButton>}
            {offers('cancel') && <ActionButton danger onClick={() => setDialog('cancel')}>{t('Storniraj')}</ActionButton>}
          </>
        }
      />
      <PortalLine state={state.data} />
      {v.explanation && (
        <div className="card">
          <h2>{v.explanation.why}</h2>
          <p>{v.explanation.advice}</p>
          {n.errorCode && <p className="muted">{t('Poruka portala: {text}', { text: [n.errorCode, n.errorText].filter(Boolean).join(' – ') })}</p>}
          <div className="row">
            <span className="muted">{t('Objašnjenje je po pravilima, bez AI modela.')}</span>
            {can('assistant.use') && <ActionButton small onClick={question}>{t('Pitaj pomoćnika')}</ActionButton>}
          </div>
        </div>
      )}
      {(v.deadline || v.waiting || v.gaps.length > 0 || v.remarks.length > 0) && (
        <div className="card">
          {v.deadline && <p><strong>{v.deadline.text}</strong> {v.late ? <Pill tone="bad">{t('rok je prošao {day}', { day: day(v.deadline.dueOn) })}</Pill> : t('do {day}', { day: day(v.deadline.dueOn) })}</p>}
          {v.waiting && <p>{v.waiting}</p>}
          {v.gaps.length > 0 && <><h3>{t('Nedostaje pre slanja')}</h3><ul className="findings">{v.gaps.map((g) => <li key={g.text}><Pill tone="warn">{t('nedostaje')}</Pill> {g.text}{['sender', 'receiver', 'carrier'].includes(g.field) && <> <Link to="/e-otpremnice?deo=firme">{t('Podaci firmi')}</Link></>}{g.field === 'hazard' && <> <Link to="/e-otpremnice?deo=opasna">{t('Opasna roba')}</Link></>}</li>)}</ul></>}
          {v.remarks.length > 0 && <ul className="findings">{v.remarks.map((r) => <li key={r}><Pill tone="info">{t('napomena')}</Pill> {r}</li>)}</ul>}
        </div>
      )}
      <div className="card">
        <DataTable<NoteLine>
          rows={n.lines}
          rowKey={(l) => l.number}
          columns={[
            { title: t('Roba'), render: (l) => <>{l.name}<span className="sub">{l.code}</span></> },
            { title: t('Količina L15'), num: true, render: (l) => fmt(l.quantity) },
            { title: t('Masa, kg'), num: true, render: (l) => (l.massKg > 0 ? fmt(l.massKg) : '–') },
            { title: t('Gustina na 15 °C'), num: true, render: (l) => (l.density15 == null ? '–' : fmt(l.density15, 1)) },
            ...(incoming ? [] : [{ title: t('Opasna roba'), render: (l: NoteLine) => <HazardCell line={l} /> }]),
            { title: t('Primljeno L15'), num: true, render: (l) => (l.received == null ? '–' : fmt(l.received)) },
            { title: t('Odbijeno L15'), num: true, render: (l) => (l.rejected == null ? '–' : <>{fmt(l.rejected)}{l.remark && <span className="sub">{l.remark}</span>}</>) },
          ]}
        />
        <dl className="facts">
          <Party title={t('Pošiljalac')} party={n.sender} place={n.from} />
          <Party title={t('Primalac')} party={n.receiver} place={n.to} />
          <Party title={t('Prevoznik')} party={n.carrier} />
          <div><dt>{n.mode === 'Rail' ? t('Vagoni') : t('Vozilo')}</dt><dd>{n.vehicle ?? '–'}<span className="sub">{[n.driverFirstName, n.driverLastName].filter(Boolean).join(' ')}</span><span className="sub">{TRANSPORT[n.transport]}</span></dd></div>
          <div><dt>{t('Polazak i dolazak')}</dt><dd>{n.startedUtc ?? n.plannedStartUtc ? dt(n.startedUtc ?? n.plannedStartUtc) : t('po slanju')}<span className="sub">{n.plannedEndUtc && dt(n.plannedEndUtc)}</span></dd></div>
          <div><dt>{t('Oznaka sa portala')}</dt><dd>{n.officialId ?? '–'}{n.simulated && <span className="sub">{t('simulacija')}</span>}{n.paperNumber && <span className="sub">{t('papirna {n}', { n: n.paperNumber })}</span>}</dd></div>
          {n.hazardText && <div><dt>{t('Opasna roba')}</dt><dd>{n.hazardText === '1' ? t('označena kao opasna, bez podataka') : n.hazardText}</dd></div>}
          {n.shipmentId && <div><dt>{t('Nalog')}</dt><dd><Link to={'/nalozi/' + n.shipmentId}>{v.shipment}</Link></dd></div>}
        </dl>
        <div className="row pad">
          {!incoming && <a href={'/api' + path + '/xml'}>{t('Preuzmi XML')}</a>}
          {n.viewAttachmentId && <a href={'/api/attachments/' + n.viewAttachmentId + '/content'} target="_blank" rel="noopener">{t('Spoljni prikaz za vozača (PDF)')}</a>}
        </div>
      </div>
      {offers('trial') && (
        <div className="card">
          <h3>{t('Proba: odgovor izmišljenog primaoca')}</h3>
          <div className="row">
            {([['confirm', t('Potvrdi prijem')], ['accept', t('Prihvati sve')], ['partial', t('Odbij deo')], ['reject', t('Odbij sve')]] as const).map(([step, label]) => <ActionButton key={step} small onClick={() => run(async () => { await api('POST', path + '/trial/' + step); return true })}>{label}</ActionButton>)}
          </div>
        </div>
      )}
      <div className="card">
        <h3>{t('Istorija')}</h3>
        <DataTable
          rows={[...n.history].reverse()}
          rowKey={(_, i) => i}
          columns={[
            { title: t('Vreme'), render: (h) => dt(h.atUtc) },
            { title: t('Šta se desilo'), render: (h) => h.text },
            { title: t('Ko'), render: (h) => h.by ?? t('sistem') },
          ]}
        />
      </div>
      {dialog && (
        <Modal opened onClose={() => setDialog(null)} size={dialog === 'edit' || dialog === 'receipt' ? 860 : 560} title={TITLE[dialog]}>
          {dialog === 'edit' ? <Edit view={v} onSave={async (body) => { if (await run(() => api('PUT', path, body), t('Sačuvano.'))) setDialog(null) }} /> : dialog === 'receipt' ? <Receipt view={v} onSend={(body) => post('receipt', body, t('Prijemnica je upisana.'))} /> : dialog === 'paper' ? (
            <FieldForm
              initial={{ atUtc: nowIso() }}
              fields={[{ k: 'number', label: t('Broj sa obrasca *'), hint: t('dva slova i 9 cifara') }, { k: 'atUtc', label: t('Izdata'), type: 'date' }, { k: 'reason', label: t('Razlog *'), hint: t('npr. nema struje ili interneta'), wide: true }]}
              submitLabel={t('Upiši papirnu')}
              onSubmit={(values) => post('paper', values, t('Papirna otpremnica je upisana.'))}
            />
          ) : <Act key={dialog} dialog={dialog} ready={ready && n.mode !== 'Rail'} onSend={(body) => post(dialog, body, t('Upisano.'))} />}
        </Modal>
      )}
    </>
  )
}

const TITLE: Record<Dialog, string> = { edit: t('Podaci otpremnice'), send: t('Slanje otpremnice'), cancel: t('Storno otpremnice'), paper: t('Papirna zamena'), start: t('Početak prevoza'), accept: t('Prihvatanje delimičnog prijema'), refuse: t('Odbijanje delimičnog prijema'), confirm: t('Potvrda fizičkog prijema'), receipt: t('Prijemnica') }

/** Radnja koja ide portalu, ili je čovek tamo već uradio pa se samo upisuje. */
function Act({ dialog, ready, onSend }: { dialog: Dialog; ready: boolean; onSend: (body: object) => Promise<void> }) {
  const [manual, setManual] = useState(dialog === 'send' && !ready)
  const fields: Field[] = [
    ...(dialog === 'send' && manual ? [{ k: 'officialId', label: t('Oznaka sa portala *'), wide: true } as Field] : []),
    ...(dialog === 'start' || dialog === 'confirm' ? [{ k: 'atUtc', label: dialog === 'start' ? t('Kada je vozilo krenulo') : t('Kada je roba stigla'), type: 'date' } as Field] : []),
    ...(dialog === 'cancel' || dialog === 'refuse' ? [{ k: 'note', label: t('Razlog *'), wide: true } as Field] : []),
  ]
  return (
    <>
      <p>{dialog === 'send' ? (ready ? t('Otpremnica je potpuna. Šalje se pre nego što vozilo krene.') : t('Ova otpremnica ne može da se pošalje odavde. Ako je već na portalu, upišite njenu oznaku.')) : t('Radnja ide portalu otpremnica i ostaje u istoriji.')}</p>
      <Checkbox className="check" label={t('Već je urađeno na portalu, samo upiši')} checked={manual} disabled={dialog === 'send' && !ready} onChange={(e) => setManual(e.currentTarget.checked)} />
      <FieldForm key={String(manual)} initial={{ atUtc: nowIso() }} fields={fields} submitLabel={manual ? t('Upiši') : t('Pošalji')} onSubmit={(values) => onSend({ ...values, atUtc: dialog === 'start' || dialog === 'confirm' ? values.atUtc : null, manual })} />
    </>
  )
}

/** Količine po stavci; početna vrednost je ono što je TMS izmerio na prijemu, ako postoji. */
function Receipt({ view, onSend }: { view: NoteView; onSend: (body: object) => Promise<void> }) {
  const lines = view.note.lines
  const measured = (l: NoteLine) => view.measured.find((m) => m.line === l.number)?.quantityL15
  const initial: Values = {}
  for (const l of lines) initial['received.' + l.number] = measured(l) ?? l.quantity
  const fields = lines.flatMap((l): Field[] => [
    { k: 'received.' + l.number, label: t('{name}: primljeno L15', { name: l.name }), hint: measured(l) === undefined ? t('na otpremnici {n}', { n: fmt(l.quantity) }) : t('na otpremnici {n}, izmereno {m}', { n: fmt(l.quantity), m: fmt(measured(l)) }), type: 'number' },
    { k: 'rejected.' + l.number, label: t('{name}: od toga odbijeno', { name: l.name }), type: 'number' },
    { k: 'remark.' + l.number, label: t('{name}: razlog odbijanja', { name: l.name }), wide: true },
  ])
  return (
    <FieldForm
      initial={initial}
      fields={[...fields, { k: 'note', label: t('Napomena'), wide: true }, { k: 'manual', label: t('Već je urađeno na portalu, samo upiši'), type: 'check' }]}
      submitLabel={t('Pošalji prijemnicu')}
      onSubmit={(v) => onSend({ note: v.note, manual: v.manual, lines: lines.map((l) => ({ number: l.number, received: v['received.' + l.number], rejected: v['rejected.' + l.number], remark: v['remark.' + l.number] })) })}
    />
  )
}

function Edit({ view, onSave }: { view: NoteView; onSave: (body: object) => Promise<void> }) {
  const n = view.note
  const initial = flat(n, ['from', 'to'])
  for (const l of n.lines) { initial['code#' + l.number] = l.code; initial['density#' + l.number] = l.density15 }
  return (
    <FieldForm
      initial={initial}
      fields={[
        { k: 'number', label: t('Broj otpremnice *') },
        { k: 'transport', label: t('Način otpreme'), type: 'select', raw: true, required: true, options: () => TRANSPORT_CHOICES },
        { k: 'vehicle', label: n.mode === 'Rail' ? t('Vagoni') : t('Registracija vozila *') },
        { k: 'orderReference', label: t('Broj porudžbine') },
        { k: 'driverFirstName', label: t('Ime vozača') },
        { k: 'driverLastName', label: t('Prezime vozača') },
        { k: 'plannedStartUtc', label: t('Planiran polazak'), hint: t('prazno: odmah posle slanja'), type: 'date' },
        { k: 'plannedEndUtc', label: t('Planiran dolazak'), type: 'date' },
        { k: 'from.street', label: t('Otprema: ulica i broj *') },
        { k: 'from.city', label: t('Otprema: mesto *') },
        { k: 'to.street', label: t('Isporuka: ulica i broj *') },
        { k: 'to.city', label: t('Isporuka: mesto *') },
        { k: 'to.postalCode', label: t('Isporuka: poštanski broj') },
        { k: 'to.note', label: t('Isporuka: opis mesta') },
        ...n.lines.flatMap((l): Field[] => [{ k: 'code#' + l.number, label: t('{name}: šifra robe *', { name: l.name }) }, { k: 'density#' + l.number, label: t('{name}: gustina na 15 °C, kg/m³ *', { name: l.name }), type: 'number', nullable: true }]),
        { k: 'remark', label: t('Napomena'), wide: true },
      ]}
      onSubmit={(values) => {
        const body = deep(values)
        return onSave({ ...body, history: [], lines: n.lines.map((l) => ({ ...l, code: values['code#' + l.number], density15: values['density#' + l.number] })) })
      }}
    />
  )
}
