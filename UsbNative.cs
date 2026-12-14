using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DeviceTopo;

/// <summary>
/// USB hub sürücüsüne yalnız SORGU IOCTL'leri. Hepsi hub'ın önbelleğindeki bilgiyi döndürür;
/// aygıta veri yolu üzerinden istek (GET_DESCRIPTOR vb.) gönderilmez, port sıfırlama/çevrim çağrısı yoktur.
/// Kodlar ve yapı düzenleri: Windows SDK 10.0.26100 usbiodef.h / usbioctl.h / usbspec.h / ntdddisk.h.
/// </summary>
internal static class UsbNative
{
    private static uint CtlCode(uint deviceType, uint function, uint method, uint access) =>
        (deviceType << 16) | (access << 14) | (function << 2) | method;

    private const uint FILE_DEVICE_UNKNOWN = 0x22;   // FILE_DEVICE_USB == FILE_DEVICE_UNKNOWN
    private const uint FILE_DEVICE_DISK = 0x07;
    private const uint METHOD_BUFFERED = 0;
    private const uint FILE_ANY_ACCESS = 0;

    private static uint UsbCtl(uint id) => CtlCode(FILE_DEVICE_UNKNOWN, id, METHOD_BUFFERED, FILE_ANY_ACCESS);

    public static readonly uint IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX = UsbCtl(274);
    public static readonly uint IOCTL_USB_GET_NODE_CONNECTION_DRIVERKEY_NAME = UsbCtl(264);
    public static readonly uint IOCTL_USB_GET_HUB_INFORMATION_EX = UsbCtl(277);
    public static readonly uint IOCTL_USB_GET_PORT_CONNECTOR_PROPERTIES = UsbCtl(278);
    public static readonly uint IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX_V2 = UsbCtl(279);
    public static readonly uint IOCTL_USB_GET_NODE_CONNECTION_SUPERSPEEDPLUS_INFORMATION = UsbCtl(289);
    public static readonly uint IOCTL_DISK_PERFORMANCE = CtlCode(FILE_DEVICE_DISK, 0x0008, METHOD_BUFFERED, FILE_ANY_ACCESS);

    public static readonly Guid GUID_DEVINTERFACE_USB_HUB = new("f18a0e88-c30c-11d0-8815-00a0c906bed8");
    public static readonly Guid GUID_DEVINTERFACE_DISK = new("53f56307-b6bf-11d0-94f2-00a0c91efb8b");

    public static readonly DEVPROPKEY InstanceId = new("78c34fc8-104a-4aca-9ea4-524d52996e57", 256);
    public static readonly DEVPROPKEY Driver = new("a45c254e-df1c-4efd-8020-67d146a850e0", 11);

    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2;
    private const uint OPEN_EXISTING = 3;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inSize,
        byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_List_SizeW(out uint len, in Guid cls, string? deviceId, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_ListW(in Guid cls, string? deviceId, [Out] char[] buffer, uint len, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_PropertyW(string path, in DEVPROPKEY key, out uint type,
        [Out] byte[]? buffer, ref uint size, uint flags);

    /// <summary>Var olan (present) arayüz yolları. deviceId verilirse yalnız o aygıtınkiler.</summary>
    public static string[] GetInterfaces(Guid cls, string? deviceId)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (CM_Get_Device_Interface_List_SizeW(out uint len, cls, deviceId, 0) != Native.CR_SUCCESS || len <= 1)
                return Array.Empty<string>();
            var buf = new char[len];
            uint rc = CM_Get_Device_Interface_ListW(cls, deviceId, buf, len, 0);
            if (rc == Native.CR_BUFFER_SMALL) continue; // arada aygıt eklendi
            if (rc != Native.CR_SUCCESS) return Array.Empty<string>();
            return new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }
        return Array.Empty<string>();
    }

    public static string? GetInterfaceInstanceId(string path)
    {
        uint size = 1024;
        var buf = new byte[size];
        if (CM_Get_Device_Interface_PropertyW(path, InstanceId, out _, buf, ref size, 0) != Native.CR_SUCCESS) return null;
        return Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
    }

    public static SafeFileHandle? OpenHub(string path)
    {
        Interlocked.Increment(ref OpenCount);
        var h = CreateFileW(path, GENERIC_WRITE, FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (!h.IsInvalid) return h;
        h.Dispose();
        h = CreateFileW(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (!h.IsInvalid) return h;
        h.Dispose();
        return null;
    }

    /// <summary>Erişim hakkı istemeden (0) açar: yalnız sorgu IOCTL'leri için; okuma/yazma yapılamaz.</summary>
    public static SafeFileHandle? OpenNoAccess(string path)
    {
        Interlocked.Increment(ref OpenCount);
        var h = CreateFileW(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (!h.IsInvalid) return h;
        h.Dispose();
        return null;
    }

    /// <summary>Aynı tampon hem giriş hem çıkış (METHOD_BUFFERED). Başarısızsa null.</summary>
    /// <summary>Gönderilen IOCTL sayısı (doğrulama dökümü için).</summary>
    public static long IoctlCount;

    /// <summary>Açılan hub/disk tutamacı sayısı (doğrulama dökümü için).</summary>
    public static long OpenCount;

    public static byte[]? Ioctl(SafeFileHandle h, uint code, byte[] buf, out int returned)
    {
        Interlocked.Increment(ref IoctlCount);
        if (DeviceIoControl(h, code, buf, buf.Length, buf, buf.Length, out returned, IntPtr.Zero)) return buf;
        returned = 0;
        return null;
    }

    public static string ReadWString(byte[] buf, int offset, int byteLen)
    {
        byteLen = Math.Max(0, Math.Min(byteLen, buf.Length - offset));
        return Encoding.Unicode.GetString(buf, offset, byteLen).TrimEnd('\0');
    }
}
