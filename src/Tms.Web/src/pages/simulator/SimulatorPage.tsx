import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal, NativeSelect, Textarea, TextInput } from '@mantine/core'
import { api } from '../../api/client'
import type { DeviceEvent, ErpPosting, Shipment, SimulatorView } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm, type Field } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { StatusPill } from '../../components/Pill'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { dt, fmt, statusLabel } from '../../lib/format'
import { LIVE } from '../../lib/live'
import { useLookups } from '../../lib/lookups'
import { notifyError } from '../../lib/notify'
import { useRun } from '../../lib/useRun'

const SETTINGS: Field[] = [
  { k: 'flowLitersPerSecond', label: t('Brzina točenja (L/s)'), type: 'number' },
  { k: 'temperatureC', label: t('Temperatura robe °C'), type: 'number' },
  { k: 'receiptDeviationPercent', label: t('Odstupanje istovara od deklarisanog %'), type: 'number' },
  { k: 'tankDeviationPercent', label: t('Razlika merilo / rezervoar pri prijemu %'), type: 'number' },
  { k: 'erpOnline', label: t('ERP dostupan'), type: 'check' },
]

const random = (from: number, span: number) => Math.floor(from + Math.random() * span)
/** Primer naloga za utovar kakav šalje ERP; brojevi su nasumični da se svaki primer može poslati. */
const sampleOrder = () =>
  JSON.stringify(
    {
      shipmentNumber: 'SAP-' + random(71000, 9000),
      invalid: false,
      carrierCode: '3002',
      vehicleRegistration: 'NI 456-BB',
      driverName: 'Jovan Ilić',
      items: [
        { orderNumber: 'SO-' + random(10000, 89999), customerCode: '2002', address: 'Main Street 12', productCode: 'ED', quantityL15: 9000, compartment: 1, exactQuantity: false },
        { orderNumber: 'SO-' + random(10000, 89999), customerCode: '2003', address: 'Main Street 12', productCode: 'BMB95', quantityL15: 4000, compartment: 2, exactQuantity: true },
      ],
    },
    null,
    1,
  )

/** Simulator opreme: brzina točenja i odstupanja, kvarovi na rukama, izmereno stanje rezervoara, nalog iz ERP-a, događaji. */
export function SimulatorPage() {
  const { system } = useAuth()
  if (!system?.simulation)
    return (
      <>
        <PageHeader title={t('Simulator opreme')} />
        <div className="card">{t('Svi portovi su u produkcionom režimu; simulator je isključen.')}</div>
      </>
    )
  return <Simulator />
}

