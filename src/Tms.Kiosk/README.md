# Tms.Kiosk – kiosk za vozače

Ekran na dodir u čekaonici na kom se vozač sam prijavljuje za utovar: kartica vozila, pregled naloga i komora, PIN, redni broj. React 19, TypeScript, Vite; bez biblioteke kontrola (ekran ima desetak svojih, krupnih). Kiosk koristi tri adrese servisa `Tms.Api` i ništa drugo.

Ovo je posebna aplikacija od ekrana operatera (`src/Tms.Web`). Dele izgled (boje, slova) i opis API-ja, a ne kod.

## Komande

| Komanda | Šta radi |
|---|---|
| `npm ci` | zavisnosti, tačno po `package-lock.json` |
| `npm run dev` | razvoj: kiosk na http://localhost:5174/kiosk/, pozivi `/api` se prosleđuju servisu na 5080 (servis mora biti pokrenut) |
| `npm run build` | provera tipova, pa izgradnja u `../Tms.Api/wwwroot/kiosk`; servis ga odatle služi na adresi `/kiosk/` |
| `npm test` | testovi (Vitest, Testing Library) |
| `npm run lint` | provera koda (oxlint) |

Potreban je Node.js 22. Za probu bez ključa uređaja dovoljno je prijaviti se u ekrane operatera u istom pregledaču.

## Raspored

- `src/flow` – tok prijave.
  - `plan.ts` – koraci kroz koje vozač prolazi, redom (izbor naloga, pregled podataka, PIN), i šta svaki upisuje u prijavu.
  - `machine.ts` – tok kao čista funkcija: (stanje, događaj) → novo stanje i radnje. Bez mreže, sata i ekrana, pa se ceo tok proverava testovima bez pregledača.
  - `runner.ts`, `flow.ts` – izvršavanje radnji (poziv servisa, listić) i veza sa ekranom.
- `src/devices` – uređaji iza svojih slojeva: `cardReader.ts` (simulirani čitač i čitač koji se javlja kao tastatura), `ticketPrinter.ts` (štampač listića; danas ne postoji, pa ne radi ništa).
- `src/api` – `client.ts` je jedini ulaz ka servisu; odgovor servisa svodi na razlog po kom kiosk bira ekran (`ApiFailure`), čitajući status i oznake, ne tekst poruke. `types.ts` uzima oblike podataka iz `../Tms.Web/src/api/schema.d.ts`, koji se pravi iz Swagger opisa: kada se API promeni, kiosk se bez usklađivanja ne prevodi. `deviceKey.ts` čuva ključ uređaja.
- `src/i18n` – svi tekstovi (`sr-Latn.ts`) i zapis brojeva. Ekrani nemaju tekst napisan na licu mesta.
- `src/screens` – ekrani. `steps.tsx` su ekrani koraka iz plana, `registry.ts` kaže koji ekran ide uz koji korak, `Screens.tsx` su početni ekran, čekanje, redni broj i poruke, `Setup.tsx` je podešavanje za servisera.
- `src/ui` – okvir ekrana (`Frame`), tastatura za PIN (`Keypad`), cisterna sa komorama (`Tanker`), vreme (`timing.tsx`: prekid napuštene prijave i povratak na početak), teme.
- `src/kiosk.css` – izgled. Mere prate kraću stranu ekrana, pa isti raspored važi za položen i uspravan ekran; boje su promenljive sa vrednošću za svaku temu, iste kao na ekranima operatera.
- `src/App.tsx` – sastavlja sve gore navedeno.

## Kako se kiosk ponaša

