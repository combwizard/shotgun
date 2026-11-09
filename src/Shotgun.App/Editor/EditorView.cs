using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Rendering.Composition;

namespace Shotgun.App.Editor;

/// <summary>
/// Shows the renderer's output (Shotgun.Rendering, WYSIWYG): 1:1 in device pixels when it fits, scaled down
/// (never up) when the editor is smaller than the image. The view rect is snapped to whole device pixels so a
/// 1:1 view really is 1:1. Phase 2 adds the in-progress gesture layer on top.
/// </summary>
internal sealed class EditorView : Control
{
    private static readonly IBrush Backdrop = new ImmutableSolidColorBrush(Color.FromRgb(32, 32, 32));

    private Bitmap? _image;
    private bool _awaitFirstFrame;

    public EditorView()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    /// <summary>Raised on the render thread after the first frame of a new image was rendered.</summary>
    public event Action<long>? FirstFramePresented;

    /// <summary>View rectangle of the image, in logical units of this control.</summary>
    public Rect ViewRect { get; private set; }

    /// <summary>Device pixels per image pixel (1 when shown 1:1, less when fitted).</summary>
    public double DevicePixelsPerImagePixel { get; private set; } = 1;

    public bool IsOneToOne => Math.Abs(DevicePixelsPerImagePixel - 1.0) < 1e-9;

    /// <summary>Takes ownership of the bitmap (disposes the previous one).</summary>
    public void SetImage(Bitmap? image)
    {
        _image?.Dispose();
        _image = image;
        _awaitFirstFrame = image != null;
        UpdateViewRect();
        InvalidateVisual();
    }

    private void UpdateViewRect()
    {
        if (_image == null) return;
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var b = Bounds.Size;
        if (b.Width <= 0 || b.Height <= 0) return;
        var size = _image.PixelSize;
        double k = Math.Min(1.0, Math.Min(b.Width * scale / size.Width, b.Height * scale / size.Height));
        double wDev = Math.Round(size.Width * k), hDev = Math.Round(size.Height * k);
        double xDev = Math.Round((b.Width * scale - wDev) / 2), yDev = Math.Round((b.Height * scale - hDev) / 2);
        ViewRect = new Rect(xDev / scale, yDev / scale, wDev / scale, hDev / scale);
        DevicePixelsPerImagePixel = k;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateViewRect();
    }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        UpdateViewRect();
        context.DrawRectangle(Backdrop, null, new Rect(Bounds.Size));
        if (_image == null) return;
        var interp = IsOneToOne ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality;
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = interp }))
        {
            context.DrawImage(_image, new Rect(0, 0, _image.PixelSize.Width, _image.PixelSize.Height), ViewRect);
        }

        if (_awaitFirstFrame)
        {
            _awaitFirstFrame = false;
            var compositor = ElementComposition.GetElementVisual(this)?.Compositor;
            if (compositor != null)
            {
                compositor.RequestCompositionBatchCommitAsync().Rendered
                    .ContinueWith(_ => FirstFramePresented?.Invoke(Timing.Now), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            else
            {
                FirstFramePresented?.Invoke(Timing.Now);
            }
        }
    }
}
