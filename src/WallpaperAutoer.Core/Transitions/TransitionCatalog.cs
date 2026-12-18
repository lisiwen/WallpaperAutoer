using WallpaperAutoer.Core.Models;

namespace WallpaperAutoer.Core.Transitions;

/// <summary>
/// 56-transition catalog: tr0-tr39 faithful to Personal Slideshow (4 GPU primitives),
/// plus tr40-tr55 new desktop-tuned effects (depth / 3D / louver / radial / blur /
/// stagger / shader-look / shatter). All are geometry-based for 4K performance.
/// </summary>
public static class TransitionCatalog
{
    public static IReadOnlyList<(string Id, string DisplayName, TransitionKind Kind)> AvailableTransitions { get; } =
    [
        ("tr0", "tr0 居中方框展开 (Centered Box)", TransitionKind.RectReveal),
        ("tr1", "tr1 左右滑入 (Slide Left/Right)", TransitionKind.RectReveal),
        ("tr2", "tr2 上下滑入 (Slide Top/Down)", TransitionKind.RectReveal),
        ("tr3", "tr3 方格网格 (Box Grid)", TransitionKind.GridReveal),
        ("tr4", "tr4 竖向百叶 (Vertical Shutter)", TransitionKind.RectReveal),
        ("tr5", "tr5 横向百叶 (Horizontal Shutter)", TransitionKind.RectReveal),
        ("tr6", "tr6 居中椭圆 (Centered Ellipse)", TransitionKind.EllipseReveal),
        ("tr7", "tr7 椭圆网格 (Ellipse Grid)", TransitionKind.EllipseReveal),
        ("tr8", "tr8 横门 (Horizontal Gate)", TransitionKind.RectReveal),
        ("tr9", "tr9 竖门 (Vertical Gate)", TransitionKind.RectReveal),
        ("tr10", "tr10 横向对开门 (Horizontal Door)", TransitionKind.RectReveal),
        ("tr11", "tr11 纵向对开门 (Vertical Door)", TransitionKind.RectReveal),
        ("tr12", "tr12 方格随机 (Box Grid Random)", TransitionKind.GridReveal),
        ("tr13", "tr13 椭圆网格随机 (Ellipse Grid Random)", TransitionKind.EllipseReveal),
        ("tr14", "tr14 横条展开 (Horizontal Bars)", TransitionKind.RectReveal),
        ("tr15", "tr15 竖条展开 (Vertical Bars)", TransitionKind.RectReveal),
        ("tr16", "tr16 淡入淡出 (Fade)", TransitionKind.Opacity),
        ("tr17", "tr17 随机椭圆群 (Ellipse Random)", TransitionKind.EllipseReveal),
        ("tr18", "tr18 渐隐方格随机 (Fade Rect Grid Random)", TransitionKind.GridReveal),
        ("tr19", "tr19 竖条随机 (Fade Vertical Bars Random)", TransitionKind.GridReveal),
        ("tr20", "tr20 竖条顺序 (Fade Vertical Bars)", TransitionKind.GridReveal),
        ("tr21", "tr21 横条随机 (Fade Horizontal Bars Random)", TransitionKind.GridReveal),
        ("tr22", "tr22 横条顺序 (Fade Horizontal Bars)", TransitionKind.GridReveal),
        ("tr23", "tr23 对角网格 (Fade Rect Grid Diagonal)", TransitionKind.GridReveal),
        ("tr24", "tr24 横条堆叠 (Horizontal Bar Stacking)", TransitionKind.GridReveal),
        ("tr25", "tr25 竖条堆叠 (Vertical Bar Stacking)", TransitionKind.GridReveal),
        ("tr26", "tr26 横块堆叠 (Horizontal Box Stacking)", TransitionKind.GridReveal),
        ("tr27", "tr27 竖块堆叠 (Vertical Box Stacking)", TransitionKind.GridReveal),
        ("tr28", "tr28 网格方阵 (Grid Square)", TransitionKind.GridReveal),
        ("tr29", "tr29 网格菱形 (Grid Diamond)", TransitionKind.GridReveal),
        ("tr30", "tr30 网格对角 (Grid Diagonal)", TransitionKind.GridReveal),
        ("tr31", "tr31 网格交叉 (Grid Diagonal Cross)", TransitionKind.GridReveal),
        ("tr32", "tr32 小螺旋 (Grid Spiral Small)", TransitionKind.GridReveal),
        ("tr33", "tr33 大双螺旋 (Grid Spiral Large)", TransitionKind.GridReveal),
        ("tr34", "tr34 条纹矩阵 (Grid Lines)", TransitionKind.GridReveal),
        ("tr35", "tr35 棋盘格 (Grid Checkers)", TransitionKind.GridReveal),
        ("tr36", "tr36 交错线 (Grid Interlaced Lines)", TransitionKind.GridReveal),
        ("tr37", "tr37 回字方框 (Grid Squares)", TransitionKind.GridReveal),
        ("tr38", "tr38 之字形 (Grid ZigZag)", TransitionKind.GridReveal),
        ("tr39", "tr39 加号扩散 (Grid Plus)", TransitionKind.GridReveal),
        ("tr40", "tr40 放大切入 (Depth Zoom In)", TransitionKind.DepthZoom),
        ("tr41", "tr41 缩小聚焦 (Depth Zoom Out)", TransitionKind.DepthZoom),
        ("tr42", "tr42 四向视差推入 (Parallax Push)", TransitionKind.DepthZoom),
        ("tr43", "tr43 3D 翻卡 (Camera Flip)", TransitionKind.Camera3D),
        ("tr44", "tr44 3D 立方体旋转 (Camera Cube)", TransitionKind.Camera3D),
        ("tr45", "tr45 3D 百叶翻片 (Louver 3D)", TransitionKind.Louver3D),
        ("tr46", "tr46 雷达扇形扫描 (Radar Sweep)", TransitionKind.RadialWipe),
        ("tr47", "tr47 相机快门光圈 (Shutter Iris)", TransitionKind.RadialWipe),
        ("tr48", "tr48 星芒光圈展开 (Star Iris)", TransitionKind.RadialWipe),
        ("tr49", "tr49 斜向切角拭除 (Diagonal Wipe)", TransitionKind.RadialWipe),
        ("tr50", "tr50 光学散焦溶解 (Blur Dissolve)", TransitionKind.BlurDissolve),
        ("tr51", "tr51 错位百叶滑入 (Staggered Slide)", TransitionKind.StaggeredSlide),
        ("tr52", "tr52 水波纹扩散 (Ripple)", TransitionKind.ShaderFx),
        ("tr53", "tr53 旋涡扭曲 (Swirl)", TransitionKind.ShaderFx),
        ("tr54", "tr54 赛博故障切图 (Glitch)", TransitionKind.ShaderFx),
        ("tr55", "tr55 碎裂飞散 (Shatter)", TransitionKind.Shatter),
        ("tr56", "tr56 中心双开门 (Center Split)", TransitionKind.StaggeredSlide),
        ("tr57", "tr57 菱形万花筒 (Diamond)", TransitionKind.RadialWipe),
        ("tr58", "tr58 十字交叉展开 (Cross Reveal)", TransitionKind.RadialWipe),
        ("tr59", "tr59 胶片卷轴推入 (Film Push)", TransitionKind.DepthZoom),
        ("tr60", "tr60 波浪百叶帘 (Wave Curtain)", TransitionKind.StaggeredSlide),
        ("tr61", "tr61 旋转风车叶片 (Pinwheel)", TransitionKind.RadialWipe),
        ("tr62", "tr62 弹性聚焦切入 (Elastic Focus)", TransitionKind.DepthZoom),
        ("tr63", "tr63 电影宽银幕揭幕 (Cinema Curtain)", TransitionKind.RadialWipe)
    ];

