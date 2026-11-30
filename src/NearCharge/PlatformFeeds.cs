using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization.Json;
using System.Threading.Tasks;

namespace NearCharge
{
    // Input contract for an authorized export or an operator-managed regional feed.
    public sealed class RegionalFeed
    {
        public int Version;
        public string Platform, Coordinates, PriceUnit;
        public List<PublishedStation> Stations;
    }

    public sealed class PublishedStation
    {
        public string Id, Name, Address, Type, Hours, Parking, Operator;
        public double? Latitude, Longitude;
        public long Updated, ValidUntil;
        public decimal? Energy, Service;
    }

    public sealed class FeedResult
    {
        public List<Station> Stations = new List<Station>();
        public string Status;
    }

    public sealed class PlatformFeeds
    {
        private const int ByteLimit = 4 * 1024 * 1024;
        private const double KmPerRadian = 6371.0088;
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect=false }) {
            Timeout=TimeSpan.FromSeconds(10), MaxResponseContentBufferSize=ByteLimit
        };
        private static readonly KeyValuePair<string,string>[] Platforms = {
            new KeyValuePair<string,string>("star", Catalog.Star),
            new KeyValuePair<string,string>("cloud", Catalog.Cloud),
            new KeyValuePair<string,string>("orange", Catalog.Orange)
        };
        private readonly string directory;
        public PlatformFeeds(string directory) { this.directory=directory; }

        public bool Configured {
            get { return Platforms.Any(p=>File.Exists(Path.Combine(directory,p.Key+".json"))
                                      || File.Exists(Path.Combine(directory,p.Key+".url.txt"))); }
        }

        public Task<FeedResult[]> Query(double latitude, double longitude) {
            return Task.WhenAll(Platforms.Select(p=>Task.Run(()=>ReadPlatform(p,latitude,longitude))));
        }

        private async Task<FeedResult> ReadPlatform(KeyValuePair<string,string> platform, double latitude,double longitude) {
            var file=Path.Combine(directory,platform.Key+".json");
            var link=Path.Combine(directory,platform.Key+".url.txt");
            try {
                if (File.Exists(link)) {
                    Uri uri;
                    if(new FileInfo(link).Length>8192 || !Uri.TryCreate(File.ReadAllText(link).Trim(),UriKind.Absolute,out uri)
                        || uri.Scheme!=Uri.UriSchemeHttps || uri.UserInfo.Length!=0)
                        return new FeedResult { Status=platform.Value+"：地址须为 HTTPS" };
                    using(var response=await Client.GetAsync(uri).ConfigureAwait(false)) {
                        response.EnsureSuccessStatusCode();
                        using(var stream=await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            return Decode(stream,platform.Value,latitude,longitude,Catalog.Now);
                    }
                }
                if(!File.Exists(file)) return new FeedResult { Status=platform.Value+"：未配置" };
                using(var stream=File.OpenRead(file)) {
                    if(stream.Length>ByteLimit) throw new InvalidDataException();
                    return Decode(stream,platform.Value,latitude,longitude,Catalog.Now);
                }
            } catch(Exception) { return new FeedResult { Status=platform.Value+"：读取失败，请检查数据源" }; }
        }

        private static bool Coordinate(double? value,double limit) {
            return value.HasValue && value.Value>=-limit && value.Value<=limit;
        }
        private static bool Fee(decimal? value) { return !value.HasValue || (value>=0 && value<1000); }
        public static FeedResult Decode(Stream stream,string platform,double latitude,double longitude,long now) {
            var feed=(RegionalFeed)new DataContractJsonSerializer(typeof(RegionalFeed)).ReadObject(stream);
            if(feed==null || feed.Version!=1 || feed.Platform!=platform || feed.Coordinates!="WGS84"
                || feed.PriceUnit!="CNY/kWh" || feed.Stations==null) throw new InvalidDataException();
            var result=new FeedResult();
            int skipped=0;
            var ids=new HashSet<string>();
            const double radians=Math.PI/180;
            foreach(var record in feed.Stations) {
                if(record==null || string.IsNullOrWhiteSpace(record.Id) || string.IsNullOrWhiteSpace(record.Name)
                    || !Coordinate(record.Latitude,90) || !Coordinate(record.Longitude,180)
                    || record.Updated<=0 || record.Updated>now || record.ValidUntil<=record.Updated
                    || record.ValidUntil>253402300799L || !Fee(record.Service) || !Fee(record.Energy)
                    || !ids.Add(record.Id)) { skipped++; continue; }
                // Great-circle distance and initial bearing in the device's east/north frame.
                double from=latitude*radians, to=record.Latitude.Value*radians;
                double delta=(record.Longitude.Value-longitude)*radians;
                double e=Math.Cos(to)*Math.Sin(delta);
                double n=Math.Cos(from)*Math.Sin(to)-Math.Sin(from)*Math.Cos(to)*Math.Cos(delta);
                double dot=Math.Sin(from)*Math.Sin(to)+Math.Cos(from)*Math.Cos(to)*Math.Cos(delta);
                double distance=KmPerRadian*Math.Atan2(Math.Sqrt(e*e+n*n),dot);
                if(distance>10) continue;
                double bearing=Math.Atan2(e,n);
                result.Stations.Add(new Station { Id=platform+"/"+record.Id, Name=record.Name,
                    East=distance*Math.Sin(bearing), North=distance*Math.Cos(bearing), Address=record.Address??"地址未提供",
                    Type=record.Type??"类型未知", Hours=record.Hours??"营业时间未知", Operator=record.Operator??"未提供",
                    Parking=record.Parking??"未提供", Offers=new List<Offer> { new Offer { Source=platform, OriginalId=record.Id,
                        PublishedEnergy=record.Energy, Service=record.Service, Updated=record.Updated, ValidUntil=record.ValidUntil } } });
            }
            result.Status=platform+"："+result.Stations.Count+" 站"+(skipped>0?"（忽略 "+skipped+" 条异常记录）":"");
            return result;
        }
    }
}
