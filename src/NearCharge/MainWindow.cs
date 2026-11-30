using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Devices.Geolocation;

namespace NearCharge
{
    public partial class MainWindow : Window
    {
        private readonly PortableStore store = new PortableStore(AppDomain.CurrentDomain.BaseDirectory);
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
        private Snapshot snapshot = new Snapshot();
        private bool ready, binding, cached;
        private const int PlatformMode=3;
        private int scenario=PlatformMode;
        private readonly PlatformFeeds feeds=new PlatformFeeds(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"data","feeds"));
        private double? latitude, longitude;
        private bool busy;
        private string sourceStatus, locationStatus = "系统定位未请求";
        private long nextBoundary;
        private int RadiusKm {
            get { return Radius.SelectedItem is KeyValuePair<int,string> option ? option.Key : 5; }
        }

        public MainWindow() {
            InitializeComponent();
            var work=SystemParameters.WorkArea;
            MinWidth=Math.Min(MinWidth,work.Width); MinHeight=Math.Min(MinHeight,work.Height);
            Width=Math.Min(Width,work.Width); Height=Math.Min(Height,work.Height);
            store.Init();
            Radius.ItemsSource=new[]{1,3,5,10}.Select(k=>new KeyValuePair<int,string>(k,k+" km")).ToArray();
            Radius.SelectedValue=store.ReadRadius();
            Kind.ItemsSource=new[]{"不限","快充","慢充"}; Kind.SelectedIndex=0;
            Sort.ItemsSource=new[]{"距离最近","单价最低"}; Sort.SelectedIndex=0;
            Map.Picked+=row=>{ Stations.SelectedItem=row; Stations.ScrollIntoView(row); };
            timer.Tick+=(s,e)=>{ if(scenario!=WechatMode && Catalog.Now>=nextBoundary) Apply(); };
            Closed+=(s,e)=>{ timer.Stop(); closing=true; };
            ready=true; EnterWechatMode(); timer.Start();
        }
        private void EnterPlatformMode() {
            ShowWechatBoard(false); scenario=PlatformMode; cached=false; latitude=longitude=null; snapshot=new Snapshot();
            ModeLabel.Text="平台数据  /  Windows 单次定位";
            Map.CenterLabel="查询中心"; Map.Reset();
            locationStatus="系统定位未请求";
            sourceStatus=feeds.Configured ? "数据源已配置，点击“定位查三平台”开始" :
                "星星充电、云快充、小桔充电均未配置。可在设置中查看接入方式或体验模拟查询。";
            Apply();
        }
        private void LoadQuery() {
            ShowWechatBoard(false);
            latitude=longitude=null;
            ModeLabel.Text="模拟数据  /  虚拟示例城区"; Map.CenterLabel="示例中心";
            var now=Catalog.Now;
            cached=false;
            // Opening the cache also prunes snapshots older than the retention window.
            var saved=store.ReadCache(now);
            if(scenario==2) {
                if(saved!=null) {
                    snapshot=saved; cached=true; sourceStatus="模拟中断 · 三平台均不可用，正在展示缓存";
                } else {
                    snapshot=new Snapshot(); sourceStatus="模拟中断 · 三平台均不可用，本地没有有效缓存";
                }
            } else {
                snapshot=Catalog.Query(now,scenario==0);
                if(scenario==0) store.SaveCache(snapshot);
                sourceStatus=scenario==0 ? "三个模拟数据源已返回" : "部分结果 · 云快充模拟源暂不可用";
            }
            store.Record(scenario==0 ? "demo_query_ok" : scenario==1 ? "demo_partial" : "demo_offline");
            Apply();
        }
        private async void RefreshClick(object sender,RoutedEventArgs e) {
            if(busy) return;
            if(scenario==WechatMode) { await RefreshWechatAsync(); return; }
            if(scenario!=PlatformMode) { LoadQuery(); return; }
            if(!latitude.HasValue) { LocateClick(sender,e); return; }
            SetBusy(true);
            try { await LoadPlatforms(); } finally { SetBusy(false); }
        }
        private void SetBusy(bool value) {
            busy=value;
            Locate.IsEnabled=RefreshButton.IsEnabled=SettingsButton.IsEnabled=!value;
        }
        private async Task LoadPlatforms() {
            sourceStatus="正在读取三平台数据源…"; UpdateStatus();
            var results=await feeds.Query(latitude.Value,longitude.Value);
            snapshot=new Snapshot { Fetched=Catalog.Now, Stations=results.SelectMany(r=>r.Stations).ToList() };
            sourceStatus=string.Join("   ·   ",results.Select(r=>r.Status));
            Apply();
        }
        private void FiltersChanged(object sender,RoutedEventArgs e) {
            if(!ready) return;
            if(sender==Radius) store.SaveRadius(RadiusKm);
            Apply();
        }
        private void Apply() {
            if(scenario==WechatMode) return;
            long now=Catalog.Now;
            if(cached && now-snapshot.Fetched>=86400) { LoadQuery(); return; }
            var id=(Stations.SelectedItem as Row)?.Station.Id;
            var sources=new List<string>();
            if(SourceA.IsChecked==true) sources.Add(Catalog.Star);
            if(SourceB.IsChecked==true) sources.Add(Catalog.Cloud);
            if(SourceC.IsChecked==true) sources.Add(Catalog.Orange);
            var rows=Catalog.Filter(snapshot,RadiusKm,Kind.SelectedItem as string,sources,OnlyPrice.IsChecked==true,Sort.SelectedIndex==1,now);
            binding=true;
            Stations.ItemsSource=rows;
            var choice=rows.FirstOrDefault(r=>r.Station.Id==id)??rows.FirstOrDefault();
            Stations.SelectedItem=choice;
            binding=false;
            Map.Visibility=scenario==PlatformMode && !latitude.HasValue ? Visibility.Hidden : Visibility.Visible;
            Map.ShowRows(rows,choice,RadiusKm);
            Empty.Text=scenario==PlatformMode && !latitude.HasValue ? sourceStatus : "没有匹配站点。可扩大半径或调整筛选。";
            Count.Text=rows.Count+" 个站点";
            Empty.Visibility=rows.Count==0?Visibility.Visible:Visibility.Collapsed;
            ShowDetails(choice); UpdateStatus();
            // Re-evaluate at the first quote expiration or tariff switch, even with no user interaction.
            var china=DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(TimeSpan.FromHours(8));
            var switchAt=china.Hour<7 ? china.Date.AddHours(7) : china.Hour<22 ? china.Date.AddHours(22) : china.Date.AddDays(1).AddHours(7);
            nextBoundary=new DateTimeOffset(switchAt,TimeSpan.FromHours(8)).ToUnixTimeSeconds();
            foreach(var o in snapshot.Stations.SelectMany(s=>s.Offers))
                {
                    if(o.Updated+300>now) nextBoundary=Math.Min(nextBoundary,o.Updated+300);
                    if(o.ValidUntil>now) nextBoundary=Math.Min(nextBoundary,o.ValidUntil.Value);
                }
            if(cached) nextBoundary=Math.Min(nextBoundary,snapshot.Fetched+86400);
        }
        private void UpdateStatus() {
            Status.Text=string.Join("   ·   ", new[]{sourceStatus,snapshot.Fetched>0?(cached?"缓存获取 ":"本次获取 ")+Catalog.Stamp(snapshot.Fetched):null,
                locationStatus,store.Warning}.Where(t=>!string.IsNullOrEmpty(t)));
        }
        private void StationChanged(object sender,SelectionChangedEventArgs e) {
            if(!ready||binding) return;
            var row=Stations.SelectedItem as Row;
            Map.Select(row,true); ShowDetails(row);
        }
        private static TextBlock Text(string value,double size=13,bool bold=false) {
            return new TextBlock {Text=value,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
                TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,2)};
        }
        private static string Money(decimal? price) { return price.HasValue ? price.Value.ToString("0.00") : "暂无价格"; }
        private void ShowDetails(Row row) {
            Details.Children.Clear();
            if(row==null) { Details.Children.Add(Text("选择站点后查看收费明细。")); return; }
            var s=row.Station;
            Details.Children.Add(Text(s.Name,20,true));
            Details.Children.Add(Text(s.Address+"   ·   "+s.Type+"   ·   "+s.Hours));
            Details.Children.Add(Text("运营商  "+s.Operator+"     停车费  "+s.Parking,12));
            foreach(var o in row.Offers) {
                var stack=new StackPanel();
                stack.Children.Add(Text(o.Source+"   /   "+o.OriginalId+"     "+o.State(Catalog.Now),13,true));
                if(o.ValidUntil.HasValue) {
                    stack.Children.Add(Text("电费 "+Money(o.PublishedEnergy)+"    服务费 "+Money(o.Service)+"    合计 "+Money(o.Total)+" 元/kWh",15,true));
                    stack.Children.Add(Text("非会员报价 · 来源有效期至 "+Catalog.Stamp(o.ValidUntil.Value),12));
                } else if(o.Total.HasValue) {
                    stack.Children.Add(Text("电费 "+Money(o.Energy)+"  +  服务费 "+Money(o.Service)+"  =  "+Money(o.Total)+" 元/kWh",15,true));
                    stack.Children.Add(Text("非会员 · 报价时段 "+(Offer.Night(o.Updated)?"22:00–次日 07:00":"07:00–22:00")+"（北京时间）",12));
                    stack.Children.Add(Text("分时电费  07:00–22:00  ¥"+Money(o.DayEnergy)+"    /    22:00–次日 07:00  ¥"+Money(o.NightEnergy)+"  每度",12));
                }
                stack.Children.Add(Text("来源更新 "+Catalog.Stamp(o.Updated)+"    ·    "+(scenario==PlatformMode?"配置的平台数据源":cached?"本地缓存":"模拟数据"),12));
                Details.Children.Add(new Border { Child=stack,Background=(Brush)FindResource("QuoteBackground"),
                    Padding=new Thickness(10,4,10,4),CornerRadius=new CornerRadius(5),Margin=new Thickness(0,6,6,0)});
            }
            Details.Children.Add(Text((scenario==PlatformMode?"":"模拟报价仅供体验。")+"实际费用以充电平台及现场结算为准。",12));
        }
        private void ZoomIn(object s,RoutedEventArgs e) { Map.Zoom(1.4); }
        private void ZoomOut(object s,RoutedEventArgs e) { Map.Zoom(1/1.4); }
        private void ResetMap(object s,RoutedEventArgs e) { Map.Reset(); }

        private async void LocateClick(object sender,RoutedEventArgs e) {
            if(busy) return;
            if(!feeds.Configured) { EnterPlatformMode(); return; }
            if(MessageBox.Show(this,"是否允许本次读取 Windows 位置，并在本机筛选三家平台的附近站点？坐标仅保留在本次会话，不写入日志、缓存或上传至数据源。",
                "单次定位授权",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) {
                locationStatus="本次未授权定位"; UpdateStatus(); return;
            }
            EnterPlatformMode(); SetBusy(true); locationStatus="正在请求系统定位…"; UpdateStatus();
            try {
                var access=await Geolocator.RequestAccessAsync();
                if(access!=GeolocationAccessStatus.Allowed) {
                    locationStatus="系统未允许定位，请检查 Windows 位置隐私设置"; return;
                }
                var locator=new Geolocator { DesiredAccuracy=PositionAccuracy.Default };
                var position=await locator.GetGeopositionAsync(TimeSpan.FromSeconds(5),TimeSpan.FromSeconds(15));
                var center=position.Coordinate.Point.Position;
                latitude=center.Latitude; longitude=center.Longitude; Map.CenterLabel="我的位置";
                locationStatus="系统定位 · 精度约 "+position.Coordinate.Accuracy.ToString("0")+" 米";
                await LoadPlatforms();
            } catch(UnauthorizedAccessException) { locationStatus="系统拒绝定位，请检查 Windows 位置权限"; }
            catch(Exception) { locationStatus="未取得位置，请检查系统定位服务后重试"; }
            finally { SetBusy(false); UpdateStatus(); }
        }
        private void SettingsClick(object sender,RoutedEventArgs e) {
            var dialog=new Window { Owner=this,Title="设置与隐私",Width=Math.Min(470,SystemParameters.WorkArea.Width),SizeToContent=SizeToContent.Height,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false };
            var panel=new StackPanel { Margin=new Thickness(20) };
            dialog.Content=panel;
            panel.Children.Add(Text("设置与隐私",22,true));
            panel.Children.Add(Text("附近充电站  v0.3.0  ·  Windows x64 便携原型",13));
            panel.Children.Add(Text("数据模式",15,true));
            var modes=new ComboBox { ItemsSource=new[]{"模拟：三平台可用","模拟：云快充故障","模拟：全部中断（查看缓存）","平台数据：查询真实位置","微信小程序比价"},SelectedIndex=scenario,Margin=new Thickness(0,5,0,10) };
            panel.Children.Add(modes);
            panel.Children.Add(Text("平台数据从程序目录 data/feeds 读取。为星星充电、云快充、小桔充电分别配置 star、cloud、orange 的授权 JSON 文件或 HTTPS 地址，格式见随包 README。模拟模式使用虚拟站点。"));
            panel.Children.Add(Text("本地保留查询半径、最近一次完整模拟结果（24 小时）及诊断事件。日志仅含时间与事件类型。",13));
            var privacy=new Button {Content="打开 Windows 位置隐私设置",Margin=new Thickness(0,8,0,2)};
            privacy.Click+=(s,a)=>{try { Process.Start(new ProcessStartInfo("ms-settings:privacy-location"){UseShellExecute=true}); }
                catch(Exception) {MessageBox.Show(dialog,"请在 Windows 设置中搜索“位置隐私设置”。");}};
            panel.Children.Add(privacy);
            var clear=new Button {Content="清除查询偏好、缓存和日志",Margin=new Thickness(0,4,0,9)};
            clear.Click+=(s,a)=>{
                if(MessageBox.Show(dialog,"清除查询偏好、模拟缓存和诊断日志？你自行提供的平台数据源文件会保留。","清除本地数据",MessageBoxButton.YesNo,
                    MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                bool cleared=store.Clear(); ready=false;
                Radius.SelectedValue=5; Kind.SelectedIndex=Sort.SelectedIndex=0; SourceA.IsChecked=SourceB.IsChecked=SourceC.IsChecked=true; OnlyPrice.IsChecked=false;
                ready=true; EnterPlatformMode();
                sourceStatus=cleared?"查询偏好、模拟缓存和诊断日志已清除":"部分文件未能清除，请检查目录权限";
                Map.Reset(); Apply(); dialog.Close();
            };
            panel.Children.Add(clear);
            var done=new Button {Content="完成",HorizontalAlignment=HorizontalAlignment.Right,IsDefault=true};
            done.Click+=(s,a)=>{ if(scenario!=modes.SelectedIndex){ scenario=modes.SelectedIndex; locationStatus="系统定位未请求"; Map.Reset(); if(scenario==WechatMode) EnterWechatMode(); else if(scenario==PlatformMode) EnterPlatformMode(); else LoadQuery(); } dialog.Close(); };
            panel.Children.Add(done); dialog.ShowDialog();
        }
    }
}
