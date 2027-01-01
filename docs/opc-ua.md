# Veza sa sistemom automatike (OPC UA)

Servis sa sistemom automatike terminala razgovara preko OPC UA: računari protoka na rukama, merenje rezervoara, rampe i semafori, čitači kartica i kamera na ulazu, železnička vaga. Ovaj dokument opisuje kako se veza podešava, koje signale servis očekuje i kako se sve to isprobava bez opreme.

**Šta je provereno, a šta nije.** Adapter je proveren nad probnim OPC UA serverom (`tools/Tms.PlantEmulator`), pravim protokolom preko mreže. Nije proveren nad sistemom automatike terminala. Imena, tipovi i redosled razmene signala u ovom dokumentu su **pretpostavka** napravljena bez spiska adresa; kada spisak stigne, adrese se upisuju u podešavanja, a tamo gde se razmena razlikuje menja se adapter (videti „Šta se menja kada stigne spisak adresa”).

## Kako se uključuje

Priključci se prebacuju jedan po jedan (`Integration` u `appsettings.Production.json`). Čim je bar jedan od četiri priključka na automatiku u produkciji, servis pri pokretanju otvara OPC UA vezu:

```json
"Integration": {
  "Mode": "Simulation",
  "TankGauging": "Production",
  "OpcUa": {
    "EndpointUrl": "opc.tcp://pcs7-server:4840",
    "SecurityPolicy": "Basic256Sha256",
    "Username": "tms", "Password": "<lozinka>"
  }
}
```

| Priključak | Šta ide preko OPC UA |
|---|---|
| `PresetController` | odobrenje i prekid točenja, stanje ruku, merni listići |
| `TankGauging` | nivo, temperatura, gustina i zapremina rezervoara |
| `FieldDevices` | otvaranje rampi, semafori na ostrvima, očitavanja kartica i kamere |
| `RailScale` | masa na železničkoj vagi |

Razuman redosled za puštanje u rad: prvo `TankGauging` (samo čitanje, ništa se ne pokreće), pa `RailScale`, pa `FieldDevices`, na kraju `PresetController`.

Bez adrese servera (`EndpointUrl`) servis se ne pokreće i u dnevniku piše zašto, osim ako na strani Uređaji postoji bar jedan uređaj povezan neposredno (`docs/oprema.md`). Server koji nije dostupan **ne** sprečava pokretanje: servis radi, a veza se uspostavlja kada se server pojavi.

## Podešavanja (`Integration:OpcUa`)

| Podešavanje | Podrazumevano | Značenje |
|---|---|---|
| `EndpointUrl` | – | adresa servera automatike, `opc.tcp://računar:port` |
| `SecurityPolicy` | `None` | `None` (bez zaštite; samo za probu u zatvorenoj mreži) ili `Basic256Sha256` (potpis i šifrovanje) |
| `Username`, `Password` | prazno | korisnik na serveru automatike; prazno = anonimno |
| `CertificateFolder` | `pki` | folder sa sertifikatom servisa i sertifikatima servera kojima se veruje |
| `TrustAnyServerCertificate` | `false` | prihvati bilo koji sertifikat servera; samo dok traje puštanje u rad |
| `PublishingIntervalMs` | 500 | na koliko automatika javlja promene |
| `RequestTimeoutMs` | 5000 | koliko se čeka odgovor na čitanje ili upis |
| `CommandTimeoutMs` | 5000 | koliko se čeka da automatika potvrdi odobrenje ili prekid |
| `ReconnectMaxSeconds` | 30 | najduža pauza između pokušaja povezivanja (prvi je posle 1 s, pa se pauza udvostručuje) |
| `HeartbeatTimeoutSeconds` | 15 | posle koliko sekundi bez promene brojača `Plant.Heartbeat` podaci važe za zamrznute; 0 = brojač se ne koristi |
| `Nodes`, `Tags`, `Overrides`, `Scales` | prazno | mapa signala, videti niže |

### Mapa signala

Servis signale zna po logičkom imenu (`Arm.State`, `Tank.Level`). Gde je koji signal na serveru kaže mapa, u tri koraka:

