import { SegmentedControl, useMantineColorScheme } from '@mantine/core'
import { t } from '../i18n'

/** Izbor teme. Pamti se u pregledaču, pa svaki računar zadržava svoj izbor. */
export function ThemeSwitch() {
  const { colorScheme, setColorScheme } = useMantineColorScheme()
  return (
    <SegmentedControl
      aria-label={t('Tema')}
      size="xs"
      radius="xl"
      value={colorScheme === 'dark' ? 'dark' : 'light'}
      onChange={(value) => setColorScheme(value === 'dark' ? 'dark' : 'light')}
      data={[
        { value: 'light', label: t('Svetla') },
        { value: 'dark', label: t('Tamna') },
      ]}
    />
  )
}
