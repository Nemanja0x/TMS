import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Loader } from '@mantine/core'
import { Link, Outlet, useMatch, useNavigate, useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { ShipmentRow, ShipmentType } from '../../api/types'
import { DataTable, type Column } from '../../components/DataTable'
import { StatusPill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { fmt } from '../../lib/format'
import { LIVE } from '../../lib/live'
import { goodsName, useLookups } from '../../lib/lookups'
import type { SplitContext } from './ShipmentDetail'
import { ShipmentForm } from './ShipmentForm'
import { isShipmentType, SHIPMENT_TABS } from './tabs'

/**
 * Nalozi po vrsti: utovar i prijem autocisterni, povraćaj, utovar i istovar vagon cisterni.
 * Izabrani nalog se otvara pored liste; lista tada pokazuje samo ono po čemu se nalog prepoznaje.
 */
export function ShipmentsPage() {
  const L = useLookups()
  const navigate = useNavigate()
  const [params] = useSearchParams()
  const requested = params.get('vrsta')
  const type: ShipmentType = isShipmentType(requested) ? requested : 'TruckLoading'
  const opened = useMatch('/nalozi/:id')
  const openId = opened ? Number(opened.params.id) : null
  const [creating, setCreating] = useState(false)
  // Otvoren nalog može da se raširi preko liste (široke tabele vagona i segmenata); izbor važi dok se ne napusti ekran.
  const [wide, setWide] = useState(false)
  // Lista se osvežava sama, kao i otvoren nalog pored nje: točenje menja status naloga bez radnje na ovom ekranu.
  const list = useQuery({ queryKey: ['shipments', type], queryFn: () => api<ShipmentRow[]>('GET', '/shipments?type=' + type), ...LIVE })

  const detail = (id: number) => ({ pathname: `/nalozi/${id}`, search: params.toString() })
  // Kontrolni (zbirni) segment se ne računa u količine naloga.
  const originals = (r: ShipmentRow) => r.shipment.segments.filter((s) => !s.isControl)
  const number: Column<ShipmentRow> = {
    title: t('Nalog'),
    render: (r) => (
      <>
        <Link to={detail(r.shipment.id)} aria-current={r.shipment.id === openId ? 'true' : undefined}>
          {r.shipment.number}
        </Link>
        <span className="sub">{r.shipment.externalId || '–'}</span>
      </>
    ),
  }
  const status: Column<ShipmentRow> = { title: t('Status'), render: (r) => <StatusPill status={r.shipment.status} /> }
  const vehicle: Column<ShipmentRow> = {
    title: t('Vozilo i vozač'),
    render: (r) => (
      <>
        <span className="plate">{r.registration}</span>
        <div>{r.driver}</div>
      </>
    ),
  }
  const ordered: Column<ShipmentRow> = { title: t('Naručeno L15'), num: true, render: (r) => fmt(originals(r).reduce((a, s) => a + s.orderedQuantity, 0)) }
  const columns: Column<ShipmentRow>[] =
    openId === null
      ? [
          number,
          status,
          vehicle,
          { title: t('Prevoznik'), render: (r) => r.carrier },
          { title: t('Roba'), render: (r) => [...new Set(originals(r).map((s) => goodsName(L, s)))].map((goods) => <div key={goods}>{goods}</div>) },
          ordered,
          { title: t('Realizovano L15'), num: true, render: (r) => fmt(originals(r).reduce((a, s) => a + s.loadedQuantity, 0)) },
        ]
      : [number, status, vehicle]

  return (
    <>
      <PageHeader
        title={t('Nalozi')}
        // Promena vrste zatvara otvoreni nalog, jer on pripada drugoj listi.
        middle={<TabBar tabs={SHIPMENT_TABS} value={type} onChange={(key) => navigate({ pathname: '/nalozi', search: '?vrsta=' + key })} />}
        actions={
          <Button variant="filled" onClick={() => setCreating(true)}>
            {t('+ Novi nalog')}
          </Button>
        }
      />
      <div className={openId === null ? 'split' : wide ? 'split open wide' : 'split open'}>
        <div className="card split-list">
          {/* Posle prvog čitanja uvek se crta poslednja lista; neuspelo osvežavanje je ne prazni. */}
          {list.data ? (
            <DataTable columns={columns} rows={list.data} rowKey={(r) => r.shipment.id} rowClass={(r) => (r.shipment.id === openId ? 'selected' : undefined)} />
          ) : list.isPending ? (
            <Loader size="sm" />
          ) : (
            <>{t('Greška pri učitavanju: {error}', { error: list.error.message })}</>
          )}
        </div>
        <Outlet context={{ wide, setWide } satisfies SplitContext} />
      </div>
      {creating && <ShipmentForm type={type} onClose={() => setCreating(false)} />}
    </>
  )
}
