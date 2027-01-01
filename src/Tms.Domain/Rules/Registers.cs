using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tms.Domain.Rules;

/// <summary>Pretvara registre u vrednosti i obrnuto. Registar je 16 bita, viši bajt prvi.</summary>
public static class RegisterCodec
{
    public static int Words(EquipmentPoint p) => p.Area is RegisterArea.Coil or RegisterArea.Discrete ? 1 : p.Type switch { PointType.Int32 or PointType.UInt32 or PointType.Float32 => 2, PointType.Float64 => 4, PointType.Text => Math.Max(1, p.Length), _ => 1 };

    /// <summary>Slaže bajtove u redosled ABCD. Isti postupak važi u oba smera.</summary>
    private static byte[] Arrange(ReadOnlySpan<ushort> words, WordOrder order)
    {
        var bytes = new byte[words.Length * 2];
        for (var i = 0; i < words.Length; i++)
        {
            var w = words[order is WordOrder.CDAB or WordOrder.DCBA ? words.Length - 1 - i : i];
            if (order is WordOrder.BADC or WordOrder.DCBA) w = BinaryPrimitives.ReverseEndianness(w);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2), w);
        }
        return bytes;
    }

    /// <summary>Sirova vrednost, bez množenja i pomeraja.</summary>
    public static object Decode(EquipmentPoint p, ReadOnlySpan<ushort> words)
    {
        if (p.Type == PointType.Text)
        {
            var text = Encoding.ASCII.GetString(Arrange(words, p.Order is WordOrder.BADC or WordOrder.DCBA ? WordOrder.BADC : WordOrder.ABCD)); var end = text.IndexOf('\0');
            return (end < 0 ? text : text[..end]).Trim();
        }
        if (p.Type is PointType.Bool or PointType.Pulse) return p.Bit is { } bit ? (words[0] >> bit & 1) == 1 : words[0] != 0;
        var b = Arrange(words, p.Order);
        return p.Type switch
        {
            PointType.Int16 => (object)BinaryPrimitives.ReadInt16BigEndian(b), PointType.UInt16 => BinaryPrimitives.ReadUInt16BigEndian(b),
            PointType.Int32 => BinaryPrimitives.ReadInt32BigEndian(b), PointType.UInt32 => BinaryPrimitives.ReadUInt32BigEndian(b),
            PointType.Float32 => BinaryPrimitives.ReadSingleBigEndian(b), _ => BinaryPrimitives.ReadDoubleBigEndian(b)
        };
    }

    /// <summary>Broj sa množenjem i pomerajem; null kada vrednost nije broj koji se sme upotrebiti.</summary>
    public static decimal? Number(EquipmentPoint p, object raw)
    {
        if (raw is string or bool) return null;
        var v = Convert.ToDouble(raw, CultureInfo.InvariantCulture); if (double.IsNaN(v) || double.IsInfinity(v) || Math.Abs(v) > 1e15) return null;
        // Kratak zapis broja float32 (0.1, a ne 0.10000000149) je onaj koji uređaj i pokazuje.
        var exact = raw is float f ? decimal.Parse(f.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture) : (decimal)v;
        return exact * p.Scale + p.Offset;
    }

    public static ushort[] Encode(EquipmentPoint p, object value)
    {
        if (p.Type == PointType.Text)
        {
            var text = Encoding.ASCII.GetBytes(Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""); var size = Words(p) * 2;
            if (text.Length > size) throw new DomainException($"Tekst za signal {p.Signal} je duži od {size} znakova.");
            Array.Resize(ref text, size); var w = new ushort[size / 2];
            for (var i = 0; i < w.Length; i++) { var x = BinaryPrimitives.ReadUInt16BigEndian(text.AsSpan(i * 2)); w[i] = p.Order is WordOrder.BADC or WordOrder.DCBA ? BinaryPrimitives.ReverseEndianness(x) : x; }
            return w;
        }
        if (p.Type is PointType.Bool or PointType.Pulse) return new[] { (ushort)(Convert.ToBoolean(value, CultureInfo.InvariantCulture) ? 1 : 0) };
        var number = (Convert.ToDecimal(value, CultureInfo.InvariantCulture) - p.Offset) / (p.Scale == 0 ? 1 : p.Scale); var bytes = new byte[Words(p) * 2];
        try
        {
            switch (p.Type)
            {
                case PointType.Int16: BinaryPrimitives.WriteInt16BigEndian(bytes, decimal.ToInt16(Math.Round(number))); break;
                case PointType.UInt16: BinaryPrimitives.WriteUInt16BigEndian(bytes, decimal.ToUInt16(Math.Round(number))); break;
                case PointType.Int32: BinaryPrimitives.WriteInt32BigEndian(bytes, decimal.ToInt32(Math.Round(number))); break;
                case PointType.UInt32: BinaryPrimitives.WriteUInt32BigEndian(bytes, decimal.ToUInt32(Math.Round(number))); break;
                case PointType.Float32: BinaryPrimitives.WriteSingleBigEndian(bytes, (float)number); break;
                default: BinaryPrimitives.WriteDoubleBigEndian(bytes, (double)number); break;
            }
        }
        catch (OverflowException) { throw new DomainException($"Vrednost {number.ToString("0.###", CultureInfo.InvariantCulture)} ne staje u signal {p.Signal}."); }
        var straight = new ushort[bytes.Length / 2]; for (var i = 0; i < straight.Length; i++) straight[i] = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i * 2));
        var placed = Arrange(straight, p.Order); for (var i = 0; i < straight.Length; i++) straight[i] = BinaryPrimitives.ReadUInt16BigEndian(placed.AsSpan(i * 2));
        return straight;
    }

    public static string Hex(IEnumerable<ushort> words) => string.Join(' ', words.Select(w => w.ToString("X4", CultureInfo.InvariantCulture)));
    public static ushort[] FromHex(string hex) => hex.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => ushort.Parse(x, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
}

