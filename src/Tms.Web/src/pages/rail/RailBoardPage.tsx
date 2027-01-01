import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router'
import { api } from '../../api/client'
import type { RailBoard, RailWagonSpot } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { PageState } from '../../components/PageState'
import { Pill, StatusPill } from '../../components/Pill'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { fmt } from '../../lib/format'
import { useRun } from '../../lib/useRun'

/** Koloseci i mesta za pretakanje: koji vagon gde stoji i šta čeka sledeću postavu. */
export function RailBoardPage() {
  const run = useRun()
  const { can } = useAuth()
  const query = useQuery({ queryKey: ['rail', 'board'], queryFn: () => api<RailBoard>('GET', '/rail/board'), refetchInterval: 5000 })
  const [picked, setPicked] = useState<RailWagonSpot | null>(null)
  const may = can('receipts.operate') || can('loading.operate')
  const board = query.data
  if (!board) return <><PageHeader title={t('Raspored vagona')} /><PageState queries={[query]} /></>
  const orders = [...new Map(board.waiting.map((w) => [w.shipmentId, w])).values()]
  const place = async (wagon: RailWagonSpot, track: number | null, spot: number | null) => {
    if (await run(() => api('POST', `/rail/${wagon.shipmentId}/place`, { segmentNumber: wagon.segmentNumber, track, place: spot }))) setPicked(null)
  }
  return (
    <>
      <PageHeader title={t('Raspored vagona')} />
      {picked && <div className="card row">{t('Izaberite slobodno mesto za vagon {wagon}.', { wagon: picked.wagon })} <ActionButton small onClick={() => setPicked(null)}>{t('Odustani')}</ActionButton></div>}
      {board.tracks.map((track) => (
        <div className="card" key={track.track}>
          <h2>{t('Kolosek {n}', { n: track.track })}</h2>
          <div className="rail-places">
            {track.places.map(({ place: spot, wagon }) => (
              <div key={spot} className={wagon ? 'rail-place taken' : 'rail-place'}>
                <span className="muted">{t('Mesto {n}', { n: spot })}</span>
                {wagon ? (
                  <>
                    <strong>{wagon.wagon}</strong>
                    <span>{wagon.goods}</span>
                    <Link to={`/nalozi/${wagon.shipmentId}`}>{wagon.shipment}</Link>
                    <StatusPill status={wagon.status} />
                    {may && wagon.status === 'Pending' && <ActionButton small onClick={() => place(wagon, null, null)}>{t('Skloni')}</ActionButton>}
                  </>
                ) : picked ? (
                  <ActionButton small primary onClick={() => place(picked, track.track, spot)}>{t('Postavi ovde')}</ActionButton>
                ) : (
                  <span>{t('slobodno')}</span>
                )}
              </div>
            ))}
          </div>
        </div>
      ))}
      <div className="card">
        <h2>{t('Čekaju mesto')}</h2>
        {orders.length === 0 && <div className="empty">{t('Svi vagoni na otvorenim nalozima imaju mesto.')}</div>}
        {orders.map((o) => (
          <div key={o.shipmentId} className="rail-wait">
            <div className="row spread">
              <span><Link to={`/nalozi/${o.shipmentId}`}>{o.shipment}</Link> <Pill tone="info">{o.loading ? t('utovar') : t('istovar')}</Pill></span>
              {may && <ActionButton small primary onClick={() => run(() => api('POST', `/rail/${o.shipmentId}/arrange`), t('Vagoni su raspoređeni.'))}>{t('Rasporedi sam')}</ActionButton>}
            </div>
            <div className="row">
              {board.waiting.filter((w) => w.shipmentId === o.shipmentId).map((w) => (
                may ? <ActionButton small key={w.segmentNumber} onClick={() => setPicked(w)}>{`${w.wagon} · ${w.goods} · ${fmt(w.quantityL15)} L`}</ActionButton> : <span key={w.segmentNumber}>{w.wagon}</span>
              ))}
            </div>
          </div>
        ))}
      </div>
    </>
  )
}
