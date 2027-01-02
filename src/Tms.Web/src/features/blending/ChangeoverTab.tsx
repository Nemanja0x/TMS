import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Checkbox, Modal, TextInput } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { dt, type Tone } from '../../lib/format'
import { byId, nm, useLookups } from '../../lib/lookups'
import { useRefreshLookups, useRun } from '../../lib/useRun'
import { APPROVE, askReason, MANAGE, today, useChoices, VERDICT } from './common'
import type { CargoCheck, CargoDeclaration, Changeover, ChangeoverView } from './types'

const STATUS: Record<Changeover['status'], [string, Tone]> = { Open: [t('u toku'), 'warn'], Done: [t('završena'), 'ok'], Cancelled: [t('otkazana'), ''] }

export function ChangeoverTab() {
  const { can } = useAuth()
  const run = useRun()
  const refresh = useRefreshLookups()
  const pick = useChoices()
  const [adding, setAdding] = useState(false)
  const [openId, setOpen] = useState<number | null>(null)
  const list = useQuery({ queryKey: ['blending', 'changeovers'], queryFn: () => api<ChangeoverView[]>('GET', '/blending/changeovers') })
  const opened = list.data?.find((c) => c.changeover.id === openId)
  return (
    <>
      <div className="row"><p className="muted">{t('Rezervoar prima drugu robu tek kada je prazan, kada su potvrđeni koraci čišćenja i upisana potvrda. Dok promena traje, rezervoar je van rada.')}</p>{can(APPROVE) && <ActionButton primary onClick={() => setAdding(true)}>{t('Nova promena robe')}</ActionButton>}</div>
      {!list.data ? <PageState queries={[list]} /> : (
        <div className="card">
          <DataTable rows={list.data} rowKey={(c) => c.changeover.id} columns={[
            { title: t('Broj'), render: (c) => <button type="button" className="link" onClick={() => setOpen(c.changeover.id)}>{c.changeover.number}</button> },
            { title: t('Rezervoar'), render: (c) => c.tank },
            { title: t('Sa robe na robu'), render: (c) => `${c.from} → ${c.to}` },
            { title: t('Spojivost'), render: (c) => c.changeover.verdict ? <Pill tone={VERDICT[c.changeover.verdict][1]}>{VERDICT[c.changeover.verdict][0]}</Pill> : t('nije upisana') },
            { title: t('Koraci'), num: true, render: ({ changeover: c }) => `${c.steps.filter((s) => s.doneUtc).length} / ${c.steps.length}` },
            { title: t('Potvrda'), render: ({ changeover: c }) => c.certificateNumber ? <>{c.certificateNumber}<span className="sub">{c.certificateBy}</span></> : '–' },
            { title: t('Poslednje tri robe'), render: (c) => c.lastGoods.map((g) => g.material).join(', ') || '–' },
            { title: t('Stanje'), render: (c) => <Pill tone={STATUS[c.changeover.status][1]}>{STATUS[c.changeover.status][0]}</Pill> },
          ]} />
        </div>
      )}
      {adding && (
        <Modal opened onClose={() => setAdding(false)} size={720} title={t('Nova promena robe')}>
          <FieldForm submitLabel={t('Počni')} initial={{}} onSubmit={async (v) => { const r = await run(() => api<ChangeoverView>('POST', '/blending/changeovers', v), t('Promena robe je počela.')); if (r) { void refresh(); setAdding(false); setOpen(r.changeover.id) } }} fields={[
            { k: 'tankId', label: t('Rezervoar *'), type: 'select', options: pick.tanks }, { k: 'toMaterialId', label: t('Nova roba *'), type: 'select', options: pick.materials }, { k: 'reason', label: t('Razlog'), wide: true, hint: t('Obavezan kada spojivost nije upisana ili merač još vidi robu.') },
          ]} />
        </Modal>
      )}
      {opened && <ChangeoverModal view={opened} onClose={() => setOpen(null)} />}
      <Cargo />
    </>
  )
}

