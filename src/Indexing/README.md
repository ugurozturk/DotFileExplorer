# Dosya adı indeksi

İlk kullanımda Ayarlar → İndeksleme bölümünden klasör ekleyip kaydedin. Ana penceredeki **Ara** düğmesi veya Ctrl+F (macOS’ta Cmd+F) tüm seçili köklerde arama yapar. Bir veya iki karakterlik sorgular adın başında eşleşir. Daha uzun sorgular adın içinde de eşleşir.

## Süreçler ve veri

- Desktop, ayarları kaydeder ve aynı çalıştırılabilir dosyayı `--indexer` ile arayüzsüz bir süreç olarak başlatır. Oturum açılış kaydını `LoginRegistration` yönetir. Desktop kapandığında indeksleyici çalışmaya devam eder.
- `IndexerHost`, kullanıcı verisi altındaki `DotFileExplorer/Index/worker.lock` dosyasını tek yazıcı için kilitler. Kontrol komutları kullanıcıya özel bir named pipe üzerinden iletilir. Protokolde ilk bayt sürüm, ikinci bayt komuttur. Yanıt JSON biçiminde `IndexStatus` içerir.
- Dosya adları, yollar, tür ve gizlilik bilgisi `Index/index.db` içinde saklanır. Gizli girdiler de indekse yazılır. Arama sırasında görünüm ayarına göre filtrelenir. Dosya içeriği okunmaz. Dizin bağlantıları takip edilmez.
- Masaüstü salt okunur SQLite bağlantısı kullanır. Yazma işlemlerini indeksleyici yürütür. Kaydedilen kökler değiştiğinde servis yeniden başlatılır. İndeksleme kapalıyken `--prune-index` kaldırılan kökleri temizleyip çıkar.
- Servis başlangıcında ve 30 dakikada bir dizinler diskle karşılaştırılır. Kuyruk bellektedir. Yarım kalan işlemleri açılış taraması telafi eder. Duraklatma yalnızca çalışan süreç için geçerlidir.

## Yeni iş ekleme

1. Core içindeki iş sözleşmelerine `IIndexJob` uygulayan bir record ekleyin. Eşitlik, kuyrukta hangi bildirimlerin birleştirileceğini belirler. Önceliği `Live`, `Normal` veya `Maintenance` olarak seçin.
2. `IIndexJobHandler<T>` uygulamasını yazın. Aynı olay birden fazla kez veya geç gelebilir. Değişiklikleri uygularken diskteki son durumu doğrulayın. Yan etkileri `Handle` içinde tamamlayın. Dönen koleksiyonu yalnızca takip işlerini üretmek için kullanın.
3. Handler’ı `IndexServices.AddIndexing` içinde kaydedin ve dispatcher’a `Register<T>` ile bağlayın. İzleyici veya zamanlayıcı işlerini `IIndexJobQueue.Enqueue` üzerinden gönderin.
4. Handler için tekrar, iptal ve hata senaryolarını test edin. Kuyruk kapasitesini aşan olayları doğrulama taramasının telafi edebildiğini kontrol edin.

Tek tüketici kendi kuyruğunda boş yer beklemez. Tarama alt işleri bir yığın üzerinden derinlik öncelikli yürütülür. Aralarda en fazla sekiz canlı olay işlenir. Durum sayacı kuyruktaki işleri ve etkin işi gösterir. Henüz keşfedilmemiş dizinleri içermez.

## Depolama değişiklikleri

SQLite şema sürümü `PRAGMA user_version` ile izlenir. Şema değiştiğinde önceki sürümden geçişi aynı transaction içinde uygulayın. İsim normalizasyonu değişirse kayıtlı arama anahtarlarını ve FTS indeksini de yenileyin. Mevcut veritabanını yeniden açma ve önceki sürümden geçiş testlerini ekleyin.

Depo kökünde `dotnet test DotFileExplorer.slnx --filter FullyQualifiedName~IndexingTests` ile indeksleme testlerini çalıştırabilirsiniz. 100.000 kayıtlık ölçümün sürelerini görmek için `--logger "console;verbosity=detailed"` ekleyin.
