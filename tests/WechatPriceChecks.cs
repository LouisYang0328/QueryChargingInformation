using System;
using System.Linq;
using NearCharge;

static class WechatPriceChecks
{
    static WechatLine L(string text,double x,double y,double width=100) {
        return new WechatLine { Text=text, Left=x, Top=y, Height=16, Width=width };
    }
    static void Check(bool ok, string name) {
        if(!ok) throw new Exception(name);
        Console.WriteLine("PASS: "+name);
    }
    public static void Run() {
        var page=WechatPrices.Parse("小桔充电",new[] {
            L("附近",20,5), L("买券秒杀 0.01元/度",20,40),
            L("虚构甲充电站",20,70), L("1.1 km",240,70), L("¥",20,125), L("1.35",30,125),L("00 /度",69,125),
            L("虚构乙快充站",20,190),L("2.3公里",250,190),L("券后¥0.97元/度",20,247),
            L("虚构丙超充站",20,310),L("320米",250,310),L("非会员价 1.58元/度",20,375)
        });
        Check(page.IsNearby && page.Quotes.Count==3 && page.Quotes[0].Total==1.35m && page.Quotes[0].DistanceKm==1.1,
            "mini program nearby cards retain the right price and distance");
        Check(!page.Quotes[0].Comparable && page.Quotes[1].PriceType=="优惠价" && !page.Quotes[1].Comparable
            && page.Quotes[2].Comparable && page.Quotes[2].DistanceKm==.32,"mini program account and coupon price categories");
        var parts=WechatPrices.Parse("云快充",new[]{L("附近",0,0),L("虚构甲充电站",0,60),L("电费 0.99元/度",0,95),
            L("虚构乙充电站",0,150),L("服务费",0,185),L("0.21元/度",0,210),L("虚构丙充电站",0,280),L("¥0.88元/度起",0,320)});
        Check(parts.Quotes.Count==1 && parts.Quotes[0].Station=="虚构丙充电站" && parts.Quotes[0].PriceType=="起价" && !parts.Quotes[0].Comparable,
            "mini program fee components and starting prices never ranked as current totals");
        var detail= new[] { L("场站详情",12,4),L("充电时段",22,74),L("会员价(元/度)",120,74),
            L("电费",230,74),L("服务费",310,74),L("当前时段",22,99),L("16:00-23:00",22,125),
            L("1.3500",120,125),L("1.2500",230,125),L("0.1000",310,125) };
        var q=WechatPrices.ParseDetail("小桔充电",detail,"虚构甲充电站").Quotes.Single();
        Check(q.Station=="虚构甲充电站" && q.PriceType=="会员价" && !q.Comparable && q.Service==.1m && q.Energy==1.25m && q.Total==1.35m
            && q.Period=="16:00-23:00","mini program active tariff matched with checked component sum");
        var footer=detail.Where(line=>line.Text!="当前时段").Concat(new[]{L("当前时段 16:00～23:00",20,250)});
        Check(WechatPrices.ParseDetail("小桔充电",footer,"虚构甲充电站").Quotes.Single().Service==.10m,
            "detail footer verifies tariff when accessibility omits the table badge");
        Check(WechatPrices.Parse("小桔充电",detail).Quotes.Count==0,"unverified station not inferred from price-only page");
        detail[detail.Length-1]=L("0.9000",310,125);
        Check(WechatPrices.ParseDetail("小桔充电",detail,"虚构甲充电站").Quotes.Count==0,"inconsistent OCR numbers rejected");
    }
}
