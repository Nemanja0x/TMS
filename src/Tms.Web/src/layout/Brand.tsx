/** Znak i naziv aplikacije; `full` dodaje pun naziv ispod (prijava). */
export function Brand({ full }: { full?: boolean }) {
  return (
    <div className="brand">
      <span className="brand-mark" aria-hidden="true">
        <svg width="14" height="16" viewBox="0 0 14 16" fill="currentColor">
          <path d="M7 .8c2.9 3.3 5 6 5 8.6a5 5 0 0 1-10 0C2 6.8 4.1 4.1 7 .8z" />
        </svg>
      </span>
      <span className="brand-name">
        TMS{full && <small>Tank Management Service</small>}
      </span>
    </div>
  )
}
