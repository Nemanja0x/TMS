import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Checkbox, Modal, NumberInput, Textarea, TextInput } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill, StatusPill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { dt } from '../../lib/format'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { terminalDateTime, useTerminal } from '../../lib/terminal'
import { useRun } from '../../lib/useRun'
import { Drawing, Qr } from './parts'
import type { CreatedLink, DriverSettings, SignatureRow, TripRow } from './types'

const TABS = [['trips', t('Vožnje i veze')], ['signatures', t('Potpisi')], ['settings', t('Podešavanja')]] as const
const CHECK: Record<TripRow['check'], [string, '' | 'ok' | 'warn']> = { None: [t('nije počet'), ''], Open: [t('nije završen'), 'warn'], Done: [t('završen'), 'ok'] }

/** Vozači na putu: kome je poslata veza, ko ju je otvorio i šta je uradio. */
export function TripsPage() {
  const [tab, setTab] = useState<(typeof TABS)[number][0]>('trips')
  return (
    <>
      <PageHeader title={t('Vozači na putu')} middle={<TabBar tabs={TABS} value={tab} onChange={setTab} />} />
      {tab === 'trips' ? <Trips /> : tab === 'signatures' ? <Signatures /> : <Settings />}
    </>
  )
}

function Trips() {
  const run = useRun()
  const { can } = useAuth()
  const manage = can('driver.links') || can('appointments.manage')
  const terminal = useTerminal()
  const [created, setCreated] = useState<{ row: TripRow; link: CreatedLink } | null>(null)
  const trips = useQuery({ queryKey: ['driver-app', 'trips'], queryFn: () => api<TripRow[]>('GET', '/driver-app/trips') })
  if (!trips.data) return <PageState queries={[trips]} />
  const create = async (row: TripRow) => {
    const link = await run(async () => {
      if (row.link && !(await confirmAction(t('Stara veza prestaje da važi. Napraviti novu?')))) throw new Cancelled()
      return api<CreatedLink>('POST', '/driver-app/links', { shipmentId: row.shipmentId, appointmentId: row.shipmentId ? null : row.appointmentId, hours: null })
    })
    if (link) setCreated({ row, link })
  }
  const save = async (id: number, number: string | null) => {
    const data = await run(() => api('GET', `/driver-app/transport/${id}`))
    if (!data) return
    const a = document.createElement('a')
    a.href = URL.createObjectURL(new Blob([JSON.stringify(data, null, 2)], { type: 'application/json' }))
    a.download = `${number}.json`
    a.click()
  }
  return (
    <div className="card">
      <DataTable<TripRow>
        rows={trips.data}
        rowKey={(r) => `${r.shipmentId}-${r.appointmentId}`}
        columns={[
          { title: t('Termin'), render: (r) => terminalDateTime(r.startUtc, terminal.data?.timeZone) },
          { title: t('Nalog'), render: (r) => <>{r.number} {r.status ? <StatusPill status={r.status} /> : <Pill>{t('samo termin')}</Pill>}</> },
          { title: t('Vozilo'), render: (r) => <>{r.vehicle || '–'}<span className="sub">{[r.driver, r.carrier].filter(Boolean).join(', ')}</span></> },
          { title: t('Veza'), render: (r) => (r.link ? <><Pill tone={r.link.lastUsedUtc ? 'ok' : 'warn'}>{r.link.lastUsedUtc ? t('otvorena') : t('nije otvorena')}</Pill><span className="sub">{t('važi do {day}', { day: terminalDateTime(r.link.expiresUtc, terminal.data?.timeZone) })}</span></> : '–') },
          { title: t('Obaveštenje'), render: (r) => (r.safetyConfirmed ? <Pill tone="ok">{t('potvrđeno')}</Pill> : '–') },
          { title: t('Pregled cisterne'), render: (r) => <Pill tone={CHECK[r.check][1]}>{CHECK[r.check][0]}</Pill> },
          {
            title: '',
            render: (r) => (
              <div className="row">
                {manage && <ActionButton small primary={!r.link} onClick={() => create(r)}>{r.link ? t('Nova veza') : t('Napravi vezu')}</ActionButton>}
                {manage && r.link && <ActionButton small danger onClick={() => run(() => api('POST', `/driver-app/links/${r.link!.id}/revoke`, { version: r.link!.version }), t('Veza je opozvana.'))}>{t('Opozovi')}</ActionButton>}
                {r.shipmentId && r.type === 'TruckLoading' && <ActionButton small onClick={() => save(r.shipmentId!, r.number)}>{t('Podaci o prevozu')}</ActionButton>}
              </div>
            ),
          },
        ]}
      />
      <p className="muted">{t('„Podaci o prevozu“ su običan JSON, osnova za kasnije povezivanje. Nisu usklađeni sa eFTI ni eCMR.')}</p>
      {created && (
        <Modal opened onClose={() => setCreated(null)} title={t('Veza za vozača: {number}', { number: created.row.number ?? '' })}>
          <Qr size={created.link.qrSize} path={created.link.qrPath} />
          <TextInput readOnly label={t('Adresa')} value={created.link.url} onFocus={(e) => e.currentTarget.select()} mt={10} />
          <p>{t('Vozač skenira kod ili otvara adresu. Prikazuje se samo sada: kada zatvorite prozor, možete samo da napravite novu.')}</p>
          <Button onClick={() => void navigator.clipboard?.writeText(created.link.url)}>{t('Kopiraj adresu')}</Button>
        </Modal>
      )}
    </div>
  )
}

