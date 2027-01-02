import { t } from '../../i18n'

const REFUSAL: Record<string, string> = {
  unlinked: t('Vaš nalog firme još nije povezan sa korisnikom TMS-a. Zamolite administratora da ga poveže.'),
  inactive: t('Korisnik povezan sa ovim nalogom firme nije aktivan.'),
  group: t('Vaš nalog firme nije u grupi kojoj je TMS otvoren.'),
  lastadmin: t('Grupa bi poslednjem administratoru oduzela prava, pa prijava nije dozvoljena. Ispravite pravila za grupe.'),
  failed: t('Prijava nalogom firme nije uspela. Pokušajte ponovo.'),
}

/** Razlog zbog kog je prijava nalogom firme vraćena na stranu za prijavu. */
export const refusal = (): string => {
  const code = new URLSearchParams(window.location.search).get('prijava')
  return code ? (REFUSAL[code] ?? REFUSAL.failed) : ''
}
