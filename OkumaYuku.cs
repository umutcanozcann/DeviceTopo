using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DeviceTopo;

/// <summary>
/// Tanı: verilen sürücülerden AYNI ANDA, Windows önbelleğini atlayarak (FILE_FLAG_NO_BUFFERING) en yüksek hızda okur.
/// Yalnız okur: dosyalar FileAccess.Read ile açılır, hiçbir şey yazılmaz. Önbellek atlandığı için aynı dosya
/// tekrar okunduğunda da veri gerçekten diskten/USB'den gelir (USB bant genişliği yükü).
///   DeviceTopo.exe --oku <saniye> <günlük> <F:\;G:\>
/// </summary>
internal static class OkumaYuku
{
    private const FileOptions NoBuffering = (FileOptions)0x20000000; // FILE_FLAG_NO_BUFFERING
    private const int Blok = 4 * 1024 * 1024;                          // sektör katı

    public static unsafe int Run(int saniye, string gunluk, string kokler)
    {
        var yazLock = new object();
        void Yaz(string s)
        {
            lock (yazLock)
            {
                Console.Out.WriteLine(s);
                File.AppendAllText(gunluk, s + Environment.NewLine, Encoding.UTF8);
            }
        }

        var tr = CultureInfo.GetCultureInfo("tr-TR");
        var kokList = kokler.Split(';', StringSplitOptions.RemoveEmptyEntries);
        var bitis = DateTime.Now.AddSeconds(saniye);
        var sayac = new long[kokList.Length];
        var hatalar = new int[kokList.Length];
        var threads = new List<Thread>();

        for (int i = 0; i < kokList.Length; i++)
        {
            int idx = i;
            string kok = kokList[i];
            var dosyalar = Bul(kok);
            Yaz($"{DateTime.Now:HH:mm:ss} {kok} okunabilir buyuk dosya: {dosyalar.Count}, toplam {dosyalar.Sum(f => f.Length) / 1e9:0.0} GB");
            if (dosyalar.Count == 0) continue;

            var t = new Thread(() =>
            {
                void* mem = NativeMemory.AlignedAlloc(Blok, 4096);
                try
                {
                    var span = new Span<byte>(mem, Blok);
                    while (DateTime.Now < bitis)
                    {
                        foreach (var f in dosyalar)
                        {
                            if (DateTime.Now >= bitis) break;
                            try
                            {
                                using SafeFileHandle h = File.OpenHandle(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, NoBuffering);
                                long off = 0;
                                while (DateTime.Now < bitis)
                                {
                                    int n = RandomAccess.Read(h, span, off);
                                    if (n <= 0) break;
                                    off += n;
                                    Interlocked.Add(ref sayac[idx], n);
                                    if (n < Blok) break;
                                }
                            }
                            catch (Exception ex)
                            {
                                if (Interlocked.Increment(ref hatalar[idx]) <= 3) Yaz($"{DateTime.Now:HH:mm:ss} {kok} okuma hatasi: {ex.Message}");
                            }
                        }
                    }
                }
                finally { NativeMemory.AlignedFree(mem); }
            }) { IsBackground = true, Name = "oku " + kok };
            threads.Add(t);
            t.Start();
        }

        var once = new long[kokList.Length];
        var sw = Stopwatch.StartNew();
        double sonT = 0;
        while (threads.Any(t => t.IsAlive))
        {
            Thread.Sleep(10000);
            double simdiT = sw.Elapsed.TotalSeconds, dt = simdiT - sonT;
            var parcalar = new List<string>();
            for (int i = 0; i < kokList.Length; i++)
            {
                long s = Interlocked.Read(ref sayac[i]);
                parcalar.Add($"{kokList[i]} {(s - once[i]) / 1e6 / dt:0.0} MB/s");
                once[i] = s;
            }
            sonT = simdiT;
            Yaz($"{DateTime.Now:HH:mm:ss} okuma {string.Join(" | ", parcalar)}");
        }
        var ozet = kokList.Select((k, i) => $"{k} toplam {sayac[i] / 1e6:N0} MB ort {sayac[i] / 1e6 / sw.Elapsed.TotalSeconds:0.0} MB/s hata {hatalar[i]}");
        Yaz($"{DateTime.Now:HH:mm:ss} okuma bitti | {string.Join(" | ", ozet)}");
        return 0;
    }

    /// <summary>Kökten en fazla 3 seviye inerek okunabilen (açılabilen) 50 MB üstü dosyalar, büyükten küçüğe.</summary>
    private static List<FileInfo> Bul(string kok)
    {
        var sonuc = new List<FileInfo>();
        var sw = Stopwatch.StartNew();
        var kuyruk = new Queue<(DirectoryInfo D, int Derinlik)>();
        kuyruk.Enqueue((new DirectoryInfo(kok), 0));
        while (kuyruk.Count > 0 && sw.Elapsed.TotalSeconds < 40 && sonuc.Count < 400)
        {
            var (d, der) = kuyruk.Dequeue();
            try
            {
                foreach (var f in d.EnumerateFiles())
                {
                    if (f.Length < 50_000_000) continue;
                    try
                    {
                        using var h = File.OpenHandle(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        sonuc.Add(f);
                    }
                    catch { }
                }
                if (der < 3)
                    foreach (var alt in d.EnumerateDirectories())
                        if ((alt.Attributes & FileAttributes.ReparsePoint) == 0) kuyruk.Enqueue((alt, der + 1));
            }
            catch { }
        }
        return sonuc.OrderByDescending(f => f.Length).ToList();
    }
}
