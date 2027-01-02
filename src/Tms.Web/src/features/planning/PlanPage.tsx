import { useQuery } from '@tanstack/react-query'
import { useSearchParams } from 'react-router'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { PageState } from '../../components/PageState'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { useRun } from '../../lib/useRun'
import { AccuracyTab } from './AccuracyTab'
import { usePlanTime } from './dates'
import { DayPlanTab } from './DayPlanTab'
import { GoodsTab } from './GoodsTab'
import { SettingsTab } from './SettingsTab'
import { TimelineTab } from './TimelineTab'
import { WhatIfTab } from './WhatIfTab'
import { MANAGE, type Board } from './types'

const TABS = [['roba', t('Roba i prognoza')], ['linija', t('Vremenska linija')], ['dan', t('Plan dana')], ['sta-ako', t('Šta ako')], ['tacnost', t('Tačnost prognoze')], ['podesavanja', t('Podešavanja plana')]] as const
type Tab = (typeof TABS)[number][0]

/** Plan i prognoza: šta će izaći, šta će ostati, gde se radovi sudaraju i šta danas uraditi. */
export function PlanPage() {
  const { can } = useAuth()
  const run = useRun()
  const time = usePlanTime()
  const [params, setParams] = useSearchParams()
  const tab: Tab = TABS.find(([key]) => key === params.get('strana'))?.[0] ?? 'roba'
  const board = useQuery({ queryKey: ['planning', 'board'], queryFn: () => api<Board>('GET', '/planning/board'), refetchInterval: 60000 })
  const plan = board.data?.plan
  const needsPlan = tab === 'roba' || tab === 'linija' || tab === 'sta-ako'
  return (
    <>
      <PageHeader title={t('Plan i prognoza')} actions={can(MANAGE) && <ActionButton onClick={() => run(() => api('POST', '/planning/recalculate'), t('Plan je ponovo izračunat.'))}>{t('Ponovo izračunaj')}</ActionButton>} />
      <p className="muted">
        {t('Računa se po pravilima, iz istorije otpreme, termina, porudžbina i najava, bez AI modela. Plan ništa ne menja sam.')}{' '}
        {board.data?.computedUtc && t('Izračunato {time}.', { time: time(board.data.computedUtc) })}
      </p>
      {board.data?.error && <p className="notice-line">{t('Poslednji račun nije uspeo: {error}', { error: board.data.error })}</p>}
      <TabBar tabs={TABS} value={tab} onChange={(key) => setParams({ strana: key }, { replace: true })} />
      {needsPlan && !board.data && <PageState queries={[board]} />}
      {needsPlan && board.data && !plan && <div className="card empty">{t('Plan još nije izračunat.')}</div>}
      {tab === 'roba' && plan && <GoodsTab plan={plan} />}
      {tab === 'linija' && plan && <TimelineTab plan={plan} />}
      {tab === 'sta-ako' && plan && <WhatIfTab plan={plan} board={board.data!} />}
      {tab === 'dan' && <DayPlanTab />}
      {tab === 'tacnost' && <AccuracyTab />}
      {tab === 'podesavanja' && <SettingsTab />}
    </>
  )
}
