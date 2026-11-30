using System;
using System.IO;
using System.Linq;
using NearCharge;

static class WechatPriceChecks
{
    static WechatLine L(string text,double x,double y,double w,double h=31) {
        return new WechatLine { Text=text,Left=x,Top=y,Width=w,Height=h };
    }

    static void Check(bool ok,string message) {
        if(!ok) throw new Exception(message);
        Console.WriteLine("PASS: "+message);
    }

    static WechatFrame Frame(string platform,params WechatLine[] lines) {
        return new WechatFrame { Width=800, Height=1496, Platform=platform, Lines=lines.ToList() };
    }

    public static void Run() {
        CheckBackgroundCards();
        var now=new DateTimeOffset(2026,11,30,19,32,0,TimeSpan.FromHours(8));
        var stateGrid=Frame(Platforms.StateGrid,L("充电时段",52,970,103),L("价格(元/度)",278,970,128),
            L("电费",481,970,52),L("服务费",616,970,78),L("当前时段",65,1041,81,25),L("1.57",266,1085,76,48),
            L("1.1225",477,1093,78),L("0.4475",624,1093,78),L("16:00-23:00",76,1094,140));
        var national=WechatPrices.CurrentTariff(stateGrid,now);
        Check(national!=null && national.Total==1.57m && national.Service==.4475m,"State Grid current tariff and fee precision");
        var didi=Frame(Platforms.Didi,L("会员价(元/度)",275,778,135),L("电费",510,778,44),
            L("服务费",621,778,63),L("16:00-23:00",73,868,122),L("1.3500",270,853,130,55),
            L("1.2500",511,866,80),L("0.1000",620,866,80),L("当前时段 16:00～23:00",35,1387,200));
        var member=WechatPrices.CurrentTariff(didi,now);
        Check(member!=null && member.PriceType=="会员价" && member.Energy==1.25m,"DiDi current tariff retains the membership condition");
        didi.Lines[0].Text="滴滴价(元/度)";
        Check(WechatPrices.CurrentTariff(didi,now).PriceType=="滴滴价","DiDi channel label is retained");
        var teld=Frame(Platforms.Teld,L("充电时段",44,161,116),L("价格",295,161,52),L("电费",466,161,56),L("服务费",636,161,84),
            L("挂牌价",297,829,76),L("当前时段",76,829,108),L("16:00-23:00",42,873,168),
            L("1.3100",300,871,75),L("0.7100",466,871,76),L("0.6000",638,871,76));
        var listed=WechatPrices.CurrentTariff(teld,now);
        Check(listed!=null && listed.PriceType=="挂牌价" && listed.Total==1.31m,"TELD price detail separates all three values");
        Check(WechatPrices.CurrentTariff(teld,now.AddHours(4))==null,"expired price period is rejected");
        teld.Lines.Last().Text="0.9800";
        Check(WechatPrices.CurrentTariff(teld,now)==null,"inconsistent fee arithmetic is rejected");
        var list=Frame(Platforms.StateGrid,L("示例市",25,68,85),L("搜索充电站",246,71,142),L("示例市北门公共充电站",217,915,512,84),
            L("距您",245,1018,45),L("744m",289,1018,53),L("1.57",49,1072,74,47),L("元/度起(含服务费)",122,1091,161));
        var place=WechatPrices.Stations(list).Single();
        Check(place.DistanceKm==.744 && WechatPrices.City(list)=="示例" && WechatPrices.CurrentTariff(list,now)==null,
            "nearby station bound to its distance; starting price not treated as a tariff");
        var cards=Frame(Platforms.Didi,L("附近",190,60,75),L("示例甲充电站",48,900,275),L("1.2km",680,908,72),
            L("活动条背后的充电站",48,1260,325),L("1.5km",680,1267,72));
        Check(WechatPrices.Stations(cards).Single().Name=="示例甲充电站",
            "DiDi floating coupon strip cannot be mistaken for a station link");
        var flat=Frame(Platforms.Teld,L("价格",295,161,52),L("电费",466,161,56),L("服务费",636,161,84),
            L("全天统一价",42,373,168),L("1.31",300,370,75),L("0.71",466,371,76),L("0.60",638,371,76));
        Check(WechatPrices.CurrentTariff(flat,now).Period=="全天","flat all-day rate with verified fee components");
        var slow=Frame(Platforms.StateGrid);
        slow.ConnectorLabels=new[]{"快充 0","慢充 5"};
        Check(WechatPrices.ConnectorForStation(slow)=="慢充","a zero fast charger count is not marked as fast charging");
        slow.ConnectorLabels=new[]{"快充 2","慢充 5"};
        Check(WechatPrices.ConnectorForStation(slow)=="快慢充均有","known mixed connector availability");
        Check(WechatPrices.IsPromotion(Frame(Platforms.Didi,L("滴滴充电有礼",290,70,205))) &&
            WechatPrices.IsPromotion(Frame(Platforms.Teld,L("移动积分兑换",290,70,205))) &&
            !WechatPrices.IsPromotion(Frame(Platforms.Didi,L("附近",210,80,85),L("立即领取",248,210,120))),
            "full promotion page detected without treating an inline banner as a full page");
        var otherCity=new WechatStation { Name="示例广场充电站", DistanceKm=.6 };
        WechatPrices.ReadStationLocation(Frame(Platforms.Teld,L("浙江省杭州市示例区示例路",40,310,390),
            L("61.1km",660,315,100)),otherCity);
        Check(otherCity.City=="杭州" && otherCity.DistanceKm==61.1,
            "TELD station details override misleading recommendation distance");
        Check(WechatPrices.HasStationControls(Frame(Platforms.Teld,L("价格信息(元/度)",60,900,160),L("终端",200,850,60),
            L("周边",500,850,60))),"TELD station tabs remain identifiable without the scan control");
        var starFees=Frame(Platforms.StarCharge,L("费用说明",344,72,112),L("充电费用",143,186,126),
            L("电价",313,306,60),L("电费",491,306,60),L("服务费",661,306,86),
            L("00:00 - 23:59",132,503,180),L("星会员",361,445,92),
            L("1.0330",362,499,102),L("0.7600",518,501,84),L("0.2730",660,501,82),
            L("电站价",361,566,95),L("1.1800",362,616,102),L("0.7600",518,619,84),L("0.4200",660,619,82));
        var starTariff=WechatPrices.CurrentTariff(starFees,now);
        Check(starTariff!=null && starTariff.Total==1.1800m && starTariff.Energy==.7600m && starTariff.Service==.4200m &&
            starTariff.PriceType=="普通价","Star Charge expense details use the station's standard tariff and split fees");
        starFees.Lines.RemoveAll(l=>l.Text=="电站价");
        Check(WechatPrices.CurrentTariff(starFees,now)==null,"Star Charge membership fee is never presented as the standard tariff");
    }

