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
- `src/components` – delovi koje koriste svi ekrani: `DataTable`, `FieldForm` (forma iz opisa polja), `RowsEditor` (unos redova), `ActionButton`, `Pill`.
- `src/lib` – `useRun` (izvrši radnju, javi ishod, osveži podatke), `prompts` (pitanje i potvrda u prozoru aplikacije), `format` (brojevi, vreme, statusi), `lookups` (šifarnici), `notify`.
- `src/pages` – ekrani, folder po ekranu.
- `src/app.css` – raspored i boje preneti iz starog `style.css`.

## Prenos sledećeg ekrana

1. U `src/Tms.Api/wwwroot/app.js` naći `pages.<ime>` i funkcije koje koristi.
2. Napraviti `src/pages/<ime>/` i dodati rutu u `src/App.tsx`.
3. U `src/layout/Shell.tsx` stavci menija dati `to: '/<ime>'`; tada više ne otvara stari ekran.
4. Stare pomoćne funkcije imaju zamenu: `table()` → `DataTable`, `form()` → `FieldForm`, `rowsEditor()` → `RowsEditor`, `run()` → `useRun`, `prompt()` / `confirm()` → `ask` / `confirmAction`, `toast()` → `notifyOk` / `notifyError`, `modal()` → Mantine `Modal`.
5. Podatke čitati kroz `useQuery`. `useRun` posle svake radnje osvežava sve što je na ekranu.
6. Tekstove, redosled kolona i dugmad ostaviti kakvi jesu, pa uporediti stari i novi ekran nad istim podacima.

## Namerne razlike u odnosu na stare ekrane

- Pitanja i potvrde su u prozoru aplikacije, umesto `prompt()` i `confirm()` pregledača.
- Odustajanje od pitanja prekida radnju bez poruke o grešci (stari ekran je prikazivao „Otkazano.").
- Kod reklamacije po vagonu odustajanje u bilo kom koraku prekida celu reklamaciju. Na starom ekranu je odustajanje kod komentara ipak upisivalo reklamaciju.
- Otvoren nalog ima svoju adresu (`/app/nalozi/12`), pa se može osvežiti ili poslati kolegi; izabrana vrsta naloga je u adresi (`?vrsta=`).
- Dugme je zauzeto dok radnja traje, pa se ne može pokrenuti dvaput.
