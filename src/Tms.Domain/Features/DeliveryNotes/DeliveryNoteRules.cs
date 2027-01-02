using System.Text.RegularExpressions;

namespace Tms.Domain.Rules;

/// <summary>Podatak koji nedostaje ili nije ispravan. <paramref name="Field"/> je deo otpremnice na kome se ispravlja.</summary>
public record DeliveryGap(string Field, string Text);
public enum DeliveryDeadlineKind { Paper, Confirm, Receipt, Answer, Validity }
public record DeliveryDeadline(DeliveryDeadlineKind Kind, DateOnly DueOn, string Text);
/// <param name="Why">Zašto je stalo.</param>
/// <param name="Advice">Šta čovek može da uradi.</param>
public record DeliveryExplanation(string Why, string Advice);

/// <summary>Pravila otpremnice bez skladišta: šta nedostaje, šta se sme, do kada i zašto je stalo.</summary>
public static class DeliveryNoteRules
{
    private static bool Digits(string? s, int count) => s is not null && s.Length == count && s.All(char.IsAsciiDigit);

    /// <summary>Ograničenja iz tehničkog uputstva portala (obavezna polja i njihov oblik).</summary>
    public static List<DeliveryGap> Gaps(DeliveryNote n)
    {
        var gaps = new List<DeliveryGap>();
        Party(n.Sender, "sender", "Pošiljalac"); Party(n.Receiver, "receiver", "Primalac");
        if (n.Mode == TransportMode.Truck)
        {
            if (n.Transport is DeliveryTransport.PersonalPickup or DeliveryTransport.PersonalDelivery) gaps.Add(new("transport", "Lično preuzimanje i lična dostava traže podatke kurira, koje TMS nema. Takvu otpremnicu unesite na portalu."));
            if (n.Transport is DeliveryTransport.Own or DeliveryTransport.Carrier or DeliveryTransport.ReceiverTransport) { if (n.Carrier is null) gaps.Add(new("carrier", "Prevoznik nije upisan.")); else Party(n.Carrier, "carrier", "Prevoznik"); }
            if (string.IsNullOrWhiteSpace(n.Vehicle)) gaps.Add(new("vehicle", "Registracija vozila nije upisana."));
        }
        if (string.IsNullOrWhiteSpace(n.From.Street) || string.IsNullOrWhiteSpace(n.From.City)) gaps.Add(new("from", "Adresa otpreme mora imati ulicu i mesto."));
        if (string.IsNullOrWhiteSpace(n.To.Street) || string.IsNullOrWhiteSpace(n.To.City)) gaps.Add(new("to", "Adresa isporuke mora imati ulicu i mesto."));
        if (n.PlannedStartUtc is { } start && n.PlannedEndUtc is { } end && end <= start) gaps.Add(new("time", "Planirani dolazak mora biti posle polaska."));
        if (n.Lines.Count == 0) gaps.Add(new("lines", "Nema nijedne stavke robe."));
        foreach (var l in n.Lines)
        {
            if (l.Quantity <= 0) gaps.Add(new("lines", $"Stavka {l.Number}: količina mora biti veća od nule."));
            if (string.IsNullOrWhiteSpace(l.Name)) gaps.Add(new("lines", $"Stavka {l.Number}: naziv robe nije upisan."));
            if (string.IsNullOrWhiteSpace(l.Code)) gaps.Add(new("lines", $"Stavka {l.Number}: šifra robe nije upisana."));
            if (l.Excise && l.Density15 is not > 0) gaps.Add(new("lines", $"Stavka {l.Number}: za akcizni derivat je obavezna gustina."));
            if (l.Hazard is { Hazardous: true } h) Hazard(h, l.Number);
        }
        return gaps;

        void Hazard(DeliveryHazardData h, int line)
        {
            void Gap(string text) => gaps.Add(new("hazard", text));
            if (!Digits(h.UnNumber, 4)) Gap($"Stavka {line}: opasna roba mora imati UN broj od 4 cifre.");
            if (string.IsNullOrWhiteSpace(h.ShippingName)) Gap($"Stavka {line}: naziv opasne robe za prevoz nije upisan.");
            if (string.IsNullOrWhiteSpace(h.HazardClass)) Gap($"Stavka {line}: klasa opasnosti nije upisana.");
            if (string.IsNullOrWhiteSpace(h.PackingGroup)) Gap($"Stavka {line}: ambalažna grupa nije upisana. Ako je roba nema, izaberite „nema“.");
            if (string.IsNullOrWhiteSpace(h.TunnelCode)) Gap($"Stavka {line}: kod tunela nije upisan. Ako ga roba nema, upišite crtu.");
            if (!h.Confirmed) Gap($"Stavka {line}: podaci o opasnoj robi nisu potvrđeni.");
        }
        void Party(DeliveryPartyData p, string field, string who)
        {
            if (string.IsNullOrWhiteSpace(p.Name)) gaps.Add(new(field, $"{who}: naziv nije upisan."));
            if (!Digits(p.TaxId, 9)) gaps.Add(new(field, $"{who}: PIB mora imati 9 cifara."));
            if (!Digits(p.RegistrationNumber, 8)) gaps.Add(new(field, $"{who}: matični broj mora imati 8 cifara."));
            if (string.IsNullOrWhiteSpace(p.Street) || string.IsNullOrWhiteSpace(p.City)) gaps.Add(new(field, $"{who}: adresa mora imati ulicu i mesto."));
            if (!string.IsNullOrEmpty(p.PublicSectorId) && !Digits(p.PublicSectorId, 5)) gaps.Add(new(field, $"{who}: JBKJS mora imati 5 cifara."));
        }
    }

