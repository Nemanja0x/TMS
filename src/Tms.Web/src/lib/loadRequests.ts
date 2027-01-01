import type { LoadRequestStatus } from '../api/types'
import { t } from '../i18n'
import type { Tone } from './format'

export const REQUEST_STATUS: Record<LoadRequestStatus, [string, Tone]> = {
  Submitted: [t('Čeka odgovor'), 'warn'],
  Accepted: [t('Prihvaćen'), 'ok'],
  Rejected: [t('Odbijen'), 'bad'],
  Withdrawn: [t('Povučen'), ''],
}
