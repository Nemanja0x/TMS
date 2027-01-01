import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { NativeSelect, TextInput } from '@mantine/core'
import { useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { KioskConfirmation, KioskShipment, MeterAuthorization, QueueView } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill, StatusPill } from '../../components/Pill'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { fmt } from '../../lib/format'
import { LIVE } from '../../lib/live'
import { fieldDevicesSimulated } from '../../lib/modes'
import { useLookups } from '../../lib/lookups'
import { useRun } from '../../lib/useRun'
import { ShipmentDetailModal } from '../shipments/ShipmentDetail'

type Reader = 'EntryBarrier' | 'Island' | 'DocumentDesk' | 'ExitGate'
type DeviceReply = { message: string }

/**
 * Tok jednog vozila kroz terminal bez opreme: zamenjuje kiosk u čekaonici i čitače na terenu
 * (rampa, ostrvo, mesto štampe, izlaz), da se ceo tok može proći ručno.
 * Postoji samo dok su uređaji na terenu u simulaciji; sa pravim uređajima bi ručno slao njihove događaje pravom sistemu.
 */
export function DriverFlowPage() {
  const { system } = useAuth()
  if (!fieldDevicesSimulated(system))
    return (
      <>
        <PageHeader title={t('Tok vozila (čekaonica i uređaji)')} />
        <div className="card">{t('Uređaji na terenu su u produkcionom režimu; tok vozila se ne može prolaziti ručno.')}</div>
      </>
    )
  return <DriverFlow />
}

