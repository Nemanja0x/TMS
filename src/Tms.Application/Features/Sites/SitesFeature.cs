using Microsoft.Extensions.DependencyInjection;

namespace Tms.Application;

/// <summary>Funkcija: više terminala i bezbednost za velike kupce.</summary>
public sealed class SitesFeature : IFeature
{
    public static readonly (string Key, string Description)[] Permissions = Array.Empty<(string, string)>();

    public static void Register(IServiceCollection services) => services.AddScoped<IFeature, SitesFeature>();
}
