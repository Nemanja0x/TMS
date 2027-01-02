using Microsoft.Extensions.DependencyInjection;

namespace Tms.Application;

/// <summary>Funkcija: elektronske otpremnice i akcizne poruke.</summary>
public sealed class DeliveryNotesFeature : IFeature
{
    public static readonly (string Key, string Description)[] Permissions = Array.Empty<(string, string)>();

    public static void Register(IServiceCollection services) => services.AddScoped<IFeature, DeliveryNotesFeature>();
}
