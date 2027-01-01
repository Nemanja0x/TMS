import { Modal } from '@mantine/core'
import { api } from '../../api/client'
import type { AdditiveReceipt, Sublot, TankTransfer } from '../../api/types'
import { FieldForm, type Field } from '../../components/FieldForm'
import { t } from '../../i18n'
import { fmt } from '../../lib/format'
import { nm, useLookups } from '../../lib/lookups'
import { useRun } from '../../lib/useRun'

/** Novi prijem aditiva iz IBC kontejnera u rezervoar aditiva. */
export function AdditiveForm({ onClose }: { onClose: () => void }) {
  const L = useLookups()
  const run = useRun()
  const additives = L.materials.filter((m) => m.group === 'Additive' || m.group === 'Marker')
  const fields: Field[] = [
    { k: 'materialId', label: t('Aditiv *'), type: 'select', options: () => additives.map((m) => [m.id, m.name]) },
    {
      k: 'tankId',
      label: t('Rezervoar (prazno = automatska dodela)'),
      type: 'select',
      options: () => L.tanks.filter((tank) => additives.some((m) => m.id === tank.materialId)).map((tank) => [tank.id, `${tank.name} · ${nm(L.materials, tank.materialId)}`]),
    },
    { k: 'ownerId', label: t('Vlasnik aditiva'), hint: t('Kupac koji je doneo svoj aditiv. Prazno: vlasnik rezervoara.'), type: 'select', options: () => L.companies.map((c) => [c.id, c.name]) },
    { k: 'declaredVolumeL', label: t('Deklarisana zapremina L *'), type: 'number' },
    { k: 'declaredMassKg', label: t('Deklarisana masa kg'), type: 'number', nullable: true },
    { k: 'supplierDocumentNumber', label: t('Broj otpremnice') },
    { k: 'note', label: t('Napomena'), wide: true },
  ]
  const create = async (values: Record<string, unknown>) => {
    // Neizabran aditiv ili rezervoar ide kao 0: servis tada javlja šta nedostaje, odnosno sam bira rezervoar.
    const body = { ...values, materialId: values.materialId ?? 0, tankId: values.tankId ?? 0 }
    const created = await run(() => api<AdditiveReceipt>('POST', '/additive-receipts', body), (r) => t('Kreiran prijem {number} u {tank}.', { number: r.number, tank: nm(L.tanks, r.tankId) }))
    if (created) onClose()
  }
  return (
    <Modal opened onClose={onClose} size={1280} title={t('Novi prijem aditiva iz IBC kontejnera')} yOffset={40}>
      <FieldForm fields={fields} initial={{}} onSubmit={create} submitLabel={t('Kreiraj prijem')} />
    </Modal>
  )
}

/** Novi transfer iz rezervoara u rezervoar; izvor je sublot iz kog se roba prenosi. */
export function TransferForm({ sublots, onClose }: { sublots: Sublot[]; onClose: () => void }) {
  const L = useLookups()
  const run = useRun()
  const open = sublots.filter((x) => x.active && !x.closed && x.remainingQuantity > 0)
  const fields: Field[] = [
    { k: 'sourceSublotId', label: t('Izvorni sublot *'), type: 'select', options: () => open.map((x) => [x.id, `${nm(L.tanks, x.tankId)} · ${x.number} · ${nm(L.materials, x.materialId)} · ${fmt(x.remainingQuantity)} L15`]) },
    { k: 'destinationTankId', label: t('Odredišni rezervoar *'), type: 'select', options: () => L.tanks.map((tank) => [tank.id, `${tank.name} · ${nm(L.materials, tank.materialId)}`]) },
    { k: 'orderedQuantity', label: t('Naručena količina L15 *'), type: 'number' },
    {
      k: 'reference',
      label: t('Knjiženje po merenju'),
      type: 'select',
      raw: true,
      required: true,
      options: () => [
        ['Destination', t('odredišnog rezervoara')],
        ['Source', t('izvornog rezervoara')],
      ],
    },
    { k: 'note', label: t('Napomena'), wide: true },
  ]
  const create = async (values: Record<string, unknown>) => {
    // Izvorni rezervoar, materijal i vlasnik slede iz izabranog sublot-a.
    const sublot = open.find((x) => x.id === values.sourceSublotId)
    const body = { ...values, sourceTankId: sublot?.tankId ?? 0, materialId: sublot?.materialId ?? 0, ownerId: sublot?.ownerId ?? 0, sourceSublotId: values.sourceSublotId ?? 0, destinationTankId: values.destinationTankId ?? 0 }
    const created = await run(() => api<TankTransfer>('POST', '/transfers', body), (r) => t('Kreiran transfer {number}.', { number: r.number }))
    if (created) onClose()
  }
  return (
    <Modal opened onClose={onClose} size={1280} title={t('Novi transfer iz rezervoara u rezervoar')} yOffset={40}>
      <FieldForm fields={fields} initial={{ reference: 'Destination' }} onSubmit={create} submitLabel={t('Kreiraj transfer')} />
    </Modal>
  )
}
