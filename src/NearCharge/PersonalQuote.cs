using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Windows;
using System.Windows.Controls;

namespace NearCharge
{
    public sealed class PersonalQuote
    {
        public string Platform, Station, PriceType, Period, Parking, Distance;
        public long Observed;
        public decimal? Total, Energy, Service;

        public static PersonalQuote Read(string path) {
            using(var stream=File.OpenRead(path)) {
                if(stream.Length>65536) throw new InvalidDataException();
                var quote=(PersonalQuote)new DataContractJsonSerializer(typeof(PersonalQuote)).ReadObject(stream);
                if(quote==null || string.IsNullOrWhiteSpace(quote.Station) || string.IsNullOrWhiteSpace(quote.Platform)
                    || string.IsNullOrWhiteSpace(quote.PriceType) || quote.Observed<=0 || quote.Observed>Catalog.Now
                    || !quote.Total.HasValue || quote.Total<0 || quote.Energy<0 || quote.Service<0)
                    throw new InvalidDataException();
                return quote;
            }
        }
    }

    public partial class MainWindow
    {
        private void PersonalQuoteClick(object sender,RoutedEventArgs e) {
            var panel=new StackPanel { Margin=new Thickness(20) };
            try {
                var quote=PersonalQuote.Read(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"data","personal-quote.json"));
                panel.Children.Add(Text(quote.Station,20,true));
                panel.Children.Add(Text(quote.Platform+"   ·   "+quote.PriceType));
                panel.Children.Add(Text(quote.Total.Value.ToString("0.0000")+" 元/度",24,true));
                if(quote.Energy.HasValue) panel.Children.Add(Text("电费  "+quote.Energy.Value.ToString("0.0000")+" 元/度"));
                if(quote.Service.HasValue) panel.Children.Add(Text("服务费  "+quote.Service.Value.ToString("0.0000")+" 元/度"));
                if(!string.IsNullOrEmpty(quote.Period)) panel.Children.Add(Text("页面时段  "+quote.Period));
                if(!string.IsNullOrEmpty(quote.Distance)) panel.Children.Add(Text("页面距离  "+quote.Distance));
                if(!string.IsNullOrEmpty(quote.Parking)) panel.Children.Add(Text("停车  "+quote.Parking));
                panel.Children.Add(Text("查询时间  "+DateTimeOffset.FromUnixTimeSeconds(quote.Observed).ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm")+"（北京时间）"));
                panel.Children.Add(Text("此价格记录于查询时，后续以小程序页面为准。",12));
            } catch(FileNotFoundException) { panel.Children.Add(Text("尚无个人快照。")); }
            catch(DirectoryNotFoundException) { panel.Children.Add(Text("尚无个人快照。")); }
            catch(Exception) { panel.Children.Add(Text("个人快照无法读取，请检查 data/personal-quote.json。")); }
            var dialog=new Window { Title="个人查询快照",Owner=this,Content=panel,Width=Math.Min(440,SystemParameters.WorkArea.Width),
                SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false };
            dialog.ShowDialog();
        }
    }
}