    public static List<string> AllIds => AvailableTransitions.Select(t => t.Id).ToList();

    public static TransitionSpec Create(string id, int durationMs, EasingCurve easing, bool allowReverse = true, int screenPixelWidth = 1920)
    {
        var rng = Random.Shared;
        // Scale element counts to physical screen width so PC/4K displays don't get
        // over-wide slats (phone-tuned counts look coarse on a 2560/3840px monitor).
        int scaleUnit = Math.Clamp(screenPixelWidth / 240, 6, 20);
        // Fade and the new tr40-tr55 effects are directional (reveal-in); reversing
        // them makes the incoming image appear first, which reads as "no transition".
        int effectNo = int.TryParse(id.AsSpan(2), out var n) ? n : 0;
        bool directional = effectNo == 16 || effectNo >= 40;
        bool reverse = allowReverse && !directional && rng.Next(2) == 1;

        var spec = id switch
        {
            "tr0" => new TransitionSpec
            {
                Id = id,
                Name = "Centered Box",
                Kind = TransitionKind.RectReveal,
                Shapes = [new() { StartX = 0.5, StartY = 0.5, StartW = 0.001, StartH = 0.001, EndX = -0.01, EndY = -0.01, EndW = 1.02, EndH = 1.02 }]
            },
            "tr1" => CreateSlideHorizontal(rng.Next(2) == 0),
            "tr2" => CreateSlideVertical(rng.Next(2) == 0),
            "tr3" => CreateGrid(id, 8, 5, (r, c, rows, cols) => r * cols + c, rng),
            "tr4" => CreateShutter("tr4", vertical: true, count: 10),
            "tr5" => CreateShutter("tr5", vertical: false, count: 14),
            "tr6" => new TransitionSpec
            {
                Id = id,
                Name = "Centered Ellipse",
                Kind = TransitionKind.EllipseReveal,
                Shapes = [new() { StartX = 0.499, StartY = 0.499, StartW = 0.002, StartH = 0.002, EndX = -0.208, EndY = -0.208, EndW = 1.416, EndH = 1.416 }]
            },
            "tr7" => CreateEllipseGrid(id, 8, 5, randomTiming: false, rng),
            "tr8" => CreateGate(horizontal: true),
            "tr9" => CreateGate(horizontal: false),
            "tr10" => CreateDoor("tr10", horizontal: true),
            "tr11" => CreateDoor("tr11", horizontal: false),
            "tr12" => CreateGrid(id, 8, 5, (_, _, _, _) => rng.Next(40), rng),
            "tr13" => CreateEllipseGrid(id, 8, 5, randomTiming: true, rng),
            "tr14" => CreateBars("tr14", horizontal: true, count: 8),
            "tr15" => CreateBars("tr15", horizontal: false, count: 12),
            "tr16" => new TransitionSpec { Id = "tr16", Name = "Fade", Kind = TransitionKind.Opacity },
            "tr17" => CreateEllipseGrid(id, 6, 4, randomTiming: true, rng),
            "tr18" => CreateGrid(id, 10, 6, (_, _, _, _) => rng.Next(60), rng),
            "tr19" => CreateGrid(id, 14, 1, (_, _, _, _) => rng.Next(14), rng),
            "tr20" => CreateGrid(id, 14, 1, (_, c, _, _) => c, rng),
            "tr21" => CreateGrid(id, 1, 10, (_, _, _, _) => rng.Next(10), rng),
            "tr22" => CreateGrid(id, 1, 10, (r, _, _, _) => r, rng),
            "tr23" => CreateGrid(id, 10, 6, (r, c, _, _) => r + c, rng),
            "tr24" => CreateGrid(id, 1, 12, (r, _, _, _) => r, rng),
            "tr25" => CreateGrid(id, 16, 1, (_, c, _, _) => c, rng),
            "tr26" => CreateGrid(id, 12, 7, (r, c, _, cols) => r * cols + c, rng),
            "tr27" => CreateGrid(id, 12, 7, (r, c, rows, _) => c * rows + r, rng),
            "tr28" => CreateGrid(id, 9, 5, (r, c, _, _) => Math.Max(Math.Abs(r - 2), Math.Abs(c - 4)), rng),
            "tr29" => CreateGrid(id, 11, 7, (r, c, rows, cols) => Math.Abs(r - rows / 2) + Math.Abs(c - cols / 2), rng),
            "tr30" => CreateGrid(id, 11, 7, (r, c, _, _) => r + c, rng),
            "tr31" => CreateGrid(id, 11, 7, (r, c, rows, cols) => Math.Min(r + c, (rows - 1 - r) + (cols - 1 - c)), rng),
            "tr32" => CreateSpiralGrid(id, 9, 9, doubleSpiral: false, rng),
            "tr33" => CreateSpiralGrid(id, 10, 10, doubleSpiral: true, rng),
            "tr34" => CreateGrid(id, 12, 8, (r, _, _, _) => r % 2 == 0 ? 0 : 2, rng),
            "tr35" => CreateGrid(id, 10, 6, (r, c, _, _) => (r + c) % 2, rng),
            "tr36" => CreateGrid(id, 12, 8, (r, c, _, cols) => r % 2 == 0 ? c : (cols - 1 - c), rng),
            "tr37" => CreateGrid(id, 11, 11, (r, c, rows, cols) => Math.Max(Math.Abs(r - rows / 2), Math.Abs(c - cols / 2)), rng),
            "tr38" => CreateGrid(id, 10, 6, (r, c, _, cols) => r * cols + (r % 2 == 0 ? c : cols - 1 - c), rng),
            "tr39" => CreateGrid(id, 11, 11, (r, c, rows, cols) => Math.Min(Math.Abs(r - rows / 2), Math.Abs(c - cols / 2)) * 2 + Math.Max(Math.Abs(r - rows / 2), Math.Abs(c - cols / 2)), rng),
            // ---- New effects tr40-tr55: dedicated primitives rendered via DrawBitmap src/dest
            // rects (no Context.Transform / no Layer masks — that combination caused 4K artifacts). ----
            "tr40" => CreateEffect(id, TransitionKind.DepthZoom, TransitionVariant.ZoomIn, scaleUnit, rng),
            "tr41" => CreateEffect(id, TransitionKind.DepthZoom, TransitionVariant.ZoomOut, scaleUnit, rng),
            "tr42" => CreateEffect(id, TransitionKind.DepthZoom, TransitionVariant.ParallaxPush, scaleUnit, rng),
            "tr43" => CreateEffect(id, TransitionKind.Camera3D, TransitionVariant.Flip, scaleUnit, rng),
            "tr44" => CreateEffect(id, TransitionKind.Camera3D, TransitionVariant.Cube, scaleUnit, rng),
            "tr45" => CreateEffect(id, TransitionKind.Louver3D, TransitionVariant.None, scaleUnit, rng),
            "tr46" => CreateEffect(id, TransitionKind.RadialWipe, TransitionVariant.Sweep, scaleUnit, rng),
            "tr47" => CreateEffect(id, TransitionKind.RadialWipe, TransitionVariant.Iris, scaleUnit, rng),
            "tr48" => CreateEffect(id, TransitionKind.RadialWipe, TransitionVariant.Star, scaleUnit, rng),
            "tr49" => CreateEffect(id, TransitionKind.RadialWipe, TransitionVariant.DiagonalWipe, scaleUnit, rng),
            "tr50" => CreateEffect(id, TransitionKind.BlurDissolve, TransitionVariant.None, scaleUnit, rng),
            "tr51" => CreateEffect(id, TransitionKind.StaggeredSlide, TransitionVariant.None, scaleUnit, rng),
            "tr52" => CreateEffect(id, TransitionKind.ShaderFx, TransitionVariant.Ripple, scaleUnit, rng),
            "tr53" => CreateEffect(id, TransitionKind.ShaderFx, TransitionVariant.Swirl, scaleUnit, rng),
            "tr54" => CreateEffect(id, TransitionKind.ShaderFx, TransitionVariant.Glitch, scaleUnit, rng),
            "tr55" => CreateEffect(id, TransitionKind.Shatter, TransitionVariant.None, scaleUnit, rng),
            "tr56" => CreateEffect(id, TransitionKind.StaggeredSlide, TransitionVariant.CenterSplit, scaleUnit, rng),
            "tr57" => CreateEffect(id, TransitionKind.RadialWipe, TransitionVariant.Diamond, scaleUnit, rng),
            "tr58" => CreateEffect(id, TransitionKind.RadialWipe, TransitionVariant.CrossReveal, scaleUnit, rng),
            "tr59" => CreateEffect(id, TransitionKind.DepthZoom, TransitionVariant.FilmPush, scaleUnit, rng),
            "tr60" => CreateEffect(id, TransitionKind.StaggeredSlide, TransitionVariant.WaveCurtain, scaleUnit, rng),
            "tr61" => CreateEffect(id, TransitionKind.RadialWipe, TransitionVariant.Pinwheel, scaleUnit, rng),
            "tr62" => CreateEffect(id, TransitionKind.DepthZoom, TransitionVariant.ElasticFocus, scaleUnit, rng),
            "tr63" => CreateEffect(id, TransitionKind.RadialWipe, TransitionVariant.CinemaCurtain, scaleUnit, rng),
            _ => new TransitionSpec { Id = "tr16", Name = "Fade", Kind = TransitionKind.Opacity }
        };

        spec.DurationMs = Math.Clamp(durationMs, 100, 15000);
        spec.Easing = easing;
        spec.ReverseDirection = reverse;
        return spec;
    }

