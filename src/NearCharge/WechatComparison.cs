using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NearCharge
{
    public sealed class WechatComparisonRow
    {
        public string Platform { get; internal set; }
        public string Station { get; internal set; }
        public string City { get; internal set; }
        public decimal Value { get; internal set; }
        public decimal EnergyValue { get; internal set; }
        public decimal ServiceValue { get; internal set; }
        public string PriceType { get; internal set; }
        public string Period { get; internal set; }
        public double DistanceKm { get; internal set; }
        public DateTimeOffset Observed { get; internal set; }
        public string Price { get { return Value.ToString("0.00###"); } }
        public string Distance { get { return "约 "+DistanceKm.ToString("0.###")+" km"; } }
        public string Energy { get { return EnergyValue.ToString("0.00###"); } }
        public string Service { get { return ServiceValue.ToString("0.00###"); } }
        public string ReadTime { get { return Observed.ToOffset(TimeSpan.FromHours(8)).ToString("HH:mm:ss",CultureInfo.InvariantCulture); } }
    }

    public partial class MainWindow
    {
        private bool closing;

        private async Task RefreshWechatAsync() {
            RefreshButton.IsEnabled=false;
            RefreshButton.Content="正在读取…";
            WechatGrid.ItemsSource=null;
            WechatSources.Text="";
            var rows=new List<WechatComparisonRow>();
            var statuses=new List<string>();
            try {
                foreach(var platform in new[]{Platforms.Didi,Platforms.Teld,Platforms.StateGrid}) {
                    if(closing) return;
                    Status.Text="正在打开 "+platform+" 的站点价格详情…";
                    int count=rows.Count;
                    try {
                        statuses.Add(await ReadWechatPlatform(platform,rows));
                    } catch(WechatWindowNotOpenException) {
                        statuses.Add(platform+" · 请在微信打开附近站点页面");
                    } catch(InvalidOperationException e) {
                        statuses.Add(platform+" · "+e.Message);
                    } catch(Exception) {
                        statuses.Add(platform+" · 当前页面读取失败");
                    }
                    if(rows.Count>count && !statuses.Last().Contains("已核对")) statuses[statuses.Count-1]+="（保留已核对报价）";
                    WechatSources.Text=string.Join(Environment.NewLine,statuses);
                    WechatGrid.ItemsSource=rows.OrderBy(r=>r.PriceType=="普通价"?0:1).ThenBy(r=>r.DistanceKm).ToList();
                }
            } finally {
                if(!closing) {
                    RefreshButton.IsEnabled=true;
                    RefreshButton.Content="刷新微信报价";
                    var cities=rows.Select(r=>r.City).Where(c=>!string.IsNullOrEmpty(c)).Distinct().ToList();
                    Status.Text=rows.Select(r=>r.Platform).Distinct().Count()+"/3 个平台 · "+rows.Count+
                        " 条当前时段报价 · "+(cities.Count>1?"小程序显示了不同城市，请确认定位":"距离及适用价格以小程序为准");
                    Activate();
                }
            }
        }

        private async Task<string> ReadWechatPlatform(string platform,List<WechatComparisonRow> rows) {
            var frame=await WechatWindow.ReadAsync(platform);
            var attempted=new HashSet<string>();
            int added=0;
            var open=WechatPrices.OpenDidiStation(frame);
            if(open!=null && !closing) {
                var detail=await ReadDidiTariff(frame);
                frame=detail.Frame;
                if(detail.Tariff!=null) {
                    rows.Add(ToRow(platform,null,open,detail.Tariff));
                    attempted.Add(open.Name);
                    added++;
                }
            }
            for(int back=0;back<2 && !closing && !WechatPrices.Nearby(frame);back++) {
                bool stationDetail=WechatPrices.PriceLink(frame)!=null && frame.Lines.Any(l=>WechatPrices.Clean(l.Text)=="扫码充电");
                if(!await WechatNavigation.TryBackAsync(frame,stationDetail)) break;
                frame=await ReadAfterNavigation(platform);
            }
            if(closing) return platform+" · 已取消";
            if(!WechatPrices.Nearby(frame)) return platform+" · "+(added>0?"已核对当前站点，浏览更多请返回附近列表":"请返回附近站点列表");
            if(platform==Platforms.Didi)
                for(int up=0;up<2 && !closing && WechatWindow.TryScroll(frame,1200);up++)
                    frame=await ReadAfterNavigation(platform);
            string city=platform==Platforms.Didi?null:WechatPrices.City(frame);
            for(int i=0;i<4 && added<3 && !closing;i++) {
                var station=WechatPrices.Stations(frame).FirstOrDefault(s=>!attempted.Contains(s.Name));
                if(station==null && WechatWindow.TryScroll(frame,-240)) {
                    frame=await ReadAfterNavigation(platform);
                    station=WechatPrices.Stations(frame).FirstOrDefault(s=>!attempted.Contains(s.Name));
                }
                if(station==null) break;
                attempted.Add(station.Name);
                var title=station.Title;
                if(!WechatWindow.TryClickRecognized(frame,title.Left+title.Width*.46,title.Top+title.Height*.5)) break;
                frame=await WaitForFrame(platform,next=>!WechatPrices.Nearby(next) && WechatPrices.HasStation(next,station));
                if(WechatPrices.Nearby(frame)) continue;
                if(!WechatPrices.HasStation(frame,station)) break;
                var tariff=WechatPrices.CurrentTariff(frame,DateTimeOffset.Now);
                var link=WechatPrices.PriceLink(frame);
                bool pricePage=false;
                if(!closing && link!=null && platform!=Platforms.Didi &&
                    WechatWindow.TryClickRecognized(frame,link.Left+link.Width/2,link.Top+link.Height/2)) {
                    frame=await WaitForFrame(platform,IsPricePage);
                    pricePage=IsPricePage(frame);
                    if(pricePage || WechatPrices.HasStation(frame,station))
                        tariff=WechatPrices.CurrentTariff(frame,DateTimeOffset.Now)??tariff;
                }
                if(!pricePage && tariff==null && platform==Platforms.Didi) {
                    var detail=await ReadDidiTariff(frame);
                    frame=detail.Frame;
                    tariff=detail.Tariff;
                }
                if(tariff!=null) {
                    rows.Add(ToRow(platform,city,station,tariff));
                    added++;
                }
                if(pricePage && !closing) {
                    if(!await WechatNavigation.TryBackAsync(frame,false)) break;
                    frame=await ReadAfterNavigation(platform);
                }
                if(closing || !await WechatNavigation.TryBackAsync(frame,true)) break;
                frame=await ReadAfterNavigation(platform);
                if(!WechatPrices.Nearby(frame)) frame=await WaitForFrame(platform,WechatPrices.Nearby);
                if(!WechatPrices.Nearby(frame)) break;
            }
            return platform+(string.IsNullOrEmpty(city)?"":"（"+city+"）")+" · "+
                (added>0?"已核对 "+added+" 站的当前电费和服务费":"未核对到完整分项，请检查附近列表或价格详情");
        }

        private static WechatComparisonRow ToRow(string platform,string city,WechatStation station,WechatTariff tariff) {
            return new WechatComparisonRow { Platform=platform,Station=station.Name,City=city??WechatPrices.CityFromStation(station.Name),
                Value=tariff.Total,EnergyValue=tariff.Energy,ServiceValue=tariff.Service,PriceType=tariff.PriceType,
                Period=tariff.Period,DistanceKm=station.DistanceKm,Observed=DateTimeOffset.Now };
        }

        private async Task<(WechatFrame Frame,WechatTariff Tariff)> ReadDidiTariff(WechatFrame frame) {
            var tariff=WechatPrices.CurrentTariff(frame,DateTimeOffset.Now);
            for(int scroll=0;scroll<3 && tariff==null && !closing && WechatWindow.TryScroll(frame,scroll==0?-480:-180);scroll++) {
                frame=await ReadAfterNavigation(Platforms.Didi);
                tariff=WechatPrices.CurrentTariff(frame,DateTimeOffset.Now);
            }
            return (frame,tariff);
        }

        private static bool IsPricePage(WechatFrame frame) {
            return frame.Lines.Any(l=>l.Top<frame.Height*.105 &&
                (WechatPrices.Clean(l.Text)=="价格详情" || WechatPrices.Clean(l.Text)=="充电价格详情"));
        }

        private async Task<WechatFrame> WaitForFrame(string platform,Func<WechatFrame,bool> ready) {
            var last=await ReadAfterNavigation(platform);
            for(int i=0;i<5 && !closing && !ready(last);i++)
                last=await ReadAfterNavigation(platform);
            return last;
        }

        private static async Task<WechatFrame> ReadAfterNavigation(string platform) {
            await Task.Delay(720);
            return await WechatWindow.ReadAsync(platform);
        }
    }
}
