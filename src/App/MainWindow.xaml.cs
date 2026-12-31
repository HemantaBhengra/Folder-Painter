using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FolderPainter.Core;
using Microsoft.Win32;

namespace FolderPainter.App;

public partial class MainWindow : Window
{
    private static readonly Preset[] Presets =
    [
        new("Red", "#E5484D"), new("Orange", "#F76B15"), new("Yellow", "#F5B800"), new("Lime", "#8DB600"), new("Green", "#30A46C"), new("Teal", "#12A594"),
        new("Sky", "#0EA5E9"), new("Blue", "#2F6FED"), new("Purple", "#6E56CF"), new("Pink", "#D6409F"), new("Brown", "#A0714F"), new("Gray", "#7C8594"),
    ];

    private readonly Painter _painter = new(Painter.DefaultDataDirectory);
    private readonly Core.ContextMenu _menu = new();
    private readonly ObservableCollection<SelectedFolder> _selected = [];
    private readonly string _themeFile = Path.Combine(Painter.DefaultDataDirectory, "theme.txt");
    private ColorValue _color;
    private double _h, _s, _v;
    private bool _updating, _busy;
    private TaskCompletionSource<bool>? _confirm;

    public MainWindow()
    {
        _updating = true;
        InitializeComponent();
        PresetList.ItemsSource = Presets;
        SelectedList.ItemsSource = _selected;
        _selected.CollectionChanged += (_, _) => UpdateButtons();
        ThemeBox.SelectedIndex = ReadTheme();
        _updating = false;
        ApplyTheme();
        SetColor(ColorValue.Parse("#2F6FED"));
        PresetList.Loaded += (_, _) => SyncPresets();
        try { _menu.Repair(Environment.ProcessPath!); } catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }
        SyncMenuToggle();
        RefreshColored();
        UpdateButtons();
        Activated += (_, _) => { if (!_busy) RefreshColored(); };
    }

    // ---- choosing folders ----------------------------------------------------------------------

    public void AddFolders(IEnumerable<string> paths)
    {
        foreach (var raw in paths)
        {
            var c = _painter.Check(raw);
            if (_selected.Any(f => string.Equals(f.Path, c.Path, StringComparison.OrdinalIgnoreCase))) continue;
            _selected.Add(new(c.Path)
            {
                Message = c.Status == FolderStatus.Ok ? "" : c.Message,
                IsError = c.Status is not (FolderStatus.Ok or FolderStatus.NeedsConfirmation),
            });
        }
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = "Choose folders to color", Multiselect = true };
        if (d.ShowDialog(this) == true) AddFolders(d.FolderNames);
    }

    private void OnClear(object sender, RoutedEventArgs e) => _selected.Clear();
    private void OnRemoveSelected(object sender, RoutedEventArgs e) => _selected.Remove((SelectedFolder)((FrameworkElement)sender).DataContext);

    private void OnDrag(object sender, DragEventArgs e)
    {
        var ok = !_busy && e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = ok ? DragDropEffects.Link & e.AllowedEffects : DragDropEffects.None;
        if (ok && e.Effects == DragDropEffects.None) e.Effects = DragDropEffects.Copy & e.AllowedEffects;
        if (ok) DropCard.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e) => DropCard.ClearValue(Border.BorderBrushProperty);

    private void OnDrop(object sender, DragEventArgs e)
    {
        OnDragLeave(sender, e);
        e.Handled = true;
        if (!_busy && e.Data.GetData(DataFormats.FileDrop) is string[] files) AddFolders(files);
    }

    // ---- choosing a color ----------------------------------------------------------------------

    private void SetColor(ColorValue c, bool fromHex = false, bool fromPicker = false)
    {
        _color = c;
        if (!fromPicker)
        {
            var (h, s, v) = c.ToHsv();
            if (s > 0 && v > 0) _h = h; // grays have no hue; keep the slider where it is
            (_s, _v) = (s, v);
        }
        _updating = true;
        if (!fromHex) HexBox.Text = c.Hex;
        HueSlider.Value = _h;
        _updating = false;
        HexError.Visibility = Visibility.Collapsed;
        var hue = ColorValue.FromHsv(_h, 1, 1);
        SvHue.Background = new SolidColorBrush(Color.FromRgb(hue.R, hue.G, hue.B));
        PlaceThumb();
        SyncPresets();
        PreviewLarge.Source = IconFactory.ToBitmap(_painter.Icons.Render(c, 256));
        PreviewMedium.Source = IconFactory.ToBitmap(_painter.Icons.Render(c, 48));
        PreviewSmall.Source = IconFactory.ToBitmap(_painter.Icons.Render(c, 16));
        RenderOptions.SetBitmapScalingMode(PreviewLarge, BitmapScalingMode.HighQuality);
        UpdateButtons();
    }

    private void SyncPresets()
    {
        _updating = true;
        foreach (var p in Presets)
            if (PresetList.ItemContainerGenerator.ContainerFromItem(p) is ContentPresenter cp && VisualTreeHelper.GetChildrenCount(cp) > 0
                && VisualTreeHelper.GetChild(cp, 0) is RadioButton rb) rb.IsChecked = p.Hex == _color.Hex;
        _updating = false;
    }

    private void OnPreset(object sender, RoutedEventArgs e)
    {
        if (!_updating) SetColor(ColorValue.Parse(((Preset)((FrameworkElement)sender).DataContext).Hex));
    }

    private void OnHexChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating) return;
        if (ColorValue.TryParse(HexBox.Text, out var c)) SetColor(c, fromHex: true);
        else { HexError.Visibility = Visibility.Visible; UpdateButtons(); }
    }

    private void OnPickerToggled(object sender, RoutedEventArgs e)
    {
        var open = PickerButton.IsChecked == true;
        PickerPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        PreviewCard.Height = open ? 128 : 216; // make room so the whole picker fits without scrolling
        PreviewLarge.Width = PreviewLarge.Height = open ? 104 : 160;
    }

    private void OnHue(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating) return;
        _h = e.NewValue;
        SetColor(ColorValue.FromHsv(_h, _s, _v), fromPicker: true);
    }

    private void OnSvDown(object sender, MouseButtonEventArgs e) { SvBorder.CaptureMouse(); PickAt(e.GetPosition(SvBorder)); }
    private void OnSvMove(object sender, MouseEventArgs e) { if (SvBorder.IsMouseCaptured) PickAt(e.GetPosition(SvBorder)); }
    private void OnSvUp(object sender, MouseButtonEventArgs e) => SvBorder.ReleaseMouseCapture();
    private void OnSvSize(object sender, SizeChangedEventArgs e) => PlaceThumb();

    private void PickAt(Point p)
    {
        _s = Math.Clamp(p.X / SvBorder.ActualWidth, 0, 1);
        _v = 1 - Math.Clamp(p.Y / SvBorder.ActualHeight, 0, 1);
        SetColor(ColorValue.FromHsv(_h, _s, _v), fromPicker: true);
    }

    private void PlaceThumb()
    {
        Canvas.SetLeft(SvThumb, _s * SvBorder.ActualWidth - 8);
        Canvas.SetTop(SvThumb, (1 - _v) * SvBorder.ActualHeight - 8);
    }

    // ---- apply and reset -----------------------------------------------------------------------

    private async void OnApply(object sender, RoutedEventArgs e)
    {
        var color = _color;
        var paths = _selected.Select(f => f.Path).ToList();
        var allowed = new HashSet<string>();
        foreach (var p in paths)
        {
            var c = _painter.Check(p);
            if (c.Status != FolderStatus.NeedsConfirmation) continue;
            if (await Confirm($"Color “{Path.GetFileName(p)}”?", $"{c.Message} Coloring it replaces its special icon. You can reset it at any time.")) allowed.Add(p);
        }
        await Work(() => paths.Select(p => _painter.Apply([p], color, allowed.Contains(p)).Single()).ToList(), "Colored");
    }

    private async void OnReset(object sender, RoutedEventArgs e)
    {
        var paths = _selected.Select(f => f.Path).ToList();
        await Work(() => _painter.Reset(paths), "Reset");
    }

    private async void OnResetOne(object sender, RoutedEventArgs e)
    {
        var path = ((ColoredFolder)((FrameworkElement)sender).DataContext).Path;
        await Work(() => _painter.Reset([path]), "Reset");
    }

    private void OnRecolor(object sender, RoutedEventArgs e)
    {
        var item = (ColoredFolder)((FrameworkElement)sender).DataContext;
        _selected.Clear();
        AddFolders([item.Path]);
        SetColor(ColorValue.Parse(item.Hex));
        ShowStatus($"Choose a new color for “{item.Name}”, then click Apply.");
    }

    private void OnForget(object sender, RoutedEventArgs e)
    {
        _painter.Store.Remove(((ColoredFolder)((FrameworkElement)sender).DataContext).Path);
        RefreshColored();
    }

    private async Task Work(Func<IReadOnlyList<FolderResult>> action, string verb)
    {
        SetBusy(true);
        try
        {
            var results = await Task.Run(action);
            foreach (var r in results)
                if (_selected.FirstOrDefault(f => string.Equals(f.Path, r.Path, StringComparison.OrdinalIgnoreCase)) is { } f)
                    (f.Message, f.IsError) = (r.Status == FolderStatus.NeedsConfirmation ? "Skipped" : r.Message, !r.Succeeded && r.Status != FolderStatus.NeedsConfirmation);
            var done = results.Count(r => r.Succeeded);
            var skipped = results.Count(r => r.Status == FolderStatus.NeedsConfirmation);
            var failed = results.Where(r => !r.Succeeded && r.Status != FolderStatus.NeedsConfirmation).ToList();
            var parts = new List<string>();
            if (done > 0) parts.Add($"{verb} {Count(done)}.");
            if (skipped > 0) parts.Add($"Skipped {Count(skipped)}.");
            if (failed.Count == 1) parts.Add($"“{new SelectedFolder(failed[0].Path).Name}” wasn't changed: {failed[0].Message}");
            else if (failed.Count > 1) parts.Add($"{Count(failed.Count)} couldn't be changed. See the reason under each one.");
            ShowStatus(string.Join(" ", parts), failed.Count > 0);
        }
        finally { SetBusy(false); RefreshColored(); }
    }

    private static string Count(int n) => n == 1 ? "1 folder" : $"{n} folders";

    private void SetBusy(bool busy) { _busy = busy; Page.IsEnabled = !busy; UpdateButtons(); }

    private void UpdateButtons()
    {
        var any = _selected.Count > 0;
        EmptyHint.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        ClearButton.IsEnabled = ResetButton.IsEnabled = any;
        ApplyButton.IsEnabled = any && HexError.Visibility != Visibility.Visible;
        ApplyButton.Content = _selected.Count > 1 ? $"Apply to {_selected.Count} folders" : "Apply";
    }

    private void RefreshColored()
    {
        var items = _painter.Store.Load().OrderByDescending(r => r.ColoredAtUtc).Select(r => new ColoredFolder(
            r.Path, r.Color, IconFactory.ToBitmap(_painter.Icons.Render(ColorValue.Parse(r.Color), 64)), Directory.Exists(r.Path))).ToList();
        // Rebuild only when something changed, so keyboard focus isn't lost on every window switch.
        if (ColoredList.ItemsSource is List<ColoredFolder> old && old.Select(i => (i.Path, i.Hex, i.Exists)).SequenceEqual(items.Select(i => (i.Path, i.Hex, i.Exists)))) return;
        ColoredList.ItemsSource = items;
        NoColored.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- messages ------------------------------------------------------------------------------

    public void ShowStatus(string text, bool isError = false)
    {
        StatusText.Text = text;
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, isError ? "SystemFillColorCriticalBrush" : "SystemFillColorSuccessBrush");
        StatusBar.Visibility = Visibility.Visible;
    }

    private void OnDismissStatus(object sender, RoutedEventArgs e) => StatusBar.Visibility = Visibility.Collapsed;

    private async Task<bool> Confirm(string title, string text)
    {
        (ConfirmTitle.Text, ConfirmText.Text) = (title, text);
        ConfirmLayer.Visibility = Visibility.Visible;
        Page.IsEnabled = false;
        ConfirmNo.Focus();
        _confirm = new();
        try { return await _confirm.Task; }
        finally { ConfirmLayer.Visibility = Visibility.Collapsed; Page.IsEnabled = true; }
    }

    private void OnConfirmYes(object sender, RoutedEventArgs e) => _confirm?.TrySetResult(true);
    private void OnConfirmNo(object sender, RoutedEventArgs e) => _confirm?.TrySetResult(false);

    // ---- settings ------------------------------------------------------------------------------

    private void SyncMenuToggle()
    {
        _updating = true;
        MenuToggle.IsChecked = _menu.IsInstalled;
        _updating = false;
    }

    private void OnMenuToggle(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        try
        {
            if (MenuToggle.IsChecked == true) _menu.Install(Environment.ProcessPath!); else _menu.Uninstall();
            ShowStatus(_menu.IsInstalled
                ? "Added “Change folder color”. Right-click a folder, then choose “Show more options” to find it."
                : "Removed “Change folder color” from the right-click menu.");
        }
        catch (Exception x) when (x is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        { ShowStatus("The right-click menu couldn't be changed. " + x.Message, isError: true); }
        SyncMenuToggle();
    }

    private int ReadTheme()
    {
        try { return File.Exists(_themeFile) && int.TryParse(File.ReadAllText(_themeFile), out var i) && i is >= 0 and <= 2 ? i : 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    private void OnTheme(object sender, SelectionChangedEventArgs e)
    {
        if (_updating) return;
        ApplyTheme();
        Directory.CreateDirectory(Path.GetDirectoryName(_themeFile)!);
        File.WriteAllText(_themeFile, ThemeBox.SelectedIndex.ToString());
    }

    private void ApplyTheme() =>
        Application.Current.ThemeMode = ThemeBox.SelectedIndex switch { 1 => ThemeMode.Light, 2 => ThemeMode.Dark, _ => ThemeMode.System };
}
