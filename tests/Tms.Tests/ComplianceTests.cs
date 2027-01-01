using Tms.Application;
using Tms.Domain;
using Tms.Domain.Rules;
using Xunit;
using static Xunit.Assert;

namespace Tms.Tests;

/// <summary>Propisi: dozvole i obuke, pregled cisterne, akciza i poreklo biogoriva (docs/plan-proizvoda.md, šesti krug).</summary>
public class ComplianceTests
{
    private static readonly DateOnly Day = new(2026, 3, 10);
    private static Shipment Truck(TestWorld w) => w.Store.Set<Shipment>().OrderBy(s => s.Id).First(s => s.Type == ShipmentType.TruckLoading && s.Status == ShipmentStatus.Created && s.DriverId != null);
    private static async Task Load(TestWorld w, Shipment s)
    {
        foreach (var x in s.Loadable().ToList())
        {
            var arm = w.Store.Set<Arm>().First(a => a.ProductId == x.ProductId);
            await w.Get<LoadingService>().ManualAsync(s.Id, x.Number, arm.Id, new ManualQuantity(x.OrderedQuantity, x.OrderedQuantity, x.OrderedQuantity * 0.835m, 835, 15, true));
        }
        Equal(ShipmentStatus.Loaded, s.Status);
    }

    [Fact(DisplayName = "dozvole: bez obavezne nema ulaska, upozorenje ne sprečava, a traži se samo za robu i vozilo na koje se odnosi")]
    public async Task Dozvole()
    {
        using var w = new TestWorld(); var c = w.Get<CredentialService>(); var s = Truck(w); Empty(c.Problems(s)); var driver = w.Store.Get<Person>(s.DriverId!.Value);
        var induction = c.Save(new CredentialType { Name = "Obuka", Subject = CredentialSubject.Driver, ValidMonths = 12 }); c.Save(new CredentialType { Name = "Osiguranje", Subject = CredentialSubject.Carrier, Blocking = false });
        c.Save(new CredentialType { Name = "Za mlazno", Subject = CredentialSubject.Driver, Groups = new() { MaterialGroup.JetFuel } }); c.Save(new CredentialType { Name = "Za vagone", Subject = CredentialSubject.TransportUnit, UnitKinds = new() { TransportUnitKind.Wagon } });
        Equal(new[] { $"{driver.FullName}: nedostaje 'Obuka'." }, c.Problems(s)); Equal(2, c.For(s).Count); Contains("nedostaje", (await ThrowsAsync<TmsException>(() => w.Get<QueueService>().EnqueueAsync(s.Id, false))).Details!.Single());
        Throws<TmsException>(() => c.Save(new Credential { TypeId = induction.Id, SubjectId = driver.Id })); var x = c.Save(new Credential { TypeId = induction.Id, SubjectId = driver.Id, IssuedOn = Day.AddMonths(-12).AddDays(10) }); Equal(Day.AddDays(10), x.ValidUntil); Equal(CredentialState.DueSoon, c.For(s)[0].State); Empty(c.Problems(s));
        // Opozvan i istekao zapis ne važe; duže važeći je merodavan.
        x.Revoked = true; Single(c.Problems(s)); c.Save(new Credential { TypeId = induction.Id, SubjectId = driver.Id, ValidUntil = Day.AddDays(-1) }); Contains("isteklo", c.Problems(s).Single()); c.Save(new Credential { TypeId = induction.Id, SubjectId = driver.Id, ValidUntil = Day }); Empty(c.Problems(s));
        NotNull(await w.Get<QueueService>().EnqueueAsync(s.Id, false)); Throws<TmsException>(() => c.DeleteType(induction.Id));
        // Prevoznik dobija obaveštenje o svom vozaču, drugi prevoznik ne.
        var o = w.Get<OutboundService>(); foreach (var (name, company) in new[] { ("A", driver.CarrierId), ("B", w.Company("2002").Id) }) o.Save(new NotificationRule { Name = name, Channel = OutboundChannel.Email, Target = $"{name}@b.example", CompanyId = company, Kinds = new() { NotificationKind.DeadlineDue } }, null);
        w.Get<NoticeService>().Tick(); w.Clock.Now = w.Clock.Now.AddHours(2); w.Get<NoticeService>().Tick(); Equal("A@b.example", w.Store.Set<OutboundMessage>().Single(m => m.Kind == NotificationKind.DeadlineDue).Target);
    }

