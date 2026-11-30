using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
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

    public sealed class SupplierQuotes : INotifyPropertyChanged
    {
        internal const int Limit=10;
        private string status="等待刷新";
        public string Platform { get; }
        public ObservableCollection<WechatComparisonRow> Rows { get; } = new ObservableCollection<WechatComparisonRow>();
        public string Status {
            get { return status; }
            internal set {
                status=value;
                PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(Status)));
            }
        }
        public event PropertyChangedEventHandler PropertyChanged;
        internal SupplierQuotes(string platform) { Platform=platform; }

        internal void AddVerified(WechatComparisonRow row) {
            if(Rows.Count>=Limit || row.Platform!=Platform ||
                Rows.Any(old=>WechatPrices.Clean(old.Station)==WechatPrices.Clean(row.Station))) return;
            int index=0;
            while(index<Rows.Count && Rows[index].DistanceKm<=row.DistanceKm) index++;
            Rows.Insert(index,row);
        }
    }

    public partial class MainWindow
    {
        private bool closing;
        private readonly SupplierQuotes[] suppliers = {
            new SupplierQuotes(Platforms.Didi),new SupplierQuotes(Platforms.Teld),new SupplierQuotes(Platforms.StateGrid)
        };

        private async Task RefreshWechatAsync() {
            RefreshButton.IsEnabled=false;
            RefreshButton.Content="正在读取…";
            foreach(var supplier in suppliers) {
                supplier.Rows.Clear();
                supplier.Status="等待查询";
            }
            try {
                foreach(var supplier in suppliers) {
                    if(closing) return;
                    supplier.Status="正在核对站点价格详情…";
                    Status.Text="正在查询 "+supplier.Platform+" · 可查看已经核对的分项报价";
                    try {
                        supplier.Status=await ReadWechatPlatform(supplier);
                    } catch(WechatWindowNotOpenException) {
                        supplier.Status="请在微信打开附近站点页面";
                    } catch(InvalidOperationException e) {
                        supplier.Status=e.Message;
                    } catch(Exception) {
                        supplier.Status="当前页面读取失败";
                    }
                }
            } finally {
                if(!closing) {
                    RefreshButton.IsEnabled=true;
                    RefreshButton.Content="刷新微信报价";
                    var rows=suppliers.SelectMany(s=>s.Rows).ToList();
                    var cities=rows.Select(r=>r.City).Where(c=>!string.IsNullOrEmpty(c)).Distinct().ToList();
                    Status.Text=suppliers.Count(s=>s.Rows.Count>0)+"/3 个平台 · "+rows.Count+
                        " 条当前时段报价 · "+(cities.Count>1?"小程序显示了不同城市，请确认定位":"距离及适用价格以小程序为准");
                    Activate();
                }
            }
        }

        private async Task<string> ReadWechatPlatform(SupplierQuotes supplier) {
            string platform=supplier.Platform;
            var frame=await WechatWindow.ReadAsync(platform);
            var attempted=new HashSet<string>();
            var open=WechatPrices.OpenDidiStation(frame);
            if(open!=null && !closing) {
                var detail=await ReadDidiTariff(frame);
                frame=detail.Frame;
                if(detail.Tariff!=null) {
                    supplier.AddVerified(ToRow(platform,null,open,detail.Tariff));
                    attempted.Add(WechatPrices.Clean(open.Name));
                }
            }
            for(int back=0;back<2 && !closing && !WechatPrices.Nearby(frame);back++) {
                bool stationDetail=WechatPrices.PriceLink(frame)!=null && frame.Lines.Any(l=>WechatPrices.Clean(l.Text)=="扫码充电");
                if(!await WechatNavigation.TryBackAsync(frame,stationDetail)) break;
                frame=await ReadAfterNavigation(platform);
            }
            if(closing) return "已取消";
            if(!WechatPrices.Nearby(frame)) return supplier.Rows.Count>0?"已核对当前站点，请返回附近列表查看更多":"请返回附近站点列表";
            if(platform==Platforms.Didi)
                for(int up=0;up<2 && !closing && WechatWindow.TryScroll(frame,1200);up++)
                    frame=await ReadAfterNavigation(platform);
            if(platform==Platforms.StateGrid && !closing && await WechatNavigation.TryExpandStateGridAsync(frame))
                frame=await ReadAfterNavigation(platform);
            string city=platform==Platforms.Didi?null:WechatPrices.City(frame);
            for(int i=0;i<30 && supplier.Rows.Count<SupplierQuotes.Limit && !closing;i++) {
                var candidate=await FindNextStation(frame,attempted);
                frame=candidate.Frame;
                var station=candidate.Station;
                if(station==null) break;
                attempted.Add(WechatPrices.Clean(station.Name));
                var title=station.Title;
                if(!WechatWindow.TryClickRecognized(frame,title.Left+title.Width*.46,title.Top+title.Height*.5)) break;
                frame=await WaitForFrame(platform,next=>!WechatPrices.Nearby(next) && WechatPrices.HasStation(next,station));
                if(WechatPrices.Nearby(frame)) continue;
                if(!WechatPrices.HasStation(frame,station)) {
                    if(!await WechatNavigation.TryBackAsync(frame,false)) break;
                    frame=await WaitForFrame(platform,WechatPrices.Nearby);
                    continue;
                }
                var tariff=WechatPrices.CurrentTariff(frame,DateTimeOffset.Now);
                var link=WechatPrices.PriceLink(frame);
                bool pricePage=false;
                if(platform==Platforms.Teld && (link==null || link.Top>frame.Height*.65) && !closing &&
                    WechatWindow.TryScroll(frame,-180,.64)) {
                    frame=await ReadAfterNavigation(platform);
                    link=WechatPrices.PriceLink(frame);
                }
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
                    supplier.AddVerified(ToRow(platform,city,station,tariff));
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
            if(supplier.Rows.Count==SupplierQuotes.Limit) return "已核对 10 站";
            return supplier.Rows.Count==0?"未核对到完整分项，请检查附近列表或价格详情":
                "本次核对 "+supplier.Rows.Count+" 站，可展示的完整报价不足 10 条";
        }

        private async Task<(WechatFrame Frame,WechatStation Station)> FindNextStation(WechatFrame frame,HashSet<string> attempted) {
            for(int scroll=0;scroll<=10 && !closing && WechatPrices.Nearby(frame);scroll++) {
                var stations=WechatPrices.Stations(frame);
                var station=stations.FirstOrDefault(s=>!attempted.Contains(WechatPrices.Clean(s.Name)));
                if(station!=null) return (frame,station);
                if(frame.Platform==Platforms.StateGrid && await WechatNavigation.TryExpandStateGridAsync(frame)) {
                    frame=await ReadAfterNavigation(frame.Platform);
                    continue;
                }
                if(scroll==10 || !WechatWindow.TryScroll(frame,-240,.77)) break;
                frame=await ReadAfterNavigation(frame.Platform);
            }
            return (frame,null);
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
