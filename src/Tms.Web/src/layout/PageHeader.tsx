import type { ReactNode } from 'react'

/** Naslov strane i njene glavne radnje (desno). */
export function PageHeader({ title, actions }: { title: string; actions?: ReactNode }) {
  return (
    <header className="page-header">
      <h1>{title}</h1>
      <div className="page-actions">{actions}</div>
    </header>
  )
}
