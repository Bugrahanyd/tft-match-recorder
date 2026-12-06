# TFT Kayıt

TFT maçlarını oyunu kastırmadan kaydeden küçük tepsi programı. Görüntü ekran kartında kodlanır (işlemci video kodlamaz), ses yalnız oyunun kendi sesidir: Spotify ve öteki uygulamalar kayda girmez.

## Ne yapar

- **Oyun açılınca kayıt başlar** (yeni TFT istemcisi `TFTClient-Win64-Shipping.exe`; istemci maçlar arasında açık kaldığı için maç başı/sonu oyunun günlüğünden, `%LOCALAPPDATA%\TFT\Saved\Logs\TFT.log`, okunur), maç bitince bütün maç tek mp4 olur ve sağ altta **"Bu maçı saklayayım mı?"** penceresi çıkar.
  - **Sakla** ya da pencereyi kapatmak: dosya kalır.
  - **Sil**: maç dosyası hemen silinir. O maçta ğ+ü ile alınan klipler kalır.
- **ğ + ü (ikisi birlikte)**: son 2,5 dakika ayrı bir klip olur. Kısa bir "bip" ve küçük bildirim gelir. Tuşlar oyuna da geçer (yutulmaz). Oyun kapalıyken kısayol hiçbir şey yapmaz.
- **Oyun kapalıyken** hiçbir şey kaydetmez, ekran kartını ve işlemciyi kullanmaz.
- Windows açılınca kendiliğinden başlar.

## Tepsi menüsü

Sağ alttaki yuvarlak simge (kayıtta ortası kırmızı). Sağ tık:

- **Durum**: bekliyor / kaydediyor / maç kaydı hazırlanıyor
- **Son 2,5 dk'yı kaydet (ğ+ü)**: kısayolla aynı iş
- **Mikrofonu kaydet**: varsayılan kapalı. Açıksa mikrofon ayrı bir ses izine ("Mikrofon") yazılır, oyun sesine karışmaz. Seçim sonraki maçtan itibaren geçerli olur. Kapalıyken mikrofon hiç açılmaz.
- **Klasörü aç** (çift tık da açar)
- **Çıkış**: maç sürüyorsa kayıt bitirilip saklanır.

## Çıktı

