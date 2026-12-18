using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Tms.Domain;

namespace Tms.Infrastructure.Persistence;

/// <summary>
/// Zapis stanja za poređenje "da li se nešto promenilo". Decimalne vrednosti se svode na isti oblik (10 i 10.000 su isto),
/// a polja koja sistem sam održava se izostavljaju, jer njihova promena nije izmena zapisa u smislu verzije.
/// </summary>
internal static class StateJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter(), new NormalizedDecimal() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers = { info => { foreach (var p in info.Properties.Where(p => p.AttributeProvider?.IsDefined(typeof(SystemMaintainedAttribute), true) == true).ToList()) info.Properties.Remove(p); } }
        }
    };

    public static string Of(object? value) => value is null ? "null" : JsonSerializer.Serialize(value, value.GetType(), Options);
    public static bool Same(object? a, object? b) => Of(a) == Of(b);

    private sealed class NormalizedDecimal : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetDecimal();
        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) => writer.WriteNumberValue(value / 1.0000000000000000000000000000m);
    }
}