/// <summary>Jedan red tabele registara iz uputstva, rečima kako piše.</summary>
public record RegisterRow(string Signal, string Area, int Address, string Addressing, string Type, string WordOrder, decimal Scale, string Unit, int Length);

/// <summary>Prevodi zapis iz uputstva u adresu kakva ide kroz mrežu i nalazi redove u nalepljenoj tabeli.</summary>
public static class RegisterTable
{
    /// <summary>
    /// 40001 i 400001 su prvi Holding registar, 30001 prvi Input, 10001 prvi Discrete. Goli brojevi se uzimaju kako pišu, osim kada uputstvo broji od jedan.
    /// </summary>
    public static (RegisterArea Area, int Address) Resolve(int written, RegisterArea area, bool oneBased)
    {
        foreach (var size in new[] { 100_000, 10_000 })
        {
            var digit = written / size; var rest = written % size;
            if (digit is 1 or 3 or 4 && rest is >= 1 && rest <= (size == 10_000 ? 9_999 : 65_536)) return (digit switch { 4 => RegisterArea.Holding, 3 => RegisterArea.Input, _ => RegisterArea.Discrete }, rest - 1);
        }
        return (area, oneBased ? written - 1 : written);
    }

    private static readonly (string Signal, string[] Words)[] Names =
    {
        ("Level", new[] { "level", "nivo", "innage", "height" }), ("Temperature", new[] { "temperature", "temperatura", "temp" }), ("Density", new[] { "density", "gustina" }),
        ("Volume", new[] { "volume", "zapremina", "gov", "tov" }), ("Weight", new[] { "weight", "masa", "gross" }), ("Stable", new[] { "stable", "mirno", "no motion" })
    };

