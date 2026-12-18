using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Markup;
using Microsoft.Win32;
using Path = System.IO.Path;
using static JellyfinEncoder.Ui;

namespace JellyfinEncoder;

/// <summary>
/// Teams/Outlook-style layout: a left navigation rail (Analyzer / Converter / Settings), light cards on a soft grey canvas,
/// a drop zone, a queue with the current file on top and finished files below, and a Settings page of toggles.
/// The window is built in code (no XAML, except the two small row templates).
/// </summary>
public sealed class MainWindow : Window
{
    private static readonly int[] WidthChoices = { 1920, 1600, 1280, 1024, 854 };

    private const string QueueRowXaml = @"
<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"">
  <Grid Margin=""0,6"">
    <Grid.ColumnDefinitions><ColumnDefinition Width=""Auto""/><ColumnDefinition Width=""*""/></Grid.ColumnDefinitions>
    <Border Width=""10"" Height=""10"" CornerRadius=""5"" Margin=""0,0,12,0"" VerticalAlignment=""Center"" Background=""{Binding DotBrush}""/>
    <StackPanel Grid.Column=""1"">
      <TextBlock Text=""{Binding Name}"" FontSize=""14"" FontWeight=""SemiBold"" Foreground=""{DynamicResource TextMain}""/>
      <TextBlock Text=""{Binding StatusText}"" FontSize=""12"" Foreground=""{DynamicResource TextDim}"" Margin=""0,3,0,0""/>
      <ProgressBar Minimum=""0"" Maximum=""1"" Height=""4"" Margin=""0,3,0,0"" Value=""{Binding Progress}"" Visibility=""{Binding ProgressVisibility}""/>
    </StackPanel>
  </Grid>
</DataTemplate>";

    private const string ResultColumns = "2.2*,90,170,170,130,110";

    private const string ResultRowXaml = @"
<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"">
  <Grid Margin=""0,4"">
    <Grid.ColumnDefinitions>
      <ColumnDefinition Width=""2.2*""/><ColumnDefinition Width=""90""/><ColumnDefinition Width=""170""/>
      <ColumnDefinition Width=""170""/><ColumnDefinition Width=""130""/><ColumnDefinition Width=""110""/>
    </Grid.ColumnDefinitions>
    <StackPanel VerticalAlignment=""Center"">
      <TextBlock Text=""{Binding Title}"" FontSize=""14"" FontWeight=""SemiBold"" Foreground=""{DynamicResource TextMain}""/>
      <TextBlock Text=""{Binding Subtitle}"" FontSize=""11"" Foreground=""{DynamicResource TextDim}""/>
    </StackPanel>
    <TextBlock Grid.Column=""1"" Text=""{Binding ScoreText}"" FontSize=""16"" FontWeight=""SemiBold"" Foreground=""{Binding ScoreBrush}"" VerticalAlignment=""Center""/>
    <TextBlock Grid.Column=""2"" Text=""{Binding SizeText}"" FontSize=""14"" Foreground=""{DynamicResource TextMain}"" VerticalAlignment=""Center""/>
    <TextBlock Grid.Column=""3"" Text=""{Binding NoAudioText}"" FontSize=""14"" Foreground=""{DynamicResource TextDim}"" VerticalAlignment=""Center""/>
    <TextBlock Grid.Column=""4"" Text=""{Binding SpeedText}"" FontSize=""12"" Foreground=""{DynamicResource TextDim}"" VerticalAlignment=""Center""/>
    <TextBlock Grid.Column=""5"" Text=""{Binding ResolutionText}"" FontSize=""12"" Foreground=""{DynamicResource TextDim}"" VerticalAlignment=""Center""/>
  </Grid>
</DataTemplate>";

    // ---- pages / navigation
    private Grid _analyzePage = null!;
    private UIElement _settingsPage = null!;
    private readonly List<Button> _navButtons = new();
    private RunnerView _runner = null!;

    // ---- analyze page
    private readonly ObservableCollection<QueueItem> _queue = new();
    private readonly ObservableCollection<ResultRow> _resultRows = new();
    private TextBlock _queueCount = null!;
    private ProgressBar _overallBar = null!;
    private TextBlock _statusText = null!;
    private Button _btnAnalyze = null!;
    private Button _btnCancel = null!;
    private ListBox _results = null!;
    private TextBox _detail = null!;
    private TextBox _log = null!;
    private CancellationTokenSource? _cts;

