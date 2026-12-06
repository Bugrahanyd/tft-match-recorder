// Ayarlar: exe'nin yanındaki ayarlar.json. Yoksa varsayılanlarla yazılır.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace TftKayit
{
    internal sealed class Ayarlar
    {
        public string SurecAdi = "TFTClient-Win64-Shipping.exe"; // yeni TFT istemcisi (eski: League of Legends.exe)
        public int ArabellekSaniye = 150;
        public string Kodlayici = "ddagrab-amf"; // amf-ekran | ddagrab-amf | ddagrab-nvenc
        public int KareHizi = 30;              // kayıt fps; 21 Kas: 60'ta ddagrab ~31 kare yakalayıp tekrarla dolduruyordu (takılma)
        public int Kalite = 22;                // QP (düşük = daha kaliteli, daha büyük dosya)
        public bool MikrofonKaydet = false;
        public string MikrofonCihazi = "";     // boş: adında DJI/Wireless geçen, yoksa varsayılan mikrofon
        public int MikrofonKazancDb = 18;      // mikrofon izine eklenen yükseltme (dB); 0 = kapalı. Üstüne sınırlayıcı: patlamaz
        public string Klasor = "";             // boş: <Videolar>\TFT Kayit
        public int SesKaydirmaMs = 0;          // + değer sesi geciktirir

        public static string Yol
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ayarlar.json"); }
        }

        public string CikisKlasoru
        {
            get
            {
                return string.IsNullOrWhiteSpace(Klasor)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "TFT Kayit")
                    : Klasor;
            }
        }

        public string SurecKokAdi
        {
            get
            {
                string s = SurecAdi.Trim();
                return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s.Substring(0, s.Length - 4) : s;
            }
        }

        public static Ayarlar Yukle()
        {
            var a = new Ayarlar();
            try
            {
                if (File.Exists(Yol))
                {
                    var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(Yol, Encoding.UTF8));
                    object v;
                    if (d.TryGetValue("surecAdi", out v) && v is string) a.SurecAdi = (string)v;
                    if (d.TryGetValue("arabellekSaniye", out v) && v is int) a.ArabellekSaniye = Math.Max(10, (int)v);
                    if (d.TryGetValue("kodlayici", out v) && v is string) a.Kodlayici = (string)v;
                    if (d.TryGetValue("kareHizi", out v) && v is int) a.KareHizi = Math.Max(10, Math.Min(120, (int)v));
                    if (d.TryGetValue("kalite", out v) && v is int) a.Kalite = Math.Max(1, Math.Min(51, (int)v));
                    if (d.TryGetValue("mikrofonKaydet", out v) && v is bool) a.MikrofonKaydet = (bool)v;
                    if (d.TryGetValue("mikrofonCihazi", out v) && v is string) a.MikrofonCihazi = (string)v;
                    if (d.TryGetValue("mikrofonKazancDb", out v) && v is int) a.MikrofonKazancDb = Math.Max(0, Math.Min(40, (int)v));
                    if (d.TryGetValue("klasor", out v) && v is string) a.Klasor = (string)v;
                    if (d.TryGetValue("sesKaydirmaMs", out v) && v is int) a.SesKaydirmaMs = (int)v;
                }
            }
            catch (Exception ex) { Gunluk.Yaz("ayarlar.json okunamadı, varsayılanlar kullanılıyor: " + ex.Message); }
            if (!File.Exists(Yol)) a.Kaydet();
            return a;
        }

        public void Kaydet()
        {
            var j = new JsonYazici();
            j.Ac();
            j.Alan("surecAdi", SurecAdi);
            j.Alan("arabellekSaniye", ArabellekSaniye);
            j.Alan("kodlayici", Kodlayici);
            j.Alan("kareHizi", KareHizi);
            j.Alan("kalite", Kalite);
            j.Alan("mikrofonKaydet", MikrofonKaydet);
            j.Alan("mikrofonCihazi", MikrofonCihazi);
            j.Alan("mikrofonKazancDb", MikrofonKazancDb);
            j.Alan("klasor", Klasor);
            j.Alan("sesKaydirmaMs", SesKaydirmaMs);
            j.Kapat();
            try { File.WriteAllText(Yol, j.ToString(), new UTF8Encoding(false)); }
            catch (Exception ex) { Gunluk.Yaz("ayarlar.json yazılamadı: " + ex.Message); }
        }
    }

    /// <summary>Okunaklı, tek seviyeli JSON yazıcı (diziler sayı listesi olabilir).</summary>
    internal sealed class JsonYazici
    {
        private readonly StringBuilder sb = new StringBuilder();
        private bool ilk = true;

        public void Ac() { sb.Append("{"); }
        public void Kapat() { sb.Append("\n}\n"); }

        private void Anahtar(string k)
        {
            sb.Append(ilk ? "\n  " : ",\n  ");
            ilk = false;
            sb.Append(Metin(k)).Append(": ");
        }

        public void Alan(string k, string v) { Anahtar(k); sb.Append(v == null ? "null" : Metin(v)); }
        public void Alan(string k, int v) { Anahtar(k); sb.Append(v.ToString(CultureInfo.InvariantCulture)); }
        public void Alan(string k, double v) { Anahtar(k); sb.Append(v.ToString("0.###", CultureInfo.InvariantCulture)); }
        public void Alan(string k, bool v) { Anahtar(k); sb.Append(v ? "true" : "false"); }
        public void Alan(string k, IEnumerable<double> v)
        {
            Anahtar(k);
            sb.Append("[");
            bool i = true;
            foreach (var x in v) { if (!i) sb.Append(", "); i = false; sb.Append(x.ToString("0.###", CultureInfo.InvariantCulture)); }
            sb.Append("]");
        }

        public static string Metin(string s)
        {
            var b = new StringBuilder("\"");
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': b.Append("\\\""); break;
                    case '\\': b.Append("\\\\"); break;
                    case '\n': b.Append("\\n"); break;
                    case '\r': b.Append("\\r"); break;
                    case '\t': b.Append("\\t"); break;
                    default:
                        if (c < 0x20) b.Append("\\u").Append(((int)c).ToString("x4"));
                        else b.Append(c);
                        break;
                }
            }
            return b.Append('"').ToString();
        }

        public override string ToString() { return sb.ToString(); }
    }

    internal static class Gunluk
    {
        private static readonly object kilit = new object();
        public static string Yol { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "kayit.log"); } }

        public static void Yaz(string s)
        {
            lock (kilit)
            {
                try
                {
                    var fi = new FileInfo(Yol);
                    if (fi.Exists && fi.Length > 1024 * 1024) File.Delete(Yol);
                    File.AppendAllText(Yol, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + Environment.NewLine,
                        new UTF8Encoding(false));
                }
                catch { }
            }
        }
    }
}
