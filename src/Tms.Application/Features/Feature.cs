using System.Text.Json;

namespace Tms.Application;

/// <summary>Upit koji funkcija daje pomoćniku. Samo čita. <paramref name="Words"/> su reči po kojima se prepoznaje bez modela, bez kvačica i malim slovima.</summary>
public sealed record FeatureTool(string Name, string Description, (string Name, string Type, string Text, bool Required)[] Fields, Func<JsonElement, ToolAnswer> Run, string[] Words, string? Permission = null);

/// <summary>
/// Zaokružena funkcija proizvoda koja se priključuje ostatku servisa: stavke za „Traži pažnju“, upiti pomoćnika i posao koji se ponavlja.
/// Zavisi od drugih službi, a one od nje ne; zato ne sme da traži <see cref="AttentionService"/>, <see cref="AssistantTools"/> ni <see cref="FieldEventService"/>.
/// </summary>
public interface IFeature
{
    IEnumerable<AttentionItem> Attention() => Array.Empty<AttentionItem>();
    IEnumerable<FeatureTool> Tools() => Array.Empty<FeatureTool>();
    /// <summary>Poziva se otprilike svake sekunde, u transakciji zajedničkoj sa ostalim poslom. Funkcija sama pazi koliko često nešto radi.</summary>
    Task TickAsync(CancellationToken ct = default) => Task.CompletedTask;
}
