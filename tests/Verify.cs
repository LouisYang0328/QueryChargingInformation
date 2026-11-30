using System;
using System.Linq;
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
            var board=(ItemsControl)main.FindName("SupplierBoard");
            var refresh=(Button)main.FindName("RefreshButton");
            var pause=(Button)main.FindName("PauseButton");
            var groups=board.Items.Cast<SupplierQuotes>().ToArray();
            if(!groups.Select(group=>group.Platform).SequenceEqual(new[]{Platforms.Didi,Platforms.Teld,Platforms.StateGrid,Platforms.StarCharge}) ||
                groups.Any(group=>group.Rows.Count!=0) || (string)refresh.Content!="刷新微信报价" ||
                pause.IsEnabled || (string)pause.Content!="暂停读取")
                throw new InvalidOperationException("Unexpected quote window state.");
            var supplier=groups[0];
            supplier.AddVerified(new WechatComparisonRow { Platform=groups[1].Platform, Station="其他供应商" });
            supplier.AddVerified(new WechatComparisonRow { Platform=supplier.Platform, Station="同名站", DistanceKm=20 });
            supplier.AddVerified(new WechatComparisonRow { Platform=supplier.Platform, Station="同名站 ", DistanceKm=20 });
            if(supplier.Rows.Count!=1) throw new InvalidOperationException("Supplier isolation or deduplication is wrong.");
            supplier.Rows.Clear();
            for(int i=0;i<12;i++) supplier.AddVerified(new WechatComparisonRow { Platform=supplier.Platform, Station="测试站"+i, DistanceKm=12-i });
            if(supplier.Rows.Count!=10 || supplier.Rows[0].DistanceKm!=3 || groups[1].Rows.Count!=0)
                throw new InvalidOperationException("Supplier result limit or ordering is wrong.");
            Console.WriteLine("PASS: four distinct supplier columns, distance order and ten-result cap");
            main.Close();
            return 0;
        } catch(Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
