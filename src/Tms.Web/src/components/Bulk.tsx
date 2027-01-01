// Početak, kraj i spisak pretovara, isti za brod i cevovod.
import { useState } from 'react'
import { Modal } from '@mantine/core'
import { api } from '../api/client'
import type { BulkFinding, BulkMovement, BulkProgress } from '../api/types'
import { useAuth } from '../auth/context'
import { t } from '../i18n'
import { MOVEMENT } from '../lib/bulk'
import { dt, fmt } from '../lib/format'
import { nm, useLookups } from '../lib/lookups'
import { ask, Cancelled, confirmAction } from '../lib/prompts'
import { useRun } from '../lib/useRun'
import { ActionButton } from './ActionButton'
import { DataTable } from './DataTable'
import { FieldForm, type Field } from './FieldForm'
import { Pill } from './Pill'

export function Findings({ findings }: { findings: BulkFinding[] }) {
  if (findings.length === 0) return null
  return (
    <ul className="findings">
      {findings.map((f) => <li key={f.text}><Pill tone={f.blocking ? 'bad' : 'warn'}>{f.blocking ? t('blokada') : t('upozorenje')}</Pill> {f.text}</li>)}
    </ul>
  )
}

type StartProps = { title: string; path: string; materialId: number; tankId?: number | null; allowInterface?: boolean; onClose: () => void }

/** Izbor rezervoara i početno stanje merila; mere rezervoara servis čita sam. */
export function BulkStartDialog({ title, path, materialId, tankId, allowInterface, onClose }: StartProps) {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  // Rezervoari sa istom robom su prvi; ostali služe samo za mešavinu serija.
  const tanks = [...L.tanks].sort((a, b) => Number(b.materialId === materialId) - Number(a.materialId === materialId)).filter((x) => allowInterface || x.materialId === materialId)
  const fields: Field[] = [
    { k: 'tankId', label: t('Rezervoar *'), type: 'select', required: true, options: () => tanks.map((x) => [x.id, `${x.name} · ${nm(L.materials, x.materialId)}`]) },
    { k: 'meterOpenL', label: t('Početno stanje merila L'), hint: t('Prazno ako se količina meri samo u rezervoaru.'), type: 'number', nullable: true },
    ...(allowInterface ? [{ k: 'interface', label: t('Mešavina na granici serija (ide u rezervoar sa drugom robom)'), type: 'check' } as Field] : []),
    ...(can('override') ? [{ k: 'overrideReason', label: t('Razlog za premošćenje blokade'), hint: t('Samo ako blokada postoji i vođa smene je prihvata.'), wide: true } as Field] : []),
  ]
  return (
    <Modal opened onClose={onClose} size={720} title={title}>
      <FieldForm initial={{ tankId, interface: false }} fields={fields} submitLabel={t('Počni pretovar')} onSubmit={async (values) => { if (await run(() => api('POST', path, values), t('Pretovar je počeo.'))) onClose() }} />
    </Modal>
  )
}

function BulkStopDialog({ movement, onClose }: { movement: BulkMovement; onClose: () => void }) {
  const run = useRun()
  return (
    <Modal opened onClose={onClose} size={760} title={t('Završi pretovar {number}', { number: movement.number })}>
      <p className="muted">{t('Završne mere rezervoara servis čita sam. Promet kamiona i vagona kroz isti rezervoar odbija od razlike.')}</p>
      <FieldForm
        initial={{ basis: 'Tank', meterFactor: 1 }}
        fields={[
          { k: 'basis', label: t('Knjiži se po'), type: 'select', raw: true, required: true, options: () => [['Tank', t('merama rezervoara')], ['Meter', t('merilu')], ['Manual', t('ručno unetoj količini')]] },
          { k: 'meterCloseL', label: t('Završno stanje merila L'), type: 'number', nullable: true },
          { k: 'meterFactor', label: t('Faktor merila'), type: 'number', nullable: true },
          { k: 'manualL15', label: t('Količina ručno L15'), type: 'number', nullable: true },
          { k: 'density15', label: t('Gustina kg/m3'), type: 'number', nullable: true },
          { k: 'ticketNumber', label: t('Broj listića') },
          { k: 'note', label: t('Napomena'), wide: true },
        ]}
        submitLabel={t('Završi i proknjiži')}
        onSubmit={async (values) => { if (await run(() => api('POST', `/bulk/${movement.id}/stop`, values), t('Pretovar je proknjižen.'))) onClose() }}
      />
    </Modal>
  )
}

export function BulkTable({ movements }: { movements: BulkProgress[] }) {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const [stop, setStop] = useState<BulkMovement | null>(null)
  const reverse = (m: BulkMovement) =>
    run(async () => {
      const reason = await ask(t('Razlog poništavanja knjiženja {number}', { number: m.number }))
      if (reason === null) throw new Cancelled()
      return api('POST', `/bulk/${m.id}/reverse`, { reason })
    }, t('Knjiženje je poništeno.'))
  const cancel = (m: BulkMovement) =>
    run(async () => {
      if (!(await confirmAction(t('Otkazati pretovar {number}? Ništa neće biti proknjiženo.', { number: m.number })))) throw new Cancelled()
      return api('POST', `/bulk/${m.id}/cancel`)
    }, t('Pretovar je otkazan.'))
  return (
    <>
      <DataTable<BulkProgress>
        rows={movements}
        rowKey={(p) => p.movement.id}
        rowClass={(p) => (p.movement.status === 'Reversed' || p.movement.status === 'Cancelled' ? 'dim' : undefined)}
        columns={[
          { title: t('Broj'), render: ({ movement: m }) => <>{m.number}{m.interface && <span className="sub">{t('mešavina')}</span>}</> },
          { title: t('Rezervoar'), render: ({ movement: m }) => nm(L.tanks, m.tankId) },
          { title: t('Vreme'), render: ({ movement: m }) => <>{dt(m.startedUtc)}<span className="sub">{m.endedUtc ? dt(m.endedUtc) : ''}</span></> },
          { title: t('Po rezervoaru L15'), num: true, render: (p) => fmt(p.movement.status === 'InProgress' ? p.movedL15 : p.movement.tankL15) },
          { title: t('Po merilu L15'), num: true, render: ({ movement: m }) => fmt(m.meterL15) },
          { title: t('Proknjiženo L15'), num: true, render: ({ movement: m }) => fmt(m.bookedL15) },
          { title: t('Stanje'), render: (p) => <><Pill tone={MOVEMENT[p.movement.status][1]}>{MOVEMENT[p.movement.status][0]}</Pill>{p.rateM3h != null && <span className="sub">{t('{rate} m3/h, kraj oko {time}', { rate: fmt(p.rateM3h), time: dt(p.finishUtc) })}</span>}</> },
          {
            title: '',
            render: ({ movement: m }) => (
              <div className="row">
                {m.status === 'InProgress' && can('bulk.operate') && <><ActionButton small primary onClick={() => setStop(m)}>{t('Završi')}</ActionButton><ActionButton small danger onClick={() => cancel(m)}>{t('Otkaži')}</ActionButton></>}
                {m.status === 'Completed' && can('stock.manage') && <ActionButton small danger onClick={() => reverse(m)}>{t('Poništi')}</ActionButton>}
              </div>
            ),
          },
        ]}
      />
      {stop && <BulkStopDialog movement={stop} onClose={() => setStop(null)} />}
    </>
  )
}
