using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Text;

namespace DeviceTopo;

/// <summary>
/// Tanı kipi: DeviceTopo'nun yaptığı çağrı türlerinden YALNIZ birini döngüde çalıştırır, her çağrıyı
/// saat + süre (ms) ile günlüğe yazar. Wi-Fi erişim noktası kopmalarında hangi çağrının tetiklediğini
/// ayırmak için (OfflineAP bildirimi, 06.12.2026).
///   DeviceTopo.exe --teshis <kip> <saniye> <günlük.csv>
///   kip: pnp   = aygıt özelliği okuma (Topology.Scan; cfgmgr32, sürücüye gitmez)
///        hub   = hub sorguları, önbelleksiz (1.1.0'daki gibi her port için EX, EX_V2, konnektör, sürücü anahtarı)
///        ag    = ağ bağdaştırıcısı istatistiği (1.1.0'daki gibi: tüm bağdaştırıcı listesi + USB Wi-Fi kartı
///                ve Wi-Fi Direct sanal bağdaştırıcılarının GetIPStatistics'i; sürücüye OID sorgusu)
///        agliste = yalnız bağdaştırıcı listesi (GetAllNetworkInterfaces), istatistik yok
///        disk  = IOCTL_DISK_PERFORMANCE (USB diskler)
/// </summary>
internal static class Teshis
{
    public static int Run(string kip, int saniye, string gunluk)
    {
        var sb = new StringBuilder("saat;kip;cagri;hedef;ms;sonuc\n");
        var sure = new Dictionary<string, List<double>>();
        void Kaydet(string cagri, string hedef, double ms, string sonuc)
        {
            sb.Append($"{DateTime.Now:HH:mm:ss.fff};{kip};{cagri};{hedef};{ms.ToString("0.000", CultureInfo.InvariantCulture)};{sonuc}\n");
            string k = cagri + " | " + hedef;
            if (!sure.TryGetValue(k, out var l)) sure[k] = l = new List<double>();
            l.Add(ms);
        }
        double Olc(Action a)
        {
            var sw = Stopwatch.StartNew();
            a();
            return sw.Elapsed.TotalMilliseconds;
        }

        var bitis = DateTime.Now.AddSeconds(saniye);
        var snap = Topology.Scan();
        int tur = 0;
        while (DateTime.Now < bitis)
        {
            tur++;
            switch (kip)
            {
                case "pnp":
                    Kaydet("Topology.Scan", "tüm aygıtlar", Olc(() => snap = Topology.Scan()), "ok");
                    Thread.Sleep(1000);
                    break;

                case "hub":
                    UsbTopology.ClearCache();
                    long q0 = UsbNative.IoctlCount;
                    UsbScan? s = null;
                    double ms = Olc(() => s = UsbTopology.Scan(snap));
                    Kaydet("UsbTopology.Scan", $"{s!.Hubs.Count} hub", ms, $"{UsbNative.IoctlCount - q0} sorgu");
                    Thread.Sleep(1000);
                    break;

                case "ag":
                case "agliste":
                    Dictionary<string, NetworkInterface> nics = new();
                    Kaydet("GetAllNetworkInterfaces", "tümü", Olc(() =>
                    {
                        foreach (var n in NetworkInterface.GetAllNetworkInterfaces()) nics[n.Id] = n;
                    }), $"{nics.Count} bağdaştırıcı");
                    if (kip == "ag")
                    {
                        foreach (var n in nics.Values.Where(n => n.Description.Contains("8812BU") || n.Description.Contains("Wi-Fi Direct")))
                        {
                            string sonuc = "ok";
                            double m = Olc(() =>
                            {
                                try { var st = n.GetIPStatistics(); sonuc = $"rx={st.BytesReceived} tx={st.BytesSent}"; }
                                catch (Exception ex) { sonuc = "hata: " + ex.Message; }
                            });
                            Kaydet("GetIPStatistics", n.Description, m, sonuc);
                        }
                    }
                    Thread.Sleep(1000);
                    break;

                case "disk":
                    var meter = new UsbRateMeter();
                    var sc = UsbTopology.Scan(snap);
                    Kaydet("UsbRateMeter.Measure(disk)", "USB diskler", Olc(() => meter.Measure(sc, snap)), "ok");
                    Thread.Sleep(1000);
                    break;

                default:
                    File.WriteAllText(gunluk, "bilinmeyen kip: " + kip, Encoding.UTF8);
                    return 2;
            }
        }

        var ozet = new StringBuilder($"# kip={kip} sure={saniye}s tur={tur}\n# cagri | hedef ; adet ; ort_ms ; en_cok_ms\n");
        foreach (var (k, l) in sure.OrderByDescending(kv => kv.Value.Max()))
            ozet.Append($"# {k} ; {l.Count} ; {l.Average().ToString("0.0", CultureInfo.InvariantCulture)} ; {l.Max().ToString("0.0", CultureInfo.InvariantCulture)}\n");
        File.WriteAllText(gunluk, ozet.ToString() + sb, new UTF8Encoding(false));
        return 0;
    }
}
