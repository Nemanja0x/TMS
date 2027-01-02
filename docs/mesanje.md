# Mešanje i druge vrste robe

Ekran **Mešanje** je u grupi „Roba“. TMS vodi evidenciju, proverava i odobrava. Pumpe, ventile i mešalicu vodi automatika; TMS im ne šalje komande.

Dva prava: `blending.manage` (nalozi, očitavanja, zahtevi) i `blending.approve` (odobravanje, otkazivanje, pravila).

## Mešanje u rezervoaru

1. **Nacrt**: odredišni rezervoar i sastojci: iz kog rezervoara, čija roba i koliko, na 15 °C. Robu koja je već u odredištu ne navodite; program je računa sam.
2. **Odobren**: provera gleda mesto, količinu po vlasniku, dozvoljene sastojke, kvalitet izvora i račun mešavine. „Zaustavlja“ mora da se ispravi. „Traži razlog“ prolazi samo uz razlog koji ostaje zapisan.
3. **Prepumpava se**: od ovog trenutka se iz odredišnog rezervoara ne toči. Za svaki sastojak se upisuje stvarna količina i ona se odmah knjiži.
4. **Meša se**, pa **čeka uzorak**: uzorak se unosi na ekranu Kvalitet.
5. **Pušten**: kada laboratorija pusti uzorak uzet posle mešanja, nalog se zatvara sam.

Knjiženje je običan transfer: količina silazi sa izvornog sublot-a, a na odredištu nastaje nov sublot istog vlasnika. Zbir po vlasniku se ne menja. Ako je sastojak druga roba, ta količina se od tada vodi kao roba odredišnog rezervoara.

**Otkazivanje** vraća sve količine na iste sublot-ove. To je za pogrešan unos. Nije moguće kada je deo mešavine već istočen.

Mešanjem se akciza ne obračunava; obračun nastaje pri otpremi, po stopi proizvoda koji se izdaje. Nalog pokazuje i koliko je biogoriva u sastojcima, a koliko će bilans mase računati po matičnim podacima odredišne robe. Ako se razlikuju, ispravite udeo biogoriva uz robu.

## Račun kvaliteta

Račun **nije rezultat laboratorije** i ne može da pusti robu.

| Osobina | Kako se računa |
| --- | --- |
| Gustina, sadržaj FAME, etanola ili benzena | po zapremini |
| Sumpor | po masi |
| Tačka paljenja, viskoznost, oktanski broj, napon pare i sve ostalo | približno; ne poredi se sa granicom |
| Osobina za koju upišete tabelu indeksa | indeks se meša po zapremini, pa se iz tabele čita vrednost |

Tabelu indeksa upisuje terminal, sa izvorom. Van tabele se ne nagađa. Ako nekom sastojku nedostaje rezultat, nema ni broja za mešavinu.

## Najjeftinija mešavina i predlozi

Na kartici **Predlozi** program traži najjeftiniju mešavinu u granicama, za raspoložive količine i cene. Pokazuje koja granica određuje cenu i koliko bi mešavina bila jeftinija bez nje. Kada rešenja nema, piše koja granica smeta i dokle se stiže.

Za rezervoar čije je poslednje ispitivanje van granica program predlaže koliko dobre robe treba dodati ili u šta se roba može spustiti. Ušteda se računa samo ako su upisane obe cene. Predlozi nastaju po pravilima, **bez AI modela**. Pomoćnik ih daje na pitanje o mešanju.

Od predloga se pravi samo nacrt ili zahtev. On prolazi iste provere i prava kao ručni unos.

## Promena kvaliteta i povratak u preradu

Zahtev ima razlog i ne menja zalihe. Knjiži ga tek odobrenje. Ako je odredište isti rezervoar, ceo sadržaj menja vrstu i rezervoar se skida sa ruku koje su točile staru robu. Posle promene se čeka nov uzorak, osim ako zahtev kaže drugačije. Odobrena promena može da se poništi dok se nova roba nije trošila.

## Promena robe u rezervoaru i prethodni teret

Promena robe počinje samo za rezervoar koji je po knjigama prazan. Rezervoar je van rada dok se ne potvrde svi koraci i ne upiše potvrda o čišćenju. Posle toga ga ponovo dodelite rukama. Spisak pokazuje poslednje tri robe.

Matricu spojivosti unosi terminal. Par koji nije upisan nije dozvoljen sam po sebi.

Ista provera postoji za komore cisterni i za vagone. **Podrazumevano je isključena**; uključuje se u Pravilima. Kada je uključena, utovar ne počinje ako je prethodni teret nepoznat, nespojiv ili bez potvrde o čišćenju. TMS zna za točenja na ovom terminalu i za izjave koje upišete; za teret natočen drugde zna samo iz izjave.

## Mešanje na liniji

Provera receptura javlja zbir udela koji nije 100 %, rezervoar koji nije dodeljen i dozu koja nedostaje.

Merni listić nosi samo ukupnu količinu. Zato se količine po sastojku prepisuju sa računara protoka. Dok ih nema, za dva sastojka različite gustine program daje procenu iz mase i zapremine. Procena se ne ocenjuje. Dozvoljeno odstupanje upisuje terminal. Poređenje ništa ne preknjižava.

## Osobine robe

UN broj, klasa, pakovna grupa, temperatura, pritisak, grejanje, azot i najveće zauzeće upisuju se iz bezbednosnog lista i uputstava terminala. Kada poslednji podatak izađe iz granica, to se vidi na ekranu i u „Traži pažnju“. Temperatura stiže i sa merača. Pritisak, azot i grejanje se upisuju ručno. Za tečni gas su pritisak i zauzeće samo podaci; količina se iz njih ne računa.

## Isparenja

Procena je pretočena količina puta koeficijent koji upisuje terminal, umanjena za vraćene pare u vreme kada je upisano da jedinica radi. **Nije zvaničan obračun** i ne može da zameni propisanu metodu. Vraćena tečnost se beleži, ali ne knjiži na zalihe.

## Nije provereno

- Na stvarnom terminalu, sa stvarnim pumpama, mešalicom i laboratorijom. Provereno je samo na podacima simulacije.
- Račun nije poređen sa stvarnim laboratorijskim rezultatima mešavina. Skupljanje zapremine pri mešanju se zanemaruje.
- Količine po sastojku se ne čitaju sa računara protoka; upisuju se ručno.
- Pravila akcize i carine za mešanje i promenu vrste robe u pojedinoj zemlji. Pre upotrebe pitajte svog savetnika.
- Nazivi „gustina“, „sumpor“ i sl. prepoznaju se po reči, na srpskom i engleskom. Za drugi naziv upišite pravilo.
