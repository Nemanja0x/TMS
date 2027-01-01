// Nazivi uzroka razlike i stanja bilansa, isti na ekranu i u pregledu.
import type { BalancePattern, DailyBalance, LossCause, MeterView } from '../api/types'
import { t } from '../i18n'
import { fmt, type Tone } from './format'

export const CAUSE: Record<LossCause, string> = {
  Meter: t('Greška merila'),
  Receipt: t('Nastalo pri prijemu'),
  Transfer: t('Nastalo pri prepumpavanju'),
  Unposted: t('Još nije proknjiženo'),
  Evaporation: t('Očekivano isparenje'),
  Temperature: t('Temperatura'),
  Unexplained: t('Bez objašnjenja'),
}
export const BALANCE_STATUS: Record<DailyBalance['status'], [string, Tone]> = {
  Ok: [t('U granicama'), 'ok'],
  Exceeded: [t('Preko granice'), 'bad'],
  Reviewed: [t('Pregledano'), 'info'],
  NoMeasurement: [t('Nema merenja'), 'warn'],
}
export const METER_STATE: Record<MeterView['state'], [string, Tone]> = {
  Valid: [t('Važeće'), 'ok'],
  DueSoon: [t('Uskoro ističe'), 'warn'],
  Expired: [t('Rok je prošao'), 'bad'],
  NeverCalibrated: [t('Nema baždarenja'), 'bad'],
  Inactive: [t('Isključeno'), ''],
}
/** Broj sa predznakom; plus je višak, minus manjak. */
export const signed = (n: number | null | undefined, digits = 0): string => (n == null ? '–' : (n > 0 ? '+' : '') + fmt(n, digits))

/** Rečenica za ono što razlika prati kroz dane. */
export function patternText(p: BalancePattern): string {
  const share = fmt(p.explained * 100)
  switch (p.kind) {
    case 'Meter':
      return t('Razlika raste sa prometom merila {meter}: oko {slope} % količine. Proverite baždarenje tog merila. (Objašnjava {share} % razlike.)', { meter: p.meter ?? '', slope: signed(p.slope, 2), share })
    case 'Receipts':
      return t('Razlika raste sa prijemom: oko {slope} % primljene količine. Uporedite merilo na prijemu sa rezervoarom. (Objašnjava {share} % razlike.)', { slope: signed(p.slope, 2), share })
    case 'Temperature':
      return t('Razlika prati temperaturu robe. Proverite da li merač rezervoara svodi zapreminu na 15 °C. (Objašnjava {share} % razlike.)', { share })
    default:
      return t('Razlika je svakog dana približno ista, oko {slope} L dnevno, bez obzira na promet. Proverite curenje, ventile i isparenje. (Objašnjava {share} % razlike.)', { slope: signed(p.slope), share })
  }
}
