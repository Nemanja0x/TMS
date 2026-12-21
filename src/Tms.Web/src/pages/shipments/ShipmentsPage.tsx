import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Loader } from '@mantine/core'
import { Link, Outlet, useNavigate, useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { ShipmentRow, ShipmentType } from '../../api/types'
import { DataTable, type Column } from '../../components/DataTable'
import { StatusPill } from '../../components/Pill'
import { PageHeader } from '../../layout/PageHeader'
import { fmt } from '../../lib/format'
import { goodsName, useLookups } from '../../lib/lookups'
import { ShipmentForm } from './ShipmentForm'
import { isShipmentType, SHIPMENT_TABS } from './tabs'

/** Nalozi po vrsti: utovar i prijem autocisterni, povraćaj, utovar i istovar vagon cisterni. */
export function ShipmentsPage() {
  const L = useLookups()
  const navigate = useNavigate()
  const [params, setParams] = useSearchParams()
  const requested = params.get('vrsta')
  const type: ShipmentType = isShipmentType(requested) ? requested : 'TruckLoading'
  const [creating, setCreating] = useState(false)
  const list = useQuery({ queryKey: ['shipments', type], queryFn: () => api<ShipmentRow[]>('GET', '/shipments?type=' + type) })

  const detail = (id: number) => ({ pathname: `/nalozi/${id}`, search: params.toString() })
  // Kontrolni (zbirni) segment se ne računa u količine naloga.
  const originals = (r: ShipmentRow) => r.shipment.segments.filter((s) => !s.isControl)
  const columns: Column<ShipmentRow>[] = [
    { title: 'Broj', render: (r) => <Link to={detail(r.shipment.id)}>{r.shipment.number}</Link> },
    { title: 'ERP', render: (r) => r.shipment.externalId || '–' },
    { title: 'Status', render: (r) => <StatusPill status={r.shipment.status} /> },
    { title: 'Vozilo', render: (r) => r.registration },
    { title: 'Vozač', render: (r) => r.driver },
    { title: 'Prevoznik', render: (r) => r.carrier },
    { title: 'Roba', render: (r) => [...new Set(originals(r).map((s) => goodsName(L, s)))].join(', ') },
    { title: 'Naručeno L15', num: true, render: (r) => fmt(originals(r).reduce((a, s) => a + s.orderedQuantity, 0)) },
    { title: 'Realizovano L15', num: true, render: (r) => fmt(originals(r).reduce((a, s) => a + s.loadedQuantity, 0)) },
    {
      title: '',
      render: (r) => (
        <Button size="compact-sm" fz="xs" onClick={() => navigate(detail(r.shipment.id))}>
          Otvori
        </Button>
      ),
    },
  ]

  return (
    <>
      <PageHeader
        title="Nalozi"
        actions={
          <Button variant="filled" onClick={() => setCreating(true)}>
            + Novi nalog
          </Button>
        }
      />
      <div className="tabs" role="tablist">
        {SHIPMENT_TABS.map(([key, label]) => (
          <Button key={key} role="tab" aria-selected={key === type} variant={key === type ? 'filled' : 'default'} color={key === type ? '#16202a' : undefined} onClick={() => setParams({ vrsta: key })}>
            {label}
          </Button>
        ))}
      </div>
      <div className="card">
        {list.isPending ? <Loader size="sm" /> : list.isError ? <>Greška pri učitavanju: {list.error.message}</> : <DataTable columns={columns} rows={list.data} rowKey={(r) => r.shipment.id} />}
      </div>
      {creating && <ShipmentForm type={type} onClose={() => setCreating(false)} />}
      <Outlet />
    </>
  )
}
