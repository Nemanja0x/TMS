// Dozvole i pregled cisterne na nalogu: šta nedostaje pre nego što vozilo uđe i pre nego što pretakanje počne.
import { useQuery } from '@tanstack/react-query'
import { api } from '../api/client'
import type { CheckAnswer, Readiness } from '../api/types'
import { useAuth } from '../auth/context'
import { t } from '../i18n'
import { ANSWER } from '../lib/bulk'
import { CREDENTIAL, day } from '../lib/compliance'
import { dt } from '../lib/format'
import { ask, Cancelled } from '../lib/prompts'
import { useRun } from '../lib/useRun'
import { ActionButton } from './ActionButton'
import { DataTable } from './DataTable'
import { Pill } from './Pill'

export function ReadinessPanel({ id, open }: { id: number; open: boolean }) {
  const run = useRun()
  const { can } = useAuth()
  const { data } = useQuery({ queryKey: ['shipment', id, 'readiness'], queryFn: () => api<Readiness>('GET', `/shipments/${id}/readiness`) })
  if (!data) return null
  const problems = data.credentials.filter((c) => c.state !== 'Valid')
  const may = open && (can('loading.operate') || can('receipts.operate'))
  const answer = (no: number, value: CheckAnswer) =>
    run(async () => {
      const note = value === 'No' ? await ask(t('Šta nije u redu?')) : ''
      if (note === null) throw new Cancelled()
      return api('POST', `/shipments/${id}/truck-check/${no}`, { answer: value, note: note || null })
    })
  if (!problems.length && !data.check && !(data.checkRequired && open)) return null
  return (
    <div className="readiness">
      {problems.length > 0 && (
        <ul className="findings">
          {problems.map((c) => <li key={`${c.typeId}-${c.subjectId}`}><Pill tone={c.blocking ? CREDENTIAL[c.state][1] : 'warn'}>{CREDENTIAL[c.state][0]}</Pill> {c.name}: {c.type}{c.validUntil && `, ${day(c.validUntil)}`}{!c.blocking && ` (${t('ne sprečava ulazak')})`}</li>)}
        </ul>
      )}
      {data.checkRequired && !data.check && open && <div className="row"><Pill tone="warn">{t('Pregled cisterne nije urađen')}</Pill>{may && <ActionButton small primary onClick={() => run(() => api('POST', `/shipments/${id}/truck-check`, { templateId: null }))}>{t('Počni pregled cisterne')}</ActionButton>}</div>}
      {data.check && (
        <DataTable
          rows={data.check.items}
          rowKey={(i) => i.no}
          columns={[
            { title: data.check.name, render: (i) => i.text },
            { title: t('Odgovor'), render: (i) => <><Pill tone={ANSWER[i.answer][1]}>{ANSWER[i.answer][0]}</Pill><span className="sub">{[i.by, i.atUtc && dt(i.atUtc), i.note].filter(Boolean).join(' · ')}</span></> },
            { title: '', render: (i) => may && <div className="row"><ActionButton small onClick={() => answer(i.no, 'Yes')}>{t('Da')}</ActionButton><ActionButton small onClick={() => answer(i.no, 'No')}>{t('Ne')}</ActionButton><ActionButton small onClick={() => answer(i.no, 'NotApplicable')}>{t('Ne odnosi se')}</ActionButton></div> },
          ]}
        />
      )}
    </div>
  )
}