    // ---- progress tracking for the file that is running
    private QueueItem? _current;
    private int _currentIndex, _totalFiles;
    private DateTime _currentStart;

    // ---- settings page controls
    private CheckBox _tX265 = null!, _tAv1 = null!, _tGib = null!, _tDownscale = null!, _tGrain = null!,
                     _tDenoise = null!, _tQuick = null!, _tHandBrake = null!;
    private ComboBox _cmbTheme = null!;
    private TextBox _numSize = null!, _numMinScore = null!, _numAudio = null!, _numGrain = null!, _numSamples = null!;
    private ComboBox _cmbWidth = null!;
    private ComboBox _cmbTexture = null!;
    private ComboBox _cmbScale = null!;
    private Grid _scaleRoot = null!;
    private readonly ScaleTransform _scale = new(1, 1);
    private static readonly int[] ScaleChoices = { 80, 90, 100, 110, 125, 150 };

    public MainWindow()
    {
        Title = "JellyfinEncoder";
        Width = 1180;
        Height = 840;
        MinWidth = 920;
        MinHeight = 620;
        SetResourceReference(BackgroundProperty, "PageBg");
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        var icon = LoadEmbeddedPng();
        if (icon != null) Icon = icon;

        Ui.InstallStyles();
        BuildUi();
        ApplySettings(SettingsStore.Load());

        SourceInitialized += (_, _) => ApplyTitleBar();
        AllowDrop = true;
        PreviewDragOver += OnDragOver;
        PreviewDrop += OnDrop;
        Closing += (_, _) =>
        {
            Guard(() => SettingsStore.Save(ReadSettings()), "Save settings");
            _cts?.Cancel();
            _runner.StopActive();
        };
    }