    private static TransitionSpec CreateSlideHorizontal(bool fromLeft) => new()
    {
        Id = "tr1",
        Name = "Slide Left/Right",
        Kind = TransitionKind.RectReveal,
        Shapes =
        [
            fromLeft
                ? new() { StartX = -0.001, StartY = -0.001, StartW = 0.001, StartH = 1.002, EndX = -0.001, EndY = -0.001, EndW = 1.002, EndH = 1.002 }
                : new() { StartX = 1.0, StartY = -0.001, StartW = 0.001, StartH = 1.002, EndX = -0.001, EndY = -0.001, EndW = 1.002, EndH = 1.002 }
        ]
    };

    private static TransitionSpec CreateSlideVertical(bool fromTop) => new()
    {
        Id = "tr2",
        Name = "Slide Top/Down",
        Kind = TransitionKind.RectReveal,
        Shapes =
        [
            fromTop
                ? new() { StartX = -0.001, StartY = -0.001, StartW = 1.002, StartH = 0.001, EndX = -0.001, EndY = -0.001, EndW = 1.002, EndH = 1.002 }
                : new() { StartX = -0.001, StartY = 1.0, StartW = 1.002, StartH = 0.001, EndX = -0.001, EndY = -0.001, EndW = 1.002, EndH = 1.002 }
        ]
    };

