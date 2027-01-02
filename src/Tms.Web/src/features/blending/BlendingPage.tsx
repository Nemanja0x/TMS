import { useSearchParams } from 'react-router'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { ChangeoverTab } from './ChangeoverTab'
import { ConditionsTab } from './ConditionsTab'
import { ConversionsTab } from './ConversionsTab'
import { LineTab } from './LineTab'
import { OrdersTab } from './OrdersTab'
import { ProposalsTab } from './ProposalsTab'
import { RulesTab } from './RulesTab'
import { VapourTab } from './VapourTab'

const TABS = [['nalozi', t('Nalozi za mešanje')], ['predlozi', t('Predlozi')], ['kvalitet', t('Promena kvaliteta')], ['promena', t('Promena robe')], ['linija', t('Mešanje na liniji')], ['osobine', t('Osobine robe')], ['isparenja', t('Isparenja')], ['pravila', t('Pravila')]] as const
type Tab = (typeof TABS)[number][0]
const VIEW: Record<Tab, () => React.ReactNode> = { nalozi: OrdersTab, predlozi: ProposalsTab, kvalitet: ConversionsTab, promena: ChangeoverTab, linija: LineTab, osobine: ConditionsTab, isparenja: VapourTab, pravila: RulesTab }

/** Mešanje i druge vrste robe. Ekran vodi evidenciju i odobrenja; pumpe, mešalicu i ventile vodi automatika. */
export function BlendingPage() {
  const [params, setParams] = useSearchParams()
  const tab = TABS.find(([k]) => k === params.get('strana'))?.[0] ?? 'nalozi'
  const View = VIEW[tab]
  return (
    <>
      <PageHeader title={t('Mešanje')} middle={<TabBar<Tab> tabs={TABS} value={tab} onChange={(k) => setParams(k === 'nalozi' ? {} : { strana: k })} />} />
      <View />
    </>
  )
}
