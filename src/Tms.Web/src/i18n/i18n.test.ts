import { afterEach, describe, expect, it, vi } from 'vitest'
import { en } from './en'
import { enNew } from './en.new'
import { featuresEn } from '../features/en'

/** Modul se učitava iznova, jer se jezik čita jednom, pri učitavanju. Bez oznake: korisnik još ništa nije izabrao. */
async function load(stored?: string) {
  vi.resetModules()
  if (stored === undefined) window.localStorage.removeItem('tms-language')
  else window.localStorage.setItem('tms-language', stored)
  return import('./index')
}
afterEach(() => window.localStorage.setItem('tms-language', 'sr'))

describe('jezik', () => {
  it('bez izbora i uz nepoznatu vrednost je engleski', async () => {
    for (const stored of [undefined, 'xx']) {
      const { language, locale, t } = await load(stored)
      expect(language()).toBe('en')
      expect(locale()).toBe('en-GB')
      expect(t('Nalog')).toBe('Shipment')
    }
  })
  it('srpski vraća sam ključ i popunjava mesta', async () => {
    const { language, locale, t } = await load('sr')
    expect(language()).toBe('sr')
    expect(locale()).toBe('sr-Latn-RS')
    expect(t('Nalog {number}', { number: 'U-1' })).toBe('Nalog U-1')
  })
  it('engleski popunjava mesta; mesto bez vrednosti ostaje vidljivo, a tekst bez prevoda je ključ', async () => {
    const { t } = await load('en')
    expect(t('Nalog {number}', { number: 0 })).toBe('Shipment 0')
    expect(t('Nalog {number}', {})).toBe('Shipment {number}')
    expect(t('Nema ovog teksta {n}', { n: 2 })).toBe('Nema ovog teksta 2')
  })
})

const sources = import.meta.glob<string>(['../**/*.{ts,tsx}', '!../**/*.test.{ts,tsx}', '!../test/**', '!../i18n/**', '!../api/schema.d.ts', '!../features/**/en.ts'], { query: '?raw', import: 'default', eager: true })
const CALL = /(?<![\w.$])t\(\s*('(?:\\.|[^'\\])*'|"(?:\\.|[^"\\])*"|`(?:\\.|[^`\\])*`)/g
const withoutComments = (code: string) => code.replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|\s)\/\/.*$/gm, '$1')
const unquote = (literal: string) => literal.slice(1, -1).replace(/\\n/g, '\n').replace(/\\(.)/g, '$1')
const dictionary: Record<string, string> = { ...featuresEn, ...enNew, ...en }

describe('engleski rečnik', () => {
  it('ima svaki tekst koji ekrani traže', () => {
    const missing: string[] = []
    let found = 0
    for (const [file, code] of Object.entries(sources))
      for (const [, literal] of withoutComments(code).matchAll(CALL)) {
        found++
        // Tekst sastavljen u kodu (`...${x}`) ne može da se nađe u rečniku; vrednosti idu kroz {ime}.
        if (literal.startsWith('`') && literal.includes('${')) missing.push(`${file}: ${literal} (umesto \${} koristiti {ime})`)
        else if (!Object.hasOwn(dictionary, unquote(literal))) missing.push(`${file}: ${literal}`)
      }
    expect(found).toBeGreaterThan(300)
    expect(missing).toEqual([])
  })
  it('prevod ima ista mesta za vrednosti kao srpski tekst', () => {
    const holes = (text: string) => [...text.matchAll(/\{\w+\}/g)].map((m) => m[0]).sort()
    for (const [key, text] of Object.entries(dictionary)) expect(holes(text), key).toEqual(holes(key))
  })
  // Primer naloga na ekranu Simulator nosi ime vozača i mesto iz probnih podataka; to su podaci, ne tekst ekrana.
  const DATA = /'(Jovan Ilić)'/g
  it('u ekranima nema srpskog teksta van t()', () => {
    const left: string[] = []
    for (const [file, code] of Object.entries(sources))
      for (const line of withoutComments(code).replace(CALL, 't(').replace(DATA, '').split('\n')) if (/[čćšžđ]/i.test(line)) left.push(`${file}: ${line.trim()}`)
    expect(left).toEqual([])
  })
})
