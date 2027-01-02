# Plan proizvoda

Cilj: jedan proizvod za terminale za naftne derivate, koji se bez izmene koda postavlja kod različitih kupaca i u različitim zemljama. Radi se po krugovima. Svaki krug se završava izgradnjom, testovima i proverom na ekranu.

Pravila koja važe za svaki krug:

- Bezbednosne blokade ostaju u automatici (PLC). TMS ih ne zamenjuje.
- Spoljni sistemi i uređaji su iza portova. Port bez napisanog adaptera vraća grešku 501, ne glumi uspeh.
- Granice kvaliteta, akcize i tablice iz standarda unosi korisnik ili se ugrađuju tek kada postoji tekst standarda.
- Ne tvrdi se da nešto radi sa stvarnom opremom dok nije isprobano na njoj.

## Krug 1: proizvod za bilo koji terminal (urađeno)

- .NET 10; ekrani, kiosk, poruke i dokumenti na engleskom i srpskom
- podešavanja terminala: naziv, vremenska zona, valuta, jezik dokumenata, pravila za termine
- kvalitet robe: zahtevi, uzorci, odobrenje pre utovara, izveštaji laboratorije uz otpremu
- kvote i kredit kupca, sa izuzecima uz razlog
- zakazivanje termina
- 14 izveštaja, i u Excelu
- ekrani za istoriju izmena, prijave i merenja rezervoara
- izmišljen terminal za prikaz, bez podataka kupca

## Krug 2: više vlasnika robe i naplata usluga (urađeno)

- roba više vlasnika na jednom terminalu, stanje i promet po vlasniku
- cenovnik usluga: pretovar, skladištenje, aditiviranje, čekanje; obračun i prilog za fakturu
- pristup za kupce i prevoznike: svoji nalozi, stanje, termini, dokumenti
- uslužno aditiviranje aditivom kupca

Ostaje za krug 4: slanje izdatog obračuna u ERP. Migracije iz krugova 1 i 2 nisu isprobane nad PostgreSQL bazom.

## Krug 3: gubici i bilans (urađeno)

- dnevni bilans po rezervoaru i robi, sa upozorenjem kada razlika pređe granicu
- objašnjenje razlike: temperatura, merilo, prenos, neproknjiženo, isparenje
- praćenje merila: faktori, baždarenja, upozorenje pre isteka
- šta razlika prati kroz dane: promet nekog merila, prijem, temperaturu ili prosto vreme (curenje)

Dnevni bilans je proveren samo nad izmišljenim podacima. Koeficijent širenja služi analizi, a ne obračunu robe.

## Krug 4: veze sa drugim sistemima (urađeno)

- obaveštenja po događaju: webhook sa potpisom (HMAC) i e-pošta sa dokumentima u PDF-u; svaka kompanija dobija samo svoje podatke
- spisak slanja: neuspela se ponavljaju, a čovek može da ponovi ili odustane
- štampa na mrežni štampač (IPP ili direktan priključak), sama po vrsti dokumenta ili na dugme; PDF pravi sam servis
- uvoz kompanija, lica, prikolica, vozila i porudžbina iz tabele (.xlsx, .csv), sa pregledom pre upisa
- ograničenje broja prijava po adresi; prijava operatera karticom i PIN-om

Provereno nad probnim prijemnicima na istom računaru. Nije provereno: pravi štampač, pravi server za poštu i pravi čitač kartica.

## Krug 5: železnica, brodovi i cevovod (urađeno)

- železnica: nalog za vagone iz ERP-a (`POST /api/erp/rail-orders`) i raspored vagona po kolosecima i mestima; vagoni za koje nema mesta čekaju sledeću postavu
- pristan: najava broda sa proverom veza (dužina, gaz, nosivost, roba, preklapanje), koraci od najave do isplovljenja, kontrolna lista koju unosi terminal, zastoji, vreme stajanja, prekostojnica i zapisnik
- cevovod: redosled serija sa predviđenim vremenom i mestom u rezervoaru, mešavina na granici serija, promena rezervoara, listić prevoznika i razlika
- pretovar se meri po rezervoaru (uz odbitak kamiona i vagona kroz isti rezervoar), po merilu ili ručno, a knjiženje se može poništiti
- količine ulaze u promet vlasnika, dnevni bilans, obračun (i zauzeće veza), izveštaj „Brod i cevovod" i obaveštenja

