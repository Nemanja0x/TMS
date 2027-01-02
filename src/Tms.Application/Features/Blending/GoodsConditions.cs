using Tms.Domain;

namespace Tms.Application;

public record ConditionRow(int TankId, string Tank, int MaterialId, string Material, GoodsProfile? Profile, decimal? TemperatureC, DateTime? TemperatureUtc, decimal? PressureBar, DateTime? PressureUtc, decimal FillPercent, bool FillEntered, bool? NitrogenOn, bool? HeatingOn, List<string> Warnings);

/// <summary>Osobine robe za hemikalije i tečni gas i upozorenja kada poslednji podatak izađe iz granica koje je uneo terminal.</summary>
public class GoodsConditionService
{
    private readonly BlendKit _kit;
    public GoodsConditionService(BlendKit kit) => _kit = kit;

    public List<GoodsProfile> Profiles() => _kit.Store.Set<GoodsProfile>().OrderBy(p => p.MaterialId).ToList();
    public string Check(GoodsProfile p)
    {
        var material = _kit.Store.Get<Material>(p.MaterialId);
        if (Profiles().Any(x => x.Id != p.Id && x.MaterialId == p.MaterialId)) throw TmsException.Conflict("Osobine za tu robu su već upisane.");
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        p.UnNumber = Clean(p.UnNumber)?.ToUpperInvariant().Replace("UN", "").Trim(); p.HazardClass = Clean(p.HazardClass); p.PackingGroup = Clean(p.PackingGroup)?.ToUpperInvariant(); p.Note = Clean(p.Note);
        if (p.UnNumber is { } un && (un.Length != 4 || !un.All(char.IsAsciiDigit))) throw new TmsException("UN broj ima četiri cifre.");
        if (p.PackingGroup is { } group && group is not ("I" or "II" or "III")) throw new TmsException("Pakovna grupa je I, II ili III.");
        if (p.MinTemperatureC > p.MaxTemperatureC || p.MinPressureBar > p.MaxPressureBar) throw new TmsException("Najmanja vrednost je veća od najveće.");
        if (p.MaxFillPercent is <= 0 or > 100) throw new TmsException("Najveće zauzeće mora biti između 0 i 100 %.");
        if (p.PricePer1000 is < 0) throw new TmsException("Cena i količina ne mogu biti negativne.");
        if (p.DowngradeToMaterialId is { } lower) { if (lower == p.MaterialId) throw new TmsException("Roba se ne može spustiti u samu sebe."); _kit.Store.Get<Material>(lower); }
        return material.Name;
    }
    public GoodsProfile Save(GoodsProfile p) => _kit.Save(p, Check(p));

    public TankConditionReading Record(TankConditionReading r)
    {
        var tank = _kit.Store.Get<Tank>(r.TankId);
        if (r.PressureBar is null && r.TemperatureC is null && r.FillPercent is null && r.NitrogenOn is null && r.HeatingOn is null) throw new TmsException("Upišite bar jedan podatak o rezervoaru.");
        if (r.FillPercent is < 0 or > 100) throw new TmsException("Zauzeće mora biti između 0 i 100 %.");
        r.Id = 0; r.AtUtc = _kit.Journal.Now; r.Operator = _kit.Journal.Operator; r.Note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim();
        return _kit.Save(r, $"stanje rezervoara {tank.Name}");
    }

    public List<ConditionRow> Overview() => _kit.Store.Set<Tank>().OrderBy(t => t.Id).ToList().Select(Row).ToList();
    private ConditionRow Row(Tank tank)
    {
        var p = _kit.Profile(tank.MaterialId); var readings = _kit.Store.Set<TankConditionReading>().Where(r => r.TankId == tank.Id).OrderByDescending(r => r.Id).Take(30).ToList();
        var gauge = _kit.Store.Set<TankSnapshot>().Where(s => s.TankId == tank.Id).OrderByDescending(s => s.AtUtc).FirstOrDefault(); var typed = readings.FirstOrDefault(r => r.TemperatureC is not null);
        var (temperature, temperatureAt) = typed is not null && (gauge is null || typed.AtUtc > gauge.AtUtc) ? (typed.TemperatureC, (DateTime?)typed.AtUtc) : (gauge?.TemperatureC, gauge?.AtUtc);
        var pressure = readings.FirstOrDefault(r => r.PressureBar is not null); var entered = readings.FirstOrDefault(r => r.FillPercent is not null); var nitrogen = readings.FirstOrDefault(r => r.NitrogenOn is not null)?.NitrogenOn; var heating = readings.FirstOrDefault(r => r.HeatingOn is not null)?.HeatingOn;
        // Novija roba menja zauzeće, pa upisan podatak važi dok ga prijem ne pretekne.
        var booked = _kit.Booked(tank.Id); var moved = _kit.Store.Set<Sublot>().Where(s => s.TankId == tank.Id).Select(s => (DateTime?)s.CreatedUtc).Max(); var useEntered = entered is not null && !(moved > entered.AtUtc);
        var fill = useEntered ? entered!.FillPercent!.Value : tank.CapacityL > 0 ? Math.Round(booked / tank.CapacityL * 100m, 1) : 0; var w = new List<string>();
        // Prazan rezervoar nema robu čije osobine treba čuvati; tada su uslovi bez značaja.
        if (p is not null && booked > 0)
        {
            if (temperature < p.MinTemperatureC) w.Add($"Temperatura {temperature:0.#} °C je ispod najniže dozvoljene {p.MinTemperatureC:0.#} °C.");
            if (temperature > p.MaxTemperatureC) w.Add($"Temperatura {temperature:0.#} °C je iznad najviše dozvoljene {p.MaxTemperatureC:0.#} °C.");
            if (pressure?.PressureBar < p.MinPressureBar) w.Add($"Pritisak {pressure!.PressureBar:0.###} bar je ispod najnižeg dozvoljenog {p.MinPressureBar:0.###} bar.");
            if (pressure?.PressureBar > p.MaxPressureBar) w.Add($"Pritisak {pressure!.PressureBar:0.###} bar je iznad najvišeg dozvoljenog {p.MaxPressureBar:0.###} bar.");
            if (fill > p.MaxFillPercent) w.Add($"Zauzeće {fill:0.#} % je iznad najvećeg dozvoljenog {p.MaxFillPercent:0.#} %.");
            if (p.NitrogenRequired && nitrogen == false) w.Add("Roba traži azot, a upisano je da azot nije uključen.");
            if (p.HeatingRequired && heating == false) w.Add("Roba traži grejanje, a upisano je da grejanje nije uključeno.");
        }
        return new(tank.Id, tank.Name, tank.MaterialId, _kit.Dir.Name<Material>(tank.MaterialId), p, temperature, temperatureAt, pressure?.PressureBar, pressure?.AtUtc, fill, useEntered, nitrogen, heating, w);
    }
}
