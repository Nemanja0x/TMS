import { useQuery } from '@tanstack/react-query'
import { VisuallyHidden } from '@mantine/core'
import { Link } from 'react-router'
import { api } from '../../api/client'
import type { ArmState, Bay, QueueRow, QueueView, SimulatorView } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { AttentionList } from '../../components/AttentionList'
import { PageState } from '../../components/PageState'
import { Pill, StatusPill } from '../../components/Pill'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { fmt } from '../../lib/format'
import { LIVE } from '../../lib/live'
import { fieldDevicesSimulated } from '../../lib/modes'
import { nm, useLookups } from '../../lib/lookups'
import { useRun } from '../../lib/useRun'

const FREE_LABEL: Record<Bay['kind'], string> = {
  TruckLoading: t('Slobodno'),
  TruckUnloading: t('Istovarno mesto'),
  RailLoading: t('Utovar vagon cisterni'),
  RailUnloading: t('Istovar vagon cisterni'),
}
const KIND: Record<Bay['kind'], string> = {
  TruckLoading: t('utovar AC'),
  TruckUnloading: t('istovar'),
  RailLoading: t('železnica'),
  RailUnloading: t('železnica'),
}

/** Vozilo sa brojem naloga; broj vodi na nalog. */
function Vehicle({ row }: { row: QueueRow }) {
  return (
    <span className="place-vehicle">
      <span className="plate">{row.registration}</span>
      {row.shipmentNumber ? <Link to={`/nalozi/${row.entry.shipmentId}`}>{row.shipmentNumber}</Link> : '–'}
    </span>
  )
}

/**
 * Pregled pretakališta: tabla sa redom po mestu (vozilo, ruke, točenje u toku) i pored nje vozila koja čekaju poziv.
 * Uobičajeno stanje ruke se ne ispisuje; vidi se samo ono što odstupa ili se upravo dešava.
 */
