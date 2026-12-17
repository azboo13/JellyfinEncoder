using System.ComponentModel;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Path = System.IO.Path;

namespace JellyfinEncoder;

/// <summary>Palette and small WPF helpers shared by the Jellyfin Encoder and FFmpeg Runner screens.</summary>
internal static class Ui
{
    // One live brush per key. They are never frozen, so a theme change recolours every control that uses them.
    public static readonly SolidColorBrush PageBg = new(), RailBg = new(), CardBg = new(), InputBg = new(),
        Stroke = new(), TextMain = new(), TextDim = new(), Accent = new(), AccentSoft = new(),
        Good = new(), Bad = new(), Waiting = new();

    private static readonly (string Key, string Light, string Dark)[] Palette =
    {
        ("PageBg", "#F5F5F5", "#1E1E1E"),
        ("RailBg", "#EBEBEB", "#2B2B2B"),
        ("CardBg", "#FFFFFF", "#2B2B2B"),
        ("InputBg", "#FFFFFF", "#1A1A1A"),
        ("Stroke", "#E0E0E0", "#3F3F3F"),
        ("TextMain", "#242424", "#F0F0F0"),
        ("TextDim", "#616161", "#A8A8A8"),
        ("Accent", "#5B5FC7", "#7B7FE0"),
        ("AccentSoft", "#C7C9F0", "#4A4D8F"),
        ("Good", "#107C10", "#6CCB5F"),
        ("Bad", "#C50F1F", "#FF6B6B"),
        ("Waiting", "#A6A6A6", "#6E6E6E"),
    };

    public static bool IsDark { get; private set; }

    /// <summary>True when Windows is in dark mode (Settings > Personalization > Colors > Choose your mode).</summary>
    public static bool WindowsPrefersDark()
    {
        try
        {
            var v = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            return v is int i && i == 0;
        }
        catch { return false; }
    }

    /// <summary>Resolves a ThemeMode (0 = system, 1 = light, 2 = dark) and applies it.</summary>
    public static void ApplyMode(int mode)
    {
        ApplyTheme(mode == 2 || (mode == 0 && WindowsPrefersDark()));
    }

    static Ui()
    {
        ApplyTheme(false);
    }

    /// <summary>Rebuilds the palette for the chosen theme and publishes it as app resources (for DynamicResource in XAML).</summary>
    public static void ApplyTheme(bool dark)
    {
        IsDark = dark;
        foreach (var (key, light, darkHex) in Palette)
        {
            var color = (Color)ColorConverter.ConvertFromString(dark ? darkHex : light);
            var brush = Brush(key);
            brush.Color = color;
            if (Application.Current != null) Application.Current.Resources[key] = new SolidColorBrush(color);
        }
    }

    /// <summary>Implicit styles so inputs, lists and checkboxes follow the theme instead of system colours.</summary>
    /// <summary>Implicit styles bound to the palette by resource key, so they follow theme changes.</summary>
    public static void InstallStyles()
    {
        const string ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'";
        string Dyn(string key) => "{DynamicResource " + key + "}";
        string Style(string type, params (string Prop, string Key)[] setters)
        {
            var body = string.Concat(setters.Select(s => $"<Setter Property='{s.Prop}' Value='{Dyn(s.Key)}'/>"));
            return $"<Style xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' {ns} TargetType='{{x:Type {type}}}'>{body}</Style>";
        }
        var defs = new[]
        {
            Style("TextBox", ("Background", "InputBg"), ("Foreground", "TextMain"), ("BorderBrush", "Stroke")),
            Style("ComboBox", ("Background", "InputBg"), ("Foreground", "TextMain"), ("BorderBrush", "Stroke")),
            Style("ComboBoxItem", ("Background", "CardBg"), ("Foreground", "TextMain")),
            Style("Button", ("Background", "CardBg"), ("Foreground", "TextMain"), ("BorderBrush", "Stroke")),
            Style("ListBox", ("Background", "CardBg"), ("Foreground", "TextMain"), ("BorderBrush", "Stroke")),
            Style("ListBoxItem", ("Foreground", "TextMain")),
            Style("CheckBox", ("Foreground", "TextMain")),
            Style("Expander", ("Foreground", "TextMain")),
        };
        var res = Application.Current.Resources;
        // Default control templates (ComboBox drop-downs, scrollbars, borders) read these system keys.
        var system = new (object Key, SolidColorBrush Brush)[]
        {
            (SystemColors.WindowBrushKey, CardBg), (SystemColors.ControlBrushKey, CardBg),
            (SystemColors.MenuBrushKey, CardBg), (SystemColors.WindowTextBrushKey, TextMain),
            (SystemColors.ControlTextBrushKey, TextMain), (SystemColors.MenuTextBrushKey, TextMain),
            (SystemColors.HighlightBrushKey, AccentSoft), (SystemColors.HighlightTextBrushKey, TextMain),
            (SystemColors.ControlLightBrushKey, Stroke), (SystemColors.ControlLightLightBrushKey, Stroke),
            (SystemColors.ControlDarkBrushKey, Stroke), (SystemColors.ControlDarkDarkBrushKey, Stroke),
            (SystemColors.ActiveBorderBrushKey, Stroke), (SystemColors.InactiveBorderBrushKey, Stroke),
            (SystemColors.GrayTextBrushKey, TextDim), (SystemColors.ScrollBarBrushKey, PageBg),
            (SystemColors.InactiveSelectionHighlightBrushKey, Stroke),
            (SystemColors.InactiveSelectionHighlightTextBrushKey, TextMain),
        };
        foreach (var (key, brush) in system) res[key] = brush;
        foreach (var xaml in defs)
        {
            var style = (Style)XamlReader.Parse(xaml);
            res[style.TargetType] = style;
        }
    }

