# TMS – kontekst za nastavak rada

Ovaj fajl Claude Code učitava sam na početku rada u repozitorijumu. U njemu je ono što se iz koda ne vidi odmah: dogovorena pravila, komande, zamke i stanje posla. Šta servis radi i kako se podešava piše u `README.md` i u `docs/`; to se ovde ne ponavlja.

Ako se ovaj fajl i kod razlikuju, važi kod. Ispravi fajl u istom pull requestu u kom si razliku primetio, i dopuni odeljak „Stanje" kada se posao promeni.

## Šta je ovo

Tank Management Service: servis za terminal naftnih derivata. Vodi naloge za utovar i istovar autocisterni i vagon cisterni, red čekanja, zalihe i poravnanje, i vezu sa sistemom automatike i ERP-om. Ima ekrane za operatere i kiosk za vozače.

Tehnologija je odlučena i ne menja se bez dogovora: C# (.NET 10, ASP.NET Core minimal API), PostgreSQL 16, React 19 sa TypeScript-om i Vite-om. Servis se postavlja na Windows Server kao Windows servis, bez Dockera; razvija se i proverava i na Linuxu.

## Pravila rada

Dogovorena su sa vlasnikom repozitorijuma (Nemanja0x) i važe za svaku izmenu.

1. **Grana i pull request.** Svaka izmena ide na novu granu napravljenu iz `main` i završava pull requestom. U `main` se ne spaja bez izričite saglasnosti vlasnika, ni kada su provere zelene. Stare grane na GitHub-u (`faza-*`, `front-*`, `provera-*` i druge) su spojene ili probne; na njima se ne nastavlja.
2. **Provere.** Pre predloga za spajanje obe provere na GitHub-u moraju proći: „Linux + PostgreSQL 16" i „Windows".
3. **Izveštaj.** U opisu pull requesta napiši šta je urađeno, šta je provereno i kako, šta nije provereno i koje su pretpostavke. Piši ga za čitaoca koji nije gledao kod.
4. **Ništa nije provereno nad pravom opremom.** Ni automatika terminala, ni SAP, ni štampač, ni čitač kartica. Ne piši da nešto „radi sa terminalom"; piši nad čim je stvarno provereno (simulacija, probni server, GitHub).
5. **Izvorna dokumentacija nije u repozitorijumu i ne dodaje se.** Funkcionalni opis, korisnička uputstva i skenirane procedure ne idu u repozitorijum, ni kao tekst, ni kao slike, ni kao isečci. Implementacija je sopstvena: izgled, nazivi ekrana i tekstovi se ne preuzimaju iz originalnog proizvoda.
6. **Bezbednosne blokade ostaju u automatici.** Uzemljenje, prepunjavanje i ventili su posao PLC-a. Servis odobrava i evidentira.
7. **Spoljne tačke idu iza portova.** Sve što dodiruje spoljni svet je interfejs u `src/Tms.Application/Ports.cs`, sa simulacijom i produkcionim adapterom. Adapter koji nije napisan vraća HTTP 501, nikad lažni uspeh.
8. **Zavisnosti.** Pre dodavanja biblioteke proveri licencu u samom paketu, ne samo na strani paketa. Licence koje traže objavljivanje koda (GPL i slične) ne dolaze u obzir za ono što ide u paket servisa. Izbor i razlog upiši u dokumentaciju; primer je `docs/opc-ua.md`, „Biblioteke i licence".
9. **Jezik.** Ekrani, poruke o greškama, dokumentacija, komentari i nazivi testova su na srpskom, latinicom, sa dijakriticima. Identifikatori u kodu su na engleskom. Poruke commit-a su na srpskom bez dijakritika.
10. **Tajne.** Repozitorijum je javan. U njega ne idu prave lozinke, ključevi ni adrese sistema naručioca. Lozinke i ključevi u testovima i u `ci.yml` su probni.

## Komande

```
dotnet build
dotnet test
dotnet run --project src/Tms.Api    # http://localhost:5080, skladište u memoriji, demo podaci
```

- Testovi nad PostgreSQL-om se izvršavaju samo uz promenljivu `TMS_TEST_POSTGRES='Host=localhost;Username=postgres;Password=...'`; nalog mora imati pravo `CREATEDB`.
- Početna lozinka administratora se zadaje sa `Security__InitialAdminPassword=...`; bez toga je servis generiše i jednom ispiše u konzoli.

