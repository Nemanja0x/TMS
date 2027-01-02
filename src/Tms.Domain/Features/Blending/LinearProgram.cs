namespace Tms.Domain.Rules;

public enum LimitSense { AtMost, AtLeast, Equal }
public sealed record LinearLimit(double[] Factors, LimitSense Sense, double Bound);

/// <summary>
/// Mali linearni program: najmanji zbir Cost·x uz zadate granice i x ≥ 0. Simpleks u dve faze sa Blandovim pravilom, pa se ne vrti u krug.
/// Predviđen je za desetak promenljivih; rezultat pozivalac ionako proverava istim računom kojim se proverava i ručni unos.
/// </summary>
public static class LinearProgram
{
    private const double Eps = 1e-9;

    /// <returns>Rešenje, ili null kada granice ne mogu da se ispune zajedno ili rešenje nije ograničeno.</returns>
    public static double[]? Minimize(double[] cost, IReadOnlyList<LinearLimit> limits)
    {
        int n = cost.Length, m = limits.Count, slacks = limits.Count(l => l.Sense != LimitSense.Equal), total = n + slacks + m;
        var t = new double[m, total + 1]; var basis = new int[m]; var slack = n;
        for (var i = 0; i < m; i++)
        {
            var l = limits[i];
            // Redovi se svode na istu veličinu (sumpor i gustina se razlikuju hiljadu puta), a desna strana mora biti nenegativna.
            var scale = Math.Max(l.Factors.Select(Math.Abs).DefaultIfEmpty(0).Max(), 1e-12); var sign = l.Bound < 0 ? -1 : 1;
            for (var j = 0; j < n; j++) t[i, j] = sign * l.Factors[j] / scale;
            t[i, total] = sign * l.Bound / scale;
            if (l.Sense != LimitSense.Equal) t[i, slack++] = sign * (l.Sense == LimitSense.AtMost ? 1 : -1);
            t[i, n + slacks + i] = 1; basis[i] = n + slacks + i;
        }
        // Prva faza: veštačke promenljive moraju da padnu na nulu.
        var phase = new double[total]; for (var j = n + slacks; j < total; j++) phase[j] = 1;
        if (!Solve(t, basis, phase, total) || Value(t, basis, phase, total) > 1e-7) return null;
        for (var i = 0; i < m; i++)
        {
            if (basis[i] < n + slacks) continue;
            for (var j = 0; j < n + slacks; j++) if (Math.Abs(t[i, j]) > Eps) { Pivot(t, basis, i, j, total); break; }
        }
        var real = new double[total]; cost.CopyTo(real, 0);
        if (!Solve(t, basis, real, n + slacks)) return null;
        var x = new double[n];
        for (var i = 0; i < m; i++) if (basis[i] < n) x[basis[i]] = Math.Max(0, t[i, total]);
        return x;
    }

    private static double Value(double[,] t, int[] basis, double[] cost, int total) { double v = 0; for (var i = 0; i < basis.Length; i++) v += cost[basis[i]] * t[i, total]; return v; }

    private static bool Solve(double[,] t, int[] basis, double[] cost, int columns)
    {
        int m = basis.Length, total = t.GetLength(1) - 1; var scale = Math.Max(1, cost.Select(Math.Abs).DefaultIfEmpty(0).Max());
        for (var round = 0; round < 5000; round++)
        {
            var enter = -1;
            for (var j = 0; j < columns && enter < 0; j++)
            {
                var reduced = cost[j]; for (var i = 0; i < m; i++) reduced -= cost[basis[i]] * t[i, j];
                if (reduced < -Eps * scale) enter = j;
            }
            if (enter < 0) return true;
            var leave = -1; var best = double.MaxValue;
            for (var i = 0; i < m; i++)
            {
                if (t[i, enter] <= Eps) continue;
                var ratio = t[i, total] / t[i, enter];
                if (ratio < best - 1e-12 || ratio <= best + 1e-12 && leave >= 0 && basis[i] < basis[leave]) { best = Math.Min(best, ratio); leave = i; }
            }
            if (leave < 0) return false;
            Pivot(t, basis, leave, enter, total);
        }
        return false;
    }

    private static void Pivot(double[,] t, int[] basis, int row, int column, int total)
    {
        var p = t[row, column]; for (var j = 0; j <= total; j++) t[row, j] /= p;
        for (var i = 0; i < basis.Length; i++)
        {
            if (i == row || t[i, column] == 0) continue;
            var f = t[i, column]; for (var j = 0; j <= total; j++) t[i, j] -= f * t[row, j];
        }
        basis[row] = column;
    }
}
