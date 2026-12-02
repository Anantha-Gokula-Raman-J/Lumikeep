using Lumikeep.Core.Engine;
using SkiaSharp;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;

namespace Lumikeep.App.Controls;

/// <summary>
/// The editing canvas: draws the composite (or the original while comparing) on a checkerboard, supports
/// pinch/drag zoom and pan, double-tap to fit, mouse-wheel zoom on Windows, and a rectangle-selection mode
/// that reports a normalized rectangle (used by "Erase object").
/// </summary>
public sealed class PhotoCanvas : SKCanvasView
{
    private SKBitmap? _bitmap;
    private SKBitmap? _compare;
    private float _zoom = 1;
    private SKPoint _pan;
    private readonly Dictionary<long, SKPoint> _touches = new();
    private float _pinchStartDist, _pinchStartZoom;
    private SKPoint _lastSingle;
    private SKPoint? _selStart, _selEnd;
    private bool _selecting;
    private SKRect _imageRect;
    private DateTime _lastTap;

    public bool ShowOriginal { get; set; }
    public bool SelectionMode { get => _selecting; set { _selecting = value; _selStart = _selEnd = null; InvalidateSurface(); } }
    public event EventHandler<Rect>? SelectionCompleted;

    public PhotoCanvas()
    {
        EnableTouchEvents = true;
        IgnorePixelScaling = false;
        Touch += OnTouch;
    }

    public void SetImage(Raster? raster)
    {
        var old = _bitmap;
        _bitmap = raster is null ? null : Codec.ToBitmap(raster);
        old?.Dispose();
        InvalidateSurface();
    }

    public void SetCompareImage(Raster? raster)
    {
        var old = _compare;
        _compare = raster is null ? null : Codec.ToBitmap(raster);
        old?.Dispose();
    }

    public void ZoomBy(float factor)
    {
        _zoom = Math.Clamp(_zoom * factor, 1, 12);
        if (_zoom <= 1.001f) _pan = SKPoint.Empty;
        InvalidateSurface();
    }

    public void Fit()
    {
        _zoom = 1;
        _pan = SKPoint.Empty;
        InvalidateSurface();
    }

    protected override void OnPaintSurface(SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        var info = e.Info;
        canvas.Clear(new SKColor(0x0E, 0x0E, 0x10));
        var bmp = ShowOriginal && _compare is not null ? _compare : _bitmap;
        if (bmp is null) return;

        float pad = 12 * (float)(info.Width / Math.Max(1, Width));
        float availW = info.Width - pad * 2, availH = info.Height - pad * 2;
        float scale = Math.Min(availW / bmp.Width, availH / bmp.Height) * _zoom;
        float w = bmp.Width * scale, h = bmp.Height * scale;
        float x = (info.Width - w) / 2 + _pan.X, y = (info.Height - h) / 2 + _pan.Y;
        _imageRect = new SKRect(x, y, x + w, y + h);

        // Checkerboard shows transparency (cut-outs).
        using (var light = new SKPaint { Color = new SKColor(0x3A, 0x3A, 0x3E) })
        using (var dark = new SKPaint { Color = new SKColor(0x2A, 0x2A, 0x2E) })
        {
            canvas.Save();
            canvas.ClipRect(_imageRect);
            float cell = 12 * (float)(info.Width / Math.Max(1, Width));
            for (float cy = y; cy < y + h; cy += cell)
                for (float cx = x; cx < x + w; cx += cell)
                    canvas.DrawRect(cx, cy, cell, cell, ((int)((cx - x) / cell) + (int)((cy - y) / cell)) % 2 == 0 ? light : dark);
            canvas.Restore();
        }

        using var image = SKImage.FromBitmap(bmp);
        var sampling = scale < 1 ? new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear) : new SKSamplingOptions(SKFilterMode.Linear);
        canvas.DrawImage(image, _imageRect, sampling);