function DriverFlow() {
  const L = useLookups()
  const run = useRun()
  const [params, setParams] = useSearchParams()
  const [pins, setPins] = useState<Record<number, string>>({})
  const [openShipment, setOpenShipment] = useState<number | null>(null)
  const tagged = L.transportUnits.filter((u) => u.tagSerial)
  // Izabrana kartica vozila; bez izbora je prva kartica sa spiska (TAG-1001 u probnim podacima).
  const unit = tagged.find((u) => u.tagSerial === (params.get('kartica') ?? 'TAG-1001')) ?? tagged[0]
  const tag = unit?.tagSerial ?? ''

  const queue = useQuery({ queryKey: ['queue'], queryFn: () => api<QueueView>('GET', '/queue'), ...LIVE })
  const mine = unit ? queue.data?.entries.find((e) => e.registration.includes(unit.registrationNumber)) : undefined
  // Dok vozilo nije u redu, kartica se „očitava" na kiosku: servis vraća naloge koji čekaju to vozilo.
  const kiosk = useQuery({
    queryKey: ['kiosk', tag],
    queryFn: () => api<KioskShipment[]>('POST', '/kiosk/check-in', { tagSerial: tag }).catch(() => []),
    enabled: !!unit && !!queue.data && !mine,
    ...LIVE,
  })

  const header = <PageHeader title={t('Tok vozila (čekaonica i uređaji)')} />
  if (!queue.data)
    return (
      <>
        {header}
        <PageState queries={[queue]} />
      </>
    )

  const card = (reader: Reader, label: string, extra?: { bayId: number | null | undefined }) => (
    <ActionButton onClick={() => run(() => api<DeviceReply>('POST', '/devices/card', { reader, tagSerial: tag, ...extra }), (r) => r.message)}>{label}</ActionButton>
  )

  const waitingRoom = () => {
    const shipments = kiosk.data ?? []
    return (
      <>
        <h2>{t('1. Čekaonica: kartica vozila i PIN vozača')}</h2>
        {shipments.length === 0 && <div className="empty">{t('Za ovo vozilo nema naloga koji čekaju.')}</div>}
        {shipments.map((k) => (
          <div key={k.shipmentId} className="card">
            <div className="row">
              <strong>{k.number}</strong>
              <StatusPill status={k.status} />
              <span>{`${k.vehicle} · ${k.driver || t('vozač nije unet')}`}</span>
            </div>
            <DataTable
              rows={k.segments}
              rowKey={(_, i) => i}
              columns={[
                { title: t('Komora'), render: (s) => s.compartment },
                { title: t('Proizvod'), render: (s) => s.product },
                { title: t('Količina L15'), num: true, render: (s) => fmt(s.quantityL15) },
                { title: t('Kupac'), render: (s) => s.customer },
                { title: t('Adresa'), render: (s) => s.address || '–' },
              ]}
            />
            {k.problems.length > 0 && (
              <div className="problems">
                {k.problems.map((problem) => (
                  <Pill key={problem} tone="bad">
                    {problem}
                  </Pill>
                ))}
              </div>
            )}
            <div className="row" style={{ marginTop: 10 }}>
              {/* Vozaču bez PIN-a polje se ne nudi; potvrda tada ide bez njega. */}
              {k.pinRequired && (
                <TextInput w={120} placeholder={t('PIN')} inputMode="numeric" aria-label={t('PIN vozača za nalog {number}', { number: k.number })} value={pins[k.shipmentId] ?? ''} onChange={(e) => setPins({ ...pins, [k.shipmentId]: e.currentTarget.value })} />
              )}
              <ActionButton primary onClick={() => run(() => api<KioskConfirmation>('POST', '/kiosk/confirm', { shipmentId: k.shipmentId, pin: k.pinRequired ? (pins[k.shipmentId] ?? '') : '' }), (r) => t('Redni broj {number}.', { number: r.queueNumber }))}>
                {t('Potvrđujem podatke')}
              </ActionButton>
              <span className="muted">{k.pinRequired ? t('PIN vozača se ne prikazuje; demo PIN-ovi su u README-u.') : t('Vozač nema PIN.')}</span>
            </div>
          </div>
        ))}
      </>
    )
  }

  const inQueue = (row: NonNullable<typeof mine>) => {
    const e = row.entry
    const status = e.status
    return (
      <>
        <div className="card">
          <div className="row">
            <strong>{t('Red. br. {number}', { number: e.queueNumber })}</strong>
            <StatusPill status={status} />
            <span>{t('nalog {number}', { number: row.shipmentNumber ?? '' })}</span>
            {row.bay ? <span>{t('ostrvo {bay}', { bay: row.bay })}</span> : <span className="muted">{e.waitingReason || t('čeka dodelu ostrva')}</span>}
          </div>
          <div className="row" style={{ marginTop: 8 }}>
            <div className="bar" style={{ flex: 1 }} role="progressbar" aria-label={t('Utovarenost naloga')} aria-valuenow={row.progress} aria-valuemin={0} aria-valuemax={100}>
              <i style={{ width: `${row.progress}%` }} />
            </div>
            {row.progress}%
          </div>
        </div>
        {status === 'Called' && (
          <div className="card">
            <h2>{t('2. Ulazna rampa')}</h2>
            <div className="row">
              <ActionButton primary onClick={() => run(() => api<DeviceReply>('POST', '/devices/plate', { registration: unit!.registrationNumber }), (r) => r.message)}>
                {t('LPR kamera očitava tablice')}
              </ActionButton>
              {card('EntryBarrier', t('Kartica na čitaču rampe'))}
            </div>
          </div>
        )}
        {(status === 'Called' || status === 'Entered') && (
          <div className="card">
            <h2>{t('3. Ostrvo: uzemljenje i kartica vozila')}</h2>
            {card('Island', t('Kartica na ostrvu {bay}', { bay: row.bay ?? '' }), { bayId: e.bayId })}
          </div>
        )}
        {(status === 'AtBay' || status === 'Loading') && (
          <div className="card">
            <h2>{t('4. Računar protoka: izbor komore')}</h2>
            <div className="row">
              {row.plan.map((p) => (
                <ActionButton key={p.compartmentNo} primary onClick={() => run(() => api<MeterAuthorization>('POST', '/loading/start', { bayId: e.bayId, compartmentNo: p.compartmentNo, shipmentId: e.shipmentId }), t('Utovar odobren.'))}>
                  {t('Komora {compartment} → {arm}', { compartment: p.compartmentNo, arm: p.arm })}
                </ActionButton>
              ))}
            </div>
            <p className="muted">{t('Komore na različitim rukama mogu da se toče istovremeno.')}</p>
          </div>
        )}
        {status === 'Loaded' && (
          <div className="card">
            <h2>{t('5. Mesto štampe: preuzimanje otpremnice')}</h2>
            {card('DocumentDesk', t('Kartica na mestu štampe'))}
          </div>
        )}
        {(status === 'Loaded' || status === 'DocumentsIssued' || status === 'AtBay' || status === 'Entered') && (
          <div className="card">
            <h2>{t('6. Izlaz')}</h2>
            {card('ExitGate', t('Kartica na izlaznoj rampi'))}
          </div>
        )}
        <ActionButton onClick={() => setOpenShipment(e.shipmentId)}>{t('Otvori nalog')}</ActionButton>
      </>
    )
  }

  return (
    <>
      {header}
      <div className="card row">
        <span>{t('Vozilo (kartica):')}</span>
        <NativeSelect aria-label={t('Vozilo (kartica)')} value={tag} onChange={(e) => setParams({ kartica: e.currentTarget.value })} data={tagged.map((u) => ({ value: u.tagSerial!, label: `${u.registrationNumber} · ${u.tagSerial}` }))} />
        <span className="muted">
          {t('Ova strana zamenjuje čitače na terenu i kiosk u čekaonici, da se tok može proći bez opreme. Sam kiosk, kako ga vidi vozač, je na adresi')}{' '}
          <a href="/kiosk/" target="_blank" rel="noreferrer">
            /kiosk/
          </a>
          .
        </span>
      </div>
      {mine ? inQueue(mine) : waitingRoom()}
      {openShipment !== null && <ShipmentDetailModal id={openShipment} onClose={() => setOpenShipment(null)} />}
    </>
  )
}
