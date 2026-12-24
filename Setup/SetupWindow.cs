using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Laggy;
using Microsoft.Win32;

namespace LaggySetup;

/// <summary>
/// The setup window, in Laggy's own look: one rounded plum shape, a notched card with the gauge on the left, the page on
/// the right. Pages: choose (install, update or remove), working, done. The gauge's needle shows how far the job is.
/// </summary>
internal sealed partial class SetupWindow : Window
{
    private static readonly FontFamily Outfit = new(new Uri("pack://application:,,,/"), "./Fonts/#Outfit, Segoe UI");
    private readonly bool _uninstall;
    private readonly StackPanel _page = new();
    private readonly StackPanel _commands = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Gauge _gauge;
    private readonly TextBlock _big = new() { FontSize = 40, FontWeight = FontWeights.Bold, LineHeight = 44, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
    private readonly TextBlock _small = new() { FontSize = 16, FontWeight = FontWeights.Medium, Margin = new Thickness(1, 2, 0, 0) };
    private readonly Button _close;
    private string _folder;
    private bool _busy;

    public SetupWindow(bool uninstall)
    {
        _uninstall = uninstall;
        _folder = Installer.Existing()?.Folder ?? Installer.DefaultFolder;
        Title = uninstall ? "Remove Laggy" : "Laggy Setup";
        Width = 820;
        Height = 516;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = Outfit;
        FontSize = 15;
        Foreground = Theme.Fg;
        Icon = Logo();
        UseLayoutRounding = true;
        Resources.MergedDictionaries.Add(Styles());
        TaskbarItemInfo = new TaskbarItemInfo();
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 72, GlassFrameThickness = new Thickness(0), ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(0),
        });