    private static TransitionSpec CreateShutter(string id, bool vertical, int count)
    {
        var shapes = new List<ShapeKeyframes>(count);
        double step = 1.0 / count;
        for (int i = 0; i < count; i++)
        {
            double pos = i * step - 0.001;
            double span = step + 0.002;
            double sp = i * (0.4 / count);
            double ep = Math.Min(1.0, sp + 0.6);

            shapes.Add(vertical
                ? new() { StartX = -0.001, StartY = pos, StartW = 1.002, StartH = 0.001, EndX = -0.001, EndY = pos, EndW = 1.002, EndH = span, Sp = sp, Ep = ep }
                : new() { StartX = pos, StartY = -0.001, StartW = 0.001, StartH = 1.002, EndX = pos, EndY = -0.001, EndW = span, EndH = 1.002, Sp = sp, Ep = ep });
        }
        return new() { Id = id, Name = "Shutter", Kind = TransitionKind.RectReveal, Shapes = shapes };
    }

    private static TransitionSpec CreateGate(bool horizontal)
    {
        return new()
        {
            Id = horizontal ? "tr8" : "tr9",
            Name = "Gate",
            Kind = TransitionKind.RectReveal,
            Shapes = horizontal
                ? [
                    new() { StartX = -0.001, StartY = -0.001, StartW = 0.001, StartH = 1.002, EndX = -0.001, EndY = -0.001, EndW = 0.502, EndH = 1.002 },
                    new() { StartX = 1.0, StartY = -0.001, StartW = 0.001, StartH = 1.002, EndX = 0.499, EndY = -0.001, EndW = 0.502, EndH = 1.002 }
                  ]
                : [
                    new() { StartX = -0.001, StartY = -0.001, StartW = 1.002, StartH = 0.001, EndX = -0.001, EndY = -0.001, EndW = 1.002, EndH = 0.502 },
                    new() { StartX = -0.001, StartY = 1.0, StartW = 1.002, StartH = 0.001, EndX = -0.001, EndY = 0.499, EndW = 1.002, EndH = 0.502 }
                  ]
        };
    }

