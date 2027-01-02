namespace Tms.Infrastructure;

/// <summary>Podaci izmišljenog terminala za funkcije iz foldera Features, posle osnovnih podataka.</summary>
public static class DemoFeatures
{
    public static void Run(IServiceProvider sp, string language)
    {
        DeliveryNotesDemo.Run(sp, language);
        TankWatchDemo.Run(sp, language);
        PlanningDemo.Run(sp, language);
        DriverAppDemo.Run(sp, language);
        MaintenanceDemo.Run(sp, language);
        BlendingDemo.Run(sp, language);
        SitesDemo.Run(sp, language);
        OnboardingDemo.Run(sp, language);
    }
}
