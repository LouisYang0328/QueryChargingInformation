using System.Windows;

namespace NearCharge
{
    internal static class Platforms
    {
        internal const string Didi = "滴滴充电";
        internal const string Teld = "特来电";
        internal const string StateGrid = "e充电";
    }

    public partial class MainWindow : Window
    {
        public MainWindow() {
            InitializeComponent();
            SupplierBoard.ItemsSource=suppliers;
            var work=SystemParameters.WorkArea;
            Width=System.Math.Min(Width,work.Width);
            Height=System.Math.Min(Height,work.Height);
            MinWidth=System.Math.Min(MinWidth,work.Width);
            MinHeight=System.Math.Min(MinHeight,work.Height);
            Closed+=(s,e)=>{ closing=true; ResumeRead(); };
        }

        private async void RefreshClick(object sender,RoutedEventArgs e) {
            if(RefreshButton.IsEnabled) await RefreshSilentlyAsync();
        }
        private async void DetailClick(object sender,RoutedEventArgs e) {
            if(DetailButton.IsEnabled) await RefreshWechatAsync();
        }
    }
}
