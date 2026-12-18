using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Domain;
using Tms.Domain.Rules;
using Tms.Infrastructure;
using Tms.Infrastructure.Simulation;
using Xunit;
using static Tms.Tests.Check;

namespace Tms.Tests;

/// <summary>Čista pravila domena: bez skladišta i bez opreme.</summary>
public class DomainRuleTests
{
    static readonly Dictionary<int, Material> mats = new Dictionary<int, Material> { [1] = new() { Id = 1, Name = "ED", OwnerId = 1 }, [2] = new() { Id = 2, Name = "Aditiv", OwnerId = 1 }, [3] = new() { Id = 3, Name = "Tuđi", OwnerId = 2 } };
    static Product Prod(params ProductComponent[] c) => new() { Name = "P", OwnerId = 1, Density15 = 835, Components = c.ToList() };
    [Fact(DisplayName = "proizvod: zbir udela mora biti 100 %, aditivi se ne računaju")]
    public void Pravilo01()
    {
        ProductRules.Validate(Prod(new ProductComponent { MaterialId = 1, Percent = 100 }, new ProductComponent { MaterialId = 2, IsAdditive = true, DosageMlPerM3 = 300 }), mats);
        Throws<DomainException>(() => ProductRules.Validate(Prod(new ProductComponent { MaterialId = 1, Percent = 93 }), mats), "100 %");
    }
    [Fact(DisplayName = "proizvod: svi materijali moraju imati istog vlasnika")]
    public void Pravilo02() =>
        Throws<DomainException>(() => ProductRules.Validate(Prod(new ProductComponent { MaterialId = 3, Percent = 100 }), mats), "vlasniku");

    [Fact(DisplayName = "status: Delimično -> Kreirano samo bez transakcija")]
    public void Pravilo03()
    {
        var s = new Shipment { Status = ShipmentStatus.PartiallyLoaded };
        ShipmentStateMachine.EnsureManualTransition(s, ShipmentStatus.Created, 0);
        Throws<DomainException>(() => ShipmentStateMachine.EnsureManualTransition(s, ShipmentStatus.Created, 1), "obrisati");
    }
    [Fact(DisplayName = "status: Delimično -> Utovareno traži bar jednu transakciju; Obrađeno <-> Utovareno")]
    public void Pravilo04()
    {
        var s = new Shipment { Status = ShipmentStatus.PartiallyLoaded };
        Throws<DomainException>(() => ShipmentStateMachine.EnsureManualTransition(s, ShipmentStatus.Loaded, 0));
        ShipmentStateMachine.EnsureManualTransition(s, ShipmentStatus.Loaded, 2);
        ShipmentStateMachine.EnsureManualTransition(new Shipment { Status = ShipmentStatus.Processed }, ShipmentStatus.Loaded, 1);
        Throws<DomainException>(() => ShipmentStateMachine.EnsureManualTransition(new Shipment { Status = ShipmentStatus.Created }, ShipmentStatus.Processed, 0));
    }

