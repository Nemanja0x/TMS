# Postavljanje na Windows Server

Servis je .NET 10 aplikacija koja radi kao Windows servis, a podatke čuva u PostgreSQL-u instaliranom na istoj ili drugoj mašini. Docker nije potreban.

**Šta je provereno, a šta nije.** Pri svakoj izmeni se na GitHub-u automatski (posao „Windows" u `.github/workflows/ci.yml`) prolaze koraci 2 do 5 ovog uputstva, na mašini sa Windows Serverom 2025, u Windows PowerShell-u 5.1 i nad PostgreSQL-om 17: izgradnja, testovi, pravljenje paketa, baza, podešavanja, registracija servisa, odgovor ekrana i API-ja, i pokretanje servisa dok baza još nije dostupna. Jednom je (decembar 2026) na istoj mašini provereno i sledeće: ponovno pokretanje servisa čuva podatke, posle nasilnog prekida procesa Windows sam vraća servis, a ekrani rade u Edge-u i Firefox-u nad tako instaliranim servisom.

Na serveru naručioca instalacija **nije isprobana**. Tamo treba proveriti ono što ova mašina ne pokazuje: HTTPS posrednik (odeljak 6), zaštitni zid i pristup sa radnih stanica, nalog pod kojim servis radi ako nije `LocalSystem`, i pravo ponovno pokretanje mašine.

## 1. Preduslovi

- Windows Server 2019 ili noviji.
- **ASP.NET Core Runtime 8** („Hosting Bundle" nije neophodan jer se ne koristi IIS).
- **PostgreSQL 16** (instalacija za Windows). Zabeležiti lozinku korisnika `postgres`.

## 2. Baza

U `psql` ili pgAdmin-u napraviti korisnika i bazu:

```sql
CREATE USER tms WITH PASSWORD 'ovde-jaka-lozinka';
CREATE DATABASE tms OWNER tms;
```

Tabele pravi sam servis pri prvom pokretanju (migracije). Ako baza ne sme da se menja automatski, postaviti `Persistence:AutoMigrate` na `false` i migracije primeniti ručno alatom `dotnet ef database update`.

## 3. Objava

Na mašini za izgradnju su potrebni .NET 10 SDK i Node.js 22 (sa npm). Node.js služi samo za izgradnju web ekrana; na serveru nije potreban.

```
.\scripts\Publish-Tms.ps1 -Output C:\TMS
```

Skripta prvo gradi web ekrane i kiosk za vozače (`npm ci` i `npm run build` u `src/Tms.Web` i u `src/Tms.Kiosk`), pa objavljuje servis zajedno s njima. Isto ručno:

```
cd src\Tms.Web
npm ci
npm run build
cd ..\Tms.Kiosk
npm ci
npm run build
cd ..\..
dotnet publish src/Tms.Api -c Release -r win-x64 --self-contained false -o C:\TMS
```

Ako ekrani ili kiosk nisu izgrađeni, `dotnet publish` se prekida sa porukom o tome. Objava bez kioska: dodati `-p:SkipKiosk=true`. Objava samo servisa, bez ekrana i kioska: `-p:SkipWebScreens=true` (servis tada ima samo API).

Folder `C:\TMS` prebaciti na server (ako se gradi na drugoj mašini).

Posle instalacije su ekrani na adresi servisa (`/`), a kiosk za vozače na `/kiosk/`.

## 4. Podešavanja

U `C:\TMS` napraviti `appsettings.Production.json`:

```json
{
  "Persistence": { "Provider": "Postgres", "AutoMigrate": true },
  "ConnectionStrings": { "Tms": "Host=localhost;Database=tms;Username=tms;Password=ovde-jaka-lozinka" },
  "Integration": { "Mode": "Simulation" },
  "Seed": { "Demo": false },
  "Security": { "InitialAdminPassword": "<početna lozinka administratora, po pravilima ispod>" },
  "Swagger": { "Enabled": false }
}
```

- `Integration:Mode` ostaje `Simulation` dok se ne napišu produkcioni adapteri; portovi se u produkciju prebacuju jedan po jedan.
- Periodično snimanje merenja rezervoara je uključeno na 15 minuta (`Tms:TankSnapshotIntervalMinutes`), a merenja se čuvaju trajno (`Tms:TankSnapshotRetentionDays` = 0). Dok port `TankGauging` nema produkcioni adapter, a nije u simulaciji, merenja se ne snimaju i to se jednom upisuje u dnevnik.
- `Seed:Demo` na `false` znači praznu bazu, bez demo podataka. Tada se ne učitava ni konfiguracija izmišljenog terminala (rezervoari, ostrva, ruke); unosi se kroz ekrane ili API. Ako je potrebna gotova konfiguracija bez demo naloga, to treba posebno napraviti.
- Početna lozinka administratora mora da ispuni pravila za lozinke: najmanje 10 znakova, veliko i malo slovo i cifra, bez reči „admin" i bez čestih lozinki. Ako ih ne ispunjava, servis se ne pokreće i u dnevniku piše zašto. Pravila se menjaju u `Security:Password` (videti README).
- Lozinke ne treba držati u fajlu duže nego što mora: posle prve prijave promeniti lozinku korisnika `admin` i obrisati `InitialAdminPassword`.
- Pri prvoj prijavi administrator mora da postavi svoju lozinku; početna iz podešavanja posle toga više ne važi, pa je treba obrisati iz fajla.
- Lozinke korisnika ističu posle 90 dana, a nova ne sme biti jedna od 5 prethodnih; oba se menjaju u `Security:Password` (`MaxAgeDays`, `History`), po pravilima IT službe naručioca.
- PIN vozača se u čekaonici blokira na 5 minuta posle 5 pogrešnih unosa (`Security:Pin`).
- Zapis o prijavama i odjavama se čuva trajno; rok se zadaje u `Security:SignInRetentionDays`.

## 5. Registracija servisa

U PowerShell-u pokrenutom kao administrator:

```
.\scripts\Install-TmsService.ps1 -InstallPath C:\TMS -Url http://localhost:5080
```

Skripta registruje servis `TMS`, podešava automatsko pokretanje i ponovno pokretanje posle pada. Posle nje proveriti instalaciju:

```
.\scripts\Test-TmsService.ps1 -Url http://localhost:5080
```

Provera ništa ne menja: gleda da li servis radi, da li ekrani, kiosk i API odgovaraju i da li API bez prijave odbija pristup. Sa `-AdminPassword` proverava i prijavu korisnika `admin`, a sa `-KioskKey` i ključ kioska (videti odeljak 9).

**Pokretanje posle ponovnog pokretanja mašine.** Servis sme da krene pre baze: Windows-u se javlja odmah, a zahteve počinje da prima tek kada pripremi bazu. Dok baza nije dostupna pokušava ponovo na 5 sekundi i to upisuje u dnevnik; ako se baza ne javi za 120 sekundi (`Persistence:StartupWaitSeconds`), servis se gasi sa greškom, a Windows ga pokreće ponovo (posle 5 s, 30 s, pa na svakih 60 s). Ručno pokretanje zato nije potrebno ni kada PostgreSQL kasni. Greška koja nije nedostupna baza (pogrešna lozinka, neispravna migracija) se ne ponavlja u istom pokretanju; razlog je u dnevniku događaja Windows-a (Application; izvori `Tms.Api`, `TMS` i `.NET Runtime`), gde servis upisuje upozorenja i greške.

## 6. HTTPS

Servis ne sme biti dostupan operaterima preko običnog HTTP-a, jer kolačić prijave putuje nezaštićen. Dve mogućnosti:

- ispred servisa postaviti IIS ili drugi posrednik koji prima HTTPS i prosleđuje na `http://localhost:5080`. Posrednik treba da šalje zaglavlja `X-Forwarded-For` i `X-Forwarded-Proto`; servis ih prihvata samo od posrednika na istoj mašini i iz njih uzima adresu klijenta za zapis o prijavama. Ako je posrednik na drugoj mašini, u zapisu će stajati njegova adresa;
- posrednik mora da prosleđuje **sve putanje** servisu i da servis bude na korenu adrese (npr. `https://tms.firma.rs/`), ne u podfolderu (`https://server/tms/`): ekrani svoje fajlove i API traže od korena (`/assets`, `/api`), a adrese ekrana (`/nalozi/12`) rešava sam servis.
- ili servisu dati sertifikat i adresu `https://...` kroz podešavanja Kestrel-a.

## 7. Rezervne kopije

Sve stanje je u bazi `tms`. Redovno praviti kopiju alatom `pg_dump` i povremeno proveriti da se iz kopije baza može vratiti.

## 8. Nadogradnja

Zaustaviti servis, zameniti sadržaj `C:\TMS` novom objavom (sačuvati `appsettings.Production.json` i, ako se koristi zaštićena veza sa automatikom, folder `pki`), pokrenuti servis. Folder `C:\TMS\wwwroot` pre toga obrisati, jer fajlovi ekrana pri svakoj izgradnji dobijaju nova imena, pa bi stari ostajali pored novih. Ako se to preskoči, ekrani rade ispravno, a servis pri pokretanju upiše u dnevnik koji su ostaci ranije objave ostali. Pregledači operatera novu verziju ekrana uzimaju sami, pri sledećem otvaranju ili osvežavanju strane. Nove migracije se primenjuju pri pokretanju. Pre nadogradnje napraviti rezervnu kopiju baze. Nadogradnja baze iz faze 3 na fazu 4 (verzije zapisa, istorija izmena, merenja rezervoara) je isprobana nad bazom sa podacima, na Linux-u; isto važi za nadogradnju kojom se PIN-ovi vozača prevode u heš i za onu koja uvodi rok važenja lozinki (postojeći korisnici se njome ne primoravaju na promenu lozinke; rok im teče od nadogradnje). Ta nadogradnja ima dva koraka: migracija sklanja čitljive PIN-ove u privremenu kolonu, a servis ih pri prvom pokretanju prevodi u heš i kolonu briše (i kada je `AutoMigrate` isključen). Rezervne kopije napravljene pre toga i dalje sadrže čitljive PIN-ove, pa ih treba čuvati kao poverljive ili posle provere obrisati.

## 9. Kiosk za vozače

Kiosk je ekran na dodir u čekaonici, sa čitačem kartica. Na njemu radi samo pregledač, otvoren na adresi servisa `/kiosk/`; ništa se ne instalira.

**U podešavanjima servisa** (`appsettings.Production.json`) dodati ključ uređaja i podatke kioska, pa ponovo pokrenuti servis:

```json
{
  "Security": {
    "ApiKeys": [ { "Name": "kiosk-cekaonica", "Key": "<dug nasumičan ključ>", "Permissions": [ "kiosk" ] } ]
  },
  "Kiosk": { "TerminalName": "Terminal Proba", "CardReader": "Keyboard", "IdleSeconds": 60, "ResultSeconds": 20 }
}
```

- Ključ treba da bude dug i nasumičan, npr. iz PowerShell-a: `$b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b)`. Svaki kiosk dobija svoj ključ i ime, da se jedan može povući bez drugih.
- Pravo `kiosk` je jedino koje kiosku treba. Ključ sa samo tim pravom otvara prijavu vozila i ništa drugo; ne dodavati mu druga prava.
- `CardReader`: `Keyboard` za čitač koji se računaru javlja kao tastatura; `Simulation` za probu bez čitača (kartica se bira na ekranu); `Auto` bira simulaciju dok se uređaji na terenu simuliraju (`Integration:FieldDevices`).
- Ime ključa (`Name`) se u dnevniku vidi kao izvršilac prijave.

**Čitač kartica** podesiti da posle serijskog broja kartice šalje Enter (uobičajeno fabričko podešavanje). Serijski broj koji čitač šalje mora biti isti kao onaj upisan uz vozilo u master podacima (polje „Serijski broj kartice” na transportnoj jedinici); neki čitači isti broj šalju u drugom zapisu (decimalno ili heksadecimalno, obrnutim redom bajtova), pa to proveriti na jednoj kartici pre unosa svih.

**Na računaru kioska:**

1. Napraviti poseban lokalni nalog bez administratorskih prava, koji se sam prijavljuje pri paljenju.
2. Pregledač pokretati u kiosk režimu, npr. Microsoft Edge: `msedge.exe --kiosk https://tms.firma.rs/kiosk/ --edge-kiosk-type=fullscreen --no-first-run`. Windows ima i ugrađen „Assigned access" (kiosk sa jednom aplikacijom), koji uz to zaključava i ostatak sistema.
3. Pri prvom otvaranju kiosk prikazuje podešavanje i traži ključ uređaja; za to je potrebna tastatura. Ključ se čuva u pregledaču tog naloga i posle unosa se ne prikazuje. Kasnije se podešavanje otvara adresom `/kiosk/#podesavanje` (zamena ključa, izbor teme).
4. Isključiti gašenje ekrana i uspavljivanje.

Ako servis ključ ne prihvati (povučen je ili zamenjen), kiosk prestaje da prima kartice i sam otvara podešavanje.

**Provera:** `.\scripts\Test-TmsService.ps1 -Url http://localhost:5080 -KioskKey "<ključ>"` gleda da li servis isporučuje kiosk, da li prihvata ključ i da li taj ključ zaista ne otvara ostatak API-ja.

Kiosk koristi istu adresu kao ekrani operatera, pa za njega važi sve iz odeljka o HTTPS-u; ključ uređaja ne sme da putuje običnim HTTP-om van servera.

## 10. Veza sa sistemom automatike (OPC UA)

Podešavanja, spisak signala i proba bez opreme su u `docs/opc-ua.md`. Na serveru treba još:

- **Mreža:** server servisa mora da dosegne OPC UA server automatike na njegovom portu (obično 4840); veza ide od servisa ka automatici, pa se na serveru servisa ne otvara nijedan ulazni port.
- **Sertifikati:** folder `pki` (podrazumevano `C:\TMS\pki`) sadrži sertifikat i privatni ključ servisa i sertifikate servera kojima se veruje. Treba da ga čita i menja samo nalog pod kojim servis radi. Pri nadogradnji ga sačuvati, kao i `appsettings.Production.json`: nov sertifikat bi morao ponovo da se prijavi na serveru automatike.
- **Lozinka korisnika automatike** je u `appsettings.Production.json`; za taj fajl važi isto ograničenje pristupa.
- **Provera:** posle pokretanja u Dnevniku (kategorija Sistem) piše „Veza sa sistemom automatike je uspostavljena.” ili razlog zašto nije. Isto se vidi na adresi `/api/integration/automation` posle prijave.

## 11. Rezervni server

Dva Windows servera sa istom verzijom programa i istom bazom. Posao radi jedan, drugi čeka.

1. **Baza.** Ako je PostgreSQL na jednom od ta dva servera, pad tog servera zaustavlja oba. Zato bazu držati na posebnom serveru, sa replikom. Replika treba da bude sinhrona (`synchronous_standby_names`): kod asinhrone se pri padu mogu izgubiti poslednje operacije, a sa njima i zapis o tome ko radi. Servisu se zadaju obe adrese: `Host=baza1,baza2;Target Session Attributes=primary;...`. Repliku u glavnu bazu prebacuje administrator ili alat koji on izabere; servis to ne radi.
2. **Podešavanja**, na oba servera, sa različitim `Name`:

```json
"Availability": { "Standby": true, "Name": "TMS-1", "LeaseSeconds": 15, "OutageFolder": "\\\\drugi-racunar\\tms-spisak" },
"Security": { "KeysFolder": "\\\\zajednicki\\tms-kljucevi" }
```

   `KeysFolder` je zajednički folder za ključeve kojima se potpisuje prijava; bez njega se posle prelaska svi prijavljuju ponovo. Ključevi u njemu nisu šifrovani, pa pristup sme da ima samo nalog pod kojim radi servis. `OutageFolder` treba da bude na računaru koji ostaje dostupan kada serveri nisu.
3. **Adresa.** Ispred servera postaviti razdelnik opterećenja koji proverava `/health` i šalje sve zahteve serveru koji odgovara sa 200. Operateri i kiosk otvaraju njegovu adresu. Servis prihvata `X-Forwarded-*` samo od posrednika na istoj mašini (videti odeljak 6).
4. **Automatika.** Oba servera moraju moći da dođu do OPC UA servera; vezu otvara samo onaj koji radi.
5. **Proba**, pre puštanja u rad i zatim po planu: na ekranu „Rad bez prekida" izabrati „Predaj posao rezervnom", sačekati da se drugi javi i proveriti prijavu, zalihe i jedno točenje. Zatim isto sa gašenjem servera koji radi. Trajanje prekida piše u tabeli prelazaka.

Očekivani prekid je kraći kod predaje, a kod pada traje do isteka zakupa plus pokretanje poslova. Stvarno trajanje nije izmereno na pravim serverima. Točenje koje je u toku vodi automatika; listić stiže kada se veza uspostavi.

**Nadogradnja.** Zaustaviti oba servera, zameniti program na oba, pa ih pokrenuti. Program koji je stariji od baze odbija da se pokrene.

## 12. Centar za više terminala

Isti program na posebnom serveru, sa svojom bazom i `Seed:Demo` na `false`. Za svaki terminal dodati ključ: `Security:ApiKeys` sa `Name` = oznaka terminala i pravom `center.node`. Na terminalu:

```json
"Center": { "Url": "https://centar.primer.rs", "Key": "<ključ terminala>", "IntervalSeconds": 15 }
```

Adresa mora biti HTTPS. Stanje veze se vidi na terminalu („Veza sa centrom"), a svi terminali u centru („Terminali"). Ako centar nije dostupan, terminal nastavlja da radi, a poruke čekaju.
