using WallpaperAutoer.Core.Models;

namespace WallpaperAutoer.Core.Transitions;

/// <summary>
/// Evaluates the 5 Personal Slideshow easing curves accurately without relying on WPF Storyboard.
/// </summary>
public static class CubicBezierEasing
{
    public static double Evaluate(EasingCurve curve, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return curve switch
        {
            EasingCurve.Linear => t,
            // Gentle, well-paced curves: at t=2/3, progress is ~0.72..0.80 (never ~0.95),
            // so multi-cell/staggered animations never leave the last cell crawling for 1/3 of the duration.
            EasingCurve.EaseInOut => SolveCubicBezier(0.38, 0.22, 0.62, 0.78, t),
            EasingCurve.EaseIn => SolveCubicBezier(0.40, 0.20, 0.75, 0.70, t),
            EasingCurve.EaseOut => SolveCubicBezier(0.25, 0.30, 0.60, 0.80, t),
            EasingCurve.Bounce => SolveCubicBezier(0.32, 0.42, 0.58, 0.98, t),
            _ => t
        };
    }

    private static double SolveCubicBezier(double x1, double y1, double x2, double y2, double x)
    {
        if (x <= 0.0) return 0.0;
        if (x >= 1.0) return 1.0;

        // Newton-Raphson with binary subdivision fallback for monotonic x(u)
        double u = x;
        for (int i = 0; i < 8; i++)
        {
            double currentX = SampleCurve(x1, x2, u) - x;
            if (Math.Abs(currentX) < 1e-6)
                break;
            double derivative = SampleDerivative(x1, x2, u);
            if (Math.Abs(derivative) < 1e-6)
                break;
            u -= currentX / derivative;
        }

        if (u < 0.0 || u > 1.0 || double.IsNaN(u))
        {
            double low = 0.0, high = 1.0;
            u = x;
            for (int i = 0; i < 16; i++)
            {
                double val = SampleCurve(x1, x2, u);
                if (Math.Abs(val - x) < 1e-6) break;
                if (val < x) low = u; else high = u;
                u = 0.5 * (low + high);
            }
        }

        return SampleCurve(y1, y2, u);
    }

    private static double SampleCurve(double p1, double p2, double u)
    {
        double inv = 1.0 - u;
        return 3.0 * inv * inv * u * p1 + 3.0 * inv * u * u * p2 + u * u * u;
    }

    private static double SampleDerivative(double p1, double p2, double u)
    {
        double inv = 1.0 - u;
        return 3.0 * inv * inv * p1 + 6.0 * inv * u * (p2 - p1) + 3.0 * u * u * (1.0 - p2);
    }
}
