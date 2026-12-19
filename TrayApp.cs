using Microsoft.Win32;

namespace DeviceTopo;

/// <summary>Kullanıcı ayarları: HKCU\Software\DeviceTopoUSB ve Windows açılışında başlatma (HKCU\...\Run).</summary>
internal static class Ayarlar
{
    private const string Yol = @"Software\DeviceTopoUSB";
    private const string RunYol = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string RunAd = "DeviceTopoUSB";

    private static int Oku(string ad, int varsayilan)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(Yol);
            return k?.GetValue(ad) is int v ? v : varsayilan;
        }
        catch { return varsayilan; }
    }

    private static void Yaz(string ad, int deger)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(Yol);
            k.SetValue(ad, deger, RegistryValueKind.DWord);
        }
        catch { }
    }

    public static bool Bildirim
    {
        get => Oku("Bildirim", 1) != 0;
        set => Yaz("Bildirim", value ? 1 : 0);
    }

    /// <summary>USB ağ bağdaştırıcısı hız ölçümü (sürücüye sorgu). Varsayılan kapalı.</summary>
    public static bool AgHiziOlc
    {
        get => Oku("AgHiziOlc", 0) != 0;
        set => Yaz("AgHiziOlc", value ? 1 : 0);
    }

    /// <summary>HKCU\Software\DeviceTopoUSB var mı (uygulama bu kullanıcıda daha önce ayar yazmış mı).</summary>
    public static bool AnahtarVar
    {
        get
        {
            try { using var k = Registry.CurrentUser.OpenSubKey(Yol); return k != null; }
            catch { return false; }
        }
    }

    /// <summary>Arayüz dili: "tr", "en" ya da null (seçilmemiş: Windows diline göre).</summary>
    public static string? Dil
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(Yol);
                return k?.GetValue("Dil") as string;
            }
            catch { return null; }
        }
        set
        {
            try
            {
                using var k = Registry.CurrentUser.CreateSubKey(Yol);
                if (value is null) k.DeleteValue("Dil", false);
                else k.SetValue("Dil", value, RegistryValueKind.String);
            }
            catch { }
        }
    }

    public static bool ArkaPlanBilgisiGosterildi
    {
        get => Oku("ArkaPlanBilgisi", 0) != 0;
        set => Yaz("ArkaPlanBilgisi", value ? 1 : 0);
    }

    /// <summary>
    /// Görev Yöneticisi › Başlangıç uygulamaları onayı. Bu Windows sürümünde Run girdisi, onay kaydı yoksa
    /// açılışta çalıştırılmıyor (Shell-Core günlüğünde 20.11.2026'da gözlendi). İlk bayt çift = açık, tek = kapalı.
    /// </summary>
    private const string OnayYol = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public static bool OtomatikBaslat
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(RunYol);
                if (k?.GetValue(RunAd) is not string) return false;
                using var o = Registry.CurrentUser.OpenSubKey(OnayYol);
                return o?.GetValue(RunAd) is byte[] { Length: > 0 } b && (b[0] & 1) == 0;
            }
            catch { return false; }
        }
        set
        {
            try
            {
                using var k = Registry.CurrentUser.CreateSubKey(RunYol);
                using var o = Registry.CurrentUser.CreateSubKey(OnayYol);
                if (value)
                {
                    k.SetValue(RunAd, $"\"{Environment.ProcessPath}\" --tray");
                    var onay = new byte[12];
                    onay[0] = 2;
                    o.SetValue(RunAd, onay, RegistryValueKind.Binary);
                }
                else
                {
                    k.DeleteValue(RunAd, false);
                    o.DeleteValue(RunAd, false);
                }
            }
            catch { }
        }
    }
}

