import { useState } from 'react'
import { api } from '../../api/client'
import type { QueueProposal, QueueStep } from '../../api/types'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { t } from '../../i18n'
import { useRun } from '../../lib/useRun'

/** Predlog redosleda poziva: koliko se štedi i kome se šta menja; primenjuje se tek na klik. */
export function QueueAdvice() {
  const run = useRun()
  const [advice, setAdvice] = useState<QueueProposal | null>(null)
  const load = async () => setAdvice((await run(() => api<QueueProposal>('POST', '/queue/proposal'))) ?? null)
  const apply = async () => { if (await run(() => api('POST', `/queue/proposal/${advice?.proposal?.id}/accept`), t('Redosled je promenjen.'))) setAdvice(null) }
  return (
    <div className="card">
      <div className="row">
        <h2>{t('Predlog redosleda')}</h2>
        <ActionButton small onClick={load}>{t('Predloži bolji redosled')}</ActionButton>
      </div>
      {advice && !advice.proposal && <p className="muted">{t('Sadašnji redosled je dobar: promena ne bi skratila čekanje bar deset minuta.')}</p>}
      {advice?.proposal && (
        <>
          <p>{advice.proposal.reason}</p>
          <DataTable<QueueStep>
            rows={advice.steps}
            rowKey={(s) => s.entryId}
            columns={[
              { title: t('Novo mesto'), num: true, render: (s) => s.position },
              { title: t('Sada'), num: true, render: (s) => s.wasPosition },
              { title: t('Vozilo'), render: (s) => s.vehicle },
              { title: t('Poziv za, min'), num: true, render: (s) => s.afterMinutes },
              { title: t('Sada bi bilo za, min'), num: true, render: (s) => s.beforeMinutes },
            ]}
          />
          <div className="row pad">
            <ActionButton primary onClick={apply}>{t('Primeni redosled')}</ActionButton>
            <ActionButton onClick={() => setAdvice(null)}>{t('Zadrži sadašnji')}</ActionButton>
          </div>
        </>
      )}
    </div>
  )
}
