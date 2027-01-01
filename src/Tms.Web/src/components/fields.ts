// Opis polja forme i pretvaranje unosa u vrednosti za servis.
export type Option = [value: string | number, label: string]

type Base = { k: string; label: string; hint?: string; wide?: boolean }
export type Field =
  | (Base & { type?: 'text' | 'password' })
  /** Prazno polje daje 0, ili null ako je `nullable`. */
  | (Base & { type: 'number'; nullable?: boolean })
  /** Vrednost je šifra (broj), ili tekst ako je `raw`. Bez `required` postoji i prazan izbor. */
  | (Base & { type: 'select'; options: () => Option[]; raw?: boolean; required?: boolean })
  | (Base & { type: 'check' })
  | (Base & { type: 'date' })
  /** Dan bez vremena (yyyy-mm-dd). */
  | (Base & { type: 'day' })
  | (Base & { type: 'json' })
  /** Izbor više stavki. Vrednost je tekst sa zarezima, ili niz ako je `list` (`numbers`: niz šifara). */
  | (Base & { type: 'multi'; options: Option[]; list?: boolean; numbers?: boolean })

export type Values = Record<string, unknown>
export type Draft = Record<string, string | boolean | string[]>

const toLocalInput = (iso: string) => new Date(new Date(iso).getTime() - new Date().getTimezoneOffset() * 60000).toISOString().slice(0, 16)

export function initialDraft(fields: Field[], initial: Values): Draft {
  const draft: Draft = {}
  for (const field of fields) {
    const value = initial[field.k]
    switch (field.type) {
      case 'check':
        draft[field.k] = !!value
        break
      case 'multi':
        draft[field.k] = String(value ?? '')
          .split(',')
          .map((x) => x.trim())
          .filter(Boolean)
        break
      case 'json':
        draft[field.k] = JSON.stringify(value ?? [], null, 1)
        break
      case 'date':
        draft[field.k] = value ? toLocalInput(String(value)) : ''
        break
      case 'select': {
        const options = field.options().map((o) => String(o[0]))
        const current = value === null || value === undefined ? '' : String(value)
        // Obavezan izbor bez početne vrednosti stoji na prvoj stavci, kao u pregledaču.
        draft[field.k] = field.required && !options.includes(current) ? (options[0] ?? '') : current
        break
      }
      default:
        draft[field.k] = value === null || value === undefined ? '' : String(value)
    }
  }
  return draft
}

/** Pretvara unos u vrednosti koje ide servisu. Baca grešku ako JSON polje nije ispravno. */
export function readValues(fields: Field[], initial: Values, draft: Draft): Values {
  const out: Values = { ...initial }
  for (const field of fields) {
    const value = draft[field.k]
    switch (field.type) {
      case 'check':
        out[field.k] = !!value
        break
      case 'number':
        out[field.k] = value === '' ? (field.nullable ? null : 0) : Number(value)
        break
      case 'select':
        out[field.k] = value === '' ? null : field.raw ? value : Number(value)
        break
      case 'json':
        out[field.k] = JSON.parse((value as string) || '[]')
        break
      case 'multi':
        out[field.k] = field.numbers ? (value as string[]).map(Number) : field.list ? value : (value as string[]).join(', ') || 'None'
        break
      case 'date':
        out[field.k] = value ? new Date(value as string).toISOString() : null
        break
      default:
        out[field.k] = value === '' ? null : value
    }
  }
  return out
}
