# Tank Management Service (TMS)

Servis za upravljanje terminalom za naftne derivate: nalozi za utovar i istovar autocisterni, red čekanja po ostrvima, zalihe po rezervoarima i poravnanje. Pisan u C# (.NET 8, ASP.NET Core), sa web ekranima za operatera.

Funkcionalnost prati dokument „TMS/TAS Funkcionalni opis" i konfiguraciju terminala Niš. Implementacija je sopstvena; interfejs, nazivi i tekstovi nisu preuzeti iz originalnog proizvoda.

## Pokretanje

```
dotnet build
dotnet run --project src/Tms.Api
```

Ekrani su na http://localhost:5080. Spisak API ruta sa potrebnim pravima: `GET /api/routes` (posle prijave).

**Prva prijava:** pri prvom pokretanju pravi se korisnik `admin`. Lozinka se zadaje podešavanjem `Security:InitialAdminPassword`; ako je prazno, servis je generiše i jednom ispiše u konzoli.

Testovi: `dotnet run --project tests/Tms.Tests`

Pri prvom pokretanju učitavaju se konfiguracija terminala Niš i demo podaci (tri naloga za utovar, jedan prijem FAME). Strana **Tok vozila** zamenjuje kiosk i čitače kartica, pa se ceo tok može proći bez opreme.

## Režim simulacije i produkcioni režim

Svaka tačka na kojoj servis dodiruje spoljni svet je interfejs (port) u `src/Tms.Application/Ports.cs`. Za svaki port postoje dve implementacije, a izbor je u `appsettings.json`:

```json
"Integration": { "Mode": "Simulation", "Erp": "Production" }
```

`Mode` važi za sve portove, a svaki se može posebno prebaciti, pa se u produkciju prelazi port po port.

| Port | Šta predstavlja | Simulacija | Produkcija |
|---|---|---|---|
| `IPresetController` | računari protoka na rukama | `SimulatedPresetController` | `OpcUaPresetController` – **nije napisan** |
| `ITankGauging` | merenje nivoa (TIS/TGS) | `SimulatedTankGauging` | `OpcUaTankGauging` – **nije napisan** |
| `IErpGateway` | knjiženje u SAP | `SimulatedErpGateway` | `SapErpGateway` – **nije napisan** |
| `IFieldDevices` | rampe, semafori, displej | `SimulatedFieldDevices` | `OpcUaFieldDevices` – **nije napisan** |
| `IDocumentPrinter` | štampa | `SimulatedDocumentPrinter` | `NetworkDocumentPrinter` – **nije napisan** |
| `IRailScale` | železnička vaga | `SimulatedRailScale` | `OpcUaRailScale` – **nije napisan** (masa se može uneti ručno) |
| `ITmsStore` | skladište podataka | `InMemoryStore` (+ JSON snimak) | baza – **nije napisana** |

Produkcioni adapteri su mesta za priključenje: dok nisu napisani, poziv vraća jasnu grešku (HTTP 501), a ne lažni uspeh. Događaji sa opreme (kartice, LPR, merni listići) ulaze kroz `FieldEventService` / `IFieldEvents`, isto u oba režima.

Bezbednosne blokade utovara (uzemljenje, prepunjavanje, ventili) ostaju u sistemu automatike. Ovaj servis odobrava i evidentira; ne zamenjuje PLC.

## Korisnici, role i prava

- Prijava je korisničkim imenom i lozinkom (kolačić, 10 sati, produžava se radom). Lozinke se čuvaju kao PBKDF2-SHA256 heš; posle 5 neuspelih pokušaja nalog je zaključan 5 minuta.
- Čitanje je dozvoljeno svakom prijavljenom korisniku; svaka izmena traži određeno pravo. Role su skup prava i menjaju se na strani „Korisnici i role". Početne role: Administrator, Vođa smene, Dispečer, Operater skladišta, Pregled.
- Premošćenje blokada (prijem uz otpremu iz istog rezervoara, oslobađanje ostrva pre signala, daljinsko otvaranje rampe) je posebno pravo.
- Mašinski klijenti (uređaji, ERP) se predstavljaju zaglavljem `X-Api-Key`; ključevi i njihova prava su u `Security:ApiKeys`.
- U produkciji servis mora iza HTTPS-a; kolačić je vezan za šemu zahteva.

## Struktura

