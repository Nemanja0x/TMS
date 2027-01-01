// Izbor jezika na početnom ekranu: dva velika dugmeta, svako na svom jeziku, da ga vozač nađe i kada ne razume ostatak ekrana.
import { language, languages, setLanguage } from '../i18n'

export function LanguageSwitch() {
  return (
    <div className="languages" role="group" aria-label="Language / Jezik">
      {languages.map((l) => (
        <button key={l.value} type="button" lang={l.html} className={l.value === language() ? 'btn on' : 'btn'} aria-pressed={l.value === language()} onClick={() => l.value !== language() && setLanguage(l.value)}>
          {l.label}
        </button>
      ))}
    </div>
  )
}