function Simulator() {
  const L = useLookups()
  const run = useRun()
  const sim = useQuery({ queryKey: ['sim'], queryFn: () => api<SimulatorView>('GET', '/sim'), ...LIVE })
  const postings = useQuery({ queryKey: ['erp', 'postings'], queryFn: () => api<ErpPosting[]>('GET', '/erp/postings'), ...LIVE })
  const [order, setOrder] = useState(sampleOrder)
  const [offsetTank, setOffsetTank] = useState('')
  const [offsetLiters, setOffsetLiters] = useState('-200')
  const [shown, setShown] = useState<ErpPosting | null>(null)
  // Menja se kada servis odbije čuvanje podešavanja; forma tada kreće od vrednosti sa servisa.
  const [settingsRound, setSettingsRound] = useState(0)

  const header = <PageHeader title={t('Simulator opreme')} />
  if (!sim.data || !postings.data)
    return (
      <>
        {header}
        <PageState queries={[sim, postings]} />
      </>
    )

  const fault = (armId: number, body: object, ok: string) => run(() => api('POST', `/sim/arms/${armId}/fault`, body), ok)
  const tankId = offsetTank || String(L.tanks[0]?.id ?? '')
  const sendOrder = async () => {
    let body: unknown
    try {
      body = JSON.parse(order)
    } catch (error) {
      return notifyError(new Error(t('Neispravan JSON: {error}', { error: error instanceof Error ? error.message : String(error) })))
    }
    const received = await run(() => api<Shipment>('POST', '/erp/loading-orders', body), (r) => t('Primljen nalog {number} ({status}).', { number: r.number, status: statusLabel(r.status) }))
    // Posle slanja stiže nov primer, sa drugim brojevima.
    if (received) setOrder(sampleOrder())
  }

  return (
    <>
      {header}
      <div className="grid g2">
        <div className="card">
          <h2>{t('Podešavanja simulacije')}</h2>
          <FieldForm
            key={settingsRound}
            fields={SETTINGS}
            initial={sim.data.settings}
            onSubmit={async (values) => {
              await run(() => api('PUT', '/sim/settings', values), t('Sačuvano.'), () => setSettingsRound((n) => n + 1))
            }}
          />
        </div>
        <div className="card">
          <h2>{t('Točenja u toku')}</h2>
          <DataTable
            rows={sim.data.runs}
            rowKey={(r) => r.armId}
            columns={[
              { title: t('Ruka'), render: (r) => r.armName },
              { title: t('Referenca'), render: (r) => r.reference },
              { title: t('Utočeno'), num: true, render: (r) => `${fmt(r.loaded)} / ${fmt(r.target)}` },
              {
                title: '',
                render: (r) => (
                  <div className="row">
                    <ActionButton small onClick={() => fault(r.armId, {}, t('Točenje zaustavljeno.'))}>
                      {t('Vozač staje')}
                    </ActionButton>
                    <ActionButton small danger onClick={() => fault(r.armId, { text: t('Gubitak uzemljenja'), invalidMeasurement: false }, t('Simuliran kvar.'))}>
                      {t('Kvar')}
                    </ActionButton>
                    <ActionButton small danger onClick={() => fault(r.armId, { text: t('Kvar mernog sistema'), invalidMeasurement: true }, t('Simuliran kvar.'))}>
                      {t('Kvar + nevalidno merenje')}
                    </ActionButton>
                  </div>
                ),
              },
            ]}
          />
          <h3>{t('Pomeri izmereno stanje rezervoara')}</h3>
          <div className="row">
            <NativeSelect aria-label={t('Rezervoar')} value={tankId} onChange={(e) => setOffsetTank(e.currentTarget.value)} data={L.tanks.map((tank) => ({ value: String(tank.id), label: tank.name }))} />
            <TextInput type="number" w={110} aria-label={t('Pomeraj u litrima')} value={offsetLiters} onChange={(e) => setOffsetLiters(e.currentTarget.value)} />
            <ActionButton onClick={() => run(() => api('POST', `/sim/tanks/${tankId}/offset`, { deltaL: Number(offsetLiters) }), t('Izmereno stanje pomereno.'))}>{t('Primeni (L)')}</ActionButton>
          </div>
        </div>
      </div>
      <div className="card">
        <h2>{t('ERP šalje nalog za utovar')}</h2>
        <Textarea className="json" aria-label={t('Nalog za utovar (JSON)')} spellCheck={false} autosize minRows={8} value={order} onChange={(e) => setOrder(e.currentTarget.value)} />
        <div className="row" style={{ marginTop: 8 }}>
          <ActionButton primary onClick={sendOrder}>
            {t('Pošalji u TMS')}
          </ActionButton>
          <span className="muted">{t('Polje invalid=true poništava nalog sa istim brojem.')}</span>
        </div>
      </div>
      <div className="grid g2">
        <div className="card">
          <h2>{t('Događaji na uređajima')}</h2>
          <DataTable<DeviceEvent>
            rows={sim.data.events.slice(0, 40)}
            rowKey={(_, i) => i}
            columns={[
              { title: t('Vreme'), render: (e) => dt(e.atUtc) },
              { title: t('Uređaj'), render: (e) => e.device },
              { title: t('Događaj'), render: (e) => e.text },
            ]}
          />
        </div>
        <div className="card">
          <h2>{t('Poruke prema ERP-u')}</h2>
          <DataTable<ErpPosting>
            rows={postings.data}
            rowKey={(p) => p.id}
            columns={[
              { title: t('Vreme'), render: (p) => dt(p.createdUtc) },
              { title: t('Vrsta'), render: (p) => p.kind },
              { title: t('Status'), render: (p) => <StatusPill status={p.status} /> },
              { title: t('Pokušaja'), render: (p) => p.attempts },
              {
                title: '',
                render: (p) => (
                  <div className="row">
                    <ActionButton small onClick={() => setShown(p)}>
                      {t('Sadržaj')}
                    </ActionButton>
                    {p.status === 'Failed' && (
                      <ActionButton small onClick={() => run(() => api('POST', `/erp/postings/${p.id}/retry`), t('Poslato.'))}>
                        {t('Ponovi')}
                      </ActionButton>
                    )}
                  </div>
                ),
              },
            ]}
          />
        </div>
      </div>
      {shown && (
        <Modal opened onClose={() => setShown(null)} size={1280} title={shown.kind} yOffset={40}>
          <pre className="payload">{shown.payload}</pre>
        </Modal>
      )}
    </>
  )
}