    private static SolidColorBrush Brush(string key) => key switch
    {
        "PageBg" => PageBg, "RailBg" => RailBg, "CardBg" => CardBg, "InputBg" => InputBg,
        "Stroke" => Stroke, "TextMain" => TextMain, "TextDim" => TextDim, "Accent" => Accent,
        "AccentSoft" => AccentSoft, "Good" => Good, "Bad" => Bad, _ => Waiting
    };

    /// <summary>Grid from a column spec like "*,Auto,2.2*,120" (and optional row spec).</summary>
    public static Grid MakeGrid(string cols, string? rows = null)
    {
        var g = new Grid();
        foreach (var c in cols.Split(',')) g.ColumnDefinitions.Add(new ColumnDefinition { Width = Len(c.Trim()) });
        if (rows != null)
            foreach (var r in rows.Split(',')) g.RowDefinitions.Add(new RowDefinition { Height = Len(r.Trim()) });
        return g;
    }

    private static GridLength Len(string s)
    {
        if (s == "Auto") return GridLength.Auto;
        if (s.EndsWith('*'))
            return new GridLength(s.Length == 1 ? 1 : double.Parse(s[..^1], System.Globalization.CultureInfo.InvariantCulture), GridUnitType.Star);
        return new GridLength(double.Parse(s, System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Stacks children with spacing (WPF has no Spacing property). Spacing is added to each child's margin.</summary>
    public static StackPanel VStack(double spacing, params UIElement[] kids) => Stack(Orientation.Vertical, spacing, kids);
    public static StackPanel HStack(double spacing, params UIElement[] kids) => Stack(Orientation.Horizontal, spacing, kids);

    private static StackPanel Stack(Orientation o, double spacing, UIElement[] kids)
    {
        var p = new StackPanel { Orientation = o };
        for (int i = 0; i < kids.Length; i++)
        {
            if (i > 0 && spacing != 0 && kids[i] is FrameworkElement fe)
            {
                var m = fe.Margin;
                fe.Margin = o == Orientation.Vertical
                    ? new Thickness(m.Left, m.Top + spacing, m.Right, m.Bottom)
                    : new Thickness(m.Left + spacing, m.Top, m.Right, m.Bottom);
            }
            p.Children.Add(kids[i]);
        }
        return p;
    }

    public static Visibility Vis(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    public static DataTemplate Template(string xaml) => (DataTemplate)XamlReader.Parse(xaml);

    public static BitmapImage? LoadEmbeddedPng()
    {
        try
        {
            using var s = typeof(Ui).Assembly.GetManifestResourceStream("app.png");
            if (s == null) return null;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.StreamSource = s;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }
    }
}

public enum QueueState { Waiting, Running, Done, Failed }

/// <summary>One video in the queue. Implements change notification so the list rows update live.</summary>
public sealed class QueueItem : INotifyPropertyChanged
{
    private QueueState _state = QueueState.Waiting;
    private double _progress;
    private string _statusText = "Waiting";

    public QueueItem(string fullPath) { FullPath = fullPath; }

    public string FullPath { get; }
    public string Name => Path.GetFileName(FullPath);

    public QueueState State
    {
        get => _state;
        set
        {
            _state = value;
            Raise(nameof(State)); Raise(nameof(IsRunning)); Raise(nameof(DotBrush)); Raise(nameof(ProgressVisibility));
        }
    }

    public double Progress { get => _progress; set { _progress = value; Raise(nameof(Progress)); } }
    public string StatusText { get => _statusText; set { _statusText = value; Raise(nameof(StatusText)); } }
    public bool IsRunning => _state == QueueState.Running;
    public Visibility ProgressVisibility => Ui.Vis(IsRunning);

    /// <summary>Sort order: the current file first, then waiting files, then finished ones.</summary>
    public int Rank => _state switch { QueueState.Running => 0, QueueState.Waiting => 1, _ => 2 };

    public Brush DotBrush => _state switch
    {
        QueueState.Running => Ui.Accent,
        QueueState.Done => Ui.Good,
        QueueState.Failed => Ui.Bad,
        _ => Ui.Waiting
    };

    public void Reset() { State = QueueState.Waiting; Progress = 0; StatusText = "Waiting"; }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One row in the results list. The display strings are computed here so the row template only binds.</summary>
public sealed class ResultRow
{
    public ResultRow(string fullPath, string unit, EncodeOption option)
    {
        FullPath = fullPath; Unit = unit; Option = option;
    }

    public string FullPath { get; }
    public string FileName => Path.GetFileName(FullPath);
    public string Unit { get; }
    public EncodeOption Option { get; }

    public string Title => Option.Label;
    public string Subtitle => $"{Option.Codec}  |  {FileName}";
    public string ScoreText => $"{Option.Score:0.0}/10";
    public Brush ScoreBrush => Option.Score >= 9 ? Ui.Good : Option.Score < 7 ? Ui.Bad : Ui.TextMain;
    public string SizeText => $"{Option.EstSizeGb:0.00} {Unit}";
    public string NoAudioText => $"{Option.EstNoAudioGb:0.00} {Unit}";
    public string SpeedText => $"{Option.SpeedX:0.00}x  |  {Fmt.Hours(Option.EstEncodeHours)}";
    public string ResolutionText => Option.OutWidth is int w ? $"{w}x{Option.OutHeight}" : "source size";
}