    static Segment Seg(int n, int comp, decimal qty, bool exact = false, int product = 1) => new() { Number = n, CompartmentNo = comp, OrderedQuantity = qty, ExactQuantity = exact, ProductId = product };
    [Fact(DisplayName = "kontrolni segment: nalozi za istu komoru se spajaju")]
    public void Pravilo05()
    {
        var s = new Shipment { Segments = { Seg(1, 1, 8000), Seg(2, 2, 5000), Seg(3, 2, 3000, true) } };
        ControlSegments.Build(s);
        var control = s.Segments.Single(x => x.IsControl);
        Eq(8000m, control.OrderedQuantity); Eq(2, control.CompartmentNo);
        Eq(2, s.Loadable().Count()); Eq(3, s.Originals().Count());
        True(s.Segments.Where(x => x.CompartmentNo == 2 && !x.IsControl).All(x => x.ControlNumber == control.Number), "originali nisu vezani za kontrolni");
    }
    [Fact(DisplayName = "kontrolni segment: različiti proizvodi u istoj komori nisu dozvoljeni")]
    public void Pravilo06() =>
        Throws<DomainException>(() => ControlSegments.Build(new Shipment { Segments = { Seg(1, 1, 5000), Seg(2, 1, 3000, false, 2) } }), "isti proizvod");
    [Fact(DisplayName = "raspodela: VIP dobija tačnu količinu, poslednji standardni ostatak")]
    public void Pravilo07()
    {
        var shares = ControlSegments.Distribute(new[] { Seg(1, 2, 5000), Seg(2, 2, 3000, true), Seg(3, 2, 4000) }, 12030, 12060, 10045);
        Eq(5000m, shares[0].NetL15); Eq(3000m, shares[1].NetL15); Eq(4030m, shares[2].NetL15);
        True(shares[2].Corrective && !shares[0].Corrective, "korigujući je poslednji standardni");
        Eq(12030m, shares.Sum(x => x.NetL15));
    }
    [Fact(DisplayName = "raspodela: korigujući je poslednji koji nije VIP, i kada je VIP na kraju")]
    public void Pravilo08()
    {
        var shares = ControlSegments.Distribute(new[] { Seg(1, 2, 5000), Seg(2, 2, 3000, true) }, 7990, 8000, 6670);
        Eq(4990m, shares[0].NetL15); Eq(3000m, shares[1].NetL15);
    }
    [Fact(DisplayName = "raspodela: prekinut utovar puni naloge redom")]
    public void Pravilo09()
    {
        var shares = ControlSegments.Distribute(new[] { Seg(1, 2, 5000), Seg(2, 2, 3000, true), Seg(3, 2, 4000) }, 6000, 6010, 5010);
        Eq(5000m, shares[0].NetL15); Eq(1000m, shares[1].NetL15); Eq(0m, shares[2].NetL15);
    }

    static readonly DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    static Sublot Sub(int id, int day, decimal remaining, bool active = true) => new() { Id = id, Number = $"S{id}", TankId = 1, MaterialId = 1, CreatedUtc = t0.AddDays(day), ReceivedQuantity = 10000, RemainingQuantity = remaining, Active = active };
    [Fact(DisplayName = "sublot: bira se najstariji aktivan sa dovoljno količine")]
    public void Pravilo10()
    {
        var list = new[] { Sub(1, 1, 2000), Sub(2, 2, 9000, false), Sub(3, 3, 9000), Sub(4, 4, 9000) };
        Eq(3, SublotAllocator.Pick(list, 1, 1, 5000)!.Id);
        Eq(1, SublotAllocator.Pick(list, 1, 1, 1500)!.Id);
        True(SublotAllocator.Pick(list, 1, 1, 9500) is null, "nema sublot-a sa dovoljno količine");
    }
    [Fact(DisplayName = "sublot: preostala količina ne može ispod nule")]
    public void Pravilo11() => Throws<DomainException>(() => SublotAllocator.Draw(Sub(1, 1, 100), 101));