Ekrani operatera (`src/Tms.Web`) i kiosk (`src/Tms.Kiosk`), Node.js 22:

```
npm ci
npm run dev      # ekrani: http://localhost:5173, kiosk: http://localhost:5174/kiosk/; pozivi /api idu servisu na 5080
npm run lint
npm run build    # provera tipova i izgradnja u src/Tms.Api/wwwroot
npm test
npm run gen:api  # samo u src/Tms.Web, uz pokrenut servis: tipovi iz opisa API-ja
```

Ostalo:

- Probni uređaji (Modbus, AccuLoad, vage, Veeder-Root): `dotnet run --project tools/Tms.PlantEmulator -- --devices`; opis je u `docs/oprema.md`.
- Probni OPC UA server: `dotnet run --project tools/Tms.PlantEmulator -- --port 4840`. Kako se servis usmerava na njega piše u `docs/opc-ua.md`, „Proba bez opreme".
- Nova migracija posle izmene entiteta: `dotnet ef migrations add <Naziv> --project src/Tms.Infrastructure --startup-project src/Tms.Api --output-dir Persistence/Postgres/Migrations`.
- Paket za Windows: `./scripts/Publish-Tms.ps1 -Output publish` (PowerShell). Provera instalacije: `scripts/Test-TmsService.ps1`.

Pre pull requesta pokreni: `dotnet build`, `dotnet test` (po mogućstvu i nad PostgreSQL-om), pa `npm run lint`, `npm run build` i `npm test` u obe aplikacije. Ako si menjao API, i `npm run gen:api`. Izmenu na ekranu pogledaj u pregledaču, u obe teme.

## Gde je šta

| Mesto | Šta je tu |
|---|---|
| `src/Tms.Domain` | entiteti (`Entities.cs`) i čista pravila (`Rules/`), bez zavisnosti |
| `src/Tms.Application` | servisi po oblastima (`Workflow.cs`, `Queue.cs`, `Stock.cs`, `Rail.cs`, `Security.cs`…) i portovi (`Ports.cs`) |
| `src/Tms.Infrastructure` | skladišta (`Persistence/`), simulacija (`Simulation/`), OPC UA (`OpcUa/`), početni podaci (`SeedData.cs`), registracija (`Registration.cs`) |
| `src/Tms.Api` | `Program.cs` (prijava, prava, transakcija po zahtevu), `Endpoints.cs` (sve rute), `appsettings.json` |
| `src/Tms.Web` | ekrani operatera: React, Mantine, TanStack Query; uputstvo u `src/Tms.Web/README.md` |
| `src/Tms.Kiosk` | kiosk za vozače: posebna aplikacija, bez Mantine-a; uputstvo u `src/Tms.Kiosk/README.md` |
| `*/Features/<Ime>` | funkcije iz krugova 10–17: svaka ima svoj folder u Domain, Application, Api, Infrastructure i Web (`src/features/<ime>`); priključuje se kroz `IFeature` (`Application/Features/Feature.cs`) |
| `tools/Tms.PlantEmulator` | probni OPC UA server; nije deo paketa servisa |
| `tests/Tms.Tests` | xUnit: pravila, celi tokovi nad oba skladišta, kiosk, OPC UA nad probnim serverom |
| `docs/` | `opc-ua.md`, `oprema.md`, `postavljanje-windows.md`, `poredjenje-sa-procedurama.md` |

Spisak ruta sa potrebnim pravima daje pokrenut servis: `GET /api/routes` (posle prijave), a opis API-ja `/swagger`.

## Kako je servis građen