- **Nova kartica uvek počinje novu prijavu**, ma gde prethodna stala. Jedino dok se potvrda šalje servisu kartica se ne čita.
- **Prijava ima redni broj** (`seq`) koji samo raste. Odgovor servisa koji stigne kasno (vozač je odustao, očitana je druga kartica) nosi stari broj i odbacuje se.
- **Napušten ekran:** posle `Kiosk:IdleSeconds` bez dodira prijava se prekida; poslednjih desetak sekundi stoji upozorenje sa odbrojavanjem. Redni broj i poruke stoje `Kiosk:ResultSeconds`, pa se kiosk sam vraća na početak.
- **PIN** se unosi na ekranu i ne ispisuje se. Tastatura računara ga unosi samo dok se čitač simulira: pravi čitač i sam „kuca", pa bi kartica prislonjena usred unosa upisala cifre.
- **Čitač koji se javlja kao tastatura** prepoznaje karticu po brzini: niz znakova sa razmakom do 60 ms, završen Enterom (ili Tabom), najmanje četiri znaka. Enter sa čitača se zaustavlja pre ekrana, da ne „pritisne" dugme koje je u tom trenutku označeno. Čitač treba podesiti da posle broja kartice šalje Enter.
- **Servis nije dostupan:** poziv se prekida posle 10 sekundi; dok kiosk čeka karticu, na 20 sekundi proverava servis i to pokaže na početnom ekranu.
- **Servis ne poznaje kiosk** (nema ključa, ključ je povučen): otvara se podešavanje i kartice se ne primaju dok se kiosk ne poveže.

## Bezbednost

- Ključ uređaja treba da ima samo pravo `kiosk`. Takav ključ otvara `/api/kiosk/info`, `/api/kiosk/check-in` i `/api/kiosk/confirm`, i ništa drugo (proverava `tests/Tms.Tests/KioskApiTests.cs`).
- Potvrda uvek nosi karticu; servis potvrđuje samo nalog vozila sa te kartice i to proverava pre PIN-a.
- Ključ se čuva u skladištu pregledača na kiosku (`localStorage`). Ko ima pristup tom računaru može da ga pročita, pa kiosk treba da radi pod nalogom bez drugih prava, u pregledaču zaključanom na ovu adresu (videti `docs/postavljanje-windows.md`). Ključ koji procuri vredi koliko i kiosk: prijava vozila uz karticu.
- Sa ključem kiosk ne šalje kolačić prijave operatera, i kada postoji u istom pregledaču.
- Podešavanje se otvara samo kada servis ne poznaje kiosk, ili adresom `/kiosk/#podesavanje`; pregledač u kiosk režimu nema polje za adresu, pa vozač do njega ne dolazi.

## Dogradnja

**Nov korak u toku** (npr. potvrda bezbednosnog obaveštenja, izbor jezika):

1. U `flow/plan.ts` dodati korak (`id`, kada se odnosi na prijavu, šta odgovor upisuje, kako se briše pri povratku) i staviti ga na mesto u nizu `PLAN`. Ako nosi nov podatak, dodati polje u `Session`.
2. U `screens/steps.tsx` napisati ekran koraka i upisati ga u `screens/registry.ts` pod istim `id`.
3. Tekstove dodati u `i18n/sr-Latn.ts`.

Mašina toka se ne menja: posle svakog odgovora uzima sledeći korak plana koji se odnosi na prijavu, a kada ih više nema šalje potvrdu. Test „plan toka se proširuje bez izmene mašine" u `flow/machine.test.ts` to pokazuje na koraku kog u planu nema.

**Listić sa rednim brojem:** u `devices/ticketPrinter.ts` napisati štampač (štampa iz pregledača ili poziv servisa) i predati ga aplikaciji (`<App printer={...} />`). Tok već traži listić posle svake potvrde.

**Čitač preko automatike (OPC UA):** servis treba da javi kiosku očitanu karticu; u `devices/cardReader.ts` se dodaje čitač istog oblika (`listen`), a u `App.tsx` izbor po vrednosti `Kiosk:CardReader`.

**Drugi jezik:** nov rečnik sa istim ključevima u `i18n/` i unos u `LANGUAGES`; TypeScript javlja ključ koji nedostaje. Razlozi odbijanja naloga danas stižu od servisa kao rečenice na srpskom; za drugi jezik servis treba da ih šalje i kao oznake (kao što već šalje za PIN).

**Položaj u redu i poziv:** nova adresa servisa uz pravo `kiosk` i nov ekran; početni ekran i tok prijave se ne menjaju.
