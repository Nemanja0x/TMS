# Bezbednost

Opis mera i ograničenja programa: [docs/bezbednost.md](docs/bezbednost.md). Druga potvrda, prijava nalogom firme, odobravanje i pregled bezbednosti: [docs/vise-terminala-i-bezbednost.md](docs/vise-terminala-i-bezbednost.md).

## Kako se prijavljuje ranjivost

Ranjivost ne objavljujte u javnoj prijavi na GitHub-u.

> **[POPUNJAVA VLASNIK: adresa za prijavu ranjivosti]**
> **[POPUNJAVA VLASNIK: ko je odgovoran i ko ga menja]**

Dok vlasnik ne upiše adresu, koristite privatnu prijavu na kartici Security ovog repozitorijuma, ako je uključena.

U prijavi navedite:

- verziju programa i kako je postavljen (baza, jedan ili dva servera, simulacija ili produkcija);
- korake kojima se propust ponavlja i šta se njime dobija;
- da li je, koliko znate, već iskorišćen.

Ne šaljite stvarne podatke kupaca, lozinke ni ključeve. Ne probajte na terminalu koji radi, jer program odobrava pretakanje goriva; probajte na svojoj instalaciji u simulaciji.

## Šta se posle prijave radi

Predlog postupka. Vlasnik potvrđuje rokove kojih može da se drži.

1. Potvrda prijema i oznaka prijave. Rok: **[POPUNJAVA VLASNIK]**.
2. Provera na čistoj instalaciji i ocena: šta napadač dobija, da li mu treba nalog i da li utiče na rad terminala.
3. Ako propust može da utiče na terminale koji rade, korisnici odmah dobijaju uputstvo šta da isključe ili ograniče dok ispravka ne stigne.
4. Ispravka sa testom koji pada bez nje, nova verzija i novi spisak sastavnih delova (`sbom.cdx.json`).
5. Obaveštenje korisnicima: pogođene verzije, posledica, šta da urade. Prijavilac se navodi ako to želi.
6. Zapis o propustu i odluci se čuva.

Podržana je poslednja objavljena verzija. Koliko dugo se ranije verzije održavaju: **[POPUNJAVA VLASNIK]**.

## Priprema za Cyber Resilience Act

Uredba (EU) 2024/2847 uvodi obaveze za proizvode sa digitalnim elementima koji se stavljaju na tržište EU. Obaveze prijavljivanja iskorišćenih ranjivosti i ozbiljnih incidenata važe od 11. septembra 2026, a ostale od 11. decembra 2027. Rokove i to da li se i kako uredba odnosi na ovaj program treba da proveri pravnik.

**Ovo je spisak pripreme. Program nije ocenjen prema uredbi i ne tvrdi se da je sa njom usklađen.**

| Oblast | Šta postoji | Šta nedostaje |
| --- | --- | --- |
| Spisak sastavnih delova | `sbom.cdx.json` u svakom paketu (NuGet i npm) | .NET, PostgreSQL i Windows nisu u spisku |
| Bezbedna početna podešavanja | početna lozinka se menja pri prvoj prijavi; API bez prijave ne daje podatke; kiosk i terminali imaju uske ključeve | druga potvrda i odobravanje su podrazumevano isključeni |
| Zaštita pristupa | druga potvrda, prijava nalogom firme, prava po ulozi, ograničenje pokušaja | nezavisna provera nije rađena |
| Trag izmena | istorija izmena sa lancem heševa i izvozom | pečat ne potpisuje treća strana |
| Procena rizika | mere i ograničenja su opisani | pisana procena rizika proizvoda i model pretnji |
| Ispravke | nova verzija se postavlja po uputstvu | rok podrške, obaveštavanje korisnika, potpisani paketi |
| Prijem prijava | ovaj dokument | adresa, odgovorna osoba i proba postupka |
| Prijavljivanje nadležnima | – | ko prijavljuje, kome i kako; uredba traži prvo upozorenje u roku od 24 sata od saznanja |
| Ispitivanje | testovi u repozitorijumu, i za odbijanja | ispitivanje upada, stalna provera poznatih ranjivosti u bibliotekama |
| Dokumentacija i izjave | uputstva u folderu `docs` | tehnička dokumentacija po uredbi, ocena usaglašenosti i izjava |
