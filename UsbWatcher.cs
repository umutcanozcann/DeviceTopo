using System.Runtime.InteropServices;

namespace DeviceTopo;

/// <summary>Yeni takılan bir fiziksel USB aygıtı ya da hub'ı.</summary>
public sealed record UsbArrival(
    string Key,
    string Name,
    UsbLink Link,
    string LinkText,
    bool IsHub,
    int HubPorts,
    string Where,
    string? Warning)
{
    /// <summary>Başlıkta "USB 3/2" zaten yazdığından: yalnız hız ve kip (ör. "5 Gbit/s · SuperSpeed").</summary>
    public string ModeText => Link switch
    {
        UsbLink.Low => L.T("1,5 Mbit/s · Low Speed", "1.5 Mbit/s · Low Speed"),
        UsbLink.Full => "12 Mbit/s · Full Speed",
        UsbLink.High => "480 Mbit/s · High Speed",
        UsbLink.Super => "5 Gbit/s · SuperSpeed",
        UsbLink.SuperPlus => LinkText.Replace(DualSuffix, "").Replace("USB 3 · ", "") + " · SuperSpeed+",
        _ => LinkText.Replace(DualSuffix, ""),
    } + (LinkText.Contains(DualSuffix) ? DualSuffix : "");

    /// <summary>USB 3 hub'ın USB 2 yarısı da bağlıysa hız metnine eklenen ek.</summary>
    public static string DualSuffix => L.T(" (+ USB 2 hattı)", " (+ USB 2 lane)");
}

/// <summary>
/// Pencere açık olmasa da USB takılmalarını izler. Görünmez üst düzey pencere WM_DEVICECHANGE alır
/// (DBT_DEVNODES_CHANGED yayını + USB aygıt arayüzü kaydı); ayrıca 60 sn'de bir yoklar.
/// İlk taramadakiler bildirilmez; sonra görülen her yeni fiziksel aygıt bir kez bildirilir,
/// çıkarılıp yeniden takılırsa yine bildirilir.
/// </summary>
internal sealed class UsbWatcher : NativeWindow, IDisposable
{
    private const int DBT_DEVICEARRIVAL = 0x8000;
    private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    private const int DBT_DEVTYP_DEVICEINTERFACE = 5;
    private static readonly Guid GUID_DEVINTERFACE_USB_DEVICE = new("a5dcbf10-6530-11d2-901f-00c04fb951ed");

