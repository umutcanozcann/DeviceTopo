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

        Add("Ad", d.Name);
        Add("Aygıt örnek yolu", d.Id);
        Add("Üst aygıt", d.ParentId);
        Add("Alt aygıt sayısı", childCount);
        Add("Sınıf", d.Class);
        Add("Sınıf GUID", d.ClassGuid);
        Add("Üretici", P(Native.Manufacturer));
        Add("Aygıt açıklaması", P(Native.DeviceDesc));
        Add("Veri yolunun bildirdiği ad", P(Native.BusReportedDeviceDesc));
        Add("Konum bilgisi", d.Location);
        Add("Konum yolları", P(Native.LocationPaths));
        Add("Adres", P(Native.Address));
        Add("Numaralandırıcı", P(Native.EnumeratorName));
        Add("Donanım kimlikleri", P(Native.HardwareIds));
        Add("Hizmet (sürücü)", P(Native.Service));
        Add("Sürücü sağlayıcı", P(Native.DriverProvider));
        Add("Sürücü sürümü", P(Native.DriverVersion));
        Add("Sürücü tarihi", P(Native.DriverDate));
        Add("Kapsayıcı kimliği", P(Native.ContainerId));
        Add("PDO adı", P(Native.PdoName));
        Add("İlk kurulum", P(Native.FirstInstallDate));
        Add("Son bağlanma", P(Native.LastArrivalDate));
        Add("Durum", StatusText(d));
        Add("Durum bayrakları", $"0x{d.Status:X8}");
        Add("Çıkarılabilir", (d.Status & Native.DN_REMOVABLE) != 0);
        return rows;
    }

    public static string StatusText(DeviceInfo d)
    {
        if (d.HasProblem) return $"Sorun kodu {d.Problem}{ProblemName(d.Problem)}";
        return d.Started ? "Çalışıyor" : "Başlatılmamış";
    }

    private static string ProblemName(uint code) => code switch
    {
        10 => " (başlatılamadı)",
        22 => " (devre dışı)",
        24 => " (aygıt yok / düzgün çalışmıyor)",
        28 => " (sürücü yüklü değil)",
        43 => " (aygıt sorun bildirdi)",
        _ => "",
    };

    private static string Format(object? v) => v switch
    {
        null => "yok",
        string s => s.Length == 0 ? "yok" : s,
        string[] a => a.Length == 0 ? "yok" : string.Join("\r\n", a),
        Guid g => g.ToString("B"),
        DateTime t => t.ToString("dd.MM.yyyy HH:mm:ss"),
        bool b => b ? "Evet" : "Hayır",
        _ => v.ToString() ?? "yok",
    };
}
