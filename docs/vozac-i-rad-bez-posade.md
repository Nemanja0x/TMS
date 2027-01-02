# Vozač na telefonu i rad bez posade

Ekrani su u grupi **Prevoz**: **Vozači na putu**, **Raspored po komorama** i **Rad bez posade**. Ništa od ovoga ne traži AI model. Predlozi i odgovori nastaju po pravilima.

> Strana nije otvorena na stvarnom telefonu, a QR kod nije skeniran kamerom. Terminal bez posade nije isproban. Spisak je u delu „Nije provereno“.

## Veza za vozača

1. Na **Vozači na putu → Podešavanja** unesite javnu adresu strane (HTTPS) i bezbednosno obaveštenje.
2. Kod naloga ili termina izaberite **Napravi vezu**. QR kod i adresa se vide samo tada. Vezu šaljete sami; servis je ne šalje vozaču.
3. Vozač otvara stranu bez instalacije i bez prijave, na srpskom ili engleskom.

Vozač vidi samo svoju vožnju: termin, mesto u redu i procenu čekanja, ostrvo na koje je pozvan, robu po komorama, dozvole kojima ističe rok, bezbednosno obaveštenje, pregled cisterne i dokumente posle utovara.

Zaštita:

- Token je nasumičan, od 32 bajta. U bazi je samo njegov heš, sa rokom. Nova veza gasi staru, a operater može da je opozove.
- Token stoji iza znaka `#`, pa ga pregledač ne šalje u adresi. Servisu ide u zaglavlju `X-Driver-Token`. Ne upisuje se u dnevnik servisa.
- Pogrešni pokušaji se broje i blokiraju.
- Ako vozač ima PIN, traži se pre svake radnje. Važe iste blokade kao u čekaonici. **Bez PIN-a, radnje može da uradi svako ko ima vezu.**
- Prijava u red sa telefona je podrazumevano isključena. Servis tada ne zna da li je vozilo stvarno stiglo.

Pitanja vozača se prepoznaju na srpskom (latinica), engleskom i nemačkom. Odgovor je na srpskom ili engleskom, samo iz podataka o toj vožnji. Ostali jezici i ćirilica se ne prepoznaju; tada strana kaže šta može da se pita.

## Raspored po komorama

Predlog poštuje kapacitet komore, dozvoljeno punjenje, najveću masu vozila i zabrane mešanja. Granice i zabrane unosite vi; servis nema ugrađen spisak. Kada podatka nema, piše **nije provereno**.

- Osovinsko opterećenje je uprošćen račun sa dva oslonca po jedinici. Ne zamenjuje vagu.
- Prethodna roba se zna samo iz utovara na ovom terminalu. Za ostalo se upisuje izjava vozača.
- Raspored ulazi u nalog tek kada ga operater prihvati, dok je nalog još samo otvoren. Provere se tada ponavljaju.

## Potpis i provera dokumenta

Potpis prstom se čuva uz dokument, sa vremenom i otiskom sadržaja (SHA-256). Ako se dokument kasnije promeni, kartica **Potpisi** to pokazuje.

Kada je uneta javna adresa, novi dokumenti dobijaju QR kod. Javna strana kaže samo da li je dokument izdat, promenjen ili povučen. Ona proverava zapis u servisu, a ne papir: kod može da bude prepisan na drugi papir.

**Ovo nije kvalifikovani elektronski potpis ni pečat.**

## Rad bez posade

Podrazumevano je isključen. Plan određuje dane i vreme, robu, prevoznike, najveću količinu, obavezne provere i dežurnu osobu.

- Provere važe pri ulasku u red, dodeli ostrva i početku utovara. Nalog koji ne sme da se utovari čeka sa razlogom.
- Nova odobravanja prestaju zadati broj minuta pre kraja, ili odmah na **Obustavi**. Utovar koji je u toku se ne prekida. Delimično utovareno vozilo čeka posadu.
- **Posada je tu** vraća običan rad na određeno vreme.
- Kada vozilo stoji predugo, nastaje upozorenje. Ako ga niko ne preuzme na vreme, prosleđuje se sledećoj osobi. Obaveštenja idu kroz postojeće kanale, pod vrstom za rokove. Servis ne zove telefonom.

Servis zaustavlja samo svoja odobravanja. Uzemljenje, prepunjavanje, gasovi i hitno zaustavljanje ostaju u automatici terminala. Da li terminal sme da radi bez posade odlučuje njegov vlasnik po propisima.

## Podaci o prevozu

Kod naloga se preuzima JSON sa učesnicima, vozilom, vozačem i robom. To je neutralan oblik, osnova za kasnije povezivanje. Nije usklađen sa eFTI ni eCMR.

## Prava

`driver.links`: veze, podešavanja i potpisi. `unattended.manage`: planovi rada bez posade. Obustavu i preuzimanje upozorenja sme i ko ima `queue.manage`. Granice vozila i zabrane traže `master.edit`, a raspored `shipments.edit`. Nova prava ima samo administrator dok ih ne dodelite drugim ulogama.

## Nije provereno

- Stvarni telefoni, kamera i QR kod, potpis prstom na ekranu.
- Terminal bez posade, stvarna dežurna služba i dostava obaveštenja.
- Osovinsko opterećenje prema stvarnoj vagi.
- PostgreSQL: nove tabele su opisane, ali migracija se pravi pri spajanju krugova.
- Nijedan državni ni evropski sistem za elektronske prevozne isprave.
- Podaci u probnom primeru su izmišljeni i nisu granice iz propisa.
