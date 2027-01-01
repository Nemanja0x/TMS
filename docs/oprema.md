# Uređaji povezani neposredno

Servis do opreme dolazi na dva načina, i oni mogu da rade zajedno:

- preko sistema automatike (PCS7 ili drugi, OPC UA), kako piše u `docs/opc-ua.md`;
- neposredno, kada terminal nema takav sistem ili neki uređaj u njemu nije.

Ovde je opisan drugi način. Ekran je `/uredjaji` (**Sistem → Uređaji**), a za izmene treba pravo `equipment.manage`.

> Nijedan drajver nije isproban sa stvarnim uređajem. Napisani su po javnim opisima protokola i uputstvima proizvođača, a provereni su nad simulatorima iz ovog repozitorijuma. Pre upotrebe je obavezna proba na licu mesta.

## Šta je podržano

| Protokol | Za šta | Šta servis radi |
|---|---|---|
| Modbus TCP | rezervoar, vaga, ruka, ostrvo, rampa | čita i upisuje registre koje opišete |
| AccuLoad III (Modbus TCP) | ruka | dozvoli recept, odobri, zada količinu, završi transakciju i preuzme listić |
| MT-SICS | vaga | pita za masu (`SI`) |
| Toledo continuous | vaga | sluša masu koju vaga sama šalje |
| Veeder-Root TLS (`i201`) | rezervoar | pita konzolu za nivo, temperaturu i zapreminu |

Serijski uređaj se priključuje preko pretvarača serijske veze na mrežu (TCP server). Port i brzina se podešavaju na pretvaraču. Uređaji iza iste adrese i istog porta dele jednu vezu i govore jedan po jedan. Štampači su posebna tema i već rade preko mreže (ekran **Obaveštenja i štampa**).

## Kako se uređaj povezuje

1. **Dok je priključak još u simulaciji**, na strani **Uređaji** dodajte uređaj: šta meri, protokol, adresa i port. Očitavanje na zahtev radi i u simulaciji.
2. Za Modbus uređaj opišite signale. Adrese idu od nule: 40001 iz uputstva je adresa 0 u registrima Holding. Umesto ručnog unosa može kartica **Pročitaj iz uputstva**: nalepite tabelu registara ili, kada je podešen AI model, dodajte stranu uputstva kao PDF ili sliku. Pomoćnik pravi predlog, a vi ga proveravate i prihvatate.
3. **Očitaj uređaj.** Kada vrednost nije moguća, ekran kaže šta je verovatno pogrešno (adresa pomerena za jedan, redosled bajtova, vrsta podatka, faktor) i nudi ispravku. Kada su moguća dva objašnjenja, navodi oba; tačno je ono koje se slaže sa pokazivačem uređaja.
4. **Potvrda.** Za rezervoar i vagu se upisuje šta piše na pokazivaču samog uređaja. Servis ga tada ponovo čita i prihvata potvrdu samo kada se slaže (nivo 5 mm, temperatura 1 °C, zapremina 0,5 % ili 50 L, masa 0,2 % ili 50 kg; od dve granice važi veća). Za ruku, ostrvo i rampu nema broja za poređenje, pa se opisuje šta je provereno na licu mesta.
5. Prebacite odgovarajući priključak u produkciju i ponovo pokrenite servis:

| Oprema | Priključak |
|---|---|
| rezervoar | `Integration:TankGauging` |
| vaga | `Integration:RailScale` |
| ruka | `Integration:PresetController` |
| ostrvo i rampa | `Integration:FieldDevices` |

`Integration:OpcUa:EndpointUrl` sme da ostane prazan samo ako postoji bar jedan uređaj. Priključak u produkciji važi za svu opremu te vrste: rezervoar koji nije opisan na ovoj strani, a nema ni sistema automatike, javlja da merenje nije dostupno.

## Pravila

- **Nepotvrđen uređaj se ne koristi.** Servis sa njega ne uzima vrednosti i ne šalje mu komande. Izmena adrese, protokola ili signala poništava potvrdu; izmena naziva ne.
- **Kvar jednog uređaja obara samo njegove signale.** Posle tri neuspela čitanja prekid se upisuje u dnevnik, a na Pregledu se pojavljuje pod „Traži pažnju“.
- **Nema izmišljenih vrednosti.** Vrednost koja ne stigne ili nije ispravna je greška, a ne poslednja poznata. Izuzetak je gustina: kada je merač ne meri, uzima se gustina robe iz šifarnika.
- **Blokade ostaju u automatici i računaru protoka.** Uzemljenje, prepunjavanje i pumpe servis ne zaobilazi. Točenje pokreće vozač na uređaju, ne servis.
- **AI ne šalje komande uređajima.** Može da pročita uputstvo i da kaže koji uređaj se ne javlja.

## Modbus: ostrvo, rampa i ruka

- Semafor: isti signal može imati više izlaza, a **Važi za vrednost** kaže kada je koji upaljen (1 crveno, 2 zeleno). Prvo se gasi, pa pali.
- Rampa: `OpenSeq` kao `Pulse` uključi izlaz na pola sekunde.
- Ruka preko Modbusa (bez AccuLoad drajvera) traži da kontroler podržava istu razmenu sa rednim brojevima koja je opisana u `docs/opc-ua.md`.

## AccuLoad III

- Svaka ruka ima svoju adresu, a upravljanje preko komunikacije mora biti uključeno na uređaju. Redosled bajtova se prepoznaje sam, po probnom broju koji uređaj drži u registru 2106.
- Recept je broj recepta sa ruke ili proizvoda u servisu (1–50).
- Listić nastaje kada se transakcija na uređaju završi. Oznaka da je gotova briše se tek pošto je servis proknjiži, pa ponovno pokretanje servisa ne gubi točenje.
- Ako odobrenje ne uspe na pola, transakcija se odmah zatvara; ako veze nema, čim se vrati.
- Ako uređaj izgubi transakciju, listić dolazi kao neispravan i količina se unosi ručno.
- Istovar preko ovog drajvera nije podržan i odbija se.

Na licu mesta treba posebno proveriti: da li uređaj količinu zadaje kao bruto ili neto, koja referentna temperatura je podešena (servis računa na 15 °C), jedinice (litar, kg/m³, °C) i da li prekid sa servisa zaista zatvara ventil.

## Proba bez opreme

```
dotnet run --project tools/Tms.PlantEmulator -- --devices
```

Pokreće merač nivoa (5020), AccuLoad (5021), dve vage (5022 i 5023) i konzolu nivoa (5024), samo na ovom računaru. Testovi su u `tests/Tms.Tests/DeviceTests.cs`.
