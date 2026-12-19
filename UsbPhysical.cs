namespace DeviceTopo;

/// <summary>
/// Fiziksel görünüm. Windows bir USB 3 hub'ı iki mantıksal hub olarak gösterir (USB 2 yarısı + SuperSpeed yarısı),
/// kök hub'da da her USB 3 konnektörü iki ayrı port numarasına bölünür. Bu sınıflar, portların
/// "eş port" (companion) bilgisini kullanarak bunları tek kutu / tek port satırında birleştirir.
/// </summary>
public abstract class PNode
{
    public RectangleF Bounds;
}

public sealed class PDevice : PNode
{
    public required UsbPort Port;
    public string Key => "dev:" + (Port.DeviceId ?? Port.Key);
}

public sealed class PPort
{
    public required PHub Owner;
    public UsbPort? Hs;   // USB 2 hattı (Low/Full/High)
    public UsbPort? Ss;   // USB 3 hattı (SuperSpeed ve üstü)
    public List<PNode> Children = new();
    public RectangleF Bounds;

    public int Number => Hs?.Index ?? Ss!.Index;
    public string Label => $"P{Number}";
    public string Key => $"port:{Owner.Key}|{(Hs?.Index ?? 0)}|{(Ss?.Index ?? 0)}";

    public IEnumerable<UsbPort> Lanes
    {
        get
        {
            if (Hs != null) yield return Hs;
            if (Ss != null) yield return Ss;
        }
    }

    public bool AnyConnected => Lanes.Any(l => l.Connected);
    public bool AllEmpty => Lanes.All(l => l.Empty);
    public bool PropsOk => Lanes.Any(l => l.PropsOk);
    public bool UserConnectable => Lanes.Any(l => l.UserConnectable);
    public bool TypeC => Lanes.Any(l => l.TypeC);

    /// <summary>Boş/bağlı dışındaki durum (aşırı akım, numaralandırma hatası, okunamadı…).</summary>
    public string? Failure
    {
        get
        {
            foreach (var l in Lanes)
                if (!l.InfoOk || l.ConnectionStatus >= 2) return UsbTopology.StatusText(l);
            return null;
        }
    }
}

public sealed class PHub : PNode
{
    public required List<UsbHub> Halves;
    public bool IsRoot;
    public DeviceInfo? Controller;
    public List<PPort> Ports = new();
    public RectangleF HeaderBounds, SummaryRow;

    public UsbHub Main => Halves[0];
    public string Key => "hub:" + Main.InstanceId;

    public UsbPort? UplinkSs => Halves.Select(h => h.Upstream).FirstOrDefault(u => u != null && UsbPhysical.IsSsLane(u));
    public UsbPort? UplinkHs => Halves.Select(h => h.Upstream).FirstOrDefault(u => u != null && !UsbPhysical.IsSsLane(u));
    public UsbPort? Uplink => UplinkSs is { Connected: true } ss ? ss : UplinkHs ?? UplinkSs;

    public string Title => IsRoot ? Controller?.Name ?? Main.Name : (Halves.FirstOrDefault(h => h.HubType == 3) ?? Main).Name;

    public string Kind
    {
        get
        {
            if (IsRoot) return L.T("Kök hub · ", "Root hub · ") + Main.Name;
            if (Halves.Count == 2) return L.T("USB 3.x hub (USB 2 + USB 3 yarıları birleşik)", "USB 3.x hub (USB 2 + USB 3 halves merged)");
            if (Main.HubType == 3) return L.T("USB 3.x hub (yalnız USB 3 yarısı görünüyor)", "USB 3.x hub (only the USB 3 half is visible)");
            if (Main.Upstream is { SSCapable: true }) return L.T("USB 3.x hub — USB 2 hızında çalışıyor", "USB 3.x hub — running at USB 2 speed");
            return UsbTopology.HubTypeText(Main);
        }
    }

    public string VidPid => string.Join(" + ", Halves
        .Select(h => h.Upstream)
        .Where(u => u is { Connected: true })
        .Select(u => $"{u!.Vid:X4}:{u.Pid:X4}")
        .Distinct());
}

public static class UsbPhysical
{
    public static bool IsSsLane(UsbPort p) => p.V2Ok ? p.PortUsb3 && !p.PortUsb2 : p.Hub.HubType == 3;

