import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal } from '@mantine/core'
import { api } from '../../api/client'
import type { CheckAnswer, ChecklistTemplate, VesselCallView, VesselCargo, VesselStep } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { BulkStartDialog, BulkTable, Findings } from '../../components/Bulk'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { ANSWER, CALL, CARGO_WAY, nowIso, PARTY } from '../../lib/bulk'
import { dt, fmt, money } from '../../lib/format'
import { nm, useLookups } from '../../lib/lookups'
import { ask, Cancelled } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'

const STEP: Record<VesselStep, string> = {
  Accept: t('Prihvati najavu'),
  Ready: t('Brod je spreman'),
  Berth: t('Brod je vezan'),
  HosesOn: t('Creva su priključena'),
  HosesOff: t('Creva su skinuta'),
  Depart: t('Brod je isplovio'),
  Cancel: t('Otkaži pristajanje'),
}
const percent = (value: number | null | undefined) => (value == null ? '–' : `${fmt(value, 2)} %`)

/** Jedno pristajanje: koraci, kontrolna lista, pretovar, količine i vreme stajanja. */
export function CallDetail({ id, onEdit, onClose }: { id: number; onEdit: (view: VesselCallView) => void; onClose: () => void }) {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const query = useQuery({ queryKey: ['marine', 'call', id], queryFn: () => api<VesselCallView>('GET', `/marine/calls/${id}`), refetchInterval: 5000 })
  const templates = useQuery({ queryKey: ['checklists'], queryFn: () => api<ChecklistTemplate[]>('GET', '/checklists') })
  const [step, setStep] = useState<{ step: VesselStep; atUtc: string } | null>(null)
  const [start, setStart] = useState<VesselCargo | null>(null)
  const [figures, setFigures] = useState<VesselCargo | null>(null)
  const [stoppage, setStoppage] = useState<string | null>(null)
  const view = query.data
  if (!view || !templates.data) return <div className="card"><PageState queries={[query, templates]} /></div>
  const c = view.call
  const base = `/marine/calls/${id}`
  const may = can('bulk.operate')
  const open = c.status !== 'Departed' && c.status !== 'Cancelled'
  const steps: VesselStep[] = !open
    ? []
    : ([c.status === 'Announced' && 'Accept', c.status === 'Accepted' && !c.readyUtc && 'Ready', c.status === 'Accepted' && 'Berth', c.status === 'Berthed' && !c.hosesOnUtc && 'HosesOn', c.status === 'Berthed' && c.hosesOnUtc && !c.hosesOffUtc && 'HosesOff', c.status === 'Completed' && 'Depart'] as (VesselStep | false)[]).filter((x): x is VesselStep => !!x)
  const running = view.movements.some((m) => m.movement.status === 'InProgress')
  const answer = (no: number, value: CheckAnswer) =>
    run(async () => {
      const note = value === 'No' ? await ask(t('Šta nije u redu?')) : ''
      if (note === null) throw new Cancelled()
      return api('POST', `${base}/checks/${no}`, { answer: value, note: note || null })
    })
  const cancel = () =>
    run(async () => {
      const reason = await ask(t('Razlog otkazivanja'))
      if (reason === null) throw new Cancelled()
      return api('POST', `${base}/step`, { step: 'Cancel', overrideReason: reason })
    }, t('Pristajanje je otkazano.'))
  const time = view.laytime
  const vesselTypes = templates.data.filter((x) => x.active && x.purpose === 'Vessel')
  return (
    <>
      <div className="card">
        <div className="row spread">
          <h2>{view.vessel} · {c.number} <Pill tone={CALL[c.status][1]}>{CALL[c.status][0]}</Pill></h2>
          <div className="row">
            {may && steps.map((s) => <ActionButton key={s} primary onClick={() => setStep({ step: s, atUtc: nowIso() })}>{STEP[s]}</ActionButton>)}
            {may && open && <ActionButton onClick={() => onEdit(view)}>{t('Izmeni')}</ActionButton>}
            {may && open && !view.movements.length && <ActionButton danger onClick={cancel}>{t('Otkaži')}</ActionButton>}
            <ActionButton onClick={onClose}>{t('Nazad na spisak')}</ActionButton>
          </div>
        </div>
        <dl className="facts">
          <div><dt>{t('Vez')}</dt><dd>{view.berth ?? '–'}</dd></div>
          <div><dt>{t('Očekivani dolazak')}</dt><dd>{dt(c.etaUtc)}</dd></div>
          <div><dt>{t('Spreman')}</dt><dd>{dt(c.readyUtc)}</dd></div>
          <div><dt>{t('Vezan')}</dt><dd>{dt(c.berthedUtc)}</dd></div>
          <div><dt>{t('Creva')}</dt><dd>{dt(c.hosesOnUtc)} – {dt(c.hosesOffUtc)}</dd></div>
          <div><dt>{t('Isplovio')}</dt><dd>{dt(c.departedUtc)}</dd></div>
          <div><dt>{t('Putovanje')}</dt><dd>{c.voyage ?? '–'}</dd></div>
          <div><dt>{t('Agent')}</dt><dd>{c.agent ?? '–'}</dd></div>
        </dl>
        <Findings findings={view.findings} />
      </div>

      <div className="card">
        <h2>{t('Teret')}</h2>
        <DataTable<VesselCargo>
          rows={c.cargo}
          rowKey={(x) => x.line}
          columns={[
            { title: t('Roba'), render: (x) => <>{nm(L.materials, x.materialId)}<span className="sub">{CARGO_WAY[x.direction]} · {nm(L.companies, x.ownerId)}</span></> },
            { title: t('Najavljeno L15'), num: true, render: (x) => fmt(x.nominatedL15) },
            { title: t('Obala L15'), num: true, render: (x) => fmt(view.cargo.find((s) => s.line === x.line)?.shoreL15) },
            { title: t('Brod L15'), num: true, render: (x) => fmt(view.cargo.find((s) => s.line === x.line)?.shipL15) },
            { title: t('Tovarni list L15'), num: true, render: (x) => <>{fmt(x.billL15)}<span className="sub">{x.billOfLading}</span></> },
            { title: t('Obala prema tovarnom listu'), num: true, render: (x) => { const d = view.cargo.find((s) => s.line === x.line)?.shoreToBill; return d?.exceedsAllowed ? <Pill tone="bad">{percent(d.percent)}</Pill> : percent(d?.percent) } },
            { title: t('Brod prema obali'), num: true, render: (x) => { const d = view.cargo.find((s) => s.line === x.line)?.shipToShore; return d?.exceedsAllowed ? <Pill tone="bad">{percent(d.percent)}</Pill> : percent(d?.percent) } },
            {
              title: '',
              render: (x) =>
                may && open && (
                  <div className="row">
                    {c.hosesOnUtc && !c.hosesOffUtc && !x.closed && !running && <ActionButton small primary onClick={() => setStart(x)}>{t('Počni pretovar')}</ActionButton>}
                    <ActionButton small onClick={() => setFigures(x)}>{t('Količine')}</ActionButton>
                    {x.closed ? <Pill tone="ok">{t('zaključeno')}</Pill> : c.berthedUtc && !running && <ActionButton small onClick={() => run(() => api('POST', `${base}/cargo/${x.line}/close`), t('Stavka je zaključena.'))}>{t('Zaključi')}</ActionButton>}
                  </div>
                ),
            },
          ]}
        />
        {view.experienceFactor != null && <p className="muted">{t('Na prethodnih {n} pristajanja ovaj brod je u proseku pokazivao {factor} puta našu količinu.', { n: view.experienceCalls, factor: fmt(view.experienceFactor, 4) })}</p>}
        {view.movements.length > 0 && <BulkTable movements={view.movements} />}
      </div>

      {time && (
        <div className="card">
          <h2>{t('Vreme stajanja')}</h2>
          <dl className="facts">
            <div><dt>{t('Teče od')}</dt><dd>{dt(time.startUtc)}</dd></div>
            <div><dt>{t('Ugovoreno')}</dt><dd>{fmt(time.allowedHours, 2)} h</dd></div>
            <div><dt>{t('Iskorišćeno')}</dt><dd>{fmt(time.usedHours, 2)} h</dd></div>
            <div><dt>{t('Isteklo')}</dt><dd>{time.expiredUtc ? dt(time.expiredUtc) : t('nije')}</dd></div>
            <div><dt>{t('Prekostojnica')}</dt><dd>{money(time.demurrage)} <span className="sub">{fmt(time.demurrageHours, 2)} h</span></dd></div>
            {time.final && <div><dt>{t('Nagrada za ušteđeno vreme')}</dt><dd>{money(time.despatch)} <span className="sub">{fmt(time.savedHours, 2)} h</span></dd></div>}
          </dl>
        </div>
      )}

      {c.berthedUtc && (
        <div className="card">
          <div className="row spread"><h2>{t('Zastoji')}</h2>{may && open && <ActionButton small onClick={() => setStoppage(nowIso())}>{t('Dodaj zastoj')}</ActionButton>}</div>
          <DataTable
            rows={c.stoppages.map((s, index) => ({ ...s, index }))}
            rowKey={(s) => s.index}
            columns={[
              { title: t('Od'), render: (s) => dt(s.fromUtc) },
              { title: t('Do'), render: (s) => (s.toUtc ? dt(s.toUtc) : <Pill tone="warn">{t('traje')}</Pill>) },
              { title: t('Zbog koga'), render: (s) => PARTY[s.party] },
              { title: t('Razlog'), render: (s) => s.reason },
              { title: t('Ulazi u vreme'), num: true, render: (s) => `${fmt(s.countsPercent)} %` },
              {
                title: '',
                render: (s) =>
                  may && open && (
                    <div className="row">
                      {!s.toUtc && <ActionButton small onClick={() => run(() => api('POST', `${base}/stoppages/${s.index}/end`, { atUtc: null }), t('Zastoj je završen.'))}>{t('Kraj zastoja')}</ActionButton>}
                      <ActionButton small danger onClick={() => run(() => api('DELETE', `${base}/stoppages/${s.index}`), t('Obrisano.'))}>{t('Obriši')}</ActionButton>
                    </div>
                  ),
              },
            ]}
          />
        </div>
      )}

      {c.checklist.length > 0 && (
        <div className="card">
          <h2>{t('Kontrolna lista')}</h2>
          <DataTable
            rows={c.checklist}
            rowKey={(i) => i.no}
            columns={[
              { title: t('Pitanje'), render: (i) => <>{i.text}{i.repeatHours > 0 && <span className="sub">{t('ponavlja se na {n} h', { n: i.repeatHours })}</span>}</> },
              { title: t('Odgovor'), render: (i) => <><Pill tone={ANSWER[i.answer][1]}>{ANSWER[i.answer][0]}</Pill> {view.overdueChecks.includes(i.no) && <Pill tone="bad">{t('treba ponoviti')}</Pill>}<span className="sub">{[i.by, i.atUtc && dt(i.atUtc), i.note].filter(Boolean).join(' · ')}</span></> },
              { title: '', render: (i) => may && c.status === 'Berthed' && <div className="row"><ActionButton small onClick={() => answer(i.no, 'Yes')}>{t('Da')}</ActionButton><ActionButton small onClick={() => answer(i.no, 'No')}>{t('Ne')}</ActionButton><ActionButton small onClick={() => answer(i.no, 'NotApplicable')}>{t('Ne odnosi se')}</ActionButton></div> },
            ]}
          />
        </div>
      )}

      {step && (
        <Modal opened onClose={() => setStep(null)} size={640} title={STEP[step.step]}>
          <FieldForm
            initial={step}
            fields={[
              { k: 'atUtc', label: t('Kada'), type: 'date' },
              ...(step.step === 'Berth' && vesselTypes.length > 1 ? [{ k: 'templateId', label: t('Kontrolna lista'), type: 'select' as const, required: true, options: () => vesselTypes.map((x): [number, string] => [x.id, x.name]) }] : []),
              ...(can('override') && (step.step === 'Accept' || step.step === 'Berth') ? [{ k: 'overrideReason', label: t('Razlog za premošćenje blokade'), hint: t('Samo ako blokada postoji i vođa smene je prihvata.'), wide: true }] : []),
            ]}
            submitLabel={t('Potvrdi')}
            onSubmit={async (values) => { if (await run(() => api('POST', `${base}/step`, values), t('Zabeleženo.'))) setStep(null) }}
          />
        </Modal>
      )}
      {stoppage && (
        <Modal opened onClose={() => setStoppage(null)} size={640} title={t('Zastoj')}>
          <FieldForm
            initial={{ fromUtc: stoppage, party: 'Terminal', countsPercent: 100 }}
            fields={[
              { k: 'fromUtc', label: t('Od'), type: 'date' },
              { k: 'toUtc', label: t('Do'), hint: t('Prazno ako još traje.'), type: 'date' },
              { k: 'party', label: t('Zbog koga'), type: 'select', raw: true, required: true, options: () => Object.entries(PARTY) },
              { k: 'countsPercent', label: t('Koliko ulazi u vreme stajanja, %'), hint: t('Po ugovoru: 100 sve, 50 pola, 0 ništa.'), type: 'number' },
              { k: 'reason', label: t('Razlog *'), wide: true },
            ]}
            onSubmit={async (values) => { if (await run(() => api('POST', `${base}/stoppages`, values), t('Sačuvano.'))) setStoppage(null) }}
          />
        </Modal>
      )}
      {figures && (
        <Modal opened onClose={() => setFigures(null)} size={640} title={t('Količine po merama broda i tovarnom listu')}>
          <FieldForm
            initial={figures}
            fields={[
              { k: 'shipBeforeL15', label: t('Na brodu pre pretovara L15'), type: 'number', nullable: true },
              { k: 'shipAfterL15', label: t('Na brodu posle pretovara L15'), type: 'number', nullable: true },
              { k: 'billOfLading', label: t('Broj tovarnog lista') },
              { k: 'billL15', label: t('Tovarni list L15'), type: 'number', nullable: true },
              { k: 'billKg', label: t('Tovarni list kg'), type: 'number', nullable: true },
            ]}
            onSubmit={async (values) => { if (await run(() => api('PUT', `${base}/cargo/${figures.line}/figures`, values), t('Sačuvano.'))) setFigures(null) }}
          />
        </Modal>
      )}
      {start && <BulkStartDialog title={`${CARGO_WAY[start.direction]}: ${nm(L.materials, start.materialId)}`} path={`${base}/cargo/${start.line}/start`} materialId={start.materialId} onClose={() => setStart(null)} />}
    </>
  )
}