- **Jedna poslovna operacija u jednom trenutku.** `IOperationGate` propušta jednu po jednu: svaki API zahtev (i čitanje), svaki događaj sa opreme i svaki otkucaj pozadinske petlje. Svaka je jedna transakcija baze. Zato nad istom bazom u svakom trenutku radi samo jedan primerak servisa. Drugi sme da postoji kao rezervni (`Availability:Standby`): `NodeHost` drži zakup, a `EfStore.BeginAsync` odbija transakcije iz prethodne smene. Nov pozadinski posao se zato registruje sa `Work<T>()` u `Registration.cs`, ne sa `AddHostedService`.
- **Greške.** Poslovna greška je `TmsException(poruka, statusCode, details)`, a klijent dobija `{ error, details }`. Oznake velikim slovima u `details` (`PIN_INVALID`, `OVERRIDE_REQUIRED`…) su za program, ne za čoveka; ekrani ih ne prikazuju. `KeepChanges` znači da zapisi ostaju i kada je zahtev odbijen (neuspela prijava, odbijen ulazak).
- **Prava.** Čitanje sme svaki prijavljen korisnik, a svaka izmena traži pravo (`.Need(...)` uz rutu u `Endpoints.cs`). Korisnici se prijavljuju kolačićem; zahtev koji menja podatke uz kolačić mora nositi zaglavlje `X-Tms-Client`. Uređaji se javljaju zaglavljem `X-Api-Key`. Pravo `kiosk` je usko: ključ koji ima samo njega vidi samo rute koje ga izričito navode.
- **Verzije zapisa.** Izmena (`PUT`) vraća verziju koju je klijent pročitao; ako je zapis u međuvremenu promenjen, odgovor je 409. Korisničke izmene ostavljaju trag u istoriji izmena.
- **Dva skladišta.** `InMemoryStore` i `EfStore` (PostgreSQL) stoje iza `ITmsStore`. Svaka izmena skladišta ide u oba, a testovi tokova se izvršavaju nad oba. Novo polje entiteta znači i novu migraciju.
- **ERP.** Operacija samo upiše poruku; pozadinska petlja je šalje posle potvrde transakcije i ponavlja dok ne uspe. Poruka može stići više puta, sa istom oznakom.
- **Pomoćnik** (`Assistant*.cs`, `Proposals.cs`, `Attention.cs`). Model dobija samo alate koji čitaju; sve što bi upisao je `AiProposal`, a upis radi postojeći servis kada čovek prihvati. Poziv modela ide u pozadini, van `IOperationGate`, da spor odgovor ne zaustavi terminal. Svaki zadatak koji može, ima i put po pravilima (`ByRules`). Alat koji šalje komandu opremi se ne dodaje.
- **Funkcije (`IFeature`).** Nova funkcija se priključuje na „Traži pažnju“, pomoćnika, otkucaj i izlaz vozila kroz `IFeature`, bez izmene jezgra. Mesta gde se dve funkcije sreću pokriva `CrossFeatureTests`.
- **Rezervoar van rada** može da drži više razloga (nalog, dozvola, promena robe). Oznaku `InService` zato vraća samo `ClosureService`, a ne funkcija koja je završila.
- **Vežbe** (`TrainingGround`) su poseban skup službi u memoriji. Zahtev sa zaglavljem `X-Tms-Training` ide tamo; nova ruta za prijavu mora da bude u spisku `Outside`, inače bi prijava iz vežbe izdala kolačić.
- **Događaji sa opreme** (kartice, tablice, merni listići) ulaze kroz `FieldEventService` / `IFieldEvents`, isto u simulaciji i u produkciji.
- **OPC UA.** Četiri priključka dele jednu vezu. Biblioteku dodiruje samo `OpcUa/Link.cs`. Signali su u `SignalCatalog`, a adrese u podešavanjima (`Integration:OpcUa`). Svuda se koristi brojač umesto impulsa (`CmdSeq`/`AckSeq`, `TicketSeq`/`TicketAck`), da se ništa ne izgubi ni ne ponovi posle prekida veze. Redosled razmene sa računarom protoka je pretpostavljen.

## Zamke

