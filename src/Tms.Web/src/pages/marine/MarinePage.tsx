import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Checkbox, Modal, Textarea } from '@mantine/core'
import { useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { Berth, ChecklistTemplate, Vessel, VesselCall, VesselCallRow } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { CALL } from '../../lib/bulk'
import { dt, fmt } from '../../lib/format'
import { nm, useLookups } from '../../lib/lookups'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { CallDetail } from './CallDetail'
import { CallForm } from './CallForm'

type Tab = 'brodovi-na-putu' | 'brodovi' | 'vezovi' | 'liste'
const KIND = { Seagoing: t('morski'), Barge: t('rečni') }

/** Pitanja se unose kao tekst, jedno po redu; broj na kraju posle uspravne crte je razmak ponavljanja u satima. */
const toText = (x: Partial<ChecklistTemplate>) => (x.questions ?? []).map((q) => (q.repeatHours ? `${q.text} | ${q.repeatHours}` : q.text)).join('\n')
const toQuestions = (text: string) =>
  text.split('\n').map((line) => line.trim()).filter(Boolean).map((line) => {
    const match = /^(.*?)\s*\|\s*(\d+)$/.exec(line)
    return match ? { text: match[1], repeatHours: Number(match[2]) } : { text: line, repeatHours: 0 }
  })

export function MarinePage() {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const [params, setParams] = useSearchParams()
  const tab = (params.get('deo') as Tab | null) ?? 'brodovi-na-putu'
  const selected = Number(params.get('pristajanje')) || null
  const [all, setAll] = useState(false)
  const calls = useQuery({ queryKey: ['marine', 'calls', all], queryFn: () => api<VesselCallRow[]>('GET', `/marine/calls?all=${all}`), refetchInterval: 10000 })
  const vessels = useQuery({ queryKey: ['marine', 'vessels'], queryFn: () => api<Vessel[]>('GET', '/marine/vessels') })
  const berths = useQuery({ queryKey: ['marine', 'berths'], queryFn: () => api<Berth[]>('GET', '/marine/berths') })
  const lists = useQuery({ queryKey: ['checklists'], queryFn: () => api<ChecklistTemplate[]>('GET', '/checklists') })
  const [call, setCall] = useState<Partial<VesselCall> | null>(null)
  const [vessel, setVessel] = useState<Partial<Vessel> | null>(null)
  const [berth, setBerth] = useState<Partial<Berth> | null>(null)
  const [list, setList] = useState<Partial<ChecklistTemplate> | null>(null)
  const [questions, setQuestions] = useState('')
  const operate = can('bulk.operate')
  const edit = can('master.edit')
  const remove = (path: string, name: string) =>
    run(async () => {
      if (!(await confirmAction(t('Obrisati {name}?', { name })))) throw new Cancelled()
      return api('DELETE', path)
    }, t('Obrisano.'))
  const openList = (x: Partial<ChecklistTemplate>) => { setQuestions(toText(x)); setList(x) }
  const newCall = () => setCall({ vesselId: vessels.data?.[0]?.id, plannedHours: 24, noticeHours: 6, allowedHours: 24, demurragePerDay: 0, despatchPerDay: 0, onceOnDemurrage: true })
  const actions =
    tab === 'brodovi-na-putu' ? operate && !selected && vessels.data && <ActionButton primary onClick={newCall}>{t('Najavi brod')}</ActionButton>
    : tab === 'brodovi' ? operate && <ActionButton primary onClick={() => setVessel({ kind: 'Seagoing' })}>{t('Novi brod')}</ActionButton>
    : tab === 'vezovi' ? edit && <ActionButton primary onClick={() => setBerth({ active: true, materialIds: [] })}>{t('Novi vez')}</ActionButton>
    : edit && <ActionButton primary onClick={() => openList({ purpose: 'Vessel', active: true, questions: [] })}>{t('Nova lista')}</ActionButton>
  return (
    <>
      <PageHeader
        title={t('Pristan')}
        middle={<TabBar<Tab> tabs={[['brodovi-na-putu', t('Pristajanja')], ['brodovi', t('Brodovi')], ['vezovi', t('Vezovi')], ['liste', t('Kontrolne liste')]]} value={tab} onChange={(value) => setParams({ deo: value })} />}
        actions={actions || undefined}
      />
      {!calls.data || !vessels.data || !berths.data || !lists.data ? (
        <PageState queries={[calls, vessels, berths, lists]} />
      ) : tab === 'brodovi-na-putu' ? (
        selected ? (
          <CallDetail id={selected} onEdit={(view) => setCall(view.call)} onClose={() => setParams({})} />
        ) : (
          <div className="card">
            <Checkbox label={t('Prikaži i završena')} checked={all} onChange={(e) => setAll(e.currentTarget.checked)} mb="sm" />
            <DataTable<VesselCallRow>
              rows={calls.data}
              rowKey={(r) => r.call.id}
              columns={[
                { title: t('Brod'), render: (r) => <><button type="button" className="link" onClick={() => setParams({ pristajanje: String(r.call.id) })}>{r.vessel}</button><span className="sub">{r.call.number}</span></> },
                { title: t('Vez'), render: (r) => r.berth ?? '–' },
                { title: t('Očekivani dolazak'), render: (r) => dt(r.call.etaUtc) },
                { title: t('Teret'), render: (r) => r.call.cargo.map((x) => `${nm(L.materials, x.materialId)} ${fmt(x.nominatedL15)} L`).join(', ') },
                { title: t('Stanje'), render: (r) => <><Pill tone={CALL[r.call.status][1]}>{CALL[r.call.status][0]}</Pill> {r.blocking > 0 && <Pill tone="bad">{t('blokada: {n}', { n: r.blocking })}</Pill>} {r.warnings > 0 && <Pill tone="warn">{t('upozorenja: {n}', { n: r.warnings })}</Pill>}</> },
                { title: t('Vreme stajanja'), num: true, render: (r) => (r.laytime ? <>{fmt(r.laytime.usedHours, 1)} / {fmt(r.laytime.allowedHours, 1)} h{r.laytime.demurrageHours > 0 && <span className="sub">{t('prekostojnica')}</span>}</> : '–') },
              ]}
            />
          </div>
        )
      ) : tab === 'brodovi' ? (
        <div className="card">
          <DataTable<Vessel>
            rows={vessels.data}
            rowKey={(v) => v.id}
            columns={[
              { title: t('Naziv'), render: (v) => <>{v.name} {v.blocked && <Pill tone="bad">{t('blokiran')}</Pill>}<span className="sub">{KIND[v.kind]}{v.flag && ` · ${v.flag}`}</span></> },
              { title: t('IMO ili registarski broj'), render: (v) => v.registrationNumber ?? '–' },
              { title: t('Dužina m'), num: true, render: (v) => fmt(v.lengthM, 1) },
              { title: t('Gaz m'), num: true, render: (v) => fmt(v.draftM, 1) },
              { title: t('Nosivost t'), num: true, render: (v) => fmt(v.deadweightT) },
              { title: t('Pregled važi do'), render: (v) => v.inspectionValidUntil ?? '–' },
              { title: '', render: (v) => operate && <div className="row"><ActionButton small onClick={() => setVessel(v)}>{t('Izmeni')}</ActionButton><ActionButton small danger onClick={() => remove(`/marine/vessels/${v.id}`, v.name)}>{t('Obriši')}</ActionButton></div> },
            ]}
          />
        </div>
      ) : tab === 'vezovi' ? (
        <div className="card">
          <DataTable<Berth>
            rows={berths.data}
            rowKey={(b) => b.id}
            columns={[
              { title: t('Naziv'), render: (b) => <>{b.name} {!b.active && <Pill>{t('isključen')}</Pill>}</> },
              { title: t('Najveća dužina m'), num: true, render: (b) => fmt(b.maxLengthM, 1) },
              { title: t('Najveći gaz m'), num: true, render: (b) => fmt(b.maxDraftM, 1) },
              { title: t('Najveća nosivost t'), num: true, render: (b) => fmt(b.maxDeadweightT) },
              { title: t('Roba'), render: (b) => (b.materialIds.length ? b.materialIds.map((m) => nm(L.materials, m)).join(', ') : t('sva')) },
              { title: '', render: (b) => edit && <div className="row"><ActionButton small onClick={() => setBerth(b)}>{t('Izmeni')}</ActionButton><ActionButton small danger onClick={() => remove(`/marine/berths/${b.id}`, b.name)}>{t('Obriši')}</ActionButton></div> },
            ]}
          />
        </div>
      ) : (
        <div className="card">
          <p className="muted">{t('Pitanja unosi terminal, po propisu ili vodiču koji za njega važi. Lista se prepisuje na pristajanje kada se brod veže.')}</p>
          <DataTable<ChecklistTemplate>
            rows={lists.data}
            rowKey={(x) => x.id}
            columns={[
              { title: t('Naziv'), render: (x) => <>{x.name} {!x.active && <Pill>{t('isključena')}</Pill>}</> },
              { title: t('Za šta'), render: (x) => (x.purpose === 'Vessel' ? t('brod') : t('cisterna')) },
              { title: t('Pitanja'), num: true, render: (x) => x.questions.length },
              { title: '', render: (x) => edit && <div className="row"><ActionButton small onClick={() => openList(x)}>{t('Izmeni')}</ActionButton><ActionButton small danger onClick={() => remove(`/checklists/${x.id}`, x.name)}>{t('Obriši')}</ActionButton></div> },
            ]}
          />
        </div>
      )}
      {call && vessels.data && berths.data && <CallForm call={call} vessels={vessels.data} berths={berths.data} onClose={() => setCall(null)} onSaved={(id) => { setCall(null); setParams({ pristajanje: String(id) }) }} />}
      {vessel && (
        <Modal opened onClose={() => setVessel(null)} size={760} title={vessel.id ? vessel.name : t('Novi brod')}>
          <FieldForm
            initial={vessel}
            fields={[
              { k: 'name', label: t('Naziv *') },
              { k: 'kind', label: t('Vrsta'), type: 'select', raw: true, required: true, options: () => Object.entries(KIND) },
              { k: 'registrationNumber', label: t('IMO ili registarski broj') },
              { k: 'flag', label: t('Zastava') },
              { k: 'lengthM', label: t('Dužina m *'), type: 'number' },
              { k: 'draftM', label: t('Gaz m *'), type: 'number' },
              { k: 'deadweightT', label: t('Nosivost t *'), type: 'number' },
              { k: 'inspectionValidUntil', label: t('Pregled važi do'), type: 'day' },
              { k: 'blocked', label: t('Blokiran'), type: 'check' },
              { k: 'blockReason', label: t('Razlog blokade'), wide: true },
            ]}
            onSubmit={async (values) => { if (await run(() => api(vessel.id ? 'PUT' : 'POST', '/marine/vessels' + (vessel.id ? `/${vessel.id}` : ''), values), t('Sačuvano.'))) setVessel(null) }}
          />
        </Modal>
      )}
      {berth && (
        <Modal opened onClose={() => setBerth(null)} size={760} title={berth.id ? berth.name : t('Novi vez')}>
          <FieldForm
            initial={berth}
            fields={[
              { k: 'name', label: t('Naziv *') },
              { k: 'maxLengthM', label: t('Najveća dužina m *'), type: 'number' },
              { k: 'maxDraftM', label: t('Najveći gaz m *'), type: 'number' },
              { k: 'maxDeadweightT', label: t('Najveća nosivost t *'), type: 'number' },
              { k: 'materialIds', label: t('Roba'), hint: t('Ništa izabrano: sva.'), type: 'multi', numbers: true, options: L.materials.map((m) => [String(m.id), m.name ?? '']) },
              { k: 'note', label: t('Napomena'), wide: true },
              { k: 'active', label: t('Uključen'), type: 'check' },
            ]}
            onSubmit={async (values) => { if (await run(() => api(berth.id ? 'PUT' : 'POST', '/marine/berths' + (berth.id ? `/${berth.id}` : ''), values), t('Sačuvano.'))) setBerth(null) }}
          />
        </Modal>
      )}
      {list && (
        <Modal opened onClose={() => setList(null)} size={860} title={list.id ? list.name : t('Nova lista')}>
          <FieldForm
            initial={list}
            fields={[
              { k: 'name', label: t('Naziv *') },
              { k: 'purpose', label: t('Za šta'), type: 'select', raw: true, required: true, options: () => [['Vessel', t('brod')], ['Truck', t('cisterna')]] },
              { k: 'active', label: t('Uključena'), type: 'check' },
            ]}
            onSubmit={async (values) => { if (await run(() => api(list.id ? 'PUT' : 'POST', '/checklists' + (list.id ? `/${list.id}` : ''), { ...values, questions: toQuestions(questions) }), t('Sačuvano.'))) setList(null) }}
          >
            <Textarea label={t('Pitanja, jedno po redu')} description={t('Ako se provera ponavlja, na kraju reda upišite uspravnu crtu i broj sati.')} autosize minRows={8} value={questions} onChange={(e) => setQuestions(e.currentTarget.value)} />
          </FieldForm>
        </Modal>
      )}
    </>
  )
}
