import type { ReactNode } from 'react'

/** Naslov strane, uz njega izbor (npr. kartice vrste) i desno glavne radnje. */
export function PageHeader({ title, middle, actions }: { title: string; middle?: ReactNode; actions?: ReactNode }) {
  return (
    <header className="page-header">
      <h1>{title}</h1>
      {middle}
      <div className="page-actions">{actions}</div>
    </header>
  )
}
