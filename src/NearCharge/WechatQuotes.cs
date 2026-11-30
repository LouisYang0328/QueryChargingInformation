using System;
using System.Collections.Generic;
using System.Linq;

namespace NearCharge
{
    internal static class WechatQuotes
    {
        internal static List<WechatComparisonRow> FromList(WechatFrame frame) {
            var rows=new List<WechatComparisonRow>();
            if(WechatPrices.IsPromotion(frame)) return rows;
            var now=DateTimeOffset.Now;
            var cards=WechatPrices.Stations(frame,true);
            var city=frame.Platform==Platforms.Didi?null:WechatPrices.City(frame);
            foreach(var station in cards.Take(SupplierQuotes.Limit)) {
                var amount=WechatPrices.CardPrice(frame,WechatPrices.CardLines(frame,station,cards,true),out string type);
                rows.Add(new WechatComparisonRow { Platform=frame.Platform,Station=station.Name,
                    City=WechatPrices.CityFromStation(station.Name)??city,
                    DistanceKm=station.DistanceKm,ChargeType=station.Connector??"桩型未标明",
                    Fast=station.Fast,Slow=station.Slow,Unspecified=station.Unspecified,PortGroups=station.PortGroups,Observed=now,
                    Value=amount,PriceType=type??"报价未读取" });
            }
            if(cards.Count==0) {
                var station=WechatPrices.OpenDidiStation(frame);
                var tariff=station==null?null:WechatPrices.CurrentTariff(frame,now);
                if(tariff!=null) rows.Add(FromTariff(frame.Platform,null,station,tariff));
            }
            return rows;
        }

        internal static WechatComparisonRow FromTariff(string platform,string city,WechatStation station,WechatTariff tariff) {
            var connector=tariff.Connector??station.Connector;
            return new WechatComparisonRow { Platform=platform,Station=station.Name,
                City=station.City??city??WechatPrices.CityFromStation(station.Name),
                Fast=station.Fast,Slow=station.Slow,Unspecified=station.Unspecified,
                Value=tariff.Total,EnergyValue=tariff.Energy,ServiceValue=tariff.Service,PriceType=tariff.PriceType,
                ChargeType=connector=="快慢充均有"?"快慢充（报价未区分）":connector??"桩型未标明",
                Period=tariff.Period,DistanceKm=station.DistanceKm,Observed=DateTimeOffset.Now };
        }
    }
}
