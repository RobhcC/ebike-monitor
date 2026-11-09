namespace EbikeMonitor.App.Controls;

/// <summary>
/// iOS 分段控件（UISegmentedControl）：灰色凹槽 + 白色滑块。
/// 告警页用来按类型过滤，设备页用来切换连接方式。
/// </summary>
public sealed class SegmentedControl : ContentView
{
    private readonly Grid _track = new();
    private readonly Border _container;
    private readonly List<Border> _segments = new();
    private int _selectedIndex;

    public SegmentedControl()
    {
        _container = new Border
        {
            BackgroundColor = Color.FromArgb("#E9E9EB"),
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
            Padding = 2,
            Content = _track
        };

        Content = _container;
        HeightRequest = 34;
    }

    public event EventHandler<int>? SelectionChanged;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (value < 0 || value >= _segments.Count) return;
            _selectedIndex = value;
            Apply();
        }
    }

    public void Configure(params string[] items)
    {
        _segments.Clear();
        _track.Children.Clear();
        _track.ColumnDefinitions.Clear();

        for (var i = 0; i < items.Length; i++)
        {
            _track.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Star });

            var label = new Label
            {
                Text = items[i],
                FontSize = 13,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                TextColor = Color.FromArgb("#3A3A3C")
            };

            var border = new Border
            {
                BackgroundColor = Colors.Transparent,
                StrokeThickness = 0,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
                Content = label
            };

            var index = i;
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => Select(index);
            border.GestureRecognizers.Add(tap);

            _track.Add(border, i, 0);
            _segments.Add(border);
        }

        Apply();
    }

    private void Select(int index)
    {
        if (index == _selectedIndex) return;
        _selectedIndex = index;
        Apply();
        SelectionChanged?.Invoke(this, index);
    }

    private void Apply()
    {
        for (var i = 0; i < _segments.Count; i++)
        {
            var selected = i == _selectedIndex;
            var border = _segments[i];
            border.BackgroundColor = selected ? Colors.White : Colors.Transparent;

            if (border.Content is Label label)
            {
                label.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
                label.TextColor = selected ? Color.FromArgb("#1C1C1E") : Color.FromArgb("#3A3A3C");
            }
        }
    }
}
