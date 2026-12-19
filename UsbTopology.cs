using System.Text;

namespace DeviceTopo;

public enum UsbLink { Unknown, Low, Full, High, Super, SuperPlus }

public sealed class UsbPort
{
    public required UsbHub Hub;
    public int Index;

    // IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX
    public bool InfoOk;
    public uint ConnectionStatus;
    public byte Speed;
    public bool IsHub;
    public byte DescLength, DescType, DevClass, ConfigValue;
    public ushort BcdUsb, Vid, Pid, BcdDevice, Address;
    public uint OpenPipes;
    public uint EchoIndex;

    // IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX_V2
    public bool V2Ok;
    public uint Protocols, V2Flags;

    // IOCTL_USB_GET_PORT_CONNECTOR_PROPERTIES
    public bool PropsOk;
    public uint PortProps;
    public ushort CompanionIndex, CompanionPort;
    public string? CompanionHubName;
    public UsbHub? CompanionHub;

    // IOCTL_USB_GET_NODE_CONNECTION_SUPERSPEEDPLUS_INFORMATION
    public bool SspOk;
    public double RxLaneGbps, TxLaneGbps;
    public int RxLanes, TxLanes;

    public string? DriverKey;
    public string? DeviceId;
    public string? MatchedBy;
    public DeviceInfo? Device;
    /// <summary>Aygıtın kendi bildirdiği ürün adı (Windows önbelleğinden, DEVPKEY_Device_BusReportedDeviceDesc).</summary>
    public string? BusName;
    public UsbHub? ChildHub;
    public List<string> Functions = new();

    public bool Connected => InfoOk && ConnectionStatus == 1;
    public bool Empty => InfoOk && ConnectionStatus == 0;
    /// <summary>Aygıt var ama numaralandırma/güç/bant hatası (USB_CONNECTION_STATUS 2..).</summary>
    public bool Failed => InfoOk && ConnectionStatus >= 2;
    public bool OperatingSS => V2Ok && (V2Flags & 0x1) != 0;
    public bool SSCapable => V2Ok && (V2Flags & 0x2) != 0;
    public bool OperatingSSP => V2Ok && (V2Flags & 0x4) != 0;
    public bool SSPCapable => V2Ok && (V2Flags & 0x8) != 0;
    public bool PortUsb1 => V2Ok && (Protocols & 0x1) != 0;
    public bool PortUsb2 => V2Ok && (Protocols & 0x2) != 0;
    public bool PortUsb3 => V2Ok && (Protocols & 0x4) != 0;
    public bool UserConnectable => PropsOk && (PortProps & 0x1) != 0;
    public bool DebugCapable => PropsOk && (PortProps & 0x2) != 0;
    public bool TypeC => PropsOk && (PortProps & 0x8) != 0;

    public UsbLink Link
    {
        get
        {
            if (!Connected) return UsbLink.Unknown;
            if (OperatingSSP) return UsbLink.SuperPlus;
            if (OperatingSS) return UsbLink.Super;
            return Speed switch
            {
                0 => UsbLink.Low,
                1 => UsbLink.Full,
                2 => UsbLink.High,
                3 => UsbLink.Super,
                _ => UsbLink.Unknown,
            };
        }
    }

    /// <summary>Aygıt SuperSpeed yapabildiği halde daha düşük hızda çalışıyor (ör. USB 2 kablo/port).</summary>
    public bool Underperforming =>
        Connected && V2Ok && ((SSCapable && !OperatingSS) || (SSPCapable && !OperatingSSP));

    public string Key => $"{Hub.InstanceId}|{Index}";
}

public sealed class UsbHub
{
    public required string InstanceId;
    public required string Path;
    public DeviceInfo? Device;
    public DeviceInfo? Controller;
    public bool InfoOk;
    public int HubType;          // 1 kök, 2 USB 2.0, 3 USB 3.x (USB_HUB_TYPE)
    public int PortCount;
    public string? Error;
    public List<UsbPort> Ports = new();
    public List<DeviceInfo> Unmatched = new();
    public UsbPort? Upstream;
    public bool IsRoot => Upstream is null;

    public string Name => Device?.Name ?? InstanceId;
}

public sealed class UsbScan
{
    public List<UsbHub> Roots = new();
    public Dictionary<string, UsbHub> Hubs = new(StringComparer.OrdinalIgnoreCase);
    public DateTime Time = DateTime.Now;
    public long ElapsedMs;

