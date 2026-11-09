using EbikeMonitor.App.Services;
using EbikeMonitor.App.ViewModels;

namespace EbikeMonitor.App.Views;

public partial class DeviceView : ContentView
{
    private readonly MonitorHub _hub;
    private readonly DeviceListViewModel _vm;

    public DeviceView()
    {
        InitializeComponent();

        _hub = ServiceHelper.Get<MonitorHub>();
        _vm = ServiceHelper.Get<DeviceListViewModel>();
        BindingContext = _vm;
        _vm.Refresh();
    }

    public void OnActivated()
    {
        _vm.Refresh();

        // 回到这一页时把「上次的服务器地址」连上，用户不用每次手点
        if (!_hub.IsConnected) _ = _hub.EnsureStartedAsync();
    }
}
