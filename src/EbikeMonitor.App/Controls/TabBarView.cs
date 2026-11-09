using Microsoft.Maui.Controls.Shapes;

namespace EbikeMonitor.App.Controls;

/// <summary>
/// iOS 风格底部标签栏。
///
/// MAUI 的 Shell TabBar 在 Windows 上会被渲染成顶部的 NavigationView，
/// 既不是"底部"，也没有 iOS 那种选中变色，所以这里自己画一个：
///   图标 + 10pt 文字，选中蓝色、未选中灰色，点击有轻微缩放反馈。
/// </summary>
public sealed class TabBarView : ContentView
{
    private readonly Grid _grid = new();
    private readonly List<(Icon Icon, Label Label)> _slots = new();
    private int _selectedIndex;

    public TabBarView()
    {
        BackgroundColor = Color.FromArgb("#FAFAFC");

        _grid.ColumnSpacing = 0;
        _grid.RowSpacing = 0;

        var hairline = new BoxView
        {
            HeightRequest = 0.5,
            Color = Color.FromArgb("#E5E5EA"),
            VerticalOptions = LayoutOptions.Start
        };

        var root = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            },
            Padding = new Thickness(6, 0, 6, 6)
        };

        root.Add(hairline, 0, 0);
        root.Add(_grid, 0, 1);
        Content = root;
        HeightRequest = 62 + 6;
    }

    public event EventHandler<int>? SelectionChanged;

    public IReadOnlyList<TabDefinition> Tabs { get; private set; } = Array.Empty<TabDefinition>();

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (_selectedIndex == value) return;
            _selectedIndex = value;
            ApplySelection();
        }
    }

    public void Configure(params TabDefinition[] tabs)
    {
        Tabs = tabs;
        _slots.Clear();
        _grid.Children.Clear();
        _grid.ColumnDefinitions.Clear();

        for (var i = 0; i < tabs.Length; i++)
        {
            _grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));

            var icon = new Icon
            {
                Glyph = tabs[i].Glyph,
                WidthRequest = 25,
                HeightRequest = 25,
                Tint = Color.FromArgb("#8E8E93"),
                Thickness = 1.9
            };

            var label = new Label
            {
                Text = tabs[i].Title,
                FontSize = 10.5,
                TextColor = Color.FromArgb("#8E8E93"),
                HorizontalOptions = LayoutOptions.Center,
                Margin = new Thickness(0, 2, 0, 0)
            };

            var stack = new VerticalStackLayout
            {
                Spacing = 0,
                Padding = new Thickness(0, 7, 0, 0),
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Start,
                Children = { icon, label }
            };

            var hit = new Grid { Children = { stack } };
            hit.BackgroundColor = Colors.Transparent;

            var index = i;
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) =>
            {
                await hit.ScaleTo(0.92, 60, Easing.CubicOut);
                await hit.ScaleTo(1, 90, Easing.CubicOut);
                Select(index);
            };
            hit.GestureRecognizers.Add(tap);

            _grid.Add(hit, i, 0);
            _slots.Add((icon, label));
        }

        ApplySelection();
    }

    public void Select(int index)
    {
        if (index < 0 || index >= _slots.Count) return;
        if (index == _selectedIndex) return;

        var previous = _selectedIndex;
        _selectedIndex = index;
        ApplySelection();
        SelectionChanged?.Invoke(this, index);
        _ = previous;
    }

    private void ApplySelection()
    {
        for (var i = 0; i < _slots.Count; i++)
        {
            var selected = i == _selectedIndex;
            var color = selected ? Color.FromArgb("#007AFF") : Color.FromArgb("#8E8E93");
            _slots[i].Icon.Tint = color;
            _slots[i].Icon.Thickness = selected ? 2.2 : 1.9;
            _slots[i].Label.TextColor = color;
            _slots[i].Label.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
        }
    }
}

public sealed record TabDefinition(string Title, string Glyph, string Route);
