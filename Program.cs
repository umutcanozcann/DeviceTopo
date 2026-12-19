using System.Text;

namespace DeviceTopo;

internal static class Program
{
    /// <summary>exe'ye gömülü uygulama simgesi; okunamazsa null (Windows varsayılanı kalır).</summary>
    public static Icon? AppIcon { get; } = LoadIcon();

    private static Icon? LoadIcon()
    {
        try { return Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? Application.ExecutablePath); }
        catch { return null; }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        // Doğrulama kipi: DeviceTopo.exe --dump cikti.tsv
        if (args.Length == 2 && args[0] == "--dump") return Dump(args[1]);
        if (args.Length == 2 && args[0] == "--usbdump") return UsbDump(args[1]);
        if (args.Length == 3 && args[0] == "--diskprobe") return DiskProbe(args[1], args[2]);
        if (args.Length == 4 && args[0] == "--teshis") return Teshis.Run(args[1], int.Parse(args[2]), args[3]);
        if (args.Length == 4 && args[0] == "--oku") return OkumaYuku.Run(int.Parse(args[1]), args[2], args[3]);

        ApplicationConfiguration.Initialize();
        if (args.Length == 2 && args[0] == "--usbpng")
        {
            UsbTopoForm.RenderToFile(args[1], 1.25f);
            return 0;
        }
        if (args.Length == 3 && args[0] == "--bildirimtest") return NotifyTest(args[1], args[2]);
        if (args.Length == 3 && args[0] == "--diltest") return LanguageTest(args[1], args[2] == "tray");

        bool usb = args.Length == 1 && args[0] == "--usb";
        bool tray = args.Length == 1 && args[0] == "--tray";
        if (!usb && !tray)
        {
            RunMain();
            return 0;
        }