    private static void CheckBackgroundCards() {
        var split=Frame(Platforms.Teld,L("搜索电站/目的地",190,62,200),
            L("示例广场充电站",86,246,305,40),L("11.3km",683,246,78),
            L("0.95",60,353,78,66),L("00",139,379,24),L("/度",167,380,44),
            L("闲",574,381,29),L("1",603,380,9),L("/2",612,380,18),
            L("闲",688,381,28),L("3",716,380,13),L("/4",730,380,22),
            L("下一个充电站",86,488,305,40),L("12.6km",683,488,78));
        split.PortBadges.Add(L("快",573,381,1));
        split.PortBadges.Add(L("慢",687,381,1));
        var rows=WechatQuotes.FromList(split);
        Check(rows[0].Value==.95m && rows[0].FastPorts=="快充 1/2" && rows[0].SlowPorts=="慢充 3/4" &&
            rows[0].ChargeTypeNote==null && rows[0].FeeSummary==null && rows[1].FastPorts==null,
            "background card pairs separate split fast and slow counts to the correct station");
        var didi=Frame(Platforms.Didi,L("附近",190,60,75),L("示例充电站",49,330,270,45),L("1.1km",694,340,63),
            L("1.00",65,409,80,40),L("00",147,426,30,23),L("¥",49,427,14,21),
            L("会员优惠",59,470,84,25),L("已减",157,470,40,25),L("0.0500",197,470,56,25),L("/度",253,470,31,25));
        Check(WechatQuotes.FromList(didi).Single().Value==1m,"discount amount cannot replace a list price");
        didi.NearbyListLines.AddRange(didi.Lines);
        didi.NearbyListLines.AddRange(new[] {
            L("示例第一充电站",49,-221,280,45),L("500m",694,-211,60),
            L("1.20",65,-108,80,40),L("00",147,-91,30,23),L("¥",49,-90,14,21),L("/度",182,-94,35),
            L("闲",678,-100,23,29),L("0",702,-99,15,29),L("筛选",718,-111,57,32),L("/",718,-99,11,29),L("6",730,-99,14,29),
            L("示例末尾充电站",49,1550,280,45),L("1.6km",694,1560,60),
            L("1.25",65,1663,80,40),L("¥",49,1680,14,21),L("/度",182,1677,35)
        });
        didi.PortBadges.Add(L("快",677,-100,1));
        var loadedRows=WechatQuotes.FromList(didi);
        Check(loadedRows.Count==3 && loadedRows[0].Value==1.20m && loadedRows[0].FastPorts=="快充 0/6" &&
            loadedRows[2].Value==1.25m && WechatPrices.Stations(didi).Count==1,
            "background reads loaded cards above and below the viewport with zero availability");
        var national=Frame(Platforms.StateGrid,L("搜索充电站",245,67,150),L("示例街道充电站",217,459,406,49),
            L("451m",289,559,53),L("1.53",49,613,74,47),L("元/度起(含服务费)",122,632,160,23),
            L("闲4",711,624,38),L("/5",750,624,21));
        national.PortBadges.Add(L("慢",710,624,1));
        var row=WechatQuotes.FromList(national).Single();
        Check(row.PriceType=="列表起价" && row.Value==1.53m && row.SlowPorts=="慢充 4/5",
            "State Grid starting price and slow availability retain their exact meaning");
        national.Lines.RemoveAt(0);
        national.Lines.AddRange(new[]{L("免费停车",46,260,105),L("高速路站",322,260,106),L("筛选",687,255,57)});
        Check(WechatQuotes.FromList(national).Single().SlowPorts=="慢充 4/5",
            "State Grid list remains readable after the search field scrolls away");
        national.Lines.Add(L("价格详情",286,62,205));
        Check(!WechatPrices.Nearby(national),"the collapsed list behind an open price detail is ignored");
        national.Lines.RemoveAt(national.Lines.Count-1);
        Check(row.ChargeTypeNote==null && new WechatComparisonRow { ChargeType="慢充" }.ChargeTypeNote=="慢充",
            "charger type is displayed once and retained when its availability is unknown");
        national.Lines.First(l=>l.Text=="闲4").Text="闲9";
        Check(WechatQuotes.FromList(national).Single().SlowPorts==null,
            "an availability count greater than the total is excluded");
        Check(WechatWindow.AccessibleBadgeColor(26367,Platforms.Didi)=="快" &&
            WechatWindow.AccessibleBadgeColor(9996158,Platforms.Didi)=="慢" &&
            WechatWindow.AccessibleBadgeColor(6539053,Platforms.Teld)=="慢" &&
            WechatWindow.AccessibleBadgeColor(3355443,Platforms.StateGrid)==null,
            "minimized-window text colors classify only supported badges");
        national.PortBadges.Clear();
        national.Lines.First(l=>l.Text=="闲9").Text="闲2";

        var star=Frame(Platforms.StarCharge,L("搜索",48,544,65),L("全部公桩",49,625,106),
            L("星星充电-示例物流充电站",92,727,425,46),L("7.17km",641,735,88),
            L("¥",48,794,13,23),L("1.1800",62,780,116,45),L("星会员",183,795,67),
            L("¥",251,794,13,23),L("1.0330",267,788,85),L("闲0",686,788,39),L("/4",728,788,27));
        star.PortBadges.Add(L("快",685,788,1));
        var starRow=WechatQuotes.FromList(star).Single();
        Check(starRow.Value==1.1800m && starRow.PriceType=="普通价" && starRow.DistanceKm==7.17 &&
            starRow.FastPorts=="快充 0/4","Star Charge separates standard and member price and keeps zero availability");
        CheckConnectorHints(national,row,star,starRow);
        star.Lines.Add(L("扫码充电",375,1350,124));
        Check(!WechatPrices.Nearby(star),"Star Charge station details are separate from the nearby list");
    }

