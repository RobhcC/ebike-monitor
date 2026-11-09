using EbikeMonitor.App.Services;
using EbikeMonitor.App.ViewModels;

namespace EbikeMonitor.App.Views;

public partial class VehicleView : ContentView
{
    private readonly VehicleViewModel _vm;

    public VehicleView()
    {
        InitializeComponent();

        _vm = ServiceHelper.Get<VehicleViewModel>();
        BindingContext = _vm;

        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(VehicleViewModel.BatteryPercent))
                SyncBattery();
        };

        SyncBattery();
    }

    /// <summary>点了「轨迹」——交给 MainView 切到地图页。</summary>
    public event EventHandler? TrackRequested;

    public void OnActivated()
    {
        _vm.Refresh();
        SyncBattery();
    }

    private void SyncBattery()
    {
        if (_vm.HasBattery) BatteryRing.Set(_vm.BatteryPercent, null);
        else BatteryRing.SetUnknown();
    }

    private void OnPaintTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is string color) Hero.SetPaint(color);
    }

    private void OnArmTapped(object? sender, TappedEventArgs e) => _vm.ArmCommand.Execute(null);

    private void OnDisarmTapped(object? sender, TappedEventArgs e) => _vm.DisarmCommand.Execute(null);

    private void OnLocateTapped(object? sender, TappedEventArgs e) => _vm.LocateCommand.Execute(null);

    private void OnTrackTapped(object? sender, TappedEventArgs e)
    {
        if (_vm.HasDevice) TrackRequested?.Invoke(this, EventArgs.Empty);
    }
}
