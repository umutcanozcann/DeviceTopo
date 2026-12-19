namespace DeviceTopo;

/// <summary>Ağaçtaki tek aygıt. Okunamayan alan null kalır.</summary>
public sealed record DeviceInfo(
    string Id,
    string? ParentId,
    string? Name,
    string? Class,
    Guid? ClassGuid,
    string? Location,
    uint Status,
    uint Problem)
{
    public bool HasProblem => (Status & Native.DN_HAS_PROBLEM) != 0;
    public bool Started => (Status & Native.DN_STARTED) != 0;
}

public sealed record TopologyDiff(
    List<DeviceInfo> Added,
    List<DeviceInfo> Removed,
    List<(DeviceInfo Old, DeviceInfo New)> Changed);

public static class Topology
{
    /// <summary>
    /// O an bağlı (present) aygıtları kökten başlayarak dolaşır.
    /// Liste ön-sıralıdır: her aygıt, üst aygıtından sonra gelir.
    /// </summary>
    public static List<DeviceInfo> Scan()
    {
        var list = new List<DeviceInfo>(512);
        if (Native.CM_Locate_DevNodeW(out uint root, null, 0) != Native.CR_SUCCESS) return list;

        var stack = new Stack<(uint Inst, string? ParentId)>();
        stack.Push((root, null));
        while (stack.Count > 0)
        {
            var (inst, parentId) = stack.Pop();
            var info = Read(inst, parentId);
            if (info is null) continue; // dolaşma sırasında çıkarılmış aygıt
            list.Add(info);

            if (Native.CM_Get_Child(out uint child, inst, 0) != Native.CR_SUCCESS) continue;
            var children = new List<uint> { child };
            while (Native.CM_Get_Sibling(out uint sib, child, 0) == Native.CR_SUCCESS)
            {
                children.Add(sib);
                child = sib;
            }
            for (int i = children.Count - 1; i >= 0; i--) stack.Push((children[i], info.Id));
        }
        return list;
    }

    private static DeviceInfo? Read(uint inst, string? parentId)
    {
        string? id = Native.GetDeviceId(inst);
        if (id is null) return null;

        string? name = Native.GetString(inst, Native.FriendlyName)
                       ?? Native.GetString(inst, Native.Name)
                       ?? Native.GetString(inst, Native.DeviceDesc);
        Native.CM_Get_DevNode_Status(out uint status, out uint problem, inst, 0);

        return new DeviceInfo(
            id,
            parentId,
            name,
            Native.GetString(inst, Native.Class),
            Native.GetProperty(inst, Native.ClassGuid) as Guid?,
            Native.GetString(inst, Native.LocationInfo),
            status,
            problem);
    }

    public static TopologyDiff Diff(IReadOnlyDictionary<string, DeviceInfo> old, IReadOnlyList<DeviceInfo> now)
    {
        var added = new List<DeviceInfo>();
        var changed = new List<(DeviceInfo, DeviceInfo)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in now)
        {
            seen.Add(d.Id);
            if (!old.TryGetValue(d.Id, out var prev)) added.Add(d);
            else if (prev != d) changed.Add((prev, d));
        }
        var removed = old.Values.Where(d => !seen.Contains(d.Id)).ToList();
        return new TopologyDiff(added, removed, changed);
    }

    /// <summary>Seçili aygıtın ayrıntı satırları. Değeri olmayan alan "yok" yazılır.</summary>
    public static List<(string Label, string Value)> Details(DeviceInfo d, int childCount)
    {
        var rows = new List<(string, string)>();
        void Add(string label, object? v) => rows.Add((label, Format(v)));

        bool live = Native.CM_Locate_DevNodeW(out uint inst, d.Id, 0) == Native.CR_SUCCESS;
        object? P(in DEVPROPKEY k) => live ? Native.GetProperty(inst, k) : null;

        Add(L.T("Ad", "Name"), d.Name);
        Add(L.T("Aygıt örnek yolu", "Device instance path"), d.Id);
        Add(L.T("Üst aygıt", "Parent device"), d.ParentId);
        Add(L.T("Alt aygıt sayısı", "Child devices"), childCount);
        Add(L.T("Sınıf", "Class"), d.Class);
        Add(L.T("Sınıf GUID", "Class GUID"), d.ClassGuid);
        Add(L.T("Üretici", "Manufacturer"), P(Native.Manufacturer));
        Add(L.T("Aygıt açıklaması", "Device description"), P(Native.DeviceDesc));
        Add(L.T("Veri yolunun bildirdiği ad", "Bus-reported name"), P(Native.BusReportedDeviceDesc));
        Add(L.T("Konum bilgisi", "Location info"), d.Location);
        Add(L.T("Konum yolları", "Location paths"), P(Native.LocationPaths));
        Add(L.T("Adres", "Address"), P(Native.Address));
        Add(L.T("Numaralandırıcı", "Enumerator"), P(Native.EnumeratorName));
        Add(L.T("Donanım kimlikleri", "Hardware IDs"), P(Native.HardwareIds));
        Add(L.T("Hizmet (sürücü)", "Service (driver)"), P(Native.Service));
        Add(L.T("Sürücü sağlayıcı", "Driver provider"), P(Native.DriverProvider));
        Add(L.T("Sürücü sürümü", "Driver version"), P(Native.DriverVersion));
        Add(L.T("Sürücü tarihi", "Driver date"), P(Native.DriverDate));
        Add(L.T("Kapsayıcı kimliği", "Container ID"), P(Native.ContainerId));
        Add(L.T("PDO adı", "PDO name"), P(Native.PdoName));
        Add(L.T("İlk kurulum", "First installed"), P(Native.FirstInstallDate));
        Add(L.T("Son bağlanma", "Last arrival"), P(Native.LastArrivalDate));
        Add(L.T("Durum", "Status"), StatusText(d));
        Add(L.T("Durum bayrakları", "Status flags"), $"0x{d.Status:X8}");
        Add(L.T("Çıkarılabilir", "Removable"), (d.Status & Native.DN_REMOVABLE) != 0);
        return rows;
    }

    public static string StatusText(DeviceInfo d)
    {
        if (d.HasProblem) return L.T($"Sorun kodu {d.Problem}", $"Problem code {d.Problem}") + ProblemName(d.Problem);
        return d.Started ? L.T("Çalışıyor", "Running") : L.T("Başlatılmamış", "Not started");
    }

    private static string ProblemName(uint code) => code switch
    {
        10 => L.T(" (başlatılamadı)", " (cannot start)"),
        22 => L.T(" (devre dışı)", " (disabled)"),
        24 => L.T(" (aygıt yok / düzgün çalışmıyor)", " (not present / not working properly)"),
        28 => L.T(" (sürücü yüklü değil)", " (driver not installed)"),
        43 => L.T(" (aygıt sorun bildirdi)", " (device reported a problem)"),
        _ => "",
    };

    /// <summary>Değeri olmayan alan için: "yok" / "none".</summary>
    public static string None => L.T("yok", "none");

    private static string Format(object? v) => v switch
    {
        null => None,
        string s => s.Length == 0 ? None : s,
        string[] a => a.Length == 0 ? None : string.Join("\r\n", a),
        Guid g => g.ToString("B"),
        DateTime t => t.ToString(L.DateTimeFormat),
        bool b => b ? L.T("Evet", "Yes") : L.T("Hayır", "No"),
        _ => v.ToString() ?? None,
    };
}
