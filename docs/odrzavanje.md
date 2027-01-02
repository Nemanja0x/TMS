# Održavanje opreme i dozvole za rad

Dva ekrana u meniju „Sistem“: **Održavanje** i **Dozvole za rad**. Zaštita na postrojenju ostaje u automatici. Program beleži, upozorava i ne odobrava nova točenja na zatvorenom mestu, a opremi ne šalje nikakvu komandu.

## Održavanje

**Oprema.** Dugme „Dodaj rezervoare, ruke, merila i uređaje“ pravi spisak iz matičnih podataka. Pumpe, filtere, creva i ostalo unosite sami. Za njih izaberite šta staje kada one stoje, npr. filter zatvara svoju ruku.

**Pregledi.** Rok dolazi po danima, po količini ili po broju točenja, šta se pre ispuni. Količinu i točenja program broji iz podataka računara protoka; ručni upisi i stornirana točenja se ne broje. Za količinu i broj točenja upozorenje ide na poslednjoj desetini.

**Radni nalozi.** Kvar prijavite jednom rečenicom („ruka 3 na A2 curi na spojnici“). Program nađe opremu i popuni polja, a nalog otvarate vi. Nalog se zatvara tek kada upišete nalaz i odgovorite na kontrolnu listu. Delovi se skidaju sa stanja čim ih upišete na nalog.

**Oprema van rada.** Kada na nalogu označite da je oprema van rada:

- ruka više nije aktivna, rezervoar nije u radu, a ostrvo ne prima vozila iz reda; ostrvo povlači sve svoje ruke;
- točenje koje traje se ne prekida, a program ispiše šta je u toku i koja vozila treba rasporediti ponovo;
- oprema se vraća kada se nalog zatvori ili otkaže, i to u stanje u kom je bila. Ako je zatvorena iz više razloga, vraća se sa poslednjim;
- ako neko u međuvremenu ručno vrati oznaku, program je ponovo skine i to upiše u dnevnik.

**Upozorenja da oprema slabi** računaju se po pravilima, bez AI modela: pad protoka ruke u odnosu na nju samu, česti prekidi, rast greške merila, ponovljena razlika u bilansu, uređaj koji se ne javlja, ponovljeni kvarovi i neispravne stavke sa pregleda. Uz svako stoje brojevi iz kojih je nastalo. Nalog nastaje tek kada ga prihvatite. Posle zatvorenog naloga gledaju se samo novi podaci. Pragovi su na strani „Izveštaj“; to su podešavanja programa, a ne granice iz standarda.

**Izveštaj.** Raspoloživost je deo perioda u kom oprema nije bila van rada. Vreme između kvarova je vreme u radu podeljeno brojem kvarova. Vreme popravke ide od trenutka kada je oprema stala do zatvaranja naloga. Period počinje najranije kada je oprema dodata na spisak. Trošak su delovi, sati puta cena sata i drugi troškovi, i broji se kada se nalog zatvori.

## Dozvole za rad

1. Na strani „Vrste dozvola“ unesite svoje mere i granice za gas. Dugme „Dodaj primere“ dodaje šest primera. Oni su samo polazište: granice za gas su prazne, i dok ih ne unesete rad po takvoj dozvoli ne može da počne.
2. Podnosilac traži dozvolu: šta se radi, gde, od kada do kada, koja mesta se zatvaraju i šta se isključuje.
3. Odobrava **drugo lice**, ne onaj ko je zahtev podneo ili menjao. Ako se na istom mestu u isto vreme radi još nešto, mora da upiše kako su radovi usklađeni.
4. Pre početka se potvrđuju mere, isključenja i merenje gasa. „Zatvori mesto“ sprečava nova točenja i prepumpavanja, da se ono što teče u miru završi. Rad počinje tek kada ništa ne teče.
5. Merenje gasa van granica samo prekida dozvolu. Za nastavak je potrebno novo merenje.
6. Produžava drugo lice, u okviru najdužeg trajanja.
7. Dozvola se zatvara kada je potvrđeno vraćanje svih isključenja. Istekla, a nezatvorena dozvola drži mesto zatvoreno i traži pažnju.

Dozvola se štampa u PDF na jeziku dokumenata terminala.

## AI

Sve radi i bez modela. Kada je model podešen, i kada korisnik ima pravo na pomoćnika, on čita istu rečenicu o kvaru i daje predlog koji čovek primeni ili ne. Oprema mora biti sa spiska, a naslov ne sme da sadrži broj kog u prijavi nema. Imena ljudi se modelu ne šalju, osim ako je to uključeno. Pomoćnik ima upite `odrzavanje` i `dozvole_za_rad`, i oni samo čitaju.

## Prava

`maintenance.manage`, `maintenance.report` (samo prijava kvara), `workpermits.request`, `workpermits.approve`. Na postojećem terminalu ih dodelite ulogama.

## Nije provereno

- Rad sa stvarnom opremom i na stvarnom terminalu. Točenja u proverama su iz simulacije.
- Čitanje prijave stvarnim AI modelom; u testovima je probni model.
- Upis u pravu bazu PostgreSQL. Provereno je samo da se tabele i glavni upiti prevode; migracija se pravi pri spajanju krugova.
- Da li mere, rokovi i postupak odgovaraju propisima neke zemlje. To proverava terminal.
- Program ne zna da li je energija zaista isključena ni da li je gas zaista izmeren; beleži ko je to potvrdio.
- Otvoren nalog ne sprečava pražnjenje rezervoara u kvaru prepumpavanjem; to sprečava samo dozvola za rad.
