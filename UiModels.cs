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
    // Current palette brushes, read from the application resources. Code that needs to follow a theme change
    // should bind by key with SetResourceReference instead of storing these.
    public static Brush PageBg => R("PageBg");
    public static Brush RailBg => R("RailBg");
    public static Brush CardBg => R("CardBg");
    public static Brush InputBg => R("InputBg");
    public static Brush Stroke => R("Stroke");
    public static Brush TextMain => R("TextMain");
    public static Brush TextDim => R("TextDim");
    public static Brush Accent => R("Accent");
    public static Brush AccentSoft => R("AccentSoft");
    public static Brush Good => R("Good");
    public static Brush Bad => R("Bad");
    public static Brush Waiting => R("Waiting");

    private static Brush R(string key) => (Brush?)Application.Current?.Resources[key] ?? Brushes.Magenta;

    /// <summary>Raised after every theme change so objects that cache a colour can refresh it.</summary>
    public static event Action? Changed;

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

    /// <summary>Publishes a fresh set of palette brushes for the chosen theme. DynamicResource bindings update automatically.</summary>
    public static void ApplyTheme(bool dark)
    {
        IsDark = dark;
        var res = Application.Current?.Resources;
        if (res == null) return;
        foreach (var (key, light, darkHex) in Palette)
            res[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? darkHex : light));
        PublishSystemKeys();
        Changed?.Invoke();
    }

    /// <summary>Implicit styles so inputs, lists and checkboxes follow the theme instead of system colours.</summary>
    /// <summary>Implicit styles bound to the palette by resource key, so they follow theme changes.</summary>
    public static void InstallStyles()
    {
        ApplyTheme(IsDark);
        const string ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'";
        string Dyn(string key) => "{DynamicResource " + key + "}";
        string Style(string type, params (string Prop, string Key)[] setters)
        {
            var body = string.Concat(setters.Select(s => $"<Setter Property='{s.Prop}' Value='{Dyn(s.Key)}'/>"));
            return $"<Style xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' {ns} TargetType='{{x:Type {type}}}'>{body}</Style>";
        }
        // Explicit templates: the default Windows templates ignore these keys for buttons and drop-downs.
        const string ButtonStyle = """
<Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{x:Type Button}">
  <Setter Property="Background" Value="{DynamicResource CardBg}"/>
  <Setter Property="Foreground" Value="{DynamicResource TextMain}"/>
  <Setter Property="BorderBrush" Value="{DynamicResource Stroke}"/>
  <Setter Property="BorderThickness" Value="1"/>
  <Setter Property="Template">
    <Setter.Value>
      <ControlTemplate TargetType="Button">
        <Border x:Name="bd" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="6" Padding="{TemplateBinding Padding}">
          <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" RecognizesAccessKey="True"/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="bd" Property="Opacity" Value="0.85"/></Trigger>
          <Trigger Property="IsPressed" Value="True"><Setter TargetName="bd" Property="Opacity" Value="0.7"/></Trigger>
          <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.45"/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>
""";
        const string ComboStyle = """
<Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{x:Type ComboBox}">
  <Setter Property="Background" Value="{DynamicResource InputBg}"/>
  <Setter Property="Foreground" Value="{DynamicResource TextMain}"/>
  <Setter Property="BorderBrush" Value="{DynamicResource Stroke}"/>
  <Setter Property="BorderThickness" Value="1"/>
  <Setter Property="Padding" Value="0"/>
  <Setter Property="Height" Value="30"/>
  <Setter Property="Template">
    <Setter.Value>
      <ControlTemplate TargetType="ComboBox">
        <Grid>
          <ToggleButton x:Name="tb" Focusable="False" ClickMode="Press" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}">
            <ToggleButton.Template>
              <ControlTemplate TargetType="ToggleButton">
                <Border Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="6">
                  <Path HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,10,0" Data="M 0 0 L 4 4 L 8 0 Z" Fill="{DynamicResource TextMain}"/>
                </Border>
              </ControlTemplate>
            </ToggleButton.Template>
          </ToggleButton>
          <ContentPresenter IsHitTestVisible="False" Margin="10,0,30,0" VerticalAlignment="Center" HorizontalAlignment="Left" Content="{TemplateBinding SelectionBoxItem}" ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}"/>
          <Popup IsOpen="{TemplateBinding IsDropDownOpen}" Placement="Bottom" Focusable="False" AllowsTransparency="True" MinWidth="{TemplateBinding ActualWidth}">
            <Border Background="{DynamicResource CardBg}" BorderBrush="{DynamicResource Stroke}" BorderThickness="1" CornerRadius="6" Margin="0,2,0,0">
              <ScrollViewer MaxHeight="300" Focusable="False">
                <StackPanel IsItemsHost="True" KeyboardNavigation.DirectionalNavigation="Contained"/>
              </ScrollViewer>
            </Border>
          </Popup>
        </Grid>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>
""";
        var defs = new[]
        {
            Style("TextBox", ("Background", "InputBg"), ("Foreground", "TextMain"), ("BorderBrush", "Stroke")),
            ComboStyle,
            Style("ComboBoxItem", ("Background", "CardBg"), ("Foreground", "TextMain")),
            ButtonStyle,
            Style("ListBox", ("Background", "CardBg"), ("Foreground", "TextMain"), ("BorderBrush", "Stroke")),
            Style("ListBoxItem", ("Foreground", "TextMain")),
            Style("CheckBox", ("Foreground", "TextMain")),
            Style("Expander", ("Foreground", "TextMain")),
        };
        var res = Application.Current.Resources;
        PublishSystemKeys();
        foreach (var xaml in defs)
        {
            var style = (Style)XamlReader.Parse(xaml);
            res[style.TargetType] = style;
        }
    }

    /// <summary>Default control templates (ComboBox drop-downs, scrollbars, borders, tabs) read these system keys.</summary>
    private static void PublishSystemKeys()
    {
        var res = Application.Current.Resources;
        var system = new (object Key, Brush Brush)[]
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
    }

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

    public QueueItem(string fullPath) { FullPath = fullPath; Ui.Changed += () => Raise(nameof(DotBrush)); }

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
public sealed class ResultRow : INotifyPropertyChanged
{
    public ResultRow(string fullPath, string unit, EncodeOption option)
    {
        FullPath = fullPath; Unit = unit; Option = option;
        Ui.Changed += () => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ScoreBrush)));
    }

    public string FullPath { get; }
    public string FileName => Path.GetFileName(FullPath);
    public string Unit { get; }
    public EncodeOption Option { get; }

    public string Title => Option.Label;
    public string Subtitle => $"{Option.Codec}  |  {FileName}";
    public string ScoreText => $"{Option.Score:0.0}/10";
    public Brush ScoreBrush => Option.Score >= 9 ? Ui.Good : Option.Score < 7 ? Ui.Bad : Ui.TextMain;

    public event PropertyChangedEventHandler? PropertyChanged;
    public string SizeText => $"{Option.EstSizeGb:0.00} {Unit}";
    public string NoAudioText => $"{Option.EstNoAudioGb:0.00} {Unit}";
    public string SpeedText => $"{Option.SpeedX:0.00}x  |  {Fmt.Hours(Option.EstEncodeHours)}";
    public string ResolutionText => Option.OutWidth is int w ? $"{w}x{Option.OutHeight}" : "source size";
}
