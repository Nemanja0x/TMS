import { useState } from 'react'
import { Modal, NativeSelect, TextInput } from '@mantine/core'
import { api } from '../../api/client'
import type { Berth, Vessel, VesselCall, VesselCargo } from '../../api/types'
import { ActionButton } from '../../components/ActionButton'
import { FieldForm } from '../../components/FieldForm'
import { t } from '../../i18n'
import { CARGO_WAY } from '../../lib/bulk'
import { useLookups } from '../../lib/lookups'
import { useRun } from '../../lib/useRun'

type Props = { call: Partial<VesselCall>; vessels: Vessel[]; berths: Berth[]; onClose: () => void; onSaved: (id: number) => void }

/** Najava broda: brod, vez, ugovoreno vreme i stavke tereta. */
export function CallForm({ call, vessels, berths, onClose, onSaved }: Props) {
  const L = useLookups()
  const run = useRun()
  const [cargo, setCargo] = useState<Partial<VesselCargo>[]>(call.cargo ?? [{ direction: 'Receipt' }])
  const change = (index: number, patch: Partial<VesselCargo>) => setCargo((rows) => rows.map((r, i) => (i === index ? { ...r, ...patch } : r)))
  const pick = (value: string) => (value ? Number(value) : undefined)
  return (
    <Modal opened onClose={onClose} size={960} title={call.id ? t('Izmena najave {number}', { number: call.number ?? '' }) : t('Najava broda')}>
      <FieldForm
        initial={call}
        fields={[
          { k: 'vesselId', label: t('Brod *'), type: 'select', required: true, options: () => vessels.map((v) => [v.id, v.name]) },
          { k: 'berthId', label: t('Vez'), type: 'select', options: () => berths.filter((b) => b.active).map((b) => [b.id, b.name]) },
          { k: 'etaUtc', label: t('Očekivani dolazak *'), type: 'date' },
          { k: 'plannedHours', label: t('Koliko se očekuje na vezu, h'), type: 'number' },
          { k: 'voyage', label: t('Putovanje') },
          { k: 'agent', label: t('Agent') },
          { k: 'allowedHours', label: t('Ugovoreno vreme stajanja, h'), type: 'number' },
          { k: 'noticeHours', label: t('Vreme teče posle obaveštenja, h'), hint: t('Ako je brod vezan ranije, teče od vezivanja.'), type: 'number' },
          { k: 'demurragePerDay', label: t('Prekostojnica po danu'), type: 'number' },
          { k: 'despatchPerDay', label: t('Nagrada za ušteđen dan'), type: 'number' },
          { k: 'onceOnDemurrage', label: t('Posle isteka se odbija samo zastoj broda'), type: 'check' },
          { k: 'note', label: t('Napomena'), wide: true },
        ]}
        onSubmit={async (values) => {
          const saved = await run(() => api<VesselCall>(call.id ? 'PUT' : 'POST', '/marine/calls' + (call.id ? `/${call.id}` : ''), { ...values, cargo }), t('Sačuvano.'))
          if (saved) onSaved(saved.id)
        }}
      >
        <h3>{t('Teret')}</h3>
        {cargo.map((row, i) => (
          <div className="row cargo-row" key={i}>
            <NativeSelect label={t('Smer')} value={row.direction} onChange={(e) => change(i, { direction: e.currentTarget.value as VesselCargo['direction'] })} data={[{ value: 'Receipt', label: CARGO_WAY.Receipt }, { value: 'Dispatch', label: CARGO_WAY.Dispatch }]} />
            <NativeSelect label={t('Roba')} value={row.materialId ?? ''} onChange={(e) => change(i, { materialId: pick(e.currentTarget.value) })} data={[{ value: '', label: '' }, ...L.materials.map((m) => ({ value: String(m.id), label: m.name ?? '' }))]} />
            <NativeSelect label={t('Vlasnik')} value={row.ownerId ?? ''} onChange={(e) => change(i, { ownerId: pick(e.currentTarget.value) })} data={[{ value: '', label: '' }, ...L.companies.map((c) => ({ value: String(c.id), label: c.name ?? '' }))]} />
            <TextInput label={t('Količina L15')} type="number" value={row.nominatedL15 ?? ''} onChange={(e) => change(i, { nominatedL15: pick(e.currentTarget.value) })} />
            {cargo.length > 1 && <ActionButton small danger onClick={() => setCargo((rows) => rows.filter((_, j) => j !== i))}>{t('Ukloni')}</ActionButton>}
          </div>
        ))}
        <ActionButton small onClick={() => setCargo((rows) => [...rows, { direction: rows[0]?.direction ?? 'Receipt' }])}>{t('Dodaj stavku')}</ActionButton>
      </FieldForm>
    </Modal>
  )
}