1. **`Nodes`** – adresa čvora po signalu, sa `{tag}` na mestu oznake uređaja:
   `"Arm.State": "ns=3;s=\"DB_TMS\".\"Arm\"[{tag}].\"State\""`
2. **`Tags`** – oznaka uređaja u automatici, kada nije ista kao naziv u master podacima servisa:
   `"Arm/FKIC A1L-1": "1"`, `"Tank/T1": "TK-101"`
3. **`Overrides`** – puna adresa za jedan signal jednog uređaja, kada ne prati obrazac:
   `"Arm/FKIC A1L-2/State": "ns=4;i=5001"`

Signal koga nema u `Nodes` ima adresu `ns=2;s=Vrsta.{tag}.Signal` (tako ih pravi probni server). Uređaji kojih ima po jedan (vaga, kamera, postrojenje) nemaju oznaku: `ns=2;s=Scale.Weight`.

**`Scales`** je faktor za signal čija jedinica u automatici nije ona iz spiska: vrednost iz automatike × faktor = vrednost u servisu. Nivo u metrima umesto u milimetrima: `"Tank.Level": 1000`.

Tipove podataka nije potrebno podešavati: servis pri upisu pita server za tip čvora i upisuje u njemu (ceo broj, realan broj, tekst). Pri čitanju prihvata bilo koji brojni tip.

Čvor koga nema na serveru (pogrešna adresa) ne obara vezu: taj signal se vidi kao neupotrebljiv, a u dnevniku servisa piše koji čvor nije nađen.

## Spisak signala

Ovo je spisak koji se šalje inženjerima automatike. Isti spisak ispisuje `dotnet run --project tools/Tms.PlantEmulator -- --signals`.

Vrste uređaja: `Arm` (ruka; naziv iz master podataka), `Tank` (rezervoar), `Bay` (ostrvo), `Gate` (rampa sa čitačem: `EntryBarrier`, `DocumentDesk`, `ExitGate`), `Lpr` (kamera na ulazu), `Scale` (železnička vaga), `Plant` (postrojenje).

