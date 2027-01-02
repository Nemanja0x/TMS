# Tank Management Service (TMS)

Servis za upravljanje terminalom za naftne derivate: nalozi za utovar i istovar autocisterni, red čekanja po ostrvima, zalihe po rezervoarima i poravnanje. Pisan u C# (.NET 10, ASP.NET Core), sa web ekranima za operatera.

Proizvod nije vezan za jednog kupca: naziv terminala, vremenska zona, valuta, jezik dokumenata, kvaliteti, kvote i termini se podešavaju. Ekrani, kiosk, poruke i dokumenti postoje na engleskom (podrazumevano) i srpskom. Implementacija je sopstvena; interfejs, nazivi i tekstovi nisu preuzeti iz drugih proizvoda. Šta je urađeno i šta sledi piše u [docs/plan-proizvoda.md](docs/plan-proizvoda.md).

## Pokretanje

```
cd src/Tms.Web && npm ci && npm run build && cd ../..    # web ekrani (potreban Node.js 22)
cd src/Tms.Kiosk && npm ci && npm run build && cd ../..  # kiosk za vozače
dotnet run --project src/Tms.Api
```

Ekrani su na http://localhost:5080, kiosk za vozače na http://localhost:5080/kiosk/, a opis API-ja (OpenAPI) na http://localhost:5080/swagger. Spisak ruta sa potrebnim pravima: `GET /api/routes` (posle prijave). Bez prva dva reda servis radi, ali ima samo API; adresa ekrana, odnosno kioska, tada ispisuje šta treba pokrenuti.

Bez dodatnih podešavanja servis radi sa skladištem u memoriji, što je dovoljno za isprobavanje. Za rad nad bazom videti odeljak „Skladište podataka".

