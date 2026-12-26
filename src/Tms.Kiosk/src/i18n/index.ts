// Tekstovi i zapisi brojeva po jeziku. Kiosk danas ima jedan jezik; izbor jezika je nov rečnik ovde i korak u planu toka.
import { createContext, useContext } from 'react'
import { srLatn } from './sr-Latn'

export type TextKey = keyof typeof srLatn
export type Dictionary = Record<TextKey, string>

export interface Language {
  /** Oznaka jezika za zapis brojeva i atribut lang (BCP 47). */
  tag: string
  texts: Dictionary
}

export const LANGUAGES = { 'sr-Latn': { tag: 'sr-Latn-RS', texts: srLatn } } satisfies Record<string, Language>
export const DEFAULT_LANGUAGE: Language = LANGUAGES['sr-Latn']

export interface Texts {
  t(key: TextKey, values?: Record<string, string | number>): string
  /** Količina u litrima na 15 °C, sa razdvojenim hiljadama: 24.000 L. */
  liters(value: number): string
}

export function textsFor(language: Language): Texts {
  const number = new Intl.NumberFormat(language.tag, { maximumFractionDigits: 0 })
  return {
    t: (key, values = {}) => language.texts[key].replace(/\{(\w+)\}/g, (whole, name: string) => (name in values ? String(values[name]) : whole)),
    liters: (value) => `${number.format(value)} L`,
  }
}

const TextsContext = createContext<Texts>(textsFor(DEFAULT_LANGUAGE))
export const TextsProvider = TextsContext.Provider
export const useTexts = () => useContext(TextsContext)
