import { useState, type ReactNode } from 'react'
import { Button } from '@mantine/core'

type Props = {
  children: ReactNode
  /** Radnja; dok traje, dugme je zauzeto, pa se ne može pokrenuti dvaput. */
  onClick: () => void | Promise<unknown>
  /** Glavna radnja u grupi. */
  primary?: boolean
  /** Radnja koja briše ili prekida. */
  danger?: boolean
  small?: boolean
  /** Naziv za čitače ekrana kada je na dugmetu samo znak (npr. ↑). */
  label?: string
}

export function ActionButton({ children, onClick, primary, danger, small, label }: Props) {
  const [busy, setBusy] = useState(false)
  const click = async () => {
    setBusy(true)
    try {
      await onClick()
    } finally {
      setBusy(false)
    }
  }
  return (
    <Button variant={primary ? 'filled' : 'default'} size={small ? 'compact-sm' : 'sm'} fz={small ? 'xs' : undefined} className={danger ? 'danger' : undefined} loading={busy} aria-label={label} title={label} onClick={() => void click()}>
      {children}
    </Button>
  )
}
