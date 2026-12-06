# TFT Match Recorder

A lightweight Windows tray app that records Teamfight Tactics (TFT) matches without slowing the game down.
Video is encoded on the GPU, and only the game's own audio is captured (music players and other apps stay out of the recording).
C# (.NET Framework 4.8, WinForms), about 2.2k lines, no third-party NuGet packages; ffmpeg does the encoding.

> Built with Claude Code assistance. / Claude Code yardımıyla geliştirildi.

![Screenshot placeholder](docs/screenshot-1.png)
<!-- Ekran görüntüsü: tepsi menüsü ve "Bu maçı saklayayım mı?" penceresi buraya. -->

## English

### What it does
- Starts recording automatically when a match starts and stops when it ends. The TFT client stays open between matches, so match start/end is detected by tailing the game's own log file.
- When the match ends, the whole match becomes one MP4 and a small "Keep this match?" dialog appears.
- A global hotkey saves the **last 2.5 minutes** as a separate clip, instantly (no re-encoding).
- Optional microphone on a **separate audio track**, so voice and game audio can be edited independently.
- Does nothing while the game is closed: no GPU or CPU use.

### How it works
- **Video**: ffmpeg with Desktop Duplication (`ddagrab`) or AMD capture, encoded by the GPU (AMF or NVENC). On a dual-monitor laptop it finds which screen and which GPU the game window is on (DXGI adapter enumeration through P/Invoke) and picks the matching encoder.
- **Audio**: WASAPI *process loopback* captures only the game process tree. PCM is written to a named pipe that ffmpeg reads, locked to the wall clock: silence is padded and small drift is corrected so audio stays in sync.
- **Segments**: recording goes to 2-second `.ts` segments. Clips are made by joining the last N segments with `-c copy`. At the end, segments are concatenated into one MP4.
- **Watchdog**: if screen capture drops (UAC prompt, fullscreen switch, resolution change), the segment is closed and a new one starts within seconds; ffmpeg is retried with backoff. Crashed sessions are recovered on next launch.
- **Hotkey**: low-level keyboard hook on its own thread; keys are passed through to the game. Nothing is injected into the game, its memory is never read, and no overlay is drawn.
- **Game mode** comes from Riot's official local Live Client Data API (`127.0.0.1:2999`).

### Build and run
Needs Windows 10/11, ffmpeg on PATH, and the .NET SDK (only for compiling).
```powershell
powershell -ExecutionPolicy Bypass -File kur.ps1          # build, add to startup, run
powershell -ExecutionPolicy Bypass -File kur.ps1 -Derle   # build only
powershell -ExecutionPolicy Bypass -File kur.ps1 -Kaldir  # remove from startup
```
Settings live in `ayarlar.json` next to the exe (created on first run). Detailed Turkish manual: [docs/KULLANIM.md](docs/KULLANIM.md).

### My role
I defined what the tool must do, tested it in real matches on my own laptop (dual GPU, dual monitor), found the failure cases (black video, capture drops, stutter at 60 fps, audio drift) and decided the fixes. The code was written together with Claude Code (AI coding assistant) under my direction.

## Türkçe

### Ne yapar
- Maç başlayınca kendiliğinden kaydeder, bitince durur. TFT istemcisi maçlar arasında açık kaldığı için maç başı/sonu oyunun günlük dosyasından okunur.
- Maç bitince bütün maç tek MP4 olur, "Bu maçı saklayayım mı?" penceresi çıkar.
- Kısayolla **son 2,5 dakika** anında ayrı klip olur (yeniden kodlama yok).
- İsteğe bağlı mikrofon **ayrı ses izine** yazılır.
- Oyun kapalıyken hiçbir şey yapmaz, ekran kartını ve işlemciyi kullanmaz.

### Nasıl çalışır
- **Görüntü**: ffmpeg ile ekran yakalama, ekran kartında kodlama (AMF/NVENC). Çift monitörde oyun penceresinin hangi ekranda ve hangi kartta olduğunu bulur.
- **Ses**: WASAPI "process loopback" yalnız oyun sürecinin sesini alır; adlandırılmış boruyla ffmpeg'e, duvar saatine kilitli verilir.
- **Parçalar**: 2 sn'lik `.ts` parçaları; klip ve maç dosyası yeniden kodlamadan birleşir.
- **Bekçi**: görüntü koparsa bölüm kapanır, saniyeler içinde yeni bölüm açılır; program çökerse parçalar sonraki açılışta kurtarılır.
- Oyuna hiçbir şey enjekte edilmez, belleği okunmaz.

### Benim rolüm
Aracın ne yapması gerektiğini ben belirledim, kendi laptopumda (çift ekran kartı, çift monitör) gerçek maçlarda test ettim, sorunları (kararan görüntü, kopan yakalama, 60 fps'te takılma, ses kayması) bulup çözüm kararlarını verdim. Kod, benim yönlendirmemle Claude Code (YZ kod asistanı) ile birlikte yazıldı.

## Legal note
Records only your own screen and the game's audio output; it does not modify, read or automate the game. Teamfight Tactics is a trademark of Riot Games; this project is not affiliated with Riot Games.
