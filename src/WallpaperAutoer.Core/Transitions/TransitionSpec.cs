using WallpaperAutoer.Core.Models;

namespace WallpaperAutoer.Core.Transitions;

public sealed class ShapeKeyframes
{
    // Normalized 0..1 coordinates (with 0.001 / 1.02 bleed margins per Personal Slideshow)
    public double StartX { get; init; }
    public double StartY { get; init; }
    public double StartW { get; init; }
    public double StartH { get; init; }

    public double EndX { get; init; }
    public double EndY { get; init; }
    public double EndW { get; init; }
    public double EndH { get; init; }

    /// <summary>
    /// Normalized start/end fraction within [0, 1] of the total transition duration.
    /// </summary>
    public double Sp { get; init; } = 0.0;
    public double Ep { get; init; } = 1.0;
}

public sealed class TransitionSpec
{
    public string Id { get; set; } = "tr16";
    public string Name { get; init; } = "Fade";
    public TransitionKind Kind { get; init; } = TransitionKind.Opacity;
    public EasingCurve Easing { get; set; } = EasingCurve.EaseInOut;
    public int DurationMs { get; set; } = 5000;
    public double StaggerFactor { get; init; } = 3.0;
    public bool ReverseDirection { get; set; }

    public List<ShapeKeyframes> Shapes { get; init; } = new();
    public int GridCols { get; init; }
    public int GridRows { get; init; }
    public int Direction { get; init; }                 // 0..7 (L->R, R->L, T->B, B->T, TL->BR, TR->BL, BL->TR, BR->TL)
    public int OriginIndex { get; init; }               // 0=Center, 1..8=8 edge/corner anchors
    public int[,]? OrderMatrix { get; init; }
    public bool MirrorX { get; set; }
    public bool MirrorY { get; set; }
    public int RotateDegrees { get; set; }

    // ---- Parameters for the new primitives (tr40-tr55) ----
    public TransitionVariant Variant { get; init; } = TransitionVariant.None;
    public bool HorizontalAxis { get; init; } = true;   // 3D flip/cube, louvers, staggered slide
    public int SlatCount { get; init; } = 8;            // louver / staggered slat count
    public double Spread { get; init; } = 0.36;         // stagger start window
    public double Span { get; init; } = 0.64;           // stagger duration window
    public int Seed { get; init; }                      // deterministic per-transition randomness
}