    /// <summary>Redovi u kojima piše i poznat signal i adresa. Ostalo se preskače; čovek dopunjuje u formi.</summary>
    public static List<RegisterRow> Read(string text, IReadOnlyCollection<string> signals)
    {
        var rows = new List<RegisterRow>(); var oneBased = Regex.IsMatch(text, @"one[- ]based|od jedan|starting (at|from) 1\b", RegexOptions.IgnoreCase);
        foreach (var line in text.Split('\n'))
        {
            var low = line.ToLowerInvariant(); var signal = Names.Where(n => signals.Contains(n.Signal)).FirstOrDefault(n => n.Words.Any(w => Regex.IsMatch(low, $@"\b{Regex.Escape(w)}\b"))).Signal;
            if (signal is null || rows.Any(r => r.Signal == signal)) continue;
            var hex = Regex.Match(line, @"\b0x([0-9a-fA-F]{1,4})\b"); var digits = Regex.Match(line, @"(?<![\d.,x-])\d{1,6}(?![\d.,]*\d)(?!\s*(bit|°|%))", RegexOptions.IgnoreCase);
            if (!hex.Success && !digits.Success) continue;
            var address = hex.Success ? int.Parse(hex.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : int.Parse(digits.Value, CultureInfo.InvariantCulture);
            var type = Regex.IsMatch(low, @"float\s*64|double|real64") ? "float64" : Regex.IsMatch(low, @"float|real|ieee") ? "float32" : Regex.IsMatch(low, @"uint\s*32|udint|unsigned (long|32)") ? "uint32" : Regex.IsMatch(low, @"int\s*32|dint|long") ? "int32" : Regex.IsMatch(low, @"uint|unsigned|word") ? "uint16" : Regex.IsMatch(low, @"int|signed") ? "int16" : Regex.IsMatch(low, @"bool|\bbit\b|coil") ? "bool" : "";
            var factor = Regex.Match(low, @"(?:[x×*]|scale|faktor|factor)\s*[:=]?\s*(0[.,]\d+)"); var unit = Regex.Match(line, @"\b(mm|cm|m3|m³|dm3|kg|t|lb|l|L|gal|in|m|°C|°F|degC|degF)\b");
            rows.Add(new(signal, Regex.IsMatch(low, @"\binput\b") ? "input" : Regex.IsMatch(low, @"\bcoil\b") ? "coil" : Regex.IsMatch(low, @"\bdiscrete\b") ? "discrete" : "holding", address, oneBased ? "one" : "zero", type, Regex.Match(line, @"\b(ABCD|CDAB|BADC|DCBA)\b").Value, factor.Success ? decimal.Parse(factor.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture) : 1m, unit.Value, 0));
        }
        return rows;
    }

    /// <summary>Faktor kojim se jedinica iz uputstva svodi na jedinicu servisa; null kada jedinica nije poznata.</summary>
    public static (decimal Scale, decimal Offset)? Unit(string signal, string unit)
    {
        var u = unit.Trim().Replace("³", "3").Replace("°", "").ToLowerInvariant().Replace("deg", "");
        return (signal, u) switch
        {
            (_, "") => (1, 0),
            ("Level", "mm") => (1, 0), ("Level", "cm") => (10, 0), ("Level", "m") => (1000, 0), ("Level", "in") => (25.4m, 0), ("Level", "ft") => (304.8m, 0),
            ("Temperature", "c") => (1, 0), ("Temperature", "f") => (5m / 9m, -160m / 9m), ("Temperature", "k") => (1, -273.15m),
            ("Density", "kg/m3") => (1, 0), ("Density", "g/cm3" or "kg/l" or "kg/dm3" or "g/ml") => (1000, 0),
            ("Volume", "l" or "dm3" or "lit") => (1, 0), ("Volume", "m3") => (1000, 0), ("Volume", "gal") => (3.785411784m, 0), ("Volume", "bbl") => (158.987294928m, 0),
            ("Weight", "kg") => (1, 0), ("Weight", "t") => (1000, 0), ("Weight", "lb") => (0.45359237m, 0), ("Weight", "g") => (0.001m, 0),
            _ => null
        };
    }
}

/// <summary>Da li vrednost uopšte može biti tačna i, ako ne može, kojim drugim čitanjem istih registara bi postala moguća.</summary>
public static class DeviceDoctor
{
    public record Limits(decimal CapacityL);
    public static bool Plausible(string signal, decimal v, Limits limits) => signal switch
    {
        "Level" => v is >= 1 and <= 40_000, "Temperature" => v is >= -40 and <= 90 && v != 0, "Density" => v is >= 480 and <= 1_200, "Volume" => v >= 1 && v <= (limits.CapacityL > 0 ? limits.CapacityL * 1.05m : 1_000_000_000m),
        "Weight" => v is >= -200 and <= 250_000, _ => true
    };
    public static bool Checked(string signal) => signal is "Level" or "Temperature" or "Density" or "Volume" or "Weight";

    /// <summary>Drugo tumačenje istih registara koje daje moguću vrednost. Isprobavaju se samo greške koje se u praksi stvarno prave.</summary>
    public static (EquipmentPoint Fix, decimal Value)? Alternative(EquipmentPoint p, ushort[] words, Limits limits)
    {
        IEnumerable<EquipmentPoint> Options()
        {
            if (words.Length >= 2) foreach (var o in Enum.GetValues<WordOrder>().Where(o => o != p.Order)) yield return With(p, x => x.Order = o);
            if (words.Length == 2) foreach (var type in new[] { PointType.Float32, PointType.Int32, PointType.UInt32 }.Where(x => x != p.Type)) foreach (var o in Enum.GetValues<WordOrder>()) yield return With(p, x => { x.Type = type; x.Order = o; });
            foreach (var factor in p.Signal switch { "Level" or "Density" or "Volume" or "Weight" => new[] { 1000m, 0.001m, 0.1m, 0.01m }, "Temperature" => new[] { 0.1m, 0.01m }, _ => Array.Empty<decimal>() }) yield return With(p, x => { x.Scale *= factor; x.Offset *= factor; });
        }
        foreach (var option in Options())
            if (RegisterCodec.Number(option, RegisterCodec.Decode(option, words)) is { } v && Plausible(p.Signal, v, limits) && Sensible(p.Signal, v)) return (option, v);
        return null;
    }
    /// <summary>Predlog mora biti uverljiviji od "nije nemoguće": nivo od 0,0003 mm jeste u granicama, ali nije popravka.</summary>
    private static bool Sensible(string signal, decimal v) => signal switch { "Level" => v >= 10, "Volume" => v >= 100, "Temperature" => Math.Abs(v) >= 0.5m, "Weight" => Math.Abs(v) is 0 or >= 1, _ => true };
    public static EquipmentPoint With(EquipmentPoint p, Action<EquipmentPoint> change)
    {
        var x = new EquipmentPoint { Signal = p.Signal, Area = p.Area, Address = p.Address, Type = p.Type, Order = p.Order, Length = p.Length, Scale = p.Scale, Offset = p.Offset, Bit = p.Bit, Match = p.Match }; change(x); return x;
    }
}