    [Fact(DisplayName = "pregled cisterne: kada ga terminal traži, pretakanje ne počinje bez svih potvrda")]
    public void Pregled()
    {
        using var w = new TestWorld(); var c = w.Get<CredentialService>(); var s = Truck(w); var terminal = w.Get<TerminalService>(); c.EnsureChecked(s);
        TerminalSettings Required() => new() { Name = "T", Currency = "EUR", DocumentLanguage = "sr", TruckCheckRequired = true, Version = terminal.Current().Version };
        Throws<TmsException>(() => terminal.Save(Required())); w.Get<MarineService>().Save(new ChecklistTemplate { Name = "L", Purpose = ChecklistPurpose.Truck, Questions = new() { new() { Text = "Kočnica" }, new() { Text = "Aparat" } } }); terminal.Save(Required());
        Throws<TmsException>(() => c.EnsureChecked(s)); c.StartCheck(s.Id, null); c.Answer(s.Id, 1, new(CheckAnswer.Yes, null)); Throws<TmsException>(() => c.Answer(s.Id, 2, new(CheckAnswer.No, null))); c.Answer(s.Id, 2, new(CheckAnswer.No, "istekao")); Contains("1", Throws<TmsException>(() => c.EnsureChecked(s)).Message); c.Answer(s.Id, 2, new(CheckAnswer.NotApplicable, null)); c.EnsureChecked(s);
    }

    [Fact(DisplayName = "paketi zemalja: oblik oznake, radni dani i preračunavanje u galone")]
    public void Paketi()
    {
        var eu = CountryPacks.Get("EU"); True(CountryPacks.Valid(eu.NumberPattern, "26DE1234567890ABCDEF7") && !CountryPacks.Valid(eu.NumberPattern, "26DE123") && CountryPacks.Valid(eu.OperatorPattern, "DE00000000123") && !CountryPacks.Valid(eu.OperatorPattern, "D100000000123")); Equal("GEN", CountryPacks.Get("?").Code);
        Equal(new DateOnly(2026, 3, 13), CountryPacks.AddWorkingDays(new(2026, 3, 6), 5)); Equal(new DateOnly(2026, 3, 9), CountryPacks.AddWorkingDays(new(2026, 3, 7), 1));
        // 1000 L dizela na 15 °C je nešto više od 264,17 galona kada se zagreje na 60 °F, a oko 1004 L na 20 °C.
        InRange(CountryPacks.Convert(1000, FiscalUnit.Gal60, MaterialGroup.Diesel, 835), 264.2m, 264.5m); InRange(CountryPacks.Convert(1000, FiscalUnit.L20, MaterialGroup.Diesel, 835), 1003.5m, 1005m); Equal(1000m, CountryPacks.Convert(1000, FiscalUnit.L15, MaterialGroup.Diesel, 835));
    }

    [Fact(DisplayName = "akciza: za robu u odloženom plaćanju nastaje dokument, a obračun razdvaja izdato u promet")]
    public async Task Akciza()
    {
        using var w = new TestWorld(); var x = w.Get<ExciseService>(); var terminal = w.Get<TerminalService>(); terminal.Save(new TerminalSettings { Name = "T", Currency = "EUR", TimeZone = "Etc/UTC", DocumentLanguage = "sr", CountryPack = "EU", ExciseNumber = "DE00000000123", Version = terminal.Current().Version });
        Throws<TmsException>(() => terminal.Save(new TerminalSettings { Name = "T", CountryPack = "EU", ExciseNumber = "123", Version = terminal.Current().Version }));
        var s = Truck(w); var orders = s.Originals().Select(o => w.Store.Get<Order>(o.OrderId!.Value)).Distinct().ToList(); orders[0].DutySuspended = true; var suspended = s.Originals().Where(o => o.OrderId == orders[0].Id).Sum(o => o.OrderedQuantity); var total = s.Originals().Sum(o => o.OrderedQuantity);
        foreach (var p in s.Originals().Select(o => o.ProductId!.Value).Distinct()) { x.Save(new ExciseRate { ProductId = p, FiscalCode = "T1", RatePer1000 = 100, ValidFrom = new(2026, 1, 1) }); x.Save(new ExciseRate { ProductId = p, FiscalCode = "T2", RatePer1000 = 500, ValidFrom = new(2026, 4, 1) }); }
        await Load(w, s); var d = w.Store.Set<ExciseDocument>().Single(); Equal((suspended, "T1", "DE00000000123", ExciseStatus.Draft), (d.QuantityL15, d.FiscalCode, d.ConsignorNumber, d.Status)); x.OnCompleted(s); Single(w.Store.Set<ExciseDocument>());
        var r = x.Return(Day, Day); Equal(total - suspended, r.Lines.Sum(l => l.Released)); Equal(suspended, r.Lines.Sum(l => l.Suspended)); Equal((total - suspended) / 10m, r.Duty); Contains(r.Warnings, m => m.Contains("Bez oznake"));
        ReportFilter today = new(Day, Day, null, null); var reports = w.Get<ReportService>(); Equal(r.Duty, reports.Run("excise", today).Totals![6]); Single(reports.Run("excise-documents", today).Rows);
        await ThrowsAsync<TmsException>(() => x.SubmitAsync(d.Id)); Throws<TmsException>(() => x.Update(d.Id, new("ABC", null, null, null))); x.Update(d.Id, new(null, "DE00000000123", "at00000000456", null)); Throws<TmsException>(() => x.Receive(d.Id, new(null, null)));
        await x.SubmitAsync(d.Id); True(CountryPacks.Valid(CountryPacks.Get("EU").NumberPattern, d.OfficialNumber!)); x.Receive(d.Id, new(suspended - 5, null)); Equal(ExciseStatus.Received, d.Status); Throws<TmsException>(() => x.Cancel(d.Id, "x")); Contains(d.OfficialNumber!, x.Print(d.Id).Html);
        // Prijem: dokument je otvorio pošiljalac, a mi dugujemo izveštaj u roku od pet radnih dana.
        var receipt = w.Store.Set<Shipment>().First(y => y.Type == ShipmentType.TruckReceipt); w.Store.Get<Order>(receipt.Originals().First().OrderId!.Value).DutySuspended = true; x.OnCompleted(receipt); var e = w.Store.Set<ExciseDocument>().Single(y => y.Direction == TransactionDirection.Receipt);
        Equal(new DateOnly(2026, 3, 17), e.ReportDue); Single(x.Overdue(new(2026, 3, 17))); await ThrowsAsync<TmsException>(() => x.SubmitAsync(e.Id)); x.Update(e.Id, new("26DE1234567890ABCDEF7", null, null, null)); x.Receive(e.Id, new(null, null)); Empty(x.Overdue(new(2026, 3, 20)));
    }