Provereno samo u simulaciji. Nije provereno: pravo merenje na brodu i cevovodu, poruke pravog ERP-a. Pumpama i ventilima upravlja automatika; servis samo beleži.

## Krug 6: propisi po zemljama (urađeno)

- paketi po zemlji (opšti, EU, Ujedinjeno Kraljevstvo, Srbija, SAD): oblik oznake i akciznog broja, jedinica prijave, rok za izveštaj o prijemu
- akcizni dokument nastaje sam za robu u odloženom plaćanju; obračun za period razdvaja izdato u promet; stope i poreske oznake unosi terminal
- poreklo biogoriva po bilansu mase: primljene potvrde, potvrda kupcu najviše do isporučene količine, emisija i bilans za period
- dozvole i obuke vozača, vozila i prevoznika kao uslov za red čekanja; pregled cisterne pre pretakanja; obaveštenja o rokovima i na portalu

Nije provereno: nijedna veza sa sistemom nadležnog organa (adapter nije napisan, oznaka se upisuje ručno), ni pravila paketa sa carinskim savetnikom. Obračun ne obuhvata brod i cevovod.

## Krug 7: rad bez prekida (urađeno)

- rezervni server: dva servera nad istom bazom, radi samo jedan; drugi preuzima kada se prvi ne javlja ili kada mu se posao preda sa ekrana; svaki prelazak ostaje zapisan
- rad po papiru: spisak otvorenih naloga (štampa ili upis u folder) i naknadni unos sa listića u vreme kada je stvarno točeno, uz ponovni obračun dana i spisak onoga što bi sistem zaustavio
- terminal i centar: terminal radi i bez centra; promet se skuplja i šalje kada se veza vrati, bez gubitka i dupliranja; nalozi iz centra se uvoze kao nalozi iz ERP-a, a centar dobija ishod
- spisak sastavnih delova (`sbom.cdx.json`, CycloneDX 1.5) u svakom paketu i opis bezbednosti u `docs/bezbednost.md`

Prelazak između servera je proveren sa zakupom u memoriji, a zakup i zaštita od dva aktivna servera testom nad PostgreSQL-om na GitHub-u. Nije provereno: dva prava servera, replika baze, razdelnik opterećenja, veza terminala i centra preko mreže. Nalozi iz centra se zadaju preko API-ja; ekrana za njihov unos nema. Centru se ne šalju stanje kvaliteta, bilans ni obračun.

## Krug 8: pomoć veštačke inteligencije (urađeno)

Pravilo za ceo krug: pomoćnik čita, objašnjava i predlaže; upisuje se samo ono što čovek prihvati, kroz iste provere i ista prava kao ručni unos. Komande ka opremi ne šalje i za njih nema alat.

- spisak onoga što sada traži čoveka (zaustavljen red, rezervoar koji se ne sme točiti, razlika, rok, dozvola), po hitnosti, na Pregledu
- pitanja svojim rečima, sa tabelama iz kojih je odgovor nastao i upozorenjem kada se u odgovoru pojavi broj kojeg u podacima nema
- čitanje papira: porudžbina, papirni listić, izveštaj laboratorije, dozvola i opis događaja; forma se popuni, a ono što nije sigurno je posebno označeno
- predlog redosleda poziva sa uštedom u minutima i promenom za svako vozilo
- objašnjenje razlike u bilansu i predlog uzroka
- primopredaja smene, dnevni pregled (na ekranu i mejlom) i odgovor firmi samo iz njenih podataka
- tačnost: koliko je predloga prihvaćeno bez izmene, ispravljeno i odbijeno

Bez ključa za model sve osim slika, PDF-a i odgovora firmi radi po pravilima, i to piše uz svaki rezultat. Provereno u simulaciji i nad lažnim servisom modela. Nije provereno: pravi AI model, pa ni tačnost čitanja stvarnih papira. Predlog termina je urađen u krugu 9.

## Krug 9: oprema (urađeno, bez stvarne opreme)

