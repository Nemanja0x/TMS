import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Loader, Modal } from '@mantine/core'
import { api } from '../../api/client'
import type { Order, Shipment, ShipmentRow, ShipmentType } from '../../api/types'
import { FieldForm, type Field, type Option } from '../../components/FieldForm'
import { RowsEditor, type RowField } from '../../components/RowsEditor'
import { t } from '../../i18n'
import { fmt } from '../../lib/format'
import { byId, goodsName, nm, ofType, useLookups, vehicleLabel } from '../../lib/lookups'
import { useRun } from '../../lib/useRun'
import { SHIPMENT_TABS } from './tabs'

/** Red u unosu segmenata; koja polja se popunjavaju zavisi od vrste naloga. */
type SegmentDraft = {
  compartmentNo?: number | null
  orderId?: number | null
  orderedQuantity?: number | null
  wagonId?: number | null
  declaredMassKg?: number | null
  declaredDensity?: number | null
  tankId?: number | null
  materialId?: number | null
}

/** Novi nalog izabrane vrste: zaglavlje i segmenti. */
export function ShipmentForm({ type, onClose }: { type: ShipmentType; onClose: () => void }) {
  const L = useLookups()
  const run = useRun()
  const receipt = type === 'TruckReceipt' || type === 'RailReceipt'
  const orderType = receipt ? 'Purchase' : 'Sales'
  const orders = useQuery({ queryKey: ['orders', orderType], queryFn: () => api<Order[]>('GET', '/orders?type=' + orderType) })
  // Povraćaj robe se vezuje za nalog za utovar koji je bar delimično utovaren.
  const loads = useQuery({ queryKey: ['shipments', 'TruckLoading'], queryFn: () => api<ShipmentRow[]>('GET', '/shipments?type=TruckLoading'), enabled: type === 'Return' })
  const [segments, setSegments] = useState<SegmentDraft[]>([{ compartmentNo: 1 }])

  const title = t('Novi nalog – {type}', { type: SHIPMENT_TABS.find(([key]) => key === type)![1] })
  const failed = orders.error ?? loads.error
  if (!orders.data || (type === 'Return' && !loads.data))
    return (
      <Modal opened onClose={onClose} size={1280} title={title} yOffset={40}>
        {failed ? <>{t('Greška pri učitavanju: {error}', { error: failed.message })}</> : <Loader size="sm" />}
      </Modal>
    )

  const openOrders = orders.data.filter((o) => o.status === 'Created' || o.status === 'InProgress')
  const orderLabel = (o: Order) => `#${o.id} ${o.externalId || ''} · ${nm(L.companies, o.partnerId)} · ${goodsName(L, o)} · ${fmt(o.quantity)} L${o.exactQuantity ? ' · VIP' : ''}`
  const orderOptions = (): Option[] => openOrders.map((o) => [o.id, orderLabel(o)])
  const takeOrderQuantity = (row: SegmentDraft): SegmentDraft => ({ ...row, orderedQuantity: row.orderedQuantity ?? byId(openOrders, row.orderId)?.quantity ?? null })
  const carriers = (): Option[] => ofType(L, 'Carrier').map((c) => [c.id, c.name])
  const vehicles = (): Option[] => L.vehicles.map((v) => [v.id, `${vehicleLabel(L, v)} (${nm(L.companies, v.carrierId)})`])
  const drivers = (): Option[] => L.persons.filter((p) => p.type === 'TruckDriver').map((p) => [p.id, `${p.firstName} ${p.lastName}`])
  const tanks = (): Option[] => L.tanks.map((tank) => [tank.id, `${tank.name} · ${nm(L.materials, tank.materialId)}`])

  let fields: Field[]
  let segmentFields: RowField<SegmentDraft>[]
  const initial: Record<string, unknown> = { type }
  if (type === 'TruckLoading') {
    fields = [
      { k: 'carrierId', label: t('Prevoznik *'), type: 'select', options: carriers },
      { k: 'vehicleId', label: t('Vozilo *'), type: 'select', options: vehicles },
      { k: 'driverId', label: t('Vozač'), type: 'select', options: drivers },
      { k: 'validTo', label: t('Važi do'), type: 'date' },
      { k: 'note', label: t('Napomena'), wide: true },
    ]
    segmentFields = [
      { k: 'compartmentNo', label: t('Komora') },
      { k: 'orderId', label: t('Prodajna porudžbina'), options: orderOptions, onPick: takeOrderQuantity },
      { k: 'orderedQuantity', label: t('Količina L15') },
    ]
  } else if (type === 'RailLoading' || type === 'RailReceipt') {
    fields = [
      { k: 'consistId', label: t('Kompozicija *'), type: 'select', options: () => L.consists.map((c) => [c.id, t('{name} ({count} VC)', { name: c.name, count: c.wagons.length })]) },
      ...(receipt ? ([{ k: 'supplierDocumentNumber', label: t('Broj otpremnice isporučioca') }, { k: 'internalNumber', label: t('Broj prijema') }] satisfies Field[]) : []),
      { k: 'note', label: t('Napomena'), wide: true },
    ]
    segmentFields = [
      { k: 'wagonId', label: t('Vagon (jedan segment = jedan vagon)'), options: () => L.transportUnits.filter((u) => u.kind === 'Wagon').map((u) => [u.id, u.registrationNumber]) },
      { k: 'orderId', label: receipt ? t('Porudžbenica') : t('Prodajna porudžbina'), options: orderOptions },
      { k: 'orderedQuantity', label: receipt ? t('Deklarisano L15') : t('Količina L15') },
      ...(receipt
        ? ([
            { k: 'declaredMassKg', label: t('Deklarisano neto kg') },
            { k: 'declaredDensity', label: t('Gustina kg/m3') },
            { k: 'tankId', label: t('Prijemni rezervoar'), options: tanks },
          ] satisfies RowField<SegmentDraft>[])
        : []),
    ]
  } else if (type === 'TruckReceipt') {
    fields = [
      { k: 'carrierId', label: t('Prevoznik *'), type: 'select', options: carriers },
      { k: 'vehicleId', label: t('Vozilo *'), type: 'select', options: vehicles },
      { k: 'driverId', label: t('Vozač'), type: 'select', options: drivers },
      { k: 'supplierDocumentNumber', label: t('Broj otpremnice isporučioca') },
      { k: 'internalNumber', label: t('Interni broj prijema') },
      { k: 'note', label: t('Napomena'), wide: true },
    ]
    segmentFields = [
      { k: 'compartmentNo', label: t('Komora') },
      { k: 'orderId', label: t('Porudžbenica'), options: orderOptions, onPick: takeOrderQuantity },
      { k: 'orderedQuantity', label: t('Deklarisano L15') },
      { k: 'declaredMassKg', label: t('Deklarisana masa kg') },
      { k: 'declaredDensity', label: t('Gustina kg/m3') },
      { k: 'tankId', label: t('Prijemni rezervoar'), options: tanks },
    ]
  } else {
    const loaded = (loads.data ?? []).filter((r) => ['PartiallyLoaded', 'Loaded', 'Processed', 'Error'].includes(r.shipment.status))
    initial.returnCase = 'LoadedGoods'
    fields = [
      { k: 'returnCase', label: t('Slučaj *'), type: 'select', raw: true, required: true, options: () => [['LoadedGoods', t('Povraćaj utovarene robe')], ['Calibration', t('Baždarenje mernog sistema')]] },
      { k: 'internalNumber', label: t('Interni broj povraćaja *') },
      { k: 'originalShipmentId', label: t('Nalog za utovar (povraćaj robe)'), type: 'select', options: () => loaded.map((r) => [r.shipment.id, `${r.shipment.number} · ${r.registration}`]) },
      { k: 'vehicleText', label: t('Vozilo (baždarenje)'), hint: t('npr. baždarna cisterna') },
      { k: 'note', label: t('Napomena'), wide: true },
    ]
    segmentFields = [
      { k: 'compartmentNo', label: t('Komora') },
      { k: 'materialId', label: t('Vrsta robe'), options: () => L.materials.map((m) => [m.id, m.name]) },
      { k: 'orderedQuantity', label: t('Količina L15') },
      { k: 'tankId', label: t('Prijemni rezervoar'), options: tanks },
    ]
  }

  const create = async (values: Record<string, unknown>) => {
    // Red bez količine se ne šalje; komora bez broja je prva.
    const body = { ...values, segments: segments.filter((s) => s.orderedQuantity).map((s) => ({ ...s, compartmentNo: s.compartmentNo || 1 })) }
    const created = await run(() => api<Shipment>('POST', '/shipments', body), (r) => t('Kreiran nalog {number}.', { number: r.number }))
    if (created) onClose()
  }

  return (
    <Modal opened onClose={onClose} size={1280} title={title} yOffset={40}>
      <FieldForm fields={fields} initial={initial} onSubmit={create} submitLabel={t('Kreiraj nalog')}>
        <h3>{t('Segmenti')}</h3>
        <RowsEditor fields={segmentFields} rows={segments} onChange={setSegments} create={(count) => ({ compartmentNo: count + 1 })} addLabel={t('+ Dodaj segment')} />
      </FieldForm>
    </Modal>
  )
}
