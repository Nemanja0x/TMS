namespace Tms.Application.Localization;

/// <summary>Engleski tekst poruka za funkciju: planiranje unapred. Oznake mesta su opisane u <see cref="MessagesEn"/>.</summary>
internal static class PlanningMessagesEn
{
    public static readonly (string Sr, string En)[] Entries =
    {
        ("Planiranje: podešavanja, proračun i prihvatanje plana dana", "Planning: settings, calculation and accepting the day plan"),
        // podešavanja
        ("Dana unapred", "Days ahead"), ("Dana istorije", "Days of history"), ("Ponovni račun, min", "Recalculate every, min"), ("Sigurnosna zaliha, dana", "Safety stock, days"), ("Porudžbina pokriva, dana", "Order covers, days"),
        ("Vozilo na ostrvu, min", "Vehicle at the bay, min"), ("Pretakanje kompozicije, h", "Train handling, h"), ("Protok prepumpavanja, m3/h", "Tank transfer rate, m3/h"), ("Ljudi na dan", "People per day"), ("Vozila po čoveku", "Vehicles per person"),
        ("Rok isporuke mora biti od 0 do 50 dana.", "The lead time must be between 0 and 50 days."), ("Sigurnosna zaliha ne može biti negativna.", "The safety stock cannot be negative."), ("Količina jedne isporuke mora biti veća od nule.", "The quantity of one delivery must be greater than zero."),
        ("Izmenjena su podešavanja plana.", "Planning settings changed."), ("Izmenjena je nabavka robe {0}.", "Supply settings for {0} changed."), ("Plan nije izračunat: {0*}", "The plan was not calculated: {0*}"),
        ("Plan još nije izračunat.", "The plan has not been calculated yet."),
        // šta ako
        ("Promena potražnje mora biti od -90 do 300 %.", "The demand change must be between -90 and 300 %."), ("Pomeranje može biti najviše 60 dana.", "The shift can be at most 60 days."), ("Izabrani pretovar nije u planu.", "The selected movement is not in the plan."),
        // plan dana
        ("Stavka plana ne postoji.", "The plan item does not exist."), ("O ovoj stavci je već odlučeno.", "This item has already been decided."),
        ("Prihvaćena stavka plana dana: {0*}", "Day plan item accepted: {0*}"), ("Odbijena stavka plana dana: {0*}", "Day plan item rejected: {0*}"), ("Iz plana dana", "From the day plan"),
        ("Termin je u međuvremenu iskorišćen ili otkazan.", "The appointment has been used or cancelled in the meantime."), ("Predloženi termin više nije slobodan. Ponovo izračunajte plan.", "The proposed slot is no longer free. Recalculate the plan."),
        ("Prepumpajte {0#} L robe {1} iz rezervoara {2} u rezervoar {3}", "Transfer {0} L of {1} from tank {2} to tank {3}"),
        ("Rezervoar {0} ostaje prazan {1}", "Tank {0} runs empty on {1}"), ("Utovar ne staje: bez toga {0#} L ne bi moglo da se utoči.", "Loading does not stop: without this, {0} L could not be loaded."), ("Prijem ne mora da se prekida zbog promene rezervoara.", "The receipt does not have to be interrupted to change tanks."),
        ("Pomerite termin {0} (vozilo {1}) sa {2} na {3}, pa javite prevozniku.", "Move appointment {0} (vehicle {1}) from {2} to {3}, then tell the carrier."), ("Vozilo ne čeka oko {0#} min.", "The vehicle avoids waiting about {0} min."), ("Vozilo ne dolazi uzalud.", "The vehicle does not come in vain."),
        ("Pustite prvo {0*}, pa onda {1*}", "Run {0*} first, then {1*}"), ("Sudara u planu je manje za {0#}.", "Conflicts in the plan drop by {0}."), ("Taj sudar nestaje iz plana.", "This conflict disappears from the plan."),
        ("Naručite {0#} L robe {1}", "Order {0} L of {1}"), ("Bez porudžbine robe nestaje {0}", "Without an order the goods run out on {0}"), ("Bez porudžbine zaliha pada ispod sigurnosne {0}", "Without an order the stock falls below the safety level on {0}"),
        ("Za {0} pozovite još ljudi: {1#}.", "For {0}, call in more people: {1}."), ("Očekuje se {0#} vozila, a {1#} ljudi može da opsluži {2#}.", "{0} vehicles are expected, and {1} people can serve {2}."), ("Vozila koja inače ne bi stigla na red: {0#}.", "Vehicles that would otherwise not be served: {0}."),
        ("Brod ne čeka vez oko {0#} h.", "The vessel avoids waiting for the berth about {0} h."),
        // sudari
        ("Robe {0} nestaje {1}.", "{0} runs out on {1}."), ("Robe {0} od {1} ima manje od sigurnosne zalihe ({2#} L).", "From {1}, {0} is below the safety stock ({2} L)."), ("Naručite najkasnije {0}", "Order by {0}"), ("Ubrzajte prijem ili pomerite otpremu.", "Speed up the receipt or postpone dispatch."),
        ("Rezervoar iz kog se toči {0} ostaje prazan {1}, a robe ima u drugom.", "The tank {0} is loaded from runs empty on {1}, while another tank still has stock."), ("Prepumpajte robu ili dodelite rukama drugi rezervoar.", "Transfer the goods or assign another tank to the arms."),
        ("{0*}: nema mesta za {1#} L robe {2}.", "{0*}: no room for {1} L of {2}."), ("Mesta za celu količinu ima od {0}.", "There is room for the whole quantity from {0}."), ("Mesta za celu količinu nema do kraja plana.", "There is no room for the whole quantity until the end of the plan."),
        ("{0*}: u rezervoar {1} ne staje {2#} L, a mesta ima u drugom.", "{0*}: {2} L does not fit into tank {1}, while another tank has room."), ("Promenite rezervoar ili prepumpajte robu pre prijema.", "Change the tank or transfer the goods before the receipt."),
        ("{0*}: nedostaje {1#} L robe {2}.", "{0*}: {1} L of {2} is missing."), ("Pomerite utovar ili obezbedite robu.", "Postpone loading or secure the goods."),
        ("{0*} počinje {1#} h posle planiranog vremena.", "{0*} starts {1} h after the planned time."), ("Javite prevozniku ili promenite redosled serija.", "Tell the carrier or change the order of batches."),
        ("Na istom vezu ({0*}) su u isto vreme {1*} i {2*}, od {3}.", "{1*} and {2*} are at the same berth ({0*}) at the same time, from {3}."), ("Pomerite dolazak drugog broda na {0} ili ga primite na drugi vez.", "Move the arrival of the second vessel to {0} or take it at another berth."),
        ("Rezervoar {0} u isto vreme koriste {1*} i {2*}, od {3}.", "Tank {0} is used at the same time by {1*} and {2*}, from {3}."), ("Dodelite jednom od njih drugi rezervoar ili pomerite početak.", "Assign another tank to one of them or move its start."),
        ("Dok traje {0*}, utovar iz rezervoara {1} nije dozvoljen. Termina u to vreme: {2#}.", "While {0*} is in progress, loading from tank {1} is not allowed. Appointments at that time: {2}."), ("Dodelite rukama drugi rezervoar ili pomerite termine.", "Assign another tank to the arms or move the appointments."),
        ("Od {0} na pretakalištu treba da stoji {1#} vagona, a mesta ima {2#}.", "From {0}, {1} wagons should stand at the rail station, and there are {2} places."), ("Pomerite jednu kompoziciju.", "Move one train."),
        ("U terminu {0} je zakazano {1#} vozila, a ostrva mogu da prime {2#}.", "{1} vehicles are booked in the slot {0}, and the bays can take {2}."), ("Pomerite deo termina.", "Move some of the appointments."),
        ("Vozilo {0} ima termin {1}, a robu {2} tada ne toči nijedna ruka.", "Vehicle {0} has an appointment on {1}, but no arm loads {2} at that time."), ("Pomerite termin ili osposobite ruku.", "Move the appointment or restore the arm."),
        ("Vozilo {0} ima termin {1}, a robe {2} tada neće biti.", "Vehicle {0} has an appointment on {1}, but {2} will be out of stock."), ("Pomerite termin za posle prijema.", "Move the appointment to after the receipt."),
        ("Dana {0} se očekuje {1#} vozila, a ostrva mogu da prime {2#}.", "On {0}, {1} vehicles are expected, and the bays can take {2}."), ("Produžite rad ili deo otpreme pomerite na drugi dan.", "Extend working hours or move part of the dispatch to another day."),
        ("Ruke za robu {0} mogu da prime {1#} vozila na dan, a {2} se očekuje {3#}.", "The arms for {0} can take {1} vehicles a day, and {3} are expected on {2}."), ("Osposobite ruku ili deo otpreme pomerite na drugi dan.", "Restore the arm or move part of the dispatch to another day."),
        // radovi i mešanje
        ("Dozvola {0#}", "Permit {0}"), ("Mešanje", "Blending"),
        ("Od {0} nedostaje {1#} L robe {2} za otpremu, jer je ostatak u zatvorenom rezervoaru.", "From {0}, {1} L of {2} is missing for dispatch, because the rest is in a closed tank."), ("Pomerite radove ili mešanje, ili pre njih prepumpajte robu.", "Move the work or the blend, or transfer the goods before they start."),
        ("{0*}: rezervoar {1} je tada zatvoren ({2*}).", "{0*}: tank {1} is closed at that time ({2*})."), ("Pomerite jedno od njih ili izaberite drugi rezervoar.", "Move one of them or choose another tank."),
        ("Smanjite količine ili obezbedite robu pre mešanja.", "Reduce the quantities or secure the goods before blending."), ("Počnite mešanje kada nema termina ili dodelite rukama drugi rezervoar.", "Start blending when there are no appointments, or assign another tank to the arms."),
        // porudžbina
        ("Zaliha pada ispod sigurnosne ({0#} L) dana {1}", "The stock falls below the safety level ({0} L) on {1}"), ("Upišite rok isporuke da bi se izračunalo do kada treba naručiti.", "Enter the lead time so that the latest order day can be calculated."),
        ("Uz rok isporuke od {0#} dana trebalo je naručiti do {1}", "With a lead time of {0} days, the order was due by {1}"), ("Uz rok isporuke od {0#} dana naručite najkasnije {1}", "With a lead time of {0} days, order by {1}"),
        ("Količina pokriva {0#} dana otpreme i vraća sigurnosnu zalihu.", "The quantity covers {0} days of dispatch and restores the safety stock."), ("Potrebno je {0#} L, a u rezervoare staje {1#} L.", "{0} L is needed, and the tanks have room for {1} L."),
        ("Već je naručeno {0#} L bez najavljenog dolaska; to nije uračunato.", "{0} L is already ordered without an announced arrival; it is not included."), ("Od najavljenih prijema je uračunato {0#} L.", "{0} L from announced receipts is included."),
        ("Najavljeni prijemi pokrivaju potrebu, ali stižu kasno: ubrzajte ih umesto nove porudžbine.", "The announced receipts cover the need but arrive late: speed them up instead of placing a new order."),
        // kako je prognoza nastala
        ("Istorije nema dovoljno za prognozu: ima {0#} dana, a treba bar {1#}. Računa se samo ono što je zakazano i naručeno.", "There is not enough history for a forecast: there are {0} days and at least {1} are needed. Only what is booked and ordered is counted."),
        ("Istorije ima samo {0#} dana, pa je prognoza prosek tih dana: {1#} L. Za razliku među danima u nedelji treba bar {2#}.", "There are only {0} days of history, so the forecast is their average: {1} L. Telling weekdays apart needs at least {2}."),
        ("Poslednjih {0#} dana je prosečno otpremano {1#} L na dan.", "In the last {0} days, {1} L a day was dispatched on average."), ("Najviše ide u {0} ({1#} % proseka), a najmanje u {2} ({3#} %).", "The most goes out on {0} ({1} % of the average) and the least on {2} ({3} %)."),
        ("ponedeljak", "Monday"), ("utorak", "Tuesday"), ("sreda", "Wednesday"), ("četvrtak", "Thursday"), ("petak", "Friday"), ("subota", "Saturday"), ("nedelja", "Sunday"),
        ("Kretanje nije uračunato: za to treba bar {0#} dana istorije.", "The trend is not included: it needs at least {0} days of history."), ("Otprema se u poslednja dva meseca nije bitno menjala.", "Dispatch has not changed much in the last two months."),
        ("Otprema je porasla {0#} % u odnosu na četiri nedelje ranije; u prognozu ulazi najviše polovina toga.", "Dispatch rose {0} % compared with four weeks earlier; at most half of that enters the forecast."), ("Otprema je pala {0#} % u odnosu na četiri nedelje ranije; u prognozu ulazi najviše polovina toga.", "Dispatch fell {0} % compared with four weeks earlier; at most half of that enters the forecast."),
        ("Raspon je iz greške istog računa na ranijim danima: u 8 od 10 provera stvarna otprema je bila u njemu. Provera je bilo {0#}.", "The range comes from the error of the same calculation on earlier days: in 8 of 10 checks the actual dispatch was within it. There were {0} checks."),
        ("Raspon je najmanja i najveća dnevna otprema iz istorije, jer za proveru računa još nema dovoljno dana.", "The range is the lowest and highest daily dispatch in the history, because there are not enough days yet to check the calculation."),
        ("Dana kada je zakazano i naručeno više od toga: {0#}. Tada važi zakazana količina.", "Days when more than that is booked and ordered: {0}. The booked quantity applies then."),
        // nazivi na vremenskoj liniji
        ("Voz {0} ({1})", "Train {0} ({1})"), ("Istovar {0} ({1})", "Unloading {0} ({1})"), ("Brod {0} ({1})", "Vessel {0} ({1})"), ("Serija {0} ({1})", "Batch {0} ({1})"), ("Transfer {0}", "Transfer {0}"),
        ("Vagon pretakalište", "Rail station"), ("Istovar autocisterni", "Truck unloading bays"), ("Vez nije izabran", "Berth not selected"),
        // pomoćnik
        ("Prognoza otpreme po robi za naredne dane, sa rasponom, objašnjenjem i danom kada robe nestaje.", "Dispatch forecast by goods for the coming days, with the range, explanation and the day the goods run out."), ("Naziv robe ili deo naziva; prazno: sve robe.", "Name of the goods or part of it; empty: all goods."),
        ("Predlog plana dana: šta uraditi, zašto i šta se time štedi.", "Proposed day plan: what to do, why and what it saves."), ("Račun je po pravilima iz istorije otpreme, bez AI modela.", "Calculated by rules from the dispatch history, without an AI model."),
        ("Predlog je napravljen po pravilima. Svaku stavku prihvata čovek.", "The proposal is made by rules. A person accepts each item."), ("Prognoza otpreme", "Dispatch forecast"), ("Prognoza otpreme: {0}", "Dispatch forecast: {0}"), ("Plan dana", "Day plan"),
        ("Očekivano L", "Expected L"), ("Najmanje L", "Lowest L"), ("Najviše L", "Highest L"), ("Zakazano L", "Booked L"), ("Zaliha na kraju dana L", "Stock at end of day L"), ("Zaliha L", "Stock L"), ("Danas L", "Today L"), ("Sledećih 7 dana L", "Next 7 days L"), ("Robe nestaje", "Runs out"),
        ("Naručiti najkasnije", "Order by"), ("Predložena količina L", "Proposed quantity L"), ("Do kada", "By when"), ("Ušteda", "Saving"), ("Odluka", "Decision"), ("Prihvaćeno", "Accepted"), ("Odbijeno", "Rejected"), ("Čeka odluku", "Waiting for a decision"),
    };
}
