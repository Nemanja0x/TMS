// Nazivi i jedinice usluga terminala, isti u ugovoru, obračunu i na portalu.
import type { ServiceKind } from '../api/types'
import { t } from '../i18n'

export const SERVICE: Record<ServiceKind, [name: string, unit: string]> = {
  Throughput: [t('Otprema robe'), t('m3')],
  Receipt: [t('Prijem robe u rezervoar'), t('m3')],
  Storage: [t('Skladištenje'), t('m3 × dan')],
  AdditiveDosing: [t('Aditiviranje'), t('m3')],
  AdditiveSupply: [t('Aditiv terminala'), t('L')],
  Waiting: [t('Zadržavanje vozila'), t('h')],
  OwnershipTransfer: [t('Prenos vlasništva'), t('prenos')],
  MonthlyFee: [t('Mesečna naknada'), t('mesec')],
  BerthTime: [t('Zauzeće veza'), t('h')],
  MinimumThroughput: [t('Razlika do ugovorenog prometa'), t('m3')],
}
