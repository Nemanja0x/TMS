using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Domain;
using Tms.Domain.Rules;
using Tms.Infrastructure;
using Tms.Infrastructure.Devices;
using Tms.Infrastructure.OpcUa;
using Tms.PlantEmulator;
using Xunit;
using static Xunit.Assert;

namespace Tms.Tests;

/// <summary>Uređaji povezani neposredno, svaki nad simulatorom koji govori pravi protokol preko mreže (docs/oprema.md).</summary>
public class DeviceTests
{
    private static Equipment Device(EmulatedDevice d, DeviceProtocol protocol, EquipmentTarget target, int? id, params EquipmentPoint[] points) => new() { Name = $"{protocol}", Protocol = protocol, Target = target, TargetId = id, Host = "127.0.0.1", Port = d.Port, TimeoutMs = 1000, PollMs = 250, Points = points.ToList() };
    private static EquipmentPoint P(string signal, int address, PointType type = PointType.Float32, RegisterArea area = RegisterArea.Holding, WordOrder order = WordOrder.ABCD, decimal scale = 1, int? match = null, int? bit = null) => new() { Signal = signal, Address = address, Type = type, Area = area, Order = order, Scale = scale, Match = match, Bit = bit };
    private static T Start<T>(T device) where T : EmulatedDevice { device.Start(); return device; }
    private static EmulatedModbus Gauge(bool swapped = false) { var m = new EmulatedModbus(); m.Float(m.Holding, 100, 8450.5f, swapped); m.Float(m.Holding, 102, 17.25f, swapped); m.Float(m.Holding, 110, 2_345_678f, swapped); return Start(m); }
    private static async Task Until(Func<bool> condition, string what, int seconds = 15) { var end = DateTime.UtcNow.AddSeconds(seconds); while (!condition()) { True(DateTime.UtcNow < end, what); await Task.Delay(40); } }

    // ---------- Pravila ----------
    [Fact(DisplayName = "registri: svaki redosled bajtova se čita i upisuje isto")]
    public void Registri()
    {
        foreach (var type in new[] { PointType.Int32, PointType.UInt32, PointType.Float32, PointType.Float64, PointType.Int16 }) foreach (var order in Enum.GetValues<WordOrder>()) { var p = P("Level", 0, type, order: order, scale: 0.5m); Equal(1234m, RegisterCodec.Number(p, RegisterCodec.Decode(p, RegisterCodec.Encode(p, 1234m)))); }
        Equal(3.1415927m, RegisterCodec.Number(P("Level", 0), RegisterCodec.Decode(P("Level", 0), new ushort[] { 0x4049, 0x0FDB }))); Equal(3.1415927m, RegisterCodec.Number(P("Level", 0, order: WordOrder.CDAB), RegisterCodec.Decode(P("Level", 0, order: WordOrder.CDAB), new ushort[] { 0x0FDB, 0x4049 })));
        Null(RegisterCodec.Number(P("Level", 0), RegisterCodec.Decode(P("Level", 0), new ushort[] { 0x7FC0, 0 }))); Throws<DomainException>(() => RegisterCodec.Encode(P("CmdRecipe", 0, PointType.UInt16), 70_000));
        Equal(true, RegisterCodec.Decode(P("Stable", 0, PointType.Bool, bit: 3), new ushort[] { 8 }));
    }
    [Fact(DisplayName = "tabela iz uputstva: 40001 je prvi registar, jedinice se svode, nepoznat red se preskače")]
    public void Tabela()
    {
        Equal((RegisterArea.Holding, 0), RegisterTable.Resolve(40001, RegisterArea.Input, false)); Equal((RegisterArea.Input, 99), RegisterTable.Resolve(30100, RegisterArea.Holding, false)); Equal((RegisterArea.Holding, 99), RegisterTable.Resolve(100, RegisterArea.Holding, true));
        var rows = RegisterTable.Read("Register  Name  Type  Unit\n40101 Product level Float32 CDAB mm\n40103 Temperature INT16 x0.1 °C\n40111 Gross volume float32 m3\n40120 Serial number UINT16", new[] { "Level", "Temperature", "Volume" });
        Equal(new[] { "Level", "Temperature", "Volume" }, rows.Select(r => r.Signal)); Equal(40101, rows[0].Address); Equal("CDAB", rows[0].WordOrder); Equal(0.1m, rows[1].Scale); Equal("int16", rows[1].Type); Equal("m3", rows[2].Unit);
        Equal((1000m, 0m), RegisterTable.Unit("Volume", "m³")); Null(RegisterTable.Unit("Volume", "kom"));
    }

