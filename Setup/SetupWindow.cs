using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Microsoft.Win32;

namespace LaggySetup;

/// <summary>
/// The setup window, built like a Windows 11 dialog: Mica backdrop, the system's light or dark mode and accent color,
/// content on top and a command bar at the bottom. Pages: choose (install or remove), working (progress), done.
/// </summary>
internal sealed class SetupWindow : Window
{
    private readonly bool _uninstall;
    private readonly Palette _p = Palette.Current();
    private readonly Grid _body = new();
    private readonly StackPanel _commands = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    private string _folder;
    private bool _busy;

    public SetupWindow(bool uninstall)
    {
        _uninstall = uninstall;
        _folder = Installer.Existing()?.Folder ?? Installer.DefaultFolder;
        Title = uninstall ? "Remove Laggy" : "Laggy Setup";
        Width = 600;
        Height = 420;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 14;
        Foreground = _p.Fg;
        Icon = Logo();
        UseLayoutRounding = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Resources.MergedDictionaries.Add(Styles(_p));

        // The client area is drawn on the Mica backdrop; the system draws the caption buttons.
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 40, GlassFrameThickness = new Thickness(-1), ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = true, CornerRadius = new CornerRadius(0),
        });
        Background = _p.Mica ? Brushes.Transparent : _p.Base;
        SourceInitialized += (_, _) => Backdrop();

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var caption = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        caption.Children.Add(new Image { Source = Icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 12, 0) });
        caption.Children.Add(new TextBlock { Text = Title, FontSize = 12, Foreground = _p.Sub, VerticalAlignment = VerticalAlignment.Center });
        root.Children.Add(caption);

        _body.Margin = new Thickness(32, 12, 32, 24);
        Grid.SetRow(_body, 1);
        root.Children.Add(_body);

        var bar = new Border
        {
            Background = _p.Bar, BorderBrush = _p.Divider, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(24, 20, 24, 20), Child = _commands,
        };
        Grid.SetRow(bar, 2);
        root.Children.Add(bar);
        Content = root;

        if (uninstall) RemovePage();
        else if (!Installer.HasPayload) Problem("This setup file has no Laggy inside. Build it again with build-installer.ps1.", null);
        else InstallPage();
    }

    // ------------------------------------------------------------------ pages

    private void InstallPage()
    {
        var existing = Installer.Existing();
        bool update = existing != null;
        var page = new StackPanel();
        page.Children.Add(Header(update ? "Update Laggy" : "Install Laggy",
            update && existing!.Value.Version is { } old && old != Installer.Version
                ? $"Version {old} is installed. This replaces it with {Installer.Version}."
                : $"Version {Installer.Version}. Gaming and latency tuner for Windows."));

        var path = new TextBlock { Text = _folder, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        var browse = Button("Browse", false, () =>
        {
            var dialog = new OpenFolderDialog { Title = "Choose where to install Laggy", InitialDirectory = Directory.Exists(_folder) ? _folder : Installer.DefaultFolder };
            if (dialog.ShowDialog(this) != true) return;
            // Into its own folder, so uninstalling never removes anything else that lives there.
            _folder = Path.GetFileName(dialog.FolderName.TrimEnd('\\')).Equals(Installer.AppName, StringComparison.OrdinalIgnoreCase)
                ? dialog.FolderName : Path.Combine(dialog.FolderName, Installer.AppName);
            path.Text = _folder;
        });
        browse.IsEnabled = !update; // an update stays where Laggy already is

        var location = new Grid();
        location.ColumnDefinitions.Add(new ColumnDefinition());
        location.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(new TextBlock { Text = "Install location", Margin = new Thickness(0, 0, 0, 2) });
        label.Children.Add(path);
        path.Foreground = _p.Sub;
        path.FontSize = 12;
        location.Children.Add(label);
        Grid.SetColumn(browse, 1);
        location.Children.Add(browse);

        var desktop = new CheckBox { Content = "Add a desktop shortcut", IsChecked = true, Style = (Style)Resources["Check"] };
        var card = Card(location, desktop);
        page.Children.Add(card);
        page.Children.Add(Note(update
            ? "Laggy closes while it updates. Your settings and the backups that undo its changes are kept."
            : "Laggy runs as administrator: Windows asks once each time it starts."));
        Show(page);

        Commands(Button("Cancel", false, Close), Button(update ? "Update" : "Install", true, () =>
        {
            // Read on the UI thread: the job runs on a worker thread, which can't touch the controls.
            string folder = _folder;
            bool shortcut = desktop.IsChecked == true;
            Work(update ? "Updating Laggy" : "Installing Laggy", p => Installer.Install(folder, shortcut, p), DonePage);
        }));
    }

    private void RemovePage()
    {
        var page = new StackPanel();
        page.Children.Add(Header("Remove Laggy", "This removes Laggy's files, shortcuts and its start-with-Windows task."));
        var undo = new CheckBox { Content = "Put back every change Laggy made to Windows", IsChecked = true, Style = (Style)Resources["Check"] };
        var data = new CheckBox { Content = "Also delete Laggy's settings, logs and backups", Style = (Style)Resources["Check"] };
        var warn = new TextBlock { Text = "Without the backups, Laggy can't undo its Windows changes later.", FontSize = 12, Foreground = _p.Caution, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28, 6, 0, 0), Visibility = Visibility.Collapsed };
        data.Checked += (_, _) => warn.Visibility = Visibility.Visible;
        data.Unchecked += (_, _) => warn.Visibility = Visibility.Collapsed;
        var dataBox = new StackPanel();
        dataBox.Children.Add(data);
        dataBox.Children.Add(warn);
        page.Children.Add(Card(undo, dataBox));
        page.Children.Add(Note("Putting back works like Undo everything in Backup & Restore: tweaks, firewall rules and QoS policies. Unticked, those stay as they are; a Game Mode session that was running is always ended."));
        Show(page);
        Commands(Button("Cancel", false, Close), Button("Remove", true, () =>
        {
            bool undoChanges = undo.IsChecked == true, deleteData = data.IsChecked == true; // read on the UI thread, before the worker starts
            Work("Removing Laggy", p => Installer.Uninstall(undoChanges, deleteData, p), RemovedPage);
        }));
    }

    private void Work(string title, Action<IProgress<(double, string)>> job, Action done)
    {
        var page = new StackPanel();
        page.Children.Add(Header(title, null));
        var step = new TextBlock { Text = "Starting", Foreground = _p.Sub, Margin = new Thickness(0, 0, 0, 12) };
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 4, Style = (Style)Resources["Progress"] };
        page.Children.Add(step);
        page.Children.Add(bar);
        Show(page);
        var cancel = Button("Cancel", false, () => { });
        cancel.IsEnabled = false;
        Commands(cancel);

        var progress = new Progress<(double Part, string Step)>(r =>
        {
            step.Text = r.Step;
            bar.BeginAnimation(RangeBase.ValueProperty, new DoubleAnimation(r.Part, TimeSpan.FromMilliseconds(220)) { EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut } });
        });
        _busy = true;
        Task.Run(() => job(progress)).ContinueWith(t =>
        {
            _busy = false;
            if (t.Exception?.GetBaseException() is { } ex) Problem(ex.Message, () => Work(title, job, done));
            else done();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void DonePage()
    {
        var page = new StackPanel();
        page.Children.Add(Header("Laggy is ready", "Find it in the Start menu any time.", Done()));
        Show(page);
        Commands(Button("Close", false, Close), Button("Open Laggy", true, () =>
        {
            try { Installer.Launch(_folder); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            Close();
        }));
    }

    private void RemovedPage()
    {
        var page = new StackPanel();
        page.Children.Add(Header("Laggy is removed", "A few files still in use go away at the next restart.", Done()));
        Show(page);
        Commands(Button("Close", true, Close));
    }

    private void Problem(string message, Action? retry)
    {
        var page = new StackPanel();
        var mark = new TextBlock { Text = "", FontFamily = Glyphs, FontSize = 28, Foreground = _p.Critical, VerticalAlignment = VerticalAlignment.Top };
        page.Children.Add(Header("Something stopped setup", message, mark));
        Show(page);
        Commands(retry == null ? [Button("Close", true, Close)] : [Button("Close", false, Close), Button("Try again", true, retry)]);
    }

    // ------------------------------------------------------------------ parts

    private static readonly FontFamily Glyphs = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private UIElement Done() =>
        new TextBlock { Text = "", FontFamily = Glyphs, FontSize = 28, Foreground = _p.Good, VerticalAlignment = VerticalAlignment.Top };

    private UIElement Header(string title, string? text, UIElement? mark = null)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 24) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var art = mark ?? new Image { Source = Logo(), Width = 48, Height = 48, VerticalAlignment = VerticalAlignment.Top };
        if (art is FrameworkElement fe) fe.Margin = new Thickness(0, 2, 20, 0);
        row.Children.Add(art);
        var words = new StackPanel();
        words.Children.Add(new TextBlock { Text = title, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), FontSize = 28, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, -2, 0, 4) });
        if (text != null) words.Children.Add(new TextBlock { Text = text, Foreground = _p.Sub, TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(words, 1);
        row.Children.Add(words);
        return row;
    }

    private Border Card(params UIElement[] children)
    {
        var stack = new StackPanel();
        for (int i = 0; i < children.Length; i++)
        {
            if (i > 0) stack.Children.Add(new Border { Height = 1, Background = _p.Divider, Margin = new Thickness(-16, 14, -16, 14) });
            stack.Children.Add(children[i]);
        }
        return new Border
        {
            Background = _p.Card, BorderBrush = _p.CardStroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 14, 16, 14), Child = stack,
        };
    }

    private TextBlock Note(string text) =>
        new() { Text = text, FontSize = 12, Foreground = _p.Sub, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 14, 0, 0) };

    private Button Button(string text, bool accent, Action click)
    {
        var b = new Button { Content = text, Style = (Style)Resources[accent ? "Accent" : "Standard"], IsDefault = accent, IsCancel = !accent && text is "Cancel" or "Close" };
        b.Click += (_, _) => click();
        return b;
    }

    private void Commands(params Button[] buttons)
    {
        _commands.Children.Clear();
        foreach (var b in buttons)
        {
            b.Margin = new Thickness(8, 0, 0, 0);
            _commands.Children.Add(b);
        }
    }

    /// <summary>Each page slides in a few pixels and fades up: one quiet motion for every step.</summary>
    private void Show(UIElement page)
    {
        _body.Children.Clear();
        _body.Children.Add(page);
        page.Opacity = 0;
        var move = new TranslateTransform(0, 10);
        page.RenderTransform = move;
        var ease = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 };
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(360)) { EasingFunction = ease });
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        e.Cancel = _busy; // half-copied files would leave Laggy broken
        base.OnClosing(e);
    }

    /// <summary>The icon's largest frame (256 px), scaled down smoothly: sharp at any size and display scale.</summary>
    private static BitmapSource Logo() =>
        BitmapDecoder.Create(new Uri("pack://application:,,,/Laggy.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad)
            .Frames.OrderByDescending(f => f.PixelWidth).First();

    // ------------------------------------------------------------------ Windows 11 backdrop

    private void Backdrop()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int dark = _p.Dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
        int noColor = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE: no accent-colored title bar over the Mica
        DwmSetWindowAttribute(hwnd, 35, ref noColor, sizeof(int)); // DWMWA_CAPTION_COLOR
        if (!_p.Mica) return;
        HwndSource.FromHwnd(hwnd)!.CompositionTarget!.BackgroundColor = Colors.Transparent;
        var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(hwnd, ref margins);
        int mica = 2; // DWMSBT_MAINWINDOW
        DwmSetWindowAttribute(hwnd, 38, ref mica, sizeof(int)); // DWMWA_SYSTEMBACKDROP_TYPE
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    // ------------------------------------------------------------------ styles

    /// <summary>Fluent buttons, check box and progress bar, in the palette's colors.</summary>
    private static ResourceDictionary Styles(Palette p)
    {
        string C(SolidColorBrush b) => b.Color.ToString();
        var xaml = $$"""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Style x:Key="Base" TargetType="Button">
                <Setter Property="MinWidth" Value="120"/>
                <Setter Property="Height" Value="32"/>
                <Setter Property="Padding" Value="16,0"/>
                <Setter Property="FontSize" Value="14"/>
                <Setter Property="Cursor" Value="Hand"/>
                <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
                <Setter Property="Template">
                  <Setter.Value>
                    <ControlTemplate TargetType="Button">
                      <Grid>
                        <Border x:Name="Ring" CornerRadius="7" BorderThickness="2" BorderBrush="{{C(p.Fg)}}" Margin="-3" Visibility="Collapsed"/>
                        <Border x:Name="Face" CornerRadius="4" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1">
                          <ContentPresenter x:Name="Text" HorizontalAlignment="Center" VerticalAlignment="Center" Margin="{TemplateBinding Padding}"/>
                        </Border>
                      </Grid>
                      <ControlTemplate.Triggers>
                        <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Ring" Property="Visibility" Value="Visible"/></Trigger>
                        <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Face" Property="Opacity" Value="0.45"/></Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </Setter.Value>
                </Setter>
              </Style>
              <Style x:Key="Standard" TargetType="Button" BasedOn="{StaticResource Base}">
                <Setter Property="Background" Value="{{C(p.Control)}}"/>
                <Setter Property="BorderBrush" Value="{{C(p.ControlStroke)}}"/>
                <Setter Property="Foreground" Value="{{C(p.Fg)}}"/>
                <Style.Triggers>
                  <Trigger Property="IsMouseOver" Value="True"><Setter Property="Background" Value="{{C(p.ControlHover)}}"/></Trigger>
                  <Trigger Property="IsPressed" Value="True"><Setter Property="Background" Value="{{C(p.ControlPressed)}}"/><Setter Property="Foreground" Value="{{C(p.Sub)}}"/></Trigger>
                </Style.Triggers>
              </Style>
              <Style x:Key="Accent" TargetType="Button" BasedOn="{StaticResource Base}">
                <Setter Property="Background" Value="{{C(p.Accent)}}"/>
                <Setter Property="BorderBrush" Value="{{C(p.Accent)}}"/>
                <Setter Property="Foreground" Value="{{C(p.OnAccent)}}"/>
                <Setter Property="FontWeight" Value="SemiBold"/>
                <Style.Triggers>
                  <Trigger Property="IsMouseOver" Value="True"><Setter Property="Background" Value="{{C(p.AccentHover)}}"/><Setter Property="BorderBrush" Value="{{C(p.AccentHover)}}"/></Trigger>
                  <Trigger Property="IsPressed" Value="True"><Setter Property="Background" Value="{{C(p.AccentPressed)}}"/><Setter Property="BorderBrush" Value="{{C(p.AccentPressed)}}"/></Trigger>
                </Style.Triggers>
              </Style>
              <Style x:Key="Check" TargetType="CheckBox">
                <Setter Property="Foreground" Value="{{C(p.Fg)}}"/>
                <Setter Property="Cursor" Value="Hand"/>
                <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
                <Setter Property="Template">
                  <Setter.Value>
                    <ControlTemplate TargetType="CheckBox">
                      <StackPanel Orientation="Horizontal" Background="Transparent">
                        <Grid Width="20" Height="20" VerticalAlignment="Center">
                          <Border x:Name="Box" CornerRadius="4" BorderThickness="1" BorderBrush="{{C(p.Sub)}}" Background="{{C(p.Control)}}"/>
                          <TextBlock x:Name="Mark" Text="&#xE73E;" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="12" Foreground="{{C(p.OnAccent)}}" HorizontalAlignment="Center" VerticalAlignment="Center" Visibility="Collapsed"/>
                        </Grid>
                        <ContentPresenter Margin="8,0,0,0" VerticalAlignment="Center"/>
                      </StackPanel>
                      <ControlTemplate.Triggers>
                        <Trigger Property="IsChecked" Value="True">
                          <Setter TargetName="Box" Property="Background" Value="{{C(p.Accent)}}"/>
                          <Setter TargetName="Box" Property="BorderBrush" Value="{{C(p.Accent)}}"/>
                          <Setter TargetName="Mark" Property="Visibility" Value="Visible"/>
                        </Trigger>
                        <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Box" Property="Opacity" Value="0.85"/></Trigger>
                        <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Box" Property="BorderBrush" Value="{{C(p.Fg)}}"/></Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </Setter.Value>
                </Setter>
              </Style>
              <Style x:Key="Progress" TargetType="ProgressBar">
                <Setter Property="Template">
                  <Setter.Value>
                    <ControlTemplate TargetType="ProgressBar">
                      <Grid>
                        <Border CornerRadius="2" Background="{{C(p.Track)}}" Height="2" VerticalAlignment="Center"/>
                        <Border x:Name="PART_Track"/>
                        <Border x:Name="PART_Indicator" CornerRadius="2" Background="{{C(p.Accent)}}" HorizontalAlignment="Left"/>
                      </Grid>
                    </ControlTemplate>
                  </Setter.Value>
                </Setter>
              </Style>
            </ResourceDictionary>
            """;
        return (ResourceDictionary)XamlReader.Parse(xaml);
    }
}

/// <summary>Windows 11's colors for the current light or dark mode, with the user's accent color.</summary>
internal sealed record Palette(bool Dark, bool Mica, SolidColorBrush Base, SolidColorBrush Fg, SolidColorBrush Sub, SolidColorBrush Card,
    SolidColorBrush CardStroke, SolidColorBrush Divider, SolidColorBrush Bar, SolidColorBrush Control, SolidColorBrush ControlHover,
    SolidColorBrush ControlPressed, SolidColorBrush ControlStroke, SolidColorBrush Track, SolidColorBrush Accent, SolidColorBrush AccentHover,
    SolidColorBrush AccentPressed, SolidColorBrush OnAccent, SolidColorBrush Good, SolidColorBrush Caution, SolidColorBrush Critical)
{
    public static Palette Current()
    {
        bool dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        bool mica = Environment.OSVersion.Version.Build >= 22000; // Windows 11
        var accent = ReadAccent(dark);
        static SolidColorBrush B(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; b.Freeze(); return b; }
        static SolidColorBrush C(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        return dark
            ? new(true, mica, B("#202020"), B("#FFFFFF"), B("#C5C5C5"), B("#0DFFFFFF"), B("#19000000"), B("#15FFFFFF"), B("#1A000000"),
                B("#0FFFFFFF"), B("#15FFFFFF"), B("#08FFFFFF"), B("#18FFFFFF"), B("#33FFFFFF"),
                C(accent), C(Mix(accent, Colors.Black, 0.1)), C(Mix(accent, Colors.Black, 0.2)), B("#000000"), B("#6CCB5F"), B("#FCE100"), B("#FF99A4"))
            : new(false, mica, B("#F3F3F3"), B("#1B1B1B"), B("#5C5C5C"), B("#B3FFFFFF"), B("#0F000000"), B("#0F000000"), B("#0A000000"),
                B("#B3FFFFFF"), B("#80F9F9F9"), B("#4DF9F9F9"), B("#29000000"), B("#33000000"),
                C(accent), C(Mix(accent, Colors.White, 0.1)), C(Mix(accent, Colors.White, 0.2)), B("#FFFFFF"), B("#0F7B0F"), B("#9D5D00"), B("#C42B1C"));
    }

    /// <summary>The accent shade Windows itself uses on buttons: lighter in dark mode, darker in light mode.</summary>
    private static Color ReadAccent(bool dark)
    {
        try
        {
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette", null) is byte[] p && p.Length >= 32)
                return dark ? Color.FromRgb(p[4], p[5], p[6]) : Color.FromRgb(p[16], p[17], p[18]); // "light 2" / "dark 1"
        }
        catch (Exception) { }
        return dark ? Color.FromRgb(0x60, 0xCD, 0xFF) : Color.FromRgb(0x00, 0x5F, 0xB8);
    }
}