/// <summary>
/// Sistem tepsisi uygulaması: USB takılınca Windows bildirimi gösterir (USB 2 / USB 3, hız, yer, uyarı).
/// Pencere kapatılınca tepside çalışmayı sürdürür; çıkış tepsi menüsünden.
/// </summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly NotifyIcon _icon = new();
    private readonly UsbWatcher _watcher;
    private readonly Control _invoker = new();
    private readonly EventWaitHandle? _goster, _cik;
    private readonly Thread? _dinleyici;
    private UsbTopoForm? _form;
    private string? _sonAnahtar;
    private volatile bool _bitiyor;
    private bool _dilDegisiyor;

    public TrayApp(bool pencereyiAc, EventWaitHandle? goster, EventWaitHandle? cik)
    {
        _invoker.CreateControl();
        _goster = goster;
        _cik = cik;

        _icon.Icon = TrayIcon();
        MenuyuKur();
        L.Changed += DilDegisti;
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) PencereyiGoster(null); };
        _icon.BalloonTipClicked += (_, _) => PencereyiGoster(_sonAnahtar);
        _icon.Visible = true;

        _watcher = new UsbWatcher();
        _watcher.Arrived += Bildir;

        if (_goster != null && _cik != null)
        {
            _dinleyici = new Thread(Dinle) { IsBackground = true, Name = "DeviceTopoUSB sinyal" };
            _dinleyici.Start();
        }

        if (pencereyiAc) PencereyiGoster(null);
    }

    private void MenuyuKur()
    {
        _icon.Text = L.T("DeviceTopo USB — USB takılınca bildirir", "DeviceTopo USB — notifies when USB is plugged in");
        var bildirim = new ToolStripMenuItem(L.T("USB takılınca bildir", "Notify when USB is plugged in")) { CheckOnClick = true };
        var otomatik = new ToolStripMenuItem(L.T("Windows açılışında başlat", "Start with Windows")) { CheckOnClick = true };
        var menu = new ContextMenuStrip();
        var ac = new ToolStripMenuItem(L.T("USB topolojisini aç", "Open USB topology"), null, (_, _) => PencereyiGoster(null)) { Font = new Font(SystemFonts.MenuFont ?? Control.DefaultFont, FontStyle.Bold) };
        menu.Items.Add(ac);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(bildirim);
        menu.Items.Add(otomatik);
        menu.Items.Add(L.Menu());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("Çıkış", "Exit"), null, (_, _) => Cik());
        menu.Opening += (_, _) =>
        {
            bildirim.Checked = Ayarlar.Bildirim;
            otomatik.Checked = Ayarlar.OtomatikBaslat;
        };
        bildirim.CheckedChanged += (_, _) => Ayarlar.Bildirim = bildirim.Checked;
        otomatik.CheckedChanged += (_, _) => Ayarlar.OtomatikBaslat = otomatik.Checked;
        var eski = _icon.ContextMenuStrip;
        _icon.ContextMenuStrip = menu;
        eski?.Dispose();
    }

    /// <summary>Dil değişince tepsi menüsü yeniden kurulur; açık pencere aynı yer ve boyutta yeni dille yeniden açılır.</summary>
    private void DilDegisti() => _invoker.BeginInvoke(() =>
    {
        if (_bitiyor) return;
        MenuyuKur();
        if (_form is not { IsDisposed: false } eski) return;
        var bounds = eski.WindowState == FormWindowState.Normal ? eski.Bounds : eski.RestoreBounds;
        var state = eski.WindowState == FormWindowState.Minimized ? FormWindowState.Normal : eski.WindowState;
        _dilDegisiyor = true;
        eski.Close();
        _dilDegisiyor = false;
        _form = null;
        PencereyiGoster(null, bounds, state);
    });

    private static Icon TrayIcon()
    {
        try
        {
            var path = Environment.ProcessPath;
            if (path != null && Icon.ExtractIcon(path, 0, SystemInformation.SmallIconSize.Width) is { } ic) return ic;
        }
        catch { }
        return Program.AppIcon ?? SystemIcons.Application;
    }

    /// <summary>İkinci örnek "göster" ya da kurulum/kaldırma "çık" sinyali gönderir.</summary>
    private void Dinle()
    {
        var h = new WaitHandle[] { _goster!, _cik! };
        while (!_bitiyor)
        {
            int i = WaitHandle.WaitAny(h, 1000);
            if (_bitiyor || i == WaitHandle.WaitTimeout) continue;
            try
            {
                if (i == 0) _invoker.BeginInvoke(() => PencereyiGoster(null));
                else _invoker.BeginInvoke(Cik);
            }
            catch { }
        }
    }

    public void PencereyiGoster(string? secilecek) => PencereyiGoster(secilecek, null, FormWindowState.Normal);

    private void PencereyiGoster(string? secilecek, Rectangle? bounds, FormWindowState state)
    {
        if (_form is null || _form.IsDisposed)
        {
            _form = new UsbTopoForm();
            if (bounds is { } b)
            {
                _form.StartPosition = FormStartPosition.Manual;
                _form.Bounds = b;
                _form.WindowState = state;
            }
            _form.FormClosed += (_, _) =>
            {
                if (_bitiyor || _dilDegisiyor || Ayarlar.ArkaPlanBilgisiGosterildi) return;
                Ayarlar.ArkaPlanBilgisiGosterildi = true;
                _icon.ShowBalloonTip(5000, L.T("DeviceTopo USB arka planda çalışıyor", "DeviceTopo USB is running in the background"),
                    L.T("Takılan USB aygıtları bildirilecek. Pencereyi açmak için tepsi simgesine tıklayın; çıkmak için sağ tıklayıp Çıkış'ı seçin.",
                        "Plugged-in USB devices will be reported. Click the tray icon to open the window; right-click and choose Exit to quit."),
                    ToolTipIcon.Info);
                _sonAnahtar = null;
            };
            _form.Show();
        }
        else
        {
            if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
            _form.Show();
            _form.Activate();
        }
        if (secilecek != null) _form.SelectWhenReady(secilecek);
    }

    private void Bildir(List<UsbArrival> yeni)
    {
        if (!Ayarlar.Bildirim || yeni.Count == 0) return;
        var (baslik, metin, uyari) = Bicimle(yeni);
        _sonAnahtar = yeni[0].Key;
        _icon.ShowBalloonTip(8000, baslik, metin, uyari ? ToolTipIcon.Warning : ToolTipIcon.Info);
        Bildirildi?.Invoke(baslik, metin);
    }

    /// <summary>Gösterilen her bildirim (sınama için).</summary>
    public event Action<string, string>? Bildirildi;

    /// <summary>Windows bildirimi: başlık en çok 63, metin en çok 255 karakter.</summary>
    public static (string Baslik, string Metin, bool Uyari) Bicimle(List<UsbArrival> yeni)
    {
        bool uyari = yeni.Any(a => a.Warning != null);
        string baslik, metin;
        if (yeni.Count == 1)
        {
            var a = yeni[0];
            baslik = $"{UsbTopology.GenerationText(a.Link)} · {a.Name}";
            var satirlar = new List<string>
            {
                (a.IsHub ? L.T($"{a.HubPorts} portlu hub takıldı · ", $"{a.HubPorts}-port hub plugged in · ") : L.T("Bağlantı: ", "Link: ")) + a.ModeText,
                a.Where,
            };
            if (a.Warning != null) satirlar.Add("⚠ " + a.Warning);
            metin = string.Join("\n", satirlar);
        }
        else
        {
            baslik = L.T($"{yeni.Count} USB aygıtı takıldı", $"{yeni.Count} USB devices plugged in");
            var satirlar = yeni.Take(4).Select(a =>
                $"{(a.Warning != null ? "⚠ " : "")}{UsbTopology.GenerationText(a.Link)} · {Kes(a.Name, 30)}{(a.IsHub ? " (hub)" : "")}").ToList();
            if (yeni.Count > 4) satirlar.Add(L.T($"+{yeni.Count - 4} aygıt daha", $"+{yeni.Count - 4} more"));
            if (uyari) satirlar.Add(L.T("⚠ Düşük hızda çalışan var — ayrıntı için tıklayın.", "⚠ Some run below their speed — click for details."));
            metin = string.Join("\n", satirlar);
        }
        return (Kes(baslik, 63), Kes(metin, 255), uyari);
    }

    private static string Kes(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";

    /// <summary>Sınama: şu an takılı aygıtlardan verilenleri yeni takılmış sayar (gerçek bildirim yolu).</summary>
    public void TestBildirimi(Func<string, bool> secim) =>
        _watcher.ForgetForTest(_watcher.KnownKeys.Where(secim).ToList());

    public IReadOnlyCollection<string> BilinenAnahtarlar => _watcher.KnownKeys;

    public void Cik()
    {
        if (_bitiyor) return;
        _bitiyor = true;
        L.Changed -= DilDegisti;
        _icon.Visible = false;
        _watcher.Dispose();
        if (_form is { IsDisposed: false }) _form.Close();
        _icon.Dispose();
        ExitThread();
    }
}
