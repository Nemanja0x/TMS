# Elektronske otpremnice i akcizne poruke

Ekran: **Propisi → e-Otpremnice**. Za svaku izmenu treba pravo „propisi“ (`compliance.manage`).

## Kako radi

1. Kada se utovar završi, TMS pravi nacrt otpremnice. Uzima robu, količinu na 15 °C, masu, gustinu, vozilo, vozača, kupca i mesto isporuke. Ako nalog ima više primalaca ili mesta isporuke, nastaje po jedna otpremnica za svako.
2. TMS proverava da li je otpremnica potpuna. Ako nije, piše tačno šta nedostaje. Nepotpuna se ne šalje.
3. Čovek je šalje. Može da se podesi da potpuna otpremnica ide sama.
4. Poruka čeka u redu i šalje se u pozadini. Ako veza pukne, TMS prvo pita portal za istu oznaku zahteva. Zato se ista otpremnica ne pravi dva puta.
5. Promene sa portala (potvrda prijema, prijemnica) TMS čita redom i upisuje u istoriju.

Podaci firmi (PIB, matični broj, adresa) unose se jednom, na kartici „Podaci firmi“.

### Stanja

nacrt, šalje se, poslata, primljena, prihvaćena, delimično prihvaćena, odbijena, greška, papirna, stornirana.

### Ulazne otpremnice

Stižu sa portala ili se upisuju ručno. Vezuju se za nalog prijema po broju dokumenta dobavljača. Prvo se potvrđuje fizički prijem, pa se šalje prijemnica. Količine se nude iz merenja na prijemu, a čovek ih potvrđuje. Uz odbijenu količinu mora da stoji razlog.

### Papirna zamena

Kada nema struje ili interneta, otpremnica se izdaje na obrascu, a njen broj (dva slova i 9 cifara) upisuje se u TMS. Kada veza proradi, ista otpremnica se unosi u portal sa tim brojem. Ako je portal prvu poruku ipak primio, TMS to prepozna i ne šalje drugu.

### Podešavanja

| Podešavanje | Početna vrednost |
|---|---|
| Otpremnica nastaje sama posle utovara | isključeno |
| Potpuna otpremnica se šalje bez čekanja | isključeno |
| Izlazna rampa čeka poslatu ili papirnu otpremnicu | isključeno |
| Potvrda prijema | 3 radna dana |
| Prijemnica | 8 dana od potvrde |
| Odgovor na delimičan prijem | 30 dana |
| Unos papirne otpremnice | 1 radni dan |
| Važenje bez potvrde | 30 dana |
| Upozorenje pre isteka | 1 dan |

Rokovi su početni primer iz javnog teksta zakona. Korisnik ih proverava i menja. Pre isteka i posle isteka TMS javlja u „Traži pažnju“.

Kada je uključeno čekanje na izlazu, TMS samo ne odobrava izlaz i to beleži. Rampom i dalje upravlja automatika.

### Pomoćnik

Objašnjenje zašto je otpremnica odbijena ili u grešci i šta da se ispravi daju pravila, bez AI modela. Pitanje „Koje otpremnice nisu poslate?“ takođe radi bez modela. Ako je model podešen, koristi isti upit „otpremnice“ i iste podatke. Ispravku uvek unosi i šalje čovek.

## Veza sa portalom eOtpremnica

Podrazumevano radi simulacija. Na ekranu piše da je simulacija, a oznake počinju sa `PROBA-`.

Za pravu vezu:

```json
"Integration": { "DeliveryNotes": "Production" },
"DeliveryNotes": { "Url": "https://api.demoeotpremnica.mfin.gov.rs", "ApiKey": "" }
```

Ključ se ne upisuje u repo. Daje se kroz promenljivu okruženja `DeliveryNotes__ApiKey`. Bez adrese i ključa slanje vraća 501. Tada se radnja uradi na portalu i ovde upiše ručno („Već je urađeno na portalu, samo upiši“).

## EMCS (EU)

Za otpremu po akciznom dokumentu TMS priprema nacrt poruke IE815, a za prijem IE818. Pokazuje šta nedostaje i daje XML za preuzimanje. Šifre (akcizna roba, carinska oznaka, vrsta odredišta i druge) unosi korisnik. TMS ih pamti za sledeći dokument sa istom robom.

Slanje nacionalnom sistemu nije napisano i uvek vraća 501, i u simulaciji.

## Šta je pročitano

- Tehničko uputstvo za API, verzija 1.6.0, i primeri XML dokumenata: <https://www.eotpremnica.efaktura.gov.rs/tekst/5370/tehnicko-uputstvo-api-dokumentacija.php>, `/tekst/5379`, `/tekst/5427`, `/tekst/5571`.
- Česta pitanja za API (`/tekst/6571`) i opis izmena verzije 1.5.0.
- Prečišćen tekst Zakona o elektronskim otpremnicama („Sl. glasnik RS“ 94/2024, 109/2025, 80/2026): `/tekst/6751`.
- Šeme EMCS poruka DDNEA, faza 4.2, XSD 3.23, koje objavljuje irska poreska uprava: <https://www.revenue.ie/en/online-services/support/software-developers/emcs/ddnea-phase-4.2.aspx>.

Pravilnik uz zakon nije pročitan. Ovo nije pravni savet.

## Nije provereno

- Veza nikada nije isprobana ni sa demo ni sa pravim portalom. Adapter je isproban samo sa lažnim serverom u testovima.
- Na portalu je od 17. 11. 2026. verzija 1.8.0. Opis njenih izmena nije bio dostupan, pa nije pročitan.
- Iz uputstva nije potpuno jasno gde u odgovoru stoje oznaka dokumenta i poruke o grešci. TMS ih traži po nazivu polja.
- Jedinica za gustinu u uputstvu nije navedena. Šalje se kg/m³.
- Količina u poruci je u litrima na 15 °C.
- Otpremnica za vagone ostaje nacrt, jer uputstvo opisuje samo drumski prevoz. Unosi se na portalu, a oznaka se upisuje ručno.
- Nisu podržani: podaci o opasnoj robi, zamena vozila i pretovar na putu, roba trećih lica, prilozi, fizička lica kao primaoci, lična dostava i lično preuzimanje.
- Zasebna služba portala za papirne otpremnice (slanje PDF-a obrasca) nije napisana. Šalje se samo broj obrasca uz naknadni unos.
- U radne dane se ne računaju subota i nedelja. Praznici se ne preskaču.
- EMCS XML je proveren prema javnoj šemi. Nacionalna zaglavlja i dodatna pravila nisu poznata.
- Stvarni AI model nije isproban.
- Simulacija pamti izmišljene dokumente samo do ponovnog pokretanja.
- Migracija baze nije napravljena. Pravi se pri spajanju grana. Rad nad PostgreSQL bazom zato nije proveren.
