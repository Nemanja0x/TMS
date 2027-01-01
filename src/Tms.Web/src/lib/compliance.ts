// Nazivi za dozvole, akcizu i biogorivo.
import type { BioClaim, CredentialType, CredentialView, ExciseDocument, CountryPack } from '../api/types'
import { t } from '../i18n'
import type { Tone } from './format'

export const SUBJECT: Record<CredentialType['subject'], string> = { Driver: t('vozač'), TransportUnit: t('vozilo'), Carrier: t('prevoznik') }
export const CREDENTIAL: Record<CredentialView['state'], [string, Tone]> = { Valid: [t('važi'), 'ok'], DueSoon: [t('uskoro ističe'), 'warn'], Expired: [t('isteklo'), 'bad'], Missing: [t('nedostaje'), 'bad'] }
export const EXCISE: Record<ExciseDocument['status'], [string, Tone]> = { Draft: [t('bez oznake'), 'warn'], Accepted: [t('ima oznaku'), 'info'], Received: [t('zaključen'), 'ok'], Cancelled: [t('poništen'), ''] }
export const UNIT: Record<CountryPack['unit'], string> = { L15: t('L na 15 °C'), L20: t('L na 20 °C'), Gal60: t('galona na 60 °F') }
export const BIO: Record<BioClaim['kind'], string> = { None: t('nema'), Fame: t('Biodizel (FAME)'), Hvo: 'HVO', Ethanol: t('Etanol'), Etbe: 'ETBE', Other: t('drugo') }
/** Uobičajena energija po litru; upisuje se u formu kao predlog i može da se promeni. */
export const BIO_CHOICES = (Object.keys(BIO) as BioClaim['kind'][]).filter((k) => k !== 'None').map((k): [string, string] => [k, BIO[k]])
export const day = (iso: string | null | undefined) => (iso ? iso.split('-').reverse().join('.') + '.' : '–')