    [Fact(DisplayName = "biogorivo: kupcu se potvrđuje najviše isporučeno, iz najstarijih potvrda, a višak bez robe se ne prenosi")]
    public async Task Biogorivo()
    {
        using var w = new TestWorld(); var b = w.Get<BioService>(); var s = Truck(w); await Load(w, s); var draws = w.Store.Set<Transaction>().Where(t => t.ShipmentId == s.Id).ToList().SelectMany(t => t.Draws).ToList(); var segment = s.Originals().First();
        var material = w.Store.Get<Material>(w.Store.Get<Product>(segment.ProductId!.Value).Components.First(c => !c.IsAdditive).MaterialId); material.BioKind = BioKind.Fame; material.BioPercent = 10; var draw = draws.First(d => d.MaterialId == material.Id); var owner = draw.ForOwnerId ?? w.Store.Get<Sublot>(draw.SublotId).OwnerId; var partner = segment.PartnerId;
        var delivered = s.Originals().Where(x => x.PartnerId == partner && w.Store.Get<Product>(x.ProductId!.Value).Components.Any(c => c.MaterialId == material.Id)).Sum(x => x.OrderedQuantity) / 10m;
        BioLot Lot(string n, decimal q, decimal ghg, int day) => b.Save(new BioLot { Number = n, Kind = BioKind.Fame, OwnerId = owner, Feedstock = "ulje", QuantityL15 = q, MjPerL = 33, GhgGPerMj = ghg, ReceivedOn = new(2026, 3, day) });
        var second = Lot("B", 1_000_000, 40, 5); var first = Lot("A", 100, 10, 1); Throws<TmsException>(() => Lot("A", 5, 5, 1)); BioClaimInput Ask(decimal q) => new(Day, BioKind.Fame, owner, partner, q, null, null);
        Contains("isporučeno", Throws<TmsException>(() => b.Claim(Ask(delivered + 1))).Message); var c = b.Claim(Ask(200)); Equal(new[] { (first.Id, 100m), (second.Id, 100m) }, c.Parts.Select(p => (p.LotId, p.QuantityL15))); Equal(25m, c.GhgGPerMj); Equal(6_600m, c.EnergyMj); Equal(73.4m, BioService.Saving(c.GhgGPerMj)); NotNull(w.Store.Find<Document>(c.DocumentId));
        Equal(0m, b.Lots().Single(l => l.Lot.Id == first.Id).RemainingL15); Throws<TmsException>(() => b.Delete(first.Id)); Throws<TmsException>(() => b.Claim(Ask(delivered - 199)));
        var balance = b.Balance(new(2026, 3, 1), new(2026, 3, 31)).Single(x => x.OwnerId == owner); Equal((0m, 1_000_100m, 200m, 999_900m), (balance.Opening, balance.Received, balance.Claimed, balance.Closing)); var stock = w.Store.Set<Sublot>().Where(l => l.OwnerId == owner && l.MaterialId == material.Id).Sum(l => l.RemainingQuantity) / 10m; Equal(Math.Round(stock, 1), balance.Physical); Equal(999_900m - balance.Physical, balance.Excess);
        Equal(200m, w.Get<ReportService>().Run("bio", new(Day, Day, null, null)).Rows.Single(x => (decimal)x[4]! > 0)[4]); b.Cancel(c.Id, "greška"); Equal(100m, b.Lots().Single(l => l.Lot.Id == first.Id).RemainingL15); b.Delete(first.Id);
    }
}
