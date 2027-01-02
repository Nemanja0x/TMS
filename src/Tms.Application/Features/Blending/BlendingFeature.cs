using Microsoft.Extensions.DependencyInjection;

namespace Tms.Application;

/// <summary>Funkcija: mešanje i druge vrste robe.</summary>
public sealed class BlendingFeature : IFeature
{
    public static readonly (string Key, string Description)[] Permissions = Array.Empty<(string, string)>();

    public static void Register(IServiceCollection services) => services.AddScoped<IFeature, BlendingFeature>();
}
