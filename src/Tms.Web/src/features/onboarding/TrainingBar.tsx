import { useEffect } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router'
import { api, ApiError } from '../../api/client'
import { ActionButton } from '../../components/ActionButton'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { switchTraining, trainingId, trainingLink } from './session'
import type { TrainingCurrent, TrainingRun } from './types'

/** Traka na vrhu svakog ekrana dok vežba traje: da se probni terminal nikada ne pomeša sa pravim. */
export function TrainingBar() {
  const id = trainingId()
  return id ? <Bar id={id} /> : null
}

function Bar({ id }: { id: number }) {
  const run = useRun()
  const q = useQuery({ queryKey: ['training', 'current', id], queryFn: () => api<TrainingCurrent>('GET', `/training/${id}/current`), refetchInterval: 2000, retry: false })
  const gone = q.error instanceof ApiError && (q.error.status === 409 || q.error.status === 404)
  useEffect(() => {
    if (gone) switchTraining(null, `/obuka?zapis=${id}`)
  }, [gone, id])
  useEffect(() => {
    const mark = (e: MouseEvent) => {
      const link = e.target instanceof Element ? e.target.closest('a') : null
      const href = link?.getAttribute('href')
      if (link && href) link.setAttribute('href', trainingLink(href, id))
    }
    document.addEventListener('click', mark, true)
    return () => document.removeEventListener('click', mark, true)
  }, [id])
  const finish = (abandon: boolean) =>
    run(async () => {
      if (abandon && !(await confirmAction(t('Prekinuti vežbu? Zapis ostaje kao prekinut.')))) throw new Cancelled()
      const r = await api<TrainingRun>('POST', `/training/${id}/finish`, { abandon })
      switchTraining(null, `/obuka?zapis=${r.id}`)
    })
  const x = q.data
  const step = x?.steps.find((s) => !s.done)
  return (
    <section className="card" role="status" aria-label={t('Vežba u toku')} style={{ margin: '12px 20px 0', borderColor: 'var(--warn)' }}>
      <div className="row spread">
        <div className="row"><Pill tone="warn">{t('VEŽBA')}</Pill><strong>{x?.title}</strong><span className="muted">{t('Probni terminal. Ništa odavde ne stiže do pravih podataka ni opreme.')}</span></div>
        <div className="row">
          {x && <ActionButton small primary={x.complete} onClick={() => finish(false)}>{t('Završi i oceni')}</ActionButton>}
          <ActionButton small danger onClick={() => finish(true)}>{t('Prekini vežbu')}</ActionButton>
        </div>
      </div>
      {x && (
        <>
          <p>{x.task} <Link to={`/nalozi/${x.shipmentId}`}>{t('Otvori nalog')}</Link></p>
          <ol className="findings">
            {x.steps.map((s) => (
              <li key={s.key} className="row">
                <Pill tone={s.done ? 'ok' : s === step ? 'info' : ''}>{s.done ? t('urađeno') : s === step ? t('sada') : t('posle')}</Pill>
                <span>{s.text}</span>
                {s === step && !s.hint && <ActionButton small onClick={() => run(() => api('POST', `/training/${id}/hint`, { step: s.key }))}>{t('Pomoć (−5 poena)')}</ActionButton>}
                {s === step && s.hint && <span className="muted">{s.hint} <Link to={s.route}>{t('Otvori ekran')}</Link></span>}
              </li>
            ))}
          </ol>
          {x.mistakes.map((m) => <p key={m} className="notice-line">{t('Greška: {text}', { text: m })}</p>)}
        </>
      )}
    </section>
  )
}
