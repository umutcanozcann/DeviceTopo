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
    private readonly ToolStripMenuItem _bildirim = new("USB takılınca bildir") { CheckOnClick = true };
    private readonly ToolStripMenuItem _otomatik = new("Windows açılışında başlat") { CheckOnClick = true };
    private readonly EventWaitHandle? _goster, _cik;
    private readonly Thread? _dinleyici;
    private UsbTopoForm? _form;
    private string? _sonAnahtar;
    private volatile bool _bitiyor;

    public TrayApp(bool pencereyiAc, EventWaitHandle? goster, EventWaitHandle? cik)
    {
        _invoker.CreateControl();
        _goster = goster;
        _cik = cik;

        _icon.Icon = TrayIcon();
        _icon.Text = "DeviceTopo USB — USB takılınca bildirir";
        var menu = new ContextMenuStrip();
        var ac = new ToolStripMenuItem("USB topolojisini aç", null, (_, _) => PencereyiGoster(null)) { Font = new Font(SystemFonts.MenuFont ?? Control.DefaultFont, FontStyle.Bold) };
        menu.Items.Add(ac);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_bildirim);
        menu.Items.Add(_otomatik);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Çıkış", null, (_, _) => Cik());
        menu.Opening += (_, _) =>
        {
            _bildirim.Checked = Ayarlar.Bildirim;
            _otomatik.Checked = Ayarlar.OtomatikBaslat;
        };
        _bildirim.CheckedChanged += (_, _) => Ayarlar.Bildirim = _bildirim.Checked;
        _otomatik.CheckedChanged += (_, _) => Ayarlar.OtomatikBaslat = _otomatik.Checked;
        _icon.ContextMenuStrip = menu;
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

    public void PencereyiGoster(string? secilecek)
    {
        if (_form is null || _form.IsDisposed)
        {
            _form = new UsbTopoForm();
            _form.FormClosed += (_, _) =>
            {
                if (_bitiyor || Ayarlar.ArkaPlanBilgisiGosterildi) return;
                Ayarlar.ArkaPlanBilgisiGosterildi = true;
                _icon.ShowBalloonTip(5000, "DeviceTopo USB arka planda çalışıyor",
                    "Takılan USB aygıtları bildirilecek. Pencereyi açmak için tepsi simgesine tıklayın; çıkmak için sağ tıklayıp Çıkış'ı seçin.",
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
                (a.IsHub ? $"{a.HubPorts} portlu hub takıldı · " : "Bağlantı: ") + a.ModeText,
                a.Where,
            };
            if (a.Warning != null) satirlar.Add("⚠ " + a.Warning);
            metin = string.Join("\n", satirlar);
        }
        else
        {
            baslik = $"{yeni.Count} USB aygıtı takıldı";
            var satirlar = yeni.Take(4).Select(a =>
                $"{(a.Warning != null ? "⚠ " : "")}{UsbTopology.GenerationText(a.Link)} · {Kes(a.Name, 30)}{(a.IsHub ? " (hub)" : "")}").ToList();
            if (yeni.Count > 4) satirlar.Add($"+{yeni.Count - 4} aygıt daha");
            if (uyari) satirlar.Add("⚠ Düşük hızda çalışan var — ayrıntı için tıklayın.");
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
        _icon.Visible = false;
        _watcher.Dispose();
        if (_form is { IsDisposed: false }) _form.Close();
        _icon.Dispose();
        ExitThread();
    }
}
