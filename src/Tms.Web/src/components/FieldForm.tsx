// Formular iz opisa polja: ekran navodi polja, a pravila unosa i pretvaranja vrednosti su na jednom mestu (fields.ts).
import { useState, type FormEvent, type ReactNode } from 'react'
import { Button, Checkbox, MultiSelect, NativeSelect, PasswordInput, Textarea, TextInput } from '@mantine/core'
import { notifyError } from '../lib/notify'
import { initialDraft, readValues, type Draft, type Field, type Values } from './fields'
import { t } from '../i18n'

export type { Field, Option } from './fields'

type Props = {
  fields: Field[]
  initial: Values
  onSubmit: (values: Values) => void | Promise<void>
  submitLabel?: string
  /** Dodatni sadržaj iznad dugmeta (npr. segmenti naloga). */
  children?: ReactNode
}

/** Da li unos daje iste vrednosti kao zapis (npr. „05" i 5 su isto). Neispravan unos nije isti ni sa čim. */
function matches(fields: Field[], draft: Draft, record: Values): boolean {
  try {
    return JSON.stringify(readValues(fields, {}, draft)) === JSON.stringify(readValues(fields, {}, initialDraft(fields, record)))
  } catch {
    return false
  }
}

export function FieldForm({ fields, initial, onSubmit, submitLabel = t('Sačuvaj'), children }: Props) {
  // Zapis od kog je unos krenuo. Iz njega idu i polja koja forma ne prikazuje, među njima verzija zapisa.
  const [base, setBase] = useState(initial)
  const [draft, setDraft] = useState<Draft>(() => initialDraft(fields, initial))
  const [busy, setBusy] = useState(false)
  // Na strani koja se sama osvežava zapis može stići izmenjen. Forma ga preuzima ako korisnik ništa nije menjao,
  // ili ako je stiglo baš ono što je uneo (njegovo čuvanje). Inače unos ostaje vezan za zapis od kog je krenuo,
  // pa servis pri čuvanju javlja da je zapis u međuvremenu izmenio neko drugi.
  const signature = JSON.stringify(initial)
  const [seen, setSeen] = useState(signature)
  if (signature !== seen) {
    setSeen(signature)
    if (matches(fields, draft, base) || matches(fields, draft, initial)) {
      setBase(initial)
      setDraft(initialDraft(fields, initial))
    }
  }
  const set = (key: string, value: string | boolean | string[]) => setDraft((d) => ({ ...d, [key]: value }))

  const submit = async (event: FormEvent) => {
    event.preventDefault()
    let values: Values
    try {
      values = readValues(fields, base, draft)
    } catch (error) {
      notifyError(new Error(t('Neispravan unos: {error}', { error: error instanceof Error ? error.message : String(error) })))
      return
    }
    setBusy(true)
    try {
      await onSubmit(values)
    } finally {
      setBusy(false)
    }
  }

  const control = (field: Field) => {
    const value = draft[field.k]
    switch (field.type) {
      case 'check':
        return <Checkbox className="check" label={field.label} checked={value as boolean} onChange={(e) => set(field.k, e.currentTarget.checked)} />
      case 'select':
        return (
          <NativeSelect
            label={field.label}
            description={field.hint}
            value={value as string}
            onChange={(e) => set(field.k, e.currentTarget.value)}
            data={[...(field.required ? [] : [{ value: '', label: '–' }]), ...field.options().map(([v, label]) => ({ value: String(v), label }))]}
          />
        )
      case 'multi':
        return <MultiSelect label={field.label} description={field.hint} value={value as string[]} onChange={(v) => set(field.k, v)} data={field.options.map(([v, label]) => ({ value: String(v), label }))} />
      case 'json':
        return <Textarea className="json" label={field.label} description={field.hint} spellCheck={false} autosize minRows={4} value={value as string} onChange={(e) => set(field.k, e.currentTarget.value)} />
      case 'password':
        return <PasswordInput label={field.label} description={field.hint} autoComplete="new-password" value={value as string} onChange={(e) => set(field.k, e.currentTarget.value)} />
      default:
        return (
          <TextInput
            label={field.label}
            description={field.hint}
            type={field.type === 'number' ? 'number' : field.type === 'date' ? 'datetime-local' : field.type === 'day' ? 'date' : 'text'}
            step={field.type === 'number' ? 'any' : undefined}
            value={value as string}
            onChange={(e) => set(field.k, e.currentTarget.value)}
          />
        )
    }
  }

  return (
    <form className="f" onSubmit={submit}>
      {fields.map((field) => (
        <div key={field.k} className={field.type === 'json' || field.wide ? 'wide' : undefined}>
          {control(field)}
        </div>
      ))}
      {children && <div className="wide">{children}</div>}
      <div className="wide row">
        <Button type="submit" variant="filled" loading={busy}>
          {submitLabel}
        </Button>
      </div>
    </form>
  )
}
