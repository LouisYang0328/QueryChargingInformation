using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NearCharge
{
    public sealed class WechatQuote
    {
        public string Station, Platform, PriceType, Period;
        public decimal Total;
        public decimal? Energy, Service;
        public double? DistanceKm;
        public double TapX, TapY;
        public bool Comparable;
    }

    public sealed class WechatPricePage
    {
        public bool IsNearby, IsDetail;
        public string Station;
        public List<WechatQuote> Quotes = new List<WechatQuote>();
    }

    public static class WechatPrices
    {
        private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
        private const string Number = @"(?<![\d.])\d{1,2}(?:\.\d{1,4})?(?![\d.])";
        private static readonly Regex Amount = new Regex(@"(?<n>"+Number+@")(?:元|块)?/(?:度|kwh|千瓦时)",Options);
        private static readonly Regex Range = new Regex(@"(?<!\d)(?<from>(?:[01]?\d|2[0-3]):[0-5]\d)[~～至—–\-](?<to>(?:[01]?\d|2[0-3]):[0-5]\d|24:00)(?!\d)",Options);
        private static readonly Regex Distance = new Regex(@"(?<![\d.])(?<n>\d+(?:\.\d+)?)(?<u>km|公里|千米|米|m)(?![a-z])",Options);
        private static readonly Regex StationEnd = new Regex(@"(?:充电站|超充站|快充站|慢充站|快充电站|超级充电站|充电中心|充电场站|补能站)(?:\([^()]{1,32}\))?$",Options);
        private static readonly Regex HasStationEnd = new Regex(@"(?:充电站|超充站|快充站|慢充站|充电中心|补能站)",Options);

        private sealed class ScreenRow
        {
            public readonly List<WechatLine> Cells = new List<WechatLine>();
            public string Text { get { return string.Concat(Cells.Select(c=>Clean(c.Text))); } }
            public double Y { get { var c=Cells[0]; return c.Top+c.Height/2; } }
        }
        private sealed class Heading
        {
            public int Index;
            public string Name;
            public WechatLine Cell;
        }

        private static string Clean(string value) {
            return Regex.Replace((value??"").Normalize(NormalizationForm.FormKC),@"\s+","").Replace('：',':');
        }
        private static List<ScreenRow> Rows(IEnumerable<WechatLine> lines) {
            var rows=new List<ScreenRow>();
            foreach(var cell in lines.Where(c=>c!=null && !string.IsNullOrWhiteSpace(c.Text) && c.Height>0)
                        .OrderBy(c=>c.Top+c.Height/2).ThenBy(c=>c.Left)) {
                var last=rows.LastOrDefault();
                if(last==null || Math.Abs(cell.Top+cell.Height/2-last.Y)>.55*Math.Min(cell.Height,last.Cells[0].Height)) {
                    last=new ScreenRow(); rows.Add(last);
                }
                last.Cells.Add(cell);
            }
            foreach(var row in rows) row.Cells.Sort((a,b)=>a.Left.CompareTo(b.Left));
            return rows;
        }

        private static Heading GetHeading(ScreenRow row,int index) {
            // Recognise text in the title's OCR cell, discarding an adjacent distance.
            // Never use a distance icon or a price button as a click target.
            foreach(var cell in row.Cells) {
                var name=Distance.Replace(Clean(cell.Text),"").Trim(' ', '·','|','>','›','▲','↗','➤','⌖');
                name=Regex.Replace(name,@"(?:距您|距离|距我|约)$","");
                if(name.Length<4 || name.Length>64 || !StationEnd.IsMatch(name)
                    || name.Contains("查找") || name.Contains("搜索") || name.Contains("附近充电站")
                    || name.Contains("推荐充电站") || name.Contains("收藏充电站") || name.Contains("全部充电站")
                    || Amount.IsMatch(name)) continue;
                return new Heading { Index=index, Name=name, Cell=cell };
            }
            return null;
        }
        private static decimal Decimal(string value) { return decimal.Parse(value,CultureInfo.InvariantCulture); }
        private static double? ReadDistance(string text) {
            var m=Distance.Match(text);
            if(!m.Success) return null;
            double v;
            if(!double.TryParse(m.Groups["n"].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out v)) return null;
            string unit=m.Groups["u"].Value.ToLowerInvariant();
            return unit=="米" || unit=="m" ? v/1000 : v;
        }

        private static string TypeOf(string text) {
            if(Regex.IsMatch(text,@"(?:起价|低至|最低|起步价|(?:度|kwh|千瓦时)起)",Options)) return "起价";
            if(Regex.IsMatch(text,@"券后|用券|领券价|折后|活动价|优惠价",Options)) return "优惠价";
            if(Regex.IsMatch(text,@"非会员价|普通价|标准价|公众价|基础价|原价",Options))
                return text.Contains("原价") ? "原价" : "普通价";
            if(Regex.IsMatch(text,@"会员价|会员专享|会员专属",Options)) return "会员价";
            return "页面价（口径未注明）";
        }
        private static bool Promotional(string text) {
            return Regex.IsMatch(text,@"立减|抵扣|返现|红包|秒杀|券包|最大减|最多减|抵用|停车费|占位费|服务费|电费",Options);
        }
        private static WechatQuote NewQuote(string platform,Heading h,decimal total,string label) {
            return new WechatQuote { Platform=platform,Station=h.Name,Total=total,PriceType=label,
                Comparable=label=="普通价",TapX=h.Cell.Left+h.Cell.Width/2,TapY=h.Cell.Top+h.Cell.Height/2 };
        }
        private static WechatQuote NearbyCard(string platform,List<ScreenRow> rows,Heading h,int end) {
            var candidates=new List<WechatQuote>();
            double? distance=ReadDistance(rows[h.Index].Text);
            for(int i=h.Index+1;i<end && rows[i].Y-rows[h.Index].Y <= Math.Max(9*h.Cell.Height,54);i++) {
                var row=rows[i]; var line=row.Text;
                var otherDistance=ReadDistance(line);
                if(otherDistance.HasValue) {
                    if(distance.HasValue || i>h.Index+2) break;
                    distance=otherDistance;
                }
                // A cropped or partly-recognised following title is still a card boundary.
                if(HasStationEnd.IsMatch(line)) break;
                var prices=Amount.Matches(line);
                if(prices.Count>1) return null;
                if(prices.Count!=1) continue;
                var price=prices[0];
                // A coupon elsewhere on the same row must not turn a clean unit price
                // into a discount amount; resolve ambiguity by omitting that row.
                if(Promotional(line)) continue;
                var label=TypeOf(line);
                if(i>h.Index+1 && rows[i-1].Text.Length<=9 && !Promotional(rows[i-1].Text) && label.StartsWith("页面价"))
                    label=TypeOf(rows[i-1].Text);
                if(i>h.Index+1 && Promotional(rows[i-1].Text) && rows[i-1].Text.Length<=5) continue;
                candidates.Add(NewQuote(platform,h,Decimal(price.Groups["n"].Value),label));
            }
            if(candidates.Count!=1) return null;
            candidates[0].DistanceKm=distance;
            return candidates[0];
        }

        public static WechatPricePage Parse(string platform,IEnumerable<WechatLine> lines) {
            return ParseDetail(platform,lines,null);
        }
        public static WechatPricePage ParseDetail(string platform,IEnumerable<WechatLine> lines,string confirmedStation) {
            var page=new WechatPricePage();
            if(lines==null) return page;
            var rows=Rows(lines);
            page.IsDetail=rows.Any(r=>Regex.IsMatch(r.Text,@"^(?:[<‹〈返回]+)?(?:场站详情|站点详情|电站详情)(?:[·.⋯…]+)?$"))
                || rows.Any(r=>r.Text.Contains("当前时段")) && rows.Any(r=>r.Text.Contains("扫码充电"));
            var heads=rows.Select((r,i)=>GetHeading(r,i)).Where(h=>h!=null).ToList();
            if(page.IsDetail) {
                // In detail mode the title must be unambiguous, or supplied by the
                // same window's previously confirmed title after a short scroll.
                if(heads.Count>1) return page;
                var h=heads.FirstOrDefault();
                if(h==null && !string.IsNullOrWhiteSpace(confirmedStation))
                    h=new Heading { Name=confirmedStation,Cell=new WechatLine() };
                if(h==null || (confirmedStation!=null && confirmedStation!=h.Name)) return page;
                page.Station=h.Name;
                var quote=DetailQuote(platform,rows,h);
                if(quote!=null) page.Quotes.Add(quote);
                return page;
            }
            page.IsNearby=rows.SelectMany(r=>r.Cells).Any(c=>Regex.IsMatch(Clean(c.Text),@"^(?:常用)?附近(?:站点|电站|充电站)?$"))
                || rows.Any(r=>r.Text.Contains("附近电站") || r.Text.Contains("附近站点"));
            if(!page.IsNearby) return page;
            for(int j=0;j<heads.Count;j++) {
                var q=NearbyCard(platform,rows,heads[j],j+1<heads.Count?heads[j+1].Index:rows.Count);
                if(q!=null) page.Quotes.Add(q);
            }
            return page;
        }

        private static WechatQuote DetailQuote(string platform,List<ScreenRow> rows,Heading heading) {
            var currentRanges=rows.Where(r=>r.Text.Contains("当前时段")).Select(r=>Range.Match(r.Text))
                .Where(m=>m.Success).Select(m=>m.Groups["from"].Value+"-"+m.Groups["to"].Value).Distinct().ToArray();
            // The current tariff table explicitly labels all three values. Match
            // that order and independently check their sum before assigning fees.
            for(int i=0;i<rows.Count;i++) {
                string header=rows[i].Text;
                if(!Regex.IsMatch(header,@"(?:会员价|普通价|标准价|非会员价|合计|总价).*(?:元/度|元/kwh).*电费.*服务费",Options)) continue;
                string type=TypeOf(header);
                for(int j=i+1;j<Math.Min(i+5,rows.Count);j++) {
                    var row=rows[j]; var period=Range.Match(string.Join(" ",row.Cells.Select(c=>Clean(c.Text))));
                    if(!period.Success) continue;
                    string range=period.Groups["from"].Value+"-"+period.Groups["to"].Value;
                    bool current=row.Text.Contains("当前时段") || rows[j-1].Text.Contains("当前时段")
                        || (currentRanges.Length==1 && currentRanges[0]==range);
                    if(!current) continue;
                    // Preserve separators between OCR columns; a single cell may
                    // also contain all three monetary amounts separated by spaces.
                    string separated=string.Join(" ",row.Cells.Select(c=>c.Text.Normalize(NormalizationForm.FormKC)));
                    separated=Regex.Replace(separated,@"\d{1,2}\s*:\s*\d{2}\s*[至~～—–\-]\s*\d{1,2}\s*:\s*\d{2}","");
                    var numbers=Regex.Matches(separated,Number,Options).Cast<Match>().Select(m=>Decimal(m.Value)).ToList();
                    if(numbers.Count!=3 || numbers[0]!=numbers[1]+numbers[2]) continue;
                    var q=NewQuote(platform,heading,numbers[0],type);
                    q.Energy=numbers[1]; q.Service=numbers[2]; q.Period=period.Value;
                    q.DistanceKm=rows.Select(r=>ReadDistance(r.Text)).FirstOrDefault(d=>d.HasValue);
                    return q;
                }
            }
            // A sticky footer may expose only the unit price and its current period.
            // This is useful as a reference but does not disclose member eligibility.
            for(int i=rows.Count-1;i>=0;i--) {
                string row=rows[i].Text;
                var m=Amount.Match(row);
                if(!m.Success || Amount.Matches(row).Count!=1 || Promotional(row)) continue;
                string context=row+(i+1<rows.Count?rows[i+1].Text:"");
                var period=Range.Match(context);
                if(!context.Contains("当前时段") || !period.Success) continue;
                var q=NewQuote(platform,heading,Decimal(m.Groups["n"].Value),TypeOf(row));
                q.Period=period.Value;
                q.DistanceKm=rows.Select(r=>ReadDistance(r.Text)).FirstOrDefault(d=>d.HasValue);
                return q;
            }
            return null;
        }
    }
}