    private static void CheckConnectorHints(WechatFrame national,WechatComparisonRow nationalRow,WechatFrame star,WechatComparisonRow starRow) {
        var path=Path.Combine(Path.GetTempPath(),"NearCharge-"+Guid.NewGuid().ToString("N")+".tsv");
        try {
            var first=new ConnectorIconHints(path);
            var second=new ConnectorIconHints(path);
            first.Apply(false,new[]{nationalRow});
            second.Apply(false,new[]{starRow});
            var reopened=new ConnectorIconHints(path);
            star.PortBadges.Clear();
            var currentNational=WechatQuotes.FromList(national).Single();
            var currentStar=WechatQuotes.FromList(star).Single();
            currentNational.Value=1.68m;
            reopened.Apply(true,new[]{currentNational,currentStar});
            Check(currentNational.SlowPorts=="慢充 2/5" && currentNational.Value==1.68m && currentStar.FastPorts=="快充 0/4",
                "both providers keep verified types across restart and use the new price and idle count");

            var differentTotal=WechatQuotes.FromList(national).Single();
            differentTotal.Unspecified.Total=6;
            var differentCity=WechatQuotes.FromList(national).Single();
            differentCity.City="其他城市";
            national.Lines.Add(L("闲1/2",560,624,61));
            var mixed=WechatQuotes.FromList(national).Single();
            reopened.Apply(true,new[]{differentTotal,differentCity,mixed});
            Check(differentTotal.SlowPorts==null && differentCity.SlowPorts==null && mixed.SlowPorts==null && mixed.PortGroups==2,
                "saved types are not guessed for other cities, capacities, or a mixed card");
            national.Lines.RemoveAt(national.Lines.Count-1);

            var records=File.ReadAllLines(path);
            Check(records.Length==2 && records.All(record=>record.Split('\t').Length==4 && !record.Contains("充电站")),
                "the local type cache contains no readable station names or live quotes");
            File.WriteAllLines(path,records.Select(record=>record.Substring(0,record.LastIndexOf('\t')+1)+
                DateTime.UtcNow.AddDays(-8).Ticks.ToString()).ToArray());
            currentNational=WechatQuotes.FromList(national).Single();
            new ConnectorIconHints(path).Apply(true,new[]{currentNational});
            Check(currentNational.SlowPorts==null,"expired connector types are ignored after reopening");
        } finally { File.Delete(path); }
    }
}
