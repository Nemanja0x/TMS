namespace Tms.Application.Localization;

/// <summary>Engleski tekst poruka za funkciju: nadzor rezervoara i alarmi. Oznake mesta su opisane u <see cref="MessagesEn"/>.</summary>
internal static class TankWatchMessagesEn
{
    public static readonly (string Sr, string En)[] Entries =
    {
        ("Potvrda i utišavanje alarma rezervoara", "Acknowledge and silence tank alarms"), ("Granice, podešavanja i probe zaštite rezervoara", "Tank limits, settings and protection tests"),

        // ---------- Vrste i hitnost ----------
        ("kritična količina", "critical quantity"), ("visok visok nivo", "high high level"), ("visok nivo", "high level"), ("nizak nivo", "low level"), ("nizak nizak nivo", "low low level"),
        ("previsoka temperatura", "temperature too high"), ("preniska temperatura", "temperature too low"), ("prebrzo punjenje", "filling too fast"), ("prebrzo pražnjenje", "emptying too fast"),
        ("neočekivano kretanje", "unexpected movement"), ("izgubljeno merenje", "measurement lost"), ("zamrznuto merenje", "measurement frozen"),
        ("kritičan", "critical"), ("visok prioritet", "high priority"), ("srednji prioritet", "medium priority"), ("nizak prioritet", "low priority"),

        // ---------- Alarmi ----------
        ("Rezervoar {0}: promena {1} L bez otvorene operacije (prag {2} L).", "Tank {0}: change of {1} L with no open operation (threshold {2} L)."),
        ("Rezervoar {0}: promena {1} L suprotna operaciji u toku (prag {2} L).", "Tank {0}: change of {1} L opposite to the operation in progress (threshold {2} L)."),
        ("Rezervoar {0}: nema merenja duže od {1} min.", "Tank {0}: no measurement for more than {1} min."),
        ("Rezervoar {0}: merenje se ne menja duže od {1} min.", "Tank {0}: the measurement has not changed for more than {1} min."),
        ("Rezervoar {0}: {1} ({2} {3#}, granica {4} {5#}).", "Tank {0}: {1} ({2} {3}, limit {4} {5})."),
        ("Alarm: {0}", "Alarm: {0*}"), ("Prestao alarm: {0}", "Alarm ended: {0*}"), ("Potvrđen alarm: {0}", "Alarm acknowledged: {0*}"), ("Vraćen utišan alarm: {0}", "Silenced alarm restored: {0*}"),
        ("Utišan alarm na {0#} min, razlog '{1}': {2}", "Alarm silenced for {0} min, reason '{1}': {2*}"),
        ("Alarm čeka potvrdu: {0}", "Alarm waiting for acknowledgement: {0*}"), ("Niko ga nije potvrdio {0#} min.", "Nobody has acknowledged it for {0} min."),
        ("Mnogo alarma rezervoara odjednom", "Many tank alarms at once"), ("Novih alarma u poslednjih {0#} min: {1}.", "New alarms in the last {0} min: {1}."),
        ("Pogledajte ekran Nadzor rezervoara: povezani alarmi su tamo spojeni u događaje.", "See the Tank monitoring screen: related alarms are joined into events there."),
        ("Verovatan uzrok: {0}", "Probable cause: {0*}"), ("Prvo proverite: {0}", "Check first: {0*}"),
        ("Alarm je već potvrdio {0}.", "The alarm has already been acknowledged by {0}."), ("Ti alarmi su već potvrđeni.", "These alarms have already been acknowledged."),
        ("Razlog utišavanja", "Reason for silencing"), ("Alarm je prestao; nema šta da se utiša.", "The alarm has ended; there is nothing to silence."),
        ("Alarm za kritičnu količinu ne može da se utiša; potvrdite ga i rešite uzrok.", "A critical quantity alarm cannot be silenced; acknowledge it and resolve the cause."),
        ("Utišavanje može da traje od 1 do {0#} minuta.", "Silencing can last from 1 to {0} minutes."), ("Alarm nije utišan.", "The alarm is not silenced."),
        ("Rezervoar {0} je u kritičnom stanju. TMS ne odobrava nova točenja dok alarm traje.", "Tank {0} is in a critical state. TMS does not approve new transfers while the alarm lasts."),
        ("Merač vraća staro merenje.", "The gauge returns an old measurement."), ("Merenje još nije stiglo.", "No measurement has arrived yet."), ("Poslednje merenje je staro.", "The last measurement is old."),
        ("Još nema dovoljno merenja za protok.", "Not enough measurements for the flow yet."),

        // ---------- Operacije ----------
        ("utovar po nalogu {0#}", "loading for shipment {0}"), ("istovar po nalogu {0#}", "unloading for shipment {0}"), ("prepumpavanje {0#}", "transfer {0}"), ("pretovar broda {0#}", "ship transfer {0}"),
        ("pretovar cevovodom {0#}", "pipeline transfer {0}"), ("prijem aditiva po nalogu {0#}", "additive receipt {0}"),

        // ---------- Da li najavljeni prijem staje ----------
        ("Najavljenih {0#} L ({1}) ne staje u rezervoare za tu robu: nedostaje {2#} L prostora.", "The announced {0} L ({1*}) do not fit into the tanks for that product: {2} L of space is missing."),
        ("Rezervoar {0}: najavljeni prijemi zajedno ne staju do gornje granice, višak je {1#} L.", "Tank {0}: the announced receipts together do not fit below the upper limit, the excess is {1} L."),
        ("Rezervoar {0}: najavljenih {1#} L ({2}) ne staje do gornje granice, višak je {3#} L.", "Tank {0}: the announced {1} L ({2*}) do not fit below the upper limit, the excess is {3} L."),
        ("Izaberite drugi rezervoar, podelite količinu ili pre prijema oslobodite prostor.", "Choose another tank, split the quantity or free up space before the receipt."),
        ("Potvrdite alarm i upišite šta je preduzeto.", "Acknowledge the alarm and enter what was done."),

        // ---------- Uzrok, dokazi i provera ----------
        ("Nema merenja za {0#} rezervoara.", "No measurement for {0} tanks."), ("Verovatno je prekinuta veza sa sistemom merenja, a ne kvar pojedinačnih merača.", "The connection to the gauging system is probably down, rather than individual gauges being faulty."),
        ("Merenje je nestalo za {0#} od {1#} rezervoara u roku od nekoliko minuta.", "The measurement disappeared for {0} of {1} tanks within a few minutes."), ("Proverite vezu sa sistemom merenja i njegovo napajanje.", "Check the connection to the gauging system and its power supply."),
        ("Dok merenja nema, količine merite ručno pre svakog prijema.", "While there is no measurement, measure quantities by hand before every receipt."), ("Odgovor sistema merenja: {0}", "Reply of the gauging system: {0*}"),
        ("Roba verovatno prelazi iz rezervoara {0} u rezervoar {1}.", "Product is probably passing from tank {0} to tank {1}."), ("Jedan rezervoar opada, a drugi sa istom robom raste: verovatno je otvoren ventil između njih.", "One tank is falling and another with the same product is rising: a valve between them is probably open."),
        ("Proverite ventile na vezi između ta dva rezervoara.", "Check the valves on the connection between the two tanks."), ("Ako je prepumpavanje namerno, upišite ga u TMS.", "If the transfer is intended, enter it in TMS."),
        ("Verovatno je u kvaru merač ili njegova veza.", "The gauge or its connection is probably faulty."), ("Ostali merači se javljaju: {0#}.", "Other gauges responding: {0}."), ("Izmerite nivo ručno i proverite merač.", "Measure the level by hand and check the gauge."),
        ("Merač verovatno ne osvežava vrednost.", "The gauge is probably not updating its value."), ("Merač verovatno ne osvežava vrednost ili pretovar stoji.", "The gauge is probably not updating its value, or the transfer has stopped."),
        ("Operacija u toku: {0}.", "Operation in progress: {0*}."), ("Izmerite nivo ručno i uporedite sa pokazanim.", "Measure the level by hand and compare it with the reading."), ("Dok se ne proveri, ne oslanjajte se na izračunato vreme do punog.", "Until it is checked, do not rely on the calculated time to full."),
        ("Od {0} UTC promena je {1#} L.", "Since {0} UTC the change is {1} L."), ("Rezervoar se menja suprotno od operacije: verovatno je otvoren pogrešan ventil ili je smer pogrešan.", "The tank is changing opposite to the operation: the wrong valve is probably open or the direction is wrong."),
        ("Proverite koji su ventili otvoreni i smer pretakanja.", "Check which valves are open and the direction of the transfer."), ("Promena temperature objašnjava oko {0#} L.", "The temperature change explains about {0} L."),
        ("Promena se uglavnom poklapa sa promenom temperature robe.", "The change mostly matches the change in product temperature."), ("Uporedite količinu na 15 °C pre i posle promene.", "Compare the quantity at 15 °C before and after the change."),
        ("Gotovo cela promena je nastala između dva merenja.", "Almost the entire change happened between two measurements."), ("Skok odjednom: verovatnija je greška merača ili neupisana operacija nego curenje.", "A sudden jump: a gauge error or an unrecorded operation is more likely than a leak."),
        ("Izmerite nivo ručno i proverite da li je neka operacija ostala neupisana.", "Measure the level by hand and check whether an operation was left unrecorded."), ("Nema otvorenog utovara, prepumpavanja, broda ni cevovoda za ovaj rezervoar.", "There is no open loading, transfer, ship or pipeline for this tank."),
        ("Količina opada bez operacije: sumnja na curenje ili otvoren ventil.", "The quantity is falling with no operation: a leak or an open valve is suspected."), ("Pregledajte rezervoar, tankvanu i ventile.", "Inspect the tank, the bund and the valves."),
        ("Izmerite nivo ručno da potvrdite promenu.", "Measure the level by hand to confirm the change."), ("Nema otvorenog prijema za ovaj rezervoar.", "There is no open receipt for this tank."),
        ("Količina raste bez operacije: sumnja na otvoren ventil ili neupisan prijem.", "The quantity is rising with no operation: an open valve or an unrecorded receipt is suspected."), ("Proverite ventile i da li je neki prijem počeo bez unosa u TMS.", "Check the valves and whether a receipt started without being entered in TMS."),
        ("Temperatura robe je van unetih granica; uzrok se iz podataka ne vidi.", "The product temperature is outside the entered limits; the data does not show the cause."), ("Uporedite sa ručnim merenjem temperature i proverite grejanje, ako ga rezervoar ima.", "Compare with a manual temperature measurement and check the heating, if the tank has it."),
        ("Kada je alarm nastao, u toku je bila operacija: {0}.", "When the alarm was raised, this operation was in progress: {0*}."), ("Rezervoar {0}: sadašnji protok je {1#} L/h.", "Tank {0}: the present flow is {1} L/h."),
        ("Protok je veći od unete granice, a odgovarajuća operacija nije otvorena.", "The flow is above the entered limit and no matching operation is open."), ("Protok operacije je veći od unete granice.", "The flow of the operation is above the entered limit."),
        ("Količina je iznad granice, a prijem nije otvoren: verovatno je ostala od ranijeg prijema ili je granica niska.", "The quantity is above the limit and no receipt is open: it is probably left from an earlier receipt, or the limit is low."), ("Rezervoar se puni prijemom koji je u toku.", "The tank is being filled by the receipt in progress."),
        ("Zaliha je ispod granice, a otprema nije otvorena: verovatno je potrošena ranijim izdavanjem.", "The stock is below the limit and no dispatch is open: it was probably used by earlier dispatches."), ("Rezervoar se prazni otpremom koja je u toku.", "The tank is being emptied by the dispatch in progress."),
        ("Proverite protok na pumpi i ventilima.", "Check the flow at the pump and the valves."), ("Proverite nivo na licu mesta i ne najavljujte nov prijem u ovaj rezervoar.", "Check the level on site and do not announce a new receipt into this tank."),
        ("Proverite nivo na licu mesta i po potrebi zaustavite prijem na opremi.", "Check the level on site and, if needed, stop the receipt on the equipment."), ("Pripremite drugi rezervoar za ostatak robe.", "Prepare another tank for the rest of the product."),
        ("Proverite da li zaliha pokriva današnje utovare i da li je prijem najavljen.", "Check whether the stock covers today's loadings and whether a receipt is announced."),

        // ---------- Pomoćnik ----------
        ("Alarmi rezervoara", "Tank alarms"), ("Hitnost alarma", "Alarm priority"), ("Potvrda", "Acknowledgement"), ("Verovatan uzrok", "Probable cause"), ("Prvo proveriti", "Check first"),
        ("čeka potvrdu", "waiting for acknowledgement"), ("potvrđeno", "acknowledged"), ("Nema alarma koji traju ni alarma bez potvrde.", "There are no active or unacknowledged alarms."),
        ("Uzrok je procena po pravilima. Zaštita rezervoara je u automatici, a ne u TMS-u.", "The cause is an estimate by rules. Tank protection is in the automation, not in TMS."),

        // ---------- Granice i podešavanja ----------
        ("Granice nisu ispravne.", "The limits are not valid."), ("Granica {0} ne može biti negativna.", "The {0} limit cannot be negative."), ("Granica {0} ({1#} L) je veća od kapaciteta rezervoara ({2#} L).", "The {0} limit ({1} L) is above the tank capacity ({2} L)."),
        ("Granica {0} mora biti veća od granice {1}.", "The {0} limit must be above the {1} limit."), ("nizak nizak", "low low"), ("nizak", "low"), ("visok", "high"), ("visok visok", "high high"), ("kritično", "critical"),
        ("Kritičan nivo mora biti veći od nule.", "The critical level must be above zero."), ("Najniža temperatura mora biti manja od najviše.", "The lowest temperature must be below the highest."), ("Najveći protok mora biti veći od nule.", "The maximum flow must be above zero."),
        ("Prag za neočekivano kretanje mora biti veći od nule.", "The threshold for unexpected movement must be above zero."), ("Povratna razlika ne može biti negativna.", "The return difference cannot be negative."), ("Kašnjenje može biti od 0 do 3600 sekundi.", "The delay can be from 0 to 3600 seconds."),
        ("Povratna razlika mora biti manja od razmaka između granica {0} i {1}.", "The return difference must be smaller than the gap between the {0} and {1} limits."), ("Unesite bar jednu granicu.", "Enter at least one limit."),
        ("Izmenjene granice za alarme, rezervoar {0}.", "Alarm limits changed, tank {0}."), ("Izmenjena podešavanja nadzora rezervoara.", "Tank monitoring settings changed."), ("Polje '{0}' mora biti od {1#} do {2#}.", "Field '{0}' must be from {1} to {2}."),
        ("Čitanje merača (s)", "Gauge reading (s)"), ("Merenje zastareva posle (min)", "Measurement is stale after (min)"), ("Protok iz poslednjih (min)", "Flow from the last (min)"), ("Vreme za neočekivano kretanje (h)", "Time for unexpected movement (h)"),
        ("Smirivanje posle operacije (min)", "Settling after an operation (min)"), ("Zamrznuto merenje tokom operacije (min)", "Frozen measurement during an operation (min)"), ("Zamrznuto merenje u miru (h)", "Frozen measurement at rest (h)"), ("Najduže utišavanje (h)", "Longest silencing (h)"),
        ("Poplava alarma (broj)", "Alarm flood (count)"), ("Poplava alarma (min)", "Alarm flood (min)"), ("Ponovno obaveštenje (min)", "Repeat notice (min)"), ("Najava roka probe (dana)", "Test due notice (days)"), ("Najmanji protok (L/h)", "Smallest flow (L/h)"), ("Prag za neočekivano kretanje (L)", "Threshold for unexpected movement (L)"),
        ("U vreme za računanje protoka moraju da stanu bar dva čitanja merača.", "The flow calculation time must cover at least two gauge readings."), ("Merenje ne može da zastari pre drugog čitanja merača.", "The measurement cannot become stale before the second gauge reading."),
        ("Kritičan alarm ostaje kritičan; njegov prioritet se ne menja.", "A critical alarm stays critical; its priority cannot be changed."), ("Mesec se zadaje u obliku GGGG-MM.", "Enter the month as YYYY-MM."),

        // ---------- Probe zaštite ----------
        ("Ko je probao", "Tested by"), ("Datum probe je obavezan.", "The test date is required."), ("Datum probe ne može biti u budućnosti.", "The test date cannot be in the future."), ("Sledeći rok mora biti posle datuma probe.", "The next due date must be after the test date."),
        ("Za probu koja nije prošla upišite šta je nađeno.", "For a test that did not pass, enter what was found."),
        ("Upisana proba zaštite od prepunjavanja, rezervoar {0}: prošla.", "Overfill protection test recorded, tank {0}: passed."), ("Upisana proba zaštite od prepunjavanja, rezervoar {0}: nije prošla.", "Overfill protection test recorded, tank {0}: not passed."),
        ("Obrisan zapis o probi zaštite od prepunjavanja, rezervoar {0}.", "Overfill protection test record deleted, tank {0}."),
        ("Rezervoar {0}: poslednja proba zaštite od prepunjavanja nije prošla ({1#}).", "Tank {0}: the last overfill protection test did not pass ({1})."), ("Rezervoar {0}: rok za probu zaštite od prepunjavanja je prošao ({1#}).", "Tank {0}: the overfill protection test is overdue ({1})."),
        ("Rezervoar {0}: bliži se rok za probu zaštite od prepunjavanja ({1#}).", "Tank {0}: the overfill protection test is due soon ({1})."), ("Dogovorite probu sa održavanjem i upišite rezultat.", "Arrange the test with maintenance and record the result.")
    };
}