| Signal | Tip | Smer | Značenje |
|---|---|---|---|
| `Plant.Heartbeat` | UInt32 | servis čita | Brojač koji automatika uvećava bar jednom u sekundi; po njemu servis zna da su podaci živi. |
| `Arm.Connected` | Bool | servis čita | Automatika ima vezu sa računarom protoka. |
| `Arm.State` | Int32 | servis čita | 0 slobodna, 1 odobreno, 2 toči, 3 završeno (listić čeka potvrdu), 9 greška. |
| `Arm.Reference` | String | servis čita | Oznaka odobrenja koje je na ruci. |
| `Arm.Preset` | Double | servis čita | Zadata količina, L na 15 °C. |
| `Arm.Loaded` | Double | servis čita | Do sada natočeno, L na 15 °C. |
| `Arm.CmdReference` | String | servis upisuje | Oznaka odobrenja. |
| `Arm.CmdRecipe` | Int32 | servis upisuje | Broj recepta. |
| `Arm.CmdPreset` | Double | servis upisuje | Zadata količina, L na 15 °C. |
| `Arm.CmdDensity` | Double | servis upisuje | Gustina na 15 °C, kg/m³. |
| `Arm.CmdDirection` | Int32 | servis upisuje | 0 otprema (utovar), 1 prijem (istovar). |
| `Arm.CmdCode` | Int32 | servis upisuje | 1 odobri, 2 prekini. |
| `Arm.CmdSeq` | UInt32 | servis upisuje | Redni broj komande; promena znači novu komandu. |
| `Arm.AckSeq` | UInt32 | servis čita | Redni broj komande na koju je automatika odgovorila. |
| `Arm.AckResult` | Int32 | servis čita | 1 prihvaćeno, 2 ruka zauzeta, 3 nema šta da se prekine, 4 neispravni podaci, 5 računar protoka nije na vezi. |
| `Arm.TicketSeq` | UInt32 | servis čita | Redni broj listića; promena znači nov listić. Automatika ga uvećava tek kada su ostala polja listića upisana. |
| `Arm.TicketReference` | String | servis čita | Oznaka odobrenja na koje se listić odnosi. |
| `Arm.TicketGross` | Double | servis čita | Bruto zapremina, L. |
| `Arm.TicketNet` | Double | servis čita | Neto zapremina, L na 15 °C. |
| `Arm.TicketMass` | Double | servis čita | Masa, kg. |
| `Arm.TicketDensity` | Double | servis čita | Gustina, kg/m³. |
| `Arm.TicketTemperature` | Double | servis čita | Temperatura, °C. |
| `Arm.TicketStarted` | DateTime | servis čita | Početak točenja (UTC). |
| `Arm.TicketEnded` | DateTime | servis čita | Kraj točenja (UTC). |
| `Arm.TicketCompleted` | Bool | servis čita | Točenje je završeno redovno (nije prekinuto). |
| `Arm.TicketValid` | Bool | servis čita | Merenje je ispravno. |
| `Arm.TicketFault` | String | servis čita | Opis greške, ako je ima. |
| `Arm.TicketAck` | UInt32 | servis upisuje | Redni broj listića koji je servis preuzeo i proknjižio. |
| `Tank.Level` | Double | servis čita | Nivo, mm. |
| `Tank.Temperature` | Double | servis čita | Temperatura, °C. |
| `Tank.Density` | Double | servis čita | Gustina na 15 °C, kg/m³. |
| `Tank.Volume` | Double | servis čita | Zapremina, L. |
| `Bay.LightEntry` | Int32 | servis upisuje | Semafor na ulazu ostrva: 1 crveno, 2 zeleno. |
| `Bay.LightExit` | Int32 | servis upisuje | Semafor na izlazu ostrva: 1 crveno, 2 zeleno. |
| `Bay.CardSeq` | UInt32 | servis čita | Redni broj očitavanja na čitaču ostrva. |
| `Bay.Card` | String | servis čita | Serijski broj poslednje očitane kartice. |
| `Gate.OpenSeq` | UInt32 | servis upisuje | Nalog za otvaranje rampe; svaka promena je jedno otvaranje. |
| `Gate.CardSeq` | UInt32 | servis čita | Redni broj očitavanja na čitaču. |
| `Gate.Card` | String | servis čita | Serijski broj poslednje očitane kartice. |
| `Lpr.Seq` | UInt32 | servis čita | Redni broj očitavanja. |
| `Lpr.Plate` | String | servis čita | Poslednja očitana registracija. |
| `Scale.Weight` | Double | servis čita | Masa na vagi, kg. |
| `Scale.Stable` | Bool | servis čita | Očitavanje je mirno. |

## Kako teče razmena (pretpostavljeno)

**Brojač umesto impulsa.** Svuda gde nešto treba da se „desi” (komanda, nov listić, očitana kartica, otvaranje rampe) koristi se brojač koji se uvećava, a ne signal koji se kratko upali. Impuls kraći od perioda osvežavanja može da se izgubi; promena brojača ne može.

**Odobrenje točenja.**
1. Servis proveri da je ruka slobodna (`Arm.State` = 0) i da automatika ima vezu sa računarom protoka (`Arm.Connected`).
2. Upiše podatke (`CmdReference`, `CmdRecipe`, `CmdPreset`, `CmdDensity`, `CmdDirection`, `CmdCode` = 1), pa na kraju uveća `CmdSeq`.
3. Automatika odgovori: upiše `AckResult`, pa `AckSeq` = primljeni `CmdSeq`.
4. Servis čeka `AckSeq` najviše `CommandTimeoutMs`. Tek posle potvrde (`AckResult` = 1) utovar važi kao odobren u servisu.

Ako potvrda ne stigne na vreme, utovar **nije** odobren, a servis automatici šalje prekid, da točenje ne počne bez njegovog znanja. Ako je automatika u međuvremenu ipak nešto natočila, listić stiže bez odobrenja i ostaje u dnevniku uređaja („merni listić bez otvorenog odobrenja”); to je slučaj za dispečera.

**Prekid** je ista razmena sa `CmdCode` = 2.

