// TFT Kayıt: tepside bekler; oyun süreci açılınca maçı kaydeder, ğ+ü ile son 2,5 dakikayı klip yapar,
// maç bitince "Bu maçı saklayayım mı?" diye sorar. Oyun kapalıyken hiçbir şey kaydetmez.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace TftKayit
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            bool yeni;
            using (var mutex = new Mutex(true, "TftKayit.TekKopya", out yeni))
            {
                if (!yeni) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TepsiUygulamasi());
                GC.KeepAlive(mutex);
            }
        }
    }

    internal sealed class TepsiUygulamasi : ApplicationContext
    {
        private readonly Ayarlar ayar;
        private readonly NotifyIcon tepsi;
        private readonly ToolStripMenuItem durumOgesi, klipOgesi, mikrofonOgesi;
        private readonly Icon bosSimge, kayitSimge;
        private readonly SynchronizationContext ui;
        private readonly KlavyeKancasi kanca;
        private readonly System.Threading.Timer izleyici;
        private readonly object kilit = new object();
        private readonly string ffmpeg;
        private Oturum oturum;
        private int oturumPid;
        private string basarisizMac;
        private readonly MacIzleyici mac = new MacIzleyici(MacIzleyici.VarsayilanYol);
        // Yeni TFT istemcisi maçlar arasında açık kalır: maç başı/sonu günlükten okunur.
        private bool GunlukModu { get { return ayar.SurecKokAdi.StartsWith("TFTClient", StringComparison.OrdinalIgnoreCase); } }
        private bool sonlaniyor, cikiliyor;

        public TepsiUygulamasi()
        {
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            ayar = Ayarlar.Yukle();
            ffmpeg = FfmpegBul();
            bosSimge = Simge(false);
            kayitSimge = Simge(true);

            var menu = new ContextMenuStrip();
            durumOgesi = new ToolStripMenuItem("Durum: bekliyor (oyun kapalı)") { Enabled = false };
            klipOgesi = new ToolStripMenuItem("Son 2,5 dk'yı kaydet (ğ+ü)", null, delegate { KlipIste(); }) { Enabled = false };
            mikrofonOgesi = new ToolStripMenuItem("Mikrofonu kaydet", null, delegate { MikrofonDegistir(); })
            { Checked = ayar.MikrofonKaydet };
            menu.Items.Add(durumOgesi);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(klipOgesi);
            menu.Items.Add(mikrofonOgesi);
            menu.Items.Add("Klasörü aç", null, delegate { KlasoruAc(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Çıkış", null, delegate { Cik(); });

            tepsi = new NotifyIcon
            {
                Icon = bosSimge, Text = "TFT Kayıt: bekliyor", ContextMenuStrip = menu, Visible = true
            };
            tepsi.DoubleClick += delegate { KlasoruAc(); };

            kanca = new KlavyeKancasi(KlipIste);
            if (ffmpeg == null) Bildir("ffmpeg bulunamadı. Kayıt yapılamaz; ffmpeg'i PATH'e ekleyip programı yeniden başlat.", true);
            else if (!kanca.Kuruldu) Bildir("ğ+ü kısayolu kurulamadı. Klip için tepsi menüsünü kullan.", true);
            Gunluk.Yaz("Başladı. Süreç: " + ayar.SurecAdi + ", kodlayıcı: " + ayar.Kodlayici + ", klasör: " + ayar.CikisKlasoru);

            SystemEvents.SessionEnding += delegate { AcilDurdur(); };
            if (ffmpeg != null)
            {
                DateTime acilis = DateTime.Now; // bundan sonra açılan oturum şu an kaydediliyordur, kurtarılmaz
                ThreadPool.QueueUserWorkItem(_ => { try { Oturum.ArtiklariKurtar(ayar, ffmpeg, acilis); } catch { } });
            }
            izleyici = new System.Threading.Timer(_ => Izle(), null, 1000, 2000);
            HafizaKirp();
        }

        // ---------------- Oyun süreci izleme ----------------

        private void Izle()
        {
            if (ffmpeg == null || cikiliyor) return;
            if (!Monitor.TryEnter(kilit)) return;
            try
            {
                bool gunluk = GunlukModu;
                if (gunluk && mac.Guncelle()) Gunluk.Yaz(mac.OyunIcinde ? "Günlük: maç başladı (" + mac.MacAnahtari + ")" : "Günlük: maç bitti / lobide");
                if (oturum == null)
                {
                    var surecler = Process.GetProcessesByName(ayar.SurecKokAdi);
                    int pid = surecler.Length > 0 ? surecler.OrderBy(p => p.Id).First().Id : 0;
                    foreach (var p in surecler) p.Dispose();
                    bool macta = !gunluk || mac.OyunIcinde;
                    string anahtar = gunluk ? mac.MacAnahtari : pid.ToString();
                    if (pid != 0 && macta && anahtar != basarisizMac && !sonlaniyor) OturumBaslat(pid, anahtar);
                }
                else if (!SurecCalisiyor(oturumPid) || (gunluk && !mac.OyunIcinde))
                {
                    var o = oturum;
                    oturum = null;
                    sonlaniyor = true;
                    DurumYaz("Durum: maç kaydı hazırlanıyor…", false);
                    ThreadPool.QueueUserWorkItem(_ => MacBitti(o));
                }
            }
            catch (Exception ex) { Gunluk.Yaz("İzleme hatası: " + ex.Message); }
            finally { Monitor.Exit(kilit); }
        }

        private bool SurecCalisiyor(int pid)
        {
            try
            {
                using (var p = Process.GetProcessById(pid))
                    return !p.HasExitedSafe() && string.Equals(p.ProcessName, ayar.SurecKokAdi, StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        private void OturumBaslat(int pid, string anahtar)
        {
            var yeniAyar = Ayarlar.Yukle(); // mikrofon vb. son seçimler
            ayar.MikrofonKaydet = yeniAyar.MikrofonKaydet;
            try
            {
                oturum = new Oturum(ayar, pid, ffmpeg, Bildir, m => DurumYaz(m, true));
                oturumPid = pid;
                oturum.Baslat();
                DurumYaz("Durum: kaydediyor" + (oturum.Mikrofonlu ? " (mikrofon açık)" : ""), true);
                Gunluk.Yaz("Oyun bulundu (pid " + pid + "), kayıt başladı.");
            }
            catch (Exception ex)
            {
                Gunluk.Yaz("Kayıt başlatılamadı: " + ex);
                Bildir("Kayıt başlatılamadı: " + ex.Message, true);
                oturum = null;
                basarisizMac = anahtar; // aynı maç için tekrar tekrar denenmesin
            }
        }

        private void MacBitti(Oturum o)
        {
            double sure; string hata;
            string dosya = null;
            try { dosya = o.Bitir(out sure, out hata); }
            catch (Exception ex) { sure = 0; hata = ex.Message; Gunluk.Yaz("Maç sonu hatası: " + ex); }
            Gunluk.Yaz("Maç bitti: " + (dosya ?? ("dosya yok: " + hata)));
            ui.Post(_ =>
            {
                lock (kilit) sonlaniyor = false;
                DurumYaz("Durum: bekliyor (oyun kapalı)", false);
                if (cikiliyor) return;
                if (dosya != null) new SorPenceresi(dosya, sure, Bildir).Show();
                else Bildir("Maç kaydı oluşturulamadı: " + hata, true);
            }, null);
        }

        // ---------------- ğ+ü ----------------

        private void KlipIste()
        {
            Oturum o;
            lock (kilit) o = oturum;
            if (o == null) return; // oyun yokken kısayol sessizce yok sayılır
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string hata;
                string dosya = o.Klip(out hata);
                if (dosya != null)
                {
                    Bip.Cal();
                    Bildir("Klip kaydedildi: " + Path.GetFileName(dosya), false);
                }
                else Bildir("Klip kaydedilemedi: " + hata, true);
            });
        }

        // ---------------- Menü ----------------

        private void MikrofonDegistir()
        {
            ayar.MikrofonKaydet = !ayar.MikrofonKaydet;
            mikrofonOgesi.Checked = ayar.MikrofonKaydet;
            ayar.Kaydet();
            Oturum o;
            lock (kilit) o = oturum;
            if (o != null)
                Bildir("Mikrofon " + (ayar.MikrofonKaydet ? "açıldı" : "kapandı") + ". Bu maçta değişmez, sonraki maçtan itibaren geçerli.", false);
        }

        private void KlasoruAc()
        {
            try
            {
                Directory.CreateDirectory(ayar.CikisKlasoru);
                Process.Start("explorer.exe", "\"" + ayar.CikisKlasoru + "\"");
            }
            catch (Exception ex) { Bildir("Klasör açılamadı: " + ex.Message, true); }
        }

        private void Cik()
        {
            cikiliyor = true;
            izleyici.Dispose();
            Oturum o;
            lock (kilit) { o = oturum; oturum = null; }
            if (o != null)
            {
                // Maç sürerken çıkılırsa kayıt bitirilip saklanır (soru sorulmaz).
                DurumYaz("Durum: kayıt bitiriliyor…", false);
                Application.DoEvents();
                double s; string h;
                o.Bitir(out s, out h);
            }
            kanca.Dispose();
            tepsi.Visible = false;
            tepsi.Dispose();
            ExitThread();
        }

        private void AcilDurdur()
        {
            Oturum o;
            lock (kilit) o = oturum;
            if (o != null) o.AcilDurdur(); // parçalar sağlam kalır, açılışta maç dosyasına çevrilir
        }

        // ---------------- Yardımcılar ----------------

        private void DurumYaz(string metin, bool kayit)
        {
            ui.Post(_ =>
            {
                durumOgesi.Text = metin;
                klipOgesi.Enabled = kayit;
                tepsi.Icon = kayit ? kayitSimge : bosSimge;
                string t = "TFT Kayıt: " + metin.Replace("Durum: ", "");
                tepsi.Text = t.Length > 63 ? t.Substring(0, 63) : t;
            }, null);
        }

        private void Bildir(string mesaj, bool hata)
        {
            ui.Post(_ =>
            {
                if (!tepsi.Visible) return;
                tepsi.ShowBalloonTip(hata ? 6000 : 2500, "TFT Kayıt", mesaj, hata ? ToolTipIcon.Warning : ToolTipIcon.Info);
            }, null);
            if (hata) Gunluk.Yaz("Uyarı: " + mesaj);
        }

        private static string FfmpegBul()
        {
            string yol = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var d in yol.Split(';'))
            {
                try
                {
                    string f = Path.Combine(d.Trim().Trim('"'), "ffmpeg.exe");
                    if (d.Trim().Length > 0 && File.Exists(f)) return f;
                }
                catch { }
            }
            return null;
        }

        private static Icon Simge(bool kayit)
        {
            var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var zemin = new SolidBrush(Color.FromArgb(20, 20, 22)))
                    g.FillEllipse(zemin, 1, 1, 30, 30);
                using (var kalem = new Pen(Color.FromArgb(201, 166, 107), 2.5f))
                    g.DrawEllipse(kalem, 2.5f, 2.5f, 27, 27);
                if (kayit)
                    using (var kirmizi = new SolidBrush(Color.FromArgb(230, 50, 50)))
                        g.FillEllipse(kirmizi, 9, 9, 14, 14);
                else
                    using (var gri = new SolidBrush(Color.FromArgb(120, 120, 125)))
                        g.FillEllipse(gri, 12, 12, 8, 8);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        [DllImport("psapi.dll")] private static extern bool EmptyWorkingSet(IntPtr process);

        private static void HafizaKirp()
        {
            // Açılıştaki geçici belleği bırak; boşta küçük kalsın.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            try { EmptyWorkingSet(Process.GetCurrentProcess().Handle); } catch { }
        }
    }

    internal static class SurecUzanti
    {
        public static bool HasExitedSafe(this Process p)
        {
            try { return p.HasExited; } catch { return false; } // erişim izni yoksa çalışıyor say
        }
    }

    /// <summary>Kısa, alçak sesli "bip" (varsayılan ses aygıtına; kayda girmez).</summary>
    internal static class Bip
    {
        private static byte[] wav;

        public static void Cal()
        {
            try
            {
                if (wav == null) wav = Uret();
                using (var sp = new SoundPlayer(new MemoryStream(wav))) sp.PlaySync();
            }
            catch { }
        }

        private static byte[] Uret()
        {
            const int hz = 44100;
            int n = hz * 140 / 1000;
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(new[] { 'R', 'I', 'F', 'F' }); w.Write(36 + n * 2);
            w.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' }); w.Write(16);
            w.Write((short)1); w.Write((short)1); w.Write(hz); w.Write(hz * 2); w.Write((short)2); w.Write((short)16);
            w.Write(new[] { 'd', 'a', 't', 'a' }); w.Write(n * 2);
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / hz;
                double zarf = Math.Min(1.0, Math.Min(i, n - i) / (hz * 0.01));
                double f = i < n / 2 ? 880 : 1320;
                w.Write((short)(Math.Sin(2 * Math.PI * f * t) * 0.18 * zarf * short.MaxValue));
            }
            w.Flush();
            return ms.ToArray();
        }
    }

    /// <summary>Maç sonu: "Bu maçı saklayayım mı?" (Sakla / Sil). Cevap verilmezse dosya kalır.</summary>
    internal sealed class SorPenceresi : Form
    {
        private readonly string dosya;
        private readonly Action<string, bool> bildir;

        public SorPenceresi(string dosya, double sure, Action<string, bool> bildir)
        {
            this.dosya = dosya;
            this.bildir = bildir;
            Text = "TFT Kayıt";
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = true;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(20, 20, 22);
            ForeColor = Color.FromArgb(232, 226, 214);
            Font = new Font("Segoe UI", 10.5f);
            ClientSize = new Size(360, 128);

            var baslik = new Label
            {
                Text = "Bu maçı saklayayım mı?", Font = new Font("Segoe UI", 13f, FontStyle.Bold),
                AutoSize = true, Location = new Point(16, 12)
            };
            var ayrinti = new Label
            {
                Text = Path.GetFileName(dosya) + "  ·  " + SureMetni(sure),
                ForeColor = Color.FromArgb(170, 165, 155), AutoSize = true, Location = new Point(18, 46)
            };
            var sakla = Dugme("Sakla", new Point(150, 82), Color.FromArgb(201, 166, 107), Color.FromArgb(20, 20, 22));
            var sil = Dugme("Sil", new Point(258, 82), Color.FromArgb(60, 60, 64), Color.FromArgb(232, 226, 214));
            sakla.Click += delegate { Close(); };
            sil.Click += delegate { Sil(); };
            Controls.AddRange(new Control[] { baslik, ayrinti, sakla, sil });
            AcceptButton = sakla;

            var alan = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(alan.Right - Width - 16, alan.Bottom - Height - 16);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        private static Button Dugme(string metin, Point yer, Color zemin, Color yazi)
        {
            var b = new Button
            {
                Text = metin, Location = yer, Size = new Size(90, 32), FlatStyle = FlatStyle.Flat,
                BackColor = zemin, ForeColor = yazi, Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        private static string SureMetni(double s)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, s));
            return t.TotalHours >= 1 ? string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds)
                                     : string.Format("{0}:{1:00}", t.Minutes, t.Seconds);
        }

        private void Sil()
        {
            try
            {
                File.Delete(dosya);
                string json = Path.ChangeExtension(dosya, ".json");
                if (File.Exists(json)) File.Delete(json);
                Gunluk.Yaz("Maç silindi: " + dosya);
                bildir("Maç kaydı silindi (klipler duruyor).", false);
            }
            catch (Exception ex) { bildir("Silinemedi: " + ex.Message, true); }
            Close();
        }
    }
}