function Signatures() {
  const list = useQuery({ queryKey: ['driver-app', 'signatures'], queryFn: () => api<SignatureRow[]>('GET', '/driver-app/signatures') })
  if (!list.data) return <PageState queries={[list]} />
  return (
    <div className="card">
      <p className="muted">{t('Potpis prstom na ekranu uz otisak sadržaja. Nije kvalifikovani elektronski potpis.')}</p>
      <DataTable<SignatureRow>
        rows={list.data}
        rowKey={(r) => r.signature.id}
        columns={[
          { title: t('Dokument'), render: (r) => r.signature.documentTitle },
          { title: t('Potpisao'), render: (r) => <>{r.signature.signerName}<span className="sub">{dt(r.signature.atUtc)}{r.signature.pinChecked && `, ${t('uz PIN')}`}</span></> },
          { title: t('Potpis'), render: (r) => <Drawing path={r.signature.drawing} /> },
          { title: t('Sadržaj'), render: (r) => <><Pill tone={r.matches ? 'ok' : 'bad'}>{r.matches ? t('isti kao pri potpisu') : t('promenjen ili zamenjen')}</Pill><span className="sub" title={r.signature.contentHash}>{r.signature.contentHash.slice(0, 16)}…</span></> },
        ]}
      />
    </div>
  )
}

function Settings() {
  const settings = useQuery({ queryKey: ['driver-app', 'settings'], queryFn: () => api<DriverSettings>('GET', '/driver-app/settings') })
  return settings.data ? <SettingsForm key={settings.data.version} initial={settings.data} /> : <PageState queries={[settings]} />
}
function SettingsForm({ initial }: { initial: DriverSettings }) {
  const run = useRun()
  const { can } = useAuth()
  const [s, setS] = useState(initial)
  const set = (change: Partial<DriverSettings>) => setS((old) => ({ ...old, ...change }))
  return (
    <div className="card" style={{ display: 'grid', gap: 12, maxWidth: 760 }}>
      <TextInput label={t('Javna adresa strane')} description={t('Na primer https://terminal.example. Kada je uneta, na nove dokumente se stavlja QR kod za proveru.')} value={s.publicUrl ?? ''} onChange={(e) => set({ publicUrl: e.currentTarget.value })} />
      <NumberInput label={t('Koliko sati veza važi posle termina')} min={1} max={720} value={s.linkHours} onChange={(v) => set({ linkHours: Number(v) })} />
      <Checkbox label={t('Vozač sme da uđe u red sa telefona')} description={t('Servis tada ne zna da li je vozilo stvarno stiglo.')} checked={s.checkInFromPhone} onChange={(e) => set({ checkInFromPhone: e.currentTarget.checked })} />
      <Textarea label={t('Bezbednosno obaveštenje')} description={t('Posle izmene teksta vozači ga potvrđuju ponovo.')} autosize minRows={4} value={s.safetyText ?? ''} onChange={(e) => set({ safetyText: e.currentTarget.value })} />
      <Textarea label={t('Bezbednosno obaveštenje na engleskom')} autosize minRows={4} value={s.safetyTextEn ?? ''} onChange={(e) => set({ safetyTextEn: e.currentTarget.value })} />
      {can('driver.links') && <div className="row"><ActionButton primary onClick={() => run(() => api('PUT', '/driver-app/settings', s), t('Sačuvano.'))}>{t('Sačuvaj')}</ActionButton></div>}
    </div>
  )
}
