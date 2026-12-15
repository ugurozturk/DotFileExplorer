# Yeni sürüm yayımlama

Yayımlamak istediğiniz değişiklikleri ve güncel iş akışını
`main` dalına gönderin. GitHub Actions etkin olmalı. Depoda **Immutable releases**
açıksa yayımdan sonra dosya eklenemediği için bu akış uygun değildir.

1. GitHub'da **Releases → Draft a new release** sayfasını açın.
2. **Choose a tag** alanında örneğin `v0.1.0` yazıp yeni etiket oluşturun.
   **Target** olarak yayımlamak istediğiniz kodu içeren `main` dalını seçin.
3. Başlığı ve sürüm notlarını girin. **Attach binaries** alanını boş bırakın.
4. **Publish release** düğmesine basın. Taslak kaydetmek veya yalnızca etiket
   oluşturmak paketlemeyi başlatmaz. Ön sürüm yayımlamak da akışı başlatır.
5. **Actions → Release** altında çalışmayı takip edin. Derleme, testler ve
   tüm paketler başarıyla tamamlandığında dosyalar sürümün **Assets** bölümüne eklenir.

| Platform | İndirilecek dosya | Çalıştırma |
| --- | --- | --- |
| Windows x64 | `DotFileExplorer-win-x64.exe` | Doğrudan çalıştırın. Kurulum gerekmez. |
| macOS Apple Silicon | `DotFileExplorer-osx-arm64.dmg` | DMG’yi açıp `DotFileExplorer.app` paketini Applications kısayoluna sürükleyin. |
| macOS Intel | `DotFileExplorer-osx-x64.dmg` | DMG’yi açıp `DotFileExplorer.app` paketini Applications kısayoluna sürükleyin. |
| Linux x64 | `DotFileExplorer-linux-x64.tar.gz` | Arşivi çıkarıp klasör içinde `./DotFileExplorer` çalıştırın. |

Her sürümde dört paketin SHA256 değerlerini içeren `SHA256SUMS.txt` dosyası da
yayımlanır. İndirdiğiniz paketle bu dosyayı aynı klasöre kaydedin. Örneğin
Apple Silicon paketini doğrulamak için o klasörde şu komutu çalıştırın.

```bash
grep '  DotFileExplorer-osx-arm64\.dmg$' SHA256SUMS.txt | shasum -a 256 -c -
```

Sonuç `DotFileExplorer-osx-arm64.dmg: OK` olmalıdır. Intel için komuttaki
`arm64` kısmını `x64` olarak değiştirin.

.NET çalışma zamanı paketlere dahildir. Windows dosyası imzasızdır.
macOS uygulaması yerel (ad hoc) imzalıdır. Apple Developer ID ile imzalanmadığı
ve Apple tarafından onaylanmadığı için macOS açılışı engelleyebilir.

Paketleme macOS üzerinde çalışır. GitHub Actions, DMG düzeni için `dmgbuild`
aracını geçici bir Python ortamına kurar. Pencere düzeni `.github/dmg-settings.py`
dosyasında tanımlıdır. Uygulama ve disk simgesi olarak
`src/Desktop/Assets/DotFileExplorer.icns` kullanılır.

`v1.2.3` biçimindeki etiketler uygulamanın
sürüm numarasını belirler. Paketleme biçimi değiştiğinde güncel kodu içeren
yeni bir etiketle sürüm yayımlayın.

Sürüm paketlerden önce görünür. Geçici bir hata olursa **Actions → Release**
altından ilgili çalışmayı açıp **Re-run jobs** seçeneğini kullanın.
Yeniden çalıştırma aynı etiketteki kodu derler ve aynı adlı dosyaları değiştirir.
Kod düzeltmesi gerekiyorsa yeni bir sürüm etiketi kullanın.
