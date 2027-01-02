import { useSearchParams } from 'react-router'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { HistoryTab } from './HistoryTab'
import { LimitsTab } from './LimitsTab'
import { LiveTab } from './LiveTab'
import { TestsTab } from './TestsTab'

const TABS = [['alarmi', t('Alarmi i stanje')], ['granice', t('Granice')], ['istorija', t('Istorija alarma')], ['probe', t('Probe zaštite')]] as const

/** Nadzor rezervoara: šta sada traži reakciju, koliko ima do punog ili praznog, a zatim granice, istorija i probe. */
export function TankWatchPage() {
  const [params, setParams] = useSearchParams()
  const tab = TABS.find(([k]) => k === params.get('strana'))?.[0] ?? 'alarmi'
  return (
    <>
      <PageHeader title={t('Nadzor rezervoara')} middle={<TabBar tabs={TABS} value={tab} onChange={(k) => setParams(k === 'alarmi' ? {} : { strana: k })} />} />
      {tab === 'alarmi' ? <LiveTab /> : tab === 'granice' ? <LimitsTab /> : tab === 'istorija' ? <HistoryTab /> : <TestsTab />}
      <p className="muted">{t('TMS samo upozorava. Zaštita od prepunjavanja je u automatici i mora da radi i bez TMS-a.')}</p>
    </>
  )
}
