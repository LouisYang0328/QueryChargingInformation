using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace NearCharge
{
    internal sealed class ConnectorIconHints
    {
        private const int MaxRecords=512;
        private static readonly TimeSpan MaxAge=TimeSpan.FromDays(7);
        private readonly string path;
        private readonly string lockName;
        private readonly Dictionary<string,Hint> known;

        private sealed class Hint
        {
            internal bool Fast;
            internal int Total;
            internal DateTime VerifiedUtc;
        }

        internal ConnectorIconHints(string path) {
            this.path=Path.GetFullPath(path);
            lockName=@"Local\NearCharge.ConnectorTypes."+Digest(this.path.ToUpperInvariant());
            known=Load(DateTime.UtcNow);
        }

        internal void Apply(bool minimized,IEnumerable<WechatComparisonRow> rows) {
            var now=DateTime.UtcNow;
            var changes=new Dictionary<string,Hint>();
            foreach(var row in rows) {
                var name=WechatPrices.Clean(row.Station);
                if(name.Length==0) continue;
                var key=Digest(row.Platform+"\n"+WechatPrices.Clean(row.City)+"\n"+name);
                known.TryGetValue(key,out var hint);
                if(!minimized && (row.Fast!=null || row.Slow!=null)) {
                    // Persist only a verified single group. Mixed stations can expose
                    // two groups of the same capacity, which cannot be inferred by count.
                    if(row.PortGroups!=1 || row.Unspecified!=null || row.Fast!=null && row.Slow!=null) {
                        if(known.Remove(key)) changes[key]=null;
                        continue;
                    }
                    bool fast=row.Fast!=null;
                    int total=(row.Fast??row.Slow).Total;
                    if(hint==null || hint.Total!=total || hint.Fast!=fast || now-hint.VerifiedUtc>=TimeSpan.FromDays(1)) {
                        hint=new Hint { Fast=fast,Total=total,VerifiedUtc=now };
                        known[key]=changes[key]=hint;
                    }
                    continue;
                }
                if(row.PortGroups!=1 || row.Fast!=null || row.Slow!=null || row.Unspecified==null || hint==null ||
                    hint.Total!=row.Unspecified.Total || now-hint.VerifiedUtc>=MaxAge) continue;
                if(hint.Fast) row.Fast=row.Unspecified;
                else row.Slow=row.Unspecified;
                row.Unspecified=null;
                row.ChargeType=hint.Fast?"快充":"慢充";
            }
            if(changes.Count>0) Save(changes,now);
        }

        private Dictionary<string,Hint> Load(DateTime now) {
            var result=new Dictionary<string,Hint>(StringComparer.Ordinal);
            try {
                foreach(var line in File.ReadLines(path).Take(MaxRecords)) {
                    var fields=line.Split('\t');
                    if(fields.Length!=4 || fields[0].Length!=64 || !fields[0].All(Uri.IsHexDigit) ||
                        !int.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out int total) ||
                        total<1 || total>999 || (fields[2]!="F" && fields[2]!="S") ||
                        !long.TryParse(fields[3],NumberStyles.None,CultureInfo.InvariantCulture,out long ticks) ||
                        ticks<=now.Subtract(MaxAge).Ticks || ticks>now.Ticks) continue;
                    result[fields[0]]=new Hint { Total=total,Fast=fields[2]=="F",
                        VerifiedUtc=new DateTime(ticks,DateTimeKind.Utc) };
                }
            } catch(IOException) { }
            catch(UnauthorizedAccessException) { }
            return result;
        }

        private void Save(Dictionary<string,Hint> changes,DateTime now) {
            var temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                using(var mutex=new Mutex(false,lockName)) {
                    try { if(!mutex.WaitOne(100)) return; }
                    catch(AbandonedMutexException) { }
                    try {
                        var saved=Load(DateTime.UtcNow);
                        foreach(var change in changes) {
                            if(saved.TryGetValue(change.Key,out var newer) && newer.VerifiedUtc>now) continue;
                            if(change.Value==null) saved.Remove(change.Key);
                            else saved[change.Key]=change.Value;
                        }
                        var records=saved.OrderByDescending(pair=>pair.Value.VerifiedUtc).Take(MaxRecords);
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        File.WriteAllLines(temporary,records.Select(pair=>string.Join("\t",pair.Key,
                            pair.Value.Total.ToString(CultureInfo.InvariantCulture),pair.Value.Fast?"F":"S",
                            pair.Value.VerifiedUtc.Ticks.ToString(CultureInfo.InvariantCulture))));
                        if(File.Exists(path)) File.Replace(temporary,path,null);
                        else File.Move(temporary,path);
                    } finally { mutex.ReleaseMutex(); }
                }
            } catch(IOException) { }
            catch(UnauthorizedAccessException) { }
            finally {
                try { File.Delete(temporary); }
                catch(IOException) { }
                catch(UnauthorizedAccessException) { }
            }
            if(known.Count>MaxRecords) {
                foreach(var key in known.OrderByDescending(pair=>pair.Value.VerifiedUtc).Skip(MaxRecords)
                    .Select(pair=>pair.Key).ToArray()) known.Remove(key);
            }
        }

        private static string Digest(string value) {
            using(var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","");
        }
    }
}
