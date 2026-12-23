// Formular iz opisa polja. Isti opis je koristio i stari ekran, pa se forme prenose bez prepisivanja pravila unosa.
import { useState, type FormEvent, type ReactNode } from 'react'
import { Button, Checkbox, MultiSelect, NativeSelect, PasswordInput, Textarea, TextInput } from '@mantine/core'
import { notifyError } from '../lib/notify'
import { initialDraft, readValues, type Draft, type Field, type Values } from './fields'

export type { Field, Option } from './fields'

type Props = {
  fields: Field[]
  initial: Values
  onSubmit: (values: Values) => void | Promise<void>
  submitLabel?: string
  /** Dodatni sadržaj iznad dugmeta (npr. segmenti naloga). */
  children?: ReactNode
}

export function FieldForm({ fields, initial, onSubmit, submitLabel = 'Sačuvaj', children }: Props) {
  const [draft, setDraft] = useState<Draft>(() => initialDraft(fields, initial))
  const [busy, setBusy] = useState(false)
  const set = (key: string, value: string | boolean | string[]) => setDraft((d) => ({ ...d, [key]: value }))

  const submit = async (event: FormEvent) => {
    event.preventDefault()
    let values: Values
    try {
      values = readValues(fields, initial, draft)
    } catch (error) {
      notifyError(new Error('Neispravan unos: ' + (error instanceof Error ? error.message : String(error))))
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
            type={field.type === 'number' ? 'number' : field.type === 'date' ? 'datetime-local' : 'text'}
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