export function OverviewPage() {
  const L = useLookups()
  const run = useRun()
  const { system } = useAuth()
  const arms = useQuery({ queryKey: ['loading', 'arms'], queryFn: () => api<ArmState[]>('GET', '/loading/arms'), ...LIVE })
  const queue = useQuery({ queryKey: ['queue'], queryFn: () => api<QueueView>('GET', '/queue'), ...LIVE })
  // Stanje semafora ostrva daje simulator opreme, i to samo dok su uređaji na terenu simulirani;
  // sa pravim semaforima bi stanje iz simulatora bilo netačno, pa se tada ne prikazuje.
  const simulation = fieldDevicesSimulated(system)
  const sim = useQuery({ queryKey: ['sim'], queryFn: () => api<SimulatorView>('GET', '/sim'), enabled: simulation, ...LIVE })

  if (!arms.data || !queue.data || (simulation && !sim.data))
    return (
      <>
        <PageHeader title={t('Pregled pretakališta')} />
        <PageState queries={[arms, queue, sim]} />
      </>
    )

  const entries = queue.data.entries
  const waiting = entries.filter((e) => e.entry.status === 'Waiting')
  const called = entries.filter((e) => e.entry.status !== 'Waiting')
  const count = (status: string) => entries.filter((e) => e.entry.status === status).length
  const lights = new Map((sim.data?.lights ?? []).map((l) => [l.bayId, l]))

  const place = (bay: Bay) => {
    const here = called.filter((e) => e.entry.bayId === bay.id)
    const light = lights.get(bay.id)
    return (
      <div key={bay.id} className="place">
        <div>
          <h2>{bay.name}</h2>
          <span className="sub">
            {bay.station}, {KIND[bay.kind]}
          </span>
          {light && bay.kind === 'TruckLoading' && (
            <span className="lights">
              <span>
                <i className={`light ${light.entry}`} />
                {t('ulaz')}
              </span>
              <span>
                <i className={`light ${light.exit}`} />
                {t('izlaz')}
              </span>
            </span>
          )}
        </div>
        <div className="place-vehicles">
          {here.length > 0 ? (
            here.map((e) => (
              <div key={e.entry.id} className="place-vehicles">
                <Vehicle row={e} />
                <StatusPill status={e.entry.status} />
              </div>
            ))
          ) : (
            <span className="muted">{FREE_LABEL[bay.kind]}</span>
          )}
        </div>
        <div className="arms">
          {arms.data
            .filter((a) => a.arm.bayId === bay.id)
            .map(({ arm, live, authorization }) => {
              const percent = live ? Math.min(100, Math.round((live.loadedQuantity / Math.max(1, live.presetQuantity)) * 100)) : 0
              const ready = arm.active && arm.recipeActive && arm.controllerActive
              // Komora koja se upravo toči (po odobrenju na ruci) i komore koje po planu tek slede na ovoj ruci.
              const loading = authorization ? entries.find((e) => e.entry.shipmentId === authorization.shipmentId)?.plan.find((p) => p.segmentNumber === authorization.segmentNumber) : undefined
              const next = live ? [] : here.flatMap((e) => e.plan).filter((p) => p.armId === arm.id && p.status !== 'Done')
              return (
                <div key={arm.id} className={live ? 'arm live' : next.length > 0 ? 'arm planned' : 'arm'}>
                  <strong>{arm.name}</strong>
                  <span className="arm-product">{arm.productId ? nm(L.products, arm.productId) : arm.materialId ? nm(L.materials, arm.materialId) : t('sva roba')}</span>
                  {live ? (
                    <>
                      <div className="arm-qty">
                        <strong>{fmt(live.loadedQuantity)}</strong>
                        <span>/ {fmt(live.presetQuantity)} L</span>
                      </div>
                      <div className="bar" role="progressbar" aria-label={t('Utovar na ruci {arm}', { arm: arm.name })} aria-valuenow={percent} aria-valuemin={0} aria-valuemax={100}>
                        <i style={{ width: `${percent}%` }} />
                      </div>
                      <div className="arm-foot">
                        <span className="arm-note">{loading ? t('komora {compartment}', { compartment: loading.compartmentNo }) : ''}</span>
                        <ActionButton small danger onClick={() => run(() => api('POST', '/loading/abort', { armId: arm.id, reason: t('operater') }), t('Poslat prekid.'))}>
                          {t('Prekini')}
                        </ActionButton>
                      </div>
                    </>
                  ) : !ready ? (
                    <span className="arm-off">{t('isključena')}</span>
                  ) : (
                    <>
                      {next.map((p) => (
                        <span key={p.segmentNumber} className="arm-note">
                          {p.quantity ? t('komora {compartment}, {quantity} L', { compartment: p.compartmentNo, quantity: fmt(p.quantity) }) : t('komora {compartment}', { compartment: p.compartmentNo })}
                        </span>
                      ))}
                      <VisuallyHidden>{t('spremna')}</VisuallyHidden>
                    </>
                  )}
                </div>
              )
            })}
        </div>
      </div>
    )
  }

  return (
    <>
      <PageHeader
        title={t('Pregled pretakališta')}
        middle={
          <div className="row">
            <Pill tone="info">{t('Utovar u toku: {count}', { count: count('Loading') })}</Pill>
            <Pill tone="ok">{t('Pozvano: {count}', { count: count('Called') })}</Pill>
            <Pill tone={waiting.length > 0 ? 'warn' : ''}>{t('Čeka: {count}', { count: waiting.length })}</Pill>
          </div>
        }
      />
      <div className="overview">
        <div className="card places">
          <div className="places-in">
            <div className="place-head">
              <div>{t('Mesto')}</div>
              <div>{t('Vozilo i nalog')}</div>
              <div>{t('Ruke')}</div>
            </div>
            {L.bays.map(place)}
          </div>
        </div>
        <div className="side">
          <section className="card" aria-labelledby="paznja">
            <h2 id="paznja">{t('Traži pažnju')}</h2>
            <AttentionList limit={4} />
          </section>
          <section className="card" aria-labelledby="cekaju">
            <h2 id="cekaju">{t('Čekaju na poziv ({count})', { count: waiting.length })}</h2>
            {waiting.length > 0 ? (
              <ol className="queue-list">
                {waiting.map((e) => (
                  <li key={e.entry.id}>
                    <span className="queue-no">{e.entry.queueNumber}</span>
                    <div>
                      <Vehicle row={e} />
                      <span className="muted">{e.entry.waitingReason || t('Čeka poziv.')}</span>
                    </div>
                  </li>
                ))}
              </ol>
            ) : (
              <p className="muted">{t('Niko ne čeka. Vozilo se pojavljuje ovde kada nijedno ostrvo nije slobodno za robu sa njegovog naloga.')}</p>
            )}
          </section>
          {called.length > 0 && (
            <section className="card" aria-labelledby="pozvana">
              <h2 id="pozvana">{t('Pozvana i na ostrvima ({count})', { count: called.length })}</h2>
              <ol className="queue-list">
                {called.map((e) => (
                  <li key={e.entry.id}>
                    <span className="queue-no">{e.entry.queueNumber}</span>
                    <div>
                      <Vehicle row={e} />
                      <span className="row">
                        <StatusPill status={e.entry.status} />
                        {e.entry.bayId ? nm(L.bays, e.entry.bayId) : ''}
                      </span>
                    </div>
                  </li>
                ))}
              </ol>
            </section>
          )}
        </div>
      </div>
    </>
  )
}
