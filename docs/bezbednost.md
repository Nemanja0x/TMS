# Bezbednost

Šta program radi, šta ostaje na onome ko ga postavlja i šta nije urađeno. Opisano je stanje koda; nezavisna provera bezbednosti nije rađena i program nema nijedan sertifikat.

## Šta program radi

- **Prijava.** Lozinke i PIN-ovi vozača se čuvaju samo kao heš. Pravila za lozinke, rok važenja i zaključavanje posle pogrešnih pokušaja su u `Security`. Svaka prijava, neuspela prijava i odjava ostaje zapisana.
- **Prava.** Svaka izmena traži pravo navedeno uz rutu; spisak daje `GET /api/routes`. Ključ kioska i ključ terminala prema centru su uski: vide samo rute koje ih izričito navode.
- **Zahtevi iz pregledača.** Izmena uz kolačić prijave mora nositi zaglavlje `X-Tms-Client`, pa je strana sa druge adrese ne može poslati u ime korisnika.
- **Trag.** Izmene koje rade korisnici ostaju u istoriji izmena, sa vrednostima pre i posle. Radnje operatera i prelasci između servera su u dnevniku.
- **Dva servera.** Server koji je izgubio posao ne može da upisuje: baza odbija njegove transakcije.
- **Oprema.** Uzemljenje, prepunjavanje i ventili su posao PLC-a. Program odobrava i beleži.
- **Veze napolje.** Webhook i veza sa centrom traže HTTPS, osim ako se HTTP izričito dozvoli. OPC UA veza može da bude potpisana i šifrovana (`docs/opc-ua.md`).
- **Greška umesto lažnog uspeha.** Adapter koji nije napisan vraća 501.

## Pomoćnik i AI model

Dok u `Assistant:ApiKey` nema ključa, ili je `Integration:Assistant` u simulaciji, ništa ne izlazi iz mreže. Kada je uključen:

- **Šta izlazi**: pitanje ili papir koji je korisnik dao i tabele potrebne za odgovor (stanje rezervoara, nalozi, promet, razlike), zajedno sa nazivima firmi i registracijama.
- **Imena ljudi** iz evidencije se u tekstu zamenjuju oznakom (`Osoba-12`) i vraćaju tek u odgovoru, osim ako se uključi `SendNames`. Papir i slika idu kakvi jesu, sa svime što na njima piše.
- **Lozinke, PIN-ovi i ključevi** se modelu ne šalju; alati za njih ne postoje.
- **Alati modela samo čitaju.** Predlog se upisuje tek kada ga čovek prihvati, uz njegovo pravo na tu radnju. Uputstvo sakriveno u papiru zato može da pokvari predlog, ali ne i da nešto upiše; zbog toga predlog treba pročitati pre prihvatanja.
- **Odgovor firmi** se sastavlja samo iz podataka te firme i ne šalje se sam.
- **Čuvanje**: zadaci i papiri `KeepDays` dana u bazi terminala. Koliko ih čuva pružalac modela zavisi od ugovora; podrazumevani model traži 30 dana.

## Šta ostaje na onome ko postavlja

- Odluka da li podaci terminala smeju da idu pružaocu AI modela, i zaštita ključa za model.
- HTTPS ispred servisa (`docs/postavljanje-windows.md`, odeljak 6).
- Nalog servisa i nalog baze sa najmanjim potrebnim pravima; zaštita fajla `appsettings.Production.json`, u kom su lozinka baze i ključevi uređaja.
- Šifrovanje diska i rezervnih kopija. Program podatke u bazi ne šifruje.
- Odvajanje mreže automatike od poslovne mreže.
- Zaštita foldera sa ključevima prijave i foldera sa spiskom za rad bez sistema, u kom su imena vozača i kupci.

## Poznata ograničenja

- Druga potvrda, prijava nalogom firme (OpenID Connect) i odobrenje drugog lica postoje, ali su isključeni dok ih administrator ne uključi (`docs/vise-terminala-i-bezbednost.md`). Direktne veze sa Active Directory-jem (LDAP) nema.
- Ključ uređaja koji nije kiosk ni terminal može da čita sve podatke; prava ograničavaju samo izmene.

## Sastavni delovi

Svaki paket sadrži `sbom.cdx.json`, spisak biblioteka sa verzijom, otiskom i licencom (CycloneDX 1.5). Za BouncyCastle i Workstation.UaClient licenca je tekst u paketu, pa u spisku stoji adresa; proveravaju se ručno. Spisak obuhvata NuGet i npm pakete, a ne i sam .NET, PostgreSQL i Windows.

## Prijava propusta

Propust ne objavljivati u javnoj prijavi na GitHub-u. Postupak i mesto za kontakt su u fajlu `SECURITY.md` u korenu repozitorijuma.