**Merni listić.**
1. Na kraju točenja automatika upiše polja listića (`Ticket…`), pa na kraju uveća `TicketSeq` i postavi `Arm.State` = 3.
2. Servis pročita listić, proknjiži ga i tek posle uspešnog knjiženja upiše `TicketAck` = `TicketSeq`.
3. Automatika tada oslobađa ruku (`Arm.State` = 0).

Listić se nikad ne potvrđuje pre knjiženja. Ako knjiženje ne uspe ili veza pukne, listić ostaje na ruci i servis ga preuzima ponovo (odmah po povratku veze, inače na 5 s). Isti listić se ne knjiži dvaput.

**Čitači i kamera.** Automatika upiše broj kartice (`Card`) ili registraciju (`Plate`), pa uveća brojač. Očitavanja nastala dok veze nije bilo se **ne** obrađuju naknadno: vozilo je možda odavno otišlo. Očitavanje koje servis odbije (nepoznata kartica, vozilo nije pozvano) ostaje u dnevniku uređaja.

**Da li je automatika živa.** Server može da odgovara i kada podaci iza njega stoje. Zato automatika uvećava `Plant.Heartbeat` bar jednom u sekundi; ako brojač stoji duže od `HeartbeatTimeoutSeconds`, servis ne meri, ne odobrava i ne čita vagu, i to pokaže operateru.

## Šta operater vidi

- U gornjoj traci ekrana piše **„Automatika: nema veze”** ili **„Automatika: podaci stoje”** dok problem traje; razlog je u opisu pod mišem. Dok je sve u redu, ne piše ništa.
- Uspostavljanje i prekid veze su u Dnevniku (kategorija Sistem).
- Radnje koje traže automatiku (odobrenje utovara, merenje, vaga) odbijaju se sa razlogom, npr. „Računar protoka FKIC A1L-1 nije na vezi sa automatikom.”
- Ekran Zalihe i dalje pokazuje knjiženo stanje; izmerene vrednosti su prazne za rezervoare čije merenje ne radi, a poravnanje im se ne nudi.
- Stanje veze preko API-ja: `GET /api/integration/automation`.

## Zaštita veze

`Basic256Sha256` potpisuje i šifruje poruke. Pri prvom povezivanju servis sam pravi svoj sertifikat u `pki/own`. Da bi se veza uspostavila:

1. sertifikat servera automatike (`.der`) staviti u `pki/trusted` na serveru servisa;
2. sertifikat servisa (`pki/own/certs/*.crt`) uvesti među sertifikate kojima veruje server automatike.

`TrustAnyServerCertificate: true` preskače prvi korak i služi samo dok traje puštanje u rad. Privatni ključ servisa je u `pki/own/private`; folder `pki` treba da čita samo nalog pod kojim servis radi. Lozinka korisnika automatike je u podešavanjima servisa, pa za taj fajl važi isto.

`None` šalje sve otvoreno, uključujući komande. Prihvatljivo je samo za probu.

## Proba bez opreme

Probni server glumi automatiku: ima iste signale i ponaša se po gore opisanoj razmeni (prima komandu i potvrđuje je, „toči”, pravi listić i čeka potvrdu, uvećava brojač).

```
dotnet run --project tools/Tms.PlantEmulator -- --port 4840
```

Uređaji su isti kao u demo podacima servisa. Servis se na njega usmerava ovako (ili istim vrednostima u `appsettings`):

```
set Integration__PresetController=Production
set Integration__TankGauging=Production
set Integration__FieldDevices=Production
set Integration__RailScale=Production
set Integration__OpcUa__EndpointUrl=opc.tcp://localhost:4840
dotnet run --project src/Tms.Api
```

U prozoru probnog servera se kucaju komande, umesto vozača i kvarova:

| Komanda | Šta radi |
|---|---|
| `tablica NI 123-AA` | kamera na ulazu očita registraciju |
| `kartica ulaz TAG-1001`, `kartica A1L TAG-1001` | kartica na čitaču rampe (`ulaz`, `dokumenta`, `izlaz`) ili ostrva |
| `vaga 78420`, `vaga 78420 nemirna` | masa na železničkoj vagi |
| `ruka FKIC A1L-1 bezveze` / `veza` | računar protoka gubi ili dobija vezu sa automatikom |
| `stoj` / `kreni` | automatika prestaje ili nastavlja da osvežava podatke (brojač stoji) |
| `kabl izvuci` / `kabl vrati` | server prekida sve veze i ne prima nove; automatika za to vreme radi dalje |
| `stanje`, `kraj` | ruke u radu; gašenje |

