import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { useSearchParams } from 'react-router'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { RowsEditor } from '../../components/RowsEditor'
import { t } from '../../i18n'
import { fmt, money } from '../../lib/format'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { MANAGE, useChoices } from './common'
import { Estimates } from './shared'
import type { BlendInput, BlendOrder, ConversionInput, Idea, OptimizeResult, OptimizeSource } from './types'

export function ProposalsTab() {
  const { can } = useAuth()
  const run = useRun()
  const [, setParams] = useSearchParams()
  const ideas = useQuery({ queryKey: ['blending', 'ideas'], queryFn: () => api<Idea[]>('GET', '/blending/ideas') })
  const draft = (input: BlendInput) => run(() => api<BlendOrder>('POST', '/blending/orders', { ...input, mixingMinutes: 60 }), (o) => t('Nacrt {number} je napravljen; čeka proveru i odobrenje.', { number: o.number })).then((r) => r && setParams({}))
  const convert = (input: ConversionInput) => run(async () => { if (!(await confirmAction(t('Napraviti zahtev za promenu kvaliteta? Ništa se ne knjiži dok se zahtev ne odobri.')))) throw new Cancelled(); return api('POST', '/blending/conversions', input) }, t('Zahtev je napravljen.')).then((r) => r && setParams({ strana: 'kvalitet' }))
  return (
    <>
      <p className="muted">{t('Predlozi nastaju računom po pravilima, bez AI modela. Predlog ništa ne menja: od njega čovek pravi nacrt koji prolazi iste provere kao i ručni unos.')}</p>
      <div className="card">
        <h3>{t('Roba van granica')}</h3>
        {!ideas.data ? <PageState queries={[ideas]} /> : ideas.data.length === 0 ? <div className="empty">{t('Nijedan rezervoar nema robu čije je poslednje ispitivanje van granica.')}</div> : (
          <DataTable rows={ideas.data} rowKey={(i) => `${i.tankId} ${i.kind}`} columns={[
            { title: t('Rezervoar'), render: (i) => <>{i.tank}<span className="sub">{i.material}</span></> },
            { title: t('Šta nije u granicama'), render: (i) => <Pill tone="bad">{i.problem}</Pill> },
            { title: t('Predlog'), render: (i) => <>{i.text}<span className="sub">{i.reason}</span></> },
            { title: t('Ušteda'), num: true, render: (i) => i.saving === null ? '–' : `${money(i.saving)} ${i.currency}` },
            { title: '', render: (i) => can(MANAGE) && (i.draft ? <ActionButton small primary onClick={() => draft(i.draft!)}>{t('Napravi nacrt')}</ActionButton> : i.conversion ? <ActionButton small onClick={() => convert(i.conversion!)}>{t('Zatraži promenu')}</ActionButton> : null) },
          ]} />
        )}
      </div>
      {can(MANAGE) && <Optimizer onDraft={draft} />}
    </>
  )
}

function Optimizer({ onDraft }: { onDraft: (input: BlendInput) => void }) {
  const run = useRun()
  const pick = useChoices()
  const [sources, setSources] = useState<OptimizeSource[]>([])
  const [r, setResult] = useState<OptimizeResult | null>(null)
  const solve = async (v: Record<string, unknown>) => { const x = await run(() => api<OptimizeResult>('POST', '/blending/optimize', { ...v, sources: sources.filter((s) => s.tankId && s.ownerId) })); if (x) setResult(x) }
  return (
    <div className="card">
      <h3>{t('Najjeftinija mešavina u granicama')}</h3>
      <p className="muted">{t('Bez upisanih izvora računa se sa svom ispitanom robom koja po pravilima sme u mešavinu. Cena se uzima iz osobina robe, osim ako je ovde upišete.')}</p>
      <FieldForm submitLabel={t('Izračunaj')} onSubmit={solve} initial={{ tankId: null, quantityL15: 100000 }} fields={[{ k: 'tankId', label: t('Odredišni rezervoar *'), type: 'select', options: pick.tanks }, { k: 'quantityL15', label: t('Koliko treba dodati, L na 15 °C'), type: 'number' }]}>
        <RowsEditor<OptimizeSource> rows={sources} onChange={setSources} create={() => ({ tankId: null, ownerId: null, maxL15: null, pricePer1000: null })} addLabel={t('Dodaj izvor')} fields={[{ k: 'tankId', label: t('Iz rezervoara'), options: pick.tanks }, { k: 'ownerId', label: t('Čija roba'), options: pick.owners }, { k: 'maxL15', label: t('Najviše, L') }, { k: 'pricePer1000', label: t('Cena za 1000 L') }]} />
      </FieldForm>
      {r && (
        <>
          <p className="notice-line"><Pill tone={r.feasible ? 'ok' : 'bad'}>{r.feasible ? t('ima rešenja') : t('nema rešenja')}</Pill> {r.summary}</p>
          {r.items.length > 0 && <DataTable rows={r.items} rowKey={(i) => `${i.tankId} ${i.ownerId}`} columns={[{ title: t('Iz rezervoara'), render: (i) => <>{i.tank}<span className="sub">{i.material}</span></> }, { title: t('Čija roba'), render: (i) => i.owner }, { title: t('Količina, L na 15 °C'), num: true, render: (i) => fmt(i.quantityL15, 1) }, { title: t('Udeo'), num: true, render: (i) => `${fmt(i.sharePercent, 2)} %` }, { title: t('Vrednost'), num: true, render: (i) => `${money(i.cost)} ${r.currency}` }]} />}
          {r.binding.length > 0 && <><h3>{t('Granice koje određuju cenu')}</h3><ul>{r.binding.map((b) => <li key={b.text}>{b.text}{b.saving !== null && <> · {t('bez nje bi mešavina bila jeftinija za {n}', { n: `${money(b.saving)} ${r.currency}` })}</>}</li>)}</ul></>}
          {r.conflicts.length > 0 && <><h3>{t('Zašto ne može')}</h3><ul>{r.conflicts.map((c) => <li key={c}>{c}</li>)}</ul></>}
          <Estimates list={r.estimates} />
          {r.warnings.map((w) => <p key={w} className="muted">{w}</p>)}
          {r.draft && <div className="row"><ActionButton primary onClick={() => onDraft(r.draft!)}>{t('Napravi nacrt')}</ActionButton></div>}
        </>
      )}
    </div>
  )
}
