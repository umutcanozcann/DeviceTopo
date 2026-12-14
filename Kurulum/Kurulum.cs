// DeviceTopo USB kurulum programı.
// .NET Framework 4.x (Windows 10/11 ile gelir) için C# 5; Windows'taki csc.exe ile derlenir (kurulum_olustur.ps1).
// İçine gömülü DeviceTopo.exe (bağımsız, .NET kurulumu gerektirmez) kullanıcı klasörüne kurulur; yönetici yetkisi istemez.
//
// Kullanım:
//   DeviceTopoUSB_Kurulum.exe                  arayüzle kur / güncelle
//   DeviceTopoUSB_Kurulum.exe /S [/D=klasör]   sessiz kur
//   Kaldir.exe /uninstall [/S]                 kaldır (Ayarlar > Uygulamalar da bunu çağırır)

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("DeviceTopo USB Kurulumu")]
[assembly: AssemblyDescription("DeviceTopo USB Kurulumu")]
[assembly: AssemblyProduct("DeviceTopo USB")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]
[assembly: AssemblyInformationalVersion("1.2.0")]

namespace DeviceTopoKurulum
{
    internal static class Sabit
    {
        public const string Ad = "DeviceTopo USB";
        public const string Surum = "1.2.0";
        public const string Exe = "DeviceTopo.exe";
        public const string Kaldirici = "Kaldir.exe";
        public const string Arguman = "--usb";
        public const string Aciklama = "USB hub ve aygıtlarının canlı topolojisi";
        public const string RegYol = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DeviceTopoUSB";
        public const string RunYol = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string RunAd = "DeviceTopoUSB";          // uygulamadaki Ayarlar.RunAd ile aynı
        public const string AyarYol = @"Software\DeviceTopoUSB"; // uygulamanın kullanıcı ayarları
        public const string OnayYol = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        public static string VarsayilanKlasor
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Ad); }
        }

        public static string MasaustuKisayol
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Ad + ".lnk"); }
        }

        public static string BaslatKisayol
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Ad + ".lnk"); }
        }
    }

    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static int Main(string[] args)
        {
            bool sessiz = false, kaldir = false;
            string klasor = null, kaldirKlasor = null;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a.Equals("/S", StringComparison.OrdinalIgnoreCase)) sessiz = true;
                else if (a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase)) kaldir = true;
                else if (a.StartsWith("/D=", StringComparison.OrdinalIgnoreCase)) klasor = a.Substring(3).Trim('"');
                else if (a.Equals("/kaldir2", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) kaldirKlasor = args[++i];
            }

            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            try
            {
                if (kaldirKlasor != null) return Islem.Kaldir(kaldirKlasor, sessiz) ? 0 : 1;
                if (kaldir) return Islem.KaldiriciyiTasiVeCalistir(sessiz);
                if (sessiz)
                {
                    Islem.Kur(klasor ?? Islem.KuruluKlasor() ?? Sabit.VarsayilanKlasor, true, true, true, null, true);
                    return 0;
                }
                Application.Run(new KurulumFormu());
                return 0;
            }
            catch (Exception ex)
            {
                if (!sessiz) MessageBox.Show(ex.Message, Sabit.Ad + " Kurulumu", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 2;
            }
        }
    }

    internal static class Islem
    {
        public static string KuruluKlasor()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(Sabit.RegYol))
                return k == null ? null : k.GetValue("InstallLocation") as string;
        }

        public static string KuruluSurum()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(Sabit.RegYol))
                return k == null ? null : k.GetValue("DisplayVersion") as string;
        }

        /// <summary>Klasördeki DeviceTopo.exe çalışıyorsa kapatır. sor=true ise önce kullanıcıya sorar.</summary>
        private static bool CalisaniKapat(string klasor, bool sor, IWin32Window sahip)
        {
            string hedef = Path.GetFullPath(Path.Combine(klasor, Sabit.Exe));
            var acik = Bul(hedef);
            if (acik.Count == 0) return true;
            if (sor && MessageBox.Show(sahip, Sabit.Ad + " şu an açık (sistem tepsisinde de olabilir). Devam etmek için kapatılsın mı?", Sabit.Ad,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return false;

            // Tepsi uygulamasına düzgün kapanma sinyali (tepsi simgesi geride kalmasın)
            EventWaitHandle cik;
            if (EventWaitHandle.TryOpenExisting(@"Local\DeviceTopoUSB_cik", out cik))
            {
                using (cik) cik.Set();
                foreach (var p in acik)
                {
                    try { p.WaitForExit(4000); } catch { }
                }
            }
            foreach (var p in Bul(hedef))
            {
                try
                {
                    p.CloseMainWindow();
                    if (!p.WaitForExit(3000)) { p.Kill(); p.WaitForExit(5000); }
                }
                catch { }
            }
            return true;
        }

        private static List<Process> Bul(string hedef)
        {
            var acik = new List<Process>();
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Sabit.Exe)))
            {
                try
                {
                    if (string.Equals(Path.GetFullPath(p.MainModule.FileName), hedef, StringComparison.OrdinalIgnoreCase)) acik.Add(p);
                }
                catch { }
            }
            return acik;
        }

        /// <summary>Windows açılışında tepside başlatma: HKCU\...\Run\DeviceTopoUSB = "exe" --tray</summary>
        public static void OtomatikBaslat(string exe, bool ac)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(Sabit.RunYol))
            using (var o = Registry.CurrentUser.CreateSubKey(Sabit.OnayYol))
            {
                if (ac)
                {
                    k.SetValue(Sabit.RunAd, "\"" + exe + "\" --tray");
                    // Başlangıç uygulamaları onayı (Görev Yöneticisi'nde "Etkin"): bu kayıt yoksa Windows girdiyi atlıyor.
                    var onay = new byte[12];
                    onay[0] = 2;
                    o.SetValue(Sabit.RunAd, onay, RegistryValueKind.Binary);
                }
                else
                {
                    k.DeleteValue(Sabit.RunAd, false);
                    o.DeleteValue(Sabit.RunAd, false);
                }
            }
        }

        public static void Kur(string klasor, bool masaustu, bool baslat, bool otomatik, IWin32Window sahip, bool sessiz)
        {
            klasor = Path.GetFullPath(klasor);
            if (!CalisaniKapat(klasor, !sessiz, sahip)) throw new OperationCanceledException("Kurulum iptal edildi: uygulama açık.");
            Directory.CreateDirectory(klasor);

            string exe = Path.Combine(klasor, Sabit.Exe);
            string gecici = exe + ".yeni";
            using (var kaynak = Assembly.GetExecutingAssembly().GetManifestResourceStream(Sabit.Exe))
            {
                if (kaynak == null) throw new InvalidOperationException("Kurulum paketi bozuk: gömülü uygulama bulunamadı.");
                using (var hedef = File.Create(gecici)) kaynak.CopyTo(hedef);
            }
            if (File.Exists(exe)) File.Delete(exe);
            File.Move(gecici, exe);

            string ben = Assembly.GetExecutingAssembly().Location;
            string kaldirici = Path.Combine(klasor, Sabit.Kaldirici);
            if (!string.Equals(Path.GetFullPath(ben), Path.GetFullPath(kaldirici), StringComparison.OrdinalIgnoreCase))
                File.Copy(ben, kaldirici, true);

            var kisayollar = new List<string>();
            if (masaustu) { Kisayol.Olustur(Sabit.MasaustuKisayol, exe, klasor); kisayollar.Add(Sabit.MasaustuKisayol); }
            if (baslat) { Kisayol.Olustur(Sabit.BaslatKisayol, exe, klasor); kisayollar.Add(Sabit.BaslatKisayol); }

            long kb = (new FileInfo(exe).Length + new FileInfo(kaldirici).Length) / 1024;
            using (var k = Registry.CurrentUser.CreateSubKey(Sabit.RegYol))
            {
                k.SetValue("DisplayName", Sabit.Ad);
                k.SetValue("DisplayVersion", Sabit.Surum);
                k.SetValue("Publisher", "DeviceTopo");
                k.SetValue("DisplayIcon", exe + ",0");
                k.SetValue("InstallLocation", klasor);
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                k.SetValue("UninstallString", "\"" + kaldirici + "\" /uninstall");
                k.SetValue("QuietUninstallString", "\"" + kaldirici + "\" /uninstall /S");
                k.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, kb), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("Kisayollar", string.Join("|", kisayollar.ToArray()));
            }
            OtomatikBaslat(exe, otomatik);
        }

        /// <summary>Kurulu klasördeki Kaldir.exe kendini silemeyeceği için geçici bir kopyasını çalıştırır.</summary>
        public static int KaldiriciyiTasiVeCalistir(bool sessiz)
        {
            string klasor = KuruluKlasor();
            if (klasor == null)
            {
                string ben = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                if (File.Exists(Path.Combine(ben, Sabit.Exe))) klasor = ben;
            }
            if (klasor == null)
            {
                if (!sessiz) MessageBox.Show(Sabit.Ad + " kurulu görünmüyor.", Sabit.Ad, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 1;
            }
            string gecici = Path.Combine(Path.GetTempPath(), "DeviceTopoUSB_kaldir_" + Guid.NewGuid().ToString("N") + ".exe");
            File.Copy(Assembly.GetExecutingAssembly().Location, gecici, true);
            var psi = new ProcessStartInfo(gecici, "/kaldir2 \"" + klasor + "\"" + (sessiz ? " /S" : "")) { UseShellExecute = false };
            using (var p = Process.Start(psi))
            {
                if (sessiz) { p.WaitForExit(); return p.ExitCode; }
            }
            return 0;
        }

        public static bool Kaldir(string klasor, bool sessiz)
        {
            const string baslik = "DeviceTopo USB Kaldırma";
            if (!sessiz && MessageBox.Show(Sabit.Ad + " bu bilgisayardan kaldırılsın mı?\n\n" + klasor, baslik,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                KendiniSil();
                return false;
            }

            var hatalar = new List<string>();
            if (!CalisaniKapat(klasor, !sessiz, null))
            {
                KendiniSil();
                return false;
            }

            string kayitliKisayollar = null;
            using (var k = Registry.CurrentUser.OpenSubKey(Sabit.RegYol))
                if (k != null) kayitliKisayollar = k.GetValue("Kisayollar") as string;
            if (!string.IsNullOrEmpty(kayitliKisayollar))
            {
                foreach (var s in kayitliKisayollar.Split('|'))
                {
                    try { if (File.Exists(s)) File.Delete(s); }
                    catch (Exception ex) { hatalar.Add(s + ": " + ex.Message); }
                }
            }

            foreach (var ad in new[] { Sabit.Exe, Sabit.Exe + ".yeni" })
            {
                string f = Path.Combine(klasor, ad);
                for (int deneme = 0; deneme < 10 && File.Exists(f); deneme++)
                {
                    try { File.Delete(f); }
                    catch (Exception ex)
                    {
                        if (deneme == 9) hatalar.Add(f + ": " + ex.Message);
                        else Thread.Sleep(300);
                    }
                }
            }
            // Kaldir.exe'yi başlatan süreç (sessiz kipte bizi bekler) dosyayı kilitli tutar:
            // silinemezse süreçler çıktıktan sonra gecikmeli silinir.
            var ertelenen = new List<string>();
            string kaldirici = Path.Combine(klasor, Sabit.Kaldirici);
            try { if (File.Exists(kaldirici)) File.Delete(kaldirici); }
            catch { ertelenen.Add(kaldirici); }
            try { if (Directory.Exists(klasor) && Directory.GetFileSystemEntries(klasor).Length == 0) Directory.Delete(klasor); }
            catch { }

            // Tek dosyalı uygulamanın %TEMP%\.net altına açtığı yerel kütüphaneler
            try
            {
                string cikarim = Path.Combine(Path.GetTempPath(), ".net", Path.GetFileNameWithoutExtension(Sabit.Exe));
                if (Directory.Exists(cikarim)) Directory.Delete(cikarim, true);
            }
            catch { }

            try { Registry.CurrentUser.DeleteSubKeyTree(Sabit.RegYol, false); }
            catch (Exception ex) { hatalar.Add("kayıt defteri: " + ex.Message); }
            try
            {
                using (var run = Registry.CurrentUser.OpenSubKey(Sabit.RunYol, true))
                    if (run != null) run.DeleteValue(Sabit.RunAd, false);
                using (var onay = Registry.CurrentUser.OpenSubKey(Sabit.OnayYol, true))
                    if (onay != null) onay.DeleteValue(Sabit.RunAd, false);
            }
            catch (Exception ex) { hatalar.Add("otomatik başlatma: " + ex.Message); }
            try { Registry.CurrentUser.DeleteSubKeyTree(Sabit.AyarYol, false); }
            catch { }

            if (!sessiz)
            {
                if (hatalar.Count == 0)
                    MessageBox.Show(Sabit.Ad + " kaldırıldı.", baslik, MessageBoxButtons.OK, MessageBoxIcon.Information);
                else
                    MessageBox.Show("Kaldırıldı, ancak bazı öğeler silinemedi:\n\n" + string.Join("\n", hatalar.ToArray()), baslik,
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            KendiniSil(ertelenen, klasor);
            return hatalar.Count == 0;
        }

        private static void KendiniSil()
        {
            KendiniSil(new List<string>(), null);
        }

        /// <summary>
        /// Süreçler çıktıktan ~3 sn sonra: kilitli kalan dosyaları, boşalan kurulum klasörünü
        /// ve geçici kaldırıcı kopyasının kendisini siler.
        /// </summary>
        private static void KendiniSil(List<string> ertelenen, string bosaltilacakKlasor)
        {
            string ben = Assembly.GetExecutingAssembly().Location;
            var komut = new System.Text.StringBuilder("/c ping 127.0.0.1 -n 4 > nul");
            foreach (var f in ertelenen) komut.Append(" & del /f /q \"" + f + "\" 2>nul");
            if (bosaltilacakKlasor != null) komut.Append(" & rmdir \"" + bosaltilacakKlasor + "\" 2>nul");
            if (ben.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)) komut.Append(" & del /f /q \"" + ben + "\" 2>nul");
            if (ertelenen.Count == 0 && bosaltilacakKlasor == null && !ben.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                var psi = new ProcessStartInfo("cmd.exe", komut.ToString())
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                };
                Process.Start(psi);
            }
            catch { }
        }
    }

    internal static class Kisayol
    {
        public static void Olustur(string yol, string exe, string klasor)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(yol));
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object kabuk = Activator.CreateInstance(t);
            try
            {
                object lnk = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, kabuk, new object[] { yol });
                try
                {
                    Type lt = lnk.GetType();
                    Ayarla(lt, lnk, "TargetPath", exe);
                    Ayarla(lt, lnk, "Arguments", Sabit.Arguman);
                    Ayarla(lt, lnk, "WorkingDirectory", klasor);
                    Ayarla(lt, lnk, "IconLocation", exe + ",0");
                    Ayarla(lt, lnk, "Description", Sabit.Aciklama);
                    lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
                }
                finally { Marshal.ReleaseComObject(lnk); }
            }
            finally { Marshal.ReleaseComObject(kabuk); }
        }

        private static void Ayarla(Type t, object o, string ad, string deger)
        {
            t.InvokeMember(ad, BindingFlags.SetProperty, null, o, new object[] { deger });
        }
    }

    internal sealed class KurulumFormu : Form
    {
        private readonly TextBox _klasor = new TextBox();
        private readonly CheckBox _masaustu = new CheckBox();
        private readonly CheckBox _baslat = new CheckBox();
        private readonly CheckBox _calistir = new CheckBox();
        private readonly CheckBox _otomatik = new CheckBox();
        private readonly Label _durum = new Label();
        private readonly Button _kur = new Button();
        private readonly Button _iptal = new Button();
        private bool _bitti;

        public KurulumFormu()
        {
            string kurulu = Islem.KuruluSurum();
            Text = Sabit.Ad + " Kurulumu";
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(14);
            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }

            var tablo = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Dock = DockStyle.Fill };
            tablo.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tablo.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var resim = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, Width = 56, Height = 56, Margin = new Padding(0, 0, 12, 8) };
            try { resim.Image = new Icon(Icon, 64, 64).ToBitmap(); } catch { }
            var baslik = new Label
            {
                AutoSize = true,
                Text = Sabit.Ad + " " + Sabit.Surum,
                Font = new Font("Segoe UI Semibold", 14f),
                Margin = new Padding(0, 2, 0, 0),
            };
            var aciklama = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(460, 0),
                Text = "USB hub'larını, hub'lara takılı aygıtları, USB 2 / USB 3 bağlantılarını ve anlık bağlantı hızlarını canlı, görsel bir şema olarak gösterir.",
                Margin = new Padding(0, 4, 0, 8),
            };
            var ust = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
            ust.Controls.Add(baslik);
            ust.Controls.Add(aciklama);
            tablo.Controls.Add(resim, 0, 0);
            tablo.Controls.Add(ust, 1, 0);

            var govde = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
            govde.Controls.Add(new Label { AutoSize = true, Text = "Kurulum klasörü:", Margin = new Padding(0, 6, 0, 2) });
            var satir = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            _klasor.Width = 380;
            _klasor.Text = Islem.KuruluKlasor() ?? Sabit.VarsayilanKlasor;
            var gozat = new Button { Text = "Gözat…", AutoSize = true, Margin = new Padding(6, 0, 0, 0) };
            gozat.Click += delegate { Gozat(); };
            satir.Controls.Add(_klasor);
            satir.Controls.Add(gozat);
            govde.Controls.Add(satir);

            _masaustu.Text = "Masaüstüne kısayol koy";
            _masaustu.Checked = true;
            _baslat.Text = "Başlat menüsüne ekle";
            _baslat.Checked = true;
            _otomatik.Text = "Windows açılışında sistem tepsisinde başlat (USB takılınca bildirim)";
            _otomatik.Checked = true;
            _calistir.Text = "Kurulumdan sonra başlat";
            _calistir.Checked = true;
            foreach (var c in new[] { _masaustu, _baslat, _otomatik, _calistir })
            {
                c.AutoSize = true;
                c.Margin = new Padding(0, 6, 0, 0);
                govde.Controls.Add(c);
            }

            var not = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(460, 0),
                ForeColor = Color.DimGray,
                Margin = new Padding(0, 12, 0, 0),
                Text = "Yönetici yetkisi gerekmez; yalnız bu kullanıcı için kurulur. .NET kurulumu gerekmez." + Environment.NewLine + "Pencere kapatılınca sistem tepsisinde çalışmayı sürdürür; çıkış tepsi menüsünden." +
                       Environment.NewLine + "Kaldırmak için: Ayarlar › Uygulamalar › " + Sabit.Ad + ".",
            };
            govde.Controls.Add(not);
            if (kurulu != null)
                govde.Controls.Add(new Label
                {
                    AutoSize = true,
                    ForeColor = Color.FromArgb(21, 101, 192),
                    Margin = new Padding(0, 8, 0, 0),
                    Text = "Kurulu sürüm: " + kurulu + " — üzerine " + Sabit.Surum + " kurulacak.",
                });
            _durum.AutoSize = true;
            _durum.MaximumSize = new Size(460, 0);
            _durum.Margin = new Padding(0, 10, 0, 0);
            govde.Controls.Add(_durum);
            tablo.Controls.Add(govde, 1, 1);

            var dugmeler = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 14, 0, 0) };
            _iptal.Text = "İptal";
            _iptal.AutoSize = true;
            _iptal.MinimumSize = new Size(90, 0);
            _iptal.Click += delegate { Close(); };
            _kur.Text = kurulu != null ? "Güncelle" : "Kur";
            _kur.AutoSize = true;
            _kur.MinimumSize = new Size(90, 0);
            _kur.Click += delegate { KurTikla(); };
            dugmeler.Controls.Add(_iptal);
            dugmeler.Controls.Add(_kur);
            tablo.Controls.Add(dugmeler, 1, 2);

            Controls.Add(tablo);
            AcceptButton = _kur;
            CancelButton = _iptal;
        }

        private void Gozat()
        {
            using (var d = new FolderBrowserDialog { Description = "Kurulum klasörünü seçin", SelectedPath = _klasor.Text })
                if (d.ShowDialog(this) == DialogResult.OK)
                    _klasor.Text = Path.Combine(d.SelectedPath, Sabit.Ad);
        }

        private void KurTikla()
        {
            if (_bitti) { Close(); return; }
            string klasor = _klasor.Text.Trim();
            if (klasor.Length == 0 || !Path.IsPathRooted(klasor))
            {
                MessageBox.Show(this, "Geçerli bir klasör yolu yazın.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _kur.Enabled = false;
            _iptal.Enabled = false;
            _durum.ForeColor = SystemColors.ControlText;
            _durum.Text = "Kuruluyor…";
            Refresh();
            try
            {
                Islem.Kur(klasor, _masaustu.Checked, _baslat.Checked, _otomatik.Checked, this, false);
                _durum.ForeColor = Color.FromArgb(46, 125, 50);
                _durum.Text = "Kurulum tamamlandı: " + Path.GetFullPath(klasor);
                _bitti = true;
                _kur.Text = "Kapat";
                _kur.Enabled = true;
                if (_calistir.Checked)
                {
                    var psi = new ProcessStartInfo(Path.Combine(Path.GetFullPath(klasor), Sabit.Exe), Sabit.Arguman)
                    {
                        WorkingDirectory = Path.GetFullPath(klasor),
                        UseShellExecute = true,
                    };
                    Process.Start(psi);
                    Close();
                }
            }
            catch (Exception ex)
            {
                _durum.ForeColor = Color.Firebrick;
                _durum.Text = "Kurulum yapılamadı: " + ex.Message;
                _kur.Enabled = true;
                _iptal.Enabled = true;
            }
        }
    }
}