Opcije pri pokretanju: `--flow 50` (brzina točenja u L/s), `--user tms --password …` (traži prijavu), `--layout raspored.json` (drugi uređaji), `--signals` (ispis spiska signala).

Probni server nije deo paketa servisa i ne ide na server terminala.

## Šta se menja kada stigne spisak adresa

- **Samo podešavanja**, ako automatika ima iste signale pod drugim adresama, imenima uređaja ili jedinicama: `Nodes`, `Tags`, `Overrides`, `Scales`.
- **Adapter**, ako se razmena razlikuje (npr. potvrda komande bitom umesto brojačem, listić kao jedan strukturisan podatak, više vaga). Mesta izmene su `src/Tms.Infrastructure/OpcUa/Adapters.cs` i metode `CommandAsync` i `TicketAsync` u `OpcUaPlant.cs`. Veza, oporavak, tipovi i kvalitet signala (`Link.cs`) se ne menjaju.
- Spisak signala (`Signals.cs`) se dopunjava ako automatika nudi nešto što servisu treba, a ovde ga nema (npr. rezervoar iz kog ruka trenutno vuče).

Pitanja za inženjere automatike, uz spisak signala:
1. Koji OPC UA server je u pitanju i koje zaštite i korisnike podržava?
2. Kako postojeći sistem šalje odobrenje računaru protoka i kako dobija potvrdu i merni listić?
3. Šta se dešava sa listićem ako nadređeni sistem nije na vezi kada točenje završi (da li ga automatika čuva i koliko njih)?
4. Postoji li signal po kom se vidi da su podaci živi (brojač, sat)?
5. Jedinice i tipovi: litri ili m³, mm ili m, realni ili celi brojevi.
6. Da li očitavanja kartica i kamere idu kroz automatiku ili uređaji imaju svoj priključak?

## Biblioteke i licence

- Servis govori OPC UA bibliotekom **Workstation.UaClient** (licenca MIT). Koristi se samo u `src/Tms.Infrastructure/OpcUa/Link.cs`, pa se može zameniti bez izmene ostatka. Sa njom u paket servisa ulaze i njene zavisnosti: Bouncy Castle (licenca Bouncy Castle, po uslovima slična MIT-u), System.Reactive i Microsoft.IO.RecyclableMemoryStream (MIT). NuGet za njih u trenutku pisanja ne prijavljuje poznate ranjivosti.
- Probni server koristi **LibUA** (licenca Apache 2.0). Namerno je druga biblioteka: testovi tako proveravaju da se dve nezavisne implementacije protokola razumeju. Ne isporučuje se sa servisom.
- Zvanična biblioteka OPC fondacije (UA-.NETStandard) **nije** korišćena: po uslovima fondacije, firme koje nisu njeni članovi koriste je pod licencom GPL 2.0, koja traži objavljivanje koda aplikacije. Ako je naručilac ili izvođač član fondacije, prelazak na nju je moguć i lokalan (jedan fajl). Ovo je pitanje za pravnika, kao i ostala pitanja licenci.

## Poznata ograničenja

- Nije provereno nad sistemom automatike terminala (PCS 7) ni nad bilo kojim Siemens OPC UA serverom.
- Dok servis čeka da automatika potvrdi komandu (najviše `CommandTimeoutMs`), ostale radnje u servisu čekaju, jer se poslovne radnje izvršavaju jedna po jedna. Uz automatiku koja odgovara za deo sekunde to se ne primećuje; uz sporu se primećuje.
- Jedna vaga i jedna kamera. Čitač kartica kioska u čekaonici ne ide preko OPC UA (kiosk ima svoj čitač).
- Rezervoar iz kog ruka vuče servis određuje sam, iz master podataka; režim u kom ga javlja automatika nije urađen.
- Očitavanja kartica nemaju potvrdu prijema: očitavanje u trenutku prekida veze je izgubljeno i vozač mora da ponovi.
