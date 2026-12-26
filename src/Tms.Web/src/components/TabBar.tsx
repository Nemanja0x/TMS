type Props<K extends string> = {
  tabs: readonly (readonly [key: K, label: string])[]
  value: K
  onChange: (key: K) => void
}

/** Kartice za izbor vrste na ekranu (vrsta naloga, šifarnik, kategorija dnevnika). */
export function TabBar<K extends string>({ tabs, value, onChange }: Props<K>) {
  return (
    <div className="tabs" role="tablist">
      {tabs.map(([key, label]) => (
        <button key={key} type="button" role="tab" className="tab" aria-selected={key === value} onClick={() => onChange(key)}>
          {label}
        </button>
      ))}
    </div>
  )
}