    public static List<PHub> Build(UsbScan scan)
    {
        var visited = new HashSet<UsbHub>();
        var result = new List<PHub>();
        foreach (var root in scan.Roots)
        {
            var ph = BuildHub(new List<UsbHub> { root }, visited);
            ph.IsRoot = true;
            ph.Controller = root.Controller;
            result.Add(ph);
        }
        // Köke bağlanamayan hub kalırsa (beklenmez) gizlenmez, ayrı kök olarak gösterilir.
        foreach (var h in scan.Hubs.Values.Where(h => !visited.Contains(h)).ToList())
        {
            if (visited.Contains(h)) continue;
            var ph = BuildHub(new List<UsbHub> { h }, visited);
            result.Add(ph);
        }
        return result;
    }

    /// <summary>SuperSpeed hub'ın USB 2 yarısı: portlarının çoğunun gösterdiği eş hub.</summary>
    private static UsbHub? TwinOf(UsbHub ss) => ss.Ports
        .Select(p => p.CompanionHub)
        .Where(c => c != null && c != ss)
        .GroupBy(c => c)
        .OrderByDescending(g => g.Count())
        .FirstOrDefault()?.Key;

    private static PHub BuildHub(List<UsbHub> halves, HashSet<UsbHub> visited)
    {
        foreach (var h in halves) visited.Add(h);
        var ph = new PHub { Halves = halves };

        var all = halves.SelectMany(h => h.Ports).ToList();
        var used = new HashSet<UsbPort>();
        foreach (var p in all.Where(IsSsLane))
        {
            UsbPort? partner = null;
            if (p.CompanionPort != 0 && p.CompanionHub != null && halves.Contains(p.CompanionHub))
                partner = p.CompanionHub.Ports.FirstOrDefault(q => q.Index == p.CompanionPort && !IsSsLane(q) && !used.Contains(q));
            used.Add(p);
            if (partner != null) used.Add(partner);
            ph.Ports.Add(new PPort { Owner = ph, Ss = p, Hs = partner });
        }
        foreach (var p in all.Where(p => !used.Contains(p)))
            ph.Ports.Add(IsSsLane(p) ? new PPort { Owner = ph, Ss = p } : new PPort { Owner = ph, Hs = p });

        ph.Ports.Sort((a, b) =>
        {
            int c = (a.Hs is null).CompareTo(b.Hs is null);
            return c != 0 ? c : a.Number.CompareTo(b.Number);
        });

        foreach (var pp in ph.Ports) pp.Children = BuildChildren(pp, visited);
        return ph;
    }

    private static List<PNode> BuildChildren(PPort pp, HashSet<UsbHub> visited)
    {
        var list = new List<PNode>();
        var ssChild = pp.Ss?.ChildHub;
        var hsChild = pp.Hs?.ChildHub;

        if (ssChild != null && !visited.Contains(ssChild))
        {
            var twin = TwinOf(ssChild);
            if (twin != null && twin == hsChild && !visited.Contains(twin))
            {
                list.Add(BuildHub(new List<UsbHub> { ssChild, twin }, visited));
                hsChild = null;
            }
            else list.Add(BuildHub(new List<UsbHub> { ssChild }, visited));
        }
        else if (pp.Ss is { Connected: true } ss && ssChild is null)
            list.Add(new PDevice { Port = ss });

        if (hsChild != null && !visited.Contains(hsChild))
            list.Add(BuildHub(new List<UsbHub> { hsChild }, visited));
        else if (pp.Hs is { Connected: true } hs && pp.Hs.ChildHub is null)
            list.Add(new PDevice { Port = hs });

        return list;
    }

    public static IEnumerable<PHub> AllHubs(IEnumerable<PHub> roots)
    {
        foreach (var r in roots)
        {
            yield return r;
            foreach (var c in AllHubs(r.Ports.SelectMany(p => p.Children).OfType<PHub>())) yield return c;
        }
    }

    public static IEnumerable<PDevice> AllDevices(IEnumerable<PHub> roots) =>
        AllHubs(roots).SelectMany(h => h.Ports).SelectMany(p => p.Children).OfType<PDevice>();
}
