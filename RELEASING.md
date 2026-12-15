# Yeni sürüm yayımlama

İlk sürümden önce `.github/workflows/release.yml` ve `.github/package.sh` dosyalarını
`main` dalına gönderin. GitHub Actions etkin olmalı. Depoda **Immutable releases**
açıksa yayımdan sonra dosya eklenemediği için bu akış uygun değildir.

1. GitHub'da **Releases → Draft a new release** sayfasını açın.
2. **Choose a tag** alanında örneğin `v0.1.0` yazıp yeni etiket oluşturun.
   **Target** olarak yayımlamak istediğiniz kodu içeren `main` dalını seçin.
3. Başlığı ve sürüm notlarını girin. **Attach binaries** alanını boş bırakın.
4. **Publish release** düğmesine basın. Taslak kaydetmek veya yalnızca etiket
   oluşturmak paketlemeyi başlatmaz. Ön sürüm yayımlamak da akışı başlatır.
5. **Actions → Release** altında çalışmayı takip edin. Derleme, testler ve
   tüm paketler başarıyla tamamlandığında arşivler sürümün **Assets** bölümüne eklenir.

| Platform | Arşiv |
| --- | --- |
| Windows x64 | `DotFileExplorer-win-x64.zip` |
| macOS Apple Silicon | `DotFileExplorer-osx-arm64.tar.gz` |
| macOS Intel | `DotFileExplorer-osx-x64.tar.gz` |
| Linux x64 | `DotFileExplorer-linux-x64.tar.gz` |

Arşivi tamamen çıkarın. Windows'ta `DotFileExplorer.exe`, macOS ve Linux'ta
`./DotFileExplorer` çalıştırın. .NET çalışma zamanı pakete dahildir.
Paketler imzasızdır. macOS için bir `.app` oluşturulmaz.

Sürüm paketlerden önce görünür. Geçici bir hata olursa **Actions → Release**
altından ilgili çalışmayı açıp **Re-run jobs** seçeneğini kullanın.
Yeniden çalıştırma aynı etiketteki kodu derler ve aynı adlı arşivleri değiştirir.
Kod düzeltmesi gerekiyorsa yeni bir sürüm etiketi kullanın.
