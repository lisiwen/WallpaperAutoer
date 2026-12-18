using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Vortice;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;
using WallpaperAutoer.Core.Models;
using WallpaperAutoer.Core.Transitions;
using D2D = Vortice.Direct2D1;
using D3D11 = Vortice.Direct3D11;
using DXGI = Vortice.DXGI;

namespace WallpaperAutoer.Rendering;

/// <summary>
/// Hardware-accelerated Direct2D + DirectComposition wallpaper renderer.
/// Runs at 0fps when static, and 60fps only while a transition is active.
/// </summary>
public sealed class D2DWallpaperRenderer : IDisposable
{
    private readonly IntPtr _hwnd;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _animTimer;
    private readonly Stopwatch _animWatch = new();
    private bool _renderingAttached;
    private int _frameIntervalMs = 16;
    private long _lastRenderTicks;

    private int _width;
    private int _height;

    private ID3D11Device? _d3dDevice;
    private IDXGIDevice? _dxgiDevice;
    private ID2D1Factory1? _d2dFactory;
    private ID2D1Device? _d2dDevice;
    private ID2D1DeviceContext? _d2dContext;
    private IDCompositionDevice? _dcompDevice;
    private IDCompositionTarget? _dcompTarget;
    private IDCompositionVisual? _dcompVisual;
    private IDXGISwapChain1? _swapChain;
    private ID2D1Bitmap1? _targetBitmap;

    private ID2D1Bitmap1? _currentBitmap;
    private ID2D1Bitmap1? _previousBitmap;
    private FitMode _fitMode = FitMode.Cover;
    private bool _blurBg = true;

    private TransitionSpec? _activeTransition;
    private Action? _onTransitionCompleted;

    public bool IsTransitionAnimating => _activeTransition != null;

    public double TransitionProgress => _activeTransition != null
        ? Math.Clamp(_animWatch.Elapsed.TotalMilliseconds / Math.Max(1, _activeTransition.DurationMs), 0.0, 1.0)
        : 0.0;
    private CancellationTokenSource? _decodeCts;
    private bool _disposed;

    private readonly List<(ID2D1Bitmap1 Bitmap, int DelayMs)> _gifFrames = new();
    private readonly DispatcherTimer _gifTimer;
    private int _gifFrameIndex;
    private bool _gifPaused;

    public D2DWallpaperRenderer(IntPtr hwnd, int width, int height, Dispatcher dispatcher)
    {
        _hwnd = hwnd;
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
        _dispatcher = dispatcher;

        InitializeDeviceResources();

        _animTimer = new DispatcherTimer(DispatcherPriority.Render, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _animTimer.Tick += (_, _) => RenderAnimationTick();

        _gifTimer = new DispatcherTimer(DispatcherPriority.Render, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _gifTimer.Tick += (_, _) => AdvanceGifFrame();
    }

    private void InitializeDeviceResources()
    {
        D3D11.D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            [Vortice.Direct3D.FeatureLevel.Level_11_1, Vortice.Direct3D.FeatureLevel.Level_11_0, Vortice.Direct3D.FeatureLevel.Level_10_0],
            out _d3dDevice);

        _dxgiDevice = _d3dDevice!.QueryInterface<IDXGIDevice>();
        _d2dFactory = D2D.D2D1.D2D1CreateFactory<ID2D1Factory1>();
        _d2dDevice = _d2dFactory.CreateDevice(_dxgiDevice);
        _d2dContext = _d2dDevice.CreateDeviceContext(DeviceContextOptions.None);

        _dcompDevice = DComp.DCompositionCreateDevice<IDCompositionDevice>(_dxgiDevice);
        _dcompDevice.CreateTargetForHwnd(_hwnd, true, out _dcompTarget);
        _dcompVisual = _dcompDevice.CreateVisual();
        _dcompTarget.SetRoot(_dcompVisual);

        CreateSwapChainAndTarget(_width, _height);
    }

    private void CreateSwapChainAndTarget(int width, int height)
    {
        _targetBitmap?.Dispose();
        _targetBitmap = null;

        if (_swapChain == null)
        {
            using var adapter = _dxgiDevice!.GetAdapter();
            using var dxgiFactory = adapter.GetParent<IDXGIFactory2>();

            var desc = new SwapChainDescription1
            {
                Width = (uint)width,
                Height = (uint)height,
                Format = DXGI.Format.B8G8R8A8_UNorm,
                BufferCount = 2,
                BufferUsage = Usage.RenderTargetOutput,
                SampleDescription = new SampleDescription(1, 0),
                SwapEffect = SwapEffect.FlipSequential,
                AlphaMode = DXGI.AlphaMode.Ignore
            };

            _swapChain = dxgiFactory.CreateSwapChainForComposition(_d3dDevice!, desc);
            _dcompVisual!.SetContent(_swapChain);
            _dcompDevice!.Commit();
        }
        else
        {
            _d2dContext!.Target = null;
            _swapChain.ResizeBuffers(2, (uint)width, (uint)height, DXGI.Format.B8G8R8A8_UNorm, SwapChainFlags.None);
        }

        using var surface = _swapChain.GetBuffer<IDXGISurface>(0);
        var bmpProps = new BitmapProperties1(
            new Vortice.DCommon.PixelFormat(DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore),
            96, 96,
            BitmapOptions.Target | BitmapOptions.CannotDraw);

        _targetBitmap = _d2dContext!.CreateBitmapFromDxgiSurface(surface, bmpProps);
        _d2dContext.Target = _targetBitmap;
    }

    public void SetFrameIntervalMs(int ms)
    {
        _frameIntervalMs = ms <= 0 ? 0 : Math.Clamp(ms, 4, 100);
        _animTimer.Interval = TimeSpan.FromMilliseconds(ms <= 0 ? 8 : Math.Clamp(ms, 4, 100));
    }

    private void StartAnimLoop()
    {
        _lastRenderTicks = 0;
        if (!_renderingAttached)
        {
            _renderingAttached = true;
            System.Windows.Media.CompositionTarget.Rendering += OnCompositionRendering;
        }
    }

    private void StopAnimLoop()
    {
        _animTimer.Stop();
        if (_renderingAttached)
        {
            _renderingAttached = false;
            System.Windows.Media.CompositionTarget.Rendering -= OnCompositionRendering;
        }
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (_frameIntervalMs > 0)
        {
            long now = Stopwatch.GetTimestamp();
            if (_lastRenderTicks != 0 && Stopwatch.GetElapsedTime(_lastRenderTicks, now).TotalMilliseconds < _frameIntervalMs - 1.5)
                return;
            _lastRenderTicks = now;
        }
        RenderAnimationTick();
    }

    public void SetDynamicPaused(bool paused)
    {
        _gifPaused = paused;
        if (_gifFrames.Count <= 1) return;
        if (paused) _gifTimer.Stop();
        else if (!_gifTimer.IsEnabled) _gifTimer.Start();
    }

    private void ClearGifFrames()
    {
        _gifTimer.Stop();
        if (_gifFrames.Count == 0) return;
        foreach (var (bmp, _) in _gifFrames)
        {
            if (ReferenceEquals(bmp, _currentBitmap)) _currentBitmap = null;
            if (ReferenceEquals(bmp, _previousBitmap)) _previousBitmap = null;
            bmp.Dispose();
        }
        _gifFrames.Clear();
        _gifFrameIndex = 0;
    }

    private void AdvanceGifFrame()
    {
        if (_disposed || _gifPaused || _gifFrames.Count <= 1 || _activeTransition != null) return;
        _gifFrameIndex = (_gifFrameIndex + 1) % _gifFrames.Count;
        var (bmp, delayMs) = _gifFrames[_gifFrameIndex];
        _currentBitmap = bmp;
        _gifTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(delayMs, 20, 2000));
        RenderStaticFrame();
    }