**Prva prijava:** pri prvom pokretanju pravi se korisnik `admin`. Lozinka se zadaje podešavanjem `Security:InitialAdminPassword` i mora da ispuni pravila za lozinke (videti „Korisnici, role i prava"); ako je prazno, servis je generiše i jednom ispiše u konzoli. Pri prvoj prijavi administrator mora da postavi svoju lozinku; do tada mu je sve ostalo zatvoreno.

**Demo vozači i PIN-ovi** (samo u demo podacima; PIN se na ekranima više ne prikazuje): prvi 1234, drugi 4321, treći 1111 (istekao ADR).

Testovi: `dotnet test`. Tokovi se izvršavaju nad skladištem u memoriji, a nad PostgreSQL-om samo ako je zadata promenljiva okruženja `TMS_TEST_POSTGRES` (npr. `Host=localhost;Username=postgres;Password=...`); bez nje se ti testovi preskaču. Svaki test nad bazom pravi i briše svoju bazu, pa nalog mora imati pravo `CREATEDB`.

Pri prvom pokretanju učitavaju se izmišljen terminal i demo podaci (četiri naloga za utovar, od kojih jedan prelazi kvotu kupca, i jedan prijem FAME). Podaci su na engleskom; `Seed:Language` = `sr` ih pravi na srpskom. Vozač se u čekaonici prijavljuje na **kiosku** (`/kiosk/`, videti „Kiosk za vozače"); u simulaciji se kartica bira na njegovom ekranu. Strana **Tok vozila** zamenjuje čitače kartica na terenu, a ume i ono što radi kiosk, pa se ceo tok može proći bez opreme.

## Režim simulacije i produkcioni režim

Svaka tačka na kojoj servis dodiruje spoljni svet je interfejs (port) u `src/Tms.Application/Ports.cs`. Za svaki port postoje dve implementacije, a izbor je u `appsettings.json`:

```json
"Integration": { "Mode": "Simulation", "Erp": "Production" }
```

`Mode` važi za sve portove, a svaki se može posebno prebaciti, pa se u produkciju prelazi port po port.

| Port | Šta predstavlja | Simulacija | Produkcija |
|---|---|---|---|
| `IPresetController` | računari protoka na rukama | `SimulatedPresetController` | `OpcUaPresetController` – napisan, **proveren samo nad probnim serverom** |
| `ITankGauging` | merenje nivoa (TIS/TGS) | `SimulatedTankGauging` | `OpcUaTankGauging` – isto; i neposredno povezani uređaji (`docs/oprema.md`) |
| `IErpGateway` | knjiženje u SAP | `SimulatedErpGateway` | `SapErpGateway` – **nije napisan** |
| `IFieldDevices` | rampe, semafori, čitači, kamera | `SimulatedFieldDevices` | `OpcUaFieldDevices` – napisan, **proveren samo nad probnim serverom** |
| `IDocumentPrinter` | štampa | `SimulatedDocumentPrinter` | `NetworkDocumentPrinter` – **nije napisan** |
| `IRailScale` | železnička vaga | `SimulatedRailScale` | `OpcUaRailScale` – isto kao ostali OPC UA adapteri (masa se može uneti i ručno) |

Model za pomoćnika (`IAssistantModel`) se bira isto tako (`Integration:Assistant`): `SimulatedAssistantModel` ne zove nikoga, a `AnthropicAssistantModel` je proveren **samo nad lažnim servisom**.

Skladište (`ITmsStore`) se bira nezavisno od režima integracije, podešavanjem `Persistence:Provider`: `Memory` (`InMemoryStore`) ili `Postgres` (`EfStore`).

Adapteri koji nisu napisani su mesta za priključenje: poziv vraća jasnu grešku (HTTP 501), a ne lažni uspeh. Događaji sa opreme (kartice, LPR, merni listići) ulaze kroz `FieldEventService` / `IFieldEvents`, isto u oba režima.

**Uređaji bez sistema automatike.** Računar protoka (AccuLoad III), vage (MT-SICS, Toledo), konzole nivoa (Veeder-Root) i bilo koji Modbus TCP uređaj mogu da se povežu i neposredno, na ekranu `/uredjaji`. Opis i proba bez opreme su u `docs/oprema.md`. Provereno samo nad simulatorima.

**Sistem automatike (OPC UA).** Četiri priključka (računari protoka, rezervoari, uređaji na terenu, vaga) dele jednu OPC UA vezu, koja se otvara čim je bar jedan od njih u produkciji (`Integration:OpcUa:EndpointUrl`). Veza se sama vraća posle prekida, merni listić se potvrđuje automatici tek kada je proknjižen, a kada veze nema ili automatika ne osvežava podatke, servis ne odobrava i ne meri, i to pokaže operateru u gornjoj traci. Adrese signala se zadaju u podešavanjima, pa spisak adresa sa terminala znači popunjavanje mape, ne nov razvoj. Redosled razmene sa računarom protoka je pretpostavljen i nije proveren nad automatikom terminala. Sve je opisano u `docs/opc-ua.md`, zajedno sa spiskom signala za inženjere automatike.

**Proba bez opreme.** `tools/Tms.PlantEmulator` je probni OPC UA server koji glumi automatiku (isti signali, potvrda komande, točenje, listić, kvarovi po komandi): `dotnet run --project tools/Tms.PlantEmulator -- --port 4840`. To je druga vrsta simulacije od one ugrađene u servis: ovde servis radi produkcionim adapterom i pravim protokolom, a simuliran je samo sagovornik.

Bezbednosne blokade utovara (uzemljenje, prepunjavanje, ventili) ostaju u sistemu automatike. Ovaj servis odobrava i evidentira; ne zamenjuje PLC.

## Korisnici, role i prava

- Prijava je korisničkim imenom i lozinkom (kolačić, 10 sati, produžava se radom). Lozinke se čuvaju kao PBKDF2-SHA256 heš; posle 5 neuspelih pokušaja nalog je zaključan 5 minuta.
- **Pravila za lozinke** (`Security:Password`): najmanje 10 znakova (`MinLength`; ne može ispod 8), veliko slovo, malo slovo i cifra (`RequireUppercase`, `RequireLowercase`, `RequireDigit`), po želji i znak koji nije slovo ni cifra (`RequireSymbol`). Lozinka ne sme sadržati korisničko ime, ime ili prezime, ni biti česta lozinka ili njena varijanta (`RejectCommon`; kratka ugrađena lista, ne baza procurelih lozinki). Pravila važe kada se lozinka postavlja ili menja; postojeće lozinke ostaju dok se ne promene. Važeća pravila: `GET /api/auth/password-policy`.
- **Promena pri prvoj prijavi, istek i istorija lozinki** (isti odeljak podešavanja):
  - `ChangeOnFirstLogin` (podrazumevano uključeno): korisnik kome je lozinku postavio neko drugi (nov nalog, reset od strane administratora, početni administrator) mora da je promeni pri prvoj prijavi.
  - `MaxAgeDays` (podrazumevano 90; 0 = ne ističe): posle toliko dana lozinka ističe. `WarnDays` (14) pre isteka korisnik pri prijavi dobija upozorenje.
  - `History` (podrazumevano 5; 0 = bez istorije): nova lozinka ne sme biti trenutna ni jedna od toliko prethodnih. Pamte se samo heševi.
  - Dok mora da promeni lozinku, korisnik može da se prijavi, ali su mu sve rute osim promene lozinke zatvorene (HTTP 403 sa oznakom `PASSWORD_CHANGE_REQUIRED`); ekrani tada sami otvaraju promenu lozinke. Isto važi i kada lozinka istekne ili je administrator promeni dok korisnik radi.
  - Nadogradnja nikoga ne primorava na promenu: postojećim korisnicima rok važenja teče od nadogradnje. Mašinski klijenti sa API ključem nisu obuhvaćeni.
- **Zapis o prijavama i odjavama:** uspešna prijava, odjava, neuspeo pokušaj (sa razlogom) i zaključavanje, sa vremenom, adresom klijenta i pregledačem. Sve vidi ko ima pravo upravljanja korisnicima (`GET /api/sign-ins?userId=&username=&kind=&from=&to=&take=`), a svako svoje (`GET /api/auth/sign-ins`). Istek sesije bez odjave se ne beleži. Rok čuvanja: `Security:SignInRetentionDays` (podrazumevano 0 = trajno).
- **PIN vozača** se čuva samo kao heš (isti postupak kao za lozinke) i API ga ne vraća; vidi se samo da li je postavljen (`hasPin`). Može se zameniti ili ukloniti (polja `pin` i `clearPin` pri izmeni osobe), ne i pročitati. PIN ima 4 do 8 cifara. Heš štiti od slučajnog uvida kroz API, bazu i rezervne kopije; kratak PIN se uz pristup bazi i dalje može pogoditi probanjem.
- **Pogrešni PIN-ovi u čekaonici** (`Security:Pin`): posle 5 uzastopnih pogrešnih unosa (`MaxAttempts`; 0 = bez ograničenja) PIN tog vozača je blokiran 5 minuta (`LockMinutes`). Tokom blokade ne prolazi ni ispravan PIN. Blokada ističe sama, a dispečer je može skinuti i ranije (`POST /api/persons/{id}/pin/unlock`, pravo upravljanja redom čekanja; na ekranu dugme „Odblokiraj PIN" u tabeli osoblja). Brojač i blokada se čuvaju uz osobu, pa važe i posle ponovnog pokretanja servisa; nov PIN ih poništava. Ako blokadu sme da skine samo dispečer, `LockMinutes` treba postaviti na veliku vrednost.
- Čitanje je dozvoljeno svakom prijavljenom korisniku; svaka izmena traži određeno pravo. Role su skup prava i menjaju se na strani „Korisnici i role". Početne role: Administrator, Vođa smene, Dispečer, Operater skladišta, Pregled.
- Premošćenje blokada (prijem uz otpremu iz istog rezervoara, oslobađanje ostrva pre signala, daljinsko otvaranje rampe) je posebno pravo.
- Mašinski klijenti (uređaji, ERP, kiosk) se predstavljaju zaglavljem `X-Api-Key`; ključevi i njihova prava su u `Security:ApiKeys`.
- **Ključ kioska za vozače** ima samo pravo `kiosk`. To pravo je usko: ključ koji ima samo njega otvara tri adrese (`/api/kiosk/info`, `/api/kiosk/check-in`, `/api/kiosk/confirm`) i nijednu drugu, pa ni čitanja koja su otvorena svakom prijavljenom korisniku. Potvrdu naloga servis od kioska prima samo uz karticu vozila kome nalog pripada, i to proverava pre PIN-a: ko ima ključ kioska, bez kartice ne može ni da pogađa PIN, ni da blokira PIN nekog vozača. Pravo `devices` (strana Tok vozila, uređaji na terenu) i dalje otvara iste tri adrese.
- U produkciji servis mora iza HTTPS-a; kolačić je vezan za šemu zahteva. Kada HTTPS prima posrednik na istoj mašini (IIS, nginx), servis od njega preuzima šemu i adresu klijenta (zaglavlja `X-Forwarded-Proto` i `X-Forwarded-For`); od drugih pošiljalaca se ta zaglavlja ne prihvataju.

## Istorija izmena, verzije zapisa i merenja rezervoara

**Istorija izmena** (3.11.1). Svaka izmena koju napravi korisnik ostavlja zapis: ko, kada, koji zapis i, za svako promenjeno polje, stara i nova vrednost.

- Obuhvaćeno: master podaci i oprema, porudžbine, nalozi (kreiranje, izmena, brisanje, ručna promena statusa), korisnici i uloge, podešavanja reda, sublot-ovi (aktivan, zatvaranje) i transferi. Izmena recepture proizvoda se vidi kao promena njegovih komponenti.
- Nije obuhvaćeno: promene koje sistem pravi u toku rada (točenje, statusi, zalihe). Njih prate dnevnik i transakcije.
- Pregled: `GET /api/audit?entityType=Product&entityId=3&userId=&from=&to=&take=`, najnovije prvo. `entityType` je naziv vrste zapisa: Company, Material, Product, Person, TransportUnit, Vehicle, Consist, Tank, Bay, Arm, Order, Shipment, Sublot, TankTransfer, QueueSettings, User, Role.
- Izmene korisnika i uloga vidi samo ko ima pravo upravljanja korisnicima. PIN vozača i lozinka se ne upisuju; beleži se samo da su promenjeni.
- Kada se u listi (komponente, komore, segmenti) promeni broj stavki, beleži se cela lista pre i posle; inače polje po polje.

**Verzije zapisa** (zaštita od istovremene izmene). Svaki zapis nosi `version`: 1 pri dodavanju, uvećava se pri svakoj izmeni, bilo kroz formu, bilo kroz radnju (blokada vozila, promena statusa).

- Uz izmenu (`PUT`) klijent vraća verziju koju je pročitao. Ako je zapis u međuvremenu promenjen, izmena se odbija (HTTP 409) i ništa se ne menja; korisnik učita zapis ponovo i ponovi izmenu. Bez verzije se izmena odbija (HTTP 400).
- Odgovor na svaku izmenu nosi novu verziju, pa se ista forma može sačuvati više puta zaredom.
- Polja koja sistem sam održava (brojač reda čekanja, vreme poslednje prijave) ne menjaju verziju, da ne obaraju formu koju korisnik upravo popunjava.
- Nad PostgreSQL-om je verzija i uslov izmene u samoj bazi: red koji je promenio drugi proces ili ručna izmena u bazi se ne prepisuje, nego se operacija prekida.

**Merenja rezervoara kroz vreme.** Uz izmereno stanje (nivo, temperatura, gustina, zapremina) čuva se i knjiženo, pa se razlika može pratiti unazad.

- Periodično: svi rezervoari na okrugla vremena, podrazumevano na 15 minuta (`Tms:TankSnapshotIntervalMinutes`; 0 isključuje). Po pokretanju se snima odmah ako je poslednje merenje starije od jednog razmaka.
- Uz operacije: početne i završne mere istovara, transfera i prijema aditiva, sa oznakom naloga.
- Ručno: `POST /api/stock/snapshots` (svi rezervoari, npr. na kraju smene) i `POST /api/tanks/{id}/snapshots`.
- Pregled: `GET /api/tanks/{id}/snapshots?from=&to=&source=&take=`; stanje svih rezervoara u zadatom trenutku: `GET /api/stock/snapshots?at=`.
- Rok čuvanja: `Tms:TankSnapshotRetentionDays` (podrazumevano 0 = trajno). Brišu se samo periodična merenja; merenja uz operacije i ručna ostaju.
- Ako merni sistem ne odgovara, periodično snimanje se preskače, a greška se u dnevnik upisuje jednom, ne na svaki razmak.

Ekrani za istoriju izmena i merenja rezervoara nisu napravljeni; podaci su dostupni preko API-ja (i strane `/swagger`).

## Struktura

- `Tms.Domain` – entiteti i čista pravila (bez zavisnosti): sastav proizvoda, statusi naloga, kontrolni segmenti i raspodela količine, izbor sublot-a, dodela ostrva.
- `Tms.Application` – servisi (nalozi, red čekanja, utovar, prijem, povraćaj, zalihe, dokumenti, ERP) i portovi.
- `Tms.Infrastructure` – skladišta (memorija, PostgreSQL preko EF Core-a sa migracijama), simulirano postrojenje, produkcioni adapteri, početni podaci.
- `Tms.Api` – HTTP API i Swagger. Služi i web ekrane, iz foldera `wwwroot` u koji ih gradi `Tms.Web`.
- `Tms.Web` – web ekrani: React, TypeScript, Vite, Mantine. Koriste samo `/api`. Videti „Web ekrani".
- `Tms.Kiosk` – kiosk za vozače: posebna aplikacija (React, TypeScript, Vite), gradi se u `wwwroot/kiosk`. Videti „Kiosk za vozače".
- `tools/Tms.PlantEmulator` – probni OPC UA server za probu veze sa automatikom bez opreme; nije deo paketa servisa.
- `tests/Tms.Tests` – xUnit: pravila domena, korisnici i celi tokovi nad simuliranom opremom, isti testovi nad oba skladišta; OPC UA veza i adapteri nad probnim serverom.
- `.github/workflows/ci.yml` – automatska provera pri svakom slanju koda: Linux sa PostgreSQL-om i Windows.
- `scripts/`, `docs/postavljanje-windows.md` – pravljenje paketa, registracija Windows servisa, provera instalacije (`Test-TmsService.ps1`) i uputstvo za postavljanje.

## Web ekrani

Ekrani za operatere i administratore su u `src/Tms.Web` (React). Tok rada je prenet sa ranijih ekrana u običnom JavaScript-u, koji su uklonjeni; izgled je nov. Kiosk za vozače je posebna aplikacija (videti „Kiosk za vozače").

- Ekrani: Pregled pretakališta, Nalozi, Red čekanja, Termini, Monitor za vozače, Zalihe i poravnanje, Kvalitet robe, Roba po vlasniku, Porudžbine, Zahtevi za utovar, Kvote i kredit, Obračun usluga (uz pravo naplate), Izveštaji, Master podaci, Dnevnik, Istorija izmena, Podešavanja terminala (uz pravo na matične podatke), Korisnici i role (samo uz pravo upravljanja korisnicima).
- Probni alati postoje samo u simulaciji: **Simulator** dok je bar jedan priključak simuliran, **Tok vozila** dok su simulirani uređaji na terenu (`FieldDevices`). Sa pravim uređajima Tok vozila ne postoji, jer bi ručno slao njihove događaje pravom sistemu.
- Meni je u gornjoj traci: dnevni rad je uvek vidljiv, a ostalo je u grupama **Roba** (Zalihe i poravnanje, Roba po vlasniku, Kvalitet robe, Porudžbine, Zahtevi za utovar, Kvote i kredit, Obračun usluga, Izveštaji) i **Sistem** (Master podaci, Simulator, Dnevnik, Istorija izmena, Podešavanja terminala, Korisnici i role). Lozinka i odjava su pod imenom korisnika.
- **Jezik** (engleski ili srpski) bira se pri prijavi i pod imenom korisnika; pamti se u pregledaču. U kodu je tekst na srpskom i on je ključ: `t('Nalog')`, a engleski je u `src/i18n`. Poruke servisa se prevode po zaglavlju `Accept-Language` (`src/Tms.Application/Localization`). Testovi padaju ako nekom tekstu nedostaje prevod.
- **Dve teme**, svetla i tamna, biraju se prekidačem u gornjoj traci. Izbor se pamti u pregledaču (po računaru i pregledaču, ne po korisniku). Monitor za vozače je taman u obe teme.
- Pregled pretakališta je tabla sa redom po mestu. Uz ruku se ispisuje samo ono što odstupa (isključena) ili se dešava (točenje, komora koja po planu sledi); uobičajeno stanje se ne ispisuje. Pored table su vozila koja čekaju poziv i vozila koja su pozvana ili na ostrvima.
- Na ekranu Nalozi se izabrani nalog otvara pored liste, a ne preko nje; može se raširiti preko liste. Lista i otvoren nalog se osvežavaju sami.
- Slova (Manrope) se isporučuju uz ekrane, pa izgled ne zavisi od pristupa internetu.
- Servis ih služi sa svoje adrese (`/`). Sačuvane adrese ranijih ekrana (`/#nalozi`) i privremene adrese `/app/...` vode na iste ekrane.

Rad na ekranima (potreban Node.js 22):

```
dotnet run --project src/Tms.Api      # servis na http://localhost:5080
cd src/Tms.Web
npm ci
npm run dev                           # ekrani na http://localhost:5173, pozivi /api idu servisu
```

Ostale komande u `src/Tms.Web`: `npm run build` (provera tipova i izgradnja u `src/Tms.Api/wwwroot`, odakle ih servis služi), `npm test`, `npm run lint`, `npm run gen:api`. Detalji i uputstvo za dodavanje ekrana su u `src/Tms.Web/README.md`.

Tipovi podataka u ekranima se prave iz opisa API-ja (`/swagger/v1/swagger.json`) i čuvaju u `src/Tms.Web/src/api/schema.d.ts`. Posle izmene API-ja pokrenuti `npm run gen:api` uz pokrenut servis; automatska provera na GitHub-u pada ako se to preskoči.

## Šta je pokriveno (poglavlja Funkcionalnog opisa)

- **3.2 Master podaci**: kompanije, materijali, proizvodi sa sastavom, osoblje, transportne jedinice sa komorama, vozila; ADR, blokiranje, kartice.
- **3.3 Porudžbine**: prodajne i kupovne, ugovorne, VIP/avansne.
- **3.3.3 Transfer iz rezervoara u rezervoar**: Start/Stop sa merenjima oba rezervoara ili ručni unos; skida se sa izvornog sublot-a, nastaje novi u odredišnom.
- **3.4 Nalozi**: utovar autocisterni, prijem autocisternama, povraćaj robe; statusi i ručne promene statusa; ručni unos i poništavanje transakcije.
- **3.5 Oprema**: ostrva, utakačke ruke, rezervoari, dodela rezervoara rukama (3.11.6).
- **3.7.1 Tok rada kamiona**: čekaonica (kartica + PIN, provere), poziv, ulazna rampa (LPR ili kartica), ostrvo, točenje po komorama, otpremnica i prateći dokumenti, slanje u ERP, izlaz; istovar derivata i biokomponenti; povraćaj (baždarenje i povraćaj utovarene robe).
- **3.7.2 Tok rada vagon cisterni i Dodatak A 5.2**: kompozicije i vagoni; utovar vagon po vagon (tara, pozicija, točenje, bruto); istovar cele kompozicije preko zbirnog segmenta (bruto, istovar, tara); obračun po železničkoj vagi uz kontrolno merilo i mere rezervoara; reklamacija po vagonu; zapisnik sa sva tri merenja; svaki vagon je zaseban sublot.
- **3.8 Zalihe**: sublot-ovi, knjiženje otpreme po najstarijem aktivnom sublot-u, transakcije bez sublot-a i ručna dodela, zatvaranje, poravnanje gubitka i dobitka.
- **3.9 Red čekanja**: automatska dodela ostrva i ruku, prioritet kompanija, prag, rok za javljanje, ručno upravljanje, monitor za vozače.
- **3.11.1 Evidencija aktivnosti**: istorija izmena po vrsti zapisa, zapisu, korisniku i vremenu (preko API-ja; bez ekrana i bez uporednog izveštaja).
- **Dodatak A**: 5.1 kontrolni segment za više naloga u istoj komori, 5.3 izbor signala za poziv sledećeg vozila, 5.4 raspodela segmenata na više ruku.
- **Prijem aditiva iz IBC kontejnera** (procedura Aditiviranje, koraci 01–02) i utrošak aditiva u poruci o otpremi.
- **Poređenje sa deklarisanim** pri prijemu (izveštaj „Obračun zaprimljene količine"): merni skid i vaga u odnosu na deklarisano, dozvoljeno odstupanje.
- **Blokade**: pogrešan rezervoar za vrstu robe (bez premošćenja); istovremeni prijem i otprema iz istog rezervoara (premošćenje uz razlog, beleži se u dnevnik).

## Kiosk za vozače

Kiosk je ekran na dodir u čekaonici, na kom se vozač sam prijavljuje za utovar. Posebna je aplikacija (`src/Tms.Kiosk`), a služi je isti servis, na adresi `/kiosk/`.

Šta vozač radi:

1. Prisloni karticu vozila na čitač.
2. Vidi svoj nalog: vozilo, vozača, komore sa proizvodom i količinom, kupce i mesta isporuke. Ako za vozilo čeka više naloga, prvo bira nalog.
3. Potvrdi da su podaci tačni i unese PIN na ekranu (vozač koji nema PIN ga ne unosi).
4. Dobije redni broj; ako je vozilo odmah pozvano, i ostrvo na koje ide.

Kada nešto nije u redu (istekao ADR, blokirano vozilo, nepoznata kartica, blokiran PIN), vozač vidi razlog i uputstvo da se javi dispečeru. Kiosk ne nudi premošćenje: to ostaje dispečeru.

- **Podešavanja** su u servisu, odeljak `Kiosk`: `TerminalName` (naziv u zaglavlju), `CardReader` (`Auto`, `Keyboard` ili `Simulation`), `IdleSeconds` (posle koliko sekundi bez dodira se prijava prekida; podrazumevano 60) i `ResultSeconds` (koliko stoji redni broj ili poruka; podrazumevano 20). Kiosk ih čita od servisa, pa se na samom uređaju unosi samo ključ.
- **Čitač kartica** je iza svog sloja. `Keyboard` je čitač koji se računaru kioska javlja kao tastatura (otkuca serijski broj kartice i Enter). `Simulation` karticu bira na ekranu; spisak kartica servis daje samo takvom kiosku. `Auto` znači simulaciju dok se uređaji na terenu simuliraju (`Integration:FieldDevices`), inače čitač. Čitač vezan na automatiku (OPC UA) još ne postoji; dodaje se kao treći čitač, bez izmene ostatka kioska.
- **Ključ uređaja:** kiosk se servisu javlja ključem iz `Security:ApiKeys` koji ima samo pravo `kiosk` (videti „Korisnici, role i prava"). Unosi se jednom, na ekranu za podešavanje koji se otvara sam dok servis ne poznaje kiosk, ili adresom `/kiosk/#podesavanje`. Čuva se u pregledaču kioska i posle unosa se ne prikazuje. Bez ključa kiosk radi pod prijavom operatera iz istog pregledača, što je zgodno za probu.
- **Privatnost na javnom ekranu:** PIN se ne ispisuje, posle zadatog vremena bez dodira prijava se prekida i podaci vozača nestaju sa ekrana, a nova kartica uvek počinje novu prijavu.
- **Kada servis nije dostupan,** kiosk to pokaže dok čeka karticu i sam se oporavi kada se servis vrati.
- Dve teme (svetla je podrazumevana), položen i uspravan ekran. Slova se isporučuju uz kiosk.

Obim je namerno uzak (prijava). Tok je napisan kao plan koraka, tekstovi su u rečniku, a čitač i štampač listića su iza svojih slojeva, pa se širi obim dograđuje bez prepravke postojećeg: izbor jezika i potvrda bezbednosnog obaveštenja su novi koraci u planu, listić je nov štampač, a položaj u redu je nov ekran. Uputstvo je u `src/Tms.Kiosk/README.md`.

Rad na kiosku (potreban Node.js 22): `npm run dev` u `src/Tms.Kiosk` (kiosk na http://localhost:5174/kiosk/, pozivi `/api` idu servisu), `npm run build`, `npm test`, `npm run lint`.

## Pretpostavke koje treba potvrditi

1. **Raspored proizvoda po rukama i materijala po rezervoarima** u početnim podacima je pretpostavljen; tabela u dokumentu nije čitljiva do kraja.
2. **Prioritet u redu** se uzima kao najviši prioritet među prevoznikom i kupcima na nalogu.
3. **Prijem**: sublot se pravi sa količinom sa merila; izbor „deklarisano / reklamacija" određuje samo količinu koja ide u ERP.
4. **Povraćaj sa stornom** pravi novi sublot u prijemnom rezervoaru, umesto da vraća količinu u izvorne sublot-ove.
5. **Ako su svi nalozi u komori VIP**, razlika u količini ide na poslednji od njih (dokument taj slučaj ne opisuje).
6. **Dodatak na deklarisanu količinu pri istovaru** je 10 % za autocisterne, vagone i povraćaj (uputstvo za vagon pretakalište navodi „inicijalno 10 %", procedura povraćaja 10 %); podesivo u `Tms` podešavanjima.
8. **Železnica – zalihe**: na stanje ide zapremina izračunata iz neto mase po vagi i gustine (laboratorijska ako je uneta, inače deklarisana, odnosno iz master podataka kod utovara). Merilo i rezervoar su kontrolni.
9. **Železnica – pozicije**: kolosek 1 ima 5 mesta, kolosek 2 ima 7 (korisničko uputstvo iz 2025); Funkcionalni opis navodi 6 + 6. Podesivo (`RailTrackPlaces`).
10. **Jedinice železničkog transporta** su u istoj tabeli kao drumske (vrsta Lokomotiva / Vagon cisterna).
11. **Dozvoljeno odstupanje pri prijemu** je 0,15 %, izvedeno iz primera izveštaja u skeniranoj proceduri; podesivo (`AllowedDeviationPercent`).
7. **Format poruka prema SAP-u i iz njega** je privremen; dokument „SAP i TMS interfejsi" nije bio dostupan.

## Šta nije urađeno

- Produkcioni adapteri za SAP i štampu – videti tabelu portova. OPC UA adapteri su napisani, ali nisu provereni nad automatikom terminala: adrese signala i redosled razmene sa računarom protoka čekaju spisak adresa (videti `docs/opc-ua.md`, „Poznata ograničenja”).
- Pomoćnik nije isproban sa pravim AI modelom; tačnost čitanja stvarnih papira nije merena.
- Kiosk za vozače: širi obim (bezbednosno obaveštenje, položaj u redu i poziv, listić, preuzimanje dokumenata), čitač kartica preko automatike. Kiosk je proveren u pregledaču Chrome sa simuliranim čitačem i sa čitačem oponašanim brzim kucanjem; nije proveren na stvarnom uređaju sa ekranom na dodir i pravim čitačem.
- Bezbednost: ograničenje broja pokušaja prijave po adresi (sada samo po korisničkom imenu).
- Instalacija na Windows Serveru po `docs/postavljanje-windows.md` nije isprobana na stvarnoj mašini.
- Web ekrani su provereni u pregledaču Chrome, na širini 1280 i 1600, u režimu simulacije; ne i u drugim pregledačima, na malim ekranima ni u režimu produkcije.
- Železnica: prijem železničkih naloga iz ERP-a, slanje rasporeda vagona po mestima u sistem automatike, prijava operatera karticom na terminalu kod vage. ARC kod.
- Automatski e-mail, prijava operatera karticom (5.5), spisak prava iz originala (slika 3-98 nije čitljiva, pa su prava definisana po radnjama).
- Rezervni server nije isproban na dva prava servera. Migracije su isprobane nad praznom bazom PostgreSQL (GitHub), ne nad bazom sa podacima iz ranije verzije.
- Pregled izmena receptura unazad postoji kao istorija izmena proizvoda, bez posebnog ekrana.
- Skenirane „Procedure rada" su pročitane prepoznavanjem teksta i upoređene sa poglavljem 3.7; nalazi su u `docs/poredjenje-sa-procedurama.md`. Nije svaka strana pregledana ručno.

## Više vlasnika, naplata usluga i portal

- **Zajednički rezervoar** prima robu više vlasnika. Otprema skida robu onoga čija je porudžbina („Vlasnik robe“); bez dovoljno zalihe vlasnika nalog ne ulazi u red, osim uz izuzetak sa razlogom. Prenos vlasništva menja čija je roba, a ne gde je. Razlika merenja deli se na vlasnike srazmerno zalihi.
- **Obračun usluga** se pravi po ugovoru, za ceo mesec: pretovar, prijem, skladištenje, aditiviranje, aditiv terminala, zadržavanje, prenos vlasništva, mesečna naknada i razlika do ugovorenog prometa. Izdat obračun se ne menja, samo poništava uz razlog. Excel sadrži prilog sa pojedinačnim zapisima. Ovo je osnova za fakturu, a ne poreska faktura.
- **Portal** koristi isti program. Korisnik kome je upisana kompanija vidi samo portal i samo podatke te kompanije, bez obzira na ulogu: stanje i promet, porudžbine, utovare, dokumente, termine, vozila i vozače, kvote i obračune. Zahtev za utovar postaje porudžbina tek kada ga terminal prihvati.
- **Aditiv kupca**: pri prijemu aditiva se upisuje vlasnik; aditiv kupca se troši samo za njegovu robu i ne naplaćuje mu se.

## Dnevni bilans i merila

- **Zaključivanje dana.** Pola sata posle ponoći (po satu terminala) servis za svaki rezervoar poredi izmereno sa prometom i čuva rezultat (`DailyBalance`). Posle zastoja nadoknađuje najviše 31 dan. Razlika preko dozvoljene ide u dnevnik i čeka da neko upiše uzrok; pregledan dan se više ne menja.
- **Dozvoljena razlika** je stalan broj litara i procenat prometa. Važi najuže pravilo: za rezervoar, za robu, opšte. Bez pravila: 300 L i 0,2 %.
- **Uzroci.** Razlika se deli na grešku merila, prijem, prepumpavanje, robu koja je prošla a nije proknjižena, očekivano isparenje i ostatak bez objašnjenja. Zbir uzroka je uvek jednak razlici.
- **Obrazac kroz dane** traži se od sedmog dana: da li razlika raste sa prometom jednog merila, sa prijemom, sa temperaturom ili je svakog dana ista.
- **Zapremina rezervoara.** Podrazumeva se da je merač već svodi na 15 °C. Ako je ne svodi, `Tms:TankVolumeObserved=true` uključuje približno svođenje, samo za bilans.
- **Merila.** Baždarenje računa faktor iz probnih točenja i menja ga u servisu; u računar protoka ga upisuje ovlašćeno lice. Merilo može da zaustavi točenje kada mu rok prođe (`BlockWhenExpired`, podrazumevano isključeno).

## Obaveštenja, štampa i uvoz

- **Obaveštenja.** Ko šta dobija zadaje se na ekranu „Obaveštenja i štampa": događaj, način (webhook ili e-pošta), adresa i, po želji, kompanija čiji se podaci šalju. Poruka se upiše u istoj transakciji, a šalje se posle nje; neuspelo slanje se ponavlja.
- **Webhook** ide samo na https adrese (`Webhook:AllowHttp` je za probu). Potpis je HMAC-SHA256 nad vremenom i telom poruke, u zaglavlju `X-Tms-Signature`; `X-Tms-Delivery` je isti pri ponavljanju.
- **E-pošta**: `Email:Host`, `Port`, `StartTls`, `From`, `Username`, `Password`. Lozinka ide u promenljivu okruženja, ne u fajl.
- **Štampa**: štampači se upisuju na istom ekranu (`ipp://`, `ipps://` ili `tcp://` za štampač koji sam čita PDF).
- **Uvoz iz tabele** prvo pokaže šta je novo, šta se menja i gde su greške, pa upisuje sve ili ništa.
- **Prijava karticom** se uključuje sa `Security:SignIn:CardEnabled`. PIN se traži dok se izričito ne isključi.

U simulaciji se ništa ne šalje van servisa. Pravi štampač, server za poštu i čitač kartica nisu isprobani.

## Železnica, pristan i cevovod

- **Raspored vagona** (`/vagoni`): mesta po kolosecima iz `Tms:RailTrackPlaces`. Servis predlaže raspored redom kojim vagoni stoje u kompoziciji.
- **Nalozi za vagone iz ERP-a**: `POST /api/erp/rail-orders`. Vagoni i lokomotiva moraju biti upisani u TMS-u; kompozicija i porudžbina se prave po potrebi.
- **Pristan** (`/pristan`): brodovi, vezovi, kontrolne liste i pristajanja. Tekst kontrolne liste unosi terminal; uz program ne stiže nijedna gotova lista iz zaštićenog vodiča.
- **Vreme stajanja** teče od vezivanja ili od isteka roka po obaveštenju o spremnosti, šta pre nastupi. Zastoj ulazi u vreme onoliko koliko piše u ugovoru. Posle isteka se, ako je tako ugovoreno, odbija samo zastoj broda.
- **Cevovod** (`/cevovod`): serije redom kojim stižu. Mešavina se prima u rezervoar sa drugom robom i vodi se kao njegova roba.
- **Dozvoljene razlike**: za brod `Tms:BulkDeviationPercent`, za cevovod na samom cevovodu.
- **Pravo**: `bulk.operate`. Količina se knjiži na kraju pretovara; do tada se na bilansu vidi kao neproknjižena.

## Propisi: dozvole, akciza i poreklo biogoriva

- **Dozvole i obuke** (`/dozvole`): terminal upiše šta traži od vozača, vozila i prevoznika, za koju robu i da li je obavezno. Bez obavezne dozvole nalog ne ulazi u red; proverava se pri prijavi i pri dodavanju u red, ne i ponovo na rampi. Prevoznik svoje rokove vidi na portalu.
- **Pregled cisterne** po kontrolnoj listi (namena „cisterna", ekran Pristan) traži se pre pretakanja ako je uključen u Podešavanjima terminala. Ručni unos merenja ga ne traži.
- **Akciza** (`/akciza`): porudžbina „u odloženom plaćanju akcize" daje dokument čim se roba utovari ili primi. Oznaku daje nadležni organ; veza sa tim sistemom ide iza porta `IExciseGateway`, a produkcioni adapter nije napisan (501), pa se oznaka upisuje ručno.
- **Paket zemlje** određuje oblik oznake, jedinicu prijave i rok za izveštaj o prijemu u radnim danima (bez praznika). Stope i poreske oznake nisu u programu. Pre upotrebe paket treba da potvrdi carinski savetnik.
- **Poreklo biogoriva** (`/biogorivo`): udeo biogoriva se upisuje na materijalu. Potvrda kupcu ne može biti veća od isporučenog ni od primljenih potvrda istog vlasnika; troše se najstarije. Ušteda emisije se računa prema 94 g CO2eq/MJ.
- **Pravo**: `compliance.manage`.

## Rad bez prekida

Ekran `/neprekidnost`, postavljanje u `docs/postavljanje-windows.md`, odeljak „Rezervni server".

- **Rezervni server** (`Availability`): oba servera imaju istu bazu i različit `Name`. Radi onaj koji drži zakup (`LeaseSeconds`, podrazumevano 15 s); drugi na svaki zahtev odgovara sa 503 i oznakom `STANDBY`, a `/health` vraća 200 samo na serveru koji radi. Server koji ne uspe da produži zakup sam staje pre njegovog isteka, a baza odbija transakcije iz prethodne smene, pa dva servera ne mogu da knjiže u isto vreme.
- **Rad po papiru**: spisak otvorenih naloga se štampa sa ekrana ili ga servis upisuje u `Availability:OutageFolder` na `OutageMinutes`. Naknadni unos knjiži utovar u vreme sa listića i zatvara komore sa unetom količinom. Ne proverava da li se smelo točiti, jer je roba otišla; nalazi ostaju uz unos. Važi za utovar kamiona.
- **Centar** (`Center`): isti program postavljen kao centar prima promet i stanje terminala. Terminal se javlja ključem sa pravom `center.node`, čiji je naziv oznaka terminala; taj ključ ne vidi ništa drugo. Nalog se šalje sa `POST /api/center/orders/{terminal}`, u obliku naloga iz ERP-a.
- **Sastavni delovi**: `scripts/New-Sbom.ps1` pravi spisak paketa sa licencama; objava ga stavlja u paket i prekida se ako naiđe na GPL. Bezbednost je opisana u `docs/bezbednost.md`.

## Pomoćnik

Ekran `/pomocnik` (pravo `assistant.use`), spisak „Traži pažnju" na Pregledu, predlog redosleda na Redu čekanja i dugme „Objasni razliku" u bilansu.

- **Uključivanje**: `Integration:Assistant` na `Production` i ključ u `Assistant:ApiKey`. Dok toga nema, pomoćnik radi po pravilima i ništa ne izlazi iz mreže.
- **Podešavanja** (`Assistant`): `Model`, `Url` (drugi servis istog oblika, prazno = Anthropic), `DailyTokenLimit` (dnevna granica, 0 = bez granice), `MaxRounds`, `TimeoutSeconds`, `DailyAt` (vreme dnevnog pregleda po satu terminala), `KeepDays` (koliko se čuvaju zadaci i papiri, 0 = trajno) i `SendNames`.
- **Model**: podrazumevani `claude-opus-5-6` traži da Anthropic čuva podatke 30 dana; firma koja ima ugovor bez čuvanja podataka upisuje `claude-opus-5-5`. Kada model odbije zahtev, servis Anthropic ga sam prosleđuje drugom svom modelu.
- **Predlog nije upis**: prihvatanje traži isto pravo i prolazi iste provere kao ručni unos. Predlog koji je zastareo ne može da se prihvati.
- Kako AI vidi podatke i šta izlazi iz mreže piše u `docs/bezbednost.md`.

## Kvalitet, kvote, termini i izveštaji

- **Kvalitet robe.** Rezervoaru se može uključiti „Utovar tek kada je kvalitet robe odobren". Tada se iz njega ne toči dok uzorak nije odobren, ni posle prijema nove robe, ni posle isteka roka. Odbijena roba zaustavlja utovar i kada rezervoar odobrenje ne traži. Odobrenje van granica traži pravo premošćenja i razlog. Granice unosi korisnik; program ih ne propisuje.
- **Fajlovi** (PDF, PNG, JPEG do 10 MB) stoje uz rezervoar, robu ili ispitivanje. Oni sa oznakom „ide uz otpremu" dodaju se dokumentima svakog naloga koji je točen iz tog rezervoara.
- **Kvote i kredit** se proveravaju pre ulaska u red i računaju utovareno i rezervisano. Prekoračenje dozvoljava samo korisnik sa pravom `credit.manage`, uz razlog, i samo za iznos koji je tada video. Na kiosku vozač dobija opštu poruku, bez podataka o kupcu. Dugovanje šalje ERP (`POST /api/erp/credit`) ili se unosi ručno. Cena se unosi na porudžbini; bez nje provera kredita samo upozorava.
- **Termini** nastaju po rasporedu, po satu terminala. Može se tražiti da vozilo ima termin (Podešavanja terminala).
- **Izveštaji**: 21 izveštaja, na ekranu i u Excelu.

## Planiranje, nadzor, održavanje, mešanje, vozač, više terminala i obuka

Dodato u krugovima 10–17. Uputstvo i ograničenja svake funkcije su u njenom dokumentu:

- elektronske otpremnice i opasna roba: `docs/otpremnice.md`
- nadzor rezervoara i alarmi: `docs/nadzor-rezervoara.md`
- prognoza i planiranje: `docs/planiranje.md`
- strana za vozača, raspored po komorama i rad bez posade: `docs/vozac-i-rad-bez-posade.md`
- održavanje opreme i dozvole za rad: `docs/odrzavanje.md`
- mešanje, kvalitet i promena robe u rezervoaru: `docs/mesanje.md`
- više terminala, druga potvrda, prijava nalogom firme i odobrenja: `docs/vise-terminala-i-bezbednost.md`
- postavljanje, uvoz iz tabela, vežbe i uputstva: `docs/postavljanje-i-obuka.md`

Podrazumevano su isključeni: čekanje otpremnice na izlazu, zabrana točenja zbog kritičnog alarma, rad bez posade, provera prethodnog tereta, druga potvrda, prijava nalogom firme i odobrenje drugog lica. Posle nadogradnje nova prava ima samo administrator, pa ih treba dodeliti ulogama; na novoj instalaciji su raspoređena.

Sve je provereno samo u simulaciji; pregled onoga što nije provereno je u `docs/plan-proizvoda.md`.

## Skladište podataka

**PostgreSQL** (za produkciju). Potreban je PostgreSQL 16 i prazna baza:

```
Persistence__Provider=Postgres
ConnectionStrings__Tms=Host=localhost;Database=tms;Username=tms;Password=...
```

(ili ista podešavanja u `appsettings.Production.json`). Servis pri pokretanju čeka bazu koja se još nije javila (najviše `Persistence:StartupWaitSeconds` sekundi, podrazumevano 120), pa sme da krene pre PostgreSQL-a; HTTP otvara tek kada je baza pripremljena. Tabele se prave pri pokretanju, primenom migracija; to se isključuje sa `Persistence:AutoMigrate=false`, a migracije se tada primenjuju ručno:

```
dotnet tool install --global dotnet-ef --version 10.0.16
dotnet ef database update --project src/Tms.Infrastructure --startup-project src/Tms.Api
```

Nova migracija posle izmene entiteta: `dotnet ef migrations add <Naziv> --project src/Tms.Infrastructure --startup-project src/Tms.Api --output-dir Persistence/Postgres/Migrations`.

Kako se ponaša:

- **Jedna operacija, jedna transakcija.** Svaki API zahtev, svaki merni listić i svaki otkucaj pozadinske petlje je jedna transakcija baze. Ako operacija ne uspe, ništa od nje ne ostaje. Izuzetak su zapisi koji moraju ostati i kada je zahtev odbijen: neuspela prijava i odbijen ulazak na rampi. Potvrda ne zavisi od toga da li je klijent još na vezi: operacija koja je završena se potvrđuje i kada je pregledač u međuvremenu zatvoren, a ona koju je klijent prekinuo usred rada se poništava.
- **Slanje u ERP ide posle potvrde.** Operacija samo upiše poruku; pozadinska petlja je šalje kada je transakcija potvrđena. Neuspelo slanje se ponavlja sa sve dužim razmakom (10 s, 20 s, … najviše 10 min). Svaka poruka nosi stalnu oznaku `TMS-<broj>`, po kojoj primalac prepoznaje ponovljenu poruku.
- **Agregat po tabeli.** Nalog sa segmentima, transportna jedinica sa komorama i slično čuvaju se kao jedan red, a ugnježdene liste kao `jsonb`.

Poznata ograničenja:

- Poruka u ERP može stići više puta (nikada nijednom); primalac mora da odbaci duplikat po oznaci poruke.
- Odobrenje se šalje računaru protoka pre potvrde transakcije. Ako potvrda ne uspe, na uređaju ostaje odobrenje bez zapisa u bazi. Merni listić za takvo točenje se ne knjiži, samo se upisuje u dnevnik („merni listić bez otvorenog odobrenja"), a količinu operater unosi ručnom transakcijom. Obrnut slučaj (servis ugašen tokom točenja) se pri pokretanju prepoznaje i odobrenje se zatvara.
- Odgovor klijentu se piše pre potvrde transakcije, pa se greška pri samoj potvrdi vidi u dnevniku servisa, ne u odgovoru.
- Operacije se i dalje izvršavaju jedna po jedna, pa u svakom trenutku sme da radi samo jedan primerak servisa nad istom bazom; drugi sme da postoji samo kao rezervni (`Availability:Standby`). Verzija zapisa sprečava da drugi proces neprimetno prepiše red, ali ne čini rad sa dva primerka podržanim.

**Memorija** (za isprobavanje i testove). Izmene važe odmah i ne vraćaju se unazad ako operacija pukne na pola. Snimak u fajl se uključuje podešavanjem `Persistence:SnapshotFile`.
