# Plan i prognoza

Ekran: **Roba → Plan i prognoza** (`/plan`). Servis računa šta će izaći, koliko će robe ostati, gde se radovi sudaraju i šta danas treba uraditi. Račun je po pravilima i radi bez AI modela. Nijedan model se ne trenira.

## Odakle su brojevi

- **Istorija**: otprema kamionima i vagonima, sabrana po danu i robi. Transakcije se čitaju jednom, a posle toga samo poslednjih sedam dana, jer se točenje može naknadno poništiti.
- **Već poznato**: otvoreni nalozi, termini i prodajne porudžbine (osim ugovora). Porudžbina bez dana utovara deli se ravnomerno do isteka.
- **Brodovi, cevovod, vozovi i prepumpavanja**: samo iz najava i naloga, ne iz istorije.

Naručena roba bez najavljenog dolaska nije uračunata u zalihu unapred. To piše uz predlog porudžbine.

## Prognoza

| Istorije ima | Kako se računa |
|---|---|
| manje od 7 dana | prognoze nema; računa se samo zakazano, i to piše |
| 7 do 27 dana | prosek tih dana |
| 28 dana i više | prosek poslednje četiri nedelje i dan u nedelji; od 56 dana i kretanje |

Kretanje ulazi najviše do polovine, da jedan neobičan mesec ne povuče ceo plan. Ako je zakazano više od prognoze, važi zakazano. Raspon je iz greške istog računa na ranijim danima: u osam od deset provera stvarna otprema je bila u njemu.

Praznici i vreme nisu uračunati.

## Zaliha i porudžbina

Stanje se računa sat po sat. Otprema ide prvo iz rezervoara dodeljenih rukama. Za svaku robu se vidi kada pada ispod sigurnosne zalihe, kada je nestaje i kada bi je nestalo uz najveću potražnju.

**Naručiti najkasnije** je dan kada zaliha pada ispod sigurnosne, umanjen za rok isporuke. Rok isporuke unosi korisnik u **Podešavanja plana**; bez njega tog dana nema. Količina pokriva zadat broj dana i ne prelazi slobodno mesto.

Za prijem koji ne staje piše koliko litara nema mesta i od kada ga ima.

## Vremenska linija

Brodovi, cevovod, vozovi, istovari, prepumpavanja i termini su na istoj liniji. Sudar je crven i ima znak `!`. Prepoznaju se: nema mesta, pogrešan rezervoar, manjak za otpremu, dva broda na vezu, dva posla na istom rezervoaru, zaustavljen utovar, kašnjenje serije, previše vozila, vozilo bez robe ili ruke i previše vagona.

## Šta ako

Brod, serija ili voz kasni, rezervoar je van upotrebe, ruka ili ostrvo su u kvaru, potražnja je veća ili manja. Račun radi nad kopijom i ne upisuje ništa. Rezultat je razlika u odnosu na sadašnji plan.

## Plan dana

Svaka stavka ima razlog i uštedu. Čovek prihvata ili odbija jednu po jednu.

| Stavka | Šta radi prihvatanje | Potrebno pravo, pored prava za planiranje |
|---|---|---|
| Prepumpavanje | pravi nalog za transfer; pumpu pokreće rukovalac | istovar i transfer |
| Termin | otkazuje stari i zakazuje nov termin; prevozniku javlja čovek | termini |
| Redosled serija | pomera seriju jedno mesto ranije | brodovi i cevovod |
| Ljudi, nabavka, savet | samo beleži odluku | nema |

Provere su iste kao pri ručnom unosu. Ako služba odbije radnju, stavka ostaje otvorena. Nijedna stavka ne šalje komandu opremi. Savet o broju ljudi postoji samo ako su upisani ljudi na dan i vozila po čoveku.

## Tačnost

Svaka prognoza se čuva i poredi sa otpremom kada dan prođe: greška, stalno odstupanje i koliko često je otprema bila u rasponu, za 1, 7 i 14 dana unapred. Pri prvom računu isti račun se pušta i nad poslednja 42 dana. Ti redovi su označeni kao **proba unazad**, jer prognoza tada nije zaista napravljena unapred.

## Kada se računa

Jednom na sat (može da se promeni), posle izmene podešavanja, posle odluke o stavci i na dugme **Ponovo izračunaj**. Ekran, „Traži pažnju“ i pomoćnik čitaju sačuvan plan. Izmena naloga se zato vidi tek posle sledećeg računa. Plan stariji od jednog dana ne daje upozorenja.

Pomoćnik odgovara na pitanja „prognoza“ i „plan dana“.

## Nije provereno

- Prognoza nije poređena sa istorijom stvarnog terminala, pa stvarna greška nije poznata. Podaci na prikaznom terminalu su izmišljeni.
- Rokovi isporuke, sigurnosna zaliha i vremena rada u prikazu su primeri, a ne preporuke.
- Trajanje prijema je ravnomerno raspoređeno. Priprema cevovoda, slaganje robe i čekanje laboratorije nisu uračunati.
- Roba koja čeka puštanje računa se u zalihu, a količina piše posebno.
- Tabele za PostgreSQL su opisane u kodu, ali račun nije pokrenut nad PostgreSQL bazom.
- Istorija iz starog sistema nema ekran za unos.