    public IEnumerable<UsbPort> AllPorts => Hubs.Values.SelectMany(h => h.Ports);
}

public static class UsbTopology
{
    private static readonly string NullContainer = "{00000000-0000-0000-ffff-ffffffffffff}";

    public static UsbScan Scan(IReadOnlyList<DeviceInfo> snap)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var scan = new UsbScan();
        var byId = snap.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
        var children = new Dictionary<string, List<DeviceInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in snap)
        {
            if (d.ParentId is null) continue;
            if (!children.TryGetValue(d.ParentId, out var l)) children[d.ParentId] = l = new List<DeviceInfo>();
            l.Add(d);
        }

        foreach (var path in UsbNative.GetInterfaces(UsbNative.GUID_DEVINTERFACE_USB_HUB, null))
        {
            string? id = UsbNative.GetInterfaceInstanceId(path);
            if (id is null || scan.Hubs.ContainsKey(id)) continue;
            byId.TryGetValue(id, out var dev);
            scan.Hubs[id] = new UsbHub { InstanceId = id, Path = path, Device = dev };
        }

        var pathToHub = scan.Hubs.Values.ToDictionary(h => NormalizePath(h.Path), StringComparer.OrdinalIgnoreCase);
        var driverCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        foreach (var hub in scan.Hubs.Values)
        {
            ReadHub(hub);
            var kids = children.TryGetValue(hub.InstanceId, out var k) ? k : new List<DeviceInfo>();
            var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var port in hub.Ports)
            {
                if (port.CompanionHubName != null)
                    pathToHub.TryGetValue(NormalizePath(port.CompanionHubName), out port.CompanionHub);
                // Numaralandırması başarısız port da Windows'ta bir aygıt düğümü bırakır (ör. "Device Descriptor Request Failed")
                if (!port.Connected && !port.Failed) continue;

                DeviceInfo? match = null;
                if (port.DriverKey != null)
                {
                    match = kids.FirstOrDefault(c => !matched.Contains(c.Id) &&
                        string.Equals(DriverOf(c.Id, driverCache), port.DriverKey, StringComparison.OrdinalIgnoreCase));
                    if (match != null) port.MatchedBy = L.T("sürücü anahtarı", "driver key");
                }
                if (match is null)
                {
                    match = kids.FirstOrDefault(c => !matched.Contains(c.Id) && AddressOf(c.Id) == (uint)port.Index);
                    if (match != null) port.MatchedBy = L.T("port adresi", "port address");
                }
                if (match is null) continue;
                matched.Add(match.Id);
                port.Device = match;
                port.DeviceId = match.Id;
                if (Native.CM_Locate_DevNodeW(out uint mi, match.Id, 0) == Native.CR_SUCCESS)
                    port.BusName = Native.GetString(mi, Native.BusReportedDeviceDesc);
                port.Functions = Descendants(match.Id, children)
                    .Select(d => d.Name)
                    .Where(n => n != null && !string.Equals(n, match.Name, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList()!;
            }
            hub.Unmatched = kids.Where(c => !matched.Contains(c.Id)).ToList();
        }

        foreach (var hub in scan.Hubs.Values)
            foreach (var port in hub.Ports)
                if (port.DeviceId != null && scan.Hubs.TryGetValue(port.DeviceId, out var child))
                {
                    port.ChildHub = child;
                    child.Upstream = port;
                }

        foreach (var hub in scan.Hubs.Values.Where(h => h.IsRoot))
        {
            if (hub.Device?.ParentId is { } pid && byId.TryGetValue(pid, out var ctrl)) hub.Controller = ctrl;
            scan.Roots.Add(hub);
        }
        scan.Roots.Sort((a, b) => string.Compare(a.Controller?.Name ?? a.Name, b.Controller?.Name ?? b.Name, StringComparison.CurrentCultureIgnoreCase));
        sw.Stop();
        scan.ElapsedMs = sw.ElapsedMilliseconds;
        return scan;
    }

    private static string NormalizePath(string p)
    {
        if (p.StartsWith(@"\\?\") || p.StartsWith(@"\\.\")) p = p[4..];
        return p.ToUpperInvariant();
    }

    private static string? DriverOf(string id, Dictionary<string, string?> cache)
    {
        if (cache.TryGetValue(id, out var v)) return v;
        v = Native.CM_Locate_DevNodeW(out uint inst, id, 0) == Native.CR_SUCCESS ? Native.GetString(inst, UsbNative.Driver) : null;
        cache[id] = v;
        return v;
    }

    private static uint? AddressOf(string id) =>
        Native.CM_Locate_DevNodeW(out uint inst, id, 0) == Native.CR_SUCCESS ? Native.GetProperty(inst, Native.Address) as uint? : null;

    public static IEnumerable<DeviceInfo> Descendants(string id, Dictionary<string, List<DeviceInfo>> children)
    {
        if (!children.TryGetValue(id, out var kids)) yield break;
        foreach (var c in kids)
        {
            yield return c;
            foreach (var g in Descendants(c.Id, children)) yield return g;
        }
    }

    // ---------- sorgu önbelleği ----------
    // Hub türü/port sayısı, portun konnektör özellikleri ve desteklediği protokoller fiziksel ve sabittir;
    // sürücü anahtarı ve SuperSpeed+ hızı da aynı bağlantı (aynı VID/PID/adres) sürdükçe değişmez.
    // Böylece her taramada port başına yalnız bağlantı durumu (EX) ve bağlıysa hız bayrakları (EX_V2) sorulur.
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, (int Type, int Ports)> HubCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (bool V2, uint Protocols)> ProtoCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (bool Ok, uint Props, ushort CIdx, ushort CPort, string? CName)> PropCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (string? DriverKey, bool SspOk, double Rx, int RxL, double Tx, int TxL)> ConnCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tanı kipi için: önbelleği boşaltır (bir sonraki tarama 1.1.0'daki gibi her şeyi sorar).</summary>
    public static void ClearCache()
    {
        lock (CacheLock)
        {
            HubCache.Clear();
            ProtoCache.Clear();
            PropCache.Clear();
            ConnCache.Clear();
        }
    }

    private static void ReadHub(UsbHub hub)
    {
        using var h = UsbNative.OpenHub(hub.Path);
        if (h is null)
        {
            hub.Error = L.T("hub açılamadı", "hub could not be opened");
            return;
        }

        (int Type, int Ports) hi;
        bool haveHub;
        lock (CacheLock) haveHub = HubCache.TryGetValue(hub.Path, out hi);
        if (!haveHub)
        {
            var info = UsbNative.Ioctl(h, UsbNative.IOCTL_USB_GET_HUB_INFORMATION_EX, new byte[256], out int hn);
            if (info is null || hn < 6)
            {
                hub.Error = L.T("hub bilgisi okunamadı", "hub information unreadable");
                return;
            }
            hi = ((int)BitConverter.ToUInt32(info, 0), BitConverter.ToUInt16(info, 4));
            lock (CacheLock) HubCache[hub.Path] = hi;
        }
        hub.InfoOk = true;
        hub.HubType = hi.Type;
        hub.PortCount = hi.Ports;

        int n;
        for (int i = 1; i <= hub.PortCount; i++)
        {
            var port = new UsbPort { Hub = hub, Index = i };
            hub.Ports.Add(port);
            string pk = hub.Path + "|" + i;

            // USB_NODE_CONNECTION_INFORMATION_EX (pack 1): 35 bayt + 11 bayt/boru — her taramada
            var b = new byte[35 + 32 * 11];
            BitConverter.TryWriteBytes(b.AsSpan(0), (uint)i);
            if (UsbNative.Ioctl(h, UsbNative.IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX, b, out n) != null && n >= 35)
            {
                port.InfoOk = true;
                port.EchoIndex = BitConverter.ToUInt32(b, 0);
                port.DescLength = b[4];
                port.DescType = b[5];
                port.BcdUsb = BitConverter.ToUInt16(b, 6);
                port.DevClass = b[8];
                port.Vid = BitConverter.ToUInt16(b, 12);
                port.Pid = BitConverter.ToUInt16(b, 14);
                port.BcdDevice = BitConverter.ToUInt16(b, 16);
                port.ConfigValue = b[22];
                port.Speed = b[23];
                port.IsHub = b[24] != 0;
                port.Address = BitConverter.ToUInt16(b, 25);
                port.OpenPipes = BitConverter.ToUInt32(b, 27);
                port.ConnectionStatus = BitConverter.ToUInt32(b, 31);
            }

            // USB_NODE_CONNECTION_INFORMATION_EX_V2: 16 bayt — bağlı portta her taramada (hız bayrakları),
            // boş portta yalnız ilk kez (portun desteklediği protokoller sabit)
            (bool V2, uint Protocols) proto;
            bool haveProto;
            lock (CacheLock) haveProto = ProtoCache.TryGetValue(pk, out proto);
            if (port.Connected || !haveProto)
            {
                var v2 = new byte[16];
                BitConverter.TryWriteBytes(v2.AsSpan(0), (uint)i);
                BitConverter.TryWriteBytes(v2.AsSpan(4), 16u);
                BitConverter.TryWriteBytes(v2.AsSpan(8), 0x7u); // Usb110 | Usb200 | Usb300
                if (UsbNative.Ioctl(h, UsbNative.IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX_V2, v2, out n) != null && n >= 16)
                {
                    port.V2Ok = true;
                    port.Protocols = BitConverter.ToUInt32(v2, 8);
                    port.V2Flags = BitConverter.ToUInt32(v2, 12);
                    lock (CacheLock) ProtoCache[pk] = (true, port.Protocols);
                }
            }
            else if (proto.V2)
            {
                port.V2Ok = true;
                port.Protocols = proto.Protocols;
            }

            // USB_PORT_CONNECTOR_PROPERTIES: 18 bayt + eş hub adı — fiziksel, yalnız ilk kez
            (bool Ok, uint Props, ushort CIdx, ushort CPort, string? CName) pp;
            bool haveProps;
            lock (CacheLock) haveProps = PropCache.TryGetValue(pk, out pp);
            if (!haveProps)
            {
                pp = (false, 0, 0, 0, null);
                var pc = new byte[18];
                BitConverter.TryWriteBytes(pc.AsSpan(0), (uint)i);
                if (UsbNative.Ioctl(h, UsbNative.IOCTL_USB_GET_PORT_CONNECTOR_PROPERTIES, pc, out n) != null && n >= 16)
                {
                    uint actual = BitConverter.ToUInt32(pc, 4);
                    if (actual > 18 && actual < 4096)
                    {
                        var full = new byte[actual];
                        BitConverter.TryWriteBytes(full.AsSpan(0), (uint)i);
                        if (UsbNative.Ioctl(h, UsbNative.IOCTL_USB_GET_PORT_CONNECTOR_PROPERTIES, full, out n) != null && n >= 16)
                            pc = full;
                    }
                    string? cname = null;
                    if (pc.Length > 18)
                    {
                        string name = UsbNative.ReadWString(pc, 16, pc.Length - 16);
                        if (name.Length > 0) cname = name;
                    }
                    pp = (true, BitConverter.ToUInt32(pc, 8), BitConverter.ToUInt16(pc, 12), BitConverter.ToUInt16(pc, 14), cname);
                    lock (CacheLock) PropCache[pk] = pp;
                }
            }
            port.PropsOk = pp.Ok;
            port.PortProps = pp.Props;
            port.CompanionIndex = pp.CIdx;
            port.CompanionPort = pp.CPort;
            port.CompanionHubName = pp.CName;

            if (!port.Connected) continue;

            // Sürücü anahtarı ve SuperSpeed+ hızı: aynı bağlantı için yalnız bir kez
            string ck = $"{pk}|{port.Vid:X4}{port.Pid:X4}|{port.Address}|{port.OperatingSSP}";
            (string? DriverKey, bool SspOk, double Rx, int RxL, double Tx, int TxL) cc;
            bool haveConn;
            lock (CacheLock) haveConn = ConnCache.TryGetValue(ck, out cc);
            if (!haveConn)
            {
                cc = (null, false, 0, 0, 0, 0);
                // USB_NODE_CONNECTION_DRIVERKEY_NAME: 4 + 4 + ad
                var dk = new byte[10];
                BitConverter.TryWriteBytes(dk.AsSpan(0), (uint)i);
                if (UsbNative.Ioctl(h, UsbNative.IOCTL_USB_GET_NODE_CONNECTION_DRIVERKEY_NAME, dk, out n) != null && n >= 8)
                {
                    uint actual = BitConverter.ToUInt32(dk, 4);
                    if (actual > 8 && actual < 4096)
                    {
                        var full = new byte[actual];
                        BitConverter.TryWriteBytes(full.AsSpan(0), (uint)i);
                        if (UsbNative.Ioctl(h, UsbNative.IOCTL_USB_GET_NODE_CONNECTION_DRIVERKEY_NAME, full, out n) != null && n > 8)
                        {
                            string key = UsbNative.ReadWString(full, 8, n - 8);
                            if (key.Length > 0) cc.DriverKey = key;
                        }
                    }
                }

                if (port.OperatingSSP)
                {
                    // USB_NODE_CONNECTION_SUPERSPEEDPLUS_INFORMATION: 24 bayt
                    var sp = new byte[24];
                    BitConverter.TryWriteBytes(sp.AsSpan(0), (uint)i);
                    BitConverter.TryWriteBytes(sp.AsSpan(4), 24u);
                    if (UsbNative.Ioctl(h, UsbNative.IOCTL_USB_GET_NODE_CONNECTION_SUPERSPEEDPLUS_INFORMATION, sp, out n) != null && n >= 24)
                    {
                        cc.Rx = LaneGbps(BitConverter.ToUInt32(sp, 8));
                        cc.RxL = (int)BitConverter.ToUInt32(sp, 12) + 1;
                        cc.Tx = LaneGbps(BitConverter.ToUInt32(sp, 16));
                        cc.TxL = (int)BitConverter.ToUInt32(sp, 20) + 1;
                        cc.SspOk = cc.Rx > 0;
                    }
                }
                // Sürücü anahtarı henüz atanmadıysa (aygıt yeni takılıyor) önbelleğe alınmaz, sonraki taramada yeniden sorulur.
                if (cc.DriverKey != null) lock (CacheLock) ConnCache[ck] = cc;
            }
            port.DriverKey = cc.DriverKey;
            port.SspOk = cc.SspOk;
            port.RxLaneGbps = cc.Rx;
            port.RxLanes = cc.RxL;
            port.TxLaneGbps = cc.Tx;
            port.TxLanes = cc.TxL;
        }
    }

    /// <summary>USB_DEVICE_CAPABILITY_SUPERSPEEDPLUS_SPEED: bit 4-5 üs (b/Kb/Mb/Gb), bit 16-31 mantis.</summary>
    private static double LaneGbps(uint v)
    {
        int exp = (int)((v >> 4) & 0x3);
        uint mantissa = v >> 16;
        return mantissa * Math.Pow(1000, exp) / 1e9;
    }

    // ---------- metinler ----------

    private static readonly HashSet<string> GenericNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "USB Composite Device", "USB Input Device", "USB Mass Storage Device",
        "USB Attached SCSI (UAS) Mass Storage Device", "USB Device", "Generic USB Hub",
        "HID-compliant device", "HID-compliant vendor-defined device", "HID-compliant consumer control device",
        "HID-compliant system controller", "USB Audio Device",
    };

    /// <summary>Windows'un verdiği genel ad (ör. "USB Mass Storage Device"); asıl ad alt işlevde durur.</summary>
    public static bool IsGenericName(string? name) => name != null && GenericNames.Contains(name);

    /// <summary>Gösterilecek ad: genel adlı aygıtta ilk alt işlevin adı (ör. disk modeli).</summary>
    public static string DisplayName(UsbPort p)
    {
        string? name = p.Device?.Name;
        if (IsGenericName(name) || name is null)
        {
            var f = p.Functions.FirstOrDefault(x => !IsGenericName(x));
            if (f != null) return f;
            if (p.BusName != null && !IsGenericName(p.BusName)) return p.BusName;
            if (p.Functions.Count > 0 && name is null) return p.Functions[0];
        }
        return name ?? L.T($"Aygıt {p.Vid:X4}:{p.Pid:X4}", $"Device {p.Vid:X4}:{p.Pid:X4}");
    }

    /// <summary>"USB 3" / "USB 2" / "USB 1" — bildirim başlığı için.</summary>
    public static string GenerationText(UsbLink l) => l switch
    {
        UsbLink.SuperPlus or UsbLink.Super => "USB 3",
        UsbLink.High => "USB 2",
        UsbLink.Low or UsbLink.Full => "USB 1",
        _ => "USB",
    };

    /// <summary>Okunamayan değer: "okunamadı" / "unreadable".</summary>
    public static string Unreadable => L.T("okunamadı", "unreadable");

    public static string LinkShort(UsbPort p) => p.Link switch
    {
        UsbLink.Low => L.T("USB 1 · 1,5 Mbit/s", "USB 1 · 1.5 Mbit/s"),
        UsbLink.Full => "USB 1 · 12 Mbit/s",
        UsbLink.High => "USB 2 · 480 Mbit/s",
        UsbLink.Super => "USB 3 · 5 Gbit/s",
        UsbLink.SuperPlus => p.SspOk ? $"USB 3 · {Gbps(p.RxLaneGbps * p.RxLanes)} Gbit/s" : L.T("USB 3 SS+ · hız okunamadı", "USB 3 SS+ · speed unreadable"),
        _ => L.T("hız okunamadı", "speed unreadable"),
    };

    public static string LinkLong(UsbPort p) => p.Link switch
    {
        UsbLink.Low => L.T("Low Speed — 1,5 Mbit/s (USB 1.x)", "Low Speed — 1.5 Mbit/s (USB 1.x)"),
        UsbLink.Full => "Full Speed — 12 Mbit/s (USB 1.x)",
        UsbLink.High => "High Speed — 480 Mbit/s (USB 2.0)",
        UsbLink.Super => "SuperSpeed — 5 Gbit/s (USB 3.x Gen 1)",
        UsbLink.SuperPlus => p.SspOk
            ? L.T($"SuperSpeed+ — {Gbps(p.RxLaneGbps * p.RxLanes)} Gbit/s (USB 3.x, {p.RxLanes} hat × {Gbps(p.RxLaneGbps)} Gbit/s)",
                  $"SuperSpeed+ — {Gbps(p.RxLaneGbps * p.RxLanes)} Gbit/s (USB 3.x, {p.RxLanes} lane(s) × {Gbps(p.RxLaneGbps)} Gbit/s)")
            : L.T("SuperSpeed+ — hız değeri okunamadı", "SuperSpeed+ — speed value unreadable"),
        _ => Unreadable,
    };

    private static string Gbps(double v) => v.ToString(v % 1 == 0 ? "0" : "0.#", L.Num);

    public static string HubTypeText(UsbHub h) => !h.InfoOk ? L.T("tür okunamadı", "type unreadable") : h.HubType switch
    {
        1 => L.T("Kök hub", "Root hub"),
        2 => "USB 2.0 hub",
        3 => "USB 3.x hub",
        _ => L.T($"tür {h.HubType}", $"type {h.HubType}"),
    };

    public static string StatusText(UsbPort p)
    {
        if (!p.InfoOk) return L.T("port bilgisi okunamadı", "port information unreadable");
        return p.ConnectionStatus switch
        {
            0 => L.T("boş", "empty"),
            1 => L.T("bağlı", "connected"),
            2 => L.T("numaralandırma başarısız", "enumeration failed"),
            3 => L.T("genel hata", "general failure"),
            4 => L.T("aşırı akım", "overcurrent"),
            5 => L.T("yetersiz güç", "not enough power"),
            6 => L.T("yetersiz bant genişliği", "not enough bandwidth"),
            7 => L.T("hub iç içe sınırı aşıldı", "hub nesting limit exceeded"),
            8 => L.T("eski aygıt (desteklenmiyor)", "legacy device (unsupported)"),
            9 => L.T("aygıt sıfırlanıyor", "device resetting"),
            _ => L.T($"durum {p.ConnectionStatus}", $"status {p.ConnectionStatus}"),
        };
    }

    public static string BcdText(ushort bcd)
    {
        string s = $"{bcd >> 8:X}.{(bcd >> 4) & 0xF:X}";
        if ((bcd & 0xF) != 0) s += (bcd & 0xF).ToString("X");
        return s;
    }

    public static string ProtocolsText(UsbPort p)
    {
        if (!p.V2Ok) return Unreadable;
        var l = new List<string>();
        if (p.PortUsb1) l.Add("USB 1.1");
        if (p.PortUsb2) l.Add("USB 2.0");
        if (p.PortUsb3) l.Add("USB 3.x");
        return l.Count == 0 ? Topology.None : string.Join(", ", l);
    }

    /// <summary>Ayrıntı tablosunda turuncu gösterilen uyarı satırının etiketi.</summary>
    public static string WarningLabel => L.T("UYARI", "WARNING");

    /// <summary>Konnektör özeti: Type-C mi, kullanıcıya açık mı, hata ayıklama destekli mi.</summary>
    public static string ConnectorText(bool ok, bool typeC, bool userConnectable, bool debug = false, bool longForm = false) =>
        !ok ? Unreadable
            : (typeC ? "USB Type-C" : L.T("Type-C değil", "not Type-C"))
              + (userConnectable ? L.T(", kullanıcıya açık", ", user-accessible")
                                 : longForm ? L.T(", dahili (dışarıdan erişilmez)", ", internal (not reachable from outside)") : L.T(", dahili", ", internal"))
              + (debug ? L.T(", hata ayıklama destekli", ", debug-capable") : "");

    /// <summary>Seçilen port/aygıt için ayrıntı satırları. Okunamayan "okunamadı"/"yok".</summary>
    public static List<(string, string)> PortDetails(UsbPort p, RateInfo? rate)
    {
        string none = Topology.None;
        var r = new List<(string, string)>
        {
            ("Hub", $"{p.Hub.Name} ({HubTypeText(p.Hub)})"),
            ("Port", p.Index.ToString()),
            (L.T("Port durumu", "Port status"), StatusText(p)),
            (L.T("Portun desteklediği", "Port supports"), ProtocolsText(p)),
            (L.T("Konnektör", "Connector"), ConnectorText(p.PropsOk, p.TypeC, p.UserConnectable, p.DebugCapable, longForm: true)),
            (L.T("Eş port (USB 2/3 çifti)", "Companion port (USB 2/3 pair)"), p.CompanionPort == 0 ? none : $"{p.CompanionHub?.Name ?? p.CompanionHubName ?? "?"} · port {p.CompanionPort}"),
        };
        if (!p.Connected) return r;
        r.Add((L.T("Aygıt", "Device"), p.Device?.Name ?? L.T("eşleşen aygıt düğümü yok", "no matching device node")));
        r.Add((L.T("Bağlantı hızı (şu an)", "Link speed (now)"), LinkLong(p)));
        if (p.V2Ok)
        {
            string cap = p.SSPCapable ? "SuperSpeed+" : p.SSCapable ? "SuperSpeed (USB 3)" : L.T("USB 2 ya da altı", "USB 2 or lower");
            r.Add((L.T("Aygıtın yapabildiği", "Device capability"), cap));
        }
        if (p.Underperforming)
            r.Add((WarningLabel, L.T("Aygıt daha yüksek hız destekliyor, ama düşük hızda çalışıyor (kablo, port ya da ara hub USB 2 olabilir)",
                                     "The device supports a higher speed but is running slower (the cable, port or an intermediate hub may be USB 2)")));
        if (rate != null)
        {
            r.Add((L.T("Veri akışı (ölçülen)", "Data rate (measured)"), rate.Text));
            r.Add((L.T("Ölçüm kaynağı", "Measurement source"), rate.Source));
        }
        else r.Add((L.T("Veri akışı (ölçülen)", "Data rate (measured)"),
                    L.T("ölçülemiyor — Windows bu aygıt sınıfı için sayaç sunmuyor", "not measurable — Windows provides no counters for this device class")));
        r.Add((L.T("USB sürümü (bcdUSB)", "USB version (bcdUSB)"), BcdText(p.BcdUsb)));
        r.Add(("VID:PID", $"{p.Vid:X4}:{p.Pid:X4}"));
        r.Add((L.T("Aygıt sürümü (bcdDevice)", "Device version (bcdDevice)"), BcdText(p.BcdDevice)));
        r.Add((L.T("Aygıt sınıfı", "Device class"), $"0x{p.DevClass:X2}"));
        r.Add((L.T("USB adresi", "USB address"), p.Address.ToString()));
        r.Add((L.T("Açık boru (endpoint) sayısı", "Open pipes (endpoints)"), p.OpenPipes.ToString()));
        r.Add((L.T("Hub mı", "Is hub"), p.IsHub ? L.T("Evet", "Yes") : L.T("Hayır", "No")));
        r.Add((L.T("Alt işlevler", "Functions"), p.Functions.Count == 0 ? none : string.Join(" | ", p.Functions)));
        r.Add((L.T("Aygıt örnek yolu", "Device instance path"), p.DeviceId ?? none));
        r.Add((L.T("Sürücü anahtarı", "Driver key"), p.DriverKey ?? Unreadable));
        r.Add((L.T("Eşleştirme yöntemi", "Matched by"), p.MatchedBy ?? L.T("eşleşmedi", "not matched")));
        return r;
    }

    // ---------- doğrulama dökümü ----------

    public static string Dump(UsbScan scan, IReadOnlyList<DeviceInfo> snap)
    {
        var sb = new StringBuilder();
        var byId = snap.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
        int errors = 0;
        void Err(string s) { errors++; sb.AppendLine("  !! " + s); }

        sb.AppendLine($"hub={scan.Hubs.Count} kok={scan.Roots.Count} tarama_ms={scan.ElapsedMs}");
        void Walk(UsbHub hub, int depth)
        {
            string ind = new(' ', depth * 2);
            sb.AppendLine($"{ind}[HUB] {hub.Name} | {HubTypeText(hub)} | port={hub.PortCount} | {hub.InstanceId} | hata={hub.Error ?? "-"} | container={GetContainer(hub.InstanceId)}");
            if (hub.IsRoot) sb.AppendLine($"{ind}      denetleyici: {hub.Controller?.Name ?? "yok"}");
            foreach (var p in hub.Ports)
            {
                string comp = p.CompanionPort == 0 ? "-" : $"{p.CompanionHub?.Name ?? "?"}#{p.CompanionPort} ({p.CompanionHubName})";
                sb.Append($"{ind}  P{p.Index}: {StatusText(p)} | proto={ProtocolsText(p)} | props=0x{p.PortProps:X} ok={p.PropsOk} | eş={comp}");
                if (p.Connected)
                {
                    sb.Append($" | {p.Device?.Name ?? "?"} | {LinkLong(p)} | speedEX={p.Speed} v2flags=0x{p.V2Flags:X} | bcdUSB={BcdText(p.BcdUsb)} | {p.Vid:X4}:{p.Pid:X4} | hub={p.IsHub} | eşleşme={p.MatchedBy ?? "YOK"}");
                    if (p.SspOk) sb.Append($" | ssp rx={p.RxLanes}x{p.RxLaneGbps} tx={p.TxLanes}x{p.TxLaneGbps}");
                }
                sb.AppendLine();

                if (!p.Connected) continue;
                if (p.EchoIndex != p.Index) Err($"P{p.Index}: ConnectionIndex yankısı {p.EchoIndex}");
                if (p.DescLength != 18 || p.DescType != 1) Err($"P{p.Index}: tanımlayıcı bLength={p.DescLength} type={p.DescType}");
                if (p.Device is null) { Err($"P{p.Index}: aygıt düğümü eşleşmedi"); continue; }
                if (!string.Equals(p.Device.ParentId, hub.InstanceId, StringComparison.OrdinalIgnoreCase)) Err($"P{p.Index}: üst aygıt farklı");
                string? loc = p.Device.Location;
                if (loc is null || !loc.StartsWith($"Port_#{p.Index:0000}.", StringComparison.OrdinalIgnoreCase))
                    Err($"P{p.Index}: LocationInfo uyuşmuyor ({loc ?? "yok"})");
                bool hasHubIf = scan.Hubs.ContainsKey(p.Device.Id);
                if (hasHubIf != p.IsHub) Err($"P{p.Index}: DeviceIsHub={p.IsHub} ama hub arayüzü={hasHubIf}");
                if (!hub.IsRoot && hub.HubType == 2 && p.Link >= UsbLink.Super) Err($"P{p.Index}: USB 2.0 hub altında SuperSpeed");
                if (!hub.IsRoot && hub.HubType == 3 && p.Link < UsbLink.Super) Err($"P{p.Index}: USB 3 hub altında SuperSpeed altı");
                if (p.ChildHub != null) Walk(p.ChildHub, depth + 2);
            }
            foreach (var u in hub.Unmatched) Err($"porta eşlenemeyen alt aygıt: {u.Name} ({u.Id})");
        }
        foreach (var root in scan.Roots) Walk(root, 0);

        int connected = scan.AllPorts.Count(p => p.Connected || (p.Failed && p.Device != null));
        int parented = snap.Count(d => d.ParentId != null && scan.Hubs.ContainsKey(d.ParentId));
        sb.AppendLine($"bagli_port={connected} hub_alti_dugum={parented}");
        if (connected != parented) Err("bağlı port sayısı ile hub altındaki düğüm sayısı farklı");
        sb.AppendLine($"hata={errors}");
        return sb.ToString();
    }

    public static string GetContainer(string id)
    {
        if (Native.CM_Locate_DevNodeW(out uint inst, id, 0) != Native.CR_SUCCESS) return Topology.None;
        return Native.GetProperty(inst, Native.ContainerId) is Guid g ? g.ToString("B") : Topology.None;
    }

    public static bool IsRealContainer(string c) => c.StartsWith('{') && !string.Equals(c, NullContainer, StringComparison.OrdinalIgnoreCase);
}
