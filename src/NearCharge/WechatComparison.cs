using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace NearCharge
{
    public sealed class WechatComparisonRow
    {
        internal WechatQuote Quote;
        internal DateTimeOffset Observed;
        public string Platform { get { return Quote.Platform; } }
        public string Station { get { return Quote.Station; } }
        public string Price { get { return Quote.Total.ToString("0.00##"); } }
        public string PriceType { get { return Quote.PriceType; } }
        public string Distance { get { return Quote.DistanceKm.HasValue ? "约 "+Quote.DistanceKm.Value.ToString("0.###")+" km" : "—"; } }
        public string Energy { get { return Amount(Quote.Energy); } }
        public string Service { get { return Amount(Quote.Service); } }
        public string Period { get { return Quote.Period??"—"; } }
        public string ReadTime { get { return Observed.ToOffset(TimeSpan.FromHours(8)).ToString("HH:mm:ss",CultureInfo.InvariantCulture); } }
        private static string Amount(decimal? value) { return value.HasValue ? value.Value.ToString("0.00##") : "—"; }
    }

    public partial class MainWindow
    {
        private const int WechatMode=4;
        private bool closing;
        private bool WechatActive { get { return !closing && scenario==WechatMode; } }

        private void ShowWechatBoard(bool show) {
            WechatArea.Visibility=WechatToolbar.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            FeedArea.Visibility=FeedFilters.Visibility=show?Visibility.Collapsed:Visibility.Visible;
            RefreshButton.Content=show?"刷新微信报价":"刷新查询";
        }

        private void EnterWechatMode() {
            scenario=WechatMode;
            cached=false; latitude=longitude=null; snapshot=new Snapshot();
            ShowWechatBoard(true);
            ModeLabel.Text="微信小程序比价";
            WechatGrid.ItemsSource=null;
            WechatSources.Text="在电脑版微信打开滴滴充电、星星充电、云快充的附近列表，然后点击刷新。";
            Status.Text="距离取自小程序定位。普通价可以排序，会员价和优惠价保留原有标签。";
        }

        private async Task RefreshWechatAsync() {
            SetBusy(true);
            RefreshButton.Content="正在读取…";
            WechatGrid.ItemsSource=null;
            WechatSources.Text="";
            var rows=new List<WechatComparisonRow>();
            var statuses=new List<string>();
            try {
                foreach(var platform in new[]{Catalog.Orange,Catalog.Star,Catalog.Cloud}) {
                    if(!WechatActive) break;
                    Status.Text="正在读取 "+platform+" 小程序…";
                    try {
                        statuses.Add(await ReadWechatPlatform(platform,rows));
                    } catch(WechatWindowNotOpenException) {
                        statuses.Add(platform+" · 请在微信打开小程序");
                    } catch(InvalidOperationException ex) {
                        statuses.Add(platform+" · "+ex.Message);
                    } catch(Exception) {
                        statuses.Add(platform+" · 当前页面读取失败");
                    }
                    WechatSources.Text=string.Join(Environment.NewLine,statuses);
                    WechatGrid.ItemsSource=rows.OrderBy(r=>r.Quote.Comparable?0:1)
                        .ThenBy(r=>r.Quote.Comparable?r.Quote.Total:decimal.MaxValue)
                        .ThenBy(r=>r.Quote.DistanceKm??double.MaxValue).ToList();
                }
            } finally {
                if(WechatActive) {
                    SetBusy(false);
                    RefreshButton.Content="刷新微信报价";
                    Status.Text=rows.Count+" 条页面报价 · 读取时间为北京时间 · 以小程序结算为准";
                    Activate();
                }
            }
        }

        private static async Task<WechatFrame> FindWechatPage(string platform) {
            try { return await WechatWindow.ReadAsync(platform); }
            catch(WechatWindowNotOpenException) {
                if(!await WechatNavigation.TryOpenRecentAsync(platform)) throw;
            }
            await Task.Delay(1600);
            return await WechatWindow.ReadAsync(platform);
        }

        private async Task<string> ReadWechatPlatform(string platform,List<WechatComparisonRow> rows) {
            var frame=await FindWechatPage(platform);
            var page=WechatPrices.Parse(platform,frame.Lines);
            if(!WechatActive) return platform+" · 已取消";
            bool refreshed=false;
            if(page.IsNearby && !page.IsDetail && await Task.Run(()=>WechatWindow.TryRefresh(frame))) {
                await Task.Delay(1200);
                frame=await WechatWindow.ReadAsync(platform);
                page=WechatPrices.Parse(platform,frame.Lines);
                refreshed=true;
            }
            var quotes=new Dictionary<string,WechatComparisonRow>();
            AddObserved(quotes,page);
            if(page.IsDetail) {
                var station=page.Station;
                if(string.IsNullOrEmpty(station) && WechatWindow.TryScroll(frame,1200)) {
                    await Task.Delay(330);
                    frame=await WechatWindow.ReadAsync(platform);
                    page=WechatPrices.Parse(platform,frame.Lines);
                    station=page.Station;
                    AddObserved(quotes,page);
                }
                if(!string.IsNullOrEmpty(station) && page.Quotes.All(q=>!q.Energy.HasValue) && WechatWindow.TryScroll(frame,-480)) {
                    await Task.Delay(390);
                    var detail=await WechatWindow.ReadAsync(platform);
                    if(detail.WindowHandle==frame.WindowHandle)
                        AddObserved(quotes,WechatPrices.ParseDetail(platform,detail.Lines,station));
                    frame=detail;
                }
                if(WechatActive && await WechatNavigation.TryReturnToListAsync(frame)) {
                    await Task.Delay(400);
                    frame=await WechatWindow.ReadAsync(platform);
                    page=WechatPrices.Parse(platform,frame.Lines);
                    AddObserved(quotes,page);
                }
            }
            if(page.IsNearby && !page.IsDetail) {
                for(int i=0;i<2 && WechatActive && WechatWindow.TryScroll(frame,-360);i++) {
                    await Task.Delay(400);
                    frame=await WechatWindow.ReadAsync(platform);
                    var next=WechatPrices.Parse(platform,frame.Lines);
                    if(!next.IsNearby || next.IsDetail) break;
                    int before=quotes.Count;
                    AddObserved(quotes,next);
                    if(quotes.Count==before) break;
                }
                if(WechatActive && WechatWindow.TryScroll(frame,1200)) {
                    await Task.Delay(450);
                    frame=await WechatWindow.ReadAsync(platform);
                    page=WechatPrices.Parse(platform,frame.Lines);
                }
            }
            if(WechatActive && page.IsNearby && !page.IsDetail) {
                try { await ReadWechatStation(frame,page,quotes); }
                catch(InvalidOperationException) { /* The list remains usable when optional details vanish. */ }
            }
            rows.AddRange(quotes.Values);
            if(quotes.Count==0) return platform+" · 未识别到报价，请打开附近站点列表，并关闭遮挡报价的弹窗";
            var source=refreshed?"已触发页面刷新":"已读取页面，平台更新时间未显示";
            return platform+" · "+quotes.Count+" 条 · "+source+(page.IsDetail?" · 来自当前站点详情":"");
        }

        private async Task ReadWechatStation(WechatFrame frame,WechatPricePage page,Dictionary<string,WechatComparisonRow> quotes) {
            var choice=page.Quotes.OrderBy(q=>q.DistanceKm??double.MaxValue).FirstOrDefault();
            if(choice==null || !WechatWindow.TryClickRecognized(frame,choice.TapX,choice.TapY)) return;
            await Task.Delay(620);
            if(!WechatActive) return;
            var detail=await WechatWindow.ReadAsync(frame.Platform);
            var opened=WechatPrices.Parse(frame.Platform,detail.Lines);
            if(detail.WindowHandle!=frame.WindowHandle || !opened.IsDetail || opened.Station!=choice.Station) return;
            AddObserved(quotes,opened);
            for(int attempt=0;attempt<3 && WechatActive && opened.Quotes.All(q=>!q.Energy.HasValue)
                && WechatWindow.TryScroll(detail,-240);attempt++) {
                await Task.Delay(420);
                detail=await WechatWindow.ReadAsync(frame.Platform);
                if(detail.WindowHandle!=frame.WindowHandle) return;
                opened=WechatPrices.ParseDetail(frame.Platform,detail.Lines,choice.Station);
                AddObserved(quotes,opened);
            }
            if(WechatActive) await WechatNavigation.TryReturnToListAsync(detail);
        }

        private static void AddObserved(IDictionary<string,WechatComparisonRow> rows,WechatPricePage page) {
            foreach(var q in page.Quotes) {
                WechatComparisonRow previous;
                if(rows.TryGetValue(q.Station,out previous)) {
                    if(!q.Energy.HasValue && previous.Quote.Energy.HasValue) continue;
                    if(!q.DistanceKm.HasValue) q.DistanceKm=previous.Quote.DistanceKm;
                }
                rows[q.Station]=new WechatComparisonRow { Quote=q,Observed=DateTimeOffset.Now };
            }
        }
    }
}
