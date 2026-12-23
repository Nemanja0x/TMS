import { useQuery } from '@tanstack/react-query'
import { api } from '../../api/client'
import type { ArmState, Bay, QueueView, SimulatorView } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { StatusPill } from '../../components/Pill'
import { PageHeader } from '../../layout/PageHeader'
import { fmt } from '../../lib/format'
import { LIVE } from '../../lib/live'
import { fieldDevicesSimulated } from '../../lib/modes'
import { nm, useLookups } from '../../lib/lookups'
import { useRun } from '../../lib/useRun'

const FREE_LABEL: Record<Bay['kind'], string> = {
  TruckLoading: 'Slobodno',
  TruckUnloading: 'Istovarno mesto',
  RailLoading: 'Utovar vagon cisterni',
  RailUnloading: 'Istovar vagon cisterni',
}

/** Pregled pretakališta: ostrva sa vozilima i rukama, točenja u toku i vozila koja čekaju poziv. */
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

  const header = <PageHeader title="Pregled pretakališta" />
  if (!arms.data || !queue.data || (simulation && !sim.data))
    return (
      <>
        {header}
        <PageState queries={[arms, queue, sim]} />
      </>
    )

  const entries = queue.data.entries
  const waiting = entries.filter((e) => e.entry.status === 'Waiting')
  const lights = new Map((sim.data?.lights ?? []).map((l) => [l.bayId, l]))

  const bayCard = (bay: Bay) => {
    const here = entries.filter((e) => e.entry.bayId === bay.id && e.entry.status !== 'Waiting')
    const light = lights.get(bay.id)
    return (
      <div key={bay.id} className="card bay">
        <h2>
          <span>
            {bay.name} <span className="muted">{bay.station}</span>
          </span>
          {light && bay.kind === 'TruckLoading' && (
            <span className="lights">
              <span>
                <i className={`light ${light.entry}`} />
                ulaz
              </span>
              <span>
                <i className={`light ${light.exit}`} />
                izlaz
              </span>
            </span>
          )}
        </h2>
        {here.length > 0 ? (
          here.map((e) => (
            <div key={e.entry.id} className="row">
              <strong>{e.registration}</strong>
              <StatusPill status={e.entry.status} />
              <span className="muted">{e.shipmentNumber}</span>
            </div>
          ))
        ) : (
          <div className="muted">{FREE_LABEL[bay.kind]}</div>
        )}
        {arms.data
          .filter((a) => a.arm.bayId === bay.id)
          .map(({ arm, live }) => {
            const percent = live ? Math.min(100, Math.round((live.loadedQuantity / Math.max(1, live.presetQuantity)) * 100)) : 0
            return (
              <div key={arm.id} className="arm">
                <span>
                  <strong>{arm.name}</strong> <span className="muted">{arm.productId ? nm(L.products, arm.productId) : arm.materialId ? nm(L.materials, arm.materialId) : 'sva roba'}</span>
                </span>
                <span className="muted">{live ? `${fmt(live.loadedQuantity)} / ${fmt(live.presetQuantity)} L` : arm.active && arm.recipeActive && arm.controllerActive ? 'spremna' : 'isključena'}</span>
                {live && (
                  <div className="bar" role="progressbar" aria-label={`Utovar na ruci ${arm.name}`} aria-valuenow={percent} aria-valuemin={0} aria-valuemax={100}>
                    <i style={{ width: `${percent}%` }} />
                  </div>
                )}
                {live && (
                  <div className="row">
                    <ActionButton small danger onClick={() => run(() => api('POST', '/loading/abort', { armId: arm.id, reason: 'operater' }), 'Poslat prekid.')}>
                      Prekini
                    </ActionButton>
                  </div>
                )}
              </div>
            )
          })}
      </div>
    )
  }

  return (
    <>
      {header}
      <div className="grid g4">{L.bays.map(bayCard)}</div>
      <div className="card">
        <h2>Čekaju na poziv ({waiting.length})</h2>
        <DataTable
          rows={waiting}
          rowKey={(e) => e.entry.id}
          columns={[
            { title: 'Red. br.', render: (e) => e.entry.queueNumber },
            { title: 'Vozilo', render: (e) => e.registration },
            { title: 'Nalog', render: (e) => e.shipmentNumber },
            { title: 'Razlog čekanja', render: (e) => e.entry.waitingReason || '–' },
          ]}
        />
      </div>
    </>
  )
}
