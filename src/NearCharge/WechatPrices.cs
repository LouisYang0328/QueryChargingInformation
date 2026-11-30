using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NearCharge
{
    internal sealed class WechatStation
    {
        internal string Name, Connector, City;
        internal double DistanceKm;
        internal WechatLine Title;
        internal PortCount Fast, Slow, Unspecified;
    }

    internal sealed class PortCount
    {
        internal int Idle, Total;
    }

    internal sealed class ConnectorIconHints
    {
        private IntPtr handle;
        // Keep connector type and capacity only. The idle count always comes from
        // the current read, and the mapping only applies to the same window session.
        private readonly Dictionary<(string Station,int Total),bool> known = new Dictionary<(string,int),bool>();

        internal void Apply(IntPtr window,bool minimized,IEnumerable<WechatComparisonRow> rows) {
            if(handle!=window) { known.Clear(); handle=window; }
            foreach(var row in rows) {
                var name=WechatPrices.Clean(row.Station);
                if(!minimized && row.Unspecified==null && (row.Fast!=null ^ row.Slow!=null)) {
                    if(known.Count>=512) known.Clear();
                    known[(name,(row.Fast??row.Slow).Total)]=row.Fast!=null;
                    continue;
                }
                if(row.Fast!=null || row.Slow!=null || row.Unspecified==null ||
                    !known.TryGetValue((name,row.Unspecified.Total),out bool isFast)) continue;
                if(isFast) row.Fast=row.Unspecified;
                else row.Slow=row.Unspecified;
                row.Unspecified=null;
                row.ChargeType=isFast?"快充":"慢充";
            }
        }
    }

    internal sealed class WechatTariff
    {
        internal decimal Total, Energy, Service;
        internal string PriceType, Period, Connector;
    }

    internal static class WechatPrices
    {
        private static readonly Regex Distance = new Regex(@"^(?:距离您|距您|距离|约)*([0-9]+(?:\.[0-9]+)?)(km|m|公里|千米|米)$",RegexOptions.IgnoreCase);
        private static readonly Regex Period = new Regex(@"(?<!\d)((?:[01]?\d|2[0-3]):[0-5]\d)[~～至—–\-]((?:[01]?\d|2[0-3]):[0-5]\d|24:00)(?!\d)");
        private static readonly Regex Money = new Regex(@"^\d{1,2}(?:\.\d{1,5})?$");
        private static readonly Regex StationEnd = new Regex(@"(?:充电站|超充站|快充站|慢充站|极充站|充电中心|充电场站|补能站|充电桩\d*)(?:\(.+\))?$");
        private static double X(WechatLine line) { return line.Left+line.Width/2; }
        private static double Y(WechatLine line) { return line.Top+line.Height/2; }

        internal static string Clean(string value) {
            return Regex.Replace((value??"").Normalize(NormalizationForm.FormKC),@"\s+","");
        }

        private static readonly Regex ConnectorCount = new Regex(@"^(快充|慢充|快充桩|慢充桩)(?:终端|充电桩)?[（(]?(\d{1,4})(?:[）)])?$");
        internal static bool IsConnectorCount(string value) {
            return ConnectorCount.IsMatch(Clean(value));
        }

        internal static bool IsPromotion(WechatFrame frame) {
            if(frame.Lines.Any(l=>l.Top<frame.Height*.105 &&
                Regex.IsMatch(Clean(l.Text),@"^(?:滴滴充电有礼|充电有礼|充电券包|领券中心|特省钱|优惠活动|广告详情|移动积分兑换)$"))) return true;
            bool action=frame.Lines.Any(l=>Regex.IsMatch(Clean(l.Text),@"^(?:立即购买|立即抢|进入小游戏|立即领取|查看广告详情|登录兑券)$"));
            return action && !Nearby(frame) && !frame.Lines.Any(l=>Clean(l.Text)=="扫码充电" || Clean(l.Text)=="充电时段");
        }

        internal static bool HasStationControls(WechatFrame frame) {
            if(Nearby(frame)) return false;
            var labels=new HashSet<string>(frame.Lines.Select(l=>Clean(l.Text)));
            bool scan=labels.Any(l=>l.EndsWith("扫码充电",StringComparison.Ordinal));
            bool teldDetails=frame.Platform==Platforms.Teld &&
                (labels.Any(l=>l.StartsWith("价格信息",StringComparison.Ordinal)) || labels.Contains("停车参考价")) &&
                new[]{"价格","终端","电站","周边"}.Count(labels.Contains)>=2;
            return scan || teldDetails;
        }

        internal static string ConnectorForStation(WechatFrame frame) {
            var counts=frame.ConnectorLabels.Select(l=>ConnectorCount.Match(Clean(l))).Where(m=>m.Success).ToArray();
            bool fast=counts.Any(m=>m.Groups[1].Value.StartsWith("快") && int.Parse(m.Groups[2].Value)>0);
            bool slow=counts.Any(m=>m.Groups[1].Value.StartsWith("慢") && int.Parse(m.Groups[2].Value)>0);
            if(fast || slow) return ConnectorLabel(fast,slow);
            return Connectors(frame.Lines.Where(l=>l.Top>frame.Height*.11 && l.Top<frame.Height*.72));
        }

        private static string Connectors(IEnumerable<WechatLine> lines) {
            bool fast=false,slow=false;
            foreach(var line in lines) {
                string label=Clean(line.Text);
                fast|=Regex.IsMatch(label,@"^(?:快|快充|直流|超充|快充桩|直流充电桩)(?:空闲|闲)?(?:[0-9/].*)?$");
                slow|=Regex.IsMatch(label,@"^(?:慢|慢充|交流|慢充桩|交流充电桩)(?:空闲|闲)?(?:[0-9/].*)?$");
            }
            return ConnectorLabel(fast,slow);
        }

        private static string ConnectorLabel(bool fast,bool slow) {
            return fast && slow ? "快慢充均有" : fast ? "快充" : slow ? "慢充" : null;
        }

        internal static bool Nearby(WechatFrame frame) {
            if(frame.Lines.Any(l=>l.Top<frame.Height*.105 && IsPageTitle(l.Text))) return false;
            if(frame.Platform==Platforms.StarCharge) {
                var header=new HashSet<string>(frame.Lines.Where(l=>Y(l)<frame.Height*.56).Select(l=>Clean(l.Text)));
                return header.Contains("搜索") && header.Contains("全部公桩") &&
                    !frame.Lines.Any(l=>Clean(l.Text)=="扫码充电");
            }
            bool nav=frame.Lines.Any(l=>l.Top<frame.Height*.19 &&
                Regex.IsMatch(Clean(l.Text),@"^(?:附近|搜索充电站|搜索电站[/／]目的地)$"));
            if(nav) return true;
            if(frame.Platform!=Platforms.StateGrid) return false;

            // Scrolling the e充电 list can hide the search field above the sticky filters.
            var filters=new HashSet<string>(frame.Lines.Where(l=>Y(l)<frame.Height*.24).Select(l=>Clean(l.Text)));
            if(new[]{"免费停车","高速路站","优惠站","筛选"}.Count(filters.Contains)<2) return false;
            return frame.Lines.Any(l=>Y(l)>frame.Height*.19 && Distance.IsMatch(Clean(l.Text))) &&
                frame.Lines.Any(l=>Y(l)>frame.Height*.19 && l.Left<frame.Width*.55 &&
                    Clean(l.Text)=="元/度起(含服务费)");
        }

        internal static bool IsPageTitle(string text) {
            return IsPriceTitle(text) || Regex.IsMatch(Clean(text),@"^(?:场站详情|站点详情|电站详情|滴滴充电有礼)$");
        }

        internal static bool IsPriceTitle(string text) {
            string label=Clean(text);
            return label=="价格详情" || label=="充电价格详情" || label=="费用说明";
        }

        internal static string City(WechatFrame frame) {
            var label=frame.Lines.OrderBy(l=>l.Left).FirstOrDefault(l=>l.Top<frame.Height*.1
                && l.Left<frame.Width*.18 && Regex.IsMatch(Clean(l.Text),@"^[\u4e00-\u9fff]{2,7}市?$")
                && !Regex.IsMatch(Clean(l.Text),@"常用|附近|首页|详情|充电|返回|地图|价格"));
            return label==null?null:Clean(label.Text).TrimEnd('市');
        }

        internal static string CityFromStation(string station) {
            var city=Regex.Match(station??"", @"^(?:[\u4e00-\u9fff]{2,4}省)?([\u4e00-\u9fff]{2,6})市");
            return city.Success?city.Groups[1].Value:null;
        }

        internal static List<WechatStation> Stations(WechatFrame frame,bool readOnly=false) {
            var found=new List<WechatStation>();
            if(!Nearby(frame)) return found;
            bool loadedList=readOnly && frame.NearbyListLines.Count>0;
            var listLines=loadedList?frame.NearbyListLines:frame.Lines;
            // DiDi keeps its filters and a coupon strip over the scrollable card list.
            // A card still reported behind either strip is not an actionable station.
            bool didi=frame.Platform==Platforms.Didi;
            double top=loadedList?double.NegativeInfinity:frame.Height*(didi?(readOnly?.18:.21):.17);
            double bottom=loadedList?double.PositiveInfinity:frame.Height*(didi?.822:.91);
            foreach(var distance in listLines.Where(l=>Y(l)>top && Y(l)<bottom)) {
                var match=Distance.Match(Clean(distance.Text));
                if(!match.Success) continue;
                double km=double.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture);
                if(match.Groups[2].Value=="m" || match.Groups[2].Value=="米") km/=1000;
                var title=listLines.Where(l=>X(l)<frame.Width*.78 && l.Left>frame.Width*.025
                    && Y(l)>top && Y(l)<bottom && l.Height>=distance.Height*.96
                    && (frame.Platform==Platforms.StateGrid
                        ? Y(distance)-Y(l)>frame.Width*.038 && Y(distance)-Y(l)<frame.Width*.19 && StationEnd.IsMatch(Clean(l.Text))
                        : Math.Abs(Y(distance)-Y(l))<Math.Max(l.Height,distance.Height)*.74 && l.Left<distance.Left
                        && (StationEnd.IsMatch(Clean(l.Text)) || frame.Platform==Platforms.Teld && l.Width>frame.Width*.27
                            && Regex.IsMatch(Clean(l.Text),@"充电|超充|快充|新能源|广场"))))
                    .OrderBy(l=>Math.Abs(Y(distance)-Y(l))).FirstOrDefault();
                if(title==null || Clean(title.Text).Length<4 || found.Any(s=>s.Name==title.Text)) continue;
                var connector=Connectors(listLines.Where(l=>Y(l)>=Y(title) && Y(l)<Y(title)+frame.Width*.27 &&
                    l.Left>frame.Width*.66));
                found.Add(new WechatStation { Name=title.Text,DistanceKm=km,Title=title,Connector=connector });
            }
            foreach(var station in found) ReadPortCounts(frame,station,CardLines(frame,station,found,readOnly));
            return found.OrderBy(s=>s.DistanceKm).ToList();
        }

        internal static WechatLine[] CardLines(WechatFrame frame,WechatStation station,IEnumerable<WechatStation> cards,bool readOnly=false) {
            bool loadedList=readOnly && frame.NearbyListLines.Count>0;
            var listLines=loadedList?frame.NearbyListLines:frame.Lines;
            double top=Y(station.Title);
            double bottom=cards.Where(s=>Y(s.Title)>top).Select(s=>Y(s.Title)-s.Title.Height*.5)
                .DefaultIfEmpty(loadedList?double.PositiveInfinity:frame.Height*.91).Min();
            return listLines.Where(l=>Y(l)>=top && Y(l)<Math.Min(bottom,top+frame.Width*.32)).ToArray();
        }

        private static readonly Regex IdleCount=new Regex(@"(?:空闲|闲)(\d{1,3})(?:/共?|共)(\d{1,3})(?!\d)");
        private static readonly Regex IdlePrefix=new Regex(@"^(?:(?:快|慢)(?:充(?:桩)?)?)?(?:空闲|闲)(?:\d|$)");
        private static readonly Regex IdlePart=new Regex(@"^[\d/共]+$");

        private static void ReadPortCounts(WechatFrame frame,WechatStation station,WechatLine[] card) {
            foreach(var marker in card.Where(l=>l.Left>frame.Width*.59 && IdlePrefix.IsMatch(Clean(l.Text)))) {
                var neighbor=card.Where(l=>l.Left>=marker.Left+marker.Width*.8 &&
                    Math.Abs(Y(l)-Y(marker))<Math.Max(l.Height,marker.Height)*.35 &&
                    IdlePart.IsMatch(Clean(l.Text))).OrderBy(l=>l.Left);
                string countText=Clean(marker.Text);
                double right=marker.Left+marker.Width;
                foreach(var part in neighbor) {
                    if(IdleCount.IsMatch(countText) || part.Left-right>marker.Height*.45) break;
                    countText+=Clean(part.Text);
                    right=part.Left+part.Width;
                }
                var count=IdleCount.Match(countText);
                if(!count.Success || !int.TryParse(count.Groups[1].Value,out int idle) ||
                    !int.TryParse(count.Groups[2].Value,out int total) || idle>total || total==0) continue;
                var typed=card.LastOrDefault(l=>l.Left<marker.Left && marker.Left-l.Left<=marker.Height*2.4 &&
                    Math.Abs(Y(l)-Y(marker))<marker.Height*.65 && Regex.IsMatch(Clean(l.Text),@"^[快慢](?:充)?$"));
                var badge=frame.PortBadges.FirstOrDefault(l=>Math.Abs(l.Left+1-marker.Left)<2 && Math.Abs(l.Top-marker.Top)<2);
                string kind=countText.StartsWith("快")?"快":countText.StartsWith("慢")?"慢":
                    typed==null?badge?.Text:Clean(typed.Text).Substring(0,1);
                var reading=new PortCount { Idle=idle,Total=total };
                if(kind=="快" && station.Fast==null) station.Fast=reading;
                else if(kind=="慢" && station.Slow==null) station.Slow=reading;
                else if(kind==null && station.Unspecified==null) station.Unspecified=reading;
            }
            if(station.Fast!=null || station.Slow!=null)
                station.Connector=ConnectorLabel(station.Fast!=null,station.Slow!=null);
        }

        internal static decimal? CardPrice(WechatFrame frame,WechatLine[] card,out string type) {
            type=null;
            if(frame.Platform==Platforms.StarCharge) {
                // The standard price starts at the left edge. A 星会员 price can
                // follow it on the same line and also has a currency symbol.
                var regularAmounts=(from symbol in card
                             where symbol.Left<frame.Width*.12 && Clean(symbol.Text)=="¥"
                             from price in card
                             where price.Left>=symbol.Left && price.Left<symbol.Left+symbol.Width+symbol.Height*.65 &&
                                 Money.IsMatch(Clean(price.Text)) &&
                                 Math.Abs(Y(price)-Y(symbol))<Math.Max(price.Height,symbol.Height)*.6
                             select Clean(price.Text)).Distinct().ToArray();
                if(regularAmounts.Length!=1) return null;
                type="普通价";
                return decimal.Parse(regularAmounts[0],CultureInfo.InvariantCulture);
            }
            var units=card.Where(l=>l.Left<frame.Width*.55 &&
                Regex.IsMatch(Clean(l.Text),@"^(?:元)?/(?:度|kWh)(?:起)?(?:\(含服务费\))?$",RegexOptions.IgnoreCase) &&
                !card.Any(label=>label.Left<l.Left && Math.Abs(Y(label)-Y(l))<l.Height*.45 &&
                    Regex.IsMatch(Clean(label.Text),@"会员优惠|已减|优惠金额|抵扣|券包|占用费"))).ToArray();
            if(units.Length>1) return null;
            var unit=units.SingleOrDefault();
            var figures=card.Where(l=>l.Left<frame.Width*.16 &&
                Regex.IsMatch(Clean(l.Text),@"^[¥￥]?\d{1,2}\.\d{1,5}(?:[¥￥])?$") &&
                (unit!=null ? l.Left<unit.Left && Math.Abs(Y(l)-Y(unit))<Math.Max(l.Height,unit.Height)*.56 :
                    frame.Platform==Platforms.Didi && card.Any(icon=>icon.Left<=l.Left && Clean(icon.Text)=="¥" &&
                        Math.Abs(Y(icon)-Y(l))<l.Height*.60))).OrderByDescending(l=>l.Height).ToArray();
            if(figures.Length!=1) return null;
            var figure=figures.Single();
            var value=Clean(figure.Text).Trim('¥','￥');
            var suffix=card.FirstOrDefault(l=>l.Left>=figure.Left+figure.Width*.78 &&
                l.Left<Math.Min(unit?.Left??frame.Width*.25,figure.Left+figure.Width+figure.Height*.4) &&
                Math.Abs(Y(l)-Y(figure))<figure.Height*.58 && Regex.IsMatch(Clean(l.Text),@"^\d{1,3}$"));
            if(suffix!=null && value.Split('.')[1].Length+Clean(suffix.Text).Length<=5) value+=Clean(suffix.Text);
            if(!decimal.TryParse(value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal amount)) return null;
            bool member=card.Any(l=>l.Left>=figure.Left && l.Left<frame.Width*.64 && Math.Abs(Y(l)-Y(figure))<figure.Height*.74
                && Clean(l.Text)=="会员价");
            type=unit!=null && Clean(unit.Text).Contains("起")?"列表起价":member?"列表会员价":"列表价";
            return amount;
        }

        internal static bool HasStation(WechatFrame frame,WechatStation station) {
            string name=Clean(station.Name);
            return frame.Lines.Any(l=>{
                var text=Clean(l.Text);
                return l.Top<frame.Height*.4 && (text==name ||
                    (name.Length>=6 && text.Length-name.Length<=2 && text.EndsWith(name,StringComparison.Ordinal)));
            });
        }

        internal static void ReadStationLocation(WechatFrame frame,WechatStation station) {
            station.City=frame.Lines.Where(l=>l.Top<frame.Height*.62 && Clean(l.Text).Contains("省"))
                .Select(l=>CityFromStation(l.Text)).FirstOrDefault(city=>!string.IsNullOrEmpty(city))
                ??CityFromStation(station.Name);
            if(frame.Platform!=Platforms.Teld) return;
            var nearAddress=frame.Lines.Where(l=>l.Left>frame.Width*.68 && l.Top>frame.Height*.13 && l.Top<frame.Height*.60)
                .Select(l=>Distance.Match(Clean(l.Text))).FirstOrDefault(m=>m.Success);
            if(nearAddress==null) return;
            double km=double.Parse(nearAddress.Groups[1].Value,CultureInfo.InvariantCulture);
            station.DistanceKm=nearAddress.Groups[2].Value=="m" || nearAddress.Groups[2].Value=="米"?km/1000:km;
        }

        internal static WechatStation OpenDidiStation(WechatFrame frame) {
            if(frame.Platform!=Platforms.Didi ||
                !frame.Lines.Any(l=>l.Top<frame.Height*.105 && Clean(l.Text)=="场站详情")) return null;
            var title=frame.Lines.FirstOrDefault(l=>l.Top<frame.Height*.42 && StationEnd.IsMatch(Clean(l.Text)));
            var distance=frame.Lines.Select(l=>Distance.Match(Clean(l.Text))).FirstOrDefault(m=>m.Success);
            if(title==null || distance==null) return null;
            double km=double.Parse(distance.Groups[1].Value,CultureInfo.InvariantCulture);
            if(distance.Groups[2].Value=="m" || distance.Groups[2].Value=="米") km/=1000;
            return new WechatStation { Name=title.Text, DistanceKm=km, Title=title, Connector=ConnectorForStation(frame) };
        }

        internal static WechatLine PriceLink(WechatFrame frame) {
            var candidates=frame.Lines.Where(l=>Y(l)>frame.Height*.14 && Y(l)<frame.Height*.88
                && Regex.IsMatch(Clean(l.Text),@"^(?:价格详情|全部时段)[›>〉》]?$")).ToArray();
            return candidates.Length==1?candidates[0]:null;
        }

        internal static WechatTariff CurrentTariff(WechatFrame frame,DateTimeOffset now) {
            if(frame.Platform==Platforms.StarCharge) return CurrentStarTariff(frame,now);
            var list=frame.Lines;
            var service=list.OrderBy(Y).FirstOrDefault(l=>Clean(l.Text)=="服务费");
            if(service==null) return null;
            var energy=list.FirstOrDefault(l=>Clean(l.Text)=="电费" && Math.Abs(Y(l)-Y(service))<service.Height);
            var total=list.FirstOrDefault(l=>Regex.IsMatch(Clean(l.Text),@"^(?:价格|合计|充电价|总价|会员价|非会员价|普通价|挂牌价|滴滴价)(?:\(元/(?:度|kWh)\))?$")
                && Math.Abs(Y(l)-Y(service))<service.Height);
            if(energy==null || total==null || X(total)>=X(energy) || X(energy)>=X(service)) return null;

            var china=now.ToOffset(TimeSpan.FromHours(8));
            var ranges=list.Where(l=>Y(l)>Y(service) && X(l)<X(total) && (Period.IsMatch(Clean(l.Text)) || IsAllDay(l.Text))).OrderBy(Y).ToArray();
            foreach(var range in ranges) {
                var interval=Period.Match(Clean(range.Text));
                bool allDay=IsAllDay(range.Text);
                if(!allDay && (!interval.Success || !ContainsTime(interval,china.TimeOfDay))) continue;
                // A current marker may be a separate accessibility element above
                // its row or share the fixed footer's exact time range.
                double previous=ranges.Where(l=>Y(l)<Y(range)).Select(Y).DefaultIfEmpty(Y(service)).Max();
                var marker=list.Any(l=>{
                    string label=Clean(l.Text);
                    if(!label.Contains("当前时段") && label!="当前") return false;
                    var period=Period.Match(label);
                    if(period.Success) return interval.Success && Minutes(period.Groups[1].Value)==Minutes(interval.Groups[1].Value)
                        && Minutes(period.Groups[2].Value)==Minutes(interval.Groups[2].Value);
                    return Y(l)>previous && Y(l)<=Y(range)+range.Height*.7 && Y(l)>Y(range)-frame.Width*.09;
                });
                // A complete row with an unambiguous time window is also usable if the
                // current-period badge is clipped or absent. A conflicting visible
                // badge still wins over local time.
                var marked=list.Select(l=>Clean(l.Text)).Where(t=>t.Contains("当前时段")).Select(t=>Period.Match(t)).Where(m=>m.Success).ToArray();
                if(!allDay && !marker && marked.Length>0) continue;
                decimal? a=ReadAmount(list,range,total,frame.Width);
                decimal? b=ReadAmount(list,range,energy,frame.Width);
                decimal? c=ReadAmount(list,range,service,frame.Width);
                if(!a.HasValue || !b.HasValue || !c.HasValue || Math.Abs(a.Value-b.Value-c.Value)>.00005m) continue;
                string labelType=Clean(total.Text);
                string kind=labelType.Contains("非会员")||labelType.Contains("普通")?"普通价":
                    labelType.Contains("会员")?"会员价":labelType=="滴滴价"||labelType.StartsWith("滴滴价(")?"滴滴价":
                    list.Any(l=>Clean(l.Text)=="挂牌价" && Math.Abs(Y(l)-Y(range))<frame.Width*.085)?"挂牌价":"页面价";
                return new WechatTariff { Total=a.Value,Energy=b.Value,Service=c.Value,Period=allDay?"全天":interval.Value,PriceType=kind };
            }
            return null;
        }

        private static WechatTariff CurrentStarTariff(WechatFrame frame,DateTimeOffset now) {
            var lines=frame.Lines;
            if(!lines.Any(l=>Clean(l.Text)=="充电费用" && Y(l)<frame.Height*.22)) return null;
            var heading=lines.Where(l=>Y(l)<frame.Height*.32).OrderBy(Y).ToArray();
            var total=heading.FirstOrDefault(l=>Clean(l.Text)=="电价");
            var energy=heading.FirstOrDefault(l=>Clean(l.Text)=="电费");
            var service=heading.FirstOrDefault(l=>Clean(l.Text)=="服务费");
            if(total==null || energy==null || service==null || X(total)>=X(energy) || X(energy)>=X(service) ||
                Math.Abs(Y(total)-Y(energy))>energy.Height*.6 || Math.Abs(Y(total)-Y(service))>service.Height*.6) return null;

            var periods=lines.Where(l=>Y(l)>Y(total) && X(l)<X(total) && Period.IsMatch(Clean(l.Text)))
                .OrderBy(Y).ToArray();
            var time=now.ToOffset(TimeSpan.FromHours(8)).TimeOfDay;
            foreach(var period in periods) {
                var interval=Period.Match(Clean(period.Text));
                if(!ContainsTime(interval,time)) continue;
                double bottom=periods.Where(l=>Y(l)>Y(period)).Select(Y).DefaultIfEmpty(frame.Height).Min();
                var normal=lines.FirstOrDefault(l=>Y(l)>Y(period)-frame.Width*.04 && Y(l)<bottom &&
                    Math.Abs(X(l)-X(total))<frame.Width*.14 && (Clean(l.Text)=="电站价" || Clean(l.Text)=="普通价"));
                if(normal==null) continue;
                var amounts=lines.Where(l=>Y(l)>Y(normal) && Y(l)<Math.Min(Y(normal)+frame.Width*.105,bottom)
                    && X(l)>X(total)-frame.Width*.05 && Money.IsMatch(Clean(l.Text))).OrderBy(X).ToArray();
                if(amounts.Length!=3 || amounts.Any(l=>Math.Abs(Y(l)-Y(amounts[0]))>l.Height*.6) ||
                    Math.Abs(X(amounts[0])-X(total))>frame.Width*.12 ||
                    Math.Abs(X(amounts[1])-X(energy))>frame.Width*.12 ||
                    Math.Abs(X(amounts[2])-X(service))>frame.Width*.12) continue;
                var values=amounts.Select(l=>decimal.Parse(Clean(l.Text),CultureInfo.InvariantCulture)).ToArray();
                if(Math.Abs(values[0]-values[1]-values[2])>.00005m) continue;
                return new WechatTariff { Total=values[0],Energy=values[1],Service=values[2],Period=interval.Value,PriceType="普通价" };
            }
            return null;
        }

        private static bool IsAllDay(string text) {
            string label=Clean(text);
            return label=="全天" || label=="全天统一价" || label=="全天统一";
        }

        private static decimal? ReadAmount(IEnumerable<WechatLine> cells,WechatLine range,WechatLine heading,int width) {
            var candidate=cells.Where(l=>Money.IsMatch(Clean(l.Text)) && Math.Abs(Y(l)-Y(range))<Math.Max(l.Height,range.Height)*.67
                && Math.Abs(X(l)-X(heading))<width*.082).ToArray();
            if(candidate.Length!=1) return null;
            return decimal.Parse(Clean(candidate[0].Text),CultureInfo.InvariantCulture);
        }

        private static int Minutes(string value) {
            var parts=value.Split(':');
            return int.Parse(parts[0],CultureInfo.InvariantCulture)*60+int.Parse(parts[1],CultureInfo.InvariantCulture);
        }

        private static bool ContainsTime(Match period,TimeSpan now) {
            int start=Minutes(period.Groups[1].Value), end=Minutes(period.Groups[2].Value);
            double minutes=now.TotalMinutes;
            return start<end ? start<=minutes && minutes<end : start>end && (minutes>=start || minutes<end);
        }
    }
}
