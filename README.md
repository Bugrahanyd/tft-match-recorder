# TFT Match Recorder

**A lightweight Windows app that records Teamfight Tactics (TFT) matches by itself, without slowing the game down.**

> Built with Claude Code assistance. / Claude Code yardımıyla geliştirildi.

![Flow of one match: match starts, recording on the graphics card, hotkey clip, match ends with a "Keep this match?" window](docs/tft-flow.webp)

![The real end-of-match window: "Bu maçı saklayayım mı?" (Keep this match?) with Sakla (Keep) and Sil (Delete) buttons](docs/tft-keep-dialog.webp)

*Top: what happens during one match (diagram). Bottom: the app's real end-of-match window, rendered from its own code with an example file name. The interface is in Turkish: "Keep this match?" / Keep / Delete.*

## English

### What it does
- **Starts and stops by itself**: recording starts when a match starts and stops when it ends. Match start/end is read from the game's own log file.
- **Light on the game**: video is encoded on the graphics card. Measured: about **0.3% CPU** during a match when the game is on the NVIDIA screen (about 8% on the AMD path), and **no dropped frames at 30 fps (1800 of 1800 frames)** in a test.
- **Only the game's sound**: music players, chat apps and other programs stay out of the recording. Microphone is optional, on a separate audio track.
- **Instant clips**: one hotkey saves the **last 2.5 minutes** as a separate video, without re-encoding.
- **Hard to break**: if screen capture drops (UAC prompt, resolution change) recording continues in a new segment within seconds; after a crash, the parts are recovered on the next launch.

**Tech:** C# (.NET Framework 4.8, WinForms), Windows audio API (WASAPI), DXGI through P/Invoke, ffmpeg for encoding. About 2.2k lines, no third-party NuGet packages.

### Run it
Needs Windows 10/11, ffmpeg on PATH, and the .NET SDK (only for compiling).
```powershell
powershell -ExecutionPolicy Bypass -File kur.ps1          # build, add to startup, run
powershell -ExecutionPolicy Bypass -File kur.ps1 -Derle   # build only
powershell -ExecutionPolicy Bypass -File kur.ps1 -Kaldir  # remove from startup
```
Settings live in `ayarlar.json` next to the exe (created on first run). Detailed Turkish manual: [docs/KULLANIM.md](docs/KULLANIM.md).

### How it works
- **Video**: ffmpeg with Desktop Duplication (`ddagrab`) or AMD capture, encoded by the GPU (AMF or NVENC). On a dual-monitor laptop it finds which screen and which GPU the game window is on (DXGI adapter enumeration) and picks the matching encoder.
- **Audio**: WASAPI *process loopback* captures only the game process tree. PCM goes through a named pipe to ffmpeg, locked to the wall clock: silence is padded and small drift is corrected so audio stays in sync.
- **Segments**: recording goes to 2-second `.ts` segments. Clips join the last N segments with `-c copy`; at the end, segments are concatenated into one MP4.
- **Watchdog**: dropped capture closes the segment and starts a new one; ffmpeg is retried with backoff.
- **Hotkey**: low-level keyboard hook on its own thread; keys are passed through to the game.
- **Game mode** comes from Riot's official local Live Client Data API (`127.0.0.1:2999`). Nothing is injected into the game, its memory is never read, and no overlay is drawn.

### My role
I defined what the tool must do, tested it in real matches on my own laptop (dual GPU, dual monitor), found the failure cases (black video, capture drops, stutter at 60 fps, audio drift) and decided the fixes. The code was written together with Claude Code (AI coding assistant) under my direction.

## Türkçe

**Teamfight Tactics (TFT) maçlarını oyunu yavaşlatmadan, kendiliğinden kaydeden hafif bir Windows uygulaması.**

### Ne yapar
- **Kendi başlar, kendi durur**: maç başlayınca kaydeder, bitince durur. Maç başı/sonu oyunun kendi günlük dosyasından okunur.
- **Oyunu yormaz**: görüntü ekran kartında kodlanır. Ölçüm: oyun NVIDIA ekranındayken maç sırasında yaklaşık **%0,3 işlemci** (AMD yolunda ~%8), testte 30 kare/sn'de **kayıpsız (1800/1800 kare)**.
- **Yalnız oyunun sesi**: müzik, sohbet ve diğer programların sesi kayda girmez. Mikrofon isteğe bağlı, ayrı ses izinde.
- **Anında klip**: kısayolla **son 2,5 dakika** yeniden kodlamadan ayrı video olur.
- **Kolay bozulmaz**: görüntü koparsa saniyeler içinde yeni bölümle devam eder; program çökerse parçalar sonraki açılışta kurtarılır.
- Maç bitince bütün maç tek MP4 olur ve "Bu maçı saklayayım mı?" penceresi çıkar (yukarıdaki gerçek pencere).

**Teknoloji:** C# (.NET Framework 4.8, WinForms), Windows ses API'si (WASAPI), DXGI, kodlama için ffmpeg. Yaklaşık 2.200 satır.

**Çalıştırma:** `powershell -ExecutionPolicy Bypass -File kur.ps1` (derler, açılışa ekler, başlatır). Ayrıntılı kılavuz: [docs/KULLANIM.md](docs/KULLANIM.md).

Oyuna hiçbir şey enjekte edilmez, belleği okunmaz, ekrana katman çizilmez.

### Benim rolüm
Aracın ne yapması gerektiğini ben belirledim, kendi laptopumda (çift ekran kartı, çift monitör) gerçek maçlarda test ettim, sorunları (kararan görüntü, kopan yakalama, 60 fps'te takılma, ses kayması) bulup çözüm kararlarını verdim. Kod, benim yönlendirmemle Claude Code (YZ kod asistanı) ile birlikte yazıldı.

## Legal note
Records only your own screen and the game's audio output; it does not modify, read or automate the game. Teamfight Tactics is a trademark of Riot Games; this project is not affiliated with Riot Games.
