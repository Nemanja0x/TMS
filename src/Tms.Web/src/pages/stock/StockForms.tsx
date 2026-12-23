import { Modal } from '@mantine/core'
import { api } from '../../api/client'
import type { AdditiveReceipt, Sublot, TankTransfer } from '../../api/types'
import { FieldForm, type Field } from '../../components/FieldForm'
import { fmt } from '../../lib/format'
import { nm, useLookups } from '../../lib/lookups'
import { useRun } from '../../lib/useRun'

/** Novi prijem aditiva iz IBC kontejnera u rezervoar aditiva. */
export function AdditiveForm({ onClose }: { onClose: () => void }) {
  const L = useLookups()
  const run = useRun()
  const additives = L.materials.filter((m) => m.group === 'Additive' || m.group === 'Marker')
  const fields: Field[] = [
    { k: 'materialId', label: 'Aditiv *', type: 'select', options: () => additives.map((m) => [m.id, m.name]) },
    {
      k: 'tankId',
      label: 'Rezervoar (prazno = automatska dodela)',
      type: 'select',
      options: () => L.tanks.filter((t) => additives.some((m) => m.id === t.materialId)).map((t) => [t.id, `${t.name} · ${nm(L.materials, t.materialId)}`]),
    },
    { k: 'declaredVolumeL', label: 'Deklarisana zapremina L *', type: 'number' },
    { k: 'declaredMassKg', label: 'Deklarisana masa kg', type: 'number', nullable: true },
    { k: 'supplierDocumentNumber', label: 'Broj otpremnice' },
    { k: 'note', label: 'Napomena', wide: true },
  ]
  const create = async (values: Record<string, unknown>) => {
    // Neizabran aditiv ili rezervoar ide kao 0: servis tada javlja šta nedostaje, odnosno sam bira rezervoar.
    const body = { ...values, materialId: values.materialId ?? 0, tankId: values.tankId ?? 0 }
    const created = await run(() => api<AdditiveReceipt>('POST', '/additive-receipts', body), (r) => `Kreiran prijem ${r.number} u ${nm(L.tanks, r.tankId)}.`)
    if (created) onClose()
  }
  return (
    <Modal opened onClose={onClose} size={1280} title="Novi prijem aditiva iz IBC kontejnera" yOffset={40}>
      <FieldForm fields={fields} initial={{}} onSubmit={create} submitLabel="Kreiraj prijem" />
    </Modal>
  )
}

/** Novi transfer iz rezervoara u rezervoar; izvor je sublot iz kog se roba prenosi. */
export function TransferForm({ sublots, onClose }: { sublots: Sublot[]; onClose: () => void }) {
  const L = useLookups()
  const run = useRun()
  const open = sublots.filter((x) => x.active && !x.closed && x.remainingQuantity > 0)
  const fields: Field[] = [
    { k: 'sourceSublotId', label: 'Izvorni sublot *', type: 'select', options: () => open.map((x) => [x.id, `${nm(L.tanks, x.tankId)} · ${x.number} · ${nm(L.materials, x.materialId)} · ${fmt(x.remainingQuantity)} L15`]) },
    { k: 'destinationTankId', label: 'Odredišni rezervoar *', type: 'select', options: () => L.tanks.map((t) => [t.id, `${t.name} · ${nm(L.materials, t.materialId)}`]) },
    { k: 'orderedQuantity', label: 'Naručena količina L15 *', type: 'number' },
    {
      k: 'reference',
      label: 'Knjiženje po merenju',
      type: 'select',
      raw: true,
      required: true,
      options: () => [
        ['Destination', 'odredišnog rezervoara'],
        ['Source', 'izvornog rezervoara'],
      ],
    },
    { k: 'note', label: 'Napomena', wide: true },
  ]
  const create = async (values: Record<string, unknown>) => {
    // Izvorni rezervoar, materijal i vlasnik slede iz izabranog sublot-a.
    const sublot = open.find((x) => x.id === values.sourceSublotId)
    const body = { ...values, sourceTankId: sublot?.tankId ?? 0, materialId: sublot?.materialId ?? 0, ownerId: sublot?.ownerId ?? 0, sourceSublotId: values.sourceSublotId ?? 0, destinationTankId: values.destinationTankId ?? 0 }
    const created = await run(() => api<TankTransfer>('POST', '/transfers', body), (r) => `Kreiran transfer ${r.number}.`)
    if (created) onClose()
  }
  return (
    <Modal opened onClose={onClose} size={1280} title="Novi transfer iz rezervoara u rezervoar" yOffset={40}>
      <FieldForm fields={fields} initial={{ reference: 'Destination' }} onSubmit={create} submitLabel="Kreiraj transfer" />
    </Modal>
  )
}
