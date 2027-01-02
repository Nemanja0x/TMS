import { useQuery } from '@tanstack/react-query'
import { Link, useNavigate, useParams } from 'react-router'
import { api } from '../../api/client'
import { ActionButton } from '../../components/ActionButton'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import type { Tone } from '../../lib/format'
import { ask, Cancelled } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { CutoverTab } from './CutoverTab'
import { CompareTab } from './CompareTab'
import { TablesTab } from './TablesTab'
import type { SetupIssue, SetupOverview, SetupStep } from './types'

const TABS = [
  ['koraci', t('Koraci')],
  ['tabele', t('Tabele')],
  ['poredjenje', t('Uporedni rad')],
  ['prelazak', t('Prelazak')],
] as const
type Tab = (typeof TABS)[number][0]
const STATE: Record<SetupStep['state'], [string, Tone]> = { Done: [t('urađeno'), 'ok'], Partial: [t('nije završeno'), 'warn'], Missing: [t('nije počelo'), ''] }
/** Spisak koji se najbrže popuni iz tabele, po koraku. */
const TABLE: Record<string, string> = { companies: 'companies', goods: 'materials', tanks: 'tanks', arms: 'bays', vehicles: 'vehicles' }

/** Postavljanje terminala od prazne baze, tabele iz ranijeg sistema, uporedni rad i uslovi za prelazak. */
export function SetupPage() {
  const { strana } = useParams()
  const go = useNavigate()
  const tab: Tab = TABS.find(([k]) => k === strana)?.[0] ?? 'koraci'
  return (
    <>
      <PageHeader title={t('Postavljanje')} middle={<TabBar tabs={TABS} value={tab} onChange={(k) => void go(k === 'koraci' ? '/postavljanje' : `/postavljanje/${k}`)} />} />
      {tab === 'koraci' ? <Steps /> : tab === 'tabele' ? <TablesTab /> : tab === 'poredjenje' ? <CompareTab /> : <CutoverTab />}
    </>
  )
}

function Steps() {
  const run = useRun()
  const setup = useQuery({ queryKey: ['setup'], queryFn: () => api<SetupOverview>('GET', '/setup') })
  if (!setup.data) return <PageState queries={[setup]} />
  const { steps, done, next } = setup.data
  const skip = (i: SetupIssue) =>
    run(async () => {
      const reason = await ask(t('Zašto se ovo na vašem terminalu ne koristi?'), '')
      if (reason === null) throw new Cancelled()
      return api('POST', '/setup/skips', { key: i.key, reason })
    }, t('Sačuvano.'))
  return (
    <>
      <div className="card">
        <div className="row spread">
          <h2>{done === steps.length ? t('Terminal je postavljen') : t('Urađeno {done} od {total} koraka', { done, total: steps.length })}</h2>
          <div className="bar" style={{ width: 240 }} role="progressbar" aria-valuenow={done} aria-valuemax={steps.length} aria-label={t('Napredak')}><i style={{ width: `${(100 * done) / steps.length}%` }} /></div>
        </div>
        <p className="muted">{t('Stanje se svaki put čita iz podataka. Možete stati i nastaviti bilo kada.')}</p>
      </div>
      {steps.map((s, n) => (
        <section key={s.key} className="card" aria-label={s.title}>
          <div className="row spread">
            <div className="row">
              <h2>{n + 1}. {s.title}</h2>
              <Pill tone={STATE[s.state][1]}>{STATE[s.state][0]}</Pill>
              {s.key === next && <Pill tone="info">{t('sledeće')}</Pill>}
            </div>
            <div className="row">
              {s.state !== 'Done' && TABLE[s.key] && <Link to={`/postavljanje/tabele?vrsta=${TABLE[s.key]}`}>{t('Uvezi iz tabele')}</Link>}
              <Link to={s.route}>{t('Otvori ekran')}</Link>
            </div>
          </div>
          <p className="muted">{s.why}{s.facts.length > 0 && <> {s.facts.join('. ')}.</>}</p>
          {s.issues.length > 0 && (
            <ul className="findings">
              {s.issues.slice(0, 12).map((i) => (
                <li key={i.key} className="row">
                  <Pill tone={i.blocks ? 'bad' : 'warn'}>{i.blocks ? t('zaustavlja rad') : t('proverite')}</Pill>
                  <span>{i.text}</span>
                  {i.route !== s.route && <Link to={i.route}>{t('Otvori')}</Link>}
                  {i.maySkip && <ActionButton small onClick={() => skip(i)} label={t('Ne koristi se ovde: {text}', { text: i.text })}>{t('Ne koristi se ovde')}</ActionButton>}
                </li>
              ))}
            </ul>
          )}
          {s.issues.length > 12 && <p className="muted">{t('I još {n}.', { n: s.issues.length - 12 })}</p>}
          {s.skipped.map((x) => (
            <p key={x.id} className="muted row">
              {t('Preskočeno: {text} Razlog: {reason} ({by})', { text: x.text, reason: x.reason, by: x.by ?? '' })}
              <ActionButton small onClick={() => run(() => api('DELETE', `/setup/skips/${x.id}?version=${x.version}`), t('Sačuvano.'))}>{t('Ipak se koristi')}</ActionButton>
            </p>
          ))}
        </section>
      ))}
    </>
  )
}
