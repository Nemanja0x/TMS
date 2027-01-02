import { en } from './en'
import { enNew } from './en.new'
import { featuresEn } from '../features/en'

/** Jezici koje korisnik može da izabere. Nov jezik: stavka ovde i rečnik u DICTIONARIES. */
export const languages = [
  { value: 'en', label: 'English', locale: 'en-GB', html: 'en' },
  { value: 'sr', label: 'Srpski', locale: 'sr-Latn-RS', html: 'sr-Latn' },
] as const

export type Language = (typeof languages)[number]['value']

/** Srpski nema rečnik: ključ je sam srpski tekst. */
const DICTIONARIES: Partial<Record<Language, Record<string, string>>> = { en: { ...featuresEn, ...enNew, ...en } }

const KEY = 'tms-language'
const DEFAULT: Language = 'en'

function stored(): Language {
  try {
    const value = window.localStorage.getItem(KEY)
    return languages.find((l) => l.value === value)?.value ?? DEFAULT
  } catch {
    return DEFAULT // pregledač ne dozvoljava čuvanje
  }
}

// Čita se jednom: promena jezika ponovo učitava stranu, pa i tekst na nivou modula sme da zove t().
const current = stored()

export const language = (): Language => current

const info = () => languages.find((l) => l.value === current)!

/** Oznaka za ispis brojeva i vremena. */
export const locale = (): string => info().locale

/** Oznaka za <html lang>. */
export const htmlLang = (): string => info().html

export function setLanguage(value: Language) {
  try {
    window.localStorage.setItem(KEY, value)
  } catch {
    return // bez čuvanja bi se posle učitavanja vratio stari jezik
  }
  window.location.reload()
}

/** Tekst na izabranom jeziku. Ključ je srpski tekst; ako prevoda nema, prikazuje se ključ. */
export function t(text: string, params?: Record<string, string | number>): string {
  const dictionary = DICTIONARIES[current]
  const found = dictionary && Object.hasOwn(dictionary, text) ? dictionary[text] : text
  return params ? found.replace(/\{(\w+)\}/g, (hole, name: string) => (Object.hasOwn(params, name) ? String(params[name]) : hole)) : found
}