        if (ShowOriginal)
        {
            using var tag = new SKPaint { Color = new SKColor(0, 0, 0, 150) };
            using var font = new SKFont(SKTypeface.Default, 13 * (float)(info.Width / Math.Max(1, Width)));
            using var txt = new SKPaint { Color = SKColors.White, IsAntialias = true };
            var label = "Original";
            float tw = font.MeasureText(label);
            canvas.DrawRoundRect(new SKRect(x + pad, y + pad, x + pad + tw + font.Size * 1.4f, y + pad + font.Size * 2f), font.Size, font.Size, tag);
            canvas.DrawText(label, x + pad + font.Size * 0.7f, y + pad + font.Size * 1.4f, font, txt);
        }

        if (_selecting && _selStart is { } a && _selEnd is { } b)
        {
            var r = SKRect.Create(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
            using var fill = new SKPaint { Color = new SKColor(0x5B, 0x3D, 0xF5, 60) };
            using var stroke = new SKPaint { Color = new SKColor(0x7F, 0xF3, 0xE6), IsStroke = true, StrokeWidth = 3, IsAntialias = true, PathEffect = SKPathEffect.CreateDash([12, 8], 0) };
            canvas.DrawRect(r, fill);
            canvas.DrawRect(r, stroke);
        }
    }

    private void OnTouch(object? sender, SKTouchEventArgs e)
    {
        e.Handled = true;
        switch (e.ActionType)
        {
            case SKTouchAction.WheelChanged:
                ZoomBy(e.WheelDelta > 0 ? 1.15f : 1 / 1.15f);
                return;
            case SKTouchAction.Pressed:
                _touches[e.Id] = e.Location;
                if (_touches.Count == 1)
                {
                    _lastSingle = e.Location;
                    if (_selecting) { _selStart = _selEnd = Clamp(e.Location); InvalidateSurface(); }
                    else if ((DateTime.Now - _lastTap).TotalMilliseconds < 300) Fit();
                    _lastTap = DateTime.Now;
                }
                else if (_touches.Count == 2)
                {
                    var p = _touches.Values.ToArray();
                    _pinchStartDist = SKPoint.Distance(p[0], p[1]);
                    _pinchStartZoom = _zoom;
                }
                return;
            case SKTouchAction.Moved:
                if (!_touches.ContainsKey(e.Id)) return;
                _touches[e.Id] = e.Location;
                if (_touches.Count >= 2)
                {
                    var p = _touches.Values.ToArray();
                    float d = SKPoint.Distance(p[0], p[1]);
                    if (_pinchStartDist > 10) { _zoom = Math.Clamp(_pinchStartZoom * d / _pinchStartDist, 1, 12); InvalidateSurface(); }
                }
                else if (_selecting)
                {
                    _selEnd = Clamp(e.Location);
                    InvalidateSurface();
                }
                else if (_zoom > 1.001f)
                {
                    _pan += e.Location - _lastSingle;
                    _lastSingle = e.Location;
                    InvalidateSurface();
                }
                return;
            case SKTouchAction.Released:
            case SKTouchAction.Cancelled:
                _touches.Remove(e.Id);
                if (_selecting && _selStart is { } a && _selEnd is { } b && _touches.Count == 0)
                {
                    if (_imageRect.Width > 0 && Math.Abs(a.X - b.X) > 8 && Math.Abs(a.Y - b.Y) > 8)
                    {
                        double nx = (Math.Min(a.X, b.X) - _imageRect.Left) / _imageRect.Width;
                        double ny = (Math.Min(a.Y, b.Y) - _imageRect.Top) / _imageRect.Height;
                        double nw = Math.Abs(a.X - b.X) / _imageRect.Width, nh = Math.Abs(a.Y - b.Y) / _imageRect.Height;
                        SelectionCompleted?.Invoke(this, new Rect(Math.Clamp(nx, 0, 1), Math.Clamp(ny, 0, 1), Math.Min(nw, 1 - nx), Math.Min(nh, 1 - ny)));
                    }
                }
                return;
        }
    }

    private SKPoint Clamp(SKPoint p) =>
        _imageRect.Width <= 0 ? p : new SKPoint(Math.Clamp(p.X, _imageRect.Left, _imageRect.Right), Math.Clamp(p.Y, _imageRect.Top, _imageRect.Bottom));
}
