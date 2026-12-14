# DeviceTopo

Windows 10/11 için canlı aygıt ve USB bağlantı topolojisi görüntüleyicisi.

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