- uređaji se povezuju i neposredno, bez sistema automatike ili zajedno sa njim: Modbus TCP, AccuLoad III, vage MT-SICS i Toledo, konzole nivoa Veeder-Root; svaki protokol ima simulator
- pomoć pri povezivanju: tabela registara se čita iz uputstva, a očitavanje kaže šta je verovatno pogrešno i nudi ispravku
- uređaj se ne koristi dok čovek ne potvrdi da se očitavanje slaže sa pokazivačem; izmena veze poništava potvrdu
- uređaji koji se ne javljaju ili nisu potvrđeni su u spisku „Traži pažnju“, a pomoćnik ume da odgovori koji su
- predlog termina za naloge koji ga nemaju (ostatak kruga 8)

Provereno nad simulatorima, uključujući ceo utovar autocisterne preko simuliranog AccuLoad uređaja bez OPC UA servera. Nije provereno: nijedan stvaran uređaj i čitanje uputstva pravim AI modelom. Istovar preko AccuLoad drajvera nije podržan, a štampači su ostali kakvi su bili. Proba sa stvarnom opremom u prostoru je i dalje pred nama; opis je u `docs/oprema.md`.

## Krugovi 10–17 (urađeno, samo u simulaciji)

Rađeni su istovremeno i spojeni u jednu izmenu baze (`ProductRounds10To17`). Svaka funkcija ima svoje fajlove i svoje uputstvo; delovi kruga koji ne zavise od kupca su podrazumevano isključeni ako menjaju dosadašnji rad.

| Krug | Šta donosi | Uputstvo | Nije provereno |
|---|---|---|---|
| 10. Elektronske otpremnice | otpremnica iz utovara, slanje, prijem, storno i papirna zamena za portal eOtpremnica; podaci o opasnoj robi; priprema EMCS dokumenta | `docs/otpremnice.md` | ni demo ni pravi portal; slanje u EMCS nije napisano |
| 11. Nadzor rezervoara | granice, vreme do punog i praznog, alarmi sa uzrokom, sumnja na curenje, prijem koji ne staje, probe zaštite | `docs/nadzor-rezervoara.md` | pravi merači; početni pragovi nisu preporuka |
| 12. Planiranje | prognoza potrošnje sa praćenjem tačnosti, zaliha unapred, sudari, „šta ako“, plan dana | `docs/planiranje.md` | istorija stvarnog terminala |
| 13. Vozač i rad bez posade | strana za vozača bez instalacije, potpis, provera dokumenta QR kodom, raspored po komorama, pravila za rad bez posade | `docs/vozac-i-rad-bez-posade.md` | pravi telefoni; potpis nije kvalifikovan |
| 14. Održavanje | pregledi, radni nalozi, delovi, dozvole za rad, upozorenje da oprema slabi | `docs/odrzavanje.md` | usklađenost sa propisima o bezbednosti na radu |
| 15. Mešanje i kvalitet | nalozi za mešanje, najjeftinija mešavina, promena kvaliteta i robe u rezervoaru, isparenja | `docs/mesanje.md` | poređenje sa laboratorijom; akciza pri mešanju po zemljama |
| 16. Više terminala i bezbednost | centar sa preusmeravanjem naloga, druga potvrda, prijava nalogom firme, odobrenje drugog lica, istorija sa lancem heševa | `docs/vise-terminala-i-bezbednost.md`, `SECURITY.md` | pravi izdavač naloga, dva terminala preko mreže, nezavisna bezbednosna provera |
| 17. Postavljanje i obuka | koraci od prazne baze do utovara, uvoz iz tabela, uporedni rad sa starim sistemom, vežbe, uputstva | `docs/postavljanje-i-obuka.md` | uvoz iz stvarnog starog sistema; uputstva nije čitao niko sa terminala |

Predlozi i upozorenja iz svih krugova rade po pravilima, bez AI modela; model, ako postoji, samo čita i predlaže.

Zna se da još nije povezano: plan (krug 12) ne računa buduća zatvaranja rezervoara po dozvolama za rad (krug 14) ni odobrena mešanja (krug 15); odobrenje drugog lica (krug 16) obuhvata korisnike, uloge, podešavanja terminala, granice bilansa i bezbednost, a ne i granice rezervoara ni pravila za mešanje.
