import { useQuery } from '@tanstack/react-query'
import { api } from '../../api/client'
import type { DisplayContent } from '../../api/types'
import { PageState } from '../../components/PageState'
import { PageHeader } from '../../layout/PageHeader'
import { statusLabel } from '../../lib/format'
import { LIVE } from '../../lib/live'

/** Monitor za vozače u čekaonici: poruka dispečera i vozila u redu, sa ostrvom, rukama i napretkom utovara. */
export function MonitorPage() {
  const board = useQuery({ queryKey: ['queue', 'monitor'], queryFn: () => api<DisplayContent>('GET', '/queue/monitor'), ...LIVE })
  return (
    <>
      <PageHeader title="Monitor za vozače" />
      {board.data ? (
        <div className="board">
          {board.data.message && <div className="msg">{board.data.message}</div>}
          {board.data.rows.length > 0 ? (
            <table>
              <thead>
                <tr>
                  {['Red. br.', 'Vozilo', 'Ostrvo', 'Status', 'Utakačke ruke', 'Napredak'].map((title) => (
                    <th key={title}>{title}</th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {board.data.rows.map((row) => (
                  // Boja reda prati status: pozvano vozilo zeleno, vozilo koje čeka žuto.
                  <tr key={row.queueNumber} className={row.status}>
                    <td>{row.queueNumber}</td>
                    <td>{row.registration}</td>
                    <td>{row.bay || '–'}</td>
                    <td>{statusLabel(row.status)}</td>
                    <td>{row.arms || '–'}</td>
                    <td>{row.progressPercent}%</td>
                  </tr>
                ))}
              </tbody>
            </table>
          ) : (
            <div className="empty">Red čekanja je prazan.</div>
          )}
        </div>
      ) : (
        <PageState queries={[board]} />
      )}
    </>
  )
}
