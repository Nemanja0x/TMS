# Tms.Web – web ekrani za operatere i administratore

React 19, TypeScript, Vite, [Mantine](https://mantine.dev) (kontrole, prozori, obaveštenja), TanStack Query (čitanje podataka), React Router. Ekrani koriste samo `/api` servisa `Tms.Api`.

Ekrani se prenose sa starih (`src/Tms.Api/wwwroot/app.js`) jedan po jedan, **bez promene izgleda i toka rada**. Izgled se menja tek kada svi budu preneti. Kiosk za vozače je posebna aplikacija.

## Komande

| Komanda | Šta radi |
|---|---|
| `npm ci` | zavisnosti, tačno po `package-lock.json` |
| `npm run dev` | razvoj: ekrani na http://localhost:5173/app/, pozivi `/api` se prosleđuju servisu na 5080 (servis mora biti pokrenut) |
| `npm run build` | provera tipova, pa izgradnja u `../Tms.Api/wwwroot/app`; servis ih odatle služi na `/app` |
| `npm test` | testovi (Vitest, Testing Library) |
| `npm run lint` | provera koda (oxlint) |
| `npm run gen:api` | pravi `src/api/schema.d.ts` iz opisa API-ja; servis mora biti pokrenut |

Potreban je Node.js 22.

## Raspored

- `src/api` – `client.ts` je jedini ulaz ka `/api` (kolačić prijave, zaglavlje `X-Tms-Client`, greške kao `ApiError`). `schema.d.ts` se pravi iz Swagger opisa i ne menja se ručno. `types.ts` daje kratka imena tipovima i opisuje odgovore koje Swagger ne opisuje.
- `src/auth` – prijava, obavezna promena lozinke, stanje prijave.
- `src/layout` – okvir: meni, korisnik, režim rada.
- `src/components` – delovi koje koriste svi ekrani: `DataTable`, `FieldForm` (forma iz opisa polja), `RowsEditor` (unos redova), `ActionButton`, `Pill`, `PageState` (učitavanje i greška prvog čitanja), `CommitNumberInput` (broj koji se čuva na kraju unosa).
- `src/lib` – `useRun` (izvrši radnju, javi ishod, osveži podatke), `prompts` (pitanje i potvrda u prozoru aplikacije), `format` (brojevi, vreme, statusi), `lookups` (šifarnici), `live` (osvežavanje na 2 sekunde), `useRunWithOverride` (radnja koju servis može da blokira, uz premošćenje sa razlogom), `notify`.
- `src/test` – okvir za testove ekrana: lažni servis (`serve`) i prikaz ekrana kao da je korisnik prijavljen (`openScreen`).
- `src/pages` – ekrani, folder po ekranu. `pages/master/entities.tsx` opisuje porudžbine i master podatke (kolone, polja forme, početne vrednosti); `EntityView` iz tog opisa pravi tabelu i formu, pa nova vrsta zapisa traži samo nov opis.
- `src/app.css` – raspored i boje preneti iz starog `style.css`.

## Prenos sledećeg ekrana

1. U `src/Tms.Api/wwwroot/app.js` naći `pages.<ime>` i funkcije koje koristi.
2. Napraviti `src/pages/<ime>/` i dodati rutu u `src/App.tsx`.
3. U `src/layout/Shell.tsx` stavci menija dati `to: '/<ime>'`; tada više ne otvara stari ekran.
4. Stare pomoćne funkcije imaju zamenu: `table()` → `DataTable`, `form()` → `FieldForm`, `rowsEditor()` → `RowsEditor`, `run()` → `useRun`, `prompt()` / `confirm()` → `ask` / `confirmAction`, `toast()` → `notifyOk` / `notifyError`, `modal()` → Mantine `Modal`.
5. Podatke čitati kroz `useQuery`. `useRun` posle svake radnje osvežava sve što je na ekranu.
6. Tekstove, redosled kolona i dugmad ostaviti kakvi jesu, pa uporediti stari i novi ekran nad istim podacima.

Ekran koji je na starom frontu imao `live: true` (sam se osvežava):

- upitima dodati `...LIVE` iz `src/lib/live.ts`;
- dok podataka nema prikazati `PageState`, a posle prvog čitanja uvek crtati poslednje podatke (neuspelo osvežavanje ne prazni ekran);
- `FieldForm` na takvom ekranu sam preuzima izmenjen zapis dok korisnik ništa nije menjao; unos u toku ne dira, pa čuvanje posle tuđe izmene vraća 409 – tada formi dati nov `key`, da krene od novih vrednosti (primer: `QueuePage`);
- posle izmene zapisa iz šifarnika (ostrvo, ruka, rezervoar...) pozvati `useRefreshLookups()`, inače sledeća izmena nosi staru verziju zapisa.

## Namerne razlike u odnosu na stare ekrane

- Pitanja i potvrde su u prozoru aplikacije, umesto `prompt()` i `confirm()` pregledača.
- Odustajanje od pitanja prekida radnju bez poruke o grešci (stari ekran je prikazivao „Otkazano.").
- Kod reklamacije po vagonu odustajanje u bilo kom koraku prekida celu reklamaciju. Na starom ekranu je odustajanje kod komentara ipak upisivalo reklamaciju.
- Otvoren nalog ima svoju adresu (`/app/nalozi/12`), pa se može osvežiti ili poslati kolegi; izabrana vrsta naloga je u adresi (`?vrsta=`).
- Dugme je zauzeto dok radnja traje, pa se ne može pokrenuti dvaput.
- Ekrani koji se sami osvežavaju ne staju dok je otvoren prozor ili dok korisnik kuca (stari su stajali, jer su pri osvežavanju crtali celu stranu iznova), a staju dok kartica pregledača nije vidljiva.
- Početna strana je Pregled, kao na starim ekranima.
- Na ekranu Zalihe je izabrani rezervoar u adresi (`?rezervoar=`), pa ostaje posle osvežavanja strane.
- Decimalni zarez se prihvata pri unosu količine (stari ekran je tražio tačku).
- Kartica na ekranima Master podaci i Dnevnik je u adresi (`?vrsta=`, `?kategorija=`).
- Tipovi kompanije se biraju iz padajućeg spiska sa oznakama, umesto iz liste sa višestrukim izborom.
- Ekran Korisnici i role ne postoji za korisnika bez tog prava (ni na direktnoj adresi); na starom ekranu se otvarao prazan, sa greškom servisa.
- Na ekranu Tok vozila je izabrana kartica u adresi (`?kartica=`). Uneti PIN ostaje u polju dok se strana osvežava.
- Na ekranu Simulator primer naloga iz ERP-a ostaje isti dok se ne pošalje (stari ekran je pri svakom osvežavanju pravio nov), pa se može menjati bez žurbe.
