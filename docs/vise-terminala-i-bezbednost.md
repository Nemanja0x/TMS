# Više terminala i bezbednost

Ekrani su u grupi **Sistem**: Terminali, Bezbednost i Odobrenja. Sve što menja prijavu je isključeno dok ga administrator ne uključi.

Nova prava: `sites.manage` (slanje i preusmeravanje naloga) i `security.manage` (bezbednosna podešavanja, pregled, izvoz istorije). Na postojećoj instalaciji ih administrator dodaje ulogama na ekranu Korisnici i role.

## Terminali

Radi na serveru koji je centar (`docs/postavljanje-windows.md`, odeljak 12).

- **Stanje**: za svaki terminal javljanje, otvoreni problemi, red, promet, roba i razlika. Terminal šalje proseke za poslednjih sedam dana. Šalju se zbirovi i do pet naslova problema, bez imena vozača. Terminal sa starijom verzijom radi i dalje; piše da nema dodatnih podataka.
- **Poređenje**: razlike u trajanju utovara, čekanju i gubicima, sa brojevima iz kojih zaključak sledi. Trajanje se deli na količinu, protok i vreme u kom roba ne teče. Računa se po pravilima, bez AI modela. Ispod pet utovara nema zaključka.
- **Nalozi**: unos naloga za terminal, provera robe i mesta, poništavanje. Oznake kupca, prevoznika i proizvoda su one koje taj terminal ima kod sebe; on ih proverava kada nalog primi.
- **Preusmeravanje**: predlog se pojavi kada na terminalu nema robe, red je predug ili se terminal ne javlja, a drugi može da primi ceo nalog. Ništa se ne šalje dok čovek ne prihvati. Nalog se prvo poništi na starom terminalu, a na novi ide tek kada stari to potvrdi. Ako je utovar već počeo, nalog ostaje gde jeste. Zato preusmeravanje sa terminala koji se ne javlja čeka dok se on ne javi.

Pomoćnik odgovara na pitanje „terminali“ i bez AI modela.

## Druga potvrda pri prijavi

Korisnik je uključuje u prozoru Lozinka: prepiše ključ u aplikaciju za kodove, unese prvi kod i sačuva deset rezervnih kodova. Administrator je može učiniti obaveznom za uloge i za portal. Važi odmah, i za one koji su već prijavljeni, za prijavu lozinkom, karticom i nalogom firme.

- Svaki kod važi jednom. Posle pet pogrešnih prijava čeka pet minuta, pa svaki put duplo duže, najviše jedan dan.
- Ključ se čuva zaštićen, a rezervni kodovi kao heš. Ključ se posle podešavanja ne može ponovo videti.
- Uz bazu PostgreSQL mora biti podešen `Security:KeysFolder`. Bez ključeva iz tog foldera drugu potvrdu niko ne može da prođe, pa ulaze u rezervnu kopiju.
- Izgubljen telefon: rezervni kod, ili drugi administrator poništi drugu potvrdu (Bezbednost, Podešavanja, Izgubljen telefon).
- Hitan slučaj, kada nijedan administrator ne može da uđe: u podešavanja servisa upisati `Security:TwoFactor:Exempt` sa korisničkim imenom i ponovo pokrenuti servis. Posle toga obrisati; dok stoji, pregled bezbednosti ga pokazuje kao važan nalaz.

Ključ uređaja (`X-Api-Key`) nema drugu potvrdu. On ne može da menja bezbednosna podešavanja, drugu potvrdu ni povezivanje naloga firme.

## Prijava nalogom firme

OpenID Connect, na primer Microsoft Entra ID. U podešavanjima servisa:

```json
"Security": { "Oidc": { "Authority": "https://login.microsoftonline.com/<oznaka firme>/v2.0", "ClientId": "<oznaka aplikacije>", "Name": "Nalog firme" } }
```

1. Kod izdavača registrovati aplikaciju sa adresom povratka `https://<adresa servisa>/signin-oidc`. Uneti oznaku jedne firme, ne zajedničku adresu za sve firme.
2. Tajnu upisati samo u promenljivu okruženja `TMS_OIDC_CLIENT_SECRET` naloga pod kojim radi servis. Ako se nađe u podešavanjima, servis se ne pokreće.
3. Za uloge iz grupa izdavač mora da šalje grupe u tokenu (`GroupsClaim`, podrazumevano `groups`). Entra šalje oznake grupa, ne nazive.
4. Korisnik se prvi put prijavi i bude odbijen. Administrator ga na ekranu Bezbednost, kartica Nalozi firme, poveže sa korisnikom TMS-a. Povezivanje se pamti po izdavaču i stalnoj oznaci; isti mejl nije dovoljan.
5. Kada svi pređu, prijavu lozinkom i karticom ograničiti na naloge za hitan slučaj. Bar jedan administrator mora da ostane.

`SecondFactorAtProvider: true` znači da drugu potvrdu traži izdavač, pa je TMS ne traži ponovo. Uključiti samo ako je tamo obavezna za sve. Odjava iz TMS-a ne odjavljuje nalog firme. Korisnici portala se prijavljuju lozinkom kao i do sada.

## Odobrenje drugog lica

Na ekranu Bezbednost se bira šta čeka: korisnici i uloge, podešavanja terminala, granice bilansa, granice i podešavanja nadzora rezervoara, pravila mešanja (podešavanja, računanje svojstava, dozvoljeni sastojci, spojivost, osobine i granice robe), bezbednosna podešavanja. Potrebna su bar dva zaposlena sa istim pravom. Predlagač ne može da odobri svoj predlog, niko ne može da odobri izmenu svog naloga, a neodlučen predlog ističe (podrazumevano 72 sata). Kada je bilo šta uključeno, i izmena bezbednosnih podešavanja čeka.

Neispravna izmena se odbija odmah, pre čekanja. Ako je zapis u međuvremenu promenjen, predlog ne može da se odobri; odbija se i predlaže ponovo. Ne čekaju: upis probe zaštite od prepunjavanja, potvrda i utišavanje alarma, zapremina rezervoara u šifarniku, činioci isparenja i sami nalozi za mešanje, koji imaju svoje odobravanje.

Novu vrstu izmene programer priključuje stavkom u `ApprovalActions` i pozivom `approvals.Run(...)` u ruti.

Hitan slučaj: `Security:Approvals:Disabled` na `true` u podešavanjima servisa; posle obrisati.

## Istorija izmena sa pečatima

Svaki zapis nosi heš koji obuhvata i prethodni zapis. Kartica Provera istorije proverava ceo lanac, izvozi period u fajl i proverava ranije sačuvan fajl. Ko ima pun pristup bazi može da izračuna sve heševe iznova, pa izvoz treba povremeno sačuvati van servera. Zapisi nastali pre ove verzije su zapečaćeni tek pri prvom pokretanju.

## Nije provereno

- Prijava sa pravim izdavačem (Entra ID i drugi). Ceo tok je isproban sa izmišljenim izdavačem u testu.
- Prave aplikacije za kodove na telefonu. Račun je proveren ispitnim vektorima iz RFC 6238.
- Nove tabele nad PostgreSQL bazom; migracija nije u ovoj izmeni.
- Dva stvarna terminala i centar preko mreže.
- Nezavisna bezbednosna provera nije rađena.

## Nije urađeno

- QR kod za podešavanje; ključ se prepisuje ili otvara vezom na istom uređaju.
- Odjava kod izdavača i automatsko otvaranje korisnika iz imenika firme.
- Starost ključa uređaja se računa od kada ga je ova verzija prvi put videla, jer ranijeg podatka nema.