- `Tms.Domain` – entiteti i čista pravila (bez zavisnosti): sastav proizvoda, statusi naloga, kontrolni segmenti i raspodela količine, izbor sublot-a, dodela ostrva.
- `Tms.Application` – servisi (nalozi, red čekanja, utovar, prijem, povraćaj, zalihe, dokumenti, ERP) i portovi.
- `Tms.Infrastructure` – skladište u memoriji, simulirano postrojenje, produkcioni adapteri, početni podaci.
- `Tms.Api` – HTTP API i web ekrani (`wwwroot`, bez spoljnih biblioteka).
- `tests/Tms.Tests` – testovi pravila domena, korisnika i celih tokova nad simuliranom opremom.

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
- **Dodatak A**: 5.1 kontrolni segment za više naloga u istoj komori, 5.3 izbor signala za poziv sledećeg vozila, 5.4 raspodela segmenata na više ruku.
- **Prijem aditiva iz IBC kontejnera** (procedura Aditiviranje, koraci 01–02) i utrošak aditiva u poruci o otpremi.
- **Poređenje sa deklarisanim** pri prijemu (izveštaj „Obračun zaprimljene količine"): merni skid i vaga u odnosu na deklarisano, dozvoljeno odstupanje.
- **Blokade**: pogrešan rezervoar za vrstu robe (bez premošćenja); istovremeni prijem i otprema iz istog rezervoara (premošćenje uz razlog, beleži se u dnevnik).

## Pretpostavke koje treba potvrditi

1. **Raspored proizvoda po rukama i materijala po rezervoarima** u početnim podacima je pretpostavljen; tabela u dokumentu nije čitljiva do kraja.
2. **Prioritet u redu** se uzima kao najviši prioritet među prevoznikom i kupcima na nalogu.
3. **Prijem**: sublot se pravi sa količinom sa merila; izbor „deklarisano / reklamacija" određuje samo količinu koja ide u ERP.
4. **Povraćaj sa stornom** pravi novi sublot u prijemnom rezervoaru, umesto da vraća količinu u izvorne sublot-ove.
5. **Ako su svi nalozi u komori VIP**, razlika u količini ide na poslednji od njih (dokument taj slučaj ne opisuje).
6. **Dodatak na deklarisanu količinu pri istovaru** je 10 % za autocisterne, vagone i povraćaj (uputstvo za vagon pretakalište navodi „inicijalno 10 %", procedura povraćaja 10 %); podesivo u `Tms` podešavanjima.
8. **Železnica – zalihe**: na stanje ide zapremina izračunata iz neto mase po vagi i gustine (laboratorijska ako je uneta, inače deklarisana, odnosno iz master podataka kod utovara). Merilo i rezervoar su kontrolni.
9. **Železnica – pozicije**: kolosek 1 ima 5 mesta, kolosek 2 ima 7 (korisničko uputstvo iz 2025); Funkcionalni opis navodi 6 + 6. Podesivo (`RailTrackPlaces`).
11. **Dozvoljeno odstupanje pri prijemu** je 0,15 %, izvedeno iz primera izveštaja u skeniranoj proceduri; podesivo (`AllowedDeviationPercent`).
10. **Jedinice železničkog transporta** su u istoj tabeli kao drumske (vrsta Lokomotiva / Vagon cisterna).
7. **Format poruka prema SAP-u i iz njega** je privremen; dokument „SAP i TMS interfejsi" nije bio dostupan.

## Šta nije urađeno

- Baza podataka (EF Core + SQL Server), Swagger i xUnit: NuGet nije bio dostupan pri izradi. `nuget.config` trenutno nema nijedan izvor; vratiti nuget.org kada se paketi dodaju.
- Železnica: prijem železničkih naloga iz ERP-a, slanje rasporeda vagona po mestima u sistem automatike, prijava operatera karticom na terminalu kod vage. ARC kod.
- Dokumenti o kvalitetu vezani za rezervoar (Dodatak A 5.6), automatski e-mail, prijava operatera karticom (5.5), spisak prava iz originala (slika 3-98 nije čitljiva, pa su prava definisana po radnjama).
- Izveštaji izvan dokumenata koji prate nalog; visoka dostupnost.
- Iz procedure Aditiviranje: uslužno aditiviranje aditivom kupca i pregled izmena receptura unazad.
- Skenirane „Procedure rada" su pročitane prepoznavanjem teksta i upoređene sa poglavljem 3.7; nalazi su u `docs/poredjenje-sa-procedurama.md`. Nije svaka strana pregledana ručno.

## Ograničenja skladišta u memoriji

Izmene važe odmah i ne vraćaju se unazad ako operacija pukne na pola; operacije se izvršavaju jedna po jedna. To je prihvatljivo za simulaciju, ne za produkciju. Snimak u fajl se uključuje podešavanjem `Persistence:SnapshotFile`.
