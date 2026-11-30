using System;
using System.Collections.Generic;
using System.Linq;

namespace NearCharge
{
    public sealed class Offer
    {
        public string Source, OriginalId;
        public long Updated;
        public long? ValidUntil;
        public decimal? PublishedEnergy;
        public decimal? DayEnergy, NightEnergy, Service;
        public static bool Night(long epoch) {
            int hour = DateTimeOffset.FromUnixTimeSeconds(epoch).ToOffset(TimeSpan.FromHours(8)).Hour;
            return hour < 7 || hour >= 22;
        }
        public decimal? Energy { get { return ValidUntil.HasValue ? PublishedEnergy : (Night(Updated) ? NightEnergy : DayEnergy); } }
        public decimal? Total { get { return Energy + Service; } }
        public bool Current(long now) {
            return Total.HasValue && now >= Updated && now - Updated < 300 && (ValidUntil.HasValue ? now < ValidUntil.Value : Night(now) == Night(Updated));
        }
        public string State(long now) {
            return !Total.HasValue ? "暂无价格" : Current(now) ? "时段内有效" : "价格可能已变化";
        }
    }

    public sealed class Station
    {
        public string Id, Name, Address, Operator, Type, Hours, Parking;
        public double East, North;
        public List<Offer> Offers = new List<Offer>();
        public double Distance { get { return Math.Sqrt(East * East + North * North); } }
    }

    public sealed class Snapshot
    {
        public int Schema = 1;
        public long Fetched;
        public List<Station> Stations = new List<Station>();
    }

    public sealed class Row
    {
        public Station Station { get; set; }
        public List<Offer> Offers { get; set; }
        public decimal? CurrentPrice { get; set; }
        public string Name { get { return Station.Name; } }
        public string Subtitle { get { return Station.Type + "   ·   " + string.Join(" / ", Offers.Select(o => o.Source)); } }
        public string Distance { get { return Station.Distance.ToString("0.00") + " km"; } }
        public string Price { get { return CurrentPrice.HasValue ? "¥ " + CurrentPrice.Value.ToString("0.00") : Offers.Any(o => o.Total.HasValue) ? "价格已过期" : "暂无价格"; } }
        public string Updated { get { return "更新 " + Catalog.Clock(Offers.Max(o => o.Updated)); } }
    }

    public static class Catalog
    {
        public const string Star = "星星充电", Cloud = "云快充", Orange = "小桔充电";
        public static long Now { get { return DateTimeOffset.UtcNow.ToUnixTimeSeconds(); } }
        public static string Clock(long epoch) { return DateTimeOffset.FromUnixTimeSeconds(epoch).ToLocalTime().ToString("HH:mm:ss"); }
        public static string Stamp(long epoch) { return DateTimeOffset.FromUnixTimeSeconds(epoch).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"); }

        // Fixture coordinates are offsets in kilometres from a fictional origin.
        // A shared fixture ID is assigned only when both sources describe the same site.
        private static Station Site(string id, string name, string address, string type, double x, double y, string hours = "全天营业") {
            return new Station { Id=id, Name=name, Address="示例城区 · " + address, Operator="示例场站运营中心",
                Hours=hours, Parking="依场地公示，未计入充电单价", Type=type, East=x, North=y };
        }
        private static Offer Fee(string source, string id, long time, decimal? day, decimal? night, decimal? service) {
            return new Offer { Source=source, OriginalId=id, Updated=time, DayEnergy=day, NightEnergy=night, Service=service };
        }
        private static IEnumerable<Station> Source(string name, long now)
        {
            var shared = Site("south", "南园公共充电站", "南园路 12 号 · 东门", "快充", .63, .27);
            if (name == Star) {
                shared.Offers.Add(Fee(Star, "A-101", now, .72m, .38m, .30m));
                yield return shared;
                var canal = Site("canal", "滨水公园停车场", "滨水路 8 号 · 地下一层", "慢充", -1.36, .94, "06:00–23:00");
                canal.Offers.Add(Fee(Star, "A-102", now-15, .62m, .34m, .18m));
                yield return canal;
                var west = Site("west", "西岸公交枢纽站", "西岸路 28 号 · 南侧", "快充", -3.14, -1.61);
                west.Offers.Add(Fee(Star, "A-103", now-430, .65m, .36m, .22m));
                yield return west;
                var outer = Site("outer", "东郊服务区", "东郊路 90 号", "快充", 6.22, 1.61);
                outer.Offers.Add(Fee(Star, "A-104", now, .79m, .42m, .29m));
                yield return outer;
            } else if (name == Cloud) {
                shared.Offers.Add(Fee(Cloud, "B-210", now, .72m, .38m, .24m));
                yield return shared;
                var depot = Site("depot", "创智园充电中心", "园区大道 32 号 · B 区", "快充", 1.24, -1.33);
                depot.Offers.Add(Fee(Cloud, "B-211", now-30, .78m, .45m, .22m));
                yield return depot;
                var market = Site("market", "北街邻里中心", "北街 6 号 · 二层停车场", "慢充", .31, 2.85, "07:00–22:00");
                market.Offers.Add(Fee(Cloud, "B-212", now, null, null, null));
                yield return market;
                var port = Site("port", "新港综合补能站", "新港路 16 号", "快充", 3.49, 2.42);
                port.Offers.Add(Fee(Cloud, "B-213", now, .74m, .41m, .27m));
                yield return port;
            } else if (name == Orange) {
                shared.Offers.Add(Fee(Orange, "C-310", now, .75m, .40m, .26m));
                yield return shared;
                var plaza = Site("plaza", "青竹广场充电站", "青竹路 9 号", "快充", -2.11, 0.62);
                plaza.Offers.Add(Fee(Orange, "C-311", now, .66m, .32m, .21m));
                yield return plaza;
            }
        }

        public static Snapshot Query(long now, bool cloudAvailable)
        {
            var sites = Source(Star, now).Concat(Source(Orange, now));
            if (cloudAvailable) sites = sites.Concat(Source(Cloud, now));
            var snapshot = new Snapshot { Fetched=now };
            foreach (var group in sites.GroupBy(s => s.Id)) {
                var merged = group.First();
                merged.Offers = group.SelectMany(s => s.Offers).ToList();
                snapshot.Stations.Add(merged);
            }
            return snapshot;
        }

        public static List<Row> Filter(Snapshot snapshot, int radius, string type, ICollection<string> sources,
            bool pricedOnly, bool sortPrice, long now)
        {
            var rows = new List<Row>();
            foreach (var s in snapshot.Stations.Where(s => s.Distance <= radius && (type == "不限" || s.Type == type))) {
                var offers = s.Offers.Where(o => sources.Contains(o.Source)).ToList();
                if (offers.Count == 0) continue;
                var current = offers.Where(o => o.Current(now)).Select(o => o.Total).Min();
                if (pricedOnly && !current.HasValue) continue;
                rows.Add(new Row { Station=s, Offers=offers, CurrentPrice=current });
            }
            return rows.OrderBy(r => sortPrice ? r.CurrentPrice ?? decimal.MaxValue : 0m)
                .ThenBy(r => r.Station.Distance).ThenBy(r => r.Station.Id).ToList();
        }
    }
}
