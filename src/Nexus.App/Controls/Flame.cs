using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Nexus.App.Services;
using Nexus.Core;
using Nexus.Core.Fire;
using Nexus.Core.Model;
using Nexus.Windows.Integration;

namespace Nexus.App.Controls;

/// <summary>
/// The picture of NaRa, which burns as hard as the PC works. It paints itself, exactly in the size it has on the screen: that takes some
/// millionths of a second and half the work of a GIF. It only burns while it can be seen and animations are wanted, so it costs nothing in the tray.
/// </summary>
public sealed partial class Flame : Grid
{
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(50);
    // All flames of the window move in the same step, so that a second one hardly costs more.
    private static readonly List<Flame> Burning = [];
    private static readonly FlameMood Mood = new();
    private static DispatcherQueueTimer? _clock;
    private static IDisposable? _following;
    private static long _lastStep;

    private readonly AppHost _host = AppHost.Current;
    private readonly Image _image = new();
    private XamlRoot? _root;
    private FirePainter? _painter;
    private uint[] _pixels = [];
    private Stream? _screen;
    private bool _loading;
    private bool _isLit = true;

    /// <summary>On the black plate of the icon. Otherwise what is behind shines through. To set before it is shown.</summary>
    public bool Plate { get; set; } = true;
    /// <summary>How far it is ahead in the loop, from 0 to 1, so that fires side by side do not move as one.</summary>
    public double Ahead { get; set; }
    /// <summary>Off while the page around it is not shown.</summary>
    public bool IsLit { get => _isLit; set { if (_isLit != value) { _isLit = value; Sync(); } } }

    /// <summary>See <see cref="FlameMood.LevelOf"/>. Null until the load of the PC was measured for the first time.</summary>
    public static int? PcLevel { get; private set; }
    /// <summary>On the UI thread.</summary>
    public static event Action? PcLevelChanged;

    public Flame()
    {
        AutomationProperties.SetAccessibilityView(_image, AccessibilityView.Raw);
        Children.Add(_image);
        SizeChanged += (_, _) => Sync();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public static string Film { get; } = Path.Combine(AppContext.BaseDirectory, "Assets", "nara.fire");

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_root is not null) return;
        _root = XamlRoot;
        _root.Changed += OnRootChanged;
        _host.Settings.Changed += OnSettingsChanged;
        _host.AppearanceChanged += Sync;
        Sync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_root is null) return;
        _root.Changed -= OnRootChanged;
        _host.Settings.Changed -= OnSettingsChanged;
        _host.AppearanceChanged -= Sync;
        _root = null;
        Sync();
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Sync();
    private void OnSettingsChanged(object? sender, NexusSettings settings) => _host.OnUi(Sync);

    private void Sync()
    {
        if (!_isLit || _root is not { IsHostVisible: true })
        {
            // The last picture stays on the control, so that the window does not open with a hole. Everything else can go.
            Stop();
            (_painter, _screen, _pixels) = (null, null, []);
            return;
        }
        var side = (int)Math.Round(ActualWidth * _root.RasterizationScale, MidpointRounding.AwayFromZero);
        if (side <= 0) return;
        if (_painter?.Side != side)
        {
            _ = PrepareAsync(side);
            return;
        }
        if (_host.Animate) Start();
        else
        {
            Stop();
            Show(Ahead, FirePainter.Normal);
        }
    }

    private async Task PrepareAsync(int side)
    {
        if (_loading) return;
        _loading = true;
        try
        {
            var painter = await Task.Run(() => new FirePainter(FireFilm.Open(Film), side, Plate));
            var picture = new WriteableBitmap(side, side);
            (_painter, _pixels, _screen) = (painter, new uint[side * side], picture.PixelBuffer.AsStream());
            _image.Source = picture;
            Show(Mood.Moment + Ahead, Mood.Strength);
        }
        catch (Exception ex)
        {
            Log.Error("The fire could not be read", ex);
            return;
        }
        finally { _loading = false; }
        // It may have changed its size or gone in the meantime.
        Sync();
    }

    private void Show(double moment, double strength)
    {
        if (_painter is null || _screen is null || !_painter.Paint(_pixels, moment, strength)) return;
        _screen.Position = 0;
        _screen.Write(MemoryMarshal.AsBytes(_pixels.AsSpan()));
        (_image.Source as WriteableBitmap)?.Invalidate();
    }

    // ---- The common clock --------------------------------------------------------------------

    private void Start()
    {
        if (!Burning.Contains(this)) Burning.Add(this);
        if (_clock is null)
        {
            _clock = _host.Ui.CreateTimer();
            _clock.Interval = Frame;
            _clock.Tick += (_, _) => Step();
        }
        if (!_clock.IsRunning)
        {
            _lastStep = Stopwatch.GetTimestamp();
            _clock.Start();
        }
        Follow(_host.Settings.Current.FlameFollowsPc);
    }

    private void Stop()
    {
        if (!Burning.Remove(this) || Burning.Count > 0) return;
        _clock?.Stop();
        Follow(false);
    }

    /// <summary>The load is only measured while there is a fire to show it.</summary>
    private static void Follow(bool follow)
    {
        if (follow) _following ??= PcLoad.Follow();
        else
        {
            _following?.Dispose();
            _following = null;
        }
    }

    private static void Step()
    {
        var now = Stopwatch.GetTimestamp();
        if (_following is null) Mood.Relax();
        else if (PcLoad.Current is { } load)
        {
            Mood.Feel(load.Highest);
            var level = FlameMood.LevelOf(load.Highest, PcLevel ?? 0);
            if (level != PcLevel) { PcLevel = level; PcLevelChanged?.Invoke(); }
        }
        Mood.Step(Stopwatch.GetElapsedTime(_lastStep, now).TotalSeconds);
        _lastStep = now;
        foreach (var flame in Burning) flame.Show(Mood.Moment + flame.Ahead, Mood.Strength);
    }
}
