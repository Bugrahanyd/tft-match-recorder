// Bir maçın kaydı: ffmpeg (ekran → donanım kodlayıcı) + oyun sesi (+ isteğe bağlı mikrofon) →
// 2 sn'lik .ts parçaları. ğ+ü: son N sn'nin parçaları yeniden kodlamadan klip MP4'e birleşir.
// Maç bitince bütün parçalar tek MP4'e birleşir.
//
// Bekçi (18 Kas gece: ekran yakalama 887a0026 ile koptu, ffmpeg yalnız sesle sürdü, 27 dk görüntü gitti):
// ffmpeg görüntü hatası yazarsa, kare sayısı ilerlemezse ya da süreç kapanırsa bölüm kapatılır ve yeni
// "bölüm" açılır. Maç sürdükçe pes edilmez (1, 2, 5, 10, 10… sn arayla denenir; UAC ekranı geçince toparlar).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace TftKayit
{
    internal sealed class Bolum
    {
        public int No;
        public string Klasor;
        public Process Ffmpeg;
        public SesYakalayici Oyun, Mikrofon;
        public long T0 = -1;          // Stopwatch tick; ilk boru bağlanınca (görüntünün de sıfırı sayılır)
        public long Baslama;          // Stopwatch tick; ffmpeg başlatıldı
        public long SonKare = -1;     // -progress'ten son kare sayısı
        public long SonIlerleme;      // Stopwatch tick; kare sayısı en son ne zaman arttı
        public volatile bool KareGeldi;
        public volatile bool Durduruluyor; // bekçi kapatıyor
        public string ListeYolu { get { return Path.Combine(Klasor, "liste.csv"); } }
    }

    internal sealed class Oturum
    {
        public const string ParcaKlasorAdi = ".parcalar";
        private const double TakilmaSaniye = 6;    // kare sayısı bu kadar ilerlemezse bölüm yenilenir (normalde 0,5 sn'de bir artar)
        private const double IlkKareSaniye = 20;   // yeni bölümde ilk kare bu kadar gecikirse
        private const double SaglamSaniye = 60;    // bu kadar sorunsuz çalışan bölümden sonra geri çekilme sıfırlanır
        private const long AzDiskBayt = 4L << 30;  // 4 GB
        private static readonly int[] Gecikmeler = { 1000, 2000, 5000, 10000 };
        private static readonly string[] KopmaIzleri =
        {
            "AcquireNextFrame failed", "DuplicateOutput", "Error during demuxing", "Error while filtering",
            "Error submitting", "Error while decoding", "Error encoding", "Device lost", "device removed",
            "Conversion failed", "Error writing trailer", "No space left"
        };

        private readonly Ayarlar ayar;
        private readonly int pid;
        private readonly Action<string, bool> bildir; // mesaj, hata mı
        private readonly Action<string> durum;         // tepsi durum satırı
        private readonly object kilit = new object();
        private readonly object bilgiKilit = new object();
        private readonly List<Bolum> bolumler = new List<Bolum>();
        private readonly List<double> anlar = new List<double>();
        private readonly long oturumT0 = Stopwatch.GetTimestamp();
        private Timer bekci;
        private int bekciTur;
        private int ardisikHata;
        private bool sorunBildirildi, sorunluDurum, diskUyarildi;
        private int calisanKlip;
        private volatile bool bitiyor;

        public readonly DateTime Baslangic = DateTime.Now;
        public readonly string Klasor;          // .parcalar\<damga>
        public readonly bool Mikrofonlu;
        public string OyunModu { get; private set; }
        public string Ffmpeg { get; private set; }

        public Oturum(Ayarlar ayar, int pid, string ffmpeg, Action<string, bool> bildir, Action<string> durum = null)
        {
            this.ayar = ayar;
            this.pid = pid;
            this.bildir = bildir;
            this.durum = durum;
            Ffmpeg = ffmpeg;
            Mikrofonlu = ayar.MikrofonKaydet;
            string kok = Path.Combine(ayar.CikisKlasoru, ParcaKlasorAdi);
            Directory.CreateDirectory(kok);
            try { File.SetAttributes(kok, File.GetAttributes(kok) | FileAttributes.Hidden); } catch { }
            Klasor = Path.Combine(kok, Baslangic.ToString("yyyy-MM-dd_HH-mm-ss"));
            Directory.CreateDirectory(Klasor);
            BilgiYaz("mikrofon=" + (Mikrofonlu ? "1" : "0"));
        }

        public void Baslat()
        {
            BolumBaslat();
            DiskKontrol();
            bekci = new Timer(_ => Bekci(), null, 1000, 1000);
            new Thread(ModuOgren) { IsBackground = true, Name = "oyun-modu" }.Start();
        }

        // ---------------- ffmpeg bölümü ----------------

        private void BolumBaslat()
        {
            lock (kilit)
            {
                // Bitir() ile yarışmasın: maç biterken yeni ffmpeg açılmaz.
                if (bitiyor) return;
                var b = new Bolum { No = bolumler.Count };
                b.Klasor = Path.Combine(Klasor, "b" + b.No);
                Directory.CreateDirectory(b.Klasor);
                string kimlik = Guid.NewGuid().ToString("N").Substring(0, 12);
                string oyunBoru = "tftkayit-" + kimlik + "-oyun";
                string mikBoru = "tftkayit-" + kimlik + "-mik";
                b.Oyun = SesYakalayici.SurecSesi(pid, oyunBoru);
                if (Mikrofonlu) b.Mikrofon = SesYakalayici.Mikrofon(ayar.MikrofonCihazi, mikBoru);

                Func<long> t0 = () =>
                {
                    bool ilk = false;
                    long v;
                    lock (b)
                    {
                        if (b.T0 < 0) { b.T0 = Stopwatch.GetTimestamp(); ilk = true; }
                        v = b.T0 - (long)ayar.SesKaydirmaMs * Stopwatch.Frequency / 1000;
                    }
                    // Bölümün maç içindeki yeri: maç sonunda ğ+ü anlarını videonun saniyesine çevirmek için.
                    if (ilk) BilgiYaz("bolum=" + b.No + "@" + Saniye(oturumT0, b.T0).ToString("0.###", CultureInfo.InvariantCulture));
                    return v;
                };
                b.Oyun.Baslat(t0);
                if (b.Mikrofon != null) b.Mikrofon.Baslat(t0);

                // Ekran her bölümde yeniden seçilir: pencere maç ortasında başka ekrana geçerse sonraki bölüm onu çeker.
                Ekran ekran = ayar.Kodlayici.StartsWith("ddagrab") ? EkranSecici.Bul(pid) : null;
                if (ekran != null) Gunluk.Yaz("Ekran (bölüm " + b.No + "): " + ekran);
                bool ddagrab = ayar.Kodlayici.StartsWith("ddagrab");
                int ses = ddagrab ? 0 : 1; // ddagrab -filter_complex'te, giriş sayılmaz: ses girişleri 0'dan başlar

                var arg = new StringBuilder("-hide_banner -nostats -loglevel warning -progress pipe:1 -y ");
                arg.Append(VideoGirisi(ekran)).Append(' ');
                // -thread_queue_size burada yok: ffmpeg 9.1 (27 Kas winget güncellemesi) onu giriş seçeneği olarak kabul etmiyor,
                // her bölüm "Error parsing options for input file" ile açılmadan kapanıyordu.
                arg.Append("-probesize 32 -analyzeduration 0 -f s16le -ar 48000 -ac 2 -i \\\\.\\pipe\\" + oyunBoru + " ");
                if (b.Mikrofon != null)
                    arg.Append("-probesize 32 -analyzeduration 0 -f s16le -ar 48000 -ac 1 -i \\\\.\\pipe\\" + mikBoru + " ");
                arg.Append(ddagrab ? "-map [v] " : "-map 0:v ").Append("-map " + ses + ":a ");
                if (b.Mikrofon != null) arg.Append("-map " + (ses + 1) + ":a ");
                arg.Append("-fps_mode cfr -r " + ayar.KareHizi + " ").Append(VideoKodlayici(ekran)).Append(' ');
                arg.Append("-c:a aac -b:a:0 192k ");
                if (b.Mikrofon != null) arg.Append("-b:a:1 128k ");
                // DJI alıcısı Windows'ta 100'deyken bile ses ~20 dB kısık geliyor (19 Kas ölçümü): sabit yükseltme + sınırlayıcı.
                if (b.Mikrofon != null && ayar.MikrofonKazancDb > 0)
                    arg.Append("-filter:a:1 \"volume=" + ayar.MikrofonKazancDb + "dB,alimiter=limit=0.9:level=disabled\" ");
                arg.Append("-f segment -segment_time 2 -segment_format mpegts -reset_timestamps 0 ");
                arg.Append("-segment_list_type csv -segment_list \"" + b.ListeYolu + "\" ");
                arg.Append("\"" + Path.Combine(b.Klasor, "%06d.ts") + "\"");

                var p = new Process
                {
                    StartInfo = new ProcessStartInfo(Ffmpeg, arg.ToString())
                    {
                        UseShellExecute = false, CreateNoWindow = true,
                        RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = true,
                        StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8
                    },
                    EnableRaisingEvents = true
                };
                int satir = 0;
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) FfmpegSatiri(b, e.Data, ref satir); };
                p.OutputDataReceived += (s, e) => { if (e.Data != null) IlerlemeSatiri(b, e.Data); };
                p.Exited += (s, e) => FfmpegKapandi(b);
                Gunluk.Yaz("Kayıt başlıyor (bölüm " + b.No + "): ffmpeg " + arg);
                b.Ffmpeg = p;
                b.Baslama = Stopwatch.GetTimestamp();
                bolumler.Add(b);
                try { p.Start(); }
                catch
                {
                    bolumler.Remove(b);
                    b.Oyun.Dispose();
                    if (b.Mikrofon != null) b.Mikrofon.Dispose();
                    throw;
                }
                IsNesnesi.Ekle(p);
                // Kayıt kare kaçırmasın: oyunla yarışırken bir tık önde olsun (High değil, oyunu ezmesin).
                try { p.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
                p.BeginErrorReadLine();
                p.BeginOutputReadLine();
            }
        }

        private void FfmpegSatiri(Bolum b, string s, ref int satir)
        {
            bool kopma = KopmaIzleri.Any(k => s.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);
            if (satir++ < 40 || kopma) Gunluk.Yaz("ffmpeg[" + b.No + "]: " + s);
            // ffmpeg görüntü girişi ölünce kapanmıyor, yalnız sesle sürüyor: bölümü biz kapatıp yenisini açarız.
            if (kopma) Yenile(b, "ffmpeg hatası");
        }

        private void IlerlemeSatiri(Bolum b, string s)
        {
            if (!s.StartsWith("frame=", StringComparison.Ordinal)) return;
            long k;
            if (!long.TryParse(s.Substring(6).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out k)) return;
            if (k <= Interlocked.Read(ref b.SonKare)) return;
            Interlocked.Exchange(ref b.SonKare, k);
            Interlocked.Exchange(ref b.SonIlerleme, Stopwatch.GetTimestamp());
            if (!b.KareGeldi && k > 0)
            {
                b.KareGeldi = true;
                bool duyur;
                lock (kilit) { duyur = sorunBildirildi; sorunBildirildi = false; }
                if (b.No > 0) Gunluk.Yaz("Bölüm " + b.No + ": görüntü geliyor.");
                DurumBildir(false);
                if (duyur && !bitiyor) bildir("Kayıt yeniden bağlandı.", false);
            }
        }

        /// <summary>Bekçi: bölümü kapat (önce nazikçe "q", olmazsa öldür). Yeni bölümü FfmpegKapandi açar.</summary>
        private void Yenile(Bolum b, string sebep)
        {
            lock (b)
            {
                if (b.Durduruluyor || bitiyor) return;
                b.Durduruluyor = true;
            }
            Gunluk.Yaz("Bekçi: bölüm " + b.No + " yenileniyor (" + sebep + ").");
            DurumBildir(true);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (b.Ffmpeg.HasExited) return;
                    try { b.Ffmpeg.StandardInput.Write("q"); b.Ffmpeg.StandardInput.Flush(); } catch { }
                    if (!b.Ffmpeg.WaitForExit(3000)) b.Ffmpeg.Kill();
                }
                catch (Exception ex) { Gunluk.Yaz("Bekçi ffmpeg'i kapatamadı: " + ex.Message); try { b.Ffmpeg.Kill(); } catch { } }
            });
        }

        private void Bekci()
        {
            if (bitiyor) return;
            if (!Monitor.TryEnter(bekci)) return;
            try
            {
                if (++bekciTur % 30 == 0) DiskKontrol();
                Bolum b;
                lock (kilit) b = bolumler.LastOrDefault();
                if (b == null || b.Durduruluyor) return;
                try { if (b.Ffmpeg.HasExited) return; } catch { return; }
                long simdi = Stopwatch.GetTimestamp();
                if (b.KareGeldi)
                {
                    double bos = Saniye(Interlocked.Read(ref b.SonIlerleme), simdi);
                    if (bos > TakilmaSaniye) Yenile(b, "görüntü " + bos.ToString("0") + " sn ilerlemedi");
                }
                else if (Saniye(b.Baslama, simdi) > IlkKareSaniye) Yenile(b, "ilk kare gelmedi");
            }
            catch (Exception ex) { Gunluk.Yaz("Bekçi hatası: " + ex.Message); }
            finally { Monitor.Exit(bekci); }
        }

        private void DiskKontrol()
        {
            if (diskUyarildi) return;
            try
            {
                var d = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(ayar.CikisKlasoru)));
                if (d.AvailableFreeSpace < AzDiskBayt)
                {
                    diskUyarildi = true;
                    string gb = (d.AvailableFreeSpace / (double)(1L << 30)).ToString("0.0");
                    bildir("Diskte " + gb + " GB yer kaldı. Kayıt ve maç sonu birleştirme yer ister, yer aç.", true);
                }
            }
            catch { }
        }

        private void DurumBildir(bool sorunlu)
        {
            if (durum == null || bitiyor) return;
            lock (kilit)
            {
                if (sorunluDurum == sorunlu) return;
                sorunluDurum = sorunlu;
            }
            durum(sorunlu ? "Durum: görüntü yeniden bağlanıyor…" : "Durum: kaydediyor" + (Mikrofonlu ? " (mikrofon açık)" : ""));
        }

        // Not (18 Kas): ddagrab'ın GPU karelerini doğrudan AMF'ye vermek (kopyasız, hwmap, vpp_amf, scale_d3d11)
        // ffmpeg 9.0.2 + bu AMD sürücüsünde açılmıyor; kareler işlemciye inip orada NV12'ye çevriliyor.
        // 21 Kas: çift monitör. ddagrab yalnız verilen D3D11 kartının çıkışlarını görür; kart -init_hw_device ile seçilir.
        // -filter_hw_device "-f lavfi -i" girişine geçmiyor (hep kart 0'ı çekiyordu), bu yüzden -filter_complex.
        private string VideoGirisi(Ekran ekran)
        {
            switch (ayar.Kodlayici)
            {
                case "ddagrab-amf":
                case "ddagrab-nvenc":
                    // BGRA'yı AMF'ye verince video "tam aralık" (0-255) işaretleniyor; çoğu oynatıcı ve YouTube bunu
                    // yok sayıp koyu tonları eziyor (kayıt karanlık görünüyordu). Standart TV aralığı NV12'ye burada çevrilir.
                    int kart = ekran != null ? ekran.Kart : 0, cikis = ekran != null ? ekran.Cikis : 0;
                    // 21 Kas: NVIDIA ekranında kare karttan hiç inmez; NVENC BGRA'yı kendisi BT.601 TV aralığına çevirir
                    // (ölçüldü: renkler işlemci yoluyla binde 1 farkla aynı). CPU %8,6 → %0,3. Etiket VideoKodlayici'de.
                    string zincir = Dogrudan(ekran) ? "" : ",hwdownload,format=bgra,scale=out_range=tv:out_color_matrix=bt709,format=nv12";
                    return "-init_hw_device d3d11va=ekran:" + kart + " -filter_hw_device ekran -filter_complex \"ddagrab=output_idx=" + cikis +
                        ":framerate=" + ayar.KareHizi + ":draw_mouse=1" + zincir + "[v]\"";
                default:
                    return "-probesize 32 -analyzeduration 0 -fpsprobesize 0 -f lavfi -i vsrc_amf=framerate=" + ayar.KareHizi + ":capture_mode=keep_framerate";
            }
        }

        private static bool Dogrudan(Ekran ekran) { return ekran != null && ekran.Nvidia; }

        private string VideoKodlayici(Ekran ekran)
        {
            int q = ayar.Kalite;
            // Doğrudan yolda NVENC'in kendi dönüşümü BT.601 (matris 6); etiket yazılmazsa dosya "gbr / tam aralık" görünüyor.
            bool d = Dogrudan(ekran);
            string ortak = "-g " + (ayar.KareHizi * 2) + " -bf 0 -profile:v high -color_range tv -colorspace " + (d ? "smpte170m" : "bt709") +
                " -color_primaries bt709 -color_trc bt709" +
                " -bsf:v h264_metadata=video_full_range_flag=0:colour_primaries=1:transfer_characteristics=1:matrix_coefficients=" + (d ? "6" : "1"); // AMF VUI'ye sRGB yazıyor
            // Kodlayıcı, ekranın bağlı olduğu kartınki olmalı (-filter_hw_device ona da geçiyor; NVIDIA aygıtıyla AMF açılmıyor).
            bool nvenc = ekran != null ? ekran.Nvidia : ayar.Kodlayici == "ddagrab-nvenc";
            if (nvenc)
                return "-c:v h264_nvenc -preset p4 -tune hq -rc constqp -qp " + q + " " + ortak;
            return "-c:v h264_amf -usage transcoding -quality balanced -rc cqp -qp_i " + Math.Max(1, q - 2) + " -qp_p " + q + " " + ortak;
        }

        private void FfmpegKapandi(Bolum b)
        {
            int kod = -1;
            try { kod = b.Ffmpeg.ExitCode; } catch { }
            Gunluk.Yaz("ffmpeg (bölüm " + b.No + ") kapandı, çıkış kodu " + kod);
            if (bitiyor) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                b.Oyun.Dispose();
                if (b.Mikrofon != null) b.Mikrofon.Dispose();
                int bekle;
                lock (kilit)
                {
                    if (bitiyor || bolumler.LastOrDefault() != b) return;
                    if (b.KareGeldi && Saniye(b.Baslama, Stopwatch.GetTimestamp()) > SaglamSaniye) ardisikHata = 0;
                    bekle = Gecikmeler[Math.Min(ardisikHata, Gecikmeler.Length - 1)];
                    ardisikHata++;
                }
                DurumBildir(true);
                // Pes etme yok: maç sürdükçe dene. Uzun süre (≈40 sn) görüntü yoksa bir kez haber ver.
                while (!bitiyor)
                {
                    Uyu(bekle);
                    if (bitiyor) return;
                    bool duyur = false;
                    lock (kilit) { if (ardisikHata >= 6 && !sorunBildirildi) { sorunBildirildi = duyur = true; } }
                    if (duyur) bildir("Ekran yakalanamıyor, kayıt denemeye devam ediyor. Ayrıntı: kayit.log", true);
                    try { BolumBaslat(); return; }
                    catch (Exception ex)
                    {
                        Gunluk.Yaz("Bölüm açılamadı: " + ex.Message);
                        lock (kilit) ardisikHata++;
                        bekle = Gecikmeler[Gecikmeler.Length - 1];
                    }
                }
            });
        }

        private void Uyu(int ms)
        {
            var s = Stopwatch.StartNew();
            while (!bitiyor && s.ElapsedMilliseconds < ms) Thread.Sleep(100);
        }

        private static double Saniye(long t0, long t1) { return (t1 - t0) / (double)Stopwatch.Frequency; }

        // ---------------- Oyun modu (Riot Live Client Data API) ----------------

        private void ModuOgren()
        {
            Thread.Sleep(5000);
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            bool hataYazildi = false;
            while (!bitiyor && OyunModu == null)
            {
                try
                {
                    var istek = (HttpWebRequest)WebRequest.Create("https://127.0.0.1:2999/liveclientdata/gamestats");
                    istek.Timeout = 2000;
                    istek.ReadWriteTimeout = 2000;
                    istek.Proxy = null;
                    // Riot'un yerel API'si kendinden imzalı sertifika kullanır; yalnız 127.0.0.1 için kabul et.
                    istek.ServerCertificateValidationCallback = (o, c, z, h) => true;
                    using (var cevap = istek.GetResponse())
                    using (var okuyucu = new StreamReader(cevap.GetResponseStream(), Encoding.UTF8))
                    {
                        var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(okuyucu.ReadToEnd());
                        object m;
                        if (d != null && d.TryGetValue("gameMode", out m) && m is string && ((string)m).Length > 0)
                        {
                            OyunModu = (string)m;
                            BilgiYaz("mod=" + OyunModu);
                            Gunluk.Yaz("Oyun modu: " + OyunModu);
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (!hataYazildi) { hataYazildi = true; Gunluk.Yaz("Oyun modu henüz alınamadı (maç yüklenirken normal): " + ex.Message); }
                }
                for (int i = 0; i < 50 && !bitiyor && OyunModu == null; i++) Thread.Sleep(100);
            }
        }

        private void BilgiYaz(string satir)
        {
            lock (bilgiKilit)
                try { File.AppendAllText(Path.Combine(Klasor, "bilgi.txt"), satir + "\n", new UTF8Encoding(false)); } catch { }
        }

        // ---------------- ğ+ü klibi ----------------

        /// <summary>Son N saniyeyi klip MP4'e yazar. Arka plan iş parçacığında çağrılır.
        /// Son saniyelerde bölüm yenilendiyse önceki bölümün parçaları da eklenir.</summary>
        public string Klip(out string hata)
        {
            hata = null;
            DateTime an = DateTime.Now;
            long simdi = Stopwatch.GetTimestamp();
            List<Bolum> kopya;
            lock (kilit)
            {
                if (bitiyor) { hata = "Maç bitiyor"; return null; }
                kopya = bolumler.Where(x => x.T0 >= 0).ToList();
                if (kopya.Count == 0) { hata = "Kayıt daha başlamadı"; return null; }
                double anSn = Math.Round(Saniye(oturumT0, simdi), 3);
                anlar.Add(anSn);
                BilgiYaz("an=" + anSn.ToString("0.###", CultureInfo.InvariantCulture));
                calisanKlip++;
            }
            var geciciler = new List<string>();
            try
            {
                var son = kopya[kopya.Count - 1];
                double yer = Saniye(son.T0, simdi);
                // Basılan anı içeren parça kapanana kadar bekle (en çok ~2 sn + pay).
                List<Parca> sonListe = null;
                var sure = Stopwatch.StartNew();
                while (sure.ElapsedMilliseconds < 8000)
                {
                    sonListe = ListeOku(son);
                    if (sonListe.Count > 0 && sonListe[sonListe.Count - 1].Bitis - sonListe[0].Basla >= yer) break;
                    if (son.Ffmpeg.HasExited) break;
                    Thread.Sleep(250);
                }

                // Yeniden eskiye: arabellek dolana kadar bölümlerden parça topla.
                var gruplar = new List<Tuple<Bolum, List<Parca>, double>>(); // bölüm, parçalar, bölümün sıfırı
                double kalan = ayar.ArabellekSaniye;
                for (int i = kopya.Count - 1; i >= 0 && kalan > 0.5; i--)
                {
                    var l = i == kopya.Count - 1 ? sonListe : ListeOku(kopya[i]);
                    if (l == null || l.Count == 0) continue;
                    double sifir = l[0].Basla;
                    double ust = l[l.Count - 1].Bitis - sifir;
                    if (i == kopya.Count - 1) ust = Math.Min(ust, yer);
                    double kesim = ust - kalan;
                    var sec = l.Where(x => x.Bitis - sifir > kesim).ToList();
                    if (sec.Count == 0) continue;
                    kalan -= ust - (sec[0].Basla - sifir);
                    gruplar.Insert(0, Tuple.Create(kopya[i], sec, sifir));
                }
                if (gruplar.Count == 0) { hata = "Henüz kaydedilmiş parça yok"; return null; }

                var ilk = gruplar[0];
                double mactakiYer = Saniye(oturumT0, ilk.Item1.T0) + (ilk.Item2[0].Basla - ilk.Item3);
                string cikis = BosAd(ayar.CikisKlasoru, an.ToString("yyyy-MM-dd_HH-mm-ss") + "_klip");
                if (gruplar.Count == 1)
                {
                    if (!Birlestirici.TsdenMp4(Ffmpeg, ilk.Item2.Select(x => x.Yol).ToList(), cikis + ".mp4", Mikrofonlu, true, false, out hata)) return null;
                }
                else
                {
                    string damga = Stopwatch.GetTimestamp().ToString(CultureInfo.InvariantCulture);
                    for (int i = 0; i < gruplar.Count; i++)
                    {
                        string g = Path.Combine(Klasor, "klip-" + damga + "-" + i + ".mp4");
                        geciciler.Add(g);
                        if (!Birlestirici.TsdenMp4(Ffmpeg, gruplar[i].Item2.Select(x => x.Yol).ToList(), g, Mikrofonlu, false, true, out hata)) return null;
                    }
                    if (!Birlestirici.Mp4leriBirlestir(Ffmpeg, geciciler, cikis + ".mp4", Mikrofonlu, out hata)) return null;
                }
                double klipSure = Birlestirici.Sure(Ffmpeg, cikis + ".mp4");
                var j = new JsonYazici();
                j.Ac();
                j.Alan("tur", "klip");
                j.Alan("baslangic", an.AddSeconds(-klipSure).ToString("yyyy-MM-ddTHH:mm:ssK"));
                j.Alan("basilanAn", an.ToString("yyyy-MM-ddTHH:mm:ssK"));
                j.Alan("sureSaniye", klipSure);
                j.Alan("oyunModu", OyunModu);
                j.Alan("mikrofon", Mikrofonlu);
                j.Alan("macBaslangic", Baslangic.ToString("yyyy-MM-ddTHH:mm:ssK"));
                j.Alan("mactakiYeriSaniye", Math.Round(mactakiYer, 3));
                j.Kapat();
                File.WriteAllText(cikis + ".json", j.ToString(), new UTF8Encoding(false));
                return cikis + ".mp4";
            }
            catch (Exception ex) { hata = ex.Message; Gunluk.Yaz("Klip hatası: " + ex); return null; }
            finally
            {
                foreach (var g in geciciler) try { File.Delete(g); } catch { }
                lock (kilit) calisanKlip--;
            }
        }

        internal sealed class Parca { public string Yol; public double Basla, Bitis; }

        private static List<Parca> ListeOku(Bolum b)
        {
            var l = new List<Parca>();
            try
            {
                string metin;
                using (var fs = new FileStream(b.ListeYolu, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs)) metin = sr.ReadToEnd();
                foreach (var satir in metin.Split('\n'))
                {
                    var p = satir.Trim().Split(',');
                    if (p.Length < 3) continue;
                    double s, e;
                    if (!double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out s)) continue;
                    if (!double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out e)) continue;
                    string yol = Path.Combine(b.Klasor, p[0].Trim('"'));
                    if (File.Exists(yol)) l.Add(new Parca { Yol = yol, Basla = s, Bitis = e });
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex) { Gunluk.Yaz("liste.csv okunamadı: " + ex.Message); }
            return l;
        }

        // ---------------- Maç sonu ----------------

        /// <summary>Kaydı durdurur, tek MP4 yapar. Dönen: mp4 yolu (hata varsa null).</summary>
        public string Bitir(out double sure, out string hata)
        {
            sure = 0;
            hata = null;
            List<Bolum> kopya;
            lock (kilit) { bitiyor = true; kopya = bolumler.ToList(); }
            if (bekci != null) bekci.Dispose();
            foreach (var b in kopya) Durdur(b, 15000);
            var bekle = Stopwatch.StartNew();
            while (true) { lock (kilit) if (calisanKlip == 0) break; if (bekle.ElapsedMilliseconds > 30000) break; Thread.Sleep(200); }
            return Sonlandir(Klasor, Baslangic, OyunModu, Mikrofonlu, anlar.ToList(), Ffmpeg, out sure, out hata);
        }

        /// <summary>Windows kapanırken: parçaları sağlam bırakmak için ffmpeg'i hızlıca kapat.</summary>
        public void AcilDurdur()
        {
            List<Bolum> kopya;
            lock (kilit) { bitiyor = true; kopya = bolumler.ToList(); }
            if (bekci != null) bekci.Dispose();
            foreach (var b in kopya) Durdur(b, 3000);
        }

        private static void Durdur(Bolum b, int ms)
        {
            try
            {
                if (!b.Ffmpeg.HasExited)
                {
                    b.Ffmpeg.StandardInput.Write("q");
                    b.Ffmpeg.StandardInput.Flush();
                    if (!b.Ffmpeg.WaitForExit(ms)) b.Ffmpeg.Kill();
                }
            }
            catch (Exception ex) { Gunluk.Yaz("ffmpeg durdurulamadı: " + ex.Message); try { b.Ffmpeg.Kill(); } catch { } }
            b.Oyun.Dispose();
            if (b.Mikrofon != null) b.Mikrofon.Dispose();
        }

        /// <summary>Bir oturum klasöründeki bütün bölümleri maç MP4'üne çevirir, klasörü siler.
        /// anlar: ğ+ü anları (oturum başından saniye); videonun saniyesine çevrilip json'a yazılır.</summary>
        public static string Sonlandir(string klasor, DateTime baslangic, string mod, bool mikrofon, List<double> anlar,
            string ffmpeg, out double sure, out string hata)
        {
            sure = 0;
            hata = null;
            string kok = Path.GetDirectoryName(Path.GetDirectoryName(klasor));
            string cikis = BosAd(kok, baslangic.ToString("yyyy-MM-dd_HH-mm-ss") + "_mac");
            var bolumListesi = Directory.GetDirectories(klasor, "b*")
                .Select(d => new { d, n = int.TryParse(Path.GetFileName(d).Substring(1), out int x) ? x : -1 })
                .Where(x => x.n >= 0).OrderBy(x => x.n)
                .Select(x => new { x.n, dosyalar = Directory.GetFiles(x.d, "*.ts").OrderBy(f => f, StringComparer.Ordinal).ToList() })
                .Where(x => x.dosyalar.Count > 0).ToList();
            if (bolumListesi.Count == 0) { hata = "Kaydedilmiş görüntü yok"; SilKlasor(klasor); return null; }

            var icerik = new List<Tuple<int, double>>(); // bölüm no, videodaki süresi
            bool ok;
            if (bolumListesi.Count == 1)
            {
                ok = Birlestirici.TsdenMp4(ffmpeg, bolumListesi[0].dosyalar, cikis + ".mp4", mikrofon, true, false, out hata);
                if (ok) icerik.Add(Tuple.Create(bolumListesi[0].n, double.MaxValue));
            }
            else
            {
                // Her bölüm ayrı MP4 (ses ve görüntü aynı yerde biter, sınırda kayma birikmez), sonra uç uca.
                var gecici = new List<string>();
                foreach (var b in bolumListesi)
                {
                    string g = Path.Combine(klasor, "bolum" + b.n + ".mp4");
                    string h;
                    if (Birlestirici.TsdenMp4(ffmpeg, b.dosyalar, g, mikrofon, false, true, out h))
                    {
                        double s = Birlestirici.Sure(ffmpeg, g);
                        if (s > 0.05) { gecici.Add(g); icerik.Add(Tuple.Create(b.n, s)); continue; }
                    }
                    // Tek bozuk bölüm bütün maçı götürmesin.
                    Gunluk.Yaz("Bölüm " + b.n + " birleştirilemedi, atlandı: " + h);
                }
                if (gecici.Count == 0) { ok = false; hata = "Bölümler birleştirilemedi"; }
                else if (gecici.Count == 1)
                {
                    ok = true;
                    try { File.Move(gecici[0], cikis + ".mp4"); }
                    catch (Exception ex) { ok = false; hata = ex.Message; }
                }
                else ok = Birlestirici.Mp4leriBirlestir(ffmpeg, gecici, cikis + ".mp4", mikrofon, out hata);
            }
            if (!ok) { Gunluk.Yaz("Maç birleştirilemedi, parçalar duruyor: " + klasor + " — " + hata); return null; }

            sure = Birlestirici.Sure(ffmpeg, cikis + ".mp4");
            var esli = AnlariEsle(anlar, icerik, BolumBaslariOku(klasor), sure);
            var j = new JsonYazici();
            j.Ac();
            j.Alan("tur", "mac");
            j.Alan("baslangic", baslangic.ToString("yyyy-MM-ddTHH:mm:ssK"));
            j.Alan("sureSaniye", sure);
            j.Alan("oyunModu", mod);
            j.Alan("mikrofon", mikrofon);
            j.Alan("kisayolAnlariSaniye", esli);
            j.Alan("bolumSayisi", icerik.Count);
            j.Kapat();
            File.WriteAllText(cikis + ".json", j.ToString(), new UTF8Encoding(false));
            SilKlasor(klasor);
            return cikis + ".mp4";
        }

        /// <summary>bilgi.txt'deki "bolum=N@saniye" satırları: her bölümün oturum başından itibaren başladığı an.</summary>
        private static Dictionary<int, double> BolumBaslariOku(string klasor)
        {
            var d = new Dictionary<int, double>();
            try
            {
                string bilgi = Path.Combine(klasor, "bilgi.txt");
                if (!File.Exists(bilgi)) return d;
                foreach (var s in File.ReadAllLines(bilgi))
                {
                    if (!s.StartsWith("bolum=")) continue;
                    var p = s.Substring(6).Split('@');
                    int n; double t;
                    if (p.Length == 2 && int.TryParse(p[0], out n) &&
                        double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out t)) d[n] = t;
                }
            }
            catch { }
            return d;
        }

        /// <summary>Oturum saatindeki anı birleşik videonun saniyesine çevirir (bölüm arası boşluklar videoda yok).</summary>
        private static List<double> AnlariEsle(List<double> anlar, List<Tuple<int, double>> icerik, Dictionary<int, double> baslar, double toplam)
        {
            // Eski biçim (bölüm bilgisi yok): anlar zaten videonun saniyesi.
            if (icerik.Count == 0 || icerik.Any(x => !baslar.ContainsKey(x.Item1))) return anlar;
            var sonuc = new List<double>();
            foreach (var a in anlar)
            {
                double birikmis = 0, es = 0;
                for (int i = 0; i < icerik.Count; i++)
                {
                    bool sonrakiBasladi = i + 1 < icerik.Count && baslar[icerik[i + 1].Item1] <= a;
                    if (!sonrakiBasladi) { es = birikmis + Math.Max(0, Math.Min(a - baslar[icerik[i].Item1], icerik[i].Item2)); break; }
                    birikmis += icerik[i].Item2;
                }
                if (toplam > 0) es = Math.Min(es, toplam);
                sonuc.Add(Math.Round(es, 3));
            }
            return sonuc;
        }

        /// <summary>Program çökerse ya da Windows kapanırsa kalan parçaları açılışta maç dosyasına çevirir.
        /// sinir: bu andan sonra açılmış (şu an kaydedilen) oturumlara dokunulmaz.</summary>
        public static void ArtiklariKurtar(Ayarlar ayar, string ffmpeg, DateTime sinir)
        {
            string kok = Path.Combine(ayar.CikisKlasoru, ParcaKlasorAdi);
            if (!Directory.Exists(kok)) return;
            DateTime sinirSn = new DateTime(sinir.Ticks - sinir.Ticks % TimeSpan.TicksPerSecond, sinir.Kind);
            foreach (var d in Directory.GetDirectories(kok))
            {
                try
                {
                    DateTime bas;
                    if (!DateTime.TryParseExact(Path.GetFileName(d), "yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeLocal, out bas)) continue;
                    if (bas >= sinirSn) continue;
                    string mod = null; bool mik = false; var anlar = new List<double>();
                    string bilgi = Path.Combine(d, "bilgi.txt");
                    if (File.Exists(bilgi))
                        foreach (var s in File.ReadAllLines(bilgi))
                        {
                            if (s.StartsWith("mod=")) mod = s.Substring(4);
                            else if (s == "mikrofon=1") mik = true;
                            else if (s.StartsWith("an=") && double.TryParse(s.Substring(3), NumberStyles.Float, CultureInfo.InvariantCulture, out double a)) anlar.Add(a);
                        }
                    double sure; string hata;
                    string sonuc = Sonlandir(d, bas, mod, mik, anlar, ffmpeg, out sure, out hata);
                    Gunluk.Yaz("Yarım kalan kayıt kurtarıldı: " + (sonuc ?? ("başarısız: " + hata)));
                }
                catch (Exception ex) { Gunluk.Yaz("Kurtarma hatası (" + d + "): " + ex.Message); }
            }
        }

        private static void SilKlasor(string klasor)
        {
            for (int i = 0; i < 5; i++)
            {
                try { Directory.Delete(klasor, true); return; }
                catch { Thread.Sleep(500); }
            }
            Gunluk.Yaz("Parça klasörü silinemedi: " + klasor);
        }

        private static string BosAd(string klasor, string ad)
        {
            Directory.CreateDirectory(klasor);
            string yol = Path.Combine(klasor, ad);
            for (int i = 2; File.Exists(yol + ".mp4"); i++) yol = Path.Combine(klasor, ad + "-" + i);
            return yol;
        }

        // ---------------- Test kancaları (yalnız test programı çağırır) ----------------

        internal void TestSatirEnjekte(string satir)
        {
            Bolum b;
            lock (kilit) b = bolumler.LastOrDefault();
            int s = 999;
            if (b != null) FfmpegSatiri(b, satir, ref s);
        }

        internal int TestBolumSayisi { get { lock (kilit) return bolumler.Count; } }
        internal int TestFfmpegPid { get { lock (kilit) { var b = bolumler.LastOrDefault(); try { return b == null || b.Ffmpeg.HasExited ? 0 : b.Ffmpeg.Id; } catch { return 0; } } } }
    }

    /// <summary>ffmpeg alt süreçleri programla birlikte kapansın (çökse bile ekran kaydı sürmesin).</summary>
    internal static class IsNesnesi
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr CreateJobObject(IntPtr attr, string name);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool SetInformationJobObject(IntPtr job, int cls, IntPtr info, uint len);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        private static readonly IntPtr is_ = Olustur();

        private static IntPtr Olustur()
        {
            IntPtr j = CreateJobObject(IntPtr.Zero, null);
            // JOBOBJECT_EXTENDED_LIMIT_INFORMATION (x64: 144 bayt); LimitFlags ofset 16
            int boy = 144;
            IntPtr bilgi = System.Runtime.InteropServices.Marshal.AllocHGlobal(boy);
            for (int i = 0; i < boy; i += 4) System.Runtime.InteropServices.Marshal.WriteInt32(bilgi, i, 0);
            System.Runtime.InteropServices.Marshal.WriteInt32(bilgi, 16, 0x2000); // KILL_ON_JOB_CLOSE
            SetInformationJobObject(j, 9, bilgi, (uint)boy);
            System.Runtime.InteropServices.Marshal.FreeHGlobal(bilgi);
            return j;
        }

        public static void Ekle(Process p)
        {
            try { AssignProcessToJobObject(is_, p.Handle); } catch { }
        }
    }

    internal static class Birlestirici
    {
        private static string IzBasliklari(bool mikrofon)
        {
            string s = "-metadata:s:v:0 handler_name=Goruntu -metadata:s:a:0 title=Oyun -metadata:s:a:0 handler_name=Oyun -disposition:a:0 default ";
            if (mikrofon) s += "-metadata:s:a:1 title=Mikrofon -metadata:s:a:1 handler_name=Mikrofon -disposition:a:1 0 ";
            return s;
        }

        /// <summary>.ts parçalarını ardı ardına ffmpeg'e akıtır; yeniden kodlamadan MP4 (+faststart).
        /// kisaOlan: ses ve görüntüden kısa olanda bitir (bölüm uç uca eklenirken kayma birikmesin).</summary>
        public static bool TsdenMp4(string ffmpeg, List<string> parcalar, string cikis, bool mikrofon, bool basliklar, bool kisaOlan, out string hata)
        {
            // 21 Kas: "-fflags +discardcorrupt" kaldırıldı. Parçalar uç uca eklenince her dosyanın sayacı (CC) 0'dan
            // başladığı için ffmpeg sağlam son kareyi "bozuk" sanıyordu; bayrak onu atıyordu: her 2 sn'de 1 kare eksik
            // (33 dk maçta ~950 kare). Yarım kalmış son parça (çökme) bayraksız da birleşiyor, en çok son kare bozuk olur.
            string arg = "-hide_banner -nostats -loglevel error -y -f mpegts -i pipe:0 -map 0:v:0 -map 0:a -c copy " +
                         (kisaOlan ? "-shortest " : "") +
                         (basliklar ? IzBasliklari(mikrofon) + "-movflags +faststart " : "") + "\"" + cikis + "\"";
            var p = Baslat(ffmpeg, arg, true);
            var hataMetni = new StringBuilder();
            p.ErrorDataReceived += (s, e) => { if (e.Data != null && hataMetni.Length < 4000) hataMetni.AppendLine(e.Data); };
            p.BeginErrorReadLine();
            try
            {
                var giris = p.StandardInput.BaseStream;
                var tampon = new byte[1 << 20];
                foreach (var f in parcalar)
                {
                    using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        int n;
                        while ((n = fs.Read(tampon, 0, tampon.Length)) > 0) giris.Write(tampon, 0, n);
                    }
                }
                giris.Close();
            }
            catch (IOException) { /* ffmpeg erken kapandı; çıkış kodu söyler */ }
            p.WaitForExit();
            hata = p.ExitCode == 0 ? null : "ffmpeg birleştirme hatası: " + hataMetni.ToString().Trim();
            if (hata != null) Gunluk.Yaz(hata);
            return p.ExitCode == 0 && File.Exists(cikis);
        }

        public static bool Mp4leriBirlestir(string ffmpeg, List<string> dosyalar, string cikis, bool mikrofon, out string hata)
        {
            string liste = cikis + ".liste.txt";
            File.WriteAllLines(liste, dosyalar.Select(d => "file '" + d.Replace("\\", "/").Replace("'", "'\\''") + "'"));
            string arg = "-hide_banner -nostats -loglevel error -y -f concat -safe 0 -i \"" + liste + "\" -map 0:v:0 -map 0:a -c copy " +
                         IzBasliklari(mikrofon) + "-movflags +faststart \"" + cikis + "\"";
            var p = Baslat(ffmpeg, arg, false);
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit();
            try { File.Delete(liste); } catch { }
            hata = p.ExitCode == 0 ? null : "ffmpeg birleştirme hatası: " + err.Trim();
            if (hata != null) Gunluk.Yaz(hata);
            return p.ExitCode == 0;
        }

        public static double Sure(string ffmpeg, string dosya)
        {
            try
            {
                string ffprobe = Path.Combine(Path.GetDirectoryName(ffmpeg) ?? "", "ffprobe.exe");
                if (!File.Exists(ffprobe)) ffprobe = "ffprobe";
                var p = new Process
                {
                    StartInfo = new ProcessStartInfo(ffprobe, "-v error -show_entries format=duration -of csv=p=0 \"" + dosya + "\"")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }
                };
                p.Start();
                string s = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                double d;
                return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? Math.Round(d, 3) : 0;
            }
            catch { return 0; }
        }

        private static Process Baslat(string ffmpeg, string arg, bool girdi)
        {
            var p = new Process
            {
                StartInfo = new ProcessStartInfo(ffmpeg, arg)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = girdi,
                    RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8
                }
            };
            p.Start();
            IsNesnesi.Ekle(p);
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            return p;
        }
    }
}
