/**
 * Ekrani koji prate stanje na terenu (pregled, red čekanja) čitaju podatke ponovo na 2 sekunde, kao stari ekrani.
 * Dok kartica pregledača nije vidljiva, čitanje staje i nastavlja se kada se korisnik vrati.
 */
export const LIVE = { refetchInterval: 2000 } as const
