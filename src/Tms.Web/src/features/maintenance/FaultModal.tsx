import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal, Textarea } from '@mantine/core'
import { api } from '../../api/client'
import { ActionButton } from '../../components/ActionButton'
import { FieldForm, type Option } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { t } from '../../i18n'
import { useRunClosing } from './useRunClosing'
import { ASSET } from './labels'
import type { FaultChoice, FaultReading, WorkOrderResult } from './types'

const keyOf = (c: FaultChoice) => `${c.kind}:${c.assetId ?? ''}:${c.targetId ?? ''}`
const label = (c: FaultChoice): Option => [keyOf(c), `${c.name} · ${ASSET[c.kind]}${c.within ? ` · ${c.within}` : ''}`]

/** Prijava kvara. Rečenica popunjava polja, a nalog otvara čovek. */
export function FaultModal({ onClose, onOpened }: { onClose: () => void; onOpened: (r: WorkOrderResult) => void }) {
  const run = useRunClosing()
  const choices = useQuery({ queryKey: ['maintenance', 'choices'], queryFn: () => api<FaultChoice[]>('GET', '/maintenance/choices') })
  const [text, setText] = useState('')
  const [reading, setReading] = useState<FaultReading | null>(null)
  const [jobId, setJob] = useState<string | null>(null)
  const model = useQuery({ queryKey: ['maintenance', 'fault-text', jobId], enabled: jobId !== null, retry: false, queryFn: () => api<FaultReading | null>('GET', `/maintenance/fault-text/${jobId}`), refetchInterval: (q) => (q.state.data || q.state.error ? false : 1000) })
  const read = async () => {
    const r = await run(() => api<FaultReading>('POST', '/maintenance/fault-text', { text }))
    if (r) { setReading(r); setJob(r.jobId) }
  }
  const answer = jobId ? model.data : null
  const different = answer && reading && !answer.byRules && reading.byRules && (answer.title !== reading.title || (answer.asset && (!reading.asset || keyOf(answer.asset) !== keyOf(reading.asset))))
  const list = reading?.candidates.length ? [...reading.candidates, ...(choices.data ?? []).filter((c) => !reading.candidates.some((x) => keyOf(x) === keyOf(c)))] : (choices.data ?? [])
  return (
    <Modal opened onClose={onClose} size={760} title={t('Prijava kvara')}>
      <Textarea label={t('Šta se desilo')} description={t('Jedna rečenica, npr. „ruka 3 na A2 curi na spojnici“.')} autosize minRows={2} value={text} onChange={(e) => setText(e.currentTarget.value)} />
      <div className="row pad"><ActionButton primary={!reading} onClick={read}>{t('Popuni prijavu')}</ActionButton></div>
      {reading && (
        <div className="notice-list">
          {reading.findings.map((f) => <div key={f} className="notice-line">{f}</div>)}
          <div className="muted">{reading.byRules ? (jobId && !model.data && !model.error ? t('Pročitano po pravilima. AI model još čita istu rečenicu.') : t('Pročitano po pravilima, bez AI modela.')) : t('Pročitao AI model. Proverite polja pre otvaranja naloga.')}{reading.noModel && ` ${reading.noModel}`}</div>
          {different && answer && <div className="notice-line">{t('AI model predlaže: {asset}, „{title}“.', { asset: answer.asset?.name ?? '–', title: answer.title })} <ActionButton small onClick={() => setReading(answer)}>{t('Primeni')}</ActionButton></div>}
        </div>
      )}
      {!choices.data ? <PageState queries={[choices]} /> : (
        <FieldForm
          key={reading ? `${reading.title} ${reading.byRules}` : ''}
          submitLabel={t('Otvori nalog')}
          initial={{ choice: reading?.asset ? keyOf(reading.asset) : '', title: reading?.title ?? '', description: reading?.description ?? '', assignedTo: '', dueOn: null, outOfService: false }}
          fields={[
            { k: 'choice', label: t('Oprema *'), type: 'select', raw: true, options: () => list.map(label) },
            { k: 'title', label: t('Naslov *') },
            { k: 'description', label: t('Opis'), wide: true },
            { k: 'assignedTo', label: t('Ko radi') },
            { k: 'dueOn', label: t('Rok'), type: 'day' },
            { k: 'outOfService', label: t('Oprema je van rada dok se nalog ne zatvori'), type: 'check' },
          ]}
          onSubmit={async ({ choice, ...values }) => {
            const c = choices.data.find((x) => keyOf(x) === choice)
            const r = await run(() => api<WorkOrderResult>('POST', '/maintenance/orders', { ...values, assetId: c?.assetId ?? null, targetKind: c?.kind ?? null, targetId: c?.targetId ?? null, kind: 'Fault' }), t('Nalog je otvoren.'))
            if (r) onOpened(r)
          }}
        />
      )}
    </Modal>
  )
}