        // The card: yellow when Laggy comes, grey when it goes.
        var ink = uninstall ? Theme.Fg : Theme.OnAccent;
        _gauge = new Gauge { Width = 164, Height = 164, Arc = ink, Needle = uninstall ? Theme.Accent : Theme.OnAccent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 74, 0, 0) };
        _big.Foreground = _small.Foreground = ink;
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(28, 0, 24, 26) };
        words.Children.Add(_big);
        words.Children.Add(_small);
        var card = new NotchCard(44, 118, 20, uninstall ? Theme.Group : NotchCard.Fade(Theme.On, Theme.Accent, 0.1, 0.8)) { Width = 270, Margin = new Thickness(24) };
        card.Body.Children.Add(_gauge);
        card.Body.Children.Add(words);
        card.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };

        var minimize = Round(Ph.Minus, "Minimize", () => WindowState = WindowState.Minimized);
        _close = Round(Ph.Close, "Close", Close);
        var caption = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 26, 28, 0) };
        caption.Children.Add(minimize);
        caption.Children.Add(_close);

        var side = new DockPanel { Margin = new Thickness(12, 76, 36, 32) };
        DockPanel.SetDock(_commands, Dock.Bottom);
        side.Children.Add(_commands);
        side.Children.Add(_page);

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.Children.Add(card);
        Grid.SetColumn(side, 1);
        root.Children.Add(side);
        Grid.SetColumn(caption, 1);
        root.Children.Add(caption);
        Content = new Border { Background = Theme.Bg, BorderBrush = Theme.Pressed, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(44), Child = root };

        if (uninstall) RemovePage();
        else if (!Installer.HasPayload) Problem("This setup file has no Laggy inside. Build it again with build-installer.ps1.", null);
        else InstallPage(Installer.Existing());
    }

    // ------------------------------------------------------------------ pages

    private void InstallPage((string Folder, string? Version)? existing)
    {
        bool update = existing != null;
        Cover("Laggy", "Version " + Installer.Version);

        var path = new TextBlock { Text = _folder, ToolTip = _folder, FontSize = 14, Foreground = Theme.Sub, TextTrimming = TextTrimming.CharacterEllipsis };
        var place = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        place.Children.Add(new TextBlock { Text = "Install location", FontWeight = FontWeights.Medium, Margin = new Thickness(0, 0, 0, 2) });
        place.Children.Add(path);
        var location = new DockPanel { Margin = new Thickness(22, 14, 20, 14), MinHeight = 44 };
        if (!update) // an update stays where Laggy already is
        {
            var browse = Button("Change", false, () =>
            {
                var dialog = new OpenFolderDialog { Title = "Choose where to install Laggy", InitialDirectory = Directory.Exists(_folder) ? _folder : Installer.DefaultFolder };
                if (dialog.ShowDialog(this) != true) return;
                // Into its own folder, so uninstalling never removes anything else that lives there.
                _folder = Path.GetFileName(dialog.FolderName.TrimEnd('\\')).Equals(Installer.AppName, StringComparison.OrdinalIgnoreCase)
                    ? dialog.FolderName : Path.Combine(dialog.FolderName, Installer.AppName);
                path.Text = _folder;
                path.ToolTip = _folder;
            });
            AutomationProperties.SetName(browse, "Change the install location");
            browse.Margin = new Thickness(16, 0, 0, 0);
            DockPanel.SetDock(browse, Dock.Right);
            location.Children.Add(browse);
        }
        location.Children.Add(place);

        var desktop = Switch("Desktop shortcut", null, true);
        Show(update ? "Update Laggy" : "Install Laggy",
            existing?.Version is { } old && old != Installer.Version ? $"You have version {old}. This puts {Installer.Version} in its place."
            : update ? $"Version {Installer.Version} is already installed. This installs it again."
            : "Gaming and latency tuner for Windows.",
            Panel(location, desktop),
            Note(update
                ? "Laggy closes while it updates. Your settings stay, and so do the backups that undo its changes."
                : "Laggy runs as administrator, so Windows asks you each time it starts."));

        Commands(Button("Cancel", false, Close), Button(update ? "Update" : "Install", true, () =>
        {
            // Read on the UI thread: the job runs on a worker thread, which can't touch the controls.
            string folder = _folder;
            bool shortcut = desktop.IsChecked == true;
            Work(update ? "Updating Laggy" : "Installing Laggy", ["Closing Laggy", "Copying files", "Adding shortcuts", "Registering Laggy"],
                p => Installer.Install(folder, shortcut, p), steps => DonePage(update, steps), () => InstallPage(existing));
        }));
    }

    private void RemovePage()
    {
        Cover("Laggy", Installer.Existing()?.Version is { } version ? "Version " + version : "");
        var undo = Switch("Put back every change", "Undoes Laggy's tweaks, firewall rules and QoS policies.", true);
        var data = Switch("Delete settings and backups", "Without the backups, nothing can be undone later.", false, warns: true);
        Show("Remove Laggy", "This removes its files, shortcuts and start with Windows.",
            Panel(undo, data), Note("A Game Mode session that is still running always ends."));
        Commands(Button("Cancel", false, Close), Button("Remove", true, () =>
        {
            bool undoChanges = undo.IsChecked == true, deleteData = data.IsChecked == true; // read on the UI thread, before the worker starts
            Work("Removing Laggy", ["Closing Laggy", undoChanges ? "Putting back Laggy's changes to Windows" : "Ending Game Mode",
                    "Removing the start-with-Windows task", "Removing shortcuts", "Removing files", "Removing Laggy from Apps"],
                p => Installer.Uninstall(undoChanges, deleteData, p), RemovedPage, RemovePage);
        }));
    }

    private void Work(string title, string[] steps, Action<IProgress<(double, string)>> job, Action<UIElement> done, Action back)
    {
        var list = new StepList(steps);
        Show(title, "This window stays open until it's finished.", list.View);
        Commands();
        Cover("0%", steps[0]);
        _gauge.Measuring = true;
        Needle(0, 420);

        var progress = new Progress<(double Part, string Step)>(r =>
        {
            list.Reach(r.Part >= 1 ? null : r.Step);
            _big.Text = Math.Floor(r.Part * 100) + "%";
            _small.Text = r.Part >= 1 ? "Done" : steps.Contains(r.Step) && r.Step.Length <= 24 ? r.Step : title;
            TaskbarItemInfo.ProgressValue = r.Part;
            Needle(r.Part, 260);
        });
        TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Normal;
        SetBusy(true);
        Task.Run(() => job(progress)).ContinueWith(t =>
        {
            SetBusy(false);
            if (t.Exception?.GetBaseException() is { } ex)
            {
                TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Error;
                Problem(ex.Message, () => Work(title, steps, job, done, back), back);
            }
            else
            {
                TaskbarItemInfo.ProgressState = TaskbarItemProgressState.None;
                done(list.View);
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void DonePage(bool update, UIElement steps)
    {
        Cover("Laggy", "Version " + Installer.Version);
        Show(update ? "Laggy is updated" : "Laggy is installed", "Find it in the Start menu any time.", steps);
        Commands(Button("Close", false, Close), Button("Open Laggy", true, () =>
        {
            try { Installer.Launch(_folder); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            Close();
        }));
    }

    private void RemovedPage(UIElement steps)
    {
        Cover("Laggy", "Removed");
        Show("Laggy is removed", "A few files still in use go away at the next restart.", steps);
        Commands(Button("Close", true, Close));
    }

    /// <summary>The needle stays where the job stopped.</summary>
    private void Problem(string message, Action? retry, Action? back = null)
    {
        if (retry == null) Cover("Laggy", "");
        else _small.Text = "Stopped";
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, LineHeight = 21, Foreground = Theme.Fg };
        var scroll = new ScrollViewer { Content = text, MaxHeight = 176, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(22, 18, 18, 18), Focusable = false };
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Assertive);
        var panel = Panel(scroll);
        panel.Background = Theme.CriticalSoft;
        text.Foreground = Theme.Critical;
        Show("Setup stopped", null, panel);
        if (retry == null) Commands(Button("Close", true, Close));
        else Commands(Button("Back", false, () =>
        {
            TaskbarItemInfo.ProgressState = TaskbarItemProgressState.None;
            back!();
        }), Button("Try again", true, retry));
    }

    // ------------------------------------------------------------------ parts

    private static bool Motion => SystemParameters.ClientAreaAnimation;

    /// <summary>The words on the card. The needle goes back to where the logo has it.</summary>
    private void Cover(string big, string small)
    {
        (_big.Text, _small.Text) = (big, small);
        _gauge.Measuring = false;
        Needle(Gauge.Rest, 420);
    }

    private void Needle(double to, int milliseconds)
    {
        if (Motion) _gauge.BeginAnimation(Gauge.ValueProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 4 } });
        else _gauge.Value = to;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _close.IsEnabled = !busy;
    }

    private void Show(string title, string? text, params UIElement[] parts)
    {
        _page.Children.Clear();
        _page.Children.Add(new TextBlock { Text = title, FontSize = 34, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, text == null ? 20 : 4) });
        if (text != null) _page.Children.Add(new TextBlock { Text = text, FontSize = 16, Foreground = Theme.Sub, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(1, 0, 0, 22) });
        foreach (var part in parts) _page.Children.Add(part);
    }

    private static Border Panel(params UIElement[] rows)
    {
        var stack = new StackPanel();
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0) stack.Children.Add(new Border { Height = 1, Background = Theme.Stroke, Opacity = 0.55, Margin = new Thickness(22, 0, 22, 0) });
            stack.Children.Add(rows[i]);
        }
        return new Border { Background = Theme.Group, CornerRadius = new CornerRadius(26), Child = stack };
    }

    /// <summary>A whole row that switches: its words on the left, the switch on the right.</summary>
    private CheckBox Switch(string title, string? text, bool on, bool warns = false)
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.Medium });
        if (text != null) words.Children.Add(new TextBlock { Text = text, FontSize = 14, Foreground = Theme.Sub, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        var box = new CheckBox { Content = words, IsChecked = on, Style = (Style)Resources["Switch"] };
        AutomationProperties.SetName(box, title);
        if (warns && words.Children[^1] is TextBlock warning)
        {
            box.Checked += (_, _) => warning.Foreground = Theme.Caution;
            box.Unchecked += (_, _) => warning.Foreground = Theme.Sub;
        }
        if (text != null) AutomationProperties.SetHelpText(box, text);
        return box;
    }

    private static TextBlock Note(string text) =>
        new() { Text = text, FontSize = 14, Foreground = Theme.Dim, TextWrapping = TextWrapping.Wrap, LineHeight = 19, Margin = new Thickness(2, 16, 0, 0) };

    private Button Button(string text, bool primary, Action click)
    {
        var b = new Button { Content = text, Style = (Style)Resources[primary ? "Primary" : "Quiet"], IsDefault = primary, IsCancel = text is "Cancel" or "Close" };
        b.Click += (_, _) => click();
        return b;
    }

    private Button Round(Geometry icon, string name, Action click)
    {
        var b = new Button { Content = Ph.Icon(icon, 16), ToolTip = name, Style = (Style)Resources["Round"], Margin = new Thickness(8, 0, 0, 0) };
        AutomationProperties.SetName(b, name);
        WindowChrome.SetIsHitTestVisibleInChrome(b, true);
        b.Click += (_, _) => click();
        return b;
    }

    private void Commands(params Button[] buttons)
    {
        _commands.Children.Clear();
        foreach (var b in buttons)
        {
            b.Margin = new Thickness(10, 0, 0, 0);
            b.MinWidth = 124;
            _commands.Children.Add(b);
        }
        if (buttons.Length > 0) Dispatcher.BeginInvoke(() => buttons[^1].Focus(), System.Windows.Threading.DispatcherPriority.Input);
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

    /// <summary>The steps of a job: a check on the finished ones, an arrow on the current one, the rest quiet.</summary>
    private sealed class StepList
    {
        private readonly string[] _steps;
        private readonly List<(PhIcon Check, TextBlock Text)> _rows = [];
        public Border View { get; }

        public StepList(string[] steps)
        {
            _steps = steps;
            var stack = new StackPanel { Margin = new Thickness(22, 14, 22, 14) };
            foreach (var step in steps)
            {
                var check = Ph.Icon(Ph.Check, 16, Theme.On);
                var text = new TextBlock { Text = step, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                var row = new StackPanel { Orientation = Orientation.Horizontal, Height = steps.Length > 4 ? 28 : 34 };
                row.Children.Add(check);
                row.Children.Add(text);
                stack.Children.Add(row);
                _rows.Add((check, text));
            }
            View = Panel(stack);
            Reach(steps[0]);
        }

        /// <summary>Marks everything before this step as finished; null marks all of them.</summary>
        public void Reach(string? step)
        {
            int at = step == null ? _steps.Length : Array.IndexOf(_steps, step);
            if (at < 0) return;
            for (int i = 0; i < _rows.Count; i++)
            {
                var (check, text) = _rows[i];
                check.Icon = i < at ? Ph.Check : Ph.Right;
                check.Opacity = i <= at ? 1 : 0;
                text.Foreground = i == at ? Theme.Fg : Theme.Soft;
                text.FontWeight = i == at ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
    }

    // ------------------------------------------------------------------ styles

    /// <summary>The app's white and grey pills, round caption buttons and switch (App.xaml), for this window.</summary>
    private static ResourceDictionary Styles() => (ResourceDictionary)XamlReader.Parse("""
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                            xmlns:z="clr-namespace:Laggy;assembly=LaggySetup">
          <Style x:Key="FocusPill"><Setter Property="Control.Template"><Setter.Value><ControlTemplate>
            <Border BorderBrush="{x:Static z:Theme.Accent}" BorderThickness="2" CornerRadius="26" Margin="-4"/>
          </ControlTemplate></Setter.Value></Setter></Style>
          <Style x:Key="FocusRow"><Setter Property="Control.Template"><Setter.Value><ControlTemplate>
            <Border BorderBrush="{x:Static z:Theme.Accent}" BorderThickness="2" CornerRadius="20" Margin="6"/>
          </ControlTemplate></Setter.Value></Setter></Style>
          <Style x:Key="Pill" TargetType="Button">
            <Setter Property="Height" Value="44"/>
            <Setter Property="Padding" Value="24,0"/>
            <Setter Property="FontSize" Value="16"/>
            <Setter Property="FontWeight" Value="SemiBold"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="FocusVisualStyle" Value="{StaticResource FocusPill}"/>
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
              <Border x:Name="Face" CornerRadius="22" Background="{TemplateBinding Background}">
                <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" Margin="{TemplateBinding Padding}"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Face" Property="Opacity" Value="0.45"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style x:Key="Primary" TargetType="Button" BasedOn="{StaticResource Pill}">
            <Setter Property="Background" Value="{x:Static z:Theme.Primary}"/>
            <Setter Property="Foreground" Value="{x:Static z:Theme.OnAccent}"/>
            <Style.Triggers>
              <Trigger Property="IsMouseOver" Value="True"><Setter Property="Background" Value="{x:Static z:Theme.PrimaryHover}"/></Trigger>
              <Trigger Property="IsPressed" Value="True"><Setter Property="Background" Value="{x:Static z:Theme.PrimaryPressed}"/></Trigger>
            </Style.Triggers>
          </Style>
          <Style x:Key="Quiet" TargetType="Button" BasedOn="{StaticResource Pill}">
            <Setter Property="Background" Value="{x:Static z:Theme.LayerStroke}"/>
            <Setter Property="Foreground" Value="{x:Static z:Theme.Fg}"/>
            <Style.Triggers>
              <Trigger Property="IsMouseOver" Value="True"><Setter Property="Background" Value="{x:Static z:Theme.Group}"/></Trigger>
              <Trigger Property="IsPressed" Value="True"><Setter Property="Background" Value="{x:Static z:Theme.Pressed}"/></Trigger>
            </Style.Triggers>
          </Style>
          <Style x:Key="Round" TargetType="Button" BasedOn="{StaticResource Quiet}">
            <Setter Property="Width" Value="36"/>
            <Setter Property="Height" Value="36"/>
            <Setter Property="Padding" Value="0"/>
          </Style>
          <Style x:Key="Switch" TargetType="CheckBox">
            <Setter Property="Foreground" Value="{x:Static z:Theme.Fg}"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="FocusVisualStyle" Value="{StaticResource FocusRow}"/>
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="CheckBox">
              <DockPanel Background="Transparent" MinHeight="64">
                <Grid DockPanel.Dock="Right" Width="52" Height="30" Margin="16,0,20,0" VerticalAlignment="Center">
                  <Border x:Name="Track" CornerRadius="15" Background="{x:Static z:Theme.Control}"/>
                  <Ellipse x:Name="Knob" Width="22" Height="22" Fill="#B3A9BD" HorizontalAlignment="Left" Margin="4,0,0,0"/>
                </Grid>
                <ContentPresenter Margin="22,12,0,12" VerticalAlignment="Center"/>
              </DockPanel>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Track" Property="Background" Value="{x:Static z:Theme.Pressed}"/></Trigger>
                <Trigger Property="IsChecked" Value="True">
                  <Setter TargetName="Track" Property="Background" Value="{x:Static z:Theme.On}"/>
                  <Setter TargetName="Knob" Property="Fill" Value="{x:Static z:Theme.Bg}"/>
                  <Setter TargetName="Knob" Property="HorizontalAlignment" Value="Right"/>
                  <Setter TargetName="Knob" Property="Margin" Value="0,0,4,0"/>
                </Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
        </ResourceDictionary>
        """);
}