`Videolar\TFT Kayit\` klasörü:

- `2026-12-01_21-03-05_mac.mp4`: bütün maç
- `2026-12-01_21-17-40_klip.mp4`: ğ+ü klibi (yaklaşık 150-152 sn)
- Her birinin yanında aynı adlı `.json`: başlangıç saati, süre, oyun modu (Riot'un yerel maç verisinden, ör. `TFT`), mikrofon var mı. Maç dosyasında `kisayolAnlariSaniye`: maç sırasında ğ+ü'ye basılan anlar (videonun kaçıncı saniyesi); kurguda önemli anları bulmak için.

Video: H.264, 1920×1080, 30 kare/sn sabit (`kareHizi`). Ses: AAC 48 kHz; 1. iz "Oyun", (mikrofon açıksa) 2. iz "Mikrofon".

### Kopmaya karşı bekçi (18 Kas)

Ekran yakalama bazen kopar: UAC "Evet" penceresi, oyunun tam ekran/pencere geçişi, çözünürlük değişmesi, Ctrl+Alt+Del. Eskiden ffmpeg bu durumda kapanmıyor, yalnız sesle devam ediyordu (18 Kas gece maçında 6. dakikadan sonra görüntü yoktu). Şimdi:

- ffmpeg görüntü hatası yazarsa (`AcquireNextFrame failed` vb.) ya da kare sayısı 6 sn ilerlemezse o bölüm kapatılır, hemen yeni bölüm açılır. Kayıp genelde 1-3 sn.
- ffmpeg açılamazsa (ör. UAC ekranı açıkken) maç sürdükçe 1, 2, 5, 10, 10… sn arayla denemeye devam eder; pes etmez. ~40 sn görüntü alınamazsa bir kez bildirim gelir, düzelince "Kayıt yeniden bağlandı".
- Tepside durum: "görüntü yeniden bağlanıyor…" / "kaydediyor".
- Maç sonunda bölümler sırayla tek MP4 olur; her bölüm ses ve görüntü aynı yerde bitecek şekilde kesilir, kayma birikmez. Bozuk bir bölüm atlanır, maçın kalanı kurtulur. `kisayolAnlariSaniye` videonun gerçek saniyesine çevrilir (bölüm arası boşluk sayılmaz); json'da `bolumSayisi` kaç kopma olduğunu gösterir (1 = hiç).
- ğ+ü son saniyelerde kopma olduysa önceki bölümün parçalarını da ekler; klip yine ~150 sn olur.
- Diskte 4 GB'tan az yer kalırsa maç başında/sırasında bir kez uyarır.

Kayıt sürerken parçalar `TFT Kayit\.parcalar\` gizli klasöründe durur. Maç bitince silinir. Program çökerse ya da Windows maç sırasında kapanırsa, bir sonraki açılışta bu parçalar kendiliğinden maç dosyasına çevrilir.

## Ayarlar: `ayarlar.json`

Programın yanında durur, ilk açılışta oluşur. Değiştirdikten sonra programı yeniden başlat (Çıkış, sonra `TftKayit.exe`).

| Ayar | Varsayılan | Ne işe yarar |
|---|---|---|
| `surecAdi` | `TFTClient-Win64-Shipping.exe` (eski LoL istemcisi için `League of Legends.exe`) | Hangi süreç açılınca kayıt başlasın |
| `arabellekSaniye` | `150` | ğ+ü klibinin uzunluğu |
| `kodlayici` | `ddagrab-amf` | `amf-ekran`: en hafif yol (AMD ekran yakalama + AMD kodlayıcı, fare imleci görünmez). `ddagrab-amf`: fare imleci görünür, biraz daha fazla işlemci; oyun penceresi hangi ekrandaysa o çekilir, kodlayıcı o ekranın kartından (AMD → AMF, NVIDIA → NVENC). NVIDIA ekranında kare karttan hiç inmez (işlemci ~%0,3); AMD'de renk dönüşümü işlemcide yapılır (~%8). `ddagrab-nvenc`: aynı, ekran bulunamazsa NVIDIA kodlayıcı |
| `kareHizi` | `30` | Kayıt fps'i. 60'ta oyunla aynı ekran kartını paylaşınca kare kaçırıp takılıyordu (21 Kas); sabit 30 akıcı |
| `kalite` | `22` | Görüntü kalitesi (QP). Küçük sayı daha iyi görüntü, daha büyük dosya. 18-26 arası mantıklı |
| `mikrofonKaydet` | `false` | Menüdeki "Mikrofonu kaydet" ile aynı |
| `mikrofonCihazi` | `""` | Boşsa adında DJI ya da Wireless geçen mikrofon, yoksa Windows'un varsayılan mikrofonu. Bir ad parçası yazılırsa o cihaz |
| `klasor` | `""` | Boşsa `Videolar\TFT Kayit` |
| `sesKaydirmaMs` | `0` | Ses görüntüden önce/sonra geliyorsa düzeltme (+ değer sesi geciktirir) |

Sorun olursa `kayit.log` dosyasına bak.

## Kurulum

```powershell
powershell -ExecutionPolicy Bypass -File kur.ps1
```

Derler, Windows açılışına ekler (`Başlangıç\TFT Kayit.lnk`) ve başlatır. Gerekenler: ffmpeg (PATH'te), .NET SDK (yalnız derlemek için).

- Yalnız derlemek için: `kur.ps1 -Derle`
- **Açılıştan kaldırmak** için: `powershell -ExecutionPolicy Bypass -File kur.ps1 -Kaldir` (programı da kapatır)

## Nasıl çalışır (kısaca)

- Görüntü: ffmpeg `vsrc_amf` (AMD ekran yakalama) → `h264_amf` (Radeon 780M'nin kodlayıcısı). Kareler ekran kartından hiç çıkmaz. Oyun NVIDIA kartında çalıştığı için kodlama oyunla yarışmaz.
- Ses: Windows "process loopback" yalnız oyun sürecinin (ve alt süreçlerinin) sesini verir. Ses duvar saatine kilitlenir: oyun sessizken iz sessizlikle dolar, görüntüyle aynı hizada kalır.
- Kayıt 2 saniyelik `.ts` parçalarına yazılır. ğ+ü'de son 150 saniyenin parçaları yeniden kodlanmadan (`-c copy`) tek MP4 olur.
- ğ+ü: düşük seviye klavye kancası (kendi iş parçacığında, tuşları yutmaz). Oyuna hiçbir şey enjekte edilmez, oyunun belleği okunmaz, üstüne bir şey çizilmez.
- Oyun modu: Riot'un resmî yerel Live Client Data API'si (`https://127.0.0.1:2999/liveclientdata/gamestats`).

## Bilinen sınırlar

- Varsayılan yol `ddagrab-amf`: fare imleci videoda görünür (17 Kas kararı). Daha hafif ama imleçsiz yol: `amf-ekran`.
- Çift monitör (21 Kas): her bölüm başında TFT penceresinin ekranı bulunur (`EkranSecici.cs`), kayit.log'a `Ekran (bölüm N): ...` yazılır. `amf-ekran` yolu yalnız ana ekranı çeker.
- Ekranın tamamı kaydedilir: oyunun üstüne çıkan Windows bildirimleri (bu programınki dahil) videoya girer. Windows oyun sırasında bildirimleri çoğu zaman kendisi susturur.
- Mikrofon açıkken hoparlörden çıkan ses de mikrofona girebilir (kulaklık kullan).
- İz adları MP4'te `handler_name` olarak yazılır ("Oyun", "Mikrofon"); çoğu oynatıcı ve kurgu programı bunu iz adı olarak gösterir.
