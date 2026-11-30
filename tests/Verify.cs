using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NearCharge;

static class Verify
{
    [STAThread]
    static int Main() {
        try {
            WechatPriceChecks.Run();
            var app=new App(); app.InitializeComponent();
            app.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate {}));
            var main=(MainWindow)app.MainWindow;
            var grid=(DataGrid)main.FindName("WechatGrid");
            var refresh=(Button)main.FindName("RefreshButton");
            if(grid.Items.Count!=0 || !grid.IsReadOnly || (string)refresh.Content!="刷新微信报价")
                throw new InvalidOperationException("Unexpected quote window state.");
            Console.WriteLine("PASS: executable starts in the sole WeChat comparison view");
            main.Close();
            return 0;
        } catch(Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
