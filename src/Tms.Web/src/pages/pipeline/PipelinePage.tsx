import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Checkbox, Modal } from '@mantine/core'
import { api } from '../../api/client'
import type { BatchView, Pipeline, PipelineBatch } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { BulkStartDialog, BulkTable, Findings } from '../../components/Bulk'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { BATCH, nowIso, WAY } from '../../lib/bulk'
import { dt, fmt } from '../../lib/format'
import { nm, useLookups } from '../../lib/lookups'
import { ask, Cancelled } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'

/** Serije u cevovodu redom kojim stižu, sa predviđenim vremenom i onim što im stoji na putu. */
export function PipelinePage() {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const [selected, setSelected] = useState<string | null>(null)
  const [all, setAll] = useState(false)
  const pipes = useQuery({ queryKey: ['pipelines'], queryFn: () => api<Pipeline[]>('GET', '/pipelines') })
  const pipe = pipes.data?.find((p) => String(p.id) === selected) ?? pipes.data?.[0]
  const schedule = useQuery({ queryKey: ['pipelines', 'schedule', pipe?.id, all], queryFn: () => api<BatchView[]>('GET', `/pipelines/${pipe?.id}/schedule?all=${all}`), enabled: !!pipe, refetchInterval: 5000 })
  const [edit, setEdit] = useState<Partial<Pipeline> | null>(null)
  const [batch, setBatch] = useState<Partial<PipelineBatch> | null>(null)
  const [start, setStart] = useState<PipelineBatch | null>(null)
  const [complete, setComplete] = useState<PipelineBatch | null>(null)
  const operate = can('bulk.operate')
  const cancel = (b: PipelineBatch) =>
    run(async () => {
      const reason = await ask(t('Razlog otkazivanja'))
      if (reason === null) throw new Cancelled()
      return api('POST', `/batches/${b.id}/cancel`, { reason })
    }, t('Serija je otkazana.'))
  const planned = schedule.data?.filter((v) => v.batch.status === 'Planned') ?? []
  return (
    <>
      <PageHeader
        title={t('Cevovod')}
        middle={pipes.data && pipes.data.length > 1 && pipe ? <TabBar<string> tabs={pipes.data.map((p) => [String(p.id), p.name])} value={String(pipe.id)} onChange={setSelected} /> : undefined}
        actions={
          <>
            {can('master.edit') && <ActionButton onClick={() => setEdit({ rateM3h: 200, allowedPercent: 0.2, active: true })}>{t('Novi cevovod')}</ActionButton>}
            {can('master.edit') && pipe && <ActionButton onClick={() => setEdit(pipe)}>{t('Podešavanje')}</ActionButton>}
            {operate && pipe && <ActionButton primary onClick={() => setBatch({ pipelineId: pipe.id, direction: 'Receipt', plannedUtc: nowIso() })}>{t('Nova serija')}</ActionButton>}
          </>
        }
      />
      {!pipes.data ? (
        <PageState queries={[pipes]} />
      ) : !pipe ? (
        <div className="card empty">{t('Nema nijednog cevovoda.')}</div>
      ) : !schedule.data ? (
        <PageState queries={[schedule]} />
      ) : (
        <>
          <div className="row spread pad">
            <span className="muted">{t('{name}: uobičajeno {rate} m3/h, dozvoljena razlika prema prevozniku {percent} %.', { name: pipe.name, rate: fmt(pipe.rateM3h), percent: fmt(pipe.allowedPercent, 2) })}</span>
            <Checkbox label={t('Prikaži i završene')} checked={all} onChange={(e) => setAll(e.currentTarget.checked)} />
          </div>
          {schedule.data.length === 0 && <div className="card empty">{t('Nema najavljenih serija.')}</div>}
          {schedule.data.map((v) => {
            const b = v.batch
            const running = v.movements.some((m) => m.movement.status === 'InProgress')
            return (
              <div className="card" key={b.id}>
                <div className="row spread">
                  <h2>{nm(L.materials, b.materialId)} · {fmt(b.nominatedL15)} L <Pill tone={BATCH[b.status][1]}>{BATCH[b.status][0]}</Pill></h2>
                  {operate && (
                    <div className="row">
                      {b.status === 'Planned' && planned[0] !== v && <ActionButton small onClick={() => run(() => api('POST', `/batches/${b.id}/move?earlier=true`))}>{t('Pomeri ranije')}</ActionButton>}
                      {b.status === 'Planned' && planned.at(-1) !== v && <ActionButton small onClick={() => run(() => api('POST', `/batches/${b.id}/move?earlier=false`))}>{t('Pomeri kasnije')}</ActionButton>}
                      {(b.status === 'Planned' || b.status === 'InProgress') && <ActionButton small onClick={() => setBatch(b)}>{t('Izmeni')}</ActionButton>}
                      {b.status === 'Planned' && <ActionButton small danger onClick={() => cancel(b)}>{t('Otkaži')}</ActionButton>}
                      {(b.status === 'Planned' || b.status === 'InProgress') && !running && <ActionButton small primary={b.status === 'Planned'} onClick={() => setStart(b)}>{b.status === 'Planned' ? t('Počni') : t('Nastavi u drugi rezervoar')}</ActionButton>}
                      {b.status === 'InProgress' && !running && <ActionButton small primary onClick={() => setComplete(b)}>{t('Zaključi seriju')}</ActionButton>}
                    </div>
                  )}
                </div>
                <dl className="facts">
                  <div><dt>{t('Broj')}</dt><dd>{b.number}<span className="sub">{b.carrierNumber}</span></dd></div>
                  <div><dt>{t('Smer')}</dt><dd>{WAY[b.direction]}</dd></div>
                  <div><dt>{t('Vlasnik')}</dt><dd>{nm(L.companies, b.ownerId)}</dd></div>
                  <div><dt>{t('Rezervoar')}</dt><dd>{nm(L.tanks, b.tankId)}</dd></div>
                  <div><dt>{b.status === 'Planned' ? t('Predviđeno') : t('Vreme')}</dt><dd>{dt(v.startUtc)}<span className="sub">{t('do {time}', { time: dt(v.endUtc) })}</span></dd></div>
                  {b.status !== 'Planned' && <div><dt>{t('Proknjiženo L15')}</dt><dd>{fmt(v.bookedL15)}{v.interfaceL15 > 0 && <span className="sub">{t('od toga mešavina {n}', { n: fmt(v.interfaceL15) })}</span>}</dd></div>}
                  {b.carrierL15 != null && <div><dt>{t('Listić prevoznika L15')}</dt><dd>{fmt(b.carrierL15)} <Pill tone={v.difference.exceedsAllowed ? 'bad' : 'ok'}>{fmt(v.difference.percent, 2)} %</Pill></dd></div>}
                </dl>
                <Findings findings={v.findings} />
                {v.movements.length > 0 && <BulkTable movements={v.movements} />}
              </div>
            )
          })}
        </>
      )}
      {start && <BulkStartDialog title={`${WAY[start.direction]}: ${start.number}`} path={`/batches/${start.id}/start`} materialId={start.materialId} tankId={start.tankId} allowInterface onClose={() => setStart(null)} />}
      {edit && (
        <Modal opened onClose={() => setEdit(null)} size={680} title={edit.id ? edit.name : t('Novi cevovod')}>
          <FieldForm
            initial={edit}
            fields={[
              { k: 'name', label: t('Naziv *') },
              { k: 'operatorId', label: t('Prevoznik'), type: 'select', options: () => L.companies.map((c) => [c.id, c.name ?? '']) },
              { k: 'rateM3h', label: t('Uobičajen protok m3/h *'), type: 'number' },
              { k: 'allowedPercent', label: t('Dozvoljena razlika prema prevozniku, %'), type: 'number' },
              { k: 'note', label: t('Napomena'), wide: true },
              { k: 'active', label: t('Uključen'), type: 'check' },
            ]}
            onSubmit={async (values) => { if (await run(() => api(edit.id ? 'PUT' : 'POST', '/pipelines' + (edit.id ? `/${edit.id}` : ''), values), t('Sačuvano.'))) setEdit(null) }}
          />
        </Modal>
      )}
      {batch && (
        <Modal opened onClose={() => setBatch(null)} size={760} title={batch.id ? batch.number : t('Nova serija')}>
          <FieldForm
            initial={batch}
            fields={[
              { k: 'direction', label: t('Smer'), type: 'select', raw: true, required: true, options: () => Object.entries(WAY) },
              { k: 'materialId', label: t('Roba *'), type: 'select', required: true, options: () => L.materials.map((m) => [m.id, m.name ?? '']) },
              { k: 'ownerId', label: t('Vlasnik *'), type: 'select', required: true, options: () => L.companies.map((c) => [c.id, c.name ?? '']) },
              { k: 'nominatedL15', label: t('Količina L15 *'), type: 'number' },
              { k: 'tankId', label: t('Rezervoar'), type: 'select', options: () => L.tanks.map((x) => [x.id, `${x.name} · ${nm(L.materials, x.materialId)}`]) },
              { k: 'plannedUtc', label: t('Planirani početak *'), type: 'date' },
              { k: 'carrierNumber', label: t('Oznaka kod prevoznika') },
              { k: 'note', label: t('Napomena'), wide: true },
            ]}
            onSubmit={async (values) => { if (await run(() => api(batch.id ? 'PUT' : 'POST', '/batches' + (batch.id ? `/${batch.id}` : ''), values), t('Sačuvano.'))) setBatch(null) }}
          />
        </Modal>
      )}
      {complete && (
        <Modal opened onClose={() => setComplete(null)} size={640} title={t('Zaključi seriju {number}', { number: complete.number })}>
          <FieldForm
            initial={{ note: complete.note }}
            fields={[
              { k: 'carrierL15', label: t('Količina po listiću prevoznika L15'), hint: t('Prazno ako listić još nije stigao; tada nema poređenja.'), type: 'number', nullable: true },
              { k: 'carrierTicket', label: t('Broj listića prevoznika') },
              { k: 'note', label: t('Napomena'), wide: true },
            ]}
            submitLabel={t('Zaključi')}
            onSubmit={async (values) => { if (await run(() => api('POST', `/batches/${complete.id}/complete`, values), t('Serija je zaključena.'))) setComplete(null) }}
          />
        </Modal>
      )}
    </>
  )
}
