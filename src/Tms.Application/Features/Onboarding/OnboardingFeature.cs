using Microsoft.Extensions.DependencyInjection;

namespace Tms.Application;

/// <summary>Funkcija: brzo postavljanje i obuka.</summary>
public sealed class OnboardingFeature : IFeature
{
    public static readonly (string Key, string Description)[] Permissions = Array.Empty<(string, string)>();

    public static void Register(IServiceCollection services) => services.AddScoped<IFeature, OnboardingFeature>();
}