function ChangeoverModal({ view: { changeover: c, tank, from, to }, onClose }: { view: ChangeoverView; onClose: () => void }) {
  const { can } = useAuth()
  const run = useRun()
  const refresh = useRefreshLookups()
  const open = c.status === 'Open'
  return (
    <Modal opened onClose={onClose} size={720} title={`${c.number} · ${tank}: ${from} → ${to}`}>
      {c.steps.map((s, i) => <div key={i} className="row"><Checkbox className="check" label={s.text} checked={!!s.doneUtc} disabled={!open || !can(MANAGE)} onChange={(e) => { const done = e.currentTarget.checked; void run(() => api('POST', `/blending/changeovers/${c.id}/step`, { index: i, done, version: c.version })) }} />{s.doneUtc && <span className="muted">{s.doneBy}, {dt(s.doneUtc)}</span>}</div>)}
      {open && can(APPROVE) && (
        <>
          <FieldForm submitLabel={t('Završi i primi novu robu')} initial={{ certificateNumber: '', certificateBy: '', certificateDate: today() }} onSubmit={async (v) => { if (await run(() => api('POST', `/blending/changeovers/${c.id}/finish`, { ...v, version: c.version }), t('Rezervoar sada prima novu robu. Dodelite ga rukama.'))) { void refresh(); onClose() } }} fields={[
            { k: 'certificateNumber', label: t('Broj potvrde o čišćenju') }, { k: 'certificateBy', label: t('Ko je izdao potvrdu') }, { k: 'certificateDate', label: t('Datum potvrde'), type: 'day' },
          ]} />
          <ActionButton danger onClick={() => run(async () => api('POST', `/blending/changeovers/${c.id}/cancel`, { version: c.version, reason: await askReason() }), t('Promena je otkazana.')).then((r) => { if (r) { void refresh(); onClose() } })}>{t('Otkaži promenu')}</ActionButton>
        </>
      )}
    </Modal>
  )
}

/** Prethodni teret cisterne: izjave i provera naloga pre utovara. */
function Cargo() {
  const { can } = useAuth()
  const L = useLookups()
  const run = useRun()
  const pick = useChoices()
  const [adding, setAdding] = useState(false)
  const [number, setNumber] = useState('')
  const [checks, setChecks] = useState<CargoCheck[] | null>(null)
  const list = useQuery({ queryKey: ['blending', 'cargo'], queryFn: () => api<CargoDeclaration[]>('GET', '/blending/cargo') })
  return (
    <div className="card">
      <div className="row"><h3>{t('Prethodni teret cisterni')}</h3>{can(MANAGE) && <ActionButton small onClick={() => setAdding(true)}>{t('Nova izjava')}</ActionButton>}</div>
      <p className="muted">{t('Uslov pre utovara je isključen dok ga ne uključite u pravilima. TMS zna samo za točenja na ovom terminalu i za ono što je upisano ovde.')}</p>
      <div className="row"><TextInput label={t('Broj naloga')} value={number} onChange={(e) => setNumber(e.currentTarget.value)} /><ActionButton onClick={() => run(() => api<CargoCheck[]>('GET', `/blending/cargo/check?shipment=${encodeURIComponent(number.trim())}`)).then((r) => r && setChecks(r))}>{t('Proveri komore')}</ActionButton></div>
      {checks && <DataTable rows={checks} rowKey={(c) => c.compartment} columns={[{ title: t('Komora'), num: true, render: (c) => c.compartment }, { title: t('Roba'), render: (c) => c.product }, { title: t('Prethodni teret'), render: (c) => c.last ? <>{c.last.name}<span className="sub">{c.last.source}, {dt(c.last.atUtc)}</span></> : t('nepoznat') }, { title: t('Ocena'), render: (c) => c.problem ? <Pill tone="bad">{c.problem}</Pill> : <Pill tone="ok">{t('može')}</Pill> }]} />}
      {!list.data ? <PageState queries={[list]} /> : <DataTable rows={list.data} rowKey={(d) => d.id} columns={[{ title: t('Vozilo'), render: (d) => byId(L.transportUnits, d.unitId)?.registrationNumber ?? `#${d.unitId}` }, { title: t('Komora'), num: true, render: (d) => d.compartmentNo }, { title: t('Prethodni teret'), render: (d) => d.materialId ? nm(L.materials, d.materialId) : d.cargo ?? '–' }, { title: t('Čišćenje'), render: (d) => d.cleaningCertificate ? <>{d.cleaningCertificate}<span className="sub">{dt(d.cleanedUtc)}</span></> : '–' }, { title: t('Upisao'), render: (d) => <>{d.declaredBy}<span className="sub">{dt(d.atUtc)}</span></> }]} />}
      {adding && (
        <Modal opened onClose={() => setAdding(false)} size={760} title={t('Izjava o prethodnom teretu')}>
          <FieldForm initial={{ compartmentNo: 1 }} onSubmit={async (v) => { if (await run(() => api('POST', '/blending/cargo', v), t('Sačuvano.'))) setAdding(false) }} fields={[
            { k: 'unitId', label: t('Vozilo *'), type: 'select', options: () => L.transportUnits.map((u) => [u.id, u.registrationNumber ?? `#${u.id}`]) }, { k: 'compartmentNo', label: t('Komora'), type: 'number' }, { k: 'materialId', label: t('Prethodni teret'), type: 'select', options: pick.materials }, { k: 'cargo', label: t('Teret koji nije u šifarniku') },
            { k: 'unloadedUtc', label: t('Kada je istovaren'), type: 'date' }, { k: 'cleaningCertificate', label: t('Broj potvrde o čišćenju') }, { k: 'cleanedUtc', label: t('Kada je očišćeno'), type: 'date' },
          ]} />
        </Modal>
      )}
    </div>
  )
}
