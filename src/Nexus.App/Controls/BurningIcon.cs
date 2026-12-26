using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Nexus.App.Services;
using Nexus.App.ViewModels;
using Nexus.Core;
using Nexus.Windows.Icons;
using Windows.Graphics.Imaging;

namespace Nexus.App.Controls;

/// <summary>
/// The icon of an app that burns to ash in purple fire: it lies there until <see cref="Start"/>, burns on the spot while the work goes
/// on, and is gone after <see cref="FinishAsync"/>. It may move from one dialog to the next in between. The frames are drawn off
/// the UI thread, only while someone can see them, and what drew them is let go with the last one. Without animations the ash is
/// simply there.
/// </summary>
public sealed partial class BurningIcon : Grid
{
    public const double FullSide = 96;
    /// <summary>Icons are stored with 128 pixels. More would only make the frames slower.</summary>
    private const double MostPixels = 128;

    private readonly AppHost _host = AppHost.Current;
    private readonly TaskCompletionSource _loaded = new(), _over = new();
    private readonly Stopwatch _clock = new();
    private IconFire? _fire;
    private WriteableBitmap? _picture;
    private byte[] _frame = [];
    private Task? _drawing;
    private DispatcherQueueTimer? _timer;
    private bool _lit, _finishing;

    private readonly double _side;

    /// <param name="scale">Pixels per unit of the window it is going to be in.</param>
    /// <param name="side">Of the icon. The flames need more room.</param>
    public BurningIcon(AppItem item, double scale, double side = FullSide)
    {
        _side = side;
        (Width, Height) = (side * IconFire.WidthInIcons, side * IconFire.HeightInIcons);
        // Pictures do not turn around in Arabic, and the words next to it say everything.
        FlowDirection = FlowDirection.LeftToRight;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        Loaded += (_, _) => { _loaded.TrySetResult(); Sync(); };
        Unloaded += (_, _) =>
        {
            if (IsLoaded) return; // it only moved
            _timer?.Stop();
            if (_finishing) _over.TrySetResult();
        };
        _ = PrepareAsync(item, (int)Math.Clamp(side * scale, side, MostPixels));
    }

    /// <summary>Lights it from below.</summary>
    public void Start()
    {
        _lit = true;
        Sync();
    }

    /// <summary>Lets it burn down. Done when the ash lies still, or when nobody can see it any more.</summary>
    public Task FinishAsync()
    {
        _lit = _finishing = true;
        Sync();
        return _over.Task;
    }

    private async Task PrepareAsync(AppItem item, int side)
    {
        try
        {
            // Read before anything is removed: the icon goes with the app.
            var file = await _host.Icons.GetOrCreateAsync(item.App.Entry, item.App.User.IconPath);
            byte[] pixels;
            if (file is not null) pixels = await Task.Run(() => ReadAsync(file, (uint)side));
            else (pixels, side) = await LetterAsync(item);

            var fire = new IconFire(pixels, side);
            _frame = new byte[fire.Width * fire.Height * 4];
            _picture = new WriteableBitmap(fire.Width, fire.Height);
            await Task.Run(() => fire.Draw(0, _frame));
            Show();
            var image = new Image { Source = _picture, Stretch = Stretch.Fill };
            AutomationProperties.SetAccessibilityView(image, AccessibilityView.Raw);
            Children.Clear();
            Children.Add(image);
            _fire = fire;
            Sync();
        }
        catch (Exception ex)
        {
            // Without the show, but the app is gone all the same.
            Log.Warn($"The icon of {item.Name} can't burn", ex);
            Children.Clear();
            _over.TrySetResult();
        }
    }

    private static async Task<byte[]> ReadAsync(string file, uint side)
    {
        using var stream = File.OpenRead(file).AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var size = new BitmapTransform { ScaledWidth = side, ScaledHeight = side, InterpolationMode = BitmapInterpolationMode.Fant };
        return (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, size, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
    }

    /// <summary>An app without an icon is shown as its first letter on a plate, so that is what burns.</summary>
    private async Task<(byte[] Pixels, int Side)> LetterAsync(AppItem item)
    {
        var letter = new TextBlock
        {
            Text = item.Monogram, FontSize = _side * 0.42, FontFamily = (FontFamily)Application.Current.Resources["NxDisplayFont"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAccessibilityView(letter, AccessibilityView.Raw);
        var plate = new Border { Width = _side, Height = _side, CornerRadius = new CornerRadius(_side * 0.21), Background = item.MonogramBrush, Child = letter, Margin = new Thickness(0, _side / 2, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        Children.Add(plate);
        await _loaded.Task;
        UpdateLayout();
        var picture = new RenderTargetBitmap();
        await picture.RenderAsync(plate);
        var side = Math.Min(picture.PixelWidth, picture.PixelHeight);
        if (side == 0 || picture.PixelWidth != picture.PixelHeight) throw new InvalidOperationException($"Windows drew {picture.PixelWidth} x {picture.PixelHeight} pixels");
        return ((await picture.GetPixelsAsync()).ToArray(), side);
    }

    private void Sync()
    {
        if (_fire is null || !IsLoaded || !_lit) return;
        if (!_host.Animate)
        {
            if (!_finishing) return;
            _fire.Draw(double.PositiveInfinity, _frame);
            Show();
            End();
            return;
        }
        _clock.Start();
        if (_timer is null)
        {
            _timer = DispatcherQueue.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(33);
            _timer.Tick += (_, _) => Next();
        }
        _timer.Start();
    }

    /// <summary>Shows the frame that is ready and has the next one drawn. A slow PC gets fewer frames, not a slower fire.</summary>
    private void Next()
    {
        if (_fire is not { } fire || _drawing is { IsCompleted: false }) return;
        if (_drawing is { IsCompletedSuccessfully: true }) Show();
        var now = _clock.Elapsed.TotalSeconds;
        if (_finishing) fire.Finish(now);
        if (fire.IsOver(now))
        {
            fire.Draw(now, _frame);
            Show();
            End();
            return;
        }
        _drawing = XamlRoot is { IsHostVisible: true } ? Task.Run(() => fire.Draw(now, _frame)) : null;
    }

    private void Show()
    {
        using (var pixels = _picture!.PixelBuffer.AsStream()) pixels.Write(_frame);
        _picture.Invalidate();
    }

    /// <summary>Only the picture of the ash stays.</summary>
    private void End()
    {
        _timer?.Stop();
        (_timer, _fire, _drawing, _frame) = (null, null, null, []);
        _over.TrySetResult();
    }
}
