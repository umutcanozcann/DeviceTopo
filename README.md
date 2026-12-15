# DeviceTopo

Windows 10/11 için canlı aygıt ve USB bağlantı topolojisi görüntüleyicisi.

## İndir — v1.2.0 (Windows x64)

- [Kurulum paketi](https://github.com/umutcanozcann/DeviceTopo/releases/download/v1.2.0/DeviceTopoUSB_Kurulum_1.2.0.exe) — SHA-256: `4afbd444d72888d888ecf579e02e1c49ccccba05c34bf92d0f048bb70b47ac03`
- [Bağımsız çalıştırılabilir dosya](https://github.com/umutcanozcann/DeviceTopo/releases/download/v1.2.0/DeviceTopo.exe) — SHA-256: `99605885231f9e75951bd7bc2f88836ce027836568ae7b066116794c5a76330a`

Her ikisi de .NET çalışma zamanı gerektirmeyen Windows x64 derlemeleridir. Dijital olarak imzalanmamışlardır; Windows SmartScreen uyarısı gösterebilir. [Sürüm sayfası](https://github.com/umutcanozcann/DeviceTopo/releases/tag/v1.2.0).

- Aygıt ağacını, bağlantı konumlarını ve değişiklik günlüğünü gösterir.
- USB denetleyicilerini, hub'ları, portları ve bağlı aygıtları görsel şemada gösterir.
- USB bağlantı standardını ve ölçülebilen veri akışını görüntüler; USB ağ aygıtı hız sorgusu varsayılan olarak kapalıdır.
- Görünümü PNG olarak ve aygıt listesini dışa aktarabilir.

## Gereksinimler

Windows x64 ve .NET 9 SDK (kaynak koddan derleme için). Uygulama Windows Forms ve Windows aygıt API'lerini kullanır; diğer işletim sistemlerinde çalışmaz.

```powershell
dotnet build .\DeviceTopo.csproj -c Release
dotnet run --project .\DeviceTopo.csproj -c Release
```

Bağımsız kurulum paketi üretmek için Windows'ta `Kurulum\kurulum_olustur.ps1` çalıştırın. Betik uygulamayı `win-x64` için yayımlar, .NET Framework derleyicisi ile kurulum programını oluşturur ve `dist\DeviceTopoUSB_Kurulum_1.2.0.exe` dosyasını üretir.

> `--teshis` ve `--oku` seçenekleri tanılama/yük sınaması içindir. `--oku` seçili disklerden yoğun okuma yapabilir; üretim sisteminde dikkatsizce çalıştırmayın. Tanılama günlükleri ve yerel derleme çıktıları depoya dahil edilmez.

Sürüm: 1.2.0. Lisans ayrıca belirtilmemiştir; kaynak kodun açık yayımlanması kullanım/yeniden dağıtım izni anlamına gelmez.
