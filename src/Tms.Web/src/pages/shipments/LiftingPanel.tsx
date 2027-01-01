import { useQuery } from '@tanstack/react-query'
import { api } from '../../api/client'
import type { LiftingCheck } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { t } from '../../i18n'
import { ask, Cancelled } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'

/** Kvota i kredit kupca na nalogu koji još nije utovaren. Kada je sve u redu, ne prikazuje ništa. */
export function LiftingPanel({ id }: { id: number }) {
  const { can } = useAuth()
  const run = useRun()
  const check = useQuery({ queryKey: ['shipment', id, 'lifting'], queryFn: () => api<LiftingCheck>('GET', `/shipments/${id}/lifting`), enabled: can('shipments.edit') || can('credit.manage') })
  const c = check.data
  if (!c || c.findings.length === 0) return null
  const waive = () =>
    run(async () => {
      const reason = await ask(t('Razlog zbog kog se utovar ipak dozvoljava:'))
      if (!reason) throw new Cancelled()
      return api('POST', `/shipments/${id}/waive`, { reason })
    }, t('Izuzetak je upisan.'))
  return (
    <div className="notice-line" role={c.allowed ? 'status' : 'alert'}>
      {c.findings.map((f) => (
        <div key={f.code}>
          {f.message} <span style={{ fontWeight: 400 }}>{f.fix}</span>
        </div>
      ))}
      {c.waiver && <div>{t('Odobrio/la {name}: {reason}', { name: c.waiver.approvedBy ?? '–', reason: c.waiver.reason ?? '' })}</div>}
      {!c.allowed && can('credit.manage') && (
        <div style={{ marginTop: 8 }}>
          <ActionButton small onClick={waive}>{t('Dozvoli ovaj utovar')}</ActionButton>
        </div>
      )}
    </div>
  )
}
