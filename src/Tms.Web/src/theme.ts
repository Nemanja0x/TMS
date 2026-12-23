import { Button, createTheme, InputWrapper, type MantineColorsTuple } from '@mantine/core'

// Zelena iz postojećih ekrana (#0b6e4f) je sedma nijansa; ostale su izvedene iz nje.
const green: MantineColorsTuple = ['#e8f7f1', '#d3ebe2', '#a5d6c3', '#74c1a3', '#4caf88', '#32a477', '#1f8a62', '#0b6e4f', '#095c42', '#064a35']

/** Izgled je namerno isti kao na starim ekranima; kasniji redizajn se radi ovde, ne po ekranima. */
export const theme = createTheme({
  primaryColor: 'tms',
  primaryShade: 7,
  colors: { tms: green },
  black: '#16202a',
  fontFamily: 'system-ui, -apple-system, "Segoe UI", Roboto, sans-serif',
  defaultRadius: 6,
  // Prored kao na starim ekranima (1.45), da redovi tabela budu iste visine.
  lineHeights: { md: '1.45' },
  components: {
    // Obično dugme je belo sa okvirom; glavna radnja na ekranu traži variant="filled".
    Button: Button.extend({ defaultProps: { variant: 'default' } }),
    // Polje forme kao na starim ekranima: naziv iznad polja, napomena ispod (izgled naziva i napomene je u app.css).
    InputWrapper: InputWrapper.extend({ defaultProps: { inputWrapperOrder: ['label', 'input', 'description', 'error'] } }),
  },
})
