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

## Krug 5: železnica, brodovi i cevovod

- dopune železnice: prijem naloga iz ERP-a, raspored vagona
- pristan: najava broda, kontrolna lista, vreme stajanja i prekostojnica
- cevovod: serije i predaja robe

## Krug 6: propisi po zemljama

- paketi po zemlji: akcizni dokumenti i njihov broj, prijave
- poreklo biogoriva i bilans mase
- obuke, dozvole i ispravnost vozila kao uslov za ulazak

## Krug 7: rad bez prekida

- lokalni čvor na terminalu koji radi i bez veze sa centrom
- naknadni unos točenja obavljenog bez veze
- rezervni server i proba prelaska na njega
- spisak sastavnih delova programa (SBOM) i objavljen opis bezbednosti

## Krug 8: pomoć veštačke inteligencije

- pitanja rečima nad podacima terminala, sa vezom ka zapisima iz kojih je odgovor
- predlog redosleda poziva i termina, i objašnjenje gubitaka
- čovek odobrava svaki predlog; komande ka opremi AI ne šalje

## Krug 9: oprema

- biblioteka drajvera za računare protoka, merače nivoa, vage i štampače, svaki sa simulatorom
- proba u prostoru sa stvarnom opremom; do tada je oprema označena kao neisprobana