    /// <summary>Genel adlı aygıtın asıl adı (ör. disk modeli) en çok bu kadar beklenir.</summary>
    private static readonly TimeSpan NameWait = TimeSpan.FromSeconds(4);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEV_BROADCAST_DEVICEINTERFACE
    {
        public int dbcc_size;
        public int dbcc_devicetype;
        public int dbcc_reserved;
        public Guid dbcc_classguid;
        public char dbcc_name;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterDeviceNotificationW(IntPtr hRecipient, ref DEV_BROADCAST_DEVICEINTERFACE filter, int flags);

    [DllImport("user32.dll")]
    private static extern bool UnregisterDeviceNotification(IntPtr handle);

    public event Action<List<UsbArrival>>? Arrived;

    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 1000 };
    // Asıl tetik WM_DEVICECHANGE + USB arayüz kaydı; yoklama yalnız güvenlik ağı (eskiden 5 sn).
    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 60000 };
    private readonly System.Windows.Forms.Timer _retry = new() { Interval = 1000 };
    private readonly Dictionary<string, DateTime> _firstSeen = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string>? _known;
    private IntPtr _notify;
    private bool _busy, _again;

    public UsbWatcher()
    {
        CreateHandle(new CreateParams { Caption = "DeviceTopoUSB_izleyici" });
        var filter = new DEV_BROADCAST_DEVICEINTERFACE
        {
            dbcc_size = Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE>(),
            dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
            dbcc_classguid = GUID_DEVINTERFACE_USB_DEVICE,
        };
        _notify = RegisterDeviceNotificationW(Handle, ref filter, 0);

        _debounce.Tick += (_, _) => { _debounce.Stop(); Scan(); };
        _retry.Tick += (_, _) => { _retry.Stop(); Scan(); };
        _poll.Tick += (_, _) => Scan();
        _poll.Start();
        Scan();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_DEVICECHANGE)
        {
            int ev = (int)m.WParam;
            if (ev == Native.DBT_DEVNODES_CHANGED || ev == DBT_DEVICEARRIVAL || ev == DBT_DEVICEREMOVECOMPLETE)
            {
                _debounce.Stop();
                _debounce.Start();
            }
        }
        base.WndProc(ref m);
    }

    /// <summary>Sınama: verilen anahtarları "henüz görülmemiş" sayar; sonraki tarama bunları yeni takılmış gibi bildirir.</summary>
    public void ForgetForTest(IEnumerable<string> keys)
    {
        if (_known == null) return;
        foreach (var k in keys) _known.Remove(k);
        Scan();
    }

    public IReadOnlyCollection<string> KnownKeys => _known ?? new HashSet<string>();

    private async void Scan()
    {
        if (_busy) { _again = true; return; }
        _busy = true;
        try
        {
            do
            {
                _again = false;
                var entries = await Task.Run(() => Collect(UsbPhysical.Build(UsbTopology.Scan(Topology.Scan()))));
                Process(entries);
            } while (_again);
        }
        catch
        {
            // tarama hatası bir sonraki yoklamada yeniden denenir
        }
        finally
        {
            _busy = false;
        }
    }

    private void Process(List<(UsbArrival A, bool Ready)> entries)
    {
        var now = DateTime.Now;
        var current = new HashSet<string>(entries.Select(e => e.A.Key), StringComparer.OrdinalIgnoreCase);
        foreach (var k in _firstSeen.Keys.Where(k => !current.Contains(k)).ToList()) _firstSeen.Remove(k);
        foreach (var k in current) _firstSeen.TryAdd(k, now);

        if (_known is null)
        {
            _known = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);
            return;
        }
        _known.IntersectWith(current); // çıkarılan unutulur; yeniden takılırsa yine bildirilir

        var fresh = new List<UsbArrival>();
        bool waiting = false;
        foreach (var (a, ready) in entries)
        {
            if (_known.Contains(a.Key)) continue;
            bool nameWait = !ready && now - _firstSeen[a.Key] < NameWait;
            if (nameWait)
            {
                waiting = true;
                continue;
            }
            _known.Add(a.Key);
            fresh.Add(a);
        }
        if (waiting) _retry.Start();
        if (fresh.Count > 0) Arrived?.Invoke(fresh);
    }

    /// <summary>Fiziksel ağaçtaki tüm hub (kök hariç) ve aygıtlar. Ready=false: Windows adı henüz oturmadı.</summary>
    private static List<(UsbArrival A, bool Ready)> Collect(List<PHub> roots)
    {
        var list = new List<(UsbArrival, bool)>();
        foreach (var hub in UsbPhysical.AllHubs(roots))
        {
            foreach (var pp in hub.Ports)
            {
                foreach (var child in pp.Children)
                {
                    string where = $"{(hub.IsRoot ? L.T("Bilgisayardaki port", "Port on this computer") : hub.Title)} · {pp.Label}";
                    if (child is PHub h)
                    {
                        var lane = h.Uplink;
                        bool dual = h.UplinkSs is { Connected: true } && h.UplinkHs is { Connected: true };
                        var link = lane?.Link ?? UsbLink.Unknown;
                        string text = lane is null ? L.T("hız okunamadı", "speed unreadable") : UsbTopology.LinkShort(lane) + (dual ? UsbArrival.DualSuffix : "");
                        // USB 3 hub'ın USB 2 yarısı önce görünebilir; SuperSpeed yarısı da gelsin diye kısa süre beklenir.
                        bool twinPending = h.Halves.Count == 1 && h.Main.HubType == 2 && h.Main.Upstream is { SSCapable: true } && pp.Ss != null;
                        list.Add((new UsbArrival(h.Key, h.Title, link, text, true, h.Ports.Count, where, Warn(lane, pp)), h.Main.Device != null && !twinPending));
                    }
                    else if (child is PDevice d)
                    {
                        var p = d.Port;
                        bool ready = p.Device != null && !(UsbTopology.IsGenericName(p.Device.Name) && p.Functions.Count == 0);
                        list.Add((new UsbArrival(d.Key, UsbTopology.DisplayName(p), p.Link, UsbTopology.LinkShort(p), false, 0, where, Warn(p, pp)), ready));
                    }
                }
            }
        }
        return list;
    }

    private static string? Warn(UsbPort? lane, PPort pp)
    {
        if (lane is not { Underperforming: true }) return null;
        if (lane.SSCapable && !lane.OperatingSS)
            return pp.Ss is null
                ? L.T("Aygıt USB 3 destekliyor ama bu port yalnız USB 2. USB 3 (mavi) bir porta takın.",
                      "The device supports USB 3 but this port is USB 2 only. Plug it into a USB 3 (blue) port.")
                : L.T("Aygıt USB 3 destekliyor ama USB 2 hızında bağlandı. Kablo ya da ara hub USB 2 olabilir.",
                      "The device supports USB 3 but connected at USB 2 speed. The cable or an intermediate hub may be USB 2.");
        return L.T("Aygıt SuperSpeed+ (10/20 Gbit/s) destekliyor; bağlantı 5 Gbit/s'de kaldı (port, hub ya da kablo sınırı).",
                   "The device supports SuperSpeed+ (10/20 Gbit/s); the link stayed at 5 Gbit/s (port, hub or cable limit).");
    }

    public void Dispose()
    {
        _poll.Stop();
        _debounce.Stop();
        _retry.Stop();
        _poll.Dispose();
        _debounce.Dispose();
        _retry.Dispose();
        if (_notify != IntPtr.Zero)
        {
            UnregisterDeviceNotification(_notify);
            _notify = IntPtr.Zero;
        }
        DestroyHandle();
    }
}
