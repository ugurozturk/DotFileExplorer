# DotFileExplorer

Bu projenin kodları GitHub'da herkese açık bir depoya gönderiliyor. Bu yönergeler deponun tamamı için geçerlidir.

## Gizli bilgileri koruma

- Kaynak koda, yapılandırma dosyalarına, test verilerine, belgelere veya commit mesajlarına parola, API anahtarı, erişim belirteci, özel anahtar ya da kimlik bilgisi içeren bağlantı dizesi ekleme.
- Uygulama bir gizli değere ihtiyaç duyarsa değeri çalışma anında ortam değişkeninden veya bir gizli bilgi yöneticisinden oku. Örneklerde `YOUR_API_KEY` gibi açıkça temsili değerler kullan.
- Commit öncesinde `git diff --cached` ile gönderilecek içeriği incele. Özellikle yeni dosyaları, `.env` dosyalarını ve IDE ayarlarını kontrol et.

## Proje üzerinde çalışma

- Dizin listeleme mantığı `src/Core`, masaüstü arayüzü `src/Desktop`, testler `tests/DotFileExplorer.Tests` altında bulunur.
- Depo kökünde `dotnet build DotFileExplorer.slnx` ile çözümü derle ve `dotnet test DotFileExplorer.slnx` ile testleri çalıştır. Gerekli .NET SDK sürümü `global.json` dosyasında belirtilir.
