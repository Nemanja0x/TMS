# Nadzor rezervoara i alarmi

Ekran **Roba → Nadzor rezervoara** (`/nadzor`) pokazuje koji rezervoar traži reakciju, koliko ima do granice, do punog i do praznog, i da li najavljeni prijem staje.

TMS samo upozorava. Zaštita od prepunjavanja je u automatici i mora da radi i bez TMS-a.

## Prvo podešavanje

1. Administrator daje prava: `tankwatch.operate` (potvrda i utišavanje) i `tankwatch.manage` (granice, podešavanja, probe). Gledanje ne traži posebno pravo. Na postojećoj instalaciji nijedna uloga ova prava ne dobija sama.
2. Na kartici **Granice** unesite granice iz dokumentacije rezervoara. TMS ih ne predlaže. Redosled je: nizak nizak < nizak < visok < visok visok < kritično ≤ kapacitet. Prazna granica se ne prati.
3. U **Obaveštenjima** izaberite događaj „Alarm rezervoara“ i adresu. Rok za probu zaštite stiže kroz „Ističe dozvola ili rok za izveštaj“.

## Kako alarm radi

- Nastaje kada stanje potraje koliko je zadato kašnjenje. Kritična količina se javlja odmah.
- Prestaje kada se količina vrati za povratnu razliku.
- Ostaje na spisku dok ga neko ne potvrdi, i kada prestane. Zapisuje se ko je potvrdio, kada i šta je preduzeto.
- Ako se vrati pre potvrde, ostaje isti zapis i broji se koliko puta se vratio.
- Utišavanje traži razlog i rok. Alarm ostaje na spisku, ali ne šalje obaveštenja. Kritična količina ne može da se utiša.
- Kada je pređena viša granica, niža se ne javlja kao nov alarm.
- Kada odjednom nastane mnogo alarma, šalje se jedna zbirna poruka. Kritični se i tada šalju posebno.

## Šta se još prati

- **Neočekivano kretanje.** Rezervoar nema otvoren utovar, istovar, prepumpavanje, brod, cevovod ni prijem aditiva, a promeni se više od praga u zadatom vremenu. Uz otvorenu operaciju javlja se samo promena suprotnog smera. Posle operacije se čeka da se roba smiri.
- **Izgubljeno merenje.** Količina, protok i vremena tada pišu „ne zna se“. Stari alarmi se ne gase, jer se ne zna da li je stanje prošlo.
- **Zamrznuto merenje.** Vrednost se ne menja dok traje prepumpavanje, brod, cevovod ili prijem aditiva. Za utovar i istovar cisterni se ne proverava, jer TMS iz odobrenja ne zna da li roba već teče. Provera u miru postoji, ali je isključena.
- **Najavljeno, a ne staje.** Najavljena količina se poredi sa slobodnim prostorom do najniže unete gornje granice, a bez granica do kapaciteta. Brod bez izabranog rezervoara poredi se sa zbirom prostora u svim rezervoarima za tu robu.

## Događaj i uzrok

Povezani alarmi se spajaju u jedan događaj: isti rezervoar, ista operacija, istovremeni gubitak merenja ili dva rezervoara sa istom robom od kojih jedan opada, a drugi raste. Uz događaj stoje verovatan uzrok, dokazi i šta prvo proveriti. Sve se računa po pravilima, bez AI modela. Pomoćnik na pitanje o alarmima vraća isti spisak.

Uzrok je procena. TMS ne može da potvrdi curenje.

## Zabrana novih točenja

U opštim podešavanjima, podrazumevano isključena. Kada je uključena, TMS dok traje alarm „kritična količina“ ne odobrava nov utovar, istovar, pretovar broda ili cevovodom, prijem aditiva ni prepumpavanje **u** taj rezervoar. Prepumpavanje **iz** njega ostaje dozvoljeno, da bi prepun rezervoar mogao da se isprazni. Započete operacije se ne prekidaju.

Zabrana zavisi od unete kritične granice i od merenja. Bez njih ne radi.

## Nije provereno

- Rad sa pravim meračima. Isprobano je samo sa simulacijom i probnim meračem u testovima.
- Da li podrazumevani pragovi (1.000 L za 12 h, čitanje na 15 s i ostali) odgovaraju stvarnom terminalu. Oni su početna vrednost, a ne preporuka iz standarda. Šum merača i zagrevanje suncem mogu tražiti veći prag.
- Rad nad PostgreSQL-om: tabele su opisane, a migracija se pravi pri spajanju krugova.
- Predviđanje izdavanja do prijema: ne računa se, pa upozorenje „ne staje“ može biti prestrogo.
- Granice i probe nisu upoređene ni sa jednim standardom ili propisom.
