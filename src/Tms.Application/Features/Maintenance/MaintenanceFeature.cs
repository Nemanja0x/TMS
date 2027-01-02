using Microsoft.Extensions.DependencyInjection;

namespace Tms.Application;

/// <summary>Funkcija: održavanje opreme i dozvole za rad.</summary>
public sealed class MaintenanceFeature : IFeature
{
    public static readonly (string Key, string Description)[] Permissions = Array.Empty<(string, string)>();

    public static void Register(IServiceCollection services) => services.AddScoped<IFeature, MaintenanceFeature>();
}