    private static TransitionSpec CreateDoor(string id, bool horizontal)
    {
        return new()
        {
            Id = id,
            Name = "Door",
            Kind = TransitionKind.RectReveal,
            Shapes = horizontal
                ? [
                    new() { StartX = 0.5, StartY = -0.001, StartW = 0.001, StartH = 1.002, EndX = -0.001, EndY = -0.001, EndW = 0.502, EndH = 1.002 },
                    new() { StartX = 0.5, StartY = -0.001, StartW = 0.001, StartH = 1.002, EndX = 0.499, EndY = -0.001, EndW = 0.502, EndH = 1.002 }
                  ]
                : [
                    new() { StartX = -0.001, StartY = 0.5, StartW = 1.002, StartH = 0.001, EndX = -0.001, EndY = -0.001, EndW = 1.002, EndH = 0.502 },
                    new() { StartX = -0.001, StartY = 0.5, StartW = 1.002, StartH = 0.001, EndX = -0.001, EndY = 0.499, EndW = 1.002, EndH = 0.502 }
                  ]
        };
    }

    private static TransitionSpec CreateBars(string id, bool horizontal, int count)
    {
        var shapes = new List<ShapeKeyframes>(count);
        double step = 1.0 / count;
        for (int i = 0; i < count; i++)
        {
            double pos = i * step - 0.001;
            double span = step + 0.002;
            bool odd = i % 2 == 1;
            if (horizontal)
            {
                shapes.Add(odd
                    ? new() { StartX = 1.0, StartY = pos, StartW = 0.001, StartH = span, EndX = -0.001, EndY = pos, EndW = 1.002, EndH = span }
                    : new() { StartX = -0.001, StartY = pos, StartW = 0.001, StartH = span, EndX = -0.001, EndY = pos, EndW = 1.002, EndH = span });
            }
            else
            {
                shapes.Add(odd
                    ? new() { StartX = pos, StartY = 1.0, StartW = span, StartH = 0.001, EndX = pos, EndY = -0.001, EndW = span, EndH = 1.002 }
                    : new() { StartX = pos, StartY = -0.001, StartW = span, StartH = 0.001, EndX = pos, EndY = -0.001, EndW = span, EndH = 1.002 });
            }
        }
        return new() { Id = id, Name = "Bars", Kind = TransitionKind.RectReveal, Shapes = shapes };
    }

