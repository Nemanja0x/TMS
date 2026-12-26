// Crteži kioska. Svi su ukras uz tekst koji isto kaže rečima, pa su za čitače ekrana sakriveni.

/** Kartica koja prilazi čitaču; talasi oko čitača pokazuju gde se prislanja. */
export function CardArt() {
  return (
    <svg className="card-art" viewBox="0 0 360 220" aria-hidden="true">
      <g className="reader">
        <circle className="wave wave-3" cx="250" cy="110" r="96" />
        <circle className="wave wave-2" cx="250" cy="110" r="72" />
        <circle className="wave wave-1" cx="250" cy="110" r="48" />
        <rect className="reader-body" x="214" y="56" width="72" height="108" rx="16" />
        <path className="reader-mark" d="M238 110a12 12 0 0 1 12-12M232 110a18 18 0 0 1 18-18M226 110a24 24 0 0 1 24-24" />
        <circle className="reader-light" cx="250" cy="140" r="5" />
      </g>
      <g className="card">
        <rect className="card-body" x="28" y="62" width="150" height="96" rx="12" />
        <rect className="card-chip" x="46" y="82" width="30" height="22" rx="5" />
        <rect className="card-line" x="46" y="122" width="88" height="8" rx="4" />
        <rect className="card-line" x="46" y="138" width="56" height="8" rx="4" />
      </g>
    </svg>
  )
}

export function CheckIcon() {
  return (
    <svg className="icon" viewBox="0 0 24 24" aria-hidden="true">
      <path d="M5 12.5l4.5 4.5L19 7.5" fill="none" stroke="currentColor" strokeWidth="2.6" strokeLinecap="round" strokeLinejoin="round" />
    </svg>
  )
}

export function AlertIcon() {
  return (
    <svg className="icon" viewBox="0 0 24 24" aria-hidden="true">
      <path d="M12 7.5v6" fill="none" stroke="currentColor" strokeWidth="2.6" strokeLinecap="round" />
      <circle cx="12" cy="17.2" r="1.5" fill="currentColor" />
    </svg>
  )
}

export function EraseIcon() {
  return (
    <svg className="icon" viewBox="0 0 24 24" aria-hidden="true">
      <path d="M9 5h10a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H9l-6-7z" fill="none" stroke="currentColor" strokeWidth="2" strokeLinejoin="round" />
      <path d="M12 9.5l5 5M17 9.5l-5 5" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" />
    </svg>
  )
}