    // ---------- Protokoli ----------
    [Fact(DisplayName = "MT-SICS: masa, jedinica, kretanje i preopterećenje")]
    public void Sics()
    {
        object? Kg(string line) => SicsScaleDriver.Parse(line)["Weight"].Value; Equal(40120.5m, Kg("S S    40120.5 kg")); Equal(40120m, Kg("S S     40.120 t")); Equal(false, SicsScaleDriver.Parse("S D    40120.5 kg")["Stable"].Value);
        foreach (var bad in new[] { "S +", "S I", "ES", "", "S S 12 oz", "S S abc kg" }) { var r = SicsScaleDriver.Parse(bad); Null(r["Weight"].Value); NotNull(r["Weight"].Problem); Equal(false, r["Stable"].Value); }
    }
    [Fact(DisplayName = "Toledo: neto, prošireni prikaz i nepoznata jedinica nisu masa; minus i deseti deo jesu")]
    public void Toledo()
    {
        byte[] F(byte a, byte b, byte c, string digits = " 40120") => new byte[] { 2, a, b, c }.Concat(System.Text.Encoding.ASCII.GetBytes(digits + "     0")).Append((byte)13).ToArray();
        Equal(40120m, ToledoScaleDriver.Parse(F(0x2A, 0x30, 0x20))["Weight"].Value); Equal(4012.0m, ToledoScaleDriver.Parse(F(0x2B, 0x30, 0x20))["Weight"].Value); Equal(-40120m, ToledoScaleDriver.Parse(F(0x2A, 0x32, 0x20))["Weight"].Value); Equal(false, ToledoScaleDriver.Parse(F(0x2A, 0x38, 0x20))["Stable"].Value);
        foreach (var bad in new[] { F(0x2A, 0x31, 0x20), F(0x2A, 0x34, 0x20), F(0x2A, 0x30, 0x30), F(0x2A, 0x30, 0x23), F(0x2A, 0x30, 0x20, "  --  ") }) NotNull(ToledoScaleDriver.Parse(bad)["Weight"].Problem);
    }
    [Fact(DisplayName = "drajveri: vage, konzola nivoa i Modbus čitaju isto što simulator drži, preko mreže")]
    public async Task Citanje()
    {
        using var w = new TestWorld(); var g = w.Get<IDeviceGateway>(); using var asked = Start(new EmulatedScale(false)); using var sending = Start(new EmulatedScale(true)); using var plain = Start(new EmulatedScale(true, false)); using var console = new EmulatedVeederRoot(); console.Tanks[2] = new(1_000_000, 5000, 20.5f); console.Tanks[3] = new(5, 5, 5, true); Start(console); using var modbus = Gauge();
        decimal? V(DeviceSnapshot s, string signal) => s.Values.Single(v => v.Signal == signal).Number;
        foreach (var (d, protocol) in new (EmulatedScale, DeviceProtocol)[] { (asked, DeviceProtocol.MtSics), (sending, DeviceProtocol.ToledoContinuous), (plain, DeviceProtocol.ToledoContinuous) })
        {
            var s = await g.ReadAsync(Device(d, protocol, EquipmentTarget.Scale, null), null); True(s.Online, s.Error); Equal(40_120m, V(s, "Weight")); d.WeightKg = 15_000; d.Stable = false; await Task.Delay(100); s = await g.ReadAsync(Device(d, protocol, EquipmentTarget.Scale, null), null); Equal(15_000m, V(s, "Weight")); Equal("ne", s.Values.Single(v => v.Signal == "Stable").Value);
        }
        var tls = Device(console, DeviceProtocol.VeederRoot, EquipmentTarget.Tank, 1); tls.UnitId = 2; var t = await g.ReadAsync(tls, 750); True(t.Online, t.Error); Equal((1_000_000m, 5000m, 20.5m, 750m), (V(t, "Volume"), V(t, "Level"), V(t, "Temperature"), V(t, "Density")));
        tls.Units = DeviceUnits.Us; t = await g.ReadAsync(tls, 750); Equal(127_000m, V(t, "Level")); tls.UnitId = 3; t = await g.ReadAsync(tls, 750); NotNull(t.Values.Single(v => v.Signal == "Level").Problem); tls.UnitId = 9; False((await g.ReadAsync(tls, 750)).Online);
        tls.UnitId = 2; console.BadChecksum = true; Contains("zbir", (await g.ReadAsync(tls, 750)).Error);
        var m = await g.ReadAsync(Device(modbus, DeviceProtocol.ModbusTcp, EquipmentTarget.Tank, 1, P("Level", 100), P("Temperature", 102), P("Volume", 110), P("Density", 500)), 835); True(m.Online, m.Error); Equal((8450.5m, 17.25m, 2_345_678m), (V(m, "Level"), V(m, "Temperature"), V(m, "Volume"))); Contains("500", m.Values.Single(v => v.Signal == "Density").Problem);
        modbus.Silent = true; var silent = Device(modbus, DeviceProtocol.ModbusTcp, EquipmentTarget.Tank, 1, P("Level", 100)); silent.TimeoutMs = 200; Contains("ne odgovara", (await g.ReadAsync(silent, null)).Error); modbus.Unplug(); False((await g.ReadAsync(silent, null)).Online);
        var wrong = Device(asked, DeviceProtocol.ModbusTcp, EquipmentTarget.Tank, 1, P("Level", 100)); wrong.TimeoutMs = 300; False((await g.ReadAsync(wrong, null)).Online);
    }
    [Fact(DisplayName = "Modbus: pretvarač sa dva uređaja koristi jednu vezu, a prekinuta veza se obnavlja")]
    public async Task JednaVeza()
    {
        using var m = Gauge(); using var c = new DeviceConnections(); Same(c.Get("127.0.0.1", m.Port), c.Get(" 127.0.0.1", m.Port)); var a = new ModbusClient(c.Get("127.0.0.1", m.Port), 1, 1000);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => a.ReadAsync(RegisterArea.Holding, 100, 4, default))); Equal(1, m.Connections); m.Hang(); await Task.Delay(50); Equal(4, (await a.ReadAsync(RegisterArea.Holding, 100, 4, default)).Length); Equal(2, m.Connections);
        Equal(11, (await ThrowsAsync<ModbusRefusal>(() => new ModbusClient(c.Get("127.0.0.1", m.Port), 7, 1000).ReadAsync(RegisterArea.Holding, 100, 1, default))).Code); Equal(2, m.Connections);
    }

    // ---------- Povezivanje i potvrda ----------
    [Fact(DisplayName = "uređaj: pogrešan opis se ne čuva, a dva uređaja ne mogu biti isti rezervoar")]
    public void Opis()
    {
        using var w = new TestWorld(); var s = w.Get<EquipmentService>(); var tank = w.Tank("T1").Id; using var m = Gauge(); Equipment E(params EquipmentPoint[] p) => Device(m, DeviceProtocol.ModbusTcp, EquipmentTarget.Tank, tank, p);
        void Bad(Equipment e, string text) => Contains(text, Throws<TmsException>(() => s.Save(e)).Message);
        Bad(E(P("Nema", 1)), "ne postoji"); Bad(E(P("Level", 70_000)), "Adresa"); Bad(E(P("Level", 1), P("Level", 3)), "više puta"); Bad(E(P("Level", 1, scale: 0)), "Faktor"); Bad(E(P("Level", 1, PointType.Text)), "Vrsta"); Bad(E(P("Level", 1, area: RegisterArea.Coil)), "izlaz");
        var x = E(); x.Host = "http://10.0.0.1"; Bad(x, "IP"); x = E(); x.Protocol = DeviceProtocol.AccuLoad; Bad(x, "protokol"); x = E(); x.TargetId = 9999; Bad(x, "Izaberite");
        var bay = E(P("LightEntry", 1, PointType.Bool, RegisterArea.Discrete)); bay.Target = EquipmentTarget.Bay; bay.TargetId = w.Store.Set<Bay>().First().Id; Bad(bay, "upisuje"); bay.Points = new() { P("LightEntry", 1, PointType.Bool, RegisterArea.Coil, match: 1), P("LightEntry", 2, PointType.Bool, RegisterArea.Coil, match: 2) }; NotEqual(0, s.Save(bay).Id);
        s.Save(E(P("Level", 100))); Equal(409, Throws<TmsException>(() => s.Save(E())).StatusCode); var off = E(); off.Active = false; s.Save(off); Equal(new[] { "Temperature", "Volume" }, s.Overview().First(v => v.Equipment.Target == EquipmentTarget.Tank).Missing.Order());
    }
    [Fact(DisplayName = "pomoć pri povezivanju: nađe redosled bajtova, pomerenu adresu i faktor, ali ne menja sama ništa")]
    public async Task Dijagnoza()
    {
        using var w = new TestWorld(); var s = w.Get<EquipmentService>(); var tank = w.Tank("T1"); using var m = Gauge(true); lock (m.Gate) m.Holding[120] = 172;
        var e = s.Save(Device(m, DeviceProtocol.ModbusTcp, EquipmentTarget.Tank, tank.Id, P("Level", 100), P("Temperature", 120, PointType.Int16), P("Volume", 111, order: WordOrder.CDAB))); tank.CapacityL = 5_000_000; var r = await s.ReadAsync(e.Id);
        Equal(WordOrder.CDAB, r.Hints.Single(h => h.Signal == "Level").Fix!.Order); Equal(0.1m, r.Hints.Single(h => h.Signal == "Temperature").Fix!.Scale); Equal(110, r.Hints.Single(h => h.Signal == "Volume").Fix!.Address); Equal(WordOrder.ABCD, w.Store.Get<Equipment>(e.Id).Points[0].Order);
        using var near = Gauge(); var two = s.Save(Device(near, DeviceProtocol.ModbusTcp, EquipmentTarget.Tank, w.Tank("T2").Id, P("Level", 101), P("Volume", 110, order: WordOrder.CDAB))); var h2 = (await s.ReadAsync(two.Id)).Hints; Equal(100, h2.First(h => h.Signal == "Level").Fix!.Address); Contains("8450.5", h2[0].Text); Equal(WordOrder.ABCD, h2.Last(h => h.Signal == "Volume").Fix!.Order);
        foreach (var h in r.Hints.Concat(h2)) NotEqual(h.Text, Tms.Application.Localization.MessageCatalog.Translate(h.Text, "en"));
        var fixedPoints = Audit.Copy(w.Store.Get<Equipment>(e.Id)); fixedPoints.Points = r.Hints.Select(h => h.Fix!).ToList(); s.Save(fixedPoints); r = await s.ReadAsync(e.Id); Empty(r.Hints); Equal(new[] { 8450.5m, 17.2m, 2_345_678m }, new[] { "Level", "Temperature", "Volume" }.Select(x => r.Snapshot.Values.Single(v => v.Signal == x).Number!.Value));
    }
    [Fact(DisplayName = "potvrda: vredi samo kada se pokazivač slaže, a izmena veze je poništava")]
    public async Task Potvrda()
    {
        using var w = new TestWorld(); var s = w.Get<EquipmentService>(); using var m = Gauge(); var e = s.Save(Device(m, DeviceProtocol.ModbusTcp, EquipmentTarget.Tank, w.Tank("T1").Id, P("Level", 100), P("Temperature", 102)));
        VerifyInput See(decimal level) => new(new() { new("Level", level), new("Temperature", 17), new("Volume", 2_346_000) }, null); Contains("Volume", (await ThrowsAsync<TmsException>(() => s.VerifyAsync(e.Id, See(8450)))).Message);
        var full = Audit.Copy(w.Store.Get<Equipment>(e.Id)); full.Points.Add(P("Volume", 110)); s.Save(full); Contains("nije potvrđen", (await ThrowsAsync<TmsException>(() => s.VerifyAsync(e.Id, See(8400)))).Message); await ThrowsAsync<TmsException>(() => s.VerifyAsync(e.Id, new(new(), null)));
        NotNull((await s.VerifyAsync(e.Id, See(8450))).VerifiedUtc); var named = Audit.Copy(w.Store.Get<Equipment>(e.Id)); named.Name = "Nivo T1"; NotNull(s.Save(named).VerifiedUtc); var moved = Audit.Copy(w.Store.Get<Equipment>(e.Id)); moved.Points[0].Address = 104; Null(s.Save(moved).VerifiedUtc);
    }

    // ---------- Rad ----------
    private static async Task<(TestWorld World, OpcUaPlant Plant)> Live(Action<TestWorld> setup, params string[] ports)
    {
        var settings = ports.ToDictionary(p => $"Integration:{p}", _ => (string?)"Production"); settings["Integration:OpcUa:CommandTimeoutMs"] = "3000"; var w = new TestWorld(x => x.AddSingleton(TimeProvider.System), settings); setup(w); var plant = w.Get<OpcUaPlant>(); plant.RetryInterval = TimeSpan.FromMilliseconds(300); await plant.StartAsync(default); return (w, plant);
    }
    private static Equipment Verified(Equipment e) { e.VerifiedUtc = DateTime.UtcNow; e.VerifiedBy = "test"; return e; }

    [Fact(DisplayName = "bez sistema automatike: ceo utovar preko AccuLoad računara protoka, od odobrenja do proknjiženih listića")]
    public async Task UtovarAccuLoad()
    {
        var loads = new Dictionary<int, EmulatedAccuLoad>(); var (w, plant) = await Live(w => { foreach (var arm in w.Store.Set<Arm>().ToList()) { var d = Start(new EmulatedAccuLoad(arm.Id % 2 == 0) { FlowLitersPerSecond = 20_000 }); loads[arm.Id] = d; w.Store.Add(Verified(Device(d, DeviceProtocol.AccuLoad, EquipmentTarget.Arm, arm.Id))); } }, "PresetController");
        try
        {
            async Task Do(Func<IServiceProvider, Task> f) => await w.Get<FieldOperations>().RunAsync(f); var q = w.Get<QueueService>(); var field = w.Get<FieldEventService>(); var id = 0; QueueEntry entry = null!;
            await Until(() => w.Get<IDeviceGateway>().States().Count(s => s.Online) == loads.Count, "računari protoka na vezi");
            await Do(async _ => { id = q.CheckIn("TAG-1001").Single().ShipmentId; entry = await q.ConfirmAsync(id, "1234"); await field.OnPlateReadAsync("NI-123 AA"); await field.OnCardReadAsync(CardReader.Island, "TAG-1001", entry.BayId); });
            MeterAuthorization first = null!; await Do(async sp => first = await sp.GetRequiredService<LoadingService>().StartAsync(entry.BayId!.Value, 1, null)); True(loads[first.ArmId].Recipes != 0);
            foreach (var c in new[] { 2, 3 }) await Do(sp => sp.GetRequiredService<LoadingService>().StartAsync(entry.BayId!.Value, c, null));
            await Until(() => w.Store.Get<Shipment>(id).Status == ShipmentStatus.Loaded, "nalog utovaren: " + string.Join(" | ", w.Store.Set<LogEntry>().OrderByDescending(l => l.Id).Take(5).ToList().Select(l => l.Message))); await Do(_ => Task.CompletedTask);
            True(w.Store.Get<Shipment>(id).Originals().All(s => Math.Abs(s.LoadedQuantity - s.OrderedQuantity) < 1)); var t = w.Store.Set<Transaction>().Where(t => t.ShipmentId == id).ToList(); True(t.Count >= 3 && t.All(x => x.MeasurementValid && x.TemperatureC == 18.5m)); False(w.Store.Set<MeterAuthorization>().Any(a => a.Open));
            await Until(() => loads.Values.All(l => !l.Done && !l.Authorized), "ruke slobodne posle knjiženja"); Equal(t.Count, loads.Values.Sum(l => l.Transactions));
        }
        finally { await plant.StopAsync(default); foreach (var l in loads.Values) l.Dispose(); w.Dispose(); }
    }
    [Fact(DisplayName = "AccuLoad: odbijena količina ne ostavlja otvorenu transakciju; prekid vraća delimičnu količinu; istovar se odbija")]
    public async Task AccuLoadGranice()
    {
        using var d = Start(new EmulatedAccuLoad { FlowLitersPerSecond = 100 }); using var c = new DeviceConnections(); var driver = new AccuLoadDriver(Device(d, DeviceProtocol.AccuLoad, EquipmentTarget.Arm, 1), c.Get("127.0.0.1", d.Port)); var ctx = new DeviceContext("A");
        async Task<int> Send(uint seq, int code, decimal preset = 5000, int direction = 0) { await driver.WriteAsync(new Dictionary<string, object> { ["CmdReference"] = "R-" + seq, ["CmdRecipe"] = 3, ["CmdPreset"] = preset, ["CmdDensity"] = 745m, ["CmdDirection"] = direction, ["CmdCode"] = code, ["CmdSeq"] = seq }.ToList(), ctx, default); return (int)(await driver.ReadAsync(new[] { "AckResult" }, ctx, true, default))["AckResult"].Value!; }
        async Task<object?> Get(string s) => (await driver.ReadAsync(null, ctx, true, default))[s].Value;
        Equal(ArmState.Idle, await Get("State")); Equal(ArmCommand.InvalidData, await Send(1, ArmCommand.Authorize, direction: 1)); Equal(ArmCommand.NothingToAbort, await Send(2, ArmCommand.Abort));
        d.RefuseVariation = 3; await ThrowsAsync<DeviceException>(() => Send(3, ArmCommand.Authorize)); False(d.Authorized); d.RefuseVariation = null; Equal(ArmState.Idle, await Get("State"));
        Equal(ArmCommand.Accepted, await Send(4, ArmCommand.Authorize)); Equal(4u, d.Recipes); Equal(ArmCommand.Busy, await Send(5, ArmCommand.Authorize)); await Task.Delay(600); Equal(ArmState.Loading, await Get("State")); Equal("R-4", await Get("Reference"));
        Equal(ArmCommand.Accepted, await Send(6, ArmCommand.Abort)); await Get("State"); var t = await driver.ReadAsync(null, ctx, true, default); Equal(ArmState.TicketReady, t["State"].Value); Equal(("R-4", false, true), ((string)t["TicketReference"].Value!, (bool)t["TicketCompleted"].Value!, (bool)t["TicketValid"].Value!)); InRange((decimal)t["TicketNet"].Value!, 20, 1000);
        await driver.WriteAsync(new Dictionary<string, object> { ["TicketAck"] = t["TicketSeq"].Value! }.ToList(), ctx, default); Equal(ArmState.Idle, await Get("State")); False(d.Done);
        // Servis je ponovo pokrenut usred točenja: drajver nastavlja po odobrenju iz baze.
        d.FlowLitersPerSecond = 20_000; Equal(ArmCommand.Accepted, await Send(7, ArmCommand.Authorize)); await Task.Delay(300); var again = new AccuLoadDriver(Device(d, DeviceProtocol.AccuLoad, EquipmentTarget.Arm, 1), c.Get("127.0.0.1", d.Port)); var known = new DeviceContext("A", null, "R-7", DateTime.UtcNow.AddSeconds(-5)); await again.ReadAsync(null, known, true, default); t = await again.ReadAsync(null, known, true, default); Equal("R-7", t["TicketReference"].Value); Equal(5000m, t["TicketNet"].Value); Equal(true, t["TicketCompleted"].Value);
        // Dok uređaj nije potvrđen, drajver samo čita.
        using var idle = Start(new EmulatedAccuLoad { AutoStart = false }); var reader = new AccuLoadDriver(Device(idle, DeviceProtocol.AccuLoad, EquipmentTarget.Arm, 1), c.Get("127.0.0.1", idle.Port)); await reader.ReadAsync(null, ctx, false, default); lock (idle.Gate) Empty(idle.Writes);
        idle.Alarm = true; Equal(ArmState.Fault, (await reader.ReadAsync(null, ctx, false, default))["State"].Value); using var other = Gauge(); Contains("AccuLoad", (await ThrowsAnyAsync<DeviceException>(() => new AccuLoadDriver(Device(other, DeviceProtocol.AccuLoad, EquipmentTarget.Arm, 1), c.Get("127.0.0.1", other.Port)).ReadAsync(null, ctx, false, default))).Message + " AccuLoad");
    }
    [Fact(DisplayName = "u radu: nepotvrđen uređaj se ne koristi, kvar jednog ne dira drugi, prekid se vidi i javlja")]
    public async Task Rad()
    {
        using var gauge = Gauge(); using var scale = Start(new EmulatedScale(false)); int id = 0, scaleId = 0; var (w, plant) = await Live(w => { id = w.Store.Add(Device(gauge, DeviceProtocol.ModbusTcp, EquipmentTarget.Tank, w.Tank("T1").Id, P("Level", 100), P("Temperature", 102), P("Volume", 110))).Id; scaleId = w.Store.Add(Verified(Device(scale, DeviceProtocol.MtSics, EquipmentTarget.Scale, null))).Id; }, "TankGauging", "RailScale");
        try
        {
            var tanks = w.Get<ITankGauging>(); var t1 = w.Tank("T1"); Equal(503, (await ThrowsAsync<TmsException>(() => tanks.ReadAsync(t1))).StatusCode); Contains(w.Get<AttentionService>().List(), i => i.Code == "device-unverified");
            await w.Get<FieldOperations>().RunAsync(sp => sp.GetRequiredService<EquipmentService>().VerifyAsync(id, new(new() { new("Level", 8450), new("Temperature", 17.2m), new("Volume", 2_345_000) }, null)));
            TankReading? r = null; await Until(() => { try { r = tanks.ReadAsync(t1).GetAwaiter().GetResult(); return true; } catch (TmsException) { return false; } }, "merač u upotrebi posle potvrde"); Equal((8450.5m, 17.25m, 2_345_678m), (r!.LevelMm, r.TemperatureC, r.VolumeL)); Equal(w.Store.Get<Material>(t1.MaterialId).Density15, r.Density15);
            await ThrowsAsync<TmsException>(() => tanks.ReadAsync(w.Tank("T2")));
            gauge.Unplug(); await ThrowsAsync<TmsException>(() => tanks.ReadAsync(t1)); Equal(40_120m, await w.Get<IRailScale>().ReadAsync(new TransportUnit()));
            await Until(() => w.Store.Set<LogEntry>().ToList().Any(l => l.Message.Contains("se ne javlja")), "prekid u dnevniku", 20); False(w.Get<IDeviceGateway>().States().Single(s => s.EquipmentId == id).Online); gauge.Plug(); await Until(() => w.Get<IDeviceGateway>().States().Single(s => s.EquipmentId == id).Online, "uređaj se vratio", 40);
            await w.Get<FieldOperations>().RunAsync(sp => { sp.GetRequiredService<EquipmentService>().Suspend(scaleId); return Task.CompletedTask; }); await ThrowsAsync<TmsException>(() => w.Get<IRailScale>().ReadAsync(new TransportUnit()));
        }
        finally { await plant.StopAsync(default); w.Dispose(); }
    }
    [Fact(DisplayName = "svetla i rampa preko Modbus izlaza: crveno se gasi pre zelenog, rampa dobija impuls")]
    public async Task SvetlaIRampa()
    {
        using var m = new EmulatedModbus(); for (var i = 0; i < 8; i++) m.Coils[i] = false; Start(m); using var c = new DeviceConnections();
        var bay = new ModbusDriver(Device(m, DeviceProtocol.ModbusTcp, EquipmentTarget.Bay, 1, P("LightEntry", 1, PointType.Bool, RegisterArea.Coil, match: LightValue.Red), P("LightEntry", 2, PointType.Bool, RegisterArea.Coil, match: LightValue.Green)), c.Get("127.0.0.1", m.Port)); var ctx = new DeviceContext("B");
        Task Light(int v) => bay.WriteAsync(new[] { KeyValuePair.Create<string, object>("LightEntry", v) }, ctx, default); await Light(LightValue.Red); await Light(LightValue.Green); Equal(new[] { "C2=0", "C1=1", "C1=0", "C2=1" }, m.Writes); m.Writes.Clear();
        var gate = new ModbusDriver(Device(m, DeviceProtocol.ModbusTcp, EquipmentTarget.Gate, 0, P("OpenSeq", 5, PointType.Pulse, RegisterArea.Coil)), c.Get("127.0.0.1", m.Port)); await gate.WriteAsync(new[] { KeyValuePair.Create<string, object>("OpenSeq", 1u) }, ctx, default); Equal(new[] { "C5=1", "C5=0" }, m.Writes);
    }

    // ---------- Pomoćnik ----------
    [Fact(DisplayName = "pomoćnik: iz nalepljene tabele predlaže signale, a prihvaćen opis i dalje traži potvrdu")]
    public void Pomocnik()
    {
        using var w = new TestWorld(); using var m = Gauge(); var s = w.Get<EquipmentService>(); var e = s.Save(Device(m, DeviceProtocol.ModbusTcp, EquipmentTarget.Tank, w.Tank("T1").Id, P("Level", 3)));
        var d = s.ReadTable(e.Id, "40101 Level float32 ABCD mm\n40103 Temperature float32 °C\n")!; Equal(AiProposalKind.DevicePoints, d.Kind); var p = (PointsPayload)d.Payload; Equal(new[] { 100, 102 }, p.Points.Select(x => x.Address)); Contains(d.Findings, f => f.StartsWith("Volume", StringComparison.Ordinal)); Contains(d.Findings, f => f.Contains("redosled"));
        foreach (var f in d.Findings) NotEqual(f, Tms.Application.Localization.MessageCatalog.Translate(f, "en")); Null(s.ReadTable(e.Id, "nema ničega")); s.ApplyPoints(p); var saved = w.Store.Get<Equipment>(e.Id); Equal(2, saved.Points.Count); Null(saved.VerifiedUtc); Contains("Level (Double, obavezan)", s.Describe(e.Id));
        var scale = s.Save(new Equipment { Name = "Vaga", Protocol = DeviceProtocol.MtSics, Target = EquipmentTarget.Scale, Host = "10.0.0.5", Port = 8000 }); Throws<TmsException>(() => s.Describe(scale.Id)); NotNull(ReadingSchemas.For(AiKind.Registers));
        foreach (var t in Enum.GetValues<EquipmentTarget>()) foreach (var x in w.Get<IDeviceGateway>().Signals(t, DeviceProtocol.ModbusTcp)) NotEqual(x.Description, Tms.Application.Localization.MessageCatalog.Translate(x.Description, "en"));
        Equal(2, w.Get<AssistantTools>().Devices().Rows.Count); DoesNotContain(w.Get<AttentionService>().List(), i => i.Code.StartsWith("device", StringComparison.Ordinal));
    }
    [Fact(DisplayName = "termini: nalog bez termina dobija najbliži planiranom vremenu, predlozi ne prepunjavaju termin")]
    public void Termini()
    {
        using var w = new TestWorld(); var a = w.Get<AppointmentService>(); foreach (var old in w.Store.Set<SlotSchedule>().ToList()) old.Active = false; w.Store.Add(new SlotSchedule { Name = "Dan", Days = Enum.GetValues<DayOfWeek>().ToList(), StartMinute = 600, EndMinute = 900, SlotMinutes = 60, Capacity = 1 });
        var open = w.Store.Set<Shipment>().Where(s => (s.Type == ShipmentType.TruckLoading || s.Type == ShipmentType.TruckReceipt) && s.Status == ShipmentStatus.Created && s.CarrierId != null).OrderBy(s => s.Id).ToList(); True(open.Count >= 2); foreach (var s in open) s.ValidFrom = s.ValidTo = s.PlannedStart = null; open[0].PlannedStart = w.Now.Date.AddHours(13).AddMinutes(10);
        var list = a.Suggest(_ => null); Equal(open[0].Id, list[0].ShipmentId); Equal(w.Now.Date.AddHours(13), list[0].StartUtc); Equal(list.Count, list.Select(x => (x.ScheduleId, x.StartUtc)).Distinct().Count()); All(list, x => NotEqual(x.Reason, Tms.Application.Localization.MessageCatalog.Translate(x.Reason, "en")));
        var f = list[0]; a.Book(new(f.ScheduleId, f.StartUtc, f.CarrierId, f.VehicleId, f.ShipmentId, null)); DoesNotContain(a.Suggest(_ => null), x => x.ShipmentId == f.ShipmentId); DoesNotContain(a.Suggest(_ => null), x => x.StartUtc == f.StartUtc);
    }
}