    private static TransitionSpec CreateEllipseGrid(string id, int cols, int rows, bool randomTiming, Random rng)
    {
        var shapes = new List<ShapeKeyframes>(cols * rows);
        double cw = 1.0 / cols;
        double ch = 1.0 / rows;
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                double cx = (c + 0.5) * cw;
                double cy = (r + 0.5) * ch;
                double endW = cw * 1.45;
                double endH = ch * 1.45;
                double sp = randomTiming ? rng.NextDouble() * 0.55 : (r * cols + c) * (0.5 / (cols * rows));
                double ep = Math.Min(1.0, sp + 0.45);

                shapes.Add(new()
                {
                    StartX = cx - 0.001, StartY = cy - 0.001, StartW = 0.002, StartH = 0.002,
                    EndX = cx - endW * 0.5, EndY = cy - endH * 0.5, EndW = endW, EndH = endH,
                    Sp = sp, Ep = ep
                });
            }
        }
        return new() { Id = id, Name = "Ellipse Grid", Kind = TransitionKind.EllipseReveal, Shapes = shapes };
    }

    private static TransitionSpec CreateGrid(string id, int cols, int rows, Func<int, int, int, int, int> orderFunc, Random rng)
    {
        var matrix = new int[rows, cols];
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
                matrix[r, c] = orderFunc(r, c, rows, cols);

        return new()
        {
            Id = id,
            Name = id,
            Kind = TransitionKind.GridReveal,
            GridCols = cols,
            GridRows = rows,
            OrderMatrix = matrix,
            MirrorX = rng.Next(2) == 1,
            MirrorY = rng.Next(2) == 1,
            RotateDegrees = rng.Next(4) * 90
        };
    }

    private static TransitionSpec CreateSpiralGrid(string id, int cols, int rows, bool doubleSpiral, Random rng)
    {
        var matrix = new int[rows, cols];
        int top = 0, bottom = rows - 1, left = 0, right = cols - 1;
        int val = 0;
        while (top <= bottom && left <= right)
        {
            for (int c = left; c <= right; c++) matrix[top, c] = doubleSpiral ? val / 2 : val++;
            top++;
            for (int r = top; r <= bottom; r++) matrix[r, right] = doubleSpiral ? val / 2 : val++;
            right--;
            if (top <= bottom)
            {
                for (int c = right; c >= left; c--) matrix[bottom, c] = doubleSpiral ? val / 2 : val++;
                bottom--;
            }
            if (left <= right)
            {
                for (int r = bottom; r >= top; r--) matrix[r, left] = doubleSpiral ? val / 2 : val++;
                left++;
            }
            if (doubleSpiral) val++;
        }

        return new()
        {
            Id = id,
            Name = id,
            Kind = TransitionKind.GridReveal,
            GridCols = cols,
            GridRows = rows,
            OrderMatrix = matrix,
            MirrorX = rng.Next(2) == 1,
            MirrorY = rng.Next(2) == 1
        };
    }

    // ---- Effect descriptors for tr40-tr55 ----
    private static TransitionSpec CreateEffect(string id, TransitionKind kind, TransitionVariant variant, int scaleUnit, Random rng)
    {
        return new TransitionSpec
        {
            Id = id,
            Name = id,
            Kind = kind,
            Variant = variant,
            HorizontalAxis = rng.Next(2) == 0,
            SlatCount = Math.Clamp(scaleUnit, 6, 20),
            Spread = 0.36,
            Span = 0.64,
            Seed = rng.Next(),
            Direction = rng.Next(8),
            OriginIndex = rng.Next(9),
            GridCols = Math.Clamp(scaleUnit, 6, 16),
            GridRows = Math.Clamp(scaleUnit * 2 / 3, 4, 12)
        };
    }

}