using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace NearCharge
{
    public sealed class WechatComparisonRow
    {
        public string Platform { get; internal set; }
        public string Station { get; internal set; }
        public string City { get; internal set; }
        public string ChargeType { get; internal set; }
        public decimal? Value { get; internal set; }
        public decimal? EnergyValue { get; internal set; }
        public decimal? ServiceValue { get; internal set; }
        public string PriceType { get; internal set; }
        public string Period { get; internal set; }
        public double DistanceKm { get; internal set; }
        public DateTimeOffset Observed { get; internal set; }
        internal PortCount Fast, Slow, Unspecified;
        public string Price { get { return FormatAmount(Value); } }
        public string Distance { get { return "约 "+DistanceKm.ToString("0.###")+" km"; } }
        public string Energy { get { return FormatAmount(EnergyValue); } }
        public string Service { get { return FormatAmount(ServiceValue); } }
        public string FastPorts { get { return Fast!=null?"快充 "+Fast.Idle+"/"+Fast.Total:null; } }
        public string SlowPorts { get { return Slow!=null?"慢充 "+Slow.Idle+"/"+Slow.Total:null; } }
        public string OtherPorts { get { return Unspecified!=null?"桩型未标明 "+Unspecified.Idle+"/"+Unspecified.Total:null; } }
        public string ChargeTypeNote {
            get {
                if(ChargeType=="快充" && Fast!=null || ChargeType=="慢充" && Slow!=null ||
                    ChargeType=="快慢充均有" && Fast!=null && Slow!=null ||
                    ChargeType=="桩型未标明" && (Fast!=null || Slow!=null || Unspecified!=null)) return null;
                if(ChargeType=="快慢充（报价未区分）" && Fast!=null && Slow!=null) return "报价未区分桩型";
                return ChargeType;
            }
        }
        public string FeeSummary { get { return EnergyValue.HasValue && ServiceValue.HasValue ? "电费 "+Energy+"   服务费 "+Service : null; } }
        private static string FormatAmount(decimal? value) { return value?.ToString("0.00###")??"—"; }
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
        private TaskCompletionSource<bool> paused;
        private sealed class PromoPageException : InvalidOperationException { }
        private sealed class UnexpectedPageException : InvalidOperationException { }
        private const int MaxStationAttempts=45;

        private void PauseClick(object sender,RoutedEventArgs e) {
            if(paused!=null) {
                ResumeRead();
                Status.Text="继续读取…";
                return;
            }
            paused=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            PauseButton.Content="继续读取";
            Status.Text="已暂停 · 保留本轮已核对报价";
        }

        private void ResumeRead() {
            var gate=paused;
            paused=null;
            PauseButton.Content="暂停读取";
            gate?.TrySetResult(true);
        }

        private async Task WaitUntilReading() {
            while(paused!=null) await paused.Task;
            if(closing) throw new OperationCanceledException();
        }

        private readonly SupplierQuotes[] suppliers = {
            new SupplierQuotes(Platforms.Didi),new SupplierQuotes(Platforms.Teld),new SupplierQuotes(Platforms.StateGrid),
            new SupplierQuotes(Platforms.StarCharge)
        };
        private readonly Dictionary<string,ConnectorIconHints> connectorHints=new Dictionary<string,ConnectorIconHints> {
            { Platforms.StateGrid,new ConnectorIconHints() }, { Platforms.StarCharge,new ConnectorIconHints() }
        };
        private bool capturingConnectorTypes;

        private async void CaptureConnectorTypes(object sender,EventArgs e) {
            if(closing || capturingConnectorTypes || !RefreshButton.IsEnabled) return;
            var handle=WechatWindow.ForegroundConnectorWindow(out string platform);
            if(handle==IntPtr.Zero) return;
            capturingConnectorTypes=true;
            try {
                var frame=await Task.Run(()=>WechatWindow.ReadForegroundConnectorWindow(handle,platform));
                if(frame!=null && !closing) connectorHints[platform].Apply(handle,false,BackgroundRows(frame));
            } catch(InvalidOperationException) {
                // WeChat may close or replace the list while it is being sampled.
            } finally {
                capturingConnectorTypes=false;
            }
        }

        private async Task RefreshSilentlyAsync() {
            RefreshButton.IsEnabled=DetailButton.IsEnabled=false;
            PauseButton.IsEnabled=true;
            RefreshButton.Content="后台读取…";
            foreach(var supplier in suppliers) {
                supplier.Rows.Clear();
                supplier.Status="后台读取中";
            }
            Status.Text=suppliers.Length+" 个平台并行读取。桩数按空闲／总数显示。";
            try {
                await Task.WhenAll(suppliers.Select(ReadSupplierSilently));
            } finally {
                if(!closing) {
                    RefreshButton.IsEnabled=DetailButton.IsEnabled=true;
                    PauseButton.IsEnabled=false;
                    ResumeRead();
                    RefreshButton.Content="刷新微信报价";
                    Status.Text=suppliers.Count(s=>s.Rows.Count>0)+"/"+suppliers.Length+" 个平台 · "+suppliers.Sum(s=>s.Rows.Count)+
                        " 条后台记录 · 桩数为空闲／总数";
                }
            }
        }

        private async Task ReadSupplierSilently(SupplierQuotes supplier) {
            try {
                await WaitUntilReading();
                var frame=await WechatWindow.ReadBackgroundAsync(supplier.Platform);
                var rows=await Task.Run(()=>BackgroundRows(frame));
                await WaitUntilReading();
                if(connectorHints.TryGetValue(frame.Platform,out var hints)) hints.Apply(frame.WindowHandle,frame.IsMinimized,rows);
                foreach(var row in rows) supplier.AddVerified(row);
                supplier.Status=rows.Count>0 ? "后台读取 "+supplier.Rows.Count+" 站 · 桩数为空闲／总数" :
                    WechatPrices.IsPromotion(frame) ? "当前为活动页，请返回附近列表" : "请打开附近列表或含分项价格的站点页";
            } catch(OperationCanceledException) when(closing) { }
            catch(InvalidOperationException error) {
                if(!closing) supplier.Status=error.Message;
            } catch(Exception) {
                if(!closing) supplier.Status="后台页面暂不可读取";
            }
        }

        internal static List<WechatComparisonRow> BackgroundRows(WechatFrame frame) {
            var now=DateTimeOffset.Now;
            var rows=new List<WechatComparisonRow>();
            if(WechatPrices.IsPromotion(frame)) return rows;
            var cards=WechatPrices.Stations(frame,true);
            foreach(var station in cards.Take(SupplierQuotes.Limit)) {
                var amount=WechatPrices.CardPrice(frame,WechatPrices.CardLines(frame,station,cards,true),out string type);
                rows.Add(new WechatComparisonRow { Platform=frame.Platform,Station=station.Name,
                    City=WechatPrices.CityFromStation(station.Name)??(frame.Platform==Platforms.Didi?null:WechatPrices.City(frame)),
                    DistanceKm=station.DistanceKm,ChargeType=station.Connector??"桩型未标明",
                    Fast=station.Fast,Slow=station.Slow,Unspecified=station.Unspecified,Observed=now,
                    Value=amount,PriceType=type??"报价未读取" });
            }
            if(cards.Count==0) {
                var station=WechatPrices.OpenDidiStation(frame);
                var tariff=station==null?null:WechatPrices.CurrentTariff(frame,now);
                if(tariff!=null) rows.Add(ToRow(frame.Platform,null,station,tariff));
            }
            return rows;
        }

        private async Task RefreshWechatAsync() {
            RefreshButton.IsEnabled=DetailButton.IsEnabled=false;
            PauseButton.IsEnabled=true;
            string interruption=null;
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
                    } catch(InvalidOperationException e) when(e is PromoPageException || e is UnexpectedPageException) {
                        interruption=e is PromoPageException?"进入广告页":"进入无法确认的页面";
                        supplier.Status=interruption+"，本轮已停止。返回附近列表后可重新刷新。";
                        foreach(var remaining in suppliers.SkipWhile(s=>s!=supplier).Skip(1)) remaining.Status="本轮未读取";
                        break;
                    } catch(OperationCanceledException) when(closing) { return; }
                    catch(WechatWindowNotOpenException) {
                        supplier.Status="请在微信打开附近站点页面";
                    } catch(InvalidOperationException e) {
                        supplier.Status=e.Message;
                    } catch(Exception) {
                        supplier.Status="当前页面读取失败";
                    }
                }
            } finally {
                if(!closing) {
                    PauseButton.IsEnabled=false;
                    ResumeRead();
                    RefreshButton.IsEnabled=DetailButton.IsEnabled=true;
                    RefreshButton.Content="刷新微信报价";
                    var rows=suppliers.SelectMany(s=>s.Rows).ToList();
                    var cities=rows.Select(r=>r.City).Where(c=>!string.IsNullOrEmpty(c)).Distinct().ToList();
                    Status.Text=(interruption==null?"":interruption+" · 本轮已中止 · ")+suppliers.Count(s=>s.Rows.Count>0)+"/"+suppliers.Length+" 个平台 · "+rows.Count+
                        " 条当前时段报价 · "+(cities.Count>1?"小程序显示了不同城市，请确认定位":"距离及适用价格以小程序为准");
                }
            }
        }

        private async Task<string> ReadWechatPlatform(SupplierQuotes supplier) {
            string platform=supplier.Platform;
            var frame=await ReadSafePage(platform);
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
                bool stationDetail=(platform==Platforms.StarCharge || WechatPrices.PriceLink(frame)!=null) &&
                    WechatPrices.HasStationControls(frame);
                if(!await WechatNavigation.TryBackAsync(frame,stationDetail)) break;
                frame=await ReadAfterNavigation(platform);
            }
            if(closing) return "已取消";
            if(!WechatPrices.Nearby(frame)) return supplier.Rows.Count>0?"已核对当前站点，请返回附近列表查看更多":"请返回附近站点列表";
            for(int up=0;up<3 && !closing && WechatPrices.Nearby(frame) && WechatWindow.TryScroll(frame,1200,.69);up++)
                frame=await ReadAfterNavigation(platform);
            if(platform==Platforms.StateGrid && !closing && await WechatNavigation.TryExpandStateGridAsync(frame))
                frame=await ReadAfterNavigation(platform);
            if(platform==Platforms.Teld) frame=await PreferNearestTeld(frame);
            string city=platform==Platforms.Didi?null:WechatPrices.City(frame);
            int inspected=0, unavailable=0, outside=0;
            string stopReason="没有更多可识别站点";
            for(int i=0;i<MaxStationAttempts && supplier.Rows.Count<SupplierQuotes.Limit && !closing;i++) {
                var candidate=await FindNextStation(frame,attempted);
                frame=candidate.Frame;
                var station=candidate.Station;
                if(station==null) break;
                attempted.Add(WechatPrices.Clean(station.Name));
                var title=station.Title;
                if(!WechatWindow.TryClickRecognized(frame,title.Left+title.Width*.46,title.Top+title.Height*.5)) {
                    frame=await ReadSafePage(platform);
                    unavailable++;
                    continue;
                }
                inspected++;
                frame=await WaitForFrame(platform,next=>!WechatPrices.Nearby(next) && WechatPrices.HasStation(next,station));
                if(WechatPrices.Nearby(frame)) { unavailable++; continue; }
                if(!WechatPrices.HasStation(frame,station)) {
                    bool knownStation=IsStationShell(frame);
                    if(!knownStation && !IsPricePage(frame)) throw new UnexpectedPageException();
                    if(!await WechatNavigation.TryBackAsync(frame,knownStation)) { stopReason="未能确认站点详情"; break; }
                    unavailable++;
                    frame=await WaitForFrame(platform,WechatPrices.Nearby);
                    continue;
                }
                WechatPrices.ReadStationLocation(frame,station);
                if(!string.IsNullOrEmpty(city) && !string.IsNullOrEmpty(station.City) && station.City!=city) {
                    outside++;
                    frame=await ReturnToNearby(frame,station,false);
                    if(!WechatPrices.Nearby(frame)) { stopReason="未能回到附近列表"; break; }
                    continue;
                }
                station.Connector=WechatPrices.ConnectorForStation(frame)??station.Connector;
                if(station.Connector==null) {
                    station.Connector=await WechatWindow.ReadConnectorBadgeAsync(frame);
                    if(paused!=null) frame=await WaitForFrame(platform,next=>WechatPrices.HasStation(next,station));
                }
                var detail=await ReadStationTariff(frame,station);
                frame=detail.Frame;
                var tariff=detail.Tariff;
                bool pricePage=IsPricePage(frame);
                if(tariff!=null) {
                    supplier.AddVerified(ToRow(platform,city,station,tariff));
                } else { unavailable++; }
                frame=await ReturnToNearby(frame,station,pricePage);
                if(!WechatPrices.Nearby(frame)) { stopReason="未能回到附近列表"; break; }
            }
            if(supplier.Rows.Count==SupplierQuotes.Limit) return "已核对 10 站";
            return "尝试 "+inspected+" 站，"+unavailable+" 站未取得分项"+
                (outside>0?"，"+outside+" 站异地 · ":" · ")+stopReason;
        }

        private async Task<WechatFrame> PreferNearestTeld(WechatFrame frame) {
            var current=frame.Lines.FirstOrDefault(l=>l.Top<frame.Height*.36 && l.Left<frame.Width*.25 &&
                (WechatPrices.Clean(l.Text)=="综合排序" || WechatPrices.Clean(l.Text)=="价格最低"));
            if(closing || current==null ||
                !WechatWindow.TryClickRecognized(frame,current.Left+current.Width/2,current.Top+current.Height/2)) return frame;
            frame=await ReadAfterNavigation(frame.Platform);
            if(!frame.Lines.Any(l=>l.Top>frame.Height*.5 && WechatPrices.Clean(l.Text)=="排序")) return frame;
            var closest=frame.Lines.Where(l=>l.Top>frame.Height*.60 && WechatPrices.Clean(l.Text)=="距离最近").ToArray();
            if(!closing && closest.Length==1 &&
                WechatWindow.TryClickRecognized(frame,closest[0].Left+closest[0].Width/2,closest[0].Top+closest[0].Height/2))
                frame=await WaitForFrame(frame.Platform,WechatPrices.Nearby);
            return frame;
        }

        private async Task<(WechatFrame Frame,WechatStation Station)> FindNextStation(WechatFrame frame,HashSet<string> attempted) {
            string previous=null;
            int unchanged=0;
            for(int scroll=0;scroll<=24 && !closing && WechatPrices.Nearby(frame);scroll++) {
                var stations=WechatPrices.Stations(frame);
                var station=stations.FirstOrDefault(s=>!attempted.Contains(WechatPrices.Clean(s.Name)));
                if(station!=null) return (frame,station);
                string view=string.Join("|",stations.Select(s=>WechatPrices.Clean(s.Name)+":"+Math.Round(s.Title.Top/12)));
                unchanged=view==previous?unchanged+1:0;
                previous=view;
                if(frame.Platform==Platforms.StateGrid && await WechatNavigation.TryExpandStateGridAsync(frame)) {
                    frame=await ReadAfterNavigation(frame.Platform);
                    if(unchanged<3) continue;
                }
                // A small step keeps at least one tile visible between pages.
                if(scroll==24 || unchanged>=4 || !WechatWindow.TryScroll(frame,unchanged>=2?-360:-120,
                    frame.Platform==Platforms.StateGrid?.73:.67)) break;
                frame=await ReadAfterNavigation(frame.Platform);
            }
            return (frame,null);
        }

        private async Task<(WechatFrame Frame,WechatTariff Tariff)> ReadStationTariff(WechatFrame frame,WechatStation station) {
            if(frame.Platform==Platforms.Didi) return await ReadDidiTariff(frame);
            var tariff=WechatPrices.CurrentTariff(frame,DateTimeOffset.Now);
            for(int attempt=0;attempt<5 && !closing;attempt++) {
                var link=WechatPrices.PriceLink(frame);
                // TELD's coupon floats over the right side of the station page.
                // Scroll the link higher before clicking its left edge.
                bool canOpen=link!=null && (frame.Platform!=Platforms.Teld || link.Top+link.Height<frame.Height*.575);
                if(canOpen && WechatWindow.TryClickRecognized(frame,link.Left+link.Width*.22,link.Top+link.Height/2)) {
                    frame=await WaitForFrame(frame.Platform,IsPricePage);
                    if(IsPricePage(frame)) {
                        for(int scroll=0;scroll<4 && !closing;scroll++) {
                            var full=WechatPrices.CurrentTariff(frame,DateTimeOffset.Now);
                            if(full!=null) {
                                full.Connector=WechatNavigation.SelectedConnector(frame)??station.Connector;
                                return (frame,full);
                            }
                            if(!WechatWindow.TryScroll(frame,-120,.65)) break;
                            frame=await ReadAfterNavigation(frame.Platform);
                            if(!IsPricePage(frame)) break;
                        }
                        return (frame,tariff);
                    }
                    if(!WechatPrices.HasStation(frame,station) && !IsStationShell(frame)) throw new UnexpectedPageException();
                }
                if(!WechatWindow.TryScroll(frame,-120,.67)) break;
                frame=await ReadAfterNavigation(frame.Platform);
                tariff=WechatPrices.CurrentTariff(frame,DateTimeOffset.Now)??tariff;
            }
            return (frame,tariff);
        }

        private static bool IsStationShell(WechatFrame frame) { return WechatPrices.HasStationControls(frame); }

        private async Task<WechatFrame> ReturnToNearby(WechatFrame frame,WechatStation station,bool wasPricePage) {
            bool pricePage=wasPricePage;
            for(int back=0;back<4 && !closing && !WechatPrices.Nearby(frame);back++) {
                bool verifiedStation=!pricePage && (WechatPrices.HasStation(frame,station) || IsStationShell(frame));
                if(!pricePage && !verifiedStation) break;
                if(await WechatNavigation.TryBackAsync(frame,verifiedStation)) {
                    frame=await ReadAfterNavigation(frame.Platform);
                    if(!WechatPrices.Nearby(frame) && (!pricePage ||
                        !(WechatPrices.HasStation(frame,station) || IsStationShell(frame))))
                        frame=await ReadAfterNavigation(frame.Platform);
                } else {
                    frame=await ReadAfterNavigation(frame.Platform);
                }
                pricePage=IsPricePage(frame);
            }
            return frame;
        }

        private static WechatComparisonRow ToRow(string platform,string city,WechatStation station,WechatTariff tariff) {
            return new WechatComparisonRow { Platform=platform,Station=station.Name,City=station.City??city??WechatPrices.CityFromStation(station.Name),
                Fast=station.Fast,Slow=station.Slow,Unspecified=station.Unspecified,
                Value=tariff.Total,EnergyValue=tariff.Energy,ServiceValue=tariff.Service,PriceType=tariff.PriceType,
                ChargeType=(tariff.Connector??station.Connector)=="快慢充均有"?"快慢充（报价未区分）":
                    tariff.Connector??station.Connector??"桩型未标明",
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
            return frame.Lines.Any(l=>l.Top<frame.Height*.105 && WechatPrices.IsPriceTitle(l.Text));
        }

        private async Task<WechatFrame> WaitForFrame(string platform,Func<WechatFrame,bool> ready) {
            var last=await ReadAfterNavigation(platform);
            for(int i=0;i<5 && !closing && !ready(last);i++)
                last=await ReadAfterNavigation(platform);
            return last;
        }

        private async Task<WechatFrame> ReadAfterNavigation(string platform) {
            await Task.Delay(570);
            return await ReadSafePage(platform);
        }

        private async Task<WechatFrame> ReadSafePage(string platform) {
            while(true) {
                await WaitUntilReading();
                try {
                    var frame=await WechatWindow.ReadAsync(platform);
                    if(paused!=null) continue; // Re-read after pause before issuing another UI action.
                    if(closing) throw new OperationCanceledException();
                    if(WechatPrices.IsPromotion(frame)) throw new PromoPageException();
                    return frame;
                } catch(InvalidOperationException) when(paused!=null) { }
            }
        }
    }
}
