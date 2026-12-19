using System.Globalization;

namespace DeviceTopo;

/// <summary>
/// Arayüz dili (Türkçe / English). Metinler yerinde çift olarak yazılır: L.T("Türkçe", "English").
/// Seçim HKCU\Software\DeviceTopoUSB "Dil" değerinde tutulur; kayıt yoksa Windows arayüz dili Türkçe ise Türkçe, değilse İngilizce.
/// </summary>
internal static class L
{
    private static bool? _en;

    public static bool En => _en ??= Ayarlar.Dil switch
    {
        "en" => true,
        "tr" => false,
        // Ayar anahtarı önceden varsa uygulama yalnız Türkçeyken kullanılmıştır: dil kendiliğinden değişmez.
        _ => !Ayarlar.AnahtarVar && CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "tr",
    };

    public static string T(string tr, string en) => En ? en : tr;

    /// <summary>Sayı biçimi: Türkçede ondalık virgül, İngilizcede nokta.</summary>
    public static CultureInfo Num => CultureInfo.GetCultureInfo(En ? "en-US" : "tr-TR");

    public static string DateTimeFormat => En ? "yyyy-MM-dd HH:mm:ss" : "dd.MM.yyyy HH:mm:ss";

    /// <summary>Dil değişti (pencereler kendini yeni dille yeniden kurar).</summary>
    public static event Action? Changed;

    public static void Set(bool en)
    {
        if (en == En) return;
        _en = en;
        Ayarlar.Dil = en ? "en" : "tr";
        Changed?.Invoke();
    }

    /// <summary>Araç çubuğu için dil seçici: "🌐 Türkçe ▾" → Türkçe / English.</summary>
    public static ToolStripDropDownButton Picker()
    {
        var b = new ToolStripDropDownButton("🌐 " + (En ? "English" : "Türkçe"))
        {
            Alignment = ToolStripItemAlignment.Right,
            ToolTipText = T("Arayüz dili", "Interface language"),
        };
        AddItems(b.DropDownItems);
        return b;
    }

    /// <summary>Menü için: "Dil / Language" alt menüsü.</summary>
    public static ToolStripMenuItem Menu()
    {
        var m = new ToolStripMenuItem("🌐 " + T("Dil", "Language"));
        AddItems(m.DropDownItems);
        return m;
    }

    private static void AddItems(ToolStripItemCollection items)
    {
        // Dil adları her zaman kendi dilinde yazılır.
        items.Add(new ToolStripMenuItem("Türkçe", null, (_, _) => Set(false)) { Checked = !En });
        items.Add(new ToolStripMenuItem("English", null, (_, _) => Set(true)) { Checked = En });
    }
}
