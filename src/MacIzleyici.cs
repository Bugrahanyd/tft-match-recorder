using System;
using System.IO;
using System.Text;

namespace TftKayit
{
    // Yeni TFT istemcisi (TFTClient-Win64-Shipping) maçlar arasında kapanmıyor.
    // Maç başı/sonu oyunun kendi günlüğünden okunur:
    //   başlangıç: "LogLoad: LoadMap: 192.207.0.33:7494/...?game=/Set_19/..."  (sunucuya bağlandı)
    //   bitiş:     "LogLoad: LoadMap: /Mode_Bootstrap/Bootstrap?closed" ya da yerel bir haritaya dönüş
    internal sealed class MacIzleyici
    {
        private readonly string yol;
        private long konum;
        private string artik = "";

        public bool OyunIcinde { get; private set; }
        public string MacAnahtari { get; private set; } // her maç için farklı (sunucu adresi + saat)

        public MacIzleyici(string yol) { this.yol = yol; }

        public static string VarsayilanYol
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"TFT\Saved\Logs\TFT.log"); }
        }

        public bool Var { get { return File.Exists(yol); } }

        // Yeni satırları okur; durum değiştiyse true döner.
        public bool Guncelle()
        {
            bool onceki = OyunIcinde;
            try
            {
                if (!File.Exists(yol)) { OyunIcinde = false; konum = 0; artik = ""; return onceki; }
                using (var fs = new FileStream(yol, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length < konum) { konum = 0; artik = ""; OyunIcinde = false; } // istemci yeniden açıldı, günlük yenilendi
                    if (fs.Length == konum) return onceki != OyunIcinde;
                    fs.Seek(konum, SeekOrigin.Begin);
                    var buf = new byte[fs.Length - konum];
                    int n = 0;
                    while (n < buf.Length) { int r = fs.Read(buf, n, buf.Length - n); if (r <= 0) break; n += r; }
                    konum += n;
                    string metin = artik + Encoding.UTF8.GetString(buf, 0, n);
                    int son = metin.LastIndexOf('\n');
                    if (son < 0) { artik = metin; return onceki != OyunIcinde; }
                    artik = metin.Substring(son + 1);
                    foreach (var satir in metin.Substring(0, son).Split('\n')) Isle(satir);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return onceki != OyunIcinde;
        }

        private void Isle(string satir)
        {
            int i = satir.IndexOf("LogLoad: LoadMap: ", StringComparison.Ordinal);
            if (i < 0) return;
            string hedef = satir.Substring(i + 18).Trim();
            if (hedef.StartsWith("/"))
            {
                OyunIcinde = false; // yerel harita: lobi / maç bitti
            }
            else if (hedef.IndexOf("game=/", StringComparison.Ordinal) >= 0)
            {
                OyunIcinde = true;
                int bolu = hedef.IndexOf('/');
                string sunucu = bolu > 0 ? hedef.Substring(0, bolu) : hedef;
                string saat = satir.Length > 25 && satir[0] == '[' ? satir.Substring(1, 23) : "";
                MacAnahtari = sunucu + "@" + saat;
            }
        }
    }
}
