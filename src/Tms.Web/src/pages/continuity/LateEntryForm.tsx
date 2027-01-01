import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal, NativeSelect, TextInput } from '@mantine/core'
import { api } from '../../api/client'
import type { LateEntry, Shipment, ShipmentRow } from '../../api/types'
import { FieldForm } from '../../components/FieldForm'
import { RowsEditor } from '../../components/RowsEditor'
import { t } from '../../i18n'
import { fmt } from '../../lib/format'
import { nm, useLookups } from '../../lib/lookups'
import { useRun } from '../../lib/useRun'

type Line = { segmentNumber?: number | null; armId?: number | null; netVolumeL15?: number | null; densityKgM3?: number | null; temperatureC?: number | null }

/** Komore koje se pune: komora sa više naloga ima jedan zajednički (kontrolni) segment. */
const loadable = (s: Shipment) => s.segments.filter((x) => x.isControl || x.controlNumber == null)

/** Unos utovara sa papirnog listića. */
export function LateEntryForm({ onClose }: { onClose: () => void }) {
  const L = useLookups()
  const run = useRun()
  const shipments = useQuery({ queryKey: ['shipments', 'TruckLoading'], queryFn: () => api<ShipmentRow[]>('GET', '/shipments?type=TruckLoading') })
  const [id, setId] = useState<number | null>(null)
  const [lines, setLines] = useState<Line[]>([])
  const [time, setTime] = useState({ started: '', ended: '' })
  const open = (shipments.data ?? []).filter((r) => r.shipment.status === 'Created' || r.shipment.status === 'PartiallyLoaded')
  const shipment = open.find((r) => r.shipment.id === id)?.shipment
  const pick = (value: number | null) => {
    setId(value)
    const s = open.find((r) => r.shipment.id === value)?.shipment
    setLines(s ? loadable(s).map((x) => ({ segmentNumber: x.number, armId: L.arms.find((a) => a.productId === x.productId)?.id ?? null, netVolumeL15: null, densityKgM3: L.products.find((p) => p.id === x.productId)?.density15 ?? null, temperatureC: 15 })) : [])
  }
  return (
    <Modal opened onClose={onClose} size={1100} title={t('Naknadni unos utovara')}>
      <p className="muted">{t('Za utovar koji je obavljen dok sistem nije radio. Količina se knjiži u vreme sa listića, a dan se ponovo obračunava.')}</p>
      <div className="row pad">
        <NativeSelect label={t('Nalog *')} value={id ?? ''} onChange={(e) => pick(e.currentTarget.value ? Number(e.currentTarget.value) : null)} data={[{ value: '', label: '–' }, ...open.map((r) => ({ value: String(r.shipment.id), label: `${r.shipment.number} · ${r.registration} · ${r.driver}` }))]} />
        <TextInput type="datetime-local" label={t('Početak utovara *')} value={time.started} onChange={(e) => setTime({ ...time, started: e.currentTarget.value })} />
        <TextInput type="datetime-local" label={t('Kraj utovara *')} value={time.ended} onChange={(e) => setTime({ ...time, ended: e.currentTarget.value })} />
      </div>
      {shipment && (
        <FieldForm
          initial={{}}
          fields={[{ k: 'paperNumber', label: t('Broj papirnog listića *') }, { k: 'reason', label: t('Zašto je rađeno bez sistema *'), wide: true }]}
          submitLabel={t('Proknjiži')}
          onSubmit={async (values) => {
            const ok = await run(async () => {
              if (!time.started || !time.ended) throw new Error(t('Upišite početak i kraj utovara.'))
              if (lines.some((l) => !l.netVolumeL15 || !l.armId)) throw new Error(t('Za svaku komoru upišite količinu i ruku.'))
              return api<LateEntry>('POST', '/late-entries', { ...values, shipmentId: shipment.id, ...time, lines })
            }, t('Utovar je proknjižen.'))
            if (ok) onClose()
          }}
        >
          <RowsEditor<Line>
            rows={lines}
            onChange={setLines}
            create={() => ({ temperatureC: 15 })}
            addLabel={t('+ Dodaj komoru')}
            fields={[
              { k: 'segmentNumber', label: t('Komora'), options: () => loadable(shipment).map((x) => [x.number, `${x.compartmentNo} · ${nm(L.products, x.productId)} · ${fmt(x.orderedQuantity)} L15`]) },
              { k: 'armId', label: t('Ruka'), options: () => L.arms.filter((a) => a.productId != null).map((a) => [a.id, a.name ?? '']) },
              { k: 'netVolumeL15', label: t('Utočeno L15') },
              { k: 'densityKgM3', label: t('Gustina na 15 °C') },
              { k: 'temperatureC', label: t('Temperatura, °C') },
            ]}
          />
        </FieldForm>
      )}
    </Modal>
  )
}
