# Poređenje sa skeniranim „Procedurama rada TMS sistema"

Sedam PDF-ova iz foldera „02.1 TAS procedure" su skenovi bez teksta, položeni za 90°. Pročitani su prepoznavanjem teksta (Tesseract, srpski latinica) uz okretanje strana, pa upoređeni sa poglavljem 3.7 Funkcionalnog opisa.

## Rezultat

| Procedura | Strana | Reči koje postoje i u poglavlju 3.7 |
|---|---|---|
| Utovar autocisterni | 10 | 94 % |
| Povraćaj robe | 6 | 92 % |
| Istovar biokomponente | 6 | 90 % |
| Aditiviranje | 6 | 89 % |
| Istovar derivata iz autocisterni | 8 | 87 % |
| Utovar vagon cisterni | 8 | 77 % |
| Istovar vagoncisterni | 10 | 69 % |

Procedure su po sadržaju izvor poglavlja 3.7: isti koraci, isti redosled. Ono što se ne poklapa su potpisne strane, zaglavlja i strane koje prepoznavanje teksta nije dobro pročitalo. Kod dve železničke procedure je takvih strana više; u proceduri istovara vagona pregledane su i ručno, kao slike. **Nije svaka strana svih sedam dokumenata pregledana ručno**, pa ovo poređenje ne isključuje sitne razlike u formulacijama.

## Šta skenovi imaju, a tekst nema

**Izgled izveštaja „Obračun zaprimljene količine"** (procedura istovara vagona, razrada tačke 05). U Funkcionalnom opisu je na tom mestu samo slika. Izveštaj poredi deklarisanu količinu sa količinom po mernom skidu i po vagi, uz dozvoljeno odstupanje, i ima tabelu po vagonu sa oznakom reklamacije i obrazloženjem.

Ugrađeno: poređenje deklarisano / merni skid / vaga (razlika u L15, kg i %), dozvoljeno odstupanje i oznaka kada je prekoračeno, gustina u rezervoaru pre prijema i računska posle prijema. Isti prikaz postoji i kod istovara autocisterni (merilo u odnosu na deklarisano), jer procedura traži „isti prikaz podataka kao kod istovara VC".

Dozvoljeno odstupanje od **0,15 %** je izvedeno iz primera na slici (26 L15 na 17.000 L15; 21,225 kg na 14.150 kg) i podesivo je (`Tms:AllowedDeviationPercent`). Treba potvrditi da je to važeća vrednost.

## Šta je propušteno u prvoj rundi, a sada je dodato

Delovi poglavlja 3.7.1 „Istovar BK" i „Aditiviranje" nisu bili pročitani u prvoj rundi. Posle čitanja:

- **Dodatak pri istovaru** je 10 % (procedura za biokomponente i uputstvo za vagon pretakalište); ranije je bilo pretpostavljeno 2 %.
- **Knjiženje prijema bez slanja u ERP**: operater može izabrati da se podaci ne šalju, pa se knjiži ručno.
- **Prijem aditiva iz IBC kontejnera**: nalog, automatska dodela rezervoara, provera slobodnog kapaciteta, početne i završne mere, primljeno = razlika zapremine, izveštaj o prijemu aditiva, bez slanja u ERP.
- **Utrošak osnovnog derivata i aditiva** je dodat u poruku o otpremi prema ERP-u.

## Šta iz procedura i dalje nije urađeno

- Uslužno aditiviranje aditivom kupca (u nalogu stižu šifra osnovnog derivata i šifra aditiva).
- Recepture sa masenim i zapreminskim udelom i pregled svih izmena receptura unazad; trenutno se beleži samo da je proizvod izmenjen i ko ga je izmenio.
- Prijem naloga za aditive i železničkih naloga iz ERP-a.
- Slanje rasporeda vagona po mestima u sistem automatike (izbor derivata po mestu na koloseku).
- Prijava operatera karticom na terminalu kod železničke vage.
- Periodično (na sat) čuvanje mera rezervoara i izbor mere posle perioda stabilizacije; trenutno se mere uzimaju na početku pretakanja i na zahtev operatera.