- **Tipovi ekrana prate API.** Posle svake izmene API-ja pokreni `npm run gen:api` uz pokrenut servis i pošalji izmenjeni `src/Tms.Web/src/api/schema.d.ts`. Provera na GitHub-u pada ako to preskočiš. Kiosk uvozi tipove iz istog fajla.
- **Testovi nad bazom se lokalno tiho preskaču** bez `TMS_TEST_POSTGRES`. „Sve prolazi" tada ne govori ništa o PostgreSQL-u; GitHub ih izvršava.
- **Izgradnja ekrana piše u `src/Tms.Api/wwwroot`**, koji nije u gitu. Ekrani operatera čiste samo svoj deo tog foldera (`emptyOutDir: false` i dodatak `cleanOwnOutput` u `vite.config.ts`), jer bi inače obrisali kiosk. Ne vraćaj `emptyOutDir` na `true`.
- **Paket servisa traži izgrađen kiosk** i prekida objavu ako ga nema; namerno izostavljanje je `-p:SkipKiosk=true`.
- **Testovi nad probnim serverom rade pravim protokolom**, pa zavise od vremena. Čekaj stanje (`Until`, `UntilStore`, `UntilStatus`); ne proveravaj odmah posle radnje.
- **Probni server je pisan drugom bibliotekom (LibUA)** nego klijent, namerno. LibUA traži sertifikat i bez šifrovanja i ne šalje početne vrednosti pri praćenju signala, pa ih veza pročita sama. Workstation.UaClient traži `ApplicationUri` oblika `urn:{računar}:{aplikacija}`; njegov dnevnik je utišan u `appsettings.json`.
- **Tok vozila i Simulator postoje samo u simulaciji.** Sa pravim uređajima na terenu strana Tok vozila ne postoji, jer bi ručno slala njihove događaje pravom sistemu.
- **Demo podaci nose i konfiguraciju terminala.** Sa `Seed:Demo=false` baza je prazna: nema ni rezervoara, ni ostrva, ni ruku.
- **Dok servis čeka potvrdu automatike** (najviše `CommandTimeoutMs`), ostale operacije čekaju. Poznato ograničenje, opisano u `docs/opc-ua.md`.

## Stanje

Zapisano 2. 1. 2027. Krugovi 1–7 su u `main`; krugovi 8 i 9 su na grani `krug-9-oprema`, a krugovi 10–17 na grani `krugovi-10-17`, koja iz nje nastavlja. Servis se širi u proizvod za bilo koji terminal, po krugovima iz `docs/plan-proizvoda.md`; šta je urađeno piše uz svaki krug.

**Urađeno.** Tokovi autocisterni i železnice, zalihe, red čekanja, korisnici i prava, istorija izmena, PostgreSQL, ekrani operatera u dve teme, kiosk za vozače (prijava: kartica, nalog, PIN, redni broj), OPC UA veza sa četiri adaptera i probni server. Pregled po poglavljima je u `README.md`, „Šta je pokriveno".

**Nije urađeno ili nije provereno.** Tačan spisak je u `README.md`, „Šta nije urađeno" i „Pretpostavke koje treba potvrditi". Najvažnije:

- Adapter za SAP nije napisan; format poruka prema SAP-u je privremen. Slanje webhook-om, e-poštom i na mrežni štampač je napisano, a provereno samo nad probnim prijemnicima.
- OPC UA adapteri su provereni samo nad probnim serverom. Adrese signala i redosled razmene čekaju podatke sa terminala.
- Uređaji povezani neposredno (`docs/oprema.md`) su provereni samo nad simulatorima.
- Pomoćnik je proveren po pravilima i nad lažnim servisom modela, ne sa pravim AI modelom.
- Kiosk nije proveren na uređaju sa ekranom na dodir i pravim čitačem kartica.
- Instalacija je proverena na Windows mašini GitHub-a, ne na serveru naručioca.

**Čeka se na podatke spolja** (stižu preko vlasnika):

- spisak OPC UA adresa i odgovori inženjera automatike; pitanja su u `docs/opc-ua.md`, „Šta se menja kada stigne spisak adresa";
- dokument „SAP i TMS interfejsi";
- probni Windows Server;
- uređaj za kiosk i tip čitača kartica (format serijskog broja kartice);
- pravila za lozinke i PIN od IT službe naručioca.

**Predloženo, vlasnik još nije odlučio.** Ne počinji nijedno bez dogovora:

1. Konfiguracija terminala odvojena od demo podataka i od koda (danas je u `SeedData.cs`).
2. Ključevi uređaja: zatvoriti im čitanje kao kiosku.
3. Zaključavanje po nalogu ili ostrvu umesto jedne operacije u trenutku.

Pre početka rada pitaj vlasnika šta je sledeće; ne biraj sam sa ovog spiska.