    public void Resize(int width, int height)
    {
        if (_disposed) return;
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width == _width && height == _height) return;

        _width = width;
        _height = height;
        CreateSwapChainAndTarget(_width, _height);
        RenderStaticFrame();
    }

    public async Task ShowImageAsync(
        string filePath,
        TransitionSpec? transition,
        FitMode fitMode,
        bool blurBg,
        Action? onTransitionCompleted)
    {
        if (_disposed || !File.Exists(filePath))
        {
            onTransitionCompleted?.Invoke();
            return;
        }

        _decodeCts?.Cancel();
        _decodeCts?.Dispose();
        var cts = new CancellationTokenSource();
        _decodeCts = cts;

        int targetW = _width;
        int targetH = _height;

        if (string.Equals(Path.GetExtension(filePath), ".gif", StringComparison.OrdinalIgnoreCase))
        {
            var gifDecoded = await Task.Run(() => DecodeGifFramesForScreen(filePath, targetW, targetH, cts.Token), cts.Token);
            if (gifDecoded is { Count: > 1 } && !cts.IsCancellationRequested && !_disposed)
            {
                await PresentGifAsync(gifDecoded, transition, fitMode, blurBg, onTransitionCompleted, cts);
                return;
            }
        }

        DecodedImage? decoded = await Task.Run(() => DecodeImageForScreen(filePath, targetW, targetH, cts.Token), cts.Token);
        await PresentDecodedAsync(decoded, transition, fitMode, blurBg, onTransitionCompleted, cts);
    }

    private async Task PresentGifAsync(
        List<(DecodedImage Image, int DelayMs)> frames,
        TransitionSpec? transition,
        FitMode fitMode,
        bool blurBg,
        Action? onTransitionCompleted,
        CancellationTokenSource cts)
    {
        await _dispatcher.InvokeAsync(() =>
        {
            if (_disposed || cts.IsCancellationRequested || frames.Count == 0) return;
            StopAnimLoop();
            ClearGifFrames();

            foreach (var (img, delay) in frames)
                _gifFrames.Add((CreateD2DBitmap(img), delay));

            _previousBitmap?.Dispose();
            _previousBitmap = _currentBitmap;
            _gifFrameIndex = 0;
            _currentBitmap = _gifFrames[0].Bitmap;
            _fitMode = fitMode;
            _blurBg = blurBg;

            if (transition == null)
            {
                _activeTransition = null;
                _onTransitionCompleted = null;
                RenderStaticFrame();
                onTransitionCompleted?.Invoke();
            }
            else
            {
                _activeTransition = transition;
                _onTransitionCompleted = onTransitionCompleted;
                _animWatch.Restart();
                StartAnimLoop();
            }

            _gifTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_gifFrames[0].DelayMs, 20, 2000));
            if (!_gifPaused && _gifFrames.Count > 1)
                _gifTimer.Start();
        });
    }

    public async Task ShowImageBytesAsync(
        byte[] imageBytes,
        TransitionSpec? transition,
        FitMode fitMode,
        bool blurBg,
        Action? onTransitionCompleted)
    {
        if (_disposed || imageBytes.Length == 0)
        {
            onTransitionCompleted?.Invoke();
            return;
        }

        _decodeCts?.Cancel();
        _decodeCts?.Dispose();
        var cts = new CancellationTokenSource();
        _decodeCts = cts;

        int targetW = _width;
        int targetH = _height;

        DecodedImage? decoded = await Task.Run(() =>
        {
            using var ms = new MemoryStream(imageBytes);
            return DecodeStreamForScreen(ms, targetW, targetH, cts.Token);
        }, cts.Token);

        await PresentDecodedAsync(decoded, transition, fitMode, blurBg, onTransitionCompleted, cts);
    }

    private async Task PresentDecodedAsync(
        DecodedImage? decoded,
        TransitionSpec? transition,
        FitMode fitMode,
        bool blurBg,
        Action? onTransitionCompleted,
        CancellationTokenSource cts)
    {
        if (decoded == null || cts.IsCancellationRequested || _disposed)
        {
            onTransitionCompleted?.Invoke();
            return;
        }

        await _dispatcher.InvokeAsync(() =>
        {
            if (_disposed || cts.IsCancellationRequested) return;

            StopAnimLoop();
            ClearGifFrames();
            _previousBitmap?.Dispose();
            _previousBitmap = _currentBitmap;
            _currentBitmap = CreateD2DBitmap(decoded);
            _fitMode = fitMode;
            _blurBg = blurBg;

            if (transition == null)
            {
                _activeTransition = null;
                _onTransitionCompleted = null;
                RenderStaticFrame();
                onTransitionCompleted?.Invoke();
            }
            else
            {
                _activeTransition = transition;
                _onTransitionCompleted = onTransitionCompleted;
                _animWatch.Restart();
                RenderFrame(0.0);
                StartAnimLoop();
            }
        });
    }

    public void CompleteTransitionImmediately()
    {
        if (_disposed) return;
        StopAnimLoop();
        _activeTransition = null;
        _onTransitionCompleted = null;
        _previousBitmap?.Dispose();
        _previousBitmap = null;
        RenderStaticFrame();
    }

    private void RenderAnimationTick()
    {
        if (_disposed || _activeTransition == null)
        {
            StopAnimLoop();
            return;
        }

        double rawProgress = _animWatch.Elapsed.TotalMilliseconds / Math.Max(1, _activeTransition.DurationMs);
        if (rawProgress >= 1.0)
        {
            StopAnimLoop();
            var callback = _onTransitionCompleted;
            _activeTransition = null;
            _onTransitionCompleted = null;
            _previousBitmap?.Dispose();
            _previousBitmap = null;
            RenderStaticFrame();
            callback?.Invoke();
            return;
        }

        RenderFrame(rawProgress);
    }

    private void RenderStaticFrame()
    {
        if (_disposed || _d2dContext == null || _swapChain == null) return;

        _d2dContext.BeginDraw();
        _d2dContext.Clear(new Color4(0.04f, 0.04f, 0.05f, 1.0f));
        if (_currentBitmap != null)
        {
            DrawFittedBitmap(_currentBitmap, _fitMode, _blurBg, 1.0f);
        }
        _d2dContext.EndDraw();
        _swapChain.Present(1, PresentFlags.None);
    }

    private void RenderFrame(double rawProgress)
    {
        if (_disposed || _d2dContext == null || _swapChain == null || _activeTransition == null) return;

        var spec = _activeTransition;
        bool reverse = spec.ReverseDirection && _previousBitmap != null;
        var baseBmp = reverse ? _currentBitmap : _previousBitmap;
        var revealBmp = reverse ? _previousBitmap : _currentBitmap;
        double progress = reverse ? 1.0 - rawProgress : rawProgress;

        _d2dContext.BeginDraw();
        _d2dContext.Clear(new Color4(0.04f, 0.04f, 0.05f, 1.0f));

        if (baseBmp != null && spec.Kind is not TransitionKind.Camera3D)
            DrawFittedBitmap(baseBmp, _fitMode, _blurBg, 1.0f);

        if (revealBmp != null)
        {
            // Evaluate the easing curve on forward time [0..1] BEFORE inverting for
            // ReverseDirection; otherwise EaseOut becomes EaseIn (stalls at start, snaps at end).
            double easedForward = CubicBezierEasing.Evaluate(spec.Easing, rawProgress);
            double eased = reverse ? 1.0 - easedForward : easedForward;

            // Snap geometry reveals to fully-open for the final ~1.5% of the transition.
            // Without this, the last animating frame can show a partially-open slat
            // (thin dark gap) and then jump to the complete image — a visible "flash".
            bool geometryFullyOpen = !reverse && rawProgress >= 0.985 &&
                spec.Kind is TransitionKind.RectReveal or TransitionKind.EllipseReveal or TransitionKind.GridReveal
                    or TransitionKind.DepthZoom or TransitionKind.Camera3D or TransitionKind.Louver3D
                    or TransitionKind.RadialWipe or TransitionKind.BlurDissolve or TransitionKind.StaggeredSlide
                    or TransitionKind.ShaderFx or TransitionKind.Shatter;

            if (geometryFullyOpen)
            {
                DrawFittedBitmap(revealBmp, _fitMode, _blurBg, 1.0f);
            }
            else switch (spec.Kind)
            {
                case TransitionKind.Opacity:
                    DrawFittedBitmap(revealBmp, _fitMode, _blurBg, (float)Math.Clamp(eased, 0, 1));
                    break;
                case TransitionKind.RectReveal:
                    using (var geo = BuildRectShapesGeometry(spec.Shapes, eased, EasingCurve.Linear))
                        DrawBitmapClippedToGeometry(revealBmp, geo);
                    break;
                case TransitionKind.EllipseReveal:
                    using (var geo = BuildEllipseShapesGeometry(spec.Shapes, eased, EasingCurve.Linear))
                        DrawBitmapClippedToGeometry(revealBmp, geo);
                    break;
                case TransitionKind.GridReveal:
                    using (var geo = BuildGridGeometry(spec, eased, applyLocalEasing: false))
                        DrawBitmapClippedToGeometry(revealBmp, geo);
                    break;
                // ---- tr40-tr55: real effects via DrawBitmap src/dest rects (no Transform/Layer) ----
                case TransitionKind.DepthZoom:
                    DrawDepthZoom(baseBmp, revealBmp, spec, progress, rawProgress);
                    break;
                case TransitionKind.Camera3D:
                    DrawCamera3D(baseBmp, revealBmp, spec, progress, rawProgress);
                    break;
                case TransitionKind.Louver3D:
                    DrawLouver3D(baseBmp, revealBmp, spec, progress, rawProgress);
                    break;
                case TransitionKind.RadialWipe:
                    DrawRadialWipe(baseBmp, revealBmp, spec, progress, rawProgress);
                    break;
                case TransitionKind.BlurDissolve:
                    DrawBlurDissolveSimple(baseBmp, revealBmp, spec, progress);
                    break;
                case TransitionKind.StaggeredSlide:
                    DrawStaggeredSlide(baseBmp, revealBmp, spec, progress, rawProgress);
                    break;
                case TransitionKind.ShaderFx:
                    DrawShaderFx(baseBmp, revealBmp, spec, progress, rawProgress);
                    break;
                case TransitionKind.Shatter:
                    DrawShatter(baseBmp, revealBmp, spec, progress, rawProgress);
                    break;
            }
        }

        _d2dContext.EndDraw();
        _swapChain.Present(1, PresentFlags.None);
    }

    // ===== tr40-tr55 real effects: pure DrawBitmap(srcRect -> destRect), no Transform/Layer =====

    private static float Ease(float t) => t < 0.5f ? 4f * t * t * t : 1f - (float)Math.Pow(-2f * t + 2f, 3) / 2f;

    // Draw a source rectangle of the bitmap into a destination rectangle on screen.
    private void DrawSlice(ID2D1Bitmap1 bmp, Rect src, Rect dst, float opacity)
    {
        if (_d2dContext == null || dst.Width <= 0 || dst.Height <= 0 || src.Width <= 0 || src.Height <= 0) return;
        // Linear is enough for rect slices and far cheaper than Cubic on 4K — avoids
        // starving the render-priority fade/hover timers on the UI thread.
        _d2dContext.DrawBitmap(bmp, dst, opacity, D2D.InterpolationMode.Linear, src, null);
    }

    // Compute the cover mapping (source rect -> on-screen dest rect) for a bitmap.
    private (Rect Src, Rect Dest) CoverMap(ID2D1Bitmap1 bmp)
    {
        var sz = bmp.Size;
        float scale = Math.Max((float)_width / sz.Width, (float)_height / sz.Height);
        float w = sz.Width * scale, h = sz.Height * scale;
        var dest = new Rect((_width - w) * 0.5f, (_height - h) * 0.5f, w, h);
        return (new Rect(0, 0, sz.Width, sz.Height), dest);
    }

    /// <summary>tr40-42, tr59, tr62: depth zoom / parallax / film push / elastic focus.</summary>
    private void DrawDepthZoom(ID2D1Bitmap1? baseBmp, ID2D1Bitmap1 bmp, TransitionSpec spec, double progress, double raw)
    {
        if (_d2dContext == null) return;
        float e = (float)Math.Clamp(CubicBezierEasing.Evaluate(spec.Easing, progress), 0.0, 1.0);
        var (src, dest) = CoverMap(bmp);

        if (spec.Variant == TransitionVariant.FilmPush)
        {
            var (vx, vy) = GetDirectionVector(spec.Direction);
            if (baseBmp != null)
            {
                var (bSrc, bDest) = CoverMap(baseBmp);
                float bx = bDest.X + vx * e * _width;
                float by = bDest.Y + vy * e * _height;
                DrawSlice(baseBmp, bSrc, new Rect(bx, by, bDest.Width, bDest.Height), 1f);
            }
            float dx = dest.X - vx * (1f - e) * _width;
            float dy = dest.Y - vy * (1f - e) * _height;
            DrawSlice(bmp, src, new Rect(dx, dy, dest.Width, dest.Height), 1f);
            return;
        }

        if (spec.Variant == TransitionVariant.ParallaxPush)
        {
            int dir4 = spec.Direction % 4; // 0=L->R, 1=R->L, 2=T->B, 3=B->T
            float sign = (dir4 == 0 || dir4 == 2) ? 1f : -1f;
            bool horiz = dir4 < 2;
            if (baseBmp != null)
            {
                var (bSrc, bDest) = CoverMap(baseBmp);
                float bOffX = horiz ? sign * e * _width * 0.35f : 0f;
                float bOffY = horiz ? 0f : sign * e * _height * 0.35f;
                DrawSlice(baseBmp, bSrc, new Rect(bDest.X + bOffX, bDest.Y + bOffY, bDest.Width, bDest.Height), 1f - e * 0.3f);
            }
            int n = Math.Clamp(spec.SlatCount, 6, 18);
            for (int i = 0; i < n; i++)
            {
                float st = (float)(0.42 * i / Math.Max(1, n - 1));
                float t = (float)Math.Clamp((e - st) / 0.58f, 0, 1);
                if (t <= 0) continue;
                if (horiz)
                {
                    float sh = src.Height / n, dh = dest.Height / n;
                    float sy = i * sh, dy = dest.Y + i * dh;
                    float slide = -sign * (1f - t) * _width;
                    DrawSlice(bmp, new Rect(src.X, sy, src.Width, sh),
                              new Rect(dest.X + slide, dy, dest.Width, dh + 0.5f), 1f);
                }
                else
                {
                    float sw = src.Width / n, dw = dest.Width / n;
                    float sx = i * sw, dx = dest.X + i * dw;
                    float slide = -sign * (1f - t) * _height;
                    DrawSlice(bmp, new Rect(sx, src.Y, sw, src.Height),
                              new Rect(dx, dest.Y + slide, dw + 0.5f, dest.Height), 1f);
                }
            }
            return;
        }

        if (spec.Variant == TransitionVariant.ElasticFocus)
        {
            // Subtle overshoot curve modulated by easing progress e
            float s = e < 0.7f
                ? 0.90f + 0.135f * (e / 0.7f)
                : 1.035f - 0.035f * ((e - 0.7f) / 0.3f);
            float w = dest.Width * s, h = dest.Height * s;
            DrawSlice(bmp, src, new Rect(_width / 2f - w / 2f, _height / 2f - h / 2f, w, h), e);
            return;
        }

        // Zoom in: dest grows from 1.24x down to 1x. Zoom out: grows from 0.84x to 1x.
        float from = spec.Variant == TransitionVariant.ZoomOut ? 0.84f : 1.24f;
        float sc = from + (1f - from) * e;
        float zw = dest.Width * sc, zh = dest.Height * sc;
        DrawSlice(bmp, src, new Rect(_width / 2f - zw / 2f, _height / 2f - zh / 2f, zw, zh), e);
    }

    /// <summary>tr43-44: 3D flip / cube — first half shrinks outgoing card, second half reveals incoming card.</summary>
    private void DrawCamera3D(ID2D1Bitmap1? baseBmp, ID2D1Bitmap1 bmp, TransitionSpec spec, double progress, double raw)
    {
        float e = (float)Math.Clamp(CubicBezierEasing.Evaluate(spec.Easing, progress), 0.0, 1.0);
        bool horiz = spec.HorizontalAxis;

        if (spec.Variant == TransitionVariant.Flip)
        {
            if (e < 0.5f)
            {
                if (baseBmp == null) return;
                var (bSrc, bDest) = CoverMap(baseBmp);
                float persp = Math.Max(0.005f, (float)Math.Cos(e * Math.PI));
                float shade = 1f - e * 0.4f;
                if (horiz)
                {
                    float dw = bDest.Width * persp;
                    DrawSlice(baseBmp, bSrc, new Rect(bDest.X + (bDest.Width - dw) / 2f, bDest.Y, dw, bDest.Height), shade);
                }
                else
                {
                    float dh = bDest.Height * persp;
                    DrawSlice(baseBmp, bSrc, new Rect(bDest.X, bDest.Y + (bDest.Height - dh) / 2f, bDest.Width, dh), shade);
                }
            }
            else
            {
                var (src, dest) = CoverMap(bmp);
                float persp = Math.Max(0.005f, (float)Math.Abs(Math.Cos(e * Math.PI)));
                float shade = 0.6f + (e - 0.5f) * 0.8f;
                if (horiz)
                {
                    float dw = dest.Width * persp;
                    DrawSlice(bmp, src, new Rect(dest.X + (dest.Width - dw) / 2f, dest.Y, dw, dest.Height), shade);
                }
                else
                {
                    float dh = dest.Height * persp;
                    DrawSlice(bmp, src, new Rect(dest.X, dest.Y + (dest.Height - dh) / 2f, dest.Width, dh), shade);
                }
            }
            return;
        }

        // Cube: 4 cardinal directions (L->R, R->L, T->B, B->T)
        var (nSrc, nDest) = CoverMap(bmp);
        int cdir = spec.Direction % 4;
        if (cdir == 0 || cdir == 1)
        {
            float split = _width * e;
            bool fromLeft = cdir == 0;
            if (baseBmp != null && split < _width - 1f)
            {
                var (bSrc, _) = CoverMap(baseBmp);
                float bx = fromLeft ? split : 0f;
                DrawSlice(baseBmp, bSrc, new Rect(bx, 0, Math.Max(1f, _width - split), _height), 1f - e * 0.35f);
            }
            if (split > 1f)
            {
                float nx = fromLeft ? 0f : _width - split;
                DrawSlice(bmp, nSrc, new Rect(nx, nDest.Y, split, nDest.Height), 0.65f + e * 0.35f);
            }
        }
        else
        {
            float split = _height * e;
            bool fromTop = cdir == 2;
            if (baseBmp != null && split < _height - 1f)
            {
                var (bSrc, _) = CoverMap(baseBmp);
                float by = fromTop ? split : 0f;
                DrawSlice(baseBmp, bSrc, new Rect(0, by, _width, Math.Max(1f, _height - split)), 1f - e * 0.35f);
            }
            if (split > 1f)
            {
                float ny = fromTop ? 0f : _height - split;
                DrawSlice(bmp, nSrc, new Rect(nDest.X, ny, nDest.Width, split), 0.65f + e * 0.35f);
            }
        }
    }

    /// <summary>tr45: 3D louvers — slats flip with a height/width pulse, staggered.</summary>
    private void DrawLouver3D(ID2D1Bitmap1? baseBmp, ID2D1Bitmap1 bmp, TransitionSpec spec, double progress, double raw)
    {
        var (src, dest) = CoverMap(bmp);
        float e = (float)CubicBezierEasing.Evaluate(spec.Easing, progress);
        int n = Math.Clamp(spec.SlatCount, 6, 20);
        bool horiz = spec.HorizontalAxis;
        for (int i = 0; i < n; i++)
        {
            float st = (float)(spec.Spread * i / Math.Max(1, n - 1));
            float t = (float)Math.Clamp((e - st) / (float)spec.Span, 0, 1);
            if (t <= 0) continue;
            float pulse = t;
            if (horiz)
            {
                float sh = src.Height / n, dh = dest.Height / n;
                float dh2 = dh * Math.Max(0.02f, pulse);
                DrawSlice(bmp, new Rect(src.X, src.Y + i * sh, src.Width, sh),
                          new Rect(dest.X, dest.Y + i * dh + (dh - dh2) / 2f, dest.Width, dh2), 1f);
            }
            else
            {
                float sw = src.Width / n, dw = dest.Width / n;
                float dw2 = dw * Math.Max(0.02f, pulse);
                DrawSlice(bmp, new Rect(src.X + i * sw, src.Y, sw, src.Height),
                          new Rect(dest.X + i * dw + (dw - dw2) / 2f, dest.Y, dw2, dest.Height), 1f);
            }
        }
    }

    private (float Ox, float Oy, float MaxR) GetOriginAndMaxRadius(int originIndex)
    {
        var (nx, ny) = (originIndex % 9) switch
        {
            1 => (0.5f, 0.0f),   // Top edge
            2 => (0.5f, 1.0f),   // Bottom edge
            3 => (0.0f, 0.5f),   // Left edge
            4 => (1.0f, 0.5f),   // Right edge
            5 => (0.0f, 0.0f),   // Top-Left
            6 => (1.0f, 0.0f),   // Top-Right
            7 => (0.0f, 1.0f),   // Bottom-Left
            8 => (1.0f, 1.0f),   // Bottom-Right
            _ => (0.5f, 0.5f)    // Center
        };
        float ox = _width * nx, oy = _height * ny;
        float d1 = MathF.Sqrt(ox * ox + oy * oy);
        float d2 = MathF.Sqrt((_width - ox) * (_width - ox) + oy * oy);
        float d3 = MathF.Sqrt(ox * ox + (_height - oy) * (_height - oy));
        float d4 = MathF.Sqrt((_width - ox) * (_width - ox) + (_height - oy) * (_height - oy));
        return (ox, oy, MathF.Max(MathF.Max(d1, d2), MathF.Max(d3, d4)) + 8f);
    }

    private static (float Vx, float Vy) GetDirectionVector(int direction) => (direction % 8) switch
    {
        0 => (1f, 0f),    // Left -> Right
        1 => (-1f, 0f),   // Right -> Left
        2 => (0f, 1f),    // Top -> Bottom
        3 => (0f, -1f),   // Bottom -> Top
        4 => (1f, 1f),    // TL -> BR
        5 => (-1f, 1f),   // TR -> BL
        6 => (1f, -1f),   // BL -> TR
        _ => (-1f, -1f)   // BR -> TL
    };

    /// <summary>tr46-49, tr57-58, tr61, tr63: true vector geometry wipes & radial reveals (9 origins + 8 directions).</summary>
    private void DrawRadialWipe(ID2D1Bitmap1? baseBmp, ID2D1Bitmap1 bmp, TransitionSpec spec, double progress, double raw)
    {
        if (_d2dFactory == null) return;
        float e = (float)Math.Clamp(CubicBezierEasing.Evaluate(spec.Easing, progress), 0.0, 1.0);
        if (e <= 0.001f) return;

        var (cx, cy, maxR) = GetOriginAndMaxRadius(spec.OriginIndex);

        if (spec.Variant == TransitionVariant.Iris)
        {
            float r = maxR * e;
            using var geo = _d2dFactory.CreateEllipseGeometry(new Ellipse(new Vector2(cx, cy), r, r));
            DrawBitmapClippedToGeometry(bmp, geo);
            return;
        }

        if (spec.Variant == TransitionVariant.Star)
        {
            int points = 10;
            float outerR = maxR * e;
            float innerR = outerR * (0.45f + 0.55f * e * e);
            float rot = (spec.Direction * 0.4f) + e * (spec.Direction % 2 == 0 ? 0.6f : -0.6f);
            using var path = _d2dFactory.CreatePathGeometry();
            using (var sink = path.Open())
            {
                for (int i = 0; i < points; i++)
                {
                    float ang = rot + (float)(i * Math.PI * 2.0 / points) - MathF.PI / 2f;
                    float rad = (i % 2 == 0) ? outerR : innerR;
                    var pt = new Vector2(cx + MathF.Cos(ang) * rad, cy + MathF.Sin(ang) * rad);
                    if (i == 0) sink.BeginFigure(pt, FigureBegin.Filled);
                    else sink.AddLine(pt);
                }
                sink.EndFigure(FigureEnd.Closed);
                sink.Close();
            }
            DrawBitmapClippedToGeometry(bmp, path);
            return;
        }

        if (spec.Variant == TransitionVariant.Diamond)
        {
            float rx = maxR * 1.45f * e;
            using var path = _d2dFactory.CreatePathGeometry();
            using (var sink = path.Open())
            {
                sink.BeginFigure(new Vector2(cx, cy - rx), FigureBegin.Filled);
                sink.AddLine(new Vector2(cx + rx, cy));
                sink.AddLine(new Vector2(cx, cy + rx));
                sink.AddLine(new Vector2(cx - rx, cy));
                sink.EndFigure(FigureEnd.Closed);
                sink.Close();
            }
            DrawBitmapClippedToGeometry(bmp, path);
            return;
        }

        if (spec.Variant == TransitionVariant.DiagonalWipe)
        {
            float span = (_width + _height) * e;
            int corner = spec.Direction % 4;
            using var path = _d2dFactory.CreatePathGeometry();
            using (var sink = path.Open())
            {
                switch (corner)
                {
                    case 1: // TR -> BL
                        sink.BeginFigure(new Vector2(_width, 0), FigureBegin.Filled);
                        sink.AddLine(new Vector2(_width - span, 0));
                        sink.AddLine(new Vector2(_width, span));
                        break;
                    case 2: // BL -> TR
                        sink.BeginFigure(new Vector2(0, _height), FigureBegin.Filled);
                        sink.AddLine(new Vector2(0, _height - span));
                        sink.AddLine(new Vector2(span, _height));
                        break;
                    case 3: // BR -> TL
                        sink.BeginFigure(new Vector2(_width, _height), FigureBegin.Filled);
                        sink.AddLine(new Vector2(_width - span, _height));
                        sink.AddLine(new Vector2(_width, _height - span));
                        break;
                    default: // TL -> BR
                        sink.BeginFigure(new Vector2(0, 0), FigureBegin.Filled);
                        sink.AddLine(new Vector2(span, 0));
                        sink.AddLine(new Vector2(0, span));
                        break;
                }
                sink.EndFigure(FigureEnd.Closed);
                sink.Close();
            }
            DrawBitmapClippedToGeometry(bmp, path);
            return;
        }

        if (spec.Variant == TransitionVariant.CrossReveal)
        {
            float scx = _width * 0.5f, scy = _height * 0.5f;
            float halfW = scx * e, halfH = scy * e;
            using var g1 = _d2dFactory.CreateRectangleGeometry(new Rect(scx - halfW, 0, halfW * 2f, _height));
            using var g2 = _d2dFactory.CreateRectangleGeometry(new Rect(0, scy - halfH, _width, halfH * 2f));
            using var group = _d2dFactory.CreateGeometryGroup(D2D.FillMode.Winding, new ID2D1Geometry[] { g1, g2 });
            DrawBitmapClippedToGeometry(bmp, group);
            return;
        }

        if (spec.Variant == TransitionVariant.CinemaCurtain)
        {
            bool horiz = (spec.Direction % 2) == 0;
            if (horiz)
            {
                float hh = _height * 0.5f * e;
                using var geo = _d2dFactory.CreateRectangleGeometry(new Rect(0, _height * 0.5f - hh, _width, hh * 2f));
                DrawBitmapClippedToGeometry(bmp, geo);
            }
            else
            {
                float hw = _width * 0.5f * e;
                using var geo = _d2dFactory.CreateRectangleGeometry(new Rect(_width * 0.5f - hw, 0, hw * 2f, _height));
                DrawBitmapClippedToGeometry(bmp, geo);
            }
            return;
        }

        if (spec.Variant == TransitionVariant.Pinwheel)
        {
            int blades = 4;
            float dirSign = (spec.Direction % 2 == 0) ? 1f : -1f;
            float baseRot = spec.Direction * (MathF.PI / 4f);
            float sweep = (MathF.PI * 2f / blades) * e * dirSign;
            var geos = new List<ID2D1Geometry>(blades);
            for (int b = 0; b < blades; b++)
            {
                float a0 = baseRot + b * (MathF.PI * 2f / blades);
                float a1 = a0 + sweep;
                geos.Add(CreateSectorGeometry(cx, cy, maxR, a0, a1));
            }
            using var group = _d2dFactory.CreateGeometryGroup(D2D.FillMode.Winding, geos.ToArray());
            foreach (var g in geos) g.Dispose();
            DrawBitmapClippedToGeometry(bmp, group);
            return;
        }

        // Sweep (tr46): 360° radar wedge from random start angle & origin (center or 8 edges/corners)
        float startAngle = -MathF.PI / 2f + spec.Direction * (MathF.PI / 4f);
        float sweepDir = (spec.Direction % 2 == 0) ? 1f : -1f;
        float endAngle = startAngle + MathF.PI * 2f * e * sweepDir;
        using var wedge = CreateSectorGeometry(cx, cy, maxR, startAngle, endAngle);
        DrawBitmapClippedToGeometry(bmp, wedge);
    }

    private ID2D1PathGeometry CreateSectorGeometry(float cx, float cy, float radius, float startRad, float endRad)
    {
        var path = _d2dFactory!.CreatePathGeometry();
        using var sink = path.Open();
        sink.BeginFigure(new Vector2(cx, cy), FigureBegin.Filled);
        int steps = Math.Max(4, (int)Math.Ceiling(Math.Abs(endRad - startRad) / (MathF.PI / 18f)));
        for (int i = 0; i <= steps; i++)
        {
            float a = startRad + (endRad - startRad) * (i / (float)steps);
            sink.AddLine(new Vector2(cx + MathF.Cos(a) * radius, cy + MathF.Sin(a) * radius));
        }
        sink.EndFigure(FigureEnd.Closed);
        sink.Close();
        return path;
    }

    /// <summary>tr50: optical focus-pull dissolve — incoming image settles from slight zoom-blur pull.</summary>
    private void DrawBlurDissolveSimple(ID2D1Bitmap1? baseBmp, ID2D1Bitmap1 bmp, TransitionSpec spec, double progress)
    {
        float e = (float)Math.Clamp(CubicBezierEasing.Evaluate(spec.Easing, progress), 0.0, 1.0);
        var (src, dest) = CoverMap(bmp);
        float pull = 1.06f - 0.06f * e;
        float w = dest.Width * pull, h = dest.Height * pull;
        DrawSlice(bmp, src, new Rect(_width / 2f - w / 2f, _height / 2f - h / 2f, w, h), e);
    }

    /// <summary>tr51, tr56, tr60: staggered slats / center split / wave curtain.</summary>
    private void DrawStaggeredSlide(ID2D1Bitmap1? baseBmp, ID2D1Bitmap1 bmp, TransitionSpec spec, double progress, double raw)
    {
        var (src, dest) = CoverMap(bmp);
        float e = (float)Math.Clamp(CubicBezierEasing.Evaluate(spec.Easing, progress), 0.0, 1.0);

        if (spec.Variant == TransitionVariant.CenterSplit)
        {
            bool horizSplit = spec.HorizontalAxis;
            if (horizSplit)
            {
                float hw = dest.Width * 0.5f, sw = src.Width * 0.5f;
                float off = (1f - e) * _width * 0.5f;
                DrawSlice(bmp, new Rect(src.X, src.Y, sw, src.Height), new Rect(dest.X - off, dest.Y, hw + 0.5f, dest.Height), 1f);
                DrawSlice(bmp, new Rect(src.X + sw, src.Y, sw, src.Height), new Rect(dest.X + hw + off, dest.Y, hw + 0.5f, dest.Height), 1f);
            }
            else
            {
                float hh = dest.Height * 0.5f, sh = src.Height * 0.5f;
                float off = (1f - e) * _height * 0.5f;
                DrawSlice(bmp, new Rect(src.X, src.Y, src.Width, sh), new Rect(dest.X, dest.Y - off, dest.Width, hh + 0.5f), 1f);
                DrawSlice(bmp, new Rect(src.X, src.Y + sh, src.Width, sh), new Rect(dest.X, dest.Y + hh + off, dest.Width, hh + 0.5f), 1f);
            }
            return;
        }

        int n = spec.Variant == TransitionVariant.WaveCurtain ? 16 : Math.Clamp(spec.SlatCount, 6, 20);
        bool horiz = spec.HorizontalAxis;
        for (int i = 0; i < n; i++)
        {
            float st = spec.Variant == TransitionVariant.WaveCurtain
                ? (float)(0.40 * (0.5 + 0.5 * Math.Sin(i * Math.PI / Math.Max(1, n - 1))))
                : (float)(spec.Spread * i / Math.Max(1, n - 1));
            float span = spec.Variant == TransitionVariant.WaveCurtain ? 0.60f : (float)spec.Span;
            float t = (float)Math.Clamp((e - st) / span, 0, 1);
            if (t <= 0) continue;
            int dir = spec.Variant == TransitionVariant.WaveCurtain ? 1 : ((i % 2 == 0) ? 1 : -1);
            if (horiz)
            {
                float sh = src.Height / n, dh = dest.Height / n;
                float off = dir * (1f - t) * _width;
                DrawSlice(bmp, new Rect(src.X, src.Y + i * sh, src.Width, sh),
                          new Rect(dest.X + off, dest.Y + i * dh, dest.Width, dh + 0.5f), 1f);
            }
            else
            {
                float sw = src.Width / n, dw = dest.Width / n;
                float off = dir * (1f - t) * _height;
                DrawSlice(bmp, new Rect(src.X + i * sw, src.Y, sw, src.Height),
                          new Rect(dest.X + i * dw, dest.Y + off, dw + 0.5f, dest.Height), 1f);
            }
        }
    }

    /// <summary>tr52-54: shader-look — ripple rings / swirl bands / glitch strips via slices.</summary>
    private void DrawShaderFx(ID2D1Bitmap1? baseBmp, ID2D1Bitmap1 bmp, TransitionSpec spec, double progress, double raw)
    {
        var (src, dest) = CoverMap(bmp);
        float e = (float)CubicBezierEasing.Evaluate(spec.Easing, progress);

        if (spec.Variant == TransitionVariant.Glitch)
        {
            var rng = new Random(spec.Seed);
            int bands = Math.Clamp(spec.SlatCount, 8, 24);
            float sh = src.Height / bands, dh = dest.Height / bands;
            for (int i = 0; i < bands; i++)
            {
                float off = ((float)rng.NextDouble() - 0.5f) * dest.Width * 0.3f * (1f - e);
                DrawSlice(bmp, new Rect(src.X, src.Y + i * sh, src.Width, sh),
                          new Rect(dest.X + off, dest.Y + i * dh, dest.Width, dh), Math.Clamp(e, 0, 1));
            }
            return;
        }
        if (spec.Variant == TransitionVariant.Swirl)
        {
            // Horizontal bands shift progressively then settle — swirl illusion.
            int bands = Math.Clamp(spec.GridRows, 8, 20);
            float sh = src.Height / bands, dh = dest.Height / bands;
            for (int i = 0; i < bands; i++)
            {
                float phase = i / (float)bands;
                float off = (float)Math.Sin(phase * Math.PI * 2 + e * Math.PI) * dest.Width * 0.12f * (1f - e);
                DrawSlice(bmp, new Rect(src.X, src.Y + i * sh, src.Width, sh),
                          new Rect(dest.X + off, dest.Y + i * dh, dest.Width, dh), Math.Clamp(e, 0, 1));
            }
            return;
        }
        // Ripple (tr52): circular ripple expansion from random center/edge/corner origin
        if (_d2dFactory == null) return;
        var (cx, cy, maxR) = GetOriginAndMaxRadius(spec.OriginIndex);
        float pulseR = maxR * Math.Clamp(e + 0.03f * MathF.Sin(e * MathF.PI * 5f) * (1f - e), 0f, 1.05f);
        if (pulseR > 1f)
        {
            using var geo = _d2dFactory.CreateEllipseGeometry(new Ellipse(new Vector2(cx, cy), pulseR, pulseR));
            DrawBitmapClippedToGeometry(bmp, geo);
        }
    }

    /// <summary>tr55: shatter — grid tiles fly apart from center with staggered offsets.</summary>
    private void DrawShatter(ID2D1Bitmap1? baseBmp, ID2D1Bitmap1 bmp, TransitionSpec spec, double progress, double raw)
    {
        var (src, dest) = CoverMap(bmp);
        float e = (float)CubicBezierEasing.Evaluate(spec.Easing, progress);
        int rows = Math.Clamp(spec.GridRows, 5, 14), cols = Math.Clamp(spec.GridCols, 5, 16);
        var rng = new Random(spec.Seed);
        float sw = src.Width / cols, sh = src.Height / rows, dw = dest.Width / cols, dh = dest.Height / rows;
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                float st = (float)rng.NextDouble() * 0.35f;
                float t = (float)Math.Clamp((e - st) / 0.65f, 0, 1);
                if (t <= 0) continue;
                float cx = (c + 0.5f) / cols - 0.5f, cy = (r + 0.5f) / rows - 0.5f;
                // Tiles converge from scattered positions into place (fly-in assembly).
                float ox = -cx * dest.Width * 0.35f * (1f - t);
                float oy = -cy * dest.Height * 0.35f * (1f - t);
                DrawSlice(bmp, new Rect(src.X + c * sw, src.Y + r * sh, sw + 0.5f, sh + 0.5f),
                          new Rect(dest.X + c * dw + ox, dest.Y + r * dh + oy, dw + 0.5f, dh + 0.5f),
                          Math.Clamp(t, 0, 1));
            }
        }
    }

    private void DrawBitmapClippedToGeometry(ID2D1Bitmap1 bitmap, ID2D1Geometry? clipGeometry)
    {
        if (clipGeometry == null || _d2dContext == null) return;

        using var layer = _d2dContext.CreateLayer();
        var lp = new LayerParameters1
        {
            ContentBounds = new Rect(0, 0, _width, _height),
            GeometricMask = clipGeometry,
            MaskAntialiasMode = AntialiasMode.PerPrimitive,
            MaskTransform = Matrix3x2.Identity,
            Opacity = 1.0f,
            LayerOptions = LayerOptions1.None
        };
        _d2dContext.PushLayer(lp, layer);
        DrawFittedBitmap(bitmap, _fitMode, _blurBg, 1.0f);
        _d2dContext.PopLayer();
    }

    private ID2D1Geometry? BuildRectShapesGeometry(List<ShapeKeyframes> shapes, double rawProgress, EasingCurve easing)
    {
        if (shapes.Count == 0 || _d2dFactory == null) return null;

        var geos = new List<ID2D1Geometry>(shapes.Count);
        foreach (var s in shapes)
        {
            double localT = Math.Clamp((rawProgress - s.Sp) / Math.Max(0.0001, s.Ep - s.Sp), 0.0, 1.0);
            double e = CubicBezierEasing.Evaluate(easing, localT);

            float x = (float)((s.StartX + (s.EndX - s.StartX) * e) * _width);
            float y = (float)((s.StartY + (s.EndY - s.StartY) * e) * _height);
            float w = (float)Math.Max(0, (s.StartW + (s.EndW - s.StartW) * e) * _width);
            float h = (float)Math.Max(0, (s.StartH + (s.EndH - s.StartH) * e) * _height);

            if (w > 0.1f && h > 0.1f)
            {
                geos.Add(_d2dFactory.CreateRectangleGeometry(new Rect(x, y, w, h)));
            }
        }

        if (geos.Count == 0) return null;
        if (geos.Count == 1) return geos[0];

        var group = _d2dFactory.CreateGeometryGroup(D2D.FillMode.Winding, geos.ToArray());
        foreach (var g in geos) g.Dispose();
        return group;
    }

    private ID2D1Geometry? BuildEllipseShapesGeometry(List<ShapeKeyframes> shapes, double rawProgress, EasingCurve easing)
    {
        if (shapes.Count == 0 || _d2dFactory == null) return null;

        var geos = new List<ID2D1Geometry>(shapes.Count);
        foreach (var s in shapes)
        {
            double localT = Math.Clamp((rawProgress - s.Sp) / Math.Max(0.0001, s.Ep - s.Sp), 0.0, 1.0);
            double e = CubicBezierEasing.Evaluate(easing, localT);

            float x = (float)((s.StartX + (s.EndX - s.StartX) * e) * _width);
            float y = (float)((s.StartY + (s.EndY - s.StartY) * e) * _height);
            float w = (float)Math.Max(0, (s.StartW + (s.EndW - s.StartW) * e) * _width);
            float h = (float)Math.Max(0, (s.StartH + (s.EndH - s.StartH) * e) * _height);

            float rx = w * 0.5f;
            float ry = h * 0.5f;
            if (rx > 0.1f && ry > 0.1f)
            {
                geos.Add(_d2dFactory.CreateEllipseGeometry(new Ellipse(new Vector2(x + rx, y + ry), rx, ry)));
            }
        }

        if (geos.Count == 0) return null;
        if (geos.Count == 1) return geos[0];

        var group = _d2dFactory.CreateGeometryGroup(D2D.FillMode.Winding, geos.ToArray());
        foreach (var g in geos) g.Dispose();
        return group;
    }

    private ID2D1Geometry? BuildGridGeometry(TransitionSpec spec, double rawProgress, bool applyLocalEasing = true)
    {
        if (spec.OrderMatrix == null || _d2dFactory == null) return null;

        int rows = spec.GridRows;
        int cols = spec.GridCols;
        int minOrder = int.MaxValue, maxOrder = int.MinValue;
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                int v = spec.OrderMatrix[r, c];
                if (v < minOrder) minOrder = v;
                if (v > maxOrder) maxOrder = v;
            }
        }

        double range = Math.Max(1, maxOrder - minOrder);
        double stagger = Math.Max(spec.StaggerFactor, range * 0.22);
        double timePerVal = 1.0 / (range + stagger);
        double timePerRect = timePerVal * stagger;

        float cellW = (float)_width / cols;
        float cellH = (float)_height / rows;
        var geos = new List<ID2D1Geometry>(rows * cols);

        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                int rr = spec.MirrorY ? (rows - 1 - r) : r;
                int cc = spec.MirrorX ? (cols - 1 - c) : c;
                int order = spec.OrderMatrix[rr, cc];

                double st = (order - minOrder) * timePerVal;
                double et = st + timePerRect;
                double localT = Math.Clamp((rawProgress - st) / Math.Max(0.0001, et - st), 0.0, 1.0);
                if (localT <= 0.0) continue;

                double e = applyLocalEasing
                    ? Math.Clamp(CubicBezierEasing.Evaluate(spec.Easing, localT), 0.0, 1.05)
                    : localT;
                float bleedW = cellW + _width * 0.001f;
                float bleedH = cellH + _height * 0.001f;
                float w = (float)(bleedW * e);
                float h = (float)(bleedH * e);
                float cx = c * cellW + cellW * 0.5f;
                float cy = r * cellH + cellH * 0.5f;

                geos.Add(_d2dFactory.CreateRectangleGeometry(new Rect(cx - w * 0.5f, cy - h * 0.5f, w, h)));
            }
        }

        if (geos.Count == 0) return null;
        if (geos.Count == 1) return geos[0];

        var group = _d2dFactory.CreateGeometryGroup(D2D.FillMode.Winding, geos.ToArray());
        foreach (var g in geos) g.Dispose();
        return group;
    }

    private void DrawFittedBitmap(ID2D1Bitmap1 bitmap, FitMode fitMode, bool blurBackground, float opacity)
    {
        if (_d2dContext == null) return;

        var bmpSize = bitmap.Size;
        if (bmpSize.Width <= 0 || bmpSize.Height <= 0) return;

        if (fitMode == FitMode.Contain && blurBackground)
        {
            var bgRect = ComputeCoverRect(bmpSize.Width, bmpSize.Height, _width, _height);
            using var blur = new Vortice.Direct2D1.Effects.GaussianBlur(_d2dContext);
            blur.SetInput(0, bitmap, true);
            blur.StandardDeviation = 18.0f;
            var prevTransform = _d2dContext.Transform;
            _d2dContext.Transform = Matrix3x2.CreateScale(bgRect.Width / bmpSize.Width, bgRect.Height / bmpSize.Height) *
                                    Matrix3x2.CreateTranslation(bgRect.Left, bgRect.Top);
            _d2dContext.DrawImage(blur);
            _d2dContext.Transform = prevTransform;
        }

        var destRect = fitMode switch
        {
            FitMode.Stretch => new Rect(0, 0, _width, _height),
            FitMode.Contain => ComputeContainRect(bmpSize.Width, bmpSize.Height, _width, _height),
            _ => ComputeCoverRect(bmpSize.Width, bmpSize.Height, _width, _height)
        };

        _d2dContext.DrawBitmap(
            bitmap,
            destRect,
            opacity,
            D2D.InterpolationMode.HighQualityCubic,
            new Rect(0, 0, bmpSize.Width, bmpSize.Height),
            null);
    }

    private static Rect ComputeCoverRect(float srcW, float srcH, float dstW, float dstH)
    {
        float scale = Math.Max(dstW / srcW, dstH / srcH);
        float w = srcW * scale;
        float h = srcH * scale;
        return new Rect((dstW - w) * 0.5f, (dstH - h) * 0.5f, w, h);
    }

    private static Rect ComputeContainRect(float srcW, float srcH, float dstW, float dstH)
    {
        float scale = Math.Min(dstW / srcW, dstH / srcH);
        float w = srcW * scale;
        float h = srcH * scale;
        return new Rect((dstW - w) * 0.5f, (dstH - h) * 0.5f, w, h);
    }

    private unsafe ID2D1Bitmap1 CreateD2DBitmap(DecodedImage img)
    {
        var props = new BitmapProperties1(
            new Vortice.DCommon.PixelFormat(DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
            96, 96,
            BitmapOptions.None);
        fixed (byte* ptr = img.Pixels)
        {
            return _d2dContext!.CreateBitmap(new SizeI(img.Width, img.Height), (IntPtr)ptr, (uint)img.Stride, props);
        }
    }

    private static DecodedImage? DecodeImageForScreen(string filePath, int screenW, int screenH, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return DecodeStreamForScreen(fs, screenW, screenH, ct);
        }
        catch
        {
            return null;
        }
    }

    private static DecodedImage? DecodeStreamForScreen(Stream stream, int screenW, int screenH, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return null;

            BitmapSource frame = decoder.Frames[0];
            double scale = Math.Min(1.0, Math.Max((double)screenW / frame.PixelWidth, (double)screenH / frame.PixelHeight));
            if (scale < 0.95)
            {
                var scaled = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
                scaled.Freeze();
                frame = scaled;
            }

            if (frame.Format != PixelFormats.Pbgra32)
            {
                var conv = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
                conv.Freeze();
                frame = conv;
            }

            int w = frame.PixelWidth;
            int h = frame.PixelHeight;
            int stride = w * 4;
            byte[] pixels = new byte[stride * h];
            frame.CopyPixels(pixels, stride, 0);
            return new DecodedImage(w, h, stride, pixels);
        }
        catch
        {
            return null;
        }
    }

    private static List<(DecodedImage Image, int DelayMs)>? DecodeGifFramesForScreen(
        string filePath,
        int screenW,
        int screenH,
        CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = new GifBitmapDecoder(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count <= 1) return null;

            int count = Math.Min(decoder.Frames.Count, 180);
            var list = new List<(DecodedImage, int)>(count);
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                BitmapFrame rawFrame = decoder.Frames[i];
                int delayMs = 100;
                try
                {
                    if (rawFrame.Metadata is BitmapMetadata meta &&
                        meta.GetQuery("/grctlext/Delay") is ushort delayCs && delayCs > 0)
                    {
                        delayMs = delayCs * 10;
                    }
                }
                catch { }

                BitmapSource frame = rawFrame;
                double scale = Math.Min(1.0, Math.Max((double)screenW / frame.PixelWidth, (double)screenH / frame.PixelHeight));
                if (scale < 0.95)
                {
                    var scaled = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
                    scaled.Freeze();
                    frame = scaled;
                }
                if (frame.Format != PixelFormats.Pbgra32)
                {
                    var conv = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
                    conv.Freeze();
                    frame = conv;
                }
                int w = frame.PixelWidth;
                int h = frame.PixelHeight;
                int stride = w * 4;
                byte[] pixels = new byte[stride * h];
                frame.CopyPixels(pixels, stride, 0);
                list.Add((new DecodedImage(w, h, stride, pixels), delayMs));
            }
            return list;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopAnimLoop();
        ClearGifFrames();
        _decodeCts?.Cancel();
        _decodeCts?.Dispose();
        _currentBitmap?.Dispose();
        _previousBitmap?.Dispose();
        _targetBitmap?.Dispose();
        _swapChain?.Dispose();
        _dcompVisual?.Dispose();
        _dcompTarget?.Dispose();
        _dcompDevice?.Dispose();
        _d2dContext?.Dispose();
        _d2dDevice?.Dispose();
        _d2dFactory?.Dispose();
        _dxgiDevice?.Dispose();
        _d3dDevice?.Dispose();
    }

    private sealed record DecodedImage(int Width, int Height, int Stride, byte[] Pixels);
}