    // =====================================================================================================
    // small UI helpers
    // =====================================================================================================
    private static TextBlock T(string text, double size = 14, FontWeight? weight = null,
                               string colorKey = "TextMain", bool wrap = false)
    {
        var t = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = weight ?? FontWeights.Normal,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, colorKey);
        return t;
    }

    private static Border Card(UIElement child, double pad = 18)
    {
        var card = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(pad),
            Child = child
        };
        // Bound by key so the card follows theme changes even after its brush is replaced.
        card.SetResourceReference(Border.BackgroundProperty, "CardBg");
        card.SetResourceReference(Border.BorderBrushProperty, "Stroke");
        return card;
    }

    private static Button MakeButton(string text, bool accent = false, double minWidth = 0)
    {
        var b = new Button
        {
            Content = text,
            MinWidth = minWidth,
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 0, 0),
        };
        // Bound by key so buttons repaint when the theme changes.
        b.SetResourceReference(Control.BackgroundProperty, accent ? "Accent" : "CardBg");
        b.SetResourceReference(Control.BorderBrushProperty, accent ? "Accent" : "Stroke");
        if (accent) b.Foreground = Brushes.White;
        else b.SetResourceReference(Control.ForegroundProperty, "TextMain");
        return b;
    }

    private static Grid SettingRow(string title, string? hint, FrameworkElement control)
    {
        var g = MakeGrid("*,Auto");
        g.Margin = new Thickness(0, 8, 0, 8);
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(T(title));
        if (hint != null)
        {
            var h = T(hint, 12, FontWeights.Normal, "TextDim", true);
            h.Margin = new Thickness(0, 2, 0, 0);
            left.Children.Add(h);
        }
        g.Children.Add(left);
        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        return g;
    }

    private static Border Section(string title, params UIElement[] rows)
    {
        var sp = new StackPanel();
        var head = T(title, 16, FontWeights.SemiBold);
        head.Margin = new Thickness(0, 0, 0, 4);
        sp.Children.Add(head);
        foreach (var r in rows) sp.Children.Add(r);
        return Card(sp);
    }

    /// <summary>Numeric entry box. Values are read with <see cref="Dec"/>, which clamps them to the allowed range.</summary>
    private static TextBox Num() => new()
    {
        Width = 150,
        HorizontalContentAlignment = HorizontalAlignment.Right,
        VerticalContentAlignment = VerticalAlignment.Center,
        Padding = new Thickness(6, 3, 6, 3)
    };

    private static void SetNum(TextBox box, double value, string format) =>
        box.Text = value.ToString(format, CultureInfo.CurrentCulture);

    private static decimal Dec(TextBox box, decimal min, decimal max, decimal fallback)
    {
        if (!decimal.TryParse(box.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var v)) v = fallback;
        return Math.Clamp(v, min, max);
    }

    /// <summary>Runs on the UI thread; an error in an update is logged and shown instead of closing the program.</summary>
    private void UI(Action a) => Dispatcher.BeginInvoke(new Action(() =>
    {
        try { a(); }
        catch (Exception ex) { ReportError("screen update", ex); }
    }));

    private void Guard(Action a, string what)
    {
        try { a(); }
        catch (Exception ex) { ReportError(what, ex); }
    }

    private void ReportError(string what, Exception ex)
    {
        CrashLog.Write(what, ex);
        try
        {
            _log.Text = (_log.Text ?? "") + $"ERROR ({what}): {ex.Message}\n(details are in {CrashLog.FilePath})\n";
            _statusText.Text = $"Something went wrong ({what}): {ex.Message}";
        }
        catch { /* the window may be closing */ }
    }

    private void SetStatus(string text) => _statusText.Text = text;

    private void ApplyThemeMode(int mode)
    {
        Ui.ApplyMode(mode);
        ApplyTitleBar();
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Makes the Windows title bar follow the app theme (DWMWA_USE_IMMERSIVE_DARK_MODE).</summary>
    private void ApplyTitleBar()
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int dark = Ui.IsDark ? 1 : 0;
        try { DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)); } catch { }
    }

    // =====================================================================================================
    // layout
    // =====================================================================================================
    private void BuildUi()
    {
        var root = MakeGrid("190,*");

        // ---- left navigation rail
        var rail = MakeGrid("*", "Auto,*,Auto");
        rail.Margin = new Thickness(10, 18, 10, 18);
        var top = new StackPanel();
        var logo = LoadEmbeddedPng();
        if (logo != null)
            top.Children.Add(new Image { Source = logo, Width = 60, Height = 60, Margin = new Thickness(0, 0, 0, 18), HorizontalAlignment = HorizontalAlignment.Center });
        var middle = new StackPanel();
        var analyzeBtn = NavButton("\uE721", "Analyzer", () => ShowPage(0));
        var converterBtn = NavButton("\uE714", "Converter", () => ShowPage(1));
        var settingsBtn = NavButton("\uE713", "Settings", () => ShowPage(2));
        _navButtons.AddRange(new[] { analyzeBtn, converterBtn, settingsBtn });
        middle.Children.Add(analyzeBtn);
        middle.Children.Add(converterBtn);
        Grid.SetRow(top, 0);
        Grid.SetRow(middle, 1);
        Grid.SetRow(settingsBtn, 2);
        rail.Children.Add(top);
        rail.Children.Add(middle);
        rail.Children.Add(settingsBtn);
        var railBorder = new Border { Child = rail };
        railBorder.SetResourceReference(Border.BackgroundProperty, "RailBg");
        Grid.SetColumn(railBorder, 0);
        root.Children.Add(railBorder);

        // ---- pages
        _analyzePage = BuildAnalyzePage();
        _runner = new RunnerView { Visibility = Visibility.Collapsed };
        _settingsPage = BuildSettingsPage();
        _settingsPage.Visibility = Visibility.Collapsed;
        var host = new Grid();
        host.Children.Add(_analyzePage);
        host.Children.Add(_runner);
        host.Children.Add(_settingsPage);
        Grid.SetColumn(host, 1);
        root.Children.Add(host);
        _scaleRoot = root;
        root.LayoutTransform = _scale;
        Content = root;

        ShowPage(0);
    }

    private void ShowPage(int page)
    {
        for (int i = 0; i < _navButtons.Count; i++)
        {
            if (i == page) _navButtons[i].SetResourceReference(Control.BackgroundProperty, "AccentSoft");
            else _navButtons[i].Background = Brushes.Transparent;
        }
        _analyzePage.Visibility = Vis(page == 0);
        _runner.Visibility = Vis(page == 1);
        _settingsPage.Visibility = Vis(page == 2);
    }

    private static Button NavButton(string glyph, string text, Action onClick)
    {
        var b = new Button
        {
            Content = HStack(14,
                new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 20, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = text, FontSize = 16, VerticalAlignment = VerticalAlignment.Center }),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 4, 0, 4),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        b.SetResourceReference(Control.ForegroundProperty, "TextMain");
        b.Click += (_, _) => onClick();
        return b;
    }

    // ----------------------------------------------------------------------------------------- Analyze
    private Grid BuildAnalyzePage()
    {
        var page = VStack(16,
            T("Analyze", 26, FontWeights.SemiBold),
            T("Drop videos here to find the best x265 and AV1 settings for each one.", 13, FontWeights.Normal, "TextDim"),
            BuildDropZone(),
            BuildQueueCard(),
            BuildRunCard(),
            BuildResultsCard(),
            BuildLogCard());
        page.Margin = new Thickness(28, 24, 28, 24);
        var scroll = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.SetResourceReference(Control.BackgroundProperty, "PageBg");
        var holder = new Grid();
        holder.Children.Add(scroll);
        return holder;
    }

    private UIElement BuildDropZone()
    {
        var title = T("Drop video files or folders here", 18, FontWeights.SemiBold);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        var sub = T("MKV, MP4, AVI, MOV, TS and more. Folders are searched for videos.", 12, FontWeights.Normal, "TextDim");
        sub.HorizontalAlignment = HorizontalAlignment.Center;

        var addFiles = MakeButton("Add files...", true, 100);
        addFiles.Click += (_, _) => Guard(PickFiles, "Add files");
        var addFolder = MakeButton("Add folder...", false, 100);
        addFolder.Click += (_, _) => Guard(PickFolder, "Add folder");
        var buttons = HStack(10, addFiles, addFolder);
        buttons.HorizontalAlignment = HorizontalAlignment.Center;

        var sp = VStack(10, title, sub, buttons);
        sp.HorizontalAlignment = HorizontalAlignment.Center;

        var card = Card(sp, 30);
        card.SetResourceReference(Border.BorderBrushProperty, "AccentSoft");
        card.BorderThickness = new Thickness(2);
        return card;
    }

    private UIElement BuildQueueCard()
    {
        var head = MakeGrid("*,Auto,Auto");
        head.Children.Add(T("Queue", 16, FontWeights.SemiBold));
        _queueCount = T("0 videos", 12, FontWeights.Normal, "TextDim");
        _queueCount.Margin = new Thickness(0, 0, 12, 0);
        Grid.SetColumn(_queueCount, 1);
        head.Children.Add(_queueCount);
        var clear = MakeButton("Clear");
        clear.Click += (_, _) => Guard(() =>
        {
            if (!_btnAnalyze.IsEnabled) return;                      // not while an analysis is running
            _queue.Clear();
            _current = null;
            UpdateQueueHeader();
            SetStatus("Queue cleared. Add a video to begin.");
        }, "Clear queue");
        Grid.SetColumn(clear, 2);
        head.Children.Add(clear);

        var list = new ItemsControl
        {
            ItemsSource = _queue,
            ItemTemplate = Template(QueueRowXaml)
        };
        var sp = VStack(8, head, new ScrollViewer { MaxHeight = 230, Content = list });
        return Card(sp);
    }

    private UIElement BuildRunCard()
    {
        _overallBar = new ProgressBar { Minimum = 0, Maximum = 1000, Height = 8 };
        _statusText = T("Ready. Add a video to begin.", 13, FontWeights.Normal, "TextDim");

        _btnAnalyze = MakeButton("Analyze", true, 110);
        _btnAnalyze.Click += (_, _) => Guard(StartAnalysis, "Analyze");
        _btnCancel = MakeButton("Cancel", false, 90);
        _btnCancel.IsEnabled = false;
        _btnCancel.Click += (_, _) => Guard(() => _cts?.Cancel(), "Cancel");

        var g = MakeGrid("*,Auto", "Auto,Auto");
        var left = VStack(8, _statusText, _overallBar);
        left.Margin = new Thickness(0, 0, 16, 0);
        g.Children.Add(left);
        var buttons = HStack(8, _btnAnalyze, _btnCancel);
        Grid.SetColumn(buttons, 1);
        g.Children.Add(buttons);
        return Card(g);
    }

    private UIElement BuildResultsCard()
    {
        var head = MakeGrid("*,Auto");
        head.Children.Add(T("Results", 16, FontWeights.SemiBold));
        var send = MakeButton("Send to converter", false);
        send.Margin = new Thickness(0, 0, 8, 0);
        send.Click += (_, _) => Guard(SendToConverter, "Send to converter");
        var copyFf = MakeButton("Copy ffmpeg command", true);
        copyFf.Margin = new Thickness(0, 0, 8, 0);
        copyFf.Click += (_, _) => Guard(() => CopyOption(o => o.FfmpegCommand), "Copy command");
        var copyHb = MakeButton("Copy HandBrake command");
        copyHb.Click += (_, _) => Guard(() => CopyOption(o => o.HandBrakeCommand), "Copy command");
        var buttons = HStack(0, send, copyFf, copyHb);
        Grid.SetColumn(buttons, 1);
        head.Children.Add(buttons);

        _results = new ListBox
        {
            ItemsSource = _resultRows,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            MaxHeight = 380,
            ItemTemplate = Template(ResultRowXaml),
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        _results.SelectionChanged += (_, _) => Guard(ShowDetail, "Show details");

        _detail = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 130,
            FontSize = 12,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        var sp = VStack(8, head, BuildResultHeader(), _results, _detail);
        return Card(sp);
    }

    private static Grid BuildResultHeader()
    {
        var g = MakeGrid(ResultColumns);
        g.Margin = new Thickness(12, 4, 12, 0);
        string[] heads = { "Option", "Score", "Size with audio", "Size without audio", "Speed / time", "Resolution" };
        for (int i = 0; i < heads.Length; i++)
        {
            var t = T(heads[i], 11, FontWeights.SemiBold, "TextDim");
            Grid.SetColumn(t, i);
            g.Children.Add(t);
        }
        return g;
    }

    private UIElement BuildLogCard()
    {
        _log = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 170,
            FontSize = 12,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var expander = new Expander { Header = "Log", Content = _log };
        return Card(expander);
    }

    // ----------------------------------------------------------------------------------------- Settings
    private UIElement BuildSettingsPage()
    {
        _tX265 = new CheckBox();
        _tAv1 = new CheckBox();
        _numSize = Num();
        _tGib = new CheckBox();
        _numAudio = Num();
        _numMinScore = Num();
        _tDownscale = new CheckBox();
        _cmbWidth = new ComboBox
        {
            ItemsSource = new[] { "1920 (1080p)", "1600 (900p)", "1280 (720p)", "1024 (576p)", "854 (480p)" },
            Width = 150
        };
        _cmbTexture = new ComboBox
        {
            ItemsSource = new[] { "Off", "Moderate (AC bias 1.0)", "Strong (grainy film)" },
            Width = 190
        };
        _tGrain = new CheckBox();
        _numGrain = Num();
        _tDenoise = new CheckBox();
        _numSamples = Num();
        _tQuick = new CheckBox();
        _tHandBrake = new CheckBox();
        _cmbTheme = new ComboBox
        {
            ItemsSource = new[] { "Follow Windows", "Light", "Dark" },
            Width = 190
        };
        _cmbTheme.SelectionChanged += (_, _) => Guard(() => ApplyThemeMode(Math.Max(0, _cmbTheme.SelectedIndex)), "Theme");
        _cmbScale = new ComboBox
        {
            ItemsSource = ScaleChoices.Select(p => p + "%").ToArray(),
            Width = 190
        };
        _cmbScale.SelectionChanged += (_, _) => Guard(() => SetUiScale(ScaleChoices[Math.Clamp(_cmbScale.SelectedIndex, 0, ScaleChoices.Length - 1)]), "UI scale");
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Closed += (_, _) => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

        _tDownscale.Click += (_, _) => UpdateSettingsEnabled();
        _tGrain.Click += (_, _) => UpdateSettingsEnabled();

        var reset = MakeButton("Reset to defaults");
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        reset.Click += (_, _) => Guard(() => ApplySettings(new Settings()), "Reset settings");

        var page = VStack(16,
            T("Settings", 26, FontWeights.SemiBold),
            T("Changes are used the next time you press Analyze and are remembered between runs.", 13, FontWeights.Normal, "TextDim"),
            Section("Codecs",
                SettingRow("x265 (HEVC)", "Test and write ffmpeg commands for x265.", _tX265),
                SettingRow("AV1 (SVT-AV1)", "Test and write ffmpeg commands for AV1.", _tAv1)),
            Section("Size target",
                SettingRow("Size per movie (GB)", "The limit for the file WITH audio. Quality is never softened to hit it.", _numSize),
                SettingRow("Use GiB (Windows Explorer units)", "Explorer shows GiB but calls it GB.", _tGib),
                SettingRow("Audio tracks kept", "Counted in the size totals (the first N tracks).", _numAudio),
                SettingRow("Minimum score for \"Best size\"", "1-10. 7 means good, 10 means looks identical to the original.", _numMinScore)),
            Section("Resolution",
                SettingRow("Allow downscaling to fit the size", "Off = every option keeps the source size. Never upscales.", _tDownscale),
                SettingRow("Smallest width allowed", "Downscaling never goes below this width.", _cmbWidth)),
            Section("AV1 film grain",
                SettingRow("Use film grain synthesis", "OFF by default. AV1 only. Synthetic grain lowers the quality scores.", _tGrain),
                SettingRow("Grain level (1-50)", "About 8 for live action, about 4 for animation.", _numGrain),
                SettingRow("Denoise before adding grain", "Off by default (the SVT-AV1 suggested starting point).", _tDenoise)),
            Section("AV1 detail",
                SettingRow("Texture and grain retention", "Keeps real grain and texture by encoding it, instead of synthesizing grain. Off by default. Needs SVT-AV1 4.x; the scores may look lower even when it looks better.", _cmbTexture)),
            Section("Analysis",
                SettingRow("Samples per video", "More samples are more accurate and slower.", _numSamples),
                SettingRow("Quick mode", "Faster presets and fewer samples. Rougher answers.", _tQuick)),
            Section("Appearance",
                SettingRow("Theme", "Follow Windows switches with your system light or dark mode, or pick one here.", _cmbTheme),
                SettingRow("Interface size", "Scales all text and controls. The window can still be resized.", _cmbScale)),
            Section("Output",
                SettingRow("Also list HandBrake commands", "In the .encode-options.txt file. ffmpeg commands are always included.", _tHandBrake)),
            reset);
        page.Margin = new Thickness(28, 24, 28, 24);
        var scroll = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var holder = new Grid();
        holder.Children.Add(scroll);
        return holder;
    }

    private void UpdateSettingsEnabled()
    {
        _cmbWidth.IsEnabled = _tDownscale.IsChecked == true;
        bool grain = _tGrain.IsChecked == true;
        _numGrain.IsEnabled = grain;
        _tDenoise.IsEnabled = grain;
    }

    // =====================================================================================================
    // settings <-> controls
    // =====================================================================================================
    private void ApplySettings(Settings s)
    {
        _tX265.IsChecked = s.UseX265;
        _tAv1.IsChecked = s.UseAv1;
        SetNum(_numSize, s.SizeGb, "0.00");
        _tGib.IsChecked = s.Gib;
        SetNum(_numAudio, s.AudioTracks, "0");
        SetNum(_numMinScore, s.MinScore, "0.0");
        _tDownscale.IsChecked = s.AllowDownscale;
        int wi = Array.IndexOf(WidthChoices, s.MinWidth);
        _cmbWidth.SelectedIndex = wi >= 0 ? wi : 2;
        _cmbTexture.SelectedIndex = Math.Clamp(s.Av1Texture, 0, 2);
        _tGrain.IsChecked = s.FilmGrain > 0;
        SetNum(_numGrain, s.FilmGrain > 0 ? s.FilmGrain : 8, "0");
        _tDenoise.IsChecked = s.FilmGrain > 0 && s.FilmGrainDenoise;
        SetNum(_numSamples, s.Samples, "0");
        _tQuick.IsChecked = s.Quick;
        _tHandBrake.IsChecked = s.IncludeHandBrake;
        _cmbTheme.SelectedIndex = Math.Clamp(s.ThemeMode, 0, 2);
        ApplyThemeMode(s.ThemeMode);
        int si = Array.IndexOf(ScaleChoices, s.UiScale);
        _cmbScale.SelectedIndex = si >= 0 ? si : 2;
        SetUiScale(s.UiScale);
        UpdateSettingsEnabled();
    }

    private Settings ReadSettings()
    {
        bool grain = _tGrain.IsChecked == true;
        return new Settings
        {
            UseX265 = _tX265.IsChecked == true,
            UseAv1 = _tAv1.IsChecked == true,
            SizeGb = (double)Dec(_numSize, 0.1m, 200m, 1.6m),
            Gib = _tGib.IsChecked == true,
            AudioTracks = (int)Dec(_numAudio, 0m, 8m, 1m),
            MinScore = (double)Dec(_numMinScore, 1m, 10m, 7m),
            AllowDownscale = _tDownscale.IsChecked == true,
            MinWidth = WidthChoices[Math.Clamp(_cmbWidth.SelectedIndex, 0, WidthChoices.Length - 1)],
            FilmGrain = grain ? (int)Dec(_numGrain, 1m, 50m, 8m) : 0,             // OFF unless switched on
            FilmGrainDenoise = grain && _tDenoise.IsChecked == true,
            Av1Texture = Math.Max(0, _cmbTexture.SelectedIndex),
            Samples = (int)Dec(_numSamples, 1m, 10m, 3m),
            Quick = _tQuick.IsChecked == true,
            IncludeHandBrake = _tHandBrake.IsChecked == true,
            ThemeMode = Math.Max(0, _cmbTheme.SelectedIndex),
            UiScale = ScaleChoices[Math.Clamp(_cmbScale.SelectedIndex, 0, ScaleChoices.Length - 1)]
        };
    }

    private void SetUiScale(int percent)
    {
        _scale.ScaleX = _scale.ScaleY = percent / 100.0;
    }

    // =====================================================================================================
    // queue
    // =====================================================================================================
    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e) => Guard(() =>
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] items) return;
        foreach (var item in items) AddPath(item);
        ShowPage(0);
        e.Handled = true;
    }, "Drop files");

    private void PickFiles()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose videos",
            Multiselect = true,
            Filter = "Video files|" + string.Join(";", Batch.VideoExtensions.Select(e => "*" + e)) + "|All files|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var p in dlg.FileNames) AddPath(p);
    }

    private void PickFolder()
    {
        var dlg = new OpenFolderDialog { Title = "Choose a folder of videos" };
        if (dlg.ShowDialog(this) != true) return;
        AddPath(dlg.FolderName);
    }

    private void AddPath(string path)
    {
        foreach (var file in Batch.Collect(new[] { path }))
            if (!_queue.Any(q => string.Equals(q.FullPath, file, StringComparison.OrdinalIgnoreCase)))
                _queue.Add(new QueueItem(file));
        UpdateQueueHeader();
        if (_queue.Count > 0 && _btnAnalyze.IsEnabled) SetStatus($"{_queue.Count} video(s) ready. Press Analyze.");
    }

    private void UpdateQueueHeader() => _queueCount.Text = _queue.Count == 1 ? "1 video" : $"{_queue.Count} videos";

    /// <summary>Current file first, then waiting files, then finished ones.</summary>
    private void ResortQueue()
    {
        var ordered = _queue.OrderBy(q => q.Rank).ToList();      // OrderBy is stable
        if (ordered.SequenceEqual(_queue)) return;                // already in order: nothing to do
        try
        {
            for (int i = 0; i < ordered.Count; i++)
            {
                int cur = _queue.IndexOf(ordered[i]);
                if (cur != i) _queue.Move(cur, i);
            }
        }
        catch
        {
            _queue.Clear();                                       // fall back to rebuilding the list in order
            foreach (var q in ordered) _queue.Add(q);
        }
    }

    // =====================================================================================================
    // analysis
    // =====================================================================================================
    private void StartAnalysis()
    {
        if (_queue.Count == 0) { SetStatus("Add a video first (drop it here or use Add files...)."); return; }
        var s = ReadSettings();
        if (!s.UseX265 && !s.UseAv1) { SetStatus("Turn on at least one codec in Settings."); ShowPage(2); return; }
        SettingsStore.Save(s);

        foreach (var q in _queue) q.Reset();
        _current = null;
        _currentIndex = 0;
        _results.SelectedItem = null;                             // deselect first, then empty the list
        _resultRows.Clear();
        _detail.Text = "";
        _log.Text = "";
        _overallBar.Value = 0;
        _btnAnalyze.IsEnabled = false;
        _btnCancel.IsEnabled = true;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        var items = _queue.ToList();                    // processing order = the order shown right now
        _totalFiles = items.Count;
        var files = items.Select(q => q.FullPath).ToList();
        SetStatus($"Starting... {files.Count} video(s).");

        Task.Run(() =>
        {
            try
            {
                var results = Batch.Run(files, s, Log, p => UI(() => OnProgress(p)), ct,
                                        (i, state) => UI(() => OnFileState(items[i], i, state)));
                UI(() =>
                {
                    ShowResults(results);
                    SetStatus($"Done: {results.Count} of {files.Count} video(s) analyzed. A .encode-options.txt file was saved next to each video.");
                });
            }
            catch (OperationCanceledException)
            {
                UI(() =>
                {
                    foreach (var q in items.Where(q => q.State == QueueState.Running)) { q.State = QueueState.Waiting; q.StatusText = "Cancelled"; }
                    ResortQueue();
                    SetStatus("Cancelled.");
                });
            }
            catch (Exception ex)
            {
                Log("ERROR: " + ex.Message);
                UI(() => SetStatus("Failed: " + ex.Message));
            }
            finally
            {
                UI(() => { _btnAnalyze.IsEnabled = true; _btnCancel.IsEnabled = false; _current = null; });
            }
        });
    }

    private void OnFileState(QueueItem item, int index, string state)
    {
        if (state == "running")
        {
            item.State = QueueState.Running;
            item.Progress = 0;
            item.StatusText = "Analyzing...";
            _current = item;
            _currentIndex = index;
            _currentStart = DateTime.UtcNow;
            SetStatus($"File {index + 1} of {_totalFiles}: {item.Name}");
        }
        else if (state == "done")
        {
            item.State = QueueState.Done;
            item.Progress = 1;
            item.StatusText = "Done. Options saved next to the video.";
        }
        else if (state.StartsWith("error:", StringComparison.Ordinal))
        {
            item.State = QueueState.Failed;
            item.StatusText = state.Substring(6);
        }
        ResortQueue();
    }

    private void OnProgress(double overall)
    {
        _overallBar.Value = Math.Clamp(overall, 0, 1) * 1000;
        if (_current == null || _totalFiles == 0) return;

        double per = Math.Clamp(overall * _totalFiles - _currentIndex, 0, 1);
        _current.Progress = per;
        string eta = "";
        if (per > 0.03)
        {
            var elapsed = DateTime.UtcNow - _currentStart;
            eta = $"  |  about {Fmt.Hours(elapsed.TotalHours * (1 - per) / per)} left";
        }
        _current.StatusText = $"Analyzing  |  {per:0%}{eta}";
    }

    private void Log(string message) => UI(() =>
    {
        _log.Text = (_log.Text ?? "") + message + "\n";
        _log.ScrollToEnd();
    });

    private void ShowResults(List<FileResult> results)
    {
        foreach (var r in results)
            foreach (var o in r.Options)
                _resultRows.Add(new ResultRow(r.File, r.SizeUnit, o));
        if (_resultRows.Count > 0) _results.SelectedIndex = 0;
    }

    private void ShowDetail()
    {
        if (_results.SelectedItem is not ResultRow row) { _detail.Text = ""; return; }
        var o = row.Option;
        var sb = new StringBuilder();
        sb.AppendLine($"{o.Codec} - {o.Label}    score {o.Score:0.0}/10 (worst scene {o.WorstScene:0.0}/10)");
        sb.AppendLine($"Size ~{o.EstSizeGb:0.00} {row.Unit} with audio, ~{o.EstNoAudioGb:0.00} {row.Unit} without audio " +
                      $"(video {o.EstVideoGb:0.00} + audio {o.EstAudioGb:0.00} + container overhead)");
        sb.AppendLine($"Video {o.VideoKbps:0} kbps, preset {o.Preset}, CRF {Fmt.N(o.Crf)}" +
                      (o.OutWidth != null ? $", resized to {o.OutWidth}x{o.OutHeight}" : ""));
        if (o.Tuning.Length > 0) sb.AppendLine("Tuning: " + o.Tuning);
        if (o.Note.Length > 0) sb.AppendLine("Note: " + o.Note);
        sb.AppendLine();
        sb.AppendLine("ffmpeg command:");
        sb.AppendLine(o.FfmpegCommand);
        _detail.Text = sb.ToString();
    }

    /// <summary>Loads the selected result's video into the Converter tab as its input.</summary>
    private void SendToConverter()
    {
        if (_results.SelectedItem is not ResultRow row) { SetStatus("Select a result first."); return; }
        _runner.SetInputFile(row.FullPath);
        _runner.SetCommand(row.Option.FfmpegCommand);
        ShowPage(1);
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General) return;
        Dispatcher.Invoke(() => { if (_cmbTheme.SelectedIndex == 0) ApplyThemeMode(0); });
    }

    private void CopyOption(Func<EncodeOption, string> pick)
    {
        if (_results.SelectedItem is not ResultRow row) { SetStatus("Select a result first."); return; }
        Clipboard.SetText(pick(row.Option));
        SetStatus("Copied to the clipboard.");
    }
}
