using Tms.Application;
using Xunit;

// Tokovi koriste zajedničko stanje u procesu (npr. brojač neuspelih prijava), pa se klase ne izvršavaju uporedo.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Tms.Tests;

/// <summary>Kratke provere koje testovi koriste; poruke su na srpskom, kao i nazivi testova.</summary>
public static class Check
{
    public static void Eq<TV>(TV expected, TV actual, string what = "") => Assert.True(Equals(expected, actual), $"{what} očekivano {expected}, dobijeno {actual}".Trim());
    public static void True(bool condition, string what) => Assert.True(condition, what);
    public static void Throws<TE>(Action action, string? contains = null) where TE : Exception
    {
        var ex = Assert.Throws<TE>(action);
        if (contains is not null) Assert.Contains(contains, ex.Message);
    }
    public static async Task ThrowsAsync(Func<Task> action, string? contains = null)
    {
        var ex = await Assert.ThrowsAsync<TmsException>(action);
        if (contains is not null) Assert.Contains(contains, ex.Message);
    }
}
