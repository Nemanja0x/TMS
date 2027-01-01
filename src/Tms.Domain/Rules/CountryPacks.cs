using System.Text.RegularExpressions;

namespace Tms.Domain.Rules;

public enum FiscalUnit { L15, L20, Gal60 }
/// <summary>
/// Šta se razlikuje od zemlje do zemlje: kako se zove dokument, kakva je oznaka, u kojoj jedinici se prijavljuje i koliko je radnih dana za izveštaj o prijemu.
/// Paket ne sadrži stope ni poreske oznake robe: njih unosi terminal, jer se menjaju.
/// </summary>
public record CountryPack(string Code, string Name, string Document, string? NumberPattern, string NumberHint, string? OperatorPattern, string OperatorHint, FiscalUnit Unit, int ReceiptDays);

public static class CountryPacks
{
    private const string Arc = @"^\d{2}[A-Z]{2}[A-Z0-9]{16}\d$", Operator = @"^[A-Z]{2}[A-Z0-9]{11}$";
    public static readonly IReadOnlyList<CountryPack> All = new CountryPack[]
    {
        new("GEN", "Opšti paket", "Prateći akcizni dokument", null, "", null, "", FiscalUnit.L15, 0),
        new("EU", "Evropska unija (EMCS)", "Elektronski administrativni dokument (e-AD)", Arc, "ARC: 21 znak, dve cifre godine, oznaka zemlje, 16 znakova i kontrolna cifra.", Operator, "Akcizni broj: oznaka zemlje i 11 znakova.", FiscalUnit.L15, 5),
        new("GB", "Ujedinjeno Kraljevstvo (EMCS)", "Elektronski administrativni dokument (e-AD)", Arc, "ARC: 21 znak, dve cifre godine, oznaka zemlje, 16 znakova i kontrolna cifra.", Operator, "Akcizni broj: oznaka zemlje i 11 znakova.", FiscalUnit.L15, 5),
        new("RS", "Srbija", "Prateći akcizni dokument", null, "", null, "", FiscalUnit.L15, 0),
        new("US", "Sjedinjene Države", "Tovarni list terminala", null, "", @"^T-\d{2}-[A-Z]{2}-\d{4}$", "Kontrolni broj terminala, npr. T-00-XX-0000.", FiscalUnit.Gal60, 0),
    };
    public static CountryPack Get(string? code) => All.FirstOrDefault(p => p.Code == code) ?? All[0];
    public static bool Valid(string? pattern, string value) => pattern is null || Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant);

    /// <summary>Količina na 15 °C u jedinici prijave: litri na 20 °C ili galoni na 60 °F, preko istog širenja kojim se radi svuda u programu.</summary>
    public static decimal Convert(decimal l15, FiscalUnit unit, MaterialGroup group, decimal density15)
    {
        if (unit == FiscalUnit.L15) return l15;
        var alpha = Expansion.Alpha(group, density15);
        return unit == FiscalUnit.L20 ? Math.Round(l15 / Expansion.Factor(alpha, 20m), 1) : Math.Round(l15 / Expansion.Factor(alpha, 15.5556m) / 3.785411784m, 1);
    }

    /// <summary>Poslednji dan roka od zadatog broja radnih dana, bez subote i nedelje. Praznike terminal računa sam, jer se razlikuju.</summary>
    public static DateOnly AddWorkingDays(DateOnly day, int count)
    {
        while (count > 0) { day = day.AddDays(1); if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) count--; }
        return day;
    }
}
