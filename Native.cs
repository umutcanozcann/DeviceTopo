using System.Runtime.InteropServices;
using System.Text;

namespace DeviceTopo;

[StructLayout(LayoutKind.Sequential)]
internal struct DEVPROPKEY
{
    public Guid FmtId;
    public uint Pid;

    public DEVPROPKEY(string fmtId, uint pid)
    {
        FmtId = new Guid(fmtId);
        Pid = pid;
    }
}

/// <summary>cfgmgr32 / setupapi çağrıları ve devpkey.h özellik anahtarları.</summary>
internal static class Native
{
    public const uint CR_SUCCESS = 0x00;
    public const uint CR_BUFFER_SMALL = 0x1A;

    public const uint DN_STARTED = 0x00000008;
    public const uint DN_HAS_PROBLEM = 0x00000400;
    public const uint DN_REMOVABLE = 0x00004000;

    public const int WM_DEVICECHANGE = 0x0219;
    public const int DBT_DEVNODES_CHANGED = 0x0007;

    private const uint DEVPROP_TYPEMOD_LIST = 0x2000;
    private const uint DEVPROP_TYPE_UINT32 = 0x07;
    private const uint DEVPROP_TYPE_GUID = 0x0D;
    private const uint DEVPROP_TYPE_FILETIME = 0x10;
    private const uint DEVPROP_TYPE_BOOLEAN = 0x11;
    private const uint DEVPROP_TYPE_STRING = 0x12;

    private const string DeviceFmt = "a45c254e-df1c-4efd-8020-67d146a850e0";
    private const string DriverFmt = "a8b865dd-2e3d-4094-ad97-e593a70c75d6";
    private const string DateFmt = "83da6326-97a6-4088-9453-a1923f573b29";

    public static readonly DEVPROPKEY Name = new("b725f130-47ef-101a-a5f1-02608c9eebac", 10);
    public static readonly DEVPROPKEY DeviceDesc = new(DeviceFmt, 2);
    public static readonly DEVPROPKEY HardwareIds = new(DeviceFmt, 3);
    public static readonly DEVPROPKEY Service = new(DeviceFmt, 6);
    public static readonly DEVPROPKEY Class = new(DeviceFmt, 9);
    public static readonly DEVPROPKEY ClassGuid = new(DeviceFmt, 10);
    public static readonly DEVPROPKEY Manufacturer = new(DeviceFmt, 13);
    public static readonly DEVPROPKEY FriendlyName = new(DeviceFmt, 14);
    public static readonly DEVPROPKEY LocationInfo = new(DeviceFmt, 15);
    public static readonly DEVPROPKEY PdoName = new(DeviceFmt, 16);
    public static readonly DEVPROPKEY EnumeratorName = new(DeviceFmt, 24);
    public static readonly DEVPROPKEY Address = new(DeviceFmt, 30);
    public static readonly DEVPROPKEY LocationPaths = new(DeviceFmt, 37);
    public static readonly DEVPROPKEY BusReportedDeviceDesc = new("540b947e-8b40-45bc-a8a2-6a0b894cbda2", 4);
    public static readonly DEVPROPKEY ContainerId = new("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c", 2);
    public static readonly DEVPROPKEY DriverDate = new(DriverFmt, 2);
    public static readonly DEVPROPKEY DriverVersion = new(DriverFmt, 3);
    public static readonly DEVPROPKEY DriverProvider = new(DriverFmt, 9);
    public static readonly DEVPROPKEY FirstInstallDate = new(DateFmt, 101);
    public static readonly DEVPROPKEY LastArrivalDate = new(DateFmt, 102);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern uint CM_Locate_DevNodeW(out uint devInst, string? deviceId, uint flags);

    [DllImport("cfgmgr32.dll")]
    public static extern uint CM_Get_Child(out uint child, uint devInst, uint flags);

    [DllImport("cfgmgr32.dll")]
    public static extern uint CM_Get_Sibling(out uint sibling, uint devInst, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_IDW(uint devInst, [Out] char[] buffer, uint bufferLen, uint flags);

    [DllImport("cfgmgr32.dll")]
    public static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_PropertyW(uint devInst, in DEVPROPKEY key, out uint propType,
        [Out] byte[]? buffer, ref uint bufferSize, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    public static extern bool SetupDiLoadClassIcon(in Guid classGuid, out IntPtr largeIcon, out int miniIconIndex);

    [DllImport("user32.dll")]
    public static extern bool DestroyIcon(IntPtr hIcon);

    public static string? GetDeviceId(uint devInst)
    {
        var buf = new char[512];
        if (CM_Get_Device_IDW(devInst, buf, (uint)buf.Length, 0) != CR_SUCCESS) return null;
        int n = Array.IndexOf(buf, '\0');
        return new string(buf, 0, n < 0 ? buf.Length : n);
    }

    /// <summary>Özelliği okur; yoksa ya da okunamazsa null döner (değer uydurulmaz).</summary>
    public static object? GetProperty(uint devInst, in DEVPROPKEY key)
    {
        uint size = 512;
        var buf = new byte[size];
        uint rc = CM_Get_DevNode_PropertyW(devInst, key, out uint type, buf, ref size, 0);
        if (rc == CR_BUFFER_SMALL)
        {
            buf = new byte[size];
            rc = CM_Get_DevNode_PropertyW(devInst, key, out type, buf, ref size, 0);
        }
        if (rc != CR_SUCCESS) return null;

        if (type == DEVPROP_TYPE_STRING)
            return Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
        if (type == (DEVPROP_TYPE_STRING | DEVPROP_TYPEMOD_LIST))
            return Encoding.Unicode.GetString(buf, 0, (int)size)
                .Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (type == DEVPROP_TYPE_GUID && size >= 16)
            return new Guid(buf.AsSpan(0, 16));
        if (type == DEVPROP_TYPE_UINT32 && size >= 4)
            return BitConverter.ToUInt32(buf, 0);
        if (type == DEVPROP_TYPE_FILETIME && size >= 8)
            return DateTime.FromFileTime(BitConverter.ToInt64(buf, 0));
        if (type == DEVPROP_TYPE_BOOLEAN && size >= 1)
            return buf[0] != 0;
        return null;
    }

    public static string? GetString(uint devInst, in DEVPROPKEY key)
    {
        var s = GetProperty(devInst, key) as string;
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }
}
