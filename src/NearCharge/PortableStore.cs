using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;

namespace NearCharge
{
    public sealed class Preferences { public int Radius = 5; }

    public sealed class PortableStore
    {
        private readonly string root;
        private string Config { get { return Path.Combine(root, "data", "preferences.json"); } }
        private string Cache { get { return Path.Combine(root, "cache", "demo-v2.json"); } }
        private string Log { get { return Path.Combine(root, "logs", "diagnostics.log"); } }
        public string Warning { get; private set; }
        public PortableStore(string root) { this.root=root; }

        public void Init() {
            try {
                foreach (var directory in new[] { "data", "cache", "logs" }) {
                    var path = Directory.CreateDirectory(Path.Combine(root, directory)).FullName;
                    using (new FileStream(Path.Combine(path, Guid.NewGuid().ToString("N") + ".tmp"),
                        FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                }
            } catch (Exception) { WriteWarning(); }
        }
        private void WriteWarning() { Warning = "本地文件读写受限，请将程序移至可写目录。当前可临时查询。"; }
        private T Read<T>(string path) where T : class {
            if (!File.Exists(path)) return null;
            try {
                using (var stream = File.OpenRead(path)) {
                    if (stream.Length > 1024 * 1024) throw new InvalidDataException();
                    return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
                }
            } catch (Exception) { Warning="本地文件无法读取，可在设置中清除并重置。"; return null; }
        }
        private void Save<T>(string path, T value) {
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value);
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp,path);
            } catch (Exception) { WriteWarning(); }
            finally { try { File.Delete(temp); } catch (IOException) {} catch (UnauthorizedAccessException) {} }
        }
        public int ReadRadius() {
            var prefs=Read<Preferences>(Config);
            return prefs != null && new[]{1,3,5,10}.Contains(prefs.Radius) ? prefs.Radius : 5;
        }
        public void SaveRadius(int radius) { Save(Config, new Preferences { Radius=radius }); }
        public void SaveCache(Snapshot snap) { Save(Cache,snap); }
        public Snapshot ReadCache(long now) {
            var snap=Read<Snapshot>(Cache);
            if (snap == null) return null;
            if (snap.Fetched > now || snap.Fetched <= now-86400 || snap.Schema != 1) {
                try { File.Delete(Cache); } catch (Exception) { WriteWarning(); }
                return null;
            }
            if (snap.Stations == null || !snap.Stations.All(s => s != null && !string.IsNullOrWhiteSpace(s.Id)
                && !string.IsNullOrWhiteSpace(s.Name) && s.Distance <= 100 && s.Offers != null && s.Offers.Count > 0
                && s.Offers.All(o => o != null && (o.Source==Catalog.Star || o.Source==Catalog.Cloud || o.Source==Catalog.Orange)
                    && o.Updated > 0 && o.Updated <= snap.Fetched
                    && new[]{o.DayEnergy,o.NightEnergy,o.Service}.All(v => !v.HasValue || (v >= 0 && v < 1000))))){
                Warning="缓存内容异常，已忽略。"; return null;
            }
            return snap;
        }
        // Only fixed event names from the application are written.
        public void Record(string eventName) {
            try {
                if (File.Exists(Log) && new FileInfo(Log).Length > 65536) File.WriteAllText(Log, "");
                File.AppendAllText(Log, DateTime.UtcNow.ToString("u") + " " + eventName + Environment.NewLine);
            } catch (Exception) { WriteWarning(); }
        }
        public bool Clear() {
            bool ok=true;
            foreach (var file in new[]{Config,Cache,Path.Combine(root,"cache","demo-v1.json"),Log}) {
                try { if (File.Exists(file)) File.Delete(file); }
                catch (Exception) { ok=false; WriteWarning(); }
            }
            if (ok) Warning=null;
            return ok;
        }
    }
}
