import { useState } from 'react'
import { Checkbox, Modal } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { Link, useNavigate, useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { Shipment } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { day } from '../../lib/compliance'
import { dt, fmt } from '../../lib/format'
import { useLookups } from '../../lib/lookups'
import { useRun } from '../../lib/useRun'
import { Emcs } from './Emcs'
import { Hazards } from './Hazards'
import { Parties } from './Parties'
import type { NoteRow, NoteSettings, NoteState, NoteView } from './types'
import { noteWord } from './words'

type Tab = 'izlazne' | 'ulazne' | 'emcs' | 'opasna' | 'firme' | 'podesavanja'

/** Da li je veza sa portalom prava, izmišljena ili je nema. */
export function PortalLine({ state }: { state: NoteState | undefined }) {
  if (!state) return null
  if (state.simulated) return <p className="notice-line">{t('SIMULACIJA: otpremnice se ne šalju portalu, a oznake PROBA nisu važeće.')}</p>
  if (state.problem) return <p className="notice-line">{state.problem} {t('Radnje uradite na portalu, pa ih ovde upišite ručno.')}</p>
  return state.readError ? <p className="notice-line">{t('Promene sa portala se ne čitaju: {error}', { error: state.readError })}</p> : null
}

export function DeliveryNotesPage() {
  const [params, setParams] = useSearchParams()
  const tab = (params.get('deo') as Tab | null) ?? 'izlazne'
  const state = useQuery({ queryKey: ['delivery-notes', 'state'], queryFn: () => api<NoteState>('GET', '/delivery-notes/state'), refetchInterval: 15000 })
  return (
    <>
      <PageHeader
        title={t('e-Otpremnice')}
        middle={<TabBar<Tab> tabs={[['izlazne', t('Izlazne')], ['ulazne', t('Ulazne')], ['emcs', t('EMCS')], ['opasna', t('Opasna roba')], ['firme', t('Podaci firmi')], ['podesavanja', t('Podešavanja')]]} value={tab} onChange={(value) => setParams({ deo: value })} />}
      />
      {tab !== 'emcs' && <PortalLine state={state.data} />}
      {tab === 'emcs' ? <Emcs /> : tab === 'opasna' ? <Hazards /> : tab === 'firme' ? <Parties /> : tab === 'podesavanja' ? state.data ? <Settings settings={state.data.settings} /> : <PageState queries={[state]} /> : <Notes key={tab} incoming={tab === 'ulazne'} />}
    </>
  )
}

function Notes({ incoming }: { incoming: boolean }) {
  const run = useRun()
  const go = useNavigate()
  const L = useLookups()
  const may = useAuth().can('compliance.manage')
  const [all, setAll] = useState(false)
  const [adding, setAdding] = useState(false)
  const list = useQuery({ queryKey: ['delivery-notes', incoming, all], queryFn: () => api<NoteRow[]>('GET', '/delivery-notes?direction=' + (incoming ? 'Receipt' : 'Dispatch') + '&open=' + !all), refetchInterval: 5000 })
  const shipments = useQuery({ queryKey: ['shipments', 'for-delivery-notes'], queryFn: () => api<Shipment[]>('GET', '/shipments'), enabled: adding })
  if (!list.data) return <PageState queries={[list]} />
  const fits = (shipments.data ?? []).filter((s) => (incoming ? s.type === 'TruckReceipt' || s.type === 'RailReceipt' : (s.type === 'TruckLoading' || s.type === 'RailLoading') && (s.status === 'Loaded' || s.status === 'Processed')))
  return (
    <div className="card">
      <div className="row spread pad">
        <Checkbox label={t('Prikaži i završene')} checked={all} onChange={(e) => setAll(e.currentTarget.checked)} />
        {may && <ActionButton onClick={() => setAdding(true)}>{incoming ? t('Upiši ulaznu') : t('Napravi iz naloga')}</ActionButton>}
      </div>
      <DataTable<NoteRow>
        rows={list.data}
        rowKey={(n) => n.id}
        rowClass={(n) => (n.status === 'Cancelled' ? 'dim' : undefined)}
        columns={[
          { title: t('Broj'), render: (n) => <><Link to={'/e-otpremnice/' + n.id}>{n.number}</Link><span className="sub">{dt(n.createdUtc)}</span></> },
          { title: t('Stanje'), render: (n) => <><Pill tone={noteWord(n.status, incoming)[1]}>{noteWord(n.status, incoming)[0]}</Pill>{n.waiting && <span className="sub">{t('čeka odgovor portala')}</span>}{n.problem && n.status !== 'Error' && <span className="sub">{t('poslednja radnja nije prošla')}</span>}</> },
          { title: t('Šta sledi'), render: (n) => (n.due ? <>{n.due}<span className="sub">{n.late ? <Pill tone="bad">{t('rok je prošao {day}', { day: day(n.dueOn) })}</Pill> : t('do {day}', { day: day(n.dueOn) })}</span></> : n.missing > 0 ? t('Dopuniti podatke: {n}', { n: n.missing }) : n.status === 'Draft' ? t('Poslati pre polaska') : '–') },
          { title: incoming ? t('Pošiljalac') : t('Primalac'), render: (n) => n.partner },
          { title: t('Roba'), render: (n) => n.goods },
          { title: t('Količina L15'), num: true, render: (n) => fmt(n.quantity) },
          { title: t('Vozilo'), render: (n) => <>{n.vehicle ?? '–'}{n.shipmentId && <span className="sub"><Link to={'/nalozi/' + n.shipmentId}>{n.shipment}</Link></span>}</> },
        ]}
      />
      {adding && (
        <Modal opened onClose={() => setAdding(false)} size={640} title={incoming ? t('Ulazna otpremnica') : t('Otpremnica iz naloga')}>
          {!shipments.data ? (
            <PageState queries={[shipments]} />
          ) : incoming ? (
            <FieldForm
              initial={{}}
              fields={[
                { k: 'number', label: t('Broj otpremnice *') },
                { k: 'officialId', label: t('Oznaka sa portala') },
                { k: 'shipmentId', label: t('Nalog prijema'), type: 'select', options: () => fits.map((s) => [s.id, s.number ?? '']) },
                { k: 'partnerId', label: t('Dobavljač'), hint: t('ako nema naloga'), type: 'select', options: () => L.companies.map((c) => [c.id, c.name ?? '']) },
                { k: 'goods', label: t('Roba'), hint: t('ako nema naloga') },
                { k: 'quantity', label: t('Količina L15'), type: 'number' },
              ]}
              submitLabel={t('Upiši')}
              onSubmit={async ({ goods, quantity, ...v }) => {
                const made = await run(() => api<NoteView>('POST', '/delivery-notes/incoming', { ...v, lines: goods ? [{ name: goods, quantity }] : [] }), t('Otpremnica je upisana.'))
                if (made) void go('/e-otpremnice/' + made.note.id)
              }}
            />
          ) : fits.length === 0 ? (
            <div className="empty">{t('Nema utovarenih naloga.')}</div>
          ) : (
            <FieldForm
              initial={{}}
              fields={[{ k: 'shipmentId', label: t('Utovaren nalog'), type: 'select', required: true, options: () => fits.map((s) => [s.id, s.number ?? '']) }]}
              submitLabel={t('Napravi otpremnicu')}
              onSubmit={async (v) => {
                const ids = await run(() => api<number[]>('POST', '/delivery-notes/from-shipment/' + v.shipmentId), t('Otpremnica je napravljena.'))
                if (ids) void go('/e-otpremnice/' + ids[0])
              }}
            />
          )}
        </Modal>
      )}
    </div>
  )
}

function Settings({ settings }: { settings: NoteSettings }) {
  const run = useRun()
  const may = useAuth().can('compliance.manage')
  return (
    <div className="card">
      <p className="muted">{t('Rokovi su početni primer. Proverite ih u važećem propisu i upišite svoje. Praznike TMS ne računa.')}</p>
      {!may ? <div className="empty">{t('Za izmenu je potrebno pravo na propise.')}</div> : (
        <FieldForm
          initial={settings}
          fields={[
            { k: 'enabled', label: t('Otpremnica nastaje sama posle utovara'), type: 'check' },
            { k: 'autoSend', label: t('Potpuna otpremnica se šalje bez čekanja'), type: 'check' },
            { k: 'exitWaits', label: t('Izlazna rampa čeka poslatu ili papirnu otpremnicu'), type: 'check' },
            { k: 'confirmWorkingDays', label: t('Potvrda prijema, radnih dana'), type: 'number' },
            { k: 'receiptDays', label: t('Prijemnica, dana od potvrde'), type: 'number' },
            { k: 'answerDays', label: t('Odgovor na delimičan prijem, dana'), type: 'number' },
            { k: 'paperWorkingDays', label: t('Unos papirne, radnih dana'), type: 'number' },
            { k: 'validityDays', label: t('Važenje bez potvrde, dana'), type: 'number' },
            { k: 'warnDays', label: t('Upozorenje pre isteka, dana'), type: 'number' },
            { k: 'startMinutes', label: t('Polazak posle slanja, minuta'), type: 'number' },
            { k: 'travelHours', label: t('Uobičajeno trajanje puta, sati'), type: 'number' },
          ]}
          onSubmit={async (v) => { await run(() => api('PUT', '/delivery-notes/settings', v), t('Sačuvano.')) }}
        />
      )}
    </div>
  )
}