        // Tepsi uygulaması tek örnek çalışır: ikinci başlatma var olan pencereyi öne getirir.
        using var mutex = new Mutex(true, @"Local\DeviceTopoUSB_tek", out bool first);
        if (!first)
        {
            if (usb && EventWaitHandle.TryOpenExisting(@"Local\DeviceTopoUSB_goster", out var show))
                using (show) show.Set();
            return 0;
        }
        using var goster = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\DeviceTopoUSB_goster");
        using var cik = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\DeviceTopoUSB_cik");
        Application.Run(new TrayApp(usb, goster, cik));
        return 0;
    }

    /// <summary>
    /// Bildirim sınaması: tepsi uygulamasını başlatır, ilk taramadan sonra anahtarında verilen parçalardan
    /// birini içeren takılı aygıtları "yeni takılmış" sayar ve gerçek bildirim yolunu çalıştırır.
    /// Gösterilen başlık/metin dosyaya yazılır.
    /// </summary>
    private static int NotifyTest(string outPath, string filters)
    {
        var parts = filters.Split(';', StringSplitOptions.RemoveEmptyEntries);
        var app = new TrayApp(false, null, null);
        var sb = new StringBuilder();
        app.Bildirildi += (baslik, metin) => sb.AppendLine("BASLIK: " + baslik).AppendLine("METIN:\n" + metin).AppendLine("---");
        var t = new System.Windows.Forms.Timer { Interval = 3000 };
        int step = 0;
        t.Tick += (_, _) =>
        {
            step++;
            if (step == 1)
            {
                sb.AppendLine($"bilinen={app.BilinenAnahtarlar.Count}");
                app.TestBildirimi(k => parts.Any(p => k.Contains(p, StringComparison.OrdinalIgnoreCase)));
            }
            else if (step == 4)
            {
                t.Stop();
                File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
                app.Cik();
            }
        };
        t.Start();
        Application.Run(app);
        return 0;
    }

    /// <summary>
    /// Dil sınaması: ana pencere (ya da tepsi uygulaması + USB penceresi) açılır, dil gerçek yoldan (L.Set) iki kez
    /// değiştirilir; her adımda açık pencerelerin başlığı ve boyutu dosyaya yazılır. Sonunda kullanıcının dil ayarı geri konur.
    /// </summary>
    private static int LanguageTest(string outPath, bool tray)
    {
        string? saved = Ayarlar.Dil;
        bool orig = L.En;
        var sb = new StringBuilder();
        void Log(string step) => sb.AppendLine($"{step} | en={L.En} | " + string.Join(" || ",
            Application.OpenForms.Cast<Form>().Select(f => $"{f.Text} [{f.Bounds.Width}x{f.Bounds.Height}@{f.Bounds.X},{f.Bounds.Y}]")));
        TrayApp? app = tray ? new TrayApp(true, null, null) : null;
        var t = new System.Windows.Forms.Timer { Interval = 3000 };
        int step = 0;
        t.Tick += (_, _) =>
        {
            step++;
            if (step == 1) { Log("1 acilis"); L.Set(!orig); }
            else if (step == 2) { Log("2 degisti"); L.Set(orig); }
            else if (step == 3)
            {
                Log("3 geri");
                t.Stop();
                Ayarlar.Dil = saved;
                File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
                if (app != null) app.Cik();
                else foreach (var f in Application.OpenForms.Cast<Form>().ToList()) f.Close();
            }
        };
        t.Start();
        if (app != null)
        {
            Application.Run(app);
            return 0;
        }
        RunMain();
        return 0;
    }

    /// <summary>Ana pencere; dil değişince aynı yer ve boyutta yeniden açılır.</summary>
    private static void RunMain()
    {
        do
        {
            MainForm.RestartRequested = false;
            var form = new MainForm();
            if (MainForm.RestartBounds is { } b)
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Bounds = b;
                form.WindowState = MainForm.RestartState;
            }
            Application.Run(form);
        } while (MainForm.RestartRequested);
    }

    private static int UsbDump(string path)
    {
        var snap = Topology.Scan();
        long i0 = UsbNative.IoctlCount, o0 = UsbNative.OpenCount;
        var scan = UsbTopology.Scan(snap);
        long i1 = UsbNative.IoctlCount, o1 = UsbNative.OpenCount;
        var scan2 = UsbTopology.Scan(snap);
        long i2 = UsbNative.IoctlCount, o2 = UsbNative.OpenCount;
        int ports = scan.AllPorts.Count(), conn = scan.AllPorts.Count(p => p.Connected);
        string sayac = $"sorgu_ilk_tarama={i1 - i0} tutamac={o1 - o0} | sorgu_sonraki_tarama={i2 - i1} tutamac={o2 - o1} | port={ports} bagli={conn}\n";
        // önbellekten gelen değerler ilk taramayla aynı olmalı
        var a1 = string.Join(";", scan.AllPorts.Select(p => $"{p.Key}|{p.Link}|{p.DriverKey}|{p.CompanionPort}|{p.Protocols}|{p.PortProps}"));
        var a2 = string.Join(";", scan2.AllPorts.Select(p => $"{p.Key}|{p.Link}|{p.DriverKey}|{p.CompanionPort}|{p.Protocols}|{p.PortProps}"));
        sayac += $"onbellek_tutarli={(a1 == a2 ? "EVET" : "HAYIR")}\n";
        var meter = new UsbRateMeter();
        meter.Measure(scan, snap);
        Thread.Sleep(1000);
        var rates = meter.Measure(scan, snap);
        var text = sayac + UsbTopology.Dump(scan, snap) + "\nolculen:\n" +
                   string.Join("\n", rates.Select(r => $"  {r.Key} | {r.Value.Kind} | {r.Value.Text} | {r.Value.Source}"));
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return 0;
    }

    /// <summary>Hız hesabının sınaması: diskId için iki örnek arası okunan/yazılan bayt (yalnız sayaç okur).</summary>
    private static int DiskProbe(string diskId, string seconds)
    {
        var meter = new UsbRateMeter();
        var a = meter.ProbeDisk(diskId);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Thread.Sleep(int.Parse(seconds) * 1000);
        var b = meter.ProbeDisk(diskId);
        double s = sw.Elapsed.TotalSeconds;
        Console.Out.WriteLine(a is null || b is null
            ? "okunamadi"
            : $"okuma_Bps={(b.Value.Read - a.Value.Read) / s:0} yazma_Bps={(b.Value.Written - a.Value.Written) / s:0} sure={s:0.00}");
        return 0;
    }

    private static int Dump(string path)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var snap = Topology.Scan();
        sw.Stop();

        var sb = new StringBuilder();
        sb.AppendLine("Id\tParentId\tName\tClass\tClassGuid\tLocation\tStatus\tProblem");
        foreach (var d in snap)
            sb.AppendLine(string.Join('\t', d.Id, d.ParentId, d.Name, d.Class, d.ClassGuid, d.Location,
                $"0x{d.Status:X8}", d.Problem));
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));

        // Fark algoritmasının sentetik sınaması: son aygıt "çıkarılır", biri "eklenir", biri değişir.
        var old = snap.Take(snap.Count - 1).ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
        old["SENTETIK\\ESKI\\0"] = new DeviceInfo("SENTETIK\\ESKI\\0", snap[0].Id, "eski", null, null, null, 0, 0);
        old[snap[1].Id] = snap[1] with { Problem = 99 };
        var diff = Topology.Diff(old, snap);
        bool ok = diff.Added.Count == 1 && diff.Added[0].Id == snap[^1].Id
                  && diff.Removed.Count == 1 && diff.Removed[0].Id == "SENTETIK\\ESKI\\0"
                  && diff.Changed.Count == 1 && diff.Changed[0].New.Id == snap[1].Id;

        File.WriteAllText(path + ".ozet.txt",
            $"aygit={snap.Count}\ntarama_ms={sw.ElapsedMilliseconds}\nfark_testi={(ok ? "GECTI" : "KALDI")}\n");
        return ok ? 0 : 1;
    }
}
