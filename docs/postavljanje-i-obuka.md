# Postavljanje i obuka

Ekrani su u meniju **Sistem**: Postavljanje, Obuka i Uputstva.

## Postavljanje

Devet koraka vodi od prazne baze do prvog probnog utovara: terminal, kompanije, roba i proizvodi, rezervoari, ostrva i ruke, vozila i vozači, korisnici, priključci, probni utovar. Kompanije su pre robe jer svaka roba mora da ima vlasnika.

- Stanje koraka se svaki put računa iz podataka. Nema dugmeta „urađeno“, pa postavljanje može da se prekine i nastavi bilo kada.
- „Zaustavlja rad“ znači da bez toga utovar ne može, na primer ruka bez rezervoara za jednu komponentu. „Proverite“ je nedostatak koji ne zaustavlja rad.
- Preskočiti se može samo ono što terminal zaista ne mora da ima (npr. železnička vaga), uz razlog. Ko je to odlučio ostaje zapisano.
- Simulacija se vidi kao simulacija: probni utovar urađen u njoj ne završava korak.

## Tabele

Iz Excela (.xlsx) ili CSV-a se uvoze roba, proizvodi sa sastavom, rezervoari, ostrva, ruke i promet starog sistema. Kompanije, lica, prikolice, vozila i porudžbine su na ekranu Uvoz iz tabele.

1. Program prepoznaje kolone po srpskom i engleskom nazivu. Ono što je prepoznao samo po delu naziva označi sa „proverite“, a svaku kolonu možete da promenite.
2. Jedinica se čita iz zaglavlja („Kapacitet (m³)“) ili uz broj („500 m3“): L, hL, m³, kg i t. Masa se preračunava preko gustine robe. Gustina manja od 2 se čita kao kg/L. Dvosmislen broj, npr. „9.000“ litara, se odbija umesto da se pogađa.
3. Pre upisa se vidi šta je novo, šta se menja i šta nije ispravno. Sa jednom greškom se ne upisuje ništa.
4. Upis ide kroz iste provere kao ručni unos.

Redosled: roba, proizvodi, rezervoari, ostrva, ruke. Sastav proizvoda se piše ovako: `Dizel bazni 93 %; FAME 7 %; Aditiv 300 ml/m3`. Početno stanje rezervoara se ne uvozi, nego se unosi na ekranu Zalihe i poravnanje.

Spisak koji nije u tabeli možete da nalepite ili dodate kao PDF ili sliku. Pomoćnik pravi predlog koji se pre upisa ispravlja ćeliju po ćeliju. PDF i slika traže podešen AI model; bez njega se čita samo nalepljena tabela.

## Uporedni rad i prelazak

Promet starog sistema (dan, broj naloga, roba, količina) se poredi sa TMS-om po danu, robi i nalogu. Dozvoljenu razliku zadajete sami; 0,1 % je samo početna vrednost na ekranu.

Razlika je „objašnjena“ samo kada se razlog vidi u podacima: drugi dan, količina na temperaturi robe, poništen utovar. Sve ostalo ostaje otvoreno, a tamo gde TMS ne zna uzrok, tako i piše. Poređenje ne menja nijedan podatak.

Uslove za prelazak potvrđuje čovek i zapisuje se ko je i kada. Uslov koji TMS može da proveri ne može da se potvrdi dok podaci govore suprotno. Ako kasnije prestane da važi, pojavljuje se u „Traži pažnju“. Možete dodati i svoje uslove.

## Obuka

Šest vežbi: redovan utovar, ruka staje, kvalitet nije pušten, kredit prekoračen, vozač bez dozvole, pogrešan merni listić. Radi se na istim ekranima kao u pravom radu.

- Svaka vežba dobija **odvojen probni terminal**: svoje skladište u memoriji, svoju simuliranu opremu i izmišljene podatke. Sa pravim podacima nema zajedničku vezu. U pravu bazu se upisuje samo ko je šta vežbao, koraci, greške i ocena.
- Dok vežba traje, na vrhu svakog ekrana piše VEŽBA. Radnje koje nisu deo vežbe (korisnici, uređaji, podešavanja) servis odbija.
- **Vežbe rade samo kada je servis ceo u simulaciji.** Ako je makar jedan priključak pravi, servis ih odbija i to ne može da se isključi. Za obuku uz pravi rad instalirajte poseban servis. Izuzetak je AI model, jer on ne dira opremu ni podatke.
- Korak se priznaje iz podataka, a ne na reč. Ocena počinje od 100: greška skida 20, pomoć 5. Položeno je kada su urađeni svi koraci i ocena je bar 70. Ti brojevi su naš izbor, a ne propis.
- Istovremeno može da vežba pet ljudi. Vežba se zatvara posle dva sata bez rada i kada se servis ponovo pokrene.

Prava: „Postavljanje terminala, uporedni rad i zapisi o obuci“ i „Vežbe na probnom terminalu“. Posle nadogradnje ih ima samo administrator; ostalima ih dodelite na ekranu Korisnici i role.

## Uputstva

Kratke strane za operatera, vozača i administratora, na srpskom i engleskom, sa pretragom. Nalaze se u `src/Tms.Application/Features/Onboarding/Guides`. Na pitanje „kako da...“ pomoćnik odgovara iz njih i daje vezu na stranu, i bez AI modela.

## Nije provereno

- Čitanje PDF-a i slike nije isprobano sa stvarnim AI modelom, samo sa podmetnutim odgovorom.
- Prepoznavanje kolona je isprobano na tabelama koje smo sami napravili, a ne na izvozu iz stvarnog starog sistema.
- Uporedni rad nije isproban na stvarnom terminalu.
- Vežbe niko osim nas nije radio; trajanje i težina su procena.
- Novi ekrani su provereni testovima komponenti, a nisu otvarani u pregledaču uz pokrenut servis.
- Na ekranima Neprekidnost i Akcize dokument se otvara u novom prozoru bez oznake vežbe. Oni nisu deo nijedne vežbe; servis tada vraća dokument pravog servisa, samo za čitanje.
- Upis u PostgreSQL nije isproban: tabele su opisane, a migracija se pravi pri spajanju.
- Uputstva nije pregledao niko sa terminala. Ne zamenjuju uputstva za bezbedan rad.
