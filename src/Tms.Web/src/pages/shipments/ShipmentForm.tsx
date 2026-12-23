import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Loader, Modal } from '@mantine/core'
import { api } from '../../api/client'
import type { Order, Shipment, ShipmentRow, ShipmentType } from '../../api/types'
import { FieldForm, type Field, type Option } from '../../components/FieldForm'
import { RowsEditor, type RowField } from '../../components/RowsEditor'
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

  const title = 'Novi nalog – ' + SHIPMENT_TABS.find(([key]) => key === type)![1]
  const failed = orders.error ?? loads.error
  if (!orders.data || (type === 'Return' && !loads.data))
    return (
      <Modal opened onClose={onClose} size={1280} title={title} yOffset={40}>
        {failed ? <>Greška pri učitavanju: {failed.message}</> : <Loader size="sm" />}
      </Modal>
    )

  const openOrders = orders.data.filter((o) => o.status === 'Created' || o.status === 'InProgress')
  const orderLabel = (o: Order) => `#${o.id} ${o.externalId || ''} · ${nm(L.companies, o.partnerId)} · ${goodsName(L, o)} · ${fmt(o.quantity)} L${o.exactQuantity ? ' · VIP' : ''}`
  const orderOptions = (): Option[] => openOrders.map((o) => [o.id, orderLabel(o)])
  const takeOrderQuantity = (row: SegmentDraft): SegmentDraft => ({ ...row, orderedQuantity: row.orderedQuantity ?? byId(openOrders, row.orderId)?.quantity ?? null })
  const carriers = (): Option[] => ofType(L, 'Carrier').map((c) => [c.id, c.name])
  const vehicles = (): Option[] => L.vehicles.map((v) => [v.id, `${vehicleLabel(L, v)} (${nm(L.companies, v.carrierId)})`])
  const drivers = (): Option[] => L.persons.filter((p) => p.type === 'TruckDriver').map((p) => [p.id, `${p.firstName} ${p.lastName}`])
  const tanks = (): Option[] => L.tanks.map((t) => [t.id, `${t.name} · ${nm(L.materials, t.materialId)}`])

  let fields: Field[]
  let segmentFields: RowField<SegmentDraft>[]
  const initial: Record<string, unknown> = { type }
  if (type === 'TruckLoading') {
    fields = [
      { k: 'carrierId', label: 'Prevoznik *', type: 'select', options: carriers },
      { k: 'vehicleId', label: 'Vozilo *', type: 'select', options: vehicles },
      { k: 'driverId', label: 'Vozač', type: 'select', options: drivers },
      { k: 'validTo', label: 'Važi do', type: 'date' },
      { k: 'note', label: 'Napomena', wide: true },
    ]
    segmentFields = [
      { k: 'compartmentNo', label: 'Komora' },
      { k: 'orderId', label: 'Prodajna porudžbina', options: orderOptions, onPick: takeOrderQuantity },
      { k: 'orderedQuantity', label: 'Količina L15' },
    ]
  } else if (type === 'RailLoading' || type === 'RailReceipt') {
    fields = [
      { k: 'consistId', label: 'Kompozicija *', type: 'select', options: () => L.consists.map((c) => [c.id, `${c.name} (${c.wagons.length} VC)`]) },
      ...(receipt ? ([{ k: 'supplierDocumentNumber', label: 'Broj otpremnice isporučioca' }, { k: 'internalNumber', label: 'Broj prijema' }] satisfies Field[]) : []),
      { k: 'note', label: 'Napomena', wide: true },
    ]
    segmentFields = [
      { k: 'wagonId', label: 'Vagon (jedan segment = jedan vagon)', options: () => L.transportUnits.filter((u) => u.kind === 'Wagon').map((u) => [u.id, u.registrationNumber]) },
      { k: 'orderId', label: receipt ? 'Porudžbenica' : 'Prodajna porudžbina', options: orderOptions },
      { k: 'orderedQuantity', label: receipt ? 'Deklarisano L15' : 'Količina L15' },
      ...(receipt
        ? ([
            { k: 'declaredMassKg', label: 'Deklarisano neto kg' },
            { k: 'declaredDensity', label: 'Gustina kg/m3' },
            { k: 'tankId', label: 'Prijemni rezervoar', options: tanks },
          ] satisfies RowField<SegmentDraft>[])
        : []),
    ]
  } else if (type === 'TruckReceipt') {
    fields = [
      { k: 'carrierId', label: 'Prevoznik *', type: 'select', options: carriers },
      { k: 'vehicleId', label: 'Vozilo *', type: 'select', options: vehicles },
      { k: 'driverId', label: 'Vozač', type: 'select', options: drivers },
      { k: 'supplierDocumentNumber', label: 'Broj otpremnice isporučioca' },
      { k: 'internalNumber', label: 'Interni broj prijema' },
      { k: 'note', label: 'Napomena', wide: true },
    ]
    segmentFields = [
      { k: 'compartmentNo', label: 'Komora' },
      { k: 'orderId', label: 'Porudžbenica', options: orderOptions, onPick: takeOrderQuantity },
      { k: 'orderedQuantity', label: 'Deklarisano L15' },
      { k: 'declaredMassKg', label: 'Deklarisana masa kg' },
      { k: 'declaredDensity', label: 'Gustina kg/m3' },
      { k: 'tankId', label: 'Prijemni rezervoar', options: tanks },
    ]
  } else {
    const loaded = (loads.data ?? []).filter((r) => ['PartiallyLoaded', 'Loaded', 'Processed', 'Error'].includes(r.shipment.status))
    initial.returnCase = 'LoadedGoods'
    fields = [
      { k: 'returnCase', label: 'Slučaj *', type: 'select', raw: true, required: true, options: () => [['LoadedGoods', 'Povraćaj utovarene robe'], ['Calibration', 'Baždarenje mernog sistema']] },
      { k: 'internalNumber', label: 'Interni broj povraćaja *' },
      { k: 'originalShipmentId', label: 'Nalog za utovar (povraćaj robe)', type: 'select', options: () => loaded.map((r) => [r.shipment.id, `${r.shipment.number} · ${r.registration}`]) },
      { k: 'vehicleText', label: 'Vozilo (baždarenje)', hint: 'npr. baždarna cisterna' },
      { k: 'note', label: 'Napomena', wide: true },
    ]
    segmentFields = [
      { k: 'compartmentNo', label: 'Komora' },
      { k: 'materialId', label: 'Vrsta robe', options: () => L.materials.map((m) => [m.id, m.name]) },
      { k: 'orderedQuantity', label: 'Količina L15' },
      { k: 'tankId', label: 'Prijemni rezervoar', options: tanks },
    ]
  }

  const create = async (values: Record<string, unknown>) => {
    // Red bez količine se ne šalje; komora bez broja je prva.
    const body = { ...values, segments: segments.filter((s) => s.orderedQuantity).map((s) => ({ ...s, compartmentNo: s.compartmentNo || 1 })) }
    const created = await run(() => api<Shipment>('POST', '/shipments', body), (r) => `Kreiran nalog ${r.number}.`)
    if (created) onClose()
  }

  return (
    <Modal opened onClose={onClose} size={1280} title={title} yOffset={40}>
      <FieldForm fields={fields} initial={initial} onSubmit={create} submitLabel="Kreiraj nalog">
        <h3>Segmenti</h3>
        <RowsEditor fields={segmentFields} rows={segments} onChange={setSegments} create={(count) => ({ compartmentNo: count + 1 })} addLabel="+ Dodaj segment" />
      </FieldForm>
    </Modal>
  )
}
