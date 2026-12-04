namespace GpuWatch.Core;

public static class MonotoneCurve
{
    public static double[] Tangents(double[] x, double[] y)
    {
        if (x.Length != y.Length || x.Length < 2) throw new ArgumentException("At least two aligned points are required.");
        var slopes = new double[x.Length - 1];
        for (var i = 0; i < slopes.Length; i++)
        {
            if (x[i + 1] <= x[i]) throw new ArgumentException("Time coordinates must increase.");
            slopes[i] = (y[i + 1] - y[i]) / (x[i + 1] - x[i]);
        }
        var tangent = new double[x.Length]; tangent[0] = slopes[0]; tangent[^1] = slopes[^1];
        for (var i = 1; i < tangent.Length - 1; i++)
            tangent[i] = slopes[i - 1] * slopes[i] <= 0 ? 0 : 2 / (1 / slopes[i - 1] + 1 / slopes[i]);
        return tangent;
    }
    public static double At(double y0, double y1, double dx, double m0, double m1, double t)
    {
        var t2 = t * t; var t3 = t2 * t;
        return (2 * t3 - 3 * t2 + 1) * y0 + (t3 - 2 * t2 + t) * dx * m0
            + (-2 * t3 + 3 * t2) * y1 + (t3 - t2) * dx * m1;
    }
}
