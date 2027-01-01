import { SegmentedControl } from '@mantine/core'
import { language, languages, setLanguage, t, type Language } from '../i18n'

/** Izbor jezika. Pamti se u pregledaču; promena ponovo učitava stranu. */
export function LanguageSwitch({ fullWidth }: { fullWidth?: boolean }) {
  return (
    <SegmentedControl
      aria-label={t('Jezik')}
      size="xs"
      radius="xl"
      fullWidth={fullWidth}
      value={language()}
      onChange={(value) => setLanguage(value as Language)}
      data={languages.map((l) => ({ value: l.value, label: l.label }))}
    />
  )
}
