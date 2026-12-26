import { SegmentedControl, useMantineColorScheme } from '@mantine/core'

/** Izbor teme. Pamti se u pregledaču, pa svaki računar zadržava svoj izbor. */
export function ThemeSwitch() {
  const { colorScheme, setColorScheme } = useMantineColorScheme()
  return (
    <SegmentedControl
      aria-label="Tema"
      size="xs"
      radius="xl"
      value={colorScheme === 'dark' ? 'dark' : 'light'}
      onChange={(value) => setColorScheme(value === 'dark' ? 'dark' : 'light')}
      data={[
        { value: 'light', label: 'Svetla' },
        { value: 'dark', label: 'Tamna' },
      ]}
    />
  )
}
