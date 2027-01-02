import { useState } from 'react'
import { Checkbox, Modal, TextInput } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { dt, fmt } from '../../lib/format'
import { ask, Cancelled } from '../../lib/prompts'
import { APPROVE, PERMIT, REQUEST } from './labels'
import type { PermitView, WorkPermit } from './types'
import { useRunClosing } from './useRunClosing'

const limits = (min: number | null, max: number | null) => (min !== null && max !== null ? `${fmt(min, 3)}–${fmt(max, 3)}` : min !== null ? `≥ ${fmt(min, 3)}` : max !== null ? `≤ ${fmt(max, 3)}` : '–')

/** Jedna dozvola: stanje i sledeći korak na vrhu, zatim mere, isključenja, gas i tok. */
export function PermitModal({ view: v, onEdit, onClose }: { view: PermitView; onEdit: () => void; onClose: () => void }) {
  const run = useRunClosing()
  const { can } = useAuth()
  const [extending, setExtending] = useState(false)
  const p = v.permit
  const live = p.status === 'Active' || p.status === 'Suspended'
  const may = can(REQUEST)
  const approver = can(APPROVE)
  const prepare = may && (p.status === 'Approved' || p.status === 'Suspended')
  const post = (path: string, body: object = {}) => api<PermitView>('POST', `/work-permits/${p.id}/${path}`, { version: p.version, ...body })
  const act = (path: string, ok: string, label?: string) => run(async () => {
    const note = label ? await ask(label) : undefined
    if (note === null) throw new Cancelled()
    return post(path, { note })
  }, ok)
  return (
    <Modal opened onClose={onClose} size={940} title={`${p.number} · ${v.typeName}`}>
      <div className="row">
        <Pill tone={PERMIT[p.status][1]}>{PERMIT[p.status][0]}</Pill>
        {v.expired && <Pill tone="bad">{t('istekla')}</Pill>}
        <b>{p.work}</b>
        <span className="muted">{p.location} · {dt(p.validFromUtc)} – {dt(p.validToUtc)}</span>
        <a href={`/api/work-permits/${p.id}/pdf`} target="_blank" rel="noopener">{t('Štampaj (PDF)')}</a>
      </div>
      <div className="row">
        {v.places.length > 0 && <Pill tone={v.areaClosed ? 'bad' : ''}>{v.areaClosed ? t('zatvoreno: {places}', { places: v.places.join(', ') }) : t('zatvoriće se: {places}', { places: v.places.join(', ') })}</Pill>}
        <span className="muted">{[p.contractor, p.responsible, v.orderNumber].filter(Boolean).join(' · ')}</span>
      </div>
      {v.conflicts.length > 0 && <div className="card"><b>{t('Na istom mestu u isto vreme')}</b>{v.conflicts.map((c) => <div key={c} className="notice-line">{c}</div>)}{p.conflictNote && <div>{t('Kako je usklađeno: {note}', { note: p.conflictNote })}</div>}</div>}
      {v.running.map((r) => <div key={r} className="notice-line">{r}</div>)}
      {v.gasProblem && p.status !== 'Requested' && <div className="notice-line">{v.gasProblem}</div>}

      <div className="row pad">
        {p.status === 'Requested' && approver && v.mayApprove && <ActionButton primary onClick={() => act('approve', t('Dozvola je odobrena.'), v.conflicts.length > 0 ? t('Kako su radovi usklađeni?') : undefined)}>{t('Odobri')}</ActionButton>}
        {p.status === 'Requested' && approver && <ActionButton danger onClick={() => act('reject', t('Dozvola je odbijena.'), t('Razlog'))}>{t('Odbij')}</ActionButton>}
        {p.status === 'Requested' && approver && !v.mayApprove && <span className="muted">{t('Odobrava drugo lice, a ne onaj ko je dozvolu tražio ili menjao.')}</span>}
        {p.status === 'Requested' && may && <ActionButton onClick={onEdit}>{t('Izmeni')}</ActionButton>}
        {p.status === 'Approved' && may && <ActionButton primary onClick={() => act('start', t('Rad je počeo.'))}>{t('Počni rad')}</ActionButton>}
        {p.status === 'Approved' && may && p.places.length > 0 && !v.areaClosed && <ActionButton onClick={() => act('close-area', t('Mesto je zatvoreno za nova točenja.'))}>{t('Zatvori mesto')}</ActionButton>}
        {p.status === 'Suspended' && may && <ActionButton primary onClick={() => act('resume', t('Rad je nastavljen.'))}>{t('Nastavi rad')}</ActionButton>}
        {p.status === 'Active' && (may || approver) && <ActionButton danger onClick={() => act('suspend', t('Rad je prekinut.'), t('Razlog'))}>{t('Prekini rad')}</ActionButton>}
        {live && may && <ActionButton onClick={() => act('close', t('Dozvola je zatvorena.'), t('U kakvom stanju je mesto ostalo?'))}>{t('Zatvori dozvolu')}</ActionButton>}
        {(live || p.status === 'Approved') && approver && <ActionButton onClick={() => setExtending(!extending)}>{t('Produži')}</ActionButton>}
        {(p.status === 'Requested' || p.status === 'Approved') && may && <ActionButton danger onClick={() => act('cancel', t('Dozvola je otkazana.'), t('Razlog'))}>{t('Otkaži')}</ActionButton>}
      </div>
      {extending && (
        <FieldForm
          submitLabel={t('Produži')}
          initial={{ untilUtc: p.validToUtc, note: '', conflictNote: '' }}
          fields={[{ k: 'untilUtc', label: t('Novi kraj važenja'), type: 'date' }, { k: 'note', label: t('Razlog') }, { k: 'conflictNote', label: t('Kako su radovi usklađeni, ako se preklapaju'), wide: true }]}
          onSubmit={async (values) => { if (await run(() => post('extend', values), t('Dozvola je produžena.'))) setExtending(false) }}
        />
      )}

      <h3>{t('Mere pre početka')}</h3>
      {p.measures.map((m, i) => <div key={m.text} className="row"><Checkbox label={m.text} checked={m.doneUtc !== null} disabled={!prepare} onChange={(e) => { const done = e.currentTarget.checked; void run(() => post('measure', { index: i, done })) }} />{m.doneUtc && <span className="muted">{m.doneBy}, {dt(m.doneUtc)}</span>}</div>)}
      {p.isolations.length > 0 && <Isolations permit={p} prepare={prepare} post={post} />}
      {v.gasLimits.length > 0 && <Gas view={v} may={may && (live || p.status === 'Approved')} post={post} />}

      <h3>{t('Tok dozvole')}</h3>
      {p.events.map((e, i) => <div key={i}>{dt(e.atUtc)} · {PERMIT[e.status][0]} · {e.by ?? '–'}{e.note && ` · ${e.note}`}</div>)}
    </Modal>
  )
}