    public static bool Editable(DeliveryNote n) => n.Status == DeliveryNoteStatus.Draft || n.Status == DeliveryNoteStatus.Paper || n.Status == DeliveryNoteStatus.Error;
    /// <summary>Otpremnica se može poslati: nova, neuspela, ili papirna koju treba naknadno uneti.</summary>
    public static bool CanSend(DeliveryNote n) => n.Outgoing && Editable(n);
    /// <summary>Storno je moguć dok roba nije primljena.</summary>
    public static bool CanCancel(DeliveryNote n) => n.Outgoing && (n.Status is DeliveryNoteStatus.Draft or DeliveryNoteStatus.Sent or DeliveryNoteStatus.Error || n.Status == DeliveryNoteStatus.Paper);
    public static bool CanPaper(DeliveryNote n) => n.Outgoing && (Editable(n) || n.Status == DeliveryNoteStatus.Sending) && n.PaperUtc is null;
    public static bool CanStart(DeliveryNote n) => n.Outgoing && n.Status == DeliveryNoteStatus.Sent && n.StartedUtc is null;
    public static bool CanAnswer(DeliveryNote n) => n.Outgoing && n.Status == DeliveryNoteStatus.Partial && n.ReceiptAnswer is null;
    public static bool CanConfirm(DeliveryNote n) => !n.Outgoing && n.Status == DeliveryNoteStatus.Sent;
    public static bool CanReceipt(DeliveryNote n) => !n.Outgoing && n.Status == DeliveryNoteStatus.Received;

    /// <summary>Ishod prijemnice: odlučuje ono što je odbijeno. Manjak bez odbijanja se vidi uz stavku, ali ne menja ishod.</summary>
    public static DeliveryNoteStatus Outcome(IEnumerable<DeliveryNoteLine> lines)
    {
        var all = lines.ToList(); var rejected = all.Sum(l => l.Rejected ?? 0); if (rejected <= 0) return DeliveryNoteStatus.Accepted;
        return all.Sum(l => (l.Received ?? 0) - (l.Rejected ?? 0)) <= 0 ? DeliveryNoteStatus.Rejected : DeliveryNoteStatus.Partial;
    }

