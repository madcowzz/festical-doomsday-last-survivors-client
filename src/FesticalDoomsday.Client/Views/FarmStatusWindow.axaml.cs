using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Views;

public partial class FarmStatusWindow : Window
{
    public AccountSession? Account { get; }
    public event Action? SettingsRequested;
    public event Action<ulong>? MarchRecallRequested;
    public event Action? RecallAllRequested;

    private readonly List<(TextBlock Label, ProgressBar Progress, DateTimeOffset? Start, DateTimeOffset? End)> _etaRows = [];
    private readonly DispatcherTimer _etaTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public FarmStatusWindow() : this(null)
    {
    }

    public FarmStatusWindow(AccountSession? account)
    {
        Account = account;
        InitializeComponent();
        AccountName.Text = account?.PlayerNameText ?? string.Empty;
        WindowDrag.Attach(this);
        _etaTimer.Tick += (_, _) => RefreshEtaRows();
        _etaTimer.Start();
        Closed += (_, _) => _etaTimer.Stop();
    }

    public void ApplyFarmState(JsonElement message)
    {
        if (!message.TryGetProperty("marches", out var marches) || marches.ValueKind != JsonValueKind.Array)
            return;

        MarchList.Children.Clear();
        _etaRows.Clear();
        var count = 0;
        foreach (var march in marches.EnumerateArray())
        {
            count++;
            var marchIndex = GetUInt64(march, "march_index");
            if (marchIndex == 0)
                continue;

            var hero1 = GetUInt64(march, "hero1");
            var hero2 = GetUInt64(march, "hero2");
            var targetId = GetUInt64(march, "target_id");
            var targetType = GetUInt32(march, "target_type");
            var resourceType = GetUInt32(march, "resource_type");
            var resourceLevel = GetUInt32(march, "resource_level");
            var eta = GetUInt64(march, "eta_seconds");
            var state = GetString(march, "state") ?? "marching";

            var row = new Border
            {
                CornerRadius = new Avalonia.CornerRadius(8),
                Padding = new Avalonia.Thickness(12),
                BorderBrush = Brush("LineBrush"),
                BorderThickness = new Avalonia.Thickness(1),
                Background = Brush("CardGradientBrush")
            };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,10,*,16,Auto") };

            var heroes = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 4 };
            heroes.Children.Add(HeroIcon(hero1));
            if (hero2 != 0)
                heroes.Children.Add(HeroIcon(hero2));
            Grid.SetColumn(heroes, 0);
            grid.Children.Add(heroes);

            var info = new StackPanel { Spacing = 2 };
            Grid.SetColumn(info, 2);
            info.Children.Add(new TextBlock
            {
                Text = $"March #{marchIndex}  -  {state}",
                FontWeight = FontWeight.SemiBold
            });
            info.Children.Add(new TextBlock
            {
                Text = targetType == 5
                    ? $"Gathering {ResourceName(resourceType)} Lv.{resourceLevel} / node {targetId}"
                    : $"Target type {targetType} / {targetId}",
                FontSize = 11,
                Classes = { "caption" }
            });
            var etaLabel = new TextBlock
            {
                Text = state == "returning"
                    ? "ETA unavailable"
                    : eta > 0 ? $"ETA {FormatEta(eta)}" : "ETA unavailable",
                FontSize = 11,
                Classes = { "caption" }
            };
            info.Children.Add(etaLabel);

            var progress = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Height = 4,
                MinWidth = 220,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                Foreground = Brush("AccentBrush"),
                Background = Brush("LineBrush")
            };
            info.Children.Add(progress);
            grid.Children.Add(info);

            var recall = new Button
            {
                Content = "Recall",
                Width = 82,
                Height = 32,
                Tag = marchIndex,
                Classes = { "secondary" }
            };
            recall.Click += (_, _) => MarchRecallRequested?.Invoke(marchIndex);
            Grid.SetColumn(recall, 4);
            grid.Children.Add(recall);

            var startUtc = state == "returning" ? null : ParseUtc(GetString(march, "start_utc"));
            var endUtc = state == "returning" ? null : ParseUtc(GetString(march, "end_utc"));
            _etaRows.Add((etaLabel, progress, startUtc, endUtc));

            row.Child = grid;
            MarchList.Children.Add(row);
        }

        MarchCount.Text = count == 1 ? "1 active march" : $"{count} active marches";
        RecallAllButton.IsEnabled = count > 0;
        RefreshEtaRows();
    }

    private void RefreshEtaRows()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (label, progress, start, end) in _etaRows)
        {
            if (end is not { } endUtc)
            {
                label.Text = "ETA unavailable";
                progress.Value = 0;
                continue;
            }

            var remaining = endUtc - now;
            if (remaining <= TimeSpan.Zero)
            {
                label.Text = "ETA complete";
                progress.Value = 100;
                continue;
            }

            label.Text = $"ETA {FormatEta((ulong)Math.Ceiling(remaining.TotalSeconds))}";
            if (start is { } startUtc && endUtc > startUtc)
            {
                var total = endUtc - startUtc;
                var elapsed = now - startUtc;
                var percent = elapsed <= TimeSpan.Zero ? 0
                    : elapsed >= total ? 100
                    : elapsed.TotalMilliseconds / total.TotalMilliseconds * 100;
                var elapsedPercent = Math.Clamp(percent, 0, 100);
                progress.Value = elapsedPercent;
                label.Text = $"ETA {FormatEta((ulong)Math.Ceiling(remaining.TotalSeconds))} · {elapsedPercent:F0}% elapsed";
                ToolTip.SetTip(progress, $"Started {startUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}\nEnds {endUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
            }
            else
            {
                progress.Value = 0;
            }
        }
    }

    private static DateTimeOffset? ParseUtc(string? value) =>
        value is not null && DateTimeOffset.TryParse(value,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind,
            out var parsed)
            ? parsed
            : null;

    private static string ResourceName(uint resourceType) => resourceType switch
    {
        1 => "Food",
        2 => "Wood",
        3 => "Steel",
        4 => "Oil",
        _ => "Unknown resource"
    };

    private static string FormatEta(ulong seconds)
    {
        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
            : $"{span.Minutes:00}:{span.Seconds:00}";
    }

    private static ulong GetUInt64(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.TryGetUInt64(out var result) ? result : 0
            : 0;

    private static uint GetUInt32(JsonElement element, string name) =>
        (uint)GetUInt64(element, name);

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private Border HeroIcon(ulong heroId)
    {
        var border = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new Avalonia.CornerRadius(22),
            ClipToBounds = true,
            BorderBrush = Brush("LineStrongBrush"),
            BorderThickness = new Avalonia.Thickness(1),
            Background = Brush("AccentLightBrush")
        };
        var portrait = Portraits.Hero(heroId);
        if (portrait is not null)
        {
            border.Child = new Image
            {
                Source = portrait,
                Width = 44,
                Height = 44,
                Stretch = Stretch.UniformToFill
            };
        }
        else
        {
            border.Child = new TextBlock
            {
                Text = FarmNameBook.Hero(heroId) is { Length: > 0 } name
                    ? name[..Math.Min(2, name.Length)].ToUpperInvariant()
                    : heroId.ToString(),
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                FontSize = 11,
                FontWeight = FontWeight.Bold
            };
        }
        return border;
    }

    private static IBrush Brush(string key)
    {
        if (Avalonia.Application.Current?.TryFindResource(key, out var resource) == true && resource is IBrush brush)
            return brush;
        return Brushes.Transparent;
    }

    private void Settings_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => SettingsRequested?.Invoke();
    private void RecallAll_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => RecallAllRequested?.Invoke();
    private void Close_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close();
}