type Post = (path: string, body?: object) => Promise<PermitView>

function Isolations({ permit: p, prepare, post }: { permit: WorkPermit; prepare: boolean; post: Post }) {
  const run = useRunClosing()
  const isolate = async (index: number) => {
    const lockNumber = await ask(t('Broj katanca ili oznaka'))
    if (lockNumber === null) throw new Cancelled()
    return post('isolate', { index, lockNumber })
  }
  return (
    <>
      <h3>{t('Isključenja energije')}</h3>
      <DataTable
        rows={p.isolations.map((point, index) => ({ ...point, index }))}
        rowKey={(i) => i.index}
        columns={[
          { title: t('Tačka'), render: (i) => <>{i.point}<span className="sub">{i.method}</span></> },
          { title: t('Katanac'), render: (i) => i.lockNumber ?? '–' },
          { title: t('Isključio'), render: (i) => i.isolatedUtc ? <>{i.isolatedBy}<span className="sub">{dt(i.isolatedUtc)}</span></> : <Pill tone="warn">{t('nije isključeno')}</Pill> },
          { title: t('Vratio'), render: (i) => i.restoredUtc ? <>{i.restoredBy}<span className="sub">{dt(i.restoredUtc)}</span></> : '–' },
          { title: '', render: (i) => prepare && (!i.isolatedUtc || i.restoredUtc ? <ActionButton small onClick={() => run(() => isolate(i.index))}>{t('Potvrdi isključenje')}</ActionButton> : <ActionButton small onClick={() => run(() => post('restore', { index: i.index }))}>{t('Potvrdi vraćanje')}</ActionButton>) },
        ]}
      />
    </>
  )
}

function Gas({ view: v, may, post }: { view: PermitView; may: boolean; post: Post }) {
  const run = useRunClosing()
  const [instrument, setInstrument] = useState(v.permit.gas.at(-1)?.instrument ?? '')
  const [values, setValues] = useState<Record<string, string>>({})
  const save = async () => {
    const filled = v.gasLimits.filter((l) => (values[l.gas] ?? '') !== '').map((l) => ({ gas: l.gas, value: Number(values[l.gas]) }))
    if (await run(() => post('gas', { instrument, values: filled }), t('Merenje je upisano.'))) setValues({})
  }
  return (
    <>
      <h3>{t('Merenje gasa')}</h3>
      {v.permit.gas.length > 0 && (
        <DataTable
          rows={v.permit.gas.map((g, index) => ({ ...g, index })).reverse().slice(0, 12)}
          rowKey={(g) => g.index}
          columns={[
            { title: t('Vreme'), render: (g) => <>{dt(g.atUtc)}<span className="sub">{g.by}</span></> },
            { title: t('Gas'), render: (g) => g.gas },
            { title: t('Izmereno'), num: true, render: (g) => <>{fmt(g.value, 3)} {g.unit} <Pill tone={g.ok ? 'ok' : 'bad'}>{g.ok ? t('u granicama') : t('van granica')}</Pill></> },
            { title: t('Granice'), render: (g) => limits(g.min, g.max) },
            { title: t('Instrument'), render: (g) => g.instrument },
          ]}
        />
      )}
      {may && (
        <div className="row pad">
          <TextInput label={t('Instrument')} value={instrument} onChange={(e) => setInstrument(e.currentTarget.value)} />
          {v.gasLimits.map((l) => <TextInput key={l.gas} type="number" step="any" label={`${l.gas}, ${l.unit}`} description={limits(l.min, l.max)} value={values[l.gas] ?? ''} onChange={(e) => { const value = e.currentTarget.value; setValues((x) => ({ ...x, [l.gas]: value })) }} />)}
          <ActionButton onClick={save}>{t('Upiši merenje')}</ActionButton>
        </div>
      )}
    </>
  )
}