    /// <summary>Rok koji trenutno teče. Radni dani su bez subote i nedelje; praznike terminal računa sam.</summary>
    public static DeliveryDeadline? Deadline(DeliveryNote n, DeliveryNoteSettings s, Func<DateTime, DateOnly> day)
    {
        if (n.Status != DeliveryNoteStatus.Cancelled && n.PaperEnteredUtc is null && n.PaperUtc is { } paper) return new(DeliveryDeadlineKind.Paper, CountryPacks.AddWorkingDays(day(paper), s.PaperWorkingDays), "Papirnu otpremnicu uneti u portal");
        if (!n.Outgoing)
        {
            if (CanConfirm(n) && n.ReceiptStartedUtc is { } started) return new(DeliveryDeadlineKind.Confirm, CountryPacks.AddWorkingDays(day(started), s.ConfirmWorkingDays), "Potvrditi fizički prijem");
            return CanReceipt(n) && n.ConfirmedUtc is { } confirmed ? new(DeliveryDeadlineKind.Receipt, day(confirmed).AddDays(s.ReceiptDays), "Poslati prijemnicu") : null;
        }
        if (CanAnswer(n) && n.ReceiptUtc is { } receipt) return new(DeliveryDeadlineKind.Answer, day(receipt).AddDays(s.AnswerDays), "Odgovoriti na delimičan prijem");
        return n.Status == DeliveryNoteStatus.Sent && (n.StartedUtc ?? n.PlannedStartUtc ?? n.SentUtc) is { } left ? new(DeliveryDeadlineKind.Validity, day(left).AddDays(s.ValidityDays), "Primalac treba da potvrdi prijem") : null;
    }

    private static readonly Regex Validation = new(@"\b[A-Z]{2,}(?:-[A-Z]+)*-\d{2,}\b", RegexOptions.CultureInvariant);
    /// <summary>Šta greška sa portala znači i kako se ispravlja. Nepoznata oznaka se tako i kaže.</summary>
    public static DeliveryExplanation? Explain(DeliveryNote n)
    {
        if (n.ErrorIn is not null)
        {
            var text = $"{n.ErrorCode} {n.ErrorText}"; bool Has(params string[] words) => words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
            if (Has("DocumentNumberAlreadyExists")) return new("Otpremnica sa ovim brojem već postoji na portalu.", "Proverite na portalu da li je ranije slanje ipak prošlo. Ako jeste, upišite njenu oznaku ručno. Ako nije ista roba, promenite broj.");
            if (Has("ReceiverCompanyNotFound")) return new("Portal ne poznaje primaoca sa ovim brojem.", "Proverite PIB primaoca, a za korisnika javnih sredstava i JBKJS.");
            if (Has("ReceiverCompanyStatusNotActive")) return new("Primalac nije aktivan na portalu.", "Zatražite od primaoca da proveri svoj status na portalu. Do tada otpremnica ne može da mu se pošalje.");
            if (Has("SenderNotActiveCarrier")) return new("Firma koja šalje nije prijavljena kao aktivan prevoznik.", "Proverite način otpreme. Ako roba ide sa tuđim prevoznikom, izaberite „Prevoznik“ i upišite njegove podatke.");
            if (Has("CannotSendDocumentOnBehalfOfOtherCompany", "PARTY-16")) return new("PIB pošiljaoca nije PIB firme čijim se ključem šalje.", "Uskladite podatke pošiljaoca sa firmom kojoj pripada ključ za portal.");
            if (Has("TransportationAlreadyStarted")) return new("Prevoz je na portalu već počeo.", "Ova izmena više nije moguća. Osvežite stanje i nastavite sa prijemom.");
            if (Has("InvalidDespatchAdviceStatus")) return new("Otpremnica je na portalu u stanju koje ne dozvoljava ovu radnju.", "Proverite stanje na portalu: možda je otpremnica već potvrđena ili stornirana.");
            if (Has("ReferencedDocumentNotFound")) return new("Portal ne nalazi otpremnicu na koju se poruka odnosi.", "Proverite broj i datum izdavanja otpremnice i PIB pošiljaoca.");
            if (Has("DATE-03")) return new("Datum izdavanja nije današnji.", "Pošaljite ponovo: TMS pri novom slanju upisuje današnji datum.");
            if (Has("SHIPMENT-25")) return new("Vreme polaska je već prošlo u trenutku slanja.", "Upišite novo vreme polaska, pa pošaljite ponovo.");
            if (Has("TYPE-CODE")) return new("Vrsta dokumenta nije ispravno označena.", "Ako su pošiljalac i primalac ista firma, otpremnica je interna. Proverite oba PIB-a.");
            if (Has("LicensePlate")) return new("Registracija vozila nedostaje ili nije ispravna.", "Upišite registraciju vozila, pa pošaljite ponovo.");
            if (Has("CarrierParty")) return new("Nedostaju podaci prevoznika.", "Upišite prevoznika ili promenite način otpreme.");
            if (Has("StreetName", "CityName")) return new("Adresa nije potpuna.", "Upišite ulicu i mesto pošiljaoca, primaoca, prevoznika i mesta isporuke.");
            if (Has("AKCIZE", "AdditionalItemProperty")) return new("Podaci o akciznoj robi nisu potpuni.", "Proverite gustinu na svakoj stavci.");
            if (Has("RejectedQuantity")) return new("Odbijena količina je veća od primljene.", "Ispravite količine na prijemnici.");
            if (Has("EstimatedDelivery")) return new("Planirani dolazak je pre polaska ili je već prošao.", "Ispravite planirani dolazak, pa pošaljite ponovo.");
            if (Has("XmlInvalid") || Validation.IsMatch(text)) return new("Portal je našao neispravan podatak u otpremnici.", "Pročitajte poruku portala ispod i ispravite navedeno polje.");
            return new("Portal nije prihvatio poruku, a razlog TMS ne prepoznaje.", "Pročitajte poruku portala ispod. Ako nije jasna, obratite se podršci portala.");
        }
        if (n.Status is not (DeliveryNoteStatus.Rejected or DeliveryNoteStatus.Partial)) return null;
        if (n.ReceiptAutomatic) return new("Primalac nije poslao prijemnicu u roku, pa se otpremnica vodi kao odbijena.", "Dogovorite sa primaocem šta je stvarno primljeno. Za robu koja je primljena potrebna je nova otpremnica.");
        if (n.Status == DeliveryNoteStatus.Rejected && n.ReceiptAnswer == false) return new("Delimičan prijem niste prihvatili, pa se otpremnica vodi kao odbijena.", "Organizujte povraćaj robe ili napravite novu otpremnicu po dogovoru.");
        var refused = n.Lines.Where(l => l.Rejected > 0).ToList(); var list = string.Join("; ", refused.Select(l => $"{l.Name}: {l.Rejected:0} L{(string.IsNullOrWhiteSpace(l.Remark) ? "" : $" ({l.Remark})")}"));
        var why = refused.Count == 0 ? "Primalac je odbio robu, a količine nije naveo." : $"Odbijeno je: {list}.";
        if (!n.Outgoing) return new(why, "Dogovorite povraćaj odbijene robe sa pošiljaocem.");
        return n.Status == DeliveryNoteStatus.Partial && n.ReceiptAnswer is null ? new(why, "Prihvatite delimičan prijem ili ga odbijte. Bez odgovora u roku smatra se da je sve odbijeno.") : new(why, "Proverite razlog sa primaocem i uporedite sa merenjem i kvalitetom na utovaru, pa organizujte povraćaj.");
    }
}

