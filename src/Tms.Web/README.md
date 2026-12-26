# Tms.Web – web ekrani za operatere i administratore

React 19, TypeScript, Vite, [Mantine](https://mantine.dev) (kontrole, prozori, obaveštenja), TanStack Query (čitanje podataka), React Router. Ekrani koriste samo `/api` servisa `Tms.Api`.

Tok rada je prenet sa ranijih ekrana (običan JavaScript, uklonjeni); izgled je nov i ima svetlu i tamnu temu. Kiosk za vozače je posebna aplikacija (`src/Tms.Kiosk`).

## Komande

| Komanda | Šta radi |
|---|---|
| `npm ci` | zavisnosti, tačno po `package-lock.json` |
| `npm run dev` | razvoj: ekrani na http://localhost:5173, pozivi `/api` se prosleđuju servisu na 5080 (servis mora biti pokrenut) |
| `npm run build` | provera tipova, pa izgradnja u `../Tms.Api/wwwroot`; servis ih odatle služi na svojoj adresi. Briše samo svoje fajlove (`index.html`, `assets`), jer je u istom folderu i kiosk (`wwwroot/kiosk`) |
| `npm test` | testovi (Vitest, Testing Library) |
| `npm run lint` | provera koda (oxlint) |
| `npm run gen:api` | pravi `src/api/schema.d.ts` iz opisa API-ja; servis mora biti pokrenut |

Potreban je Node.js 22.

## Raspored

- `src/api` – `client.ts` je jedini ulaz ka `/api` (kolačić prijave, zaglavlje `X-Tms-Client`, greške kao `ApiError`). `schema.d.ts` se pravi iz Swagger opisa i ne menja se ručno; iz njega tipove uzima i kiosk. `types.ts` daje kratka imena tipovima i opisuje odgovore koje Swagger ne opisuje.
- `src/auth` – prijava, obavezna promena lozinke, stanje prijave.
- `src/layout` – okvir: gornja traka sa menijem (`Shell`), znak (`Brand`), izbor teme (`ThemeSwitch`), naslov strane (`PageHeader`).
- `src/components` – delovi koje koriste svi ekrani: `DataTable`, `FieldForm` (forma iz opisa polja), `RowsEditor` (unos redova), `ActionButton`, `Pill`, `PageState` (učitavanje i greška prvog čitanja), `CommitNumberInput` (broj koji se čuva na kraju unosa), `TabBar` (kartice za izbor vrste).
- `src/lib` – `useRun` (izvrši radnju, javi ishod, osveži podatke), `prompts` (pitanje i potvrda u prozoru aplikacije), `format` (brojevi, vreme, statusi), `lookups` (šifarnici), `live` (osvežavanje na 2 sekunde), `modes` (da li su uređaji na terenu simulirani), `legacyAddress` (sačuvane adrese ranijih ekrana), `useRunWithOverride` (radnja koju servis može da blokira, uz premošćenje sa razlogom; razlog se traži samo od korisnika sa pravom premošćenja, ostali dobijaju razlog blokade i ko može da je premosti), `notify`.
- `src/test` – okvir za testove ekrana: lažni servis (`serve`) i prikaz ekrana kao da je korisnik prijavljen (`openScreen`).
- `src/pages` – ekrani, folder po ekranu. `pages/master/entities.tsx` opisuje porudžbine i master podatke (kolone, polja forme, početne vrednosti); `EntityView` iz tog opisa pravi tabelu i formu, pa nova vrsta zapisa traži samo nov opis.
- `src/theme.ts` – izgled Mantine komponenti u obe teme (boje, zaobljenost, slova).
- `src/app.css` – raspored i boje ekrana. Boje su promenljive sa vrednošću za svaku temu (`--ink`, `--surface`, `--pri`...).
- `public/.gitkeep` – prazan fajl koji se pri izgradnji kopira u `wwwroot`, da taj folder postoji i u repozitorijumu (ostatak je izgrađen paket i ne čuva se).

## Izgled i teme

- Tema (svetla ili tamna) je na `<html data-mantine-color-scheme>`; bira se u gornjoj traci i pamti u pregledaču pod ključem `tms-tema`.
- Boju nikad ne pisati na licu mesta (ni u CSS-u ekrana, ni u `style`, ni u `color="..."`): koristiti promenljive iz `app.css`, jer samo one imaju vrednost za obe teme. Nova boja se dodaje na oba mesta na vrhu `app.css`.
- Zajednički oblici su klase u `app.css`: `card` (površina), `pill` (status, uz `ok` / `warn` / `bad` / `info`), `plate` (tablica vozila), `tabs` i `tab` (kroz `TabBar`), `sub` (sitniji drugi red u ćeliji), `bar` (napredak).
- U tamnoj temi je glavna boja svetla, pa je tekst na njoj taman; to je za dugmad i polja za potvrdu rešeno u `app.css`. Novu Mantine komponentu u glavnoj boji proveriti u obe teme.
- Slova su `@fontsource-variable/manrope` (npm paket); fajlovi slova ulaze u izgrađene ekrane.
- Ekran proveriti u obe teme i na užem prozoru: ispod 1320 px ime korisnika nije ispisano u traci (ostaje u meniju pod znakom korisnika), da traka na 1280 px stane u jedan red; ispod 1100 px otvoren nalog zamenjuje listu, a traka prelazi u dva reda; ispod 900 px meni se otvara dugmetom.

## Dodavanje ekrana

1. Napraviti `src/pages/<ime>/`, dodati rutu u `src/App.tsx` i stavku menija u `src/layout/Shell.tsx` (u `MAIN` za dnevni rad, inače u grupu u `GROUPS`).
2. Podatke čitati kroz `useQuery`; dok ih nema prikazati `PageState`. Radnje izvršavati kroz `useRun`, koji javlja ishod i osvežava sve što je na ekranu.
3. Koristiti zajedničke delove: `DataTable`, `FieldForm`, `RowsEditor`, `ActionButton`, `ask` / `confirmAction`, `notifyOk` / `notifyError`, Mantine `Modal`.
4. Test ekrana pisati sa `serve` i `openScreen` iz `src/test/host.tsx`.

Ekran koji se sam osvežava:

- upitima dodati `...LIVE` iz `src/lib/live.ts`;
- to važi za svaki upit ekrana, ne samo za glavni: otvoren železnički nalog čita vagone i obračun posebnim upitom, pa se i on ponavlja dok nalog nije obrađen;
- posle prvog čitanja uvek crtati poslednje podatke (neuspelo osvežavanje ne prazni ekran);
- `FieldForm` na takvom ekranu sam preuzima izmenjen zapis dok korisnik ništa nije menjao; unos u toku ne dira, pa čuvanje posle tuđe izmene vraća 409 – tada formi dati nov `key`, da krene od novih vrednosti (primer: `QueuePage`).

Posle izmene zapisa iz šifarnika (ostrvo, ruka, rezervoar, kompanija...) pozvati `useRefreshLookups()`, inače sledeća izmena nosi staru verziju zapisa.

## Razlike u odnosu na ranije ekrane

Za one koji su radili na ranijim ekranima:

- Pitanja i potvrde su u prozoru aplikacije, umesto `prompt()` i `confirm()` pregledača.
- Odustajanje od pitanja prekida radnju bez poruke o grešci (stari ekran je prikazivao „Otkazano.").
- Kod reklamacije po vagonu odustajanje u bilo kom koraku prekida celu reklamaciju. Na starom ekranu je odustajanje kod komentara ipak upisivalo reklamaciju.
- Otvoren nalog ima svoju adresu (`/nalozi/12`), pa se može osvežiti ili poslati kolegi; izabrana vrsta naloga je u adresi (`?vrsta=`).
- Dugme je zauzeto dok radnja traje, pa se ne može pokrenuti dvaput.
- Ekrani koji se sami osvežavaju ne staju dok je otvoren prozor ili dok korisnik kuca (stari su stajali, jer su pri osvežavanju crtali celu stranu iznova), a staju dok kartica pregledača nije vidljiva.
- Početna strana je Pregled, kao na starim ekranima.
- Na ekranu Zalihe je izabrani rezervoar u adresi (`?rezervoar=`), pa ostaje posle osvežavanja strane.
- Decimalni zarez se prihvata pri unosu količine (stari ekran je tražio tačku).
- Kartica na ekranima Master podaci i Dnevnik je u adresi (`?vrsta=`, `?kategorija=`).
- Tipovi kompanije se biraju iz padajućeg spiska sa oznakama, umesto iz liste sa višestrukim izborom.
- Ekran Korisnici i role ne postoji za korisnika bez tog prava (ni na direktnoj adresi); na starom ekranu se otvarao prazan, sa greškom servisa.
- Na ekranu Tok vozila je izabrana kartica u adresi (`?kartica=`). Uneti PIN ostaje u polju dok se strana osvežava. Vozaču koji nema PIN polje se ne prikazuje.
- Na ekranu Simulator primer naloga iz ERP-a ostaje isti dok se ne pošalje (stari ekran je pri svakom osvežavanju pravio nov), pa se može menjati bez žurbe.
- Tok vozila postoji samo dok su uređaji na terenu u simulaciji; raniji ekran je bio dostupan uvek.
- Meni je gore, u dve grupe; nalog se otvara pored liste; Pregled je tabla sa redom po mestu i ne ispisuje „spremna“ uz ruku.
- Sa Pregleda se nalog otvara klikom na njegov broj.
- Lista naloga i otvoren nalog se osvežavaju sami (nalog dok nije obrađen ili poništen), pa se završeno točenje vidi bez ponovnog otvaranja.
- Otvoren nalog se dugmetom u zaglavlju može raširiti preko liste, zbog širokih tabela vagona i segmenata.
