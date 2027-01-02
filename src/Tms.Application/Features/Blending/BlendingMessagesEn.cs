namespace Tms.Application.Localization;

/// <summary>Engleski tekst poruka za funkciju: mešanje i druge vrste robe. Oznake mesta su opisane u <see cref="MessagesEn"/>.</summary>
internal static class BlendingMessagesEn
{
    public static readonly (string Sr, string En)[] Entries =
    {
        // ---------- Nazivi, prava i stanja ----------
        ("Nalog za mešanje", "Blend order"), ("Promena kvaliteta", "Quality change"), ("Promena robe", "Change of product"), ("Odakle je tabela", "Source of the table"), ("Odakle su koeficijenti", "Source of the factors"), ("Ko je izdao potvrdu", "Certificate issued by"),
        ("Mešanje: nalozi, očitavanja, promena robe u rezervoaru i pravila", "Blending: orders, readings, change of product in a tank and rules"),
        ("Mešanje: odobravanje naloga i promene kvaliteta robe", "Blending: approving orders and quality changes"),
        ("Nacrt", "Draft"), ("Odobren", "Approved"), ("Prepumpava se", "Pumping"), ("Meša se", "Mixing"), ("Čeka uzorak", "Awaiting sample"), ("Pušten", "Released"), ("Otkazan", "Cancelled"), ("podešavanja", "settings"), ("izjava", "declaration"), ("Zapis", "Record"),
        ("Mešanje, dodato: {0}.", "Blending, added: {0}."), ("Mešanje, izmenjeno: {0}.", "Blending, changed: {0}."), ("Mešanje, obrisan zapis #{0}.", "Blending, record #{0} deleted."),
        ("stanje rezervoara {0}", "condition of tank {0}"), ("očitavanje po sastojku, {0#}", "component reading, {0}"), ("izjava o teretu, {0}, komora {1#}", "cargo declaration, {0}, compartment {1}"),
        ("Mešanje {0#}", "Blend {0}"), ("Mešanje {0#} iz {1} ({2#})", "Blend {0} from {1} ({2})"), ("Promena kvaliteta {0#}", "Quality change {0}"), ("Promena kvaliteta {0#} iz {1} ({2#})", "Quality change {0} from {1} ({2})"),
        ("Povratak u preradu {0#}", "Return for rework {0}"), ("Povratak u preradu {0#} iz {1} ({2#})", "Return for rework {0} from {1} ({2})"), ("Početak mešanja {0#}", "Start of blend {0}"), ("Kraj mešanja {0#}", "End of blend {0}"),

        // ---------- Zajedničko ----------
        ("Dozvoljeno odstupanje ne može biti negativno.", "The tolerance cannot be negative."),
        ("Terminal traži da odobri neko drugi, a ne onaj ko je zapis napravio.", "The terminal requires approval by someone other than the person who created the record."),
        ("Cena i količina ne mogu biti negativne.", "Price and quantity cannot be negative."),
        ("Kraj mora biti posle početka.", "The end must be after the start."), ("Vreme ne može biti u budućnosti.", "The time cannot be in the future."),
        ("Na rezervoaru {0} je u toku točenje, prijem ili prepumpavanje; sačekajte da se završi.", "Tank {0} has a loading, receipt or transfer in progress; wait for it to finish."),
        ("Na rezervoaru je u toku točenje, prijem ili prepumpavanje; sačekajte da se završi.", "The tank has a loading, receipt or transfer in progress; wait for it to finish."),

        // ---------- Uslov pre točenja ----------
        ("Rezervoar {0}: mešanje {1} je u toku; točenje čeka uzorak.", "Tank {0}: blend {1} is in progress; loading waits for a sample."),
        ("Rezervoar {0}: mešavina {1} čeka uzorak uzet posle mešanja.", "Tank {0}: blend {1} is waiting for a sample taken after mixing."),
        ("Rezervoar {0}: posle promene {1} uzorak još nije pušten.", "Tank {0}: no sample has been released since change {1}."),
        ("Rezervoar {0}: promena robe {1} nije završena.", "Tank {0}: change of product {1} is not finished."),

        // ---------- Poništavanje ----------
        ("Sublot {0} je već korišćen; knjiženje se ne može poništiti.", "Batch {0} has already been used; the posting cannot be reversed."),
        ("Sublot {0} je u međuvremenu zatvoren; knjiženje se ne može poništiti.", "Batch {0} has since been closed; the posting cannot be reversed."),
        ("Rezervoar {0} je u međuvremenu promenio robu; knjiženje se ne može poništiti.", "Tank {0} has since changed product; the posting cannot be reversed."),
        ("Poništen transfer {0}: {1} L15 vraćeno na sublot {2}.", "Transfer {0} reversed: {1} L15 returned to batch {2}."),

        // ---------- Pravila i račun ----------
        ("Za to svojstvo pravilo već postoji.", "There is already a rule for that property."),
        ("Tabela indeksa mora imati bar dva reda, sa različitim vrednostima i indeksom koji stalno raste ili stalno opada.", "The index table needs at least two rows, with different values and an index that always rises or always falls."),
        ("Navedite bar jednu robu koja sme da uđe u mešavinu.", "Enter at least one product that may go into the blend."), ("Ista roba je navedena više puta.", "The same product is listed more than once."),
        ("Udeo mora biti između 0 i 100 %, a najmanji ne sme biti veći od najvećeg.", "The share must be between 0 and 100%, and the minimum cannot exceed the maximum."),
        ("Za tu robu je već upisano šta sme da se meša.", "The permitted components for that product are already entered."),
        ("Nema rezultata za: {0}.", "No result for: {0}."), ("Vrednost je van unete tabele indeksa.", "The value is outside the entered index table."),
        ("Račun po zapremini na 15 °C.", "Calculated by volume at 15 °C."), ("Račun po masi.", "Calculated by mass."), ("Račun po indeksu koji je uneo terminal.", "Calculated with the index entered by the terminal."),
        ("Približno: ova osobina se ne meša linearno, pa pravu vrednost daje samo laboratorija.", "Approximate: this property does not blend linearly, so only the laboratory gives the true value."),
        ("Račun iz trenutka odobrenja.", "Calculated at the time of approval."),

        // ---------- Nalog za mešanje ----------
        ("Nalog {0} je u stanju '{1}', pa ova radnja nije moguća.", "Order {0} is '{1}', so this action is not possible."),
        ("Nalog mora imati bar jedan sastojak.", "The order needs at least one component."), ("Isti rezervoar i vlasnik su navedeni više puta.", "The same tank and owner are listed more than once."),
        ("Napravljen nalog za mešanje {0} u rezervoaru {1}.", "Blend order {0} created in tank {1}."),
        ("Rezervoar {0} je promenio robu otkako je nalog napravljen.", "Tank {0} has changed product since the order was created."), ("Napravite nov nalog.", "Create a new order."),
        ("Za isti rezervoar postoji nalog {0} ({1}).", "There is another order for the same tank: {0} ({1})."),
        ("U rezervoar {0} staje još {1} L, a nalog dodaje {2} L.", "Tank {0} has room for {1} L more, and the order adds {2} L."), ("Smanjite količine ili izaberite drugi rezervoar.", "Reduce the quantities or choose another tank."),
        ("Nije upisano šta sme da se meša u robu {0}.", "It is not entered what may be blended into {0}."), ("Upišite dozvoljene sastojke u pravilima ili navedite razlog.", "Enter the permitted components in the rules or give a reason."),
        ("Roba {0} nije među dozvoljenim sastojcima.", "{0} is not among the permitted components."),
        ("Udeo robe {0} je {1} %, a dozvoljeno je od {2} do {3} %.", "The share of {0} is {1}%, and {2} to {3}% is permitted."),
        ("Roba koja je već u odredišnom rezervoaru ne navodi se kao sastojak; računa se sama.", "Product already in the destination tank is not listed as a component; it is counted automatically."),
        ("Vlasnik {0} u rezervoaru {1} ima {2} L, a nalog traži {3} L.", "Owner {0} has {2} L in tank {1}, and the order needs {3} L."),
        ("Deo robe {0} vlasnika {1} je obećan nalozima koji čekaju utovar; slobodno je {2} L.", "Part of {1}'s {0} is committed to shipments waiting to load; {2} L is free."),
        ("Roba u rezervoaru {0} je odbijena po uzorku {1}.", "The product in tank {0} was rejected by sample {1}."), ("Navedite zašto sme u mešavinu.", "Say why it may go into the blend."),
        ("Rezervoar {0} nema nijedno ispitivanje, pa se mešavina ne može izračunati.", "Tank {0} has no test, so the blend cannot be calculated."),
        ("Uzorak {0} iz rezervoara {1} je uzet pre poslednjeg prijema; račun može da odstupa.", "Sample {0} from tank {1} was taken before the last receipt; the calculation may be off."),
        ("Račun za {0}: {1} je van granica.", "Calculated {0}: {1} is out of limits."), ("Promenite odnos ili navedite razlog. Konačnu reč ima laboratorija.", "Change the ratio or give a reason. The laboratory has the final say."),
        ("Biogoriva u sastojcima ima {0} L, a po matičnim podacima mešavine računaće se {1} L.", "The components contain {0} L of biofuel, but {1} L will be counted from the master data of the blend."), ("Proverite udeo biogoriva upisan uz robu, zbog bilansa mase.", "Check the biofuel share entered for the product, for the mass balance."),
        ("Račun nije rezultat laboratorije. Roba se toči tek kada uzorak bude pušten.", "The calculation is not a laboratory result. Product is loaded only once a sample is released."),
        ("Vlasništvo se ne menja: svaki vlasnik u mešavini ima onoliko koliko je dao.", "Ownership does not change: each owner holds in the blend what they put in."),
        ("Mešanjem se akciza ne obračunava. Obračun nastaje pri otpremi, po stopi proizvoda koji se izdaje.", "Blending does not create excise duty. Duty arises on dispatch, at the rate of the product issued."),
        ("Mešanje nije moguće dok se ne ispravi sledeće.", "Blending is not possible until the following is corrected."), ("Provera ima primedbe; za nastavak je obavezan razlog.", "The check has remarks; a reason is required to continue."),
        ("Odobreno mešanje {0}. Razlog: {1}", "Blend {0} approved. Reason: {1}"), ("U rezervoar {0} upravo stiže roba; njen kvalitet još nije poznat.", "Product is arriving in tank {0}; its quality is not yet known."),
        ("Počelo mešanje {0} u rezervoaru {1}; točenje iz njega je zaustavljeno.", "Blend {0} started in tank {1}; loading from it is stopped."),
        ("Izaberite sastojak.", "Choose a component."), ("Količina za taj sastojak je već upisana.", "The quantity for that component is already entered."),
        ("Roba u rezervoaru {0} je u međuvremenu odbijena po uzorku {1}.", "The product in tank {0} has since been rejected by sample {1}."),
        ("Mešanje {0}: {1} L15 iz rezervoara {2} u {3}.", "Blend {0}: {1} L15 from tank {2} to {3}."), ("Mešanje {0}: poništen unos za sastojak {1}. Razlog: {2}", "Blend {0}: entry for component {1} reversed. Reason: {2}"),
        ("Nijedan sastojak nije upisan.", "No component has been entered."), ("Nisu upisani svi sastojci; za nastavak je obavezan razlog.", "Not all components are entered; a reason is required to continue."),
        ("Mešanje {0}: prepumpavanje je završeno, roba se meša.", "Blend {0}: pumping is finished, the product is being mixed."),
        ("Mešanje treba da traje još {0} min; za raniji kraj je obavezan razlog.", "Mixing should last another {0} min; a reason is required to end early."), ("Mešanje {0} je skraćeno. Razlog: {1}", "Blend {0} was cut short. Reason: {1}"),
        ("Mešanje {0} je završeno; rezervoar {1} čeka uzorak.", "Blend {0} is finished; tank {1} is waiting for a sample."), ("Mešavina {0} je puštena po uzorku {1}.", "Blend {0} was released by sample {1}."),
        ("Nalog za mešanje je već otkazan.", "The blend order is already cancelled."), ("Otkazano mešanje {0}. Razlog: {1}", "Blend {0} cancelled. Reason: {1}"),

        // ---------- Najjeftinija mešavina i predlozi ----------
        ("{0} nije u računu jer se ne meša linearno, a indeks nije upisan; proverava je samo laboratorija.", "{0} is not in the calculation because it does not blend linearly and no index is entered; only the laboratory checks it."),
        ("U rezervoar {0} staje još {1} L, a traži se {2} L.", "Tank {0} has room for {1} L more, and {2} L is requested."),
        ("Za robu u odredišnom rezervoaru nisu upisane granice kvaliteta, pa nema po čemu da se računa.", "No quality limits are entered for the product in the destination tank, so there is nothing to calculate against."),
        ("Izostavljeno {0}: roba nije među dozvoljenim sastojcima.", "Left out {0}: the product is not a permitted component."), ("Izostavljeno {0}: rezervoar nije u radu.", "Left out {0}: the tank is out of service."),
        ("Izostavljeno {0}: odredišni rezervoar ne prima robu tog vlasnika.", "Left out {0}: the destination tank does not accept that owner's product."), ("Izostavljeno {0}: roba čeka uzorak.", "Left out {0}: the product is waiting for a sample."),
        ("Izostavljeno {0}: nije upisana cena.", "Left out {0}: no price entered."), ("Izostavljeno {0}: nema upotrebljiv rezultat za {1}.", "Left out {0}: no usable result for {1}."),
        ("Za ostatak u rezervoaru {0} nema rezultata za {1}; uzmite uzorak pa ponovite račun.", "There is no {1} result for the product left in tank {0}; take a sample and calculate again."),
        ("Nema nijednog izvora koji sme u ovu mešavinu i ima sve podatke.", "No source is permitted in this blend and has all the data."), ("Izvora ima ukupno {0} L, a traži se {1} L.", "The sources hold {0} L in total, and {1} L is requested."),
        ("Udeo robe {0}, najviše {1#} %", "Share of {0}, at most {1}%"), ("Udeo robe {0}, najmanje {1#} %", "Share of {0}, at least {1}%"), ("{0}, najviše {1#}", "{0}, at most {1}"), ("{0}, najmanje {1#}", "{0}, at least {1}"),
        ("{0}: {1#} (najviše {2#})", "{0}: {1} (at most {2})"), ("{0}: {1#} (najmanje {2#})", "{0}: {1} (at least {2})"),
        ("{0}: bez te granice mešavina postoji.", "{0*}: without this limit a blend exists."), ("{0}: od ove robe se dobija najbliže {1#}.", "{0*}: the closest this product gets is {1}."),
        ("Od raspoložive robe ne može da se napravi mešavina u granicama.", "No blend within limits can be made from the available product."),
        ("Od raspoložive robe ne može da se napravi mešavina u granicama; više granica je istovremeno neispunjivo.", "No blend within limits can be made from the available product; several limits cannot be met at once."),
        ("Rešenje je na samoj granici i posle zaokruživanja je ne ispunjava; promenite količinu.", "The solution sits exactly on a limit and misses it after rounding; change the quantity."),
        ("Iz rezervoara {0} se troši sve što je vlasniku raspoloživo.", "All that the owner has available in tank {0} is used."),
        ("Najjeftinija mešavina u granicama košta {0} {1} za {2} L.", "The cheapest blend within limits costs {0} {1} for {2} L."),
        ("Osobina se ne meša linearno, pa račun nije pouzdan. Napravite probnu mešavinu u laboratoriji ili upišite indeks.", "The property does not blend linearly, so the calculation is not reliable. Make a trial blend in the laboratory or enter an index."),
        ("Pomešajte robu iz rezervoara {0} sa {1} L iz: {2}; meša se u rezervoaru {3}.", "Blend the product from tank {0} with {1} L from: {2}; blend in tank {3}."),
        ("Po računu mešavina je u granicama. Prema spuštanju u {0} čuva se {1} {2}.", "The calculated blend is within limits. Compared with downgrading to {0} it saves {1} {2}."),
        ("Po računu mešavina je u granicama. Ušteda nije izračunata jer nisu upisane cene i roba u koju bi se ova spustila.", "The calculated blend is within limits. The saving is not calculated because the prices and the downgrade product are not entered."),
        ("Spustite robu u {0}.", "Downgrade the product to {0}."), ("Poslednje ispitivanje ispunjava granice za {0}.", "The last test meets the limits for {0}."),
        ("Nije potvrđeno da ispunjava granice za {0}; uporedite ispitivanje sa zahtevom pre odluke.", "It is not confirmed that it meets the limits for {0}; compare the test with the specification before deciding."),

        // ---------- Promena kvaliteta ----------
        ("Promena kvaliteta nije moguća.", "The quality change is not possible."), ("Rezervoar {0} je u međuvremenu promenio robu.", "Tank {0} has since changed product."),
        ("Roba se spušta u drugu vrstu; izaberite drugi materijal.", "The product is downgraded to another kind; choose a different material."),
        ("Na mestu se menja ceo sadržaj rezervoara: {0} L, za sve vlasnike. Za deo robe izaberite drugi rezervoar.", "In place, the whole content of the tank changes: {0} L, for all owners. For part of the product choose another tank."),
        ("Rezervoar ima otpreme kojima nije dodeljen sublot; prvo njih rešite.", "The tank has dispatches without an assigned batch; resolve them first."), ("Rezervoar {0} ne sadrži izabranu robu.", "Tank {0} does not contain the chosen product."),
        ("Izaberite vlasnika robe.", "Choose the owner of the product."), ("U rezervoaru {0} nema dovoljno mesta.", "Tank {0} does not have enough room."), ("U rezervoaru {0} je mešanje u toku.", "A blend is in progress in tank {0}."),
        ("Ispitivanje nije iz izvornog rezervoara.", "The test is not from the source tank."), ("O ovoj promeni je već odlučeno.", "This change has already been decided."),
        ("Zatražena promena kvaliteta {0}: {1} L15 iz rezervoara {2}. Razlog: {3}", "Quality change {0} requested: {1} L15 from tank {2}. Reason: {3}"), ("Proknjižena promena kvaliteta {0}: {1} L15, {2} -> {3}.", "Quality change {0} posted: {1} L15, {2} -> {3}."),
        ("Odbijena promena kvaliteta {0}. Razlog: {1}", "Quality change {0} rejected. Reason: {1}"), ("Poništena promena kvaliteta {0}. Razlog: {1}", "Quality change {0} reversed. Reason: {1}"),
        ("U rezervoaru je u međuvremenu druga roba; knjiženje se ne može poništiti.", "The tank has since received other product; the posting cannot be reversed."),

        // ---------- Promena robe u rezervoaru i prethodni teret ----------
        ("Ista roba posle iste robe je uvek dozvoljena; izaberite dve različite.", "The same product after itself is always allowed; choose two different ones."), ("Za taj par robe pravilo već postoji.", "There is already a rule for that pair of products."), ("Navedite bar jedan korak čišćenja.", "Enter at least one cleaning step."),
        ("U rezervoaru je već ta roba.", "The tank already holds that product."), ("Za rezervoar {0} je promena robe već započeta.", "A change of product has already been started for tank {0}."),
        ("U rezervoaru {0} po knjigama još ima robe: {1} L. Prvo ga ispraznite.", "The books still show product in tank {0}: {1} L. Empty it first."), ("Za rezervoar {0} postoji nezavršen nalog za mešanje.", "Tank {0} has an unfinished blend order."),
        ("Po matrici spojivosti {0} ne sme posle robe {1}.", "By the compatibility matrix {0} may not follow {1}."), ("Za ovaj par robe spojivost nije upisana; za nastavak je obavezan razlog.", "Compatibility is not entered for this pair of products; a reason is required to continue."),
        ("Merač u rezervoaru {0} vidi {1} L, a po knjigama je prazan; za nastavak je obavezan razlog.", "The gauge sees {1} L in tank {0}, but the books show it empty; a reason is required to continue."),
        ("Rezervoar je ispražnjen i ostatak je uklonjen", "The tank is emptied and the residue removed"), ("Rezervoar je očišćen", "The tank is cleaned"), ("Rezervoar je pregledan i potvrđen za novu robu", "The tank is inspected and confirmed for the new product"),
        ("Počela promena robe {0} u rezervoaru {1}; rezervoar je van rada.", "Change of product {0} started in tank {1}; the tank is out of service."), ("Ova promena robe je već završena.", "This change of product is already finished."), ("Korak ne postoji.", "The step does not exist."),
        ("Nisu potvrđeni svi koraci čišćenja.", "Not all cleaning steps are confirmed."), ("Rezervoar {0} u međuvremenu nije ostao prazan ili je promenio robu.", "Tank {0} has not stayed empty or has since changed product."),
        ("Ruka {0} više nije dodeljena rezervoaru {1} jer je promenio robu.", "Arm {0} is no longer assigned to tank {1} because the tank changed product."), ("Završena promena robe {0}: rezervoar {1} sada prima {2}.", "Change of product {0} finished: tank {1} now takes {2}."), ("Otkazana promena robe {0}. Razlog: {1}", "Change of product {0} cancelled. Reason: {1}"),
        ("Komora {0} ne postoji na vozilu {1}.", "Compartment {0} does not exist on vehicle {1}."), ("Navedite prethodni teret ili potvrdu o čišćenju.", "Enter the previous cargo or a cleaning certificate."), ("Uz potvrdu o čišćenju ide i vreme čišćenja.", "A cleaning certificate needs the time of cleaning."),
        ("Komora {0}: vozilo nije u matičnim podacima, pa prethodni teret nije poznat.", "Compartment {0}: the vehicle is not in master data, so the previous cargo is not known."), ("Komora {0}: prethodni teret nije poznat. Upišite izjavu o prethodnom teretu.", "Compartment {0}: the previous cargo is not known. Enter a previous cargo declaration."),
        ("Komora {0}: za prethodni teret {1} i robu {2} spojivost nije upisana.", "Compartment {0}: compatibility is not entered for previous cargo {1} and product {2}."), ("Komora {0}: posle robe {1} ne sme da se toči {2}.", "Compartment {0}: {2} may not be loaded after {1}."), ("Komora {0}: posle robe {1} traži se potvrda o čišćenju.", "Compartment {0}: a cleaning certificate is required after {1}."),

        // ---------- Osobine i stanje ----------
        ("Osobine za tu robu su već upisane.", "The properties of that product are already entered."), ("UN broj ima četiri cifre.", "A UN number has four digits."), ("Pakovna grupa je I, II ili III.", "The packing group is I, II or III."), ("Najmanja vrednost je veća od najveće.", "The minimum is greater than the maximum."),
        ("Najveće zauzeće mora biti između 0 i 100 %.", "The maximum filling must be between 0 and 100%."), ("Roba se ne može spustiti u samu sebe.", "A product cannot be downgraded to itself."), ("Upišite bar jedan podatak o rezervoaru.", "Enter at least one value for the tank."), ("Zauzeće mora biti između 0 i 100 %.", "The filling must be between 0 and 100%."),
        ("Temperatura {0} °C je ispod najniže dozvoljene {1} °C.", "Temperature {0} °C is below the minimum of {1} °C."), ("Temperatura {0} °C je iznad najviše dozvoljene {1} °C.", "Temperature {0} °C is above the maximum of {1} °C."),
        ("Pritisak {0} bar je ispod najnižeg dozvoljenog {1} bar.", "Pressure {0} bar is below the minimum of {1} bar."), ("Pritisak {0} bar je iznad najvišeg dozvoljenog {1} bar.", "Pressure {0} bar is above the maximum of {1} bar."),
        ("Zauzeće {0} % je iznad najvećeg dozvoljenog {1} %.", "Filling {0}% is above the maximum of {1}%."), ("Roba traži azot, a upisano je da azot nije uključen.", "The product needs nitrogen, but nitrogen is recorded as off."), ("Roba traži grejanje, a upisano je da grejanje nije uključeno.", "The product needs heating, but heating is recorded as off."),

        // ---------- Mešanje na liniji ----------
        ("Receptura nema osnovnu komponentu.", "The recipe has no base component."), ("Zbir udela osnovnih komponenti je {0} %, a mora biti 100 %.", "The base component shares add up to {0}%, and must be 100%."), ("Aditiv u recepturi nema upisanu dozu.", "An additive in the recipe has no dosage."),
        ("Nijedna ruka ne toči ovaj proizvod.", "No arm loads this product."), ("Ruka {0} nema rezervoar za {1}.", "Arm {0} has no tank for {1}."), ("Ruka {0}: u rezervoaru {1} nije {2}.", "Arm {0}: tank {1} does not hold {2}."), ("Ruka {0}: rezervoar {1} nije u radu.", "Arm {0}: tank {1} is out of service."),
        ("Gustina proizvoda je {0}, a iz recepture izlazi {1} kg/m3.", "The product density is {0}, but the recipe gives {1} kg/m3."), ("Upisano sa računara protoka.", "Entered from the flow computer."), ("Procena iz gustine i mase; gustine komponenti su iz matičnih podataka.", "Estimated from density and mass; component densities come from master data."),
        ("Merni listić nosi samo zbir; količine po sastojku upišite sa računara protoka.", "The meter ticket carries only the total; enter the component quantities from the flow computer."), ("Točenje nema proizvod sa recepturom.", "The loading has no product with a recipe."),
        ("Upišite količinu za svaku komponentu recepture, i samo za njih.", "Enter a quantity for each component of the recipe, and only for those."), ("Količine po sastojku nisu ispravne.", "The component quantities are not valid."),

        // ---------- Isparenja ----------
        ("Koeficijent ne može biti negativan.", "A factor cannot be negative."), ("Vraćeni deo mora biti između 0 i 100 %.", "The recovered share must be between 0 and 100%."), ("Koeficijenti za tu robu su već upisani.", "The factors for that product are already entered."),
        ("Vraćena količina ne može biti negativna.", "The recovered quantity cannot be negative."), ("Za tu jedinicu već postoji zapis u istom vremenu.", "There is already a record for that unit at the same time."),
        ("Ovo je procena za internu upotrebu, a ne zvaničan obračun emisija.", "This is an estimate for internal use, not an official emissions calculation."), ("Koeficijente je uneo terminal. Interno prepumpavanje i mešanje nisu u računu.", "The factors were entered by the terminal. Internal transfers and blending are not included."),
        ("Vraćanje para se računa samo za pretakanja u vreme kada je upisano da jedinica radi.", "Vapour recovery is counted only for movements at times when the unit is recorded as running."), ("Stajanje se računa po sadašnjem broju rezervoara sa robom.", "Standing losses use the current number of tanks holding product."),

        // ---------- Traži pažnju i pomoćnik ----------
        ("Mešavina {0} u rezervoaru {1} čeka uzorak.", "Blend {0} in tank {1} is waiting for a sample."), ("Uzmite uzorak i unesite rezultat; dotle se iz rezervoara ne toči.", "Take a sample and enter the result; until then nothing is loaded from the tank."),
        ("Mešanje {0} je trajalo koliko je zadato.", "Blend {0} has been mixed for the set time."), ("Završite mešanje i uzmite uzorak.", "Finish mixing and take a sample."),
        ("Promena kvaliteta {0} čeka odobrenje.", "Quality change {0} is waiting for approval."), ("Proverite razlog i ispitivanje, pa odobrite ili odbijte.", "Check the reason and the test, then approve or reject."),
        ("U rezervoaru {0} je u toku promena robe {1}.", "Change of product {1} is in progress in tank {0}."), ("Potvrdite korake čišćenja i unesite potvrdu.", "Confirm the cleaning steps and enter the certificate."),
        ("Stanje robe u rezervoaru {0}: {1}", "Product condition in tank {0}: {1*}"), ("Proverite rezervoar i robu na licu mesta. TMS ne upravlja opremom.", "Check the tank and the product on site. TMS does not control equipment."),
        ("Roba u rezervoaru {0} nije u granicama: {1}.", "The product in tank {0} is out of limits: {1;}."), ("Mešanje na liniji je u poslednja 24 sata odstupilo na {0} točenja.", "In-line blending deviated on {0} loadings in the last 24 hours."), ("Uporedite recepturu i očitavanje, pa proverite merila i dozator.", "Compare the recipe with the reading, then check the meters and the injector."),
        ("Jedinica za vraćanje para {0} je u kvaru.", "Vapour recovery unit {0} is out of order."), ("Upišite kada ponovo radi; dotle se vraćanje para ne računa.", "Record when it runs again; until then vapour recovery is not counted."),
        ("Mešanje i roba van granica", "Blending and off-spec product"), ("Nalog ili problem", "Order or problem"), ("Stanje ili predlog", "Status or suggestion"), ("Količina ili ušteda", "Quantity or saving"),
        ("Nalozi za mešanje u rezervoaru koji su u toku i predlozi šta uraditi sa robom van granica kvaliteta.", "Tank blend orders in progress and suggestions for product outside its quality limits."),
        ("Predlozi su račun po pravilima, bez AI modela, i nisu rezultat laboratorije.", "The suggestions are calculated by rules, without an AI model, and are not a laboratory result.")
    };
}