    static Arm A(int id, int bay, int product, FillType fill = FillType.Bottom) => new() { Id = id, BayId = bay, ProductId = product, Fill = fill, Tanks = { new TankAssignment { MaterialId = 1, TankId = 1 } } };
    static BayLoad Load(int id, int occupied, int utilization, params Arm[] arms) => new(new Bay { Id = id, Name = $"B{id}", MaxVehicles = 1 }, arms, occupied, utilization);
    [Fact(DisplayName = "red: ostrvo mora imati ruke za sve proizvode sa naloga")]
    public void Pravilo12()
    {
        var s = new Shipment { Segments = { Seg(1, 1, 5000, false, 1), Seg(2, 2, 5000, false, 2) } };
        var a = QueueAllocator.Choose(s, new[] { Load(1, 0, 0, A(1, 1, 1)), Load(2, 0, 5, A(2, 2, 1), A(3, 2, 2)) }, false, true, out _);
        Eq(2, a!.BayId);
    }
    [Fact(DisplayName = "red: zauzeto ostrvo se preskače; bira se manje iskorišćeno")]
    public void Pravilo13()
    {
        var s = new Shipment { Segments = { Seg(1, 1, 5000) } };
        Eq(3, QueueAllocator.Choose(s, new[] { Load(1, 1, 0, A(1, 1, 1)), Load(2, 0, 7, A(2, 2, 1)), Load(3, 0, 2, A(3, 3, 1)) }, false, true, out _)!.BayId);
        True(QueueAllocator.Choose(s, new[] { Load(1, 1, 0, A(1, 1, 1)) }, false, true, out var reason) is null && reason!.Contains("slobodno"), "očekivano čekanje na slobodno ostrvo");
    }
    [Fact(DisplayName = "red: vozilo sa donjim punjenjem ne ide na gornje ruke")]
    public void Pravilo14()
    {
        var s = new Shipment { Segments = { Seg(1, 1, 5000) } };
        True(QueueAllocator.Choose(s, new[] { Load(1, 0, 0, A(1, 1, 1, FillType.Top)) }, false, true, out _) is null, "gornja ruka nije za donje punjenje");
    }
    [Fact(DisplayName = "red: segmenti se raspoređuju na više ruku istog proizvoda")]
    public void Pravilo15()
    {
        var s = new Shipment { Segments = { Seg(1, 1, 5000), Seg(2, 2, 5000), Seg(3, 3, 5000) } };
        var plan = QueueAllocator.Choose(s, new[] { Load(1, 0, 0, A(1, 1, 1), A(2, 1, 1)) }, false, true, out _)!.Plan;
        Eq("1,2,1", string.Join(",", plan.Select(p => p.ArmId))); Eq("1,1,2", string.Join(",", plan.Select(p => p.Sequence)));
    }
    [Fact(DisplayName = "red: prioritet 1 ide ispred vozila bez prioriteta, isti prioritet po dolasku")]
    public void Pravilo16()
    {
        var waiting = new List<QueueEntry> { new() { Priority = 1, Rank = 1000 }, new() { Priority = 9, Rank = 2000 }, new() { Priority = 9, Rank = 3000 } };
        Eq(1500d, QueueAllocator.RankFor(waiting, 1)); Eq(4000d, QueueAllocator.RankFor(waiting, 9)); Eq(0d, QueueAllocator.RankFor(waiting, 0));
    }
    [Fact(DisplayName = "prijava: istekao ADR, blokirano vozilo i prepunjena komora se odbijaju")]
    public void Pravilo17()
    {
        var s = new Shipment { Segments = { Seg(1, 1, 9000) } };
        var unit = new TransportUnit { RegistrationNumber = "X", Blocked = true, AdrValidUntil = t0.AddDays(-1), Compartments = { new Compartment { Number = 1, CapacityL = 8000 } } };
        var errors = AdmissionRules.Check(s, new Person { FirstName = "A", LastName = "B", AdrValidUntil = t0.AddDays(-1) }, new[] { unit }, t0);
        Eq(4, errors.Count);
    }

    [Fact(DisplayName = "odstupanje: razlika = deklarisano - izmereno; prekoračenje dozvoljenog se označava")]
    public void Pravilo18()
    {
        // Primer iz procedure istovara VC: deklarisano 17.000 L15 / 14.150 kg, dozvoljeno odstupanje 0,15 %.
        Eq(25.5m, DeviationCheck.Allowed(17_000, 0.15m)); Eq(21.225m, DeviationCheck.Allowed(14_150, 0.15m));
        var meter = DeviationCheck.Compare(17_000, 14_150, 16_999, 14_280, 0.15m);
        Eq(1m, meter.DiffL15); Eq(-130m, meter.DiffKg); Eq(0.01m, meter.Percent); Eq(false, meter.ExceedsAllowed);
        var scale = DeviationCheck.Compare(17_000, 14_150, 18_976, 15_750, 0.15m);
        Eq(-1_976m, scale.DiffL15); Eq(-1_600m, scale.DiffKg); Eq(11.62m, scale.Percent); Eq(true, scale.ExceedsAllowed);
    }


    [Fact(DisplayName = "lozinka: heš se proverava, pogrešna lozinka i oštećen heš se odbijaju")]
    public void Lozinka01()
    {
        var hash = PasswordHasher.Hash("TajnaLozinka-1");
        True(hash != PasswordHasher.Hash("TajnaLozinka-1"), "dva heša iste lozinke moraju se razlikovati (so)");
        True(PasswordHasher.Verify("TajnaLozinka-1", hash), "ispravna lozinka nije prošla");
        True(!PasswordHasher.Verify("tajnalozinka-1", hash) && !PasswordHasher.Verify("x", "nije-heš") && !PasswordHasher.Verify("x", ""), "pogrešna lozinka je prošla");
    }
}
