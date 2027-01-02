import { useSearchParams } from 'react-router'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { AssetsTab } from './AssetsTab'
import { OrdersTab } from './OrdersTab'
import { PartsTab } from './PartsTab'
import { PlansTab } from './PlansTab'
import { ReportTab } from './ReportTab'

const TABS = [['nalozi', t('Nalozi')], ['pregledi', t('Pregledi')], ['oprema', t('Oprema')], ['delovi', t('Rezervni delovi')], ['izvestaj', t('Izveštaj')]] as const
type Tab = (typeof TABS)[number][0]

export function MaintenancePage() {
  const [params, setParams] = useSearchParams()
  const tab: Tab = TABS.find(([k]) => k === params.get('strana'))?.[0] ?? 'nalozi'
  return (
    <>
      <PageHeader title={t('Održavanje')} middle={<TabBar tabs={TABS} value={tab} onChange={(k) => setParams(k === 'nalozi' ? {} : { strana: k })} />} />
      {tab === 'nalozi' && <OrdersTab />}
      {tab === 'pregledi' && <PlansTab />}
      {tab === 'oprema' && <AssetsTab />}
      {tab === 'delovi' && <PartsTab />}
      {tab === 'izvestaj' && <ReportTab />}
    </>
  )
}
