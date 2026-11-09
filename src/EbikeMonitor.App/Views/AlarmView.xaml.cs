using EbikeMonitor.App.ViewModels;

namespace EbikeMonitor.App.Views;

public partial class AlarmView : ContentView
{
    private readonly AlarmViewModel _vm;

    public AlarmView()
    {
        InitializeComponent();

        _vm = ServiceHelper.Get<AlarmViewModel>();
        BindingContext = _vm;

        Filter.Configure("全部", "移动类", "低电");
        Filter.SelectionChanged += (_, index) => _vm.FilterIndex = index;
        _vm.ApplyFilter();
    }

    public void OnActivated()
    {
        _vm.ApplyFilter();
    }
}
