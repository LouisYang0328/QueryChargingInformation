using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NearCharge;

static class Verify
{
    static void Check(bool ok,string name) {
        if(!ok) throw new Exception(name);
        Console.WriteLine("PASS: "+name);
    }
    [STAThread]
    static int Main() {
        try { Run(); return 0; }
        catch(Exception e) { Console.Error.WriteLine(e); return 1; }
    }
    static void Run() {
        long noon=new DateTimeOffset(2026,11,30,12,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        var all=new[]{Catalog.Star,Catalog.Cloud,Catalog.Orange};
        var snap=Catalog.Query(noon,true);
        var list=Catalog.Filter(snap,5,"不限",all,false,true,noon);
        Check(snap.Stations.Count==8 && list.Count==7,"radius and canonical station grouping");
        var first=list.Single(r=>r.Station.Id=="south");
        Check(first.Offers.Count==3 && first.CurrentPrice==.96m,"distinct source prices for one site");
        Check(list[0].Station.Id=="canal" && list.Skip(5).All(s=>!s.CurrentPrice.HasValue),"stale and missing prices excluded from ranking");
        var small=Catalog.Filter(snap,1,"快充",new[]{Catalog.Star},true,false,noon);
        Check(small.Count==1 && small[0].CurrentPrice==1.02m,"source, connector and radius filters compose");
        Check(Catalog.Filter(snap,10,"不限",all,true,true,noon+300).Count==0,"five-minute expiry at boundary");
        Check(Catalog.Query(noon,false).Stations.SelectMany(s=>s.Offers).All(o=>o.Source!=Catalog.Cloud),"partial platform result");
        var offer=first.Offers[0];
        offer.Updated=noon+36000-1;
        Check(!offer.Current(noon+36000) && !Offer.Night(offer.Updated) && Offer.Night(noon+36000),"22:00 China tariff boundary");
        offer.Updated=noon-18000-1;
        Check(!offer.Current(noon-18000) && Offer.Night(offer.Updated) && !Offer.Night(noon-18000),"07:00 China tariff boundary");
        var root=AppDomain.CurrentDomain.BaseDirectory;
        var store=new PortableStore(Path.Combine(root,"store"));
        store.Init(); store.SaveCache(Catalog.Query(noon,true)); store.SaveRadius(10);
        var saved=store.ReadCache(noon+1200);
        Check(saved!=null && saved.Fetched==noon && store.ReadRadius()==10,"portable JSON round trip");
        Check(Catalog.Filter(saved,10,"不限",all,true,true,noon+1200).Count==0,"offline cache preserves source ages");
        Check(store.ReadCache(noon+86400)==null,"24-hour retention boundary");
        File.WriteAllText(Path.Combine(root,"store","cache","demo-v2.json"),"{");
        Check(store.ReadCache(noon)==null && store.Warning!=null,"corrupt cache handled");
        Check(store.Clear() && store.ReadRadius()==5,"clear restores defaults");
        var blockedPath=Path.Combine(root,"regular-file"); File.WriteAllText(blockedPath,"test");
        var blocked=new PortableStore(blockedPath); blocked.Init(); blocked.SaveCache(snap);
        Check(blocked.Warning!=null,"unwritable directory fallback");

        WechatPriceChecks.Run();
        CheckFeeds(root,Catalog.Now);
        var app=new App(); app.InitializeComponent();
        app.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate {}));
        var window=(MainWindow)app.MainWindow; window.UpdateLayout();
        var stations=(ListBox)window.FindName("Stations");
        Check(((DataGrid)window.FindName("WechatGrid")).IsVisible && ((DataGrid)window.FindName("WechatGrid")).Items.Count==0,"default WeChat comparison is empty before refresh");
        var personal=new PersonalQuote { Platform="测试渠道",Station="示例快照站",PriceType="会员价",Observed=Catalog.Now,Total=.9123m };
        using(var stream=File.Create(Path.Combine(root,"data","personal-quote.json")))
            new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(PersonalQuote)).WriteObject(stream,personal);
        string rendered="";
        window.Dispatcher.BeginInvoke(new Action(delegate {
            var dialog=window.OwnedWindows.Cast<Window>().Single();
            rendered=string.Join(" ",((StackPanel)dialog.Content).Children.OfType<TextBlock>().Select(t=>t.Text));
            dialog.Close();
        }),DispatcherPriority.Background);
        FindButton(window,"个人快照").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(rendered.Contains("示例快照站") && rendered.Contains("会员价") && rendered.Contains("0.9123") && stations.Items.Count==0,"personal quote displayed separately from platform prices");
        SetMode(window,0);
        Check(stations.Items.Count==7 && stations.SelectedIndex==0,"demo WPF query and selection");
        var visual=(FrameworkElement)window.Content;
        var capture=new RenderTargetBitmap((int)visual.ActualWidth,(int)visual.ActualHeight,96,96,PixelFormats.Pbgra32);
        capture.Render(visual);
        var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(capture));
        using(var file=File.Create(Path.Combine(root,"window.png"))) encoder.Save(file);
        var radius=(ComboBox)window.FindName("Radius"); radius.SelectedValue=1;
        Check(stations.Items.Count==1,"radius selection through desktop UI");
        radius.SelectedValue=5;
        var details=(StackPanel)window.FindName("Details"); stations.SelectedIndex=1;
        Check(((TextBlock)details.Children[0]).Text==((Row)stations.SelectedItem).Name,"list selection updates details");
        SetMode(window,2);
        Check(((TextBlock)window.FindName("Status")).Text.Contains("正在展示缓存") && stations.Items.Count==7,"offline scenario through settings");
        window.Close();
    }
    static void CheckFeeds(string root,long now) {
        var directory=Path.Combine(root,"feeds");
        Directory.CreateDirectory(directory);
        var client=new PlatformFeeds(directory);
        Check(!client.Configured,"unconfigured feeds");
        foreach(var name in new[]{"star","cloud","orange"}) {
            var platform=name=="star"?Catalog.Star:name=="cloud"?Catalog.Cloud:Catalog.Orange;
            var feed=new RegionalFeed { Platform=platform, Version=1, Coordinates="WGS84", PriceUnit="CNY/kWh",
                Stations=new System.Collections.Generic.List<PublishedStation> {
                    new PublishedStation { Id="same",Name="虚拟测试站",Latitude=0,Longitude=.01,Updated=now,ValidUntil=now+90,Energy=.65m,Service=.25m },
                    new PublishedStation { Id="far",Name="范围外",Latitude=0,Longitude=1,Updated=now,ValidUntil=now+90 },
                    new PublishedStation { Id="bad",Name="坐标缺失",Updated=now,ValidUntil=now+90 }
                } };
            using(var stream=File.Create(Path.Combine(directory,name+".json")))
                new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(RegionalFeed)).WriteObject(stream,feed);
        }
        Check(client.Configured,"configured feeds");
        var results=client.Query(0,0).GetAwaiter().GetResult();
        var rows=results.SelectMany(r=>r.Stations).ToArray();
        Check(rows.Length==3 && rows.Select(x=>x.Id).Distinct().Count()==3 && rows.All(x=>x.Distance>1.10 && x.Distance<1.12),"real-position radius filtering and provider-local IDs");
        var quote=rows[0].Offers.Single();
        Check(quote.Current(now+89) && !quote.Current(now+90) && quote.Total==.90m,"published price and provider deadline");
        File.WriteAllText(Path.Combine(directory,"cloud.json"),"{}"); File.Delete(Path.Combine(directory,"orange.json"));
        results=client.Query(0,0).GetAwaiter().GetResult();
        Check(results[0].Stations.Count==1 && results[1].Status.Contains("失败") && results[2].Status.Contains("未配置"),"partial failure isolation");
    }
    static void SetMode(MainWindow window,int mode) {
        FindButton(window,"设置").Dispatcher.BeginInvoke(new Action(delegate {
            var dialog=window.OwnedWindows.Cast<Window>().Single();
            var panel=(StackPanel)dialog.Content;
            panel.Children.OfType<ComboBox>().Single().SelectedIndex=mode;
            panel.Children.OfType<Button>().Single(b=>(string)b.Content=="完成").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }),DispatcherPriority.Background);
        FindButton(window,"设置").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    static Button FindButton(DependencyObject root,string caption) {
        var button=root as Button;
        if(button!=null && object.Equals(button.Content,caption)) return button;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++) {
            var result=FindButton(VisualTreeHelper.GetChild(root,i),caption);
            if(result!=null) return result;
        }
        return null;
    }
}
