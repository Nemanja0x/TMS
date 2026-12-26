import { Button, createTheme, InputWrapper, Menu, Modal, Tabs, type MantineColorsTuple } from '@mantine/core'

// Plava za sve što je aktivno (glavno dugme, izabrano, točenje u toku): sedma nijansa u svetloj temi, treća u tamnoj.
const blue: MantineColorsTuple = ['#eef2fe', '#e8eefc', '#cdd9fa', '#9db4ff', '#7f9bf5', '#5f80ea', '#4366dc', '#2a50c8', '#2243ab', '#1a358a']
// Sive tamne teme, redom: tekst (0), prigušen tekst (2), tekst u praznom polju (3), linije (4), polja i dugmad (6), površine (7), dno (8).
const dark: MantineColorsTuple = ['#e9edf3', '#c3cbd8', '#9da8b8', '#8390a2', '#2e3847', '#2a3341', '#232b38', '#1c232e', '#141922', '#0f131a']

const fontFamily = '"Manrope Variable", "Segoe UI", system-ui, -apple-system, sans-serif'

/**
 * Izgled aplikacije u dve teme, svetloj i tamnoj. Ovde su boje i oblik Mantine komponenti (dugmad, polja, prozori);
 * boje i raspored ekrana su u app.css, u promenljivama koje imaju vrednost za svaku temu.
 */
export const theme = createTheme({
  primaryColor: 'tms',
  primaryShade: { light: 7, dark: 3 },
  // Na svetloj podlozi dugmeta (tamna tema) tekst je taman, na tamnoj beo.
  autoContrast: true,
  colors: { tms: blue, dark },
  black: '#1a2230',
  fontFamily,
  headings: { fontFamily },
  defaultRadius: 'md',
  radius: { xs: '6px', sm: '8px', md: '10px', lg: '14px', xl: '18px' },
  // Gušći prored od podrazumevanog (1.55), da u tabele stane više redova.
  lineHeights: { md: '1.45' },
  components: {
    // Obično dugme je bez boje, sa okvirom; glavna radnja na ekranu traži variant="filled".
    Button: Button.extend({ defaultProps: { variant: 'default' } }),
    // Polje forme: naziv iznad polja, napomena ispod (izgled naziva i napomene je u app.css).
    InputWrapper: InputWrapper.extend({ defaultProps: { inputWrapperOrder: ['label', 'input', 'description', 'error'] } }),
    Modal: Modal.extend({ defaultProps: { radius: 'xl' } }),
    Menu: Menu.extend({ defaultProps: { radius: 'lg', shadow: 'md', offset: 6 } }),
    Tabs: Tabs.extend({ defaultProps: { keepMounted: false } }),
  },
})
