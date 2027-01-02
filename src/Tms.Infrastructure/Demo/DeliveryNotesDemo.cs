using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure;

/// <summary>
/// Otpremnice izmišljenog terminala: jedna nepotpuna, jedna delimično prihvaćena, jedna u grešci i jedna ulazna kojoj ističe rok.
/// Firme, brojevi i oznake su izmišljeni i ne postoje ni u jednom registru.
/// </summary>
internal static class DeliveryNotesDemo
{
    public static void Run(IServiceProvider sp, string language)
    {
        string X(string sr, string en) => language == "sr" ? sr : en;
        var store = sp.GetRequiredService<ITmsStore>(); var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime; var notes = sp.GetRequiredService<DeliveryNoteService>();
        if (store.Set<DeliveryNote>().Any() || store.Set<Company>().FirstOrDefault(c => c.ExternalId == "2002") is not { } buyer || store.Set<Product>().Where(p => p.State == MasterState.Valid).OrderBy(p => p.Id).ToList() is not { Count: > 0 } products) return;
        var supplier = store.Set<Company>().OrderBy(c => c.Id).ToList().FirstOrDefault(c => c.Types.HasFlag(CompanyType.Supplier)) ?? buyer; var carrier = store.Set<Company>().OrderBy(c => c.Id).ToList().FirstOrDefault(c => c.Types.HasFlag(CompanyType.Carrier)) ?? buyer;
        DeliveryPartyData Data(string name, int i, string street, string city) => new() { Name = name, TaxId = $"{900000000 + i}", RegistrationNumber = $"{90000000 + i}", Street = street, City = city, PostalCode = $"{10000 + i}" };
        notes.Save(new DeliveryNoteSettings { Enabled = true });
        notes.Save(new DeliveryParty { Data = Data(sp.GetRequiredService<TerminalService>().Current().Name, 1, X("Terminalska 1", "Terminal Road 1"), X("Primer", "Sampletown")) });
        var to = Data(buyer.Name, 2, X("Pumpna 5", "Station Street 5"), X("Novi Primer", "New Sample")); notes.Save(new DeliveryParty { CompanyId = buyer.Id, Data = to }); var haul = Data(carrier.Name, 3, X("Putna 8", "Haulage Lane 8"), X("Primer", "Sampletown")); if (carrier.Id != buyer.Id) notes.Save(new DeliveryParty { CompanyId = carrier.Id, Data = haul });
        var product = products[0]; var our = notes.Parties().First(p => p.CompanyId is null).Data;
        // Primer podataka za dizel, namerno nepotvrđen: terminal ih proverava i potvrđuje. Za ostalu robu se ništa ne tvrdi.
        var hazard = product.Code != "ED" ? null : store.Add(new DeliveryHazard { ProductId = product.Id, Example = true, Source = X("Primer iz probnih podataka", "Example from the trial data"), Data = new() { Hazardous = true, UnNumber = "1202", ShippingName = X("DIZEL GORIVO", "DIESEL FUEL"), HazardClass = "3", PackingGroup = "III", TunnelCode = "D/E", HazardNumber = "30" } });
        DeliveryNote Note(string number, TransactionDirection way, DeliveryNoteStatus status, double days, decimal litres, params (double Days, DeliveryNoteStatus Status, string Text)[] steps)
        {
            var at = now.AddDays(-days); var incoming = way == TransactionDirection.Receipt; var n = new DeliveryNote
            {
                Number = number, Direction = way, Mode = TransportMode.Truck, PartnerId = incoming ? supplier.Id : buyer.Id, CarrierId = carrier.Id, Status = status, CreatedUtc = at, IssuedOn = DateOnly.FromDateTime(at), Sender = incoming ? Data(supplier.Name, 4, X("Rafinerijska 2", "Refinery Way 2"), X("Stari Primer", "Old Sample")) : our.Copy(), Receiver = incoming ? our.Copy() : to.Copy(), Carrier = haul.Copy(),
                Vehicle = "PR 001-AA", DriverFirstName = X("Petar", "Peter"), DriverLastName = X("Primerović", "Sample"), PlannedStartUtc = at.AddMinutes(15), PlannedEndUtc = at.AddHours(4), Simulated = status != DeliveryNoteStatus.Draft, OfficialId = status is DeliveryNoteStatus.Draft or DeliveryNoteStatus.Error ? null : $"PROBA-{number}",
                Lines = new() { new() { Number = 1, ProductId = product.Id, Name = product.Name, Code = product.Code ?? "1", Quantity = litres, MassKg = Math.Round(litres * product.Density15 / 1000, 0), Density15 = product.Density15, Hazard = hazard?.Data.Copy() } }
            };
            n.From = new() { Street = n.Sender.Street, City = n.Sender.City, PostalCode = n.Sender.PostalCode }; n.To = new() { Street = n.Receiver.Street, City = n.Receiver.City, PostalCode = n.Receiver.PostalCode };
            foreach (var (d, st, text) in steps) n.History.Add(new() { AtUtc = now.AddDays(-d), Status = st, Text = text }); return store.Add(n);
        }
        const string made = "Nacrt je nastao iz utovara.";
        var draft = Note("EO-DEMO-1", TransactionDirection.Dispatch, DeliveryNoteStatus.Draft, 0.05, 18_000, (0.05, DeliveryNoteStatus.Draft, made)); draft.Vehicle = null; draft.To.Street = null;
        var partial = Note("EO-DEMO-2", TransactionDirection.Dispatch, DeliveryNoteStatus.Partial, 3, 24_000, (3, DeliveryNoteStatus.Draft, made), (2.9, DeliveryNoteStatus.Sent, "Otpremnica je na portalu. Simulacija, ništa nije poslato."), (1, DeliveryNoteStatus.Partial, "Prijemnica: prihvaćeno je delimično. Simulacija, ništa nije poslato."));
        partial.SentUtc = now.AddDays(-2.9); partial.ConfirmedUtc = now.AddDays(-2); partial.ReceiptUtc = now.AddDays(-1); partial.ReceiptNumber = "PR-DEMO-2"; partial.ReceiptIssuedOn = DateOnly.FromDateTime(now.AddDays(-1)); partial.Lines[0].Received = 24_000; partial.Lines[0].Rejected = 2_000; partial.Lines[0].Remark = X("voda u komori 3", "water in compartment 3");
        var error = Note("EO-DEMO-3", TransactionDirection.Dispatch, DeliveryNoteStatus.Error, 0.1, 30_000, (0.1, DeliveryNoteStatus.Draft, made), (0.09, DeliveryNoteStatus.Error, "Portal nije prihvatio poruku (ReceiverCompanyStatusNotActive)."));
        error.ErrorIn = DeliveryMessageKind.Note; error.ErrorCode = "ReceiverCompanyStatusNotActive"; error.ErrorText = X("Primer odgovora portala.", "Example of a portal answer.");
        var incoming = Note("DOB-2201", TransactionDirection.Receipt, DeliveryNoteStatus.Received, 8, 28_000, (8, DeliveryNoteStatus.Sent, "Otpremnica je stigla sa portala."), (7, DeliveryNoteStatus.Received, "Fizički prijem je potvrđen. Simulacija, ništa nije poslato.")); incoming.ReceiptStartedUtc = now.AddDays(-7.1); incoming.ConfirmedUtc = now.AddDays(-7);
    }
}