/// <summary>Šta nedostaje za EMCS poruku. Oblik polja je iz javno objavljene šeme (DDNEA, verzija 3.23).</summary>
public static class EmcsRules
{
    private static bool Like(string? s, string pattern) => s is not null && Regex.IsMatch(s, $"^(?:{pattern})$", RegexOptions.CultureInvariant);
    public static List<DeliveryGap> Gaps(EmcsDraft d)
    {
        var gaps = new List<DeliveryGap>(); void Need(bool ok, string field, string text) { if (!ok) gaps.Add(new(field, text)); }
        Need(Like(d.SenderCountry, "[A-Z]{2}"), "senderCountry", "Zemlja pošiljaoca poruke: dva velika slova.");
        Need(Like(d.Language, "[a-z]{2}"), "language", "Jezik podataka: dva mala slova.");
        Need(Like(d.ExciseProductCode, ".{4}"), "exciseProductCode", "Šifra akcizne robe ima 4 znaka.");
        if (d.Kind == EmcsKind.Ie815)
        {
            Trader(d.Consignor, "consignor", "Pošiljalac", true); Trader(d.Consignee, "consignee", "Primalac", false);
            Need(d.DispatchWarehouse is null || Like(d.DispatchWarehouse, "[A-Z]{2}[a-zA-Z0-9]{11}"), "dispatchWarehouse", "Broj skladišta otpreme: dva slova i 11 znakova.");
            Need(Like(d.DispatchOffice, "[A-Z]{2}[a-zA-Z0-9]{6}"), "dispatchOffice", "Nadležna služba otpreme: dva slova i 6 znakova.");
            Need(Like(d.DestinationType, "[0-9]{1,2}"), "destinationType", "Vrsta odredišta nije upisana."); Need(Like(d.OriginType, "[123]"), "originType", "Vrsta porekla je 1, 2 ili 3.");
            Need(Like(d.TransportArrangement, "[1-4]"), "transportArrangement", "Ko organizuje prevoz: od 1 do 4."); Need(Like(d.TransportMode, "[0-9]{1,2}"), "transportMode", "Šifra načina prevoza nije upisana.");
            Need(Like(d.TransportUnit, "[1-9][0-9]?"), "transportUnit", "Šifra transportne jedinice nije upisana."); Need(Like(d.GuarantorType, "[0-9]{1,4}"), "guarantorType", "Vrsta garancije nije upisana.");
            Need(Like(d.JourneyTime, "H([01][0-9]|2[0-4])|D([0-3][0-9]|4[0-5])"), "journeyTime", "Trajanje puta: H i sati, ili D i dani (npr. H12 ili D02).");
            Need(Like(d.PackageKind, ".{2}"), "packageKind", "Šifra pakovanja ima 2 znaka."); Need(Like(d.CnCode, "[0-9]{8}"), "cnCode", "Carinska oznaka robe ima 8 cifara.");
            Need(!string.IsNullOrWhiteSpace(d.InvoiceNumber), "invoiceNumber", "Broj fakture ili otpremnice nije upisan."); Need(d.DispatchUtc is not null, "dispatchUtc", "Vreme otpreme nije upisano.");
            Need(d.Quantity > 0, "quantity", "Količina nije upisana."); Need(d.NetMassKg > 0, "netMassKg", "Neto masa nije upisana."); Need(d.GrossMassKg >= d.NetMassKg && d.GrossMassKg > 0, "grossMassKg", "Bruto masa ne može biti manja od neto mase.");
        }
        else
        {
            Trader(d.Consignee, "consignee", "Primalac", false); Need(Like(d.Arc, "[0-9]{2}[A-Z]{2}[A-Z0-9]{16}[0-9]"), "arc", "Oznaka dokumenta (ARC) ima 21 znak."); Need(d.Sequence is > 0 and < 100, "sequence", "Redni broj izmene dokumenta je od 1 do 99.");
            Need(d.ArrivedOn is not null, "arrivedOn", "Dan prispeća nije upisan."); Need(d.Conclusion is >= 1 and <= 4, "conclusion", "Zaključak prijema je od 1 do 4.");
            Need(d.DestinationOffice is null || Like(d.DestinationOffice, "[A-Z]{2}[a-zA-Z0-9]{6}"), "destinationOffice", "Nadležna služba odredišta: dva slova i 6 znakova.");
            Need(d.Conclusion != 4 || d.Refused > 0, "refused", "Kod delimičnog odbijanja upišite odbijenu količinu."); Need(d.ReasonCode is null || Like(d.ReasonCode, "[0-9]{1,2}"), "reasonCode", "Šifra razloga ima jednu ili dve cifre.");
        }
        return gaps;

        void Trader(EmcsTrader t, string field, string who, bool number)
        {
            Need(!string.IsNullOrWhiteSpace(t.Name), field, $"{who}: naziv nije upisan."); Need(!string.IsNullOrWhiteSpace(t.City) && !string.IsNullOrWhiteSpace(t.PostalCode) && !string.IsNullOrWhiteSpace(t.Street), field, $"{who}: ulica, mesto i poštanski broj su obavezni.");
            if (number) Need(Like(t.ExciseNumber, "[A-Z]{2}[a-zA-Z0-9]{11}"), field, $"{who}: akcizni broj ima dva slova i 11 znakova.");
            else Need(t.ExciseNumber is null || t.ExciseNumber.Length is > 0 and <= 16, field, $"{who}: akcizni broj može imati najviše 16 znakova.");
        }
    }
}
