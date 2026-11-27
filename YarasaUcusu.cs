// =====================================================================
//  YARASA UÇUŞU — KARANLIK ORMAN  (Unity C# portu)
//  HTML5 canvas sürümünün birebir portudur: fizik, sabitler, ağaç üretimi,
//  1/25 boşluk, 1/15 dar geçit, nadir meyveler, gece-gündüz sonar döngüsü,
//  atılma (dash), Koca Ayak, ses efektleri, skor kaydı ve çizimler aynıdır.
//
//  KURULUM
//   1) Sahneye boş bir GameObject ekle (ör. "YarasaUcusu").
//   2) Bu script'i o nesneye ekle. Sahnede bir Main Camera olmalı.
//   3) Play. (Başka bir şey gerekmez: çizim, arayüz ve ses kod ile üretilir.)
//
//  NOTLAR
//   - Çizim GL ile yapılır (Built-in, URP, HDRP'de OnGUI içinde çalışır).
//     Kenarlar daha yumuşak olsun diye Project Settings > Quality > MSAA aç.
//   - Girdi: hem eski Input Manager hem yeni Input System desteklenir.
//   - Unity'nin varsayılan fontu emoji içermez; emojiler düz yazıya çevrildi.
//   - İstersen "ozelFont" alanına Cinzel/Outfit gibi bir font atayabilirsin.
// =====================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
#if !ENABLE_LEGACY_INPUT_MANAGER && ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace YarasaUcusuOyunu
{
    // =================================================================
    //  GRADYAN (canvas createLinearGradient / createRadialGradient karşılığı)
    // =================================================================
    internal sealed class Gradyan
    {
        public readonly List<float> konum = new List<float>(4);
        public readonly List<Color> renk = new List<Color>(4);

        public Gradyan Temizle() { konum.Clear(); renk.Clear(); return this; }
        public Gradyan Ekle(float t, Color c) { konum.Add(t); renk.Add(c); return this; }

        public Color At(float x)
        {
            int n = konum.Count;
            if (n == 0) return Color.clear;
            if (x <= konum[0]) return renk[0];
            for (int i = 1; i < n; i++)
            {
                if (x <= konum[i])
                {
                    float k = (x - konum[i - 1]) / Mathf.Max(1e-6f, konum[i] - konum[i - 1]);
                    return Color.Lerp(renk[i - 1], renk[i], k);
                }
            }
            return renk[n - 1];
        }
    }

    // =================================================================
    //  TUVAL: canvas 2D benzeri, GL ile çizen küçük vektör çizim sınıfı
    // =================================================================
    internal sealed class Tuval
    {
        const float TAU = Mathf.PI * 2f;

        // Dönüşüm matrisi: x' = ma*x + mc*y + me ; y' = mb*x + md*y + mf
        float ma = 1f, mb = 0f, mc = 0f, md = 1f, me = 0f, mf = 0f;
        public float alfa = 1f;

        struct Durum { public float ma, mb, mc, md, me, mf, alfa; }
        readonly Stack<Durum> yigin = new Stack<Durum>();

        readonly List<Vector2> konumlar = new List<Vector2>(32768);
        readonly List<Color> renkler = new List<Color>(32768);

        public readonly List<Vector2> yol = new List<Vector2>(128);
        readonly List<int> indeks = new List<int>(256);
        readonly List<int> kalan = new List<int>(128);
        readonly List<Vector2> sol = new List<Vector2>(128);
        readonly List<Vector2> sag = new List<Vector2>(128);
        readonly List<float> kirilim = new List<float>(8);

        // Birleşik (union) şekiller: tek alfa ile iç dikişsiz doldurma için
        readonly List<List<Vector2>> sekiller = new List<List<Vector2>>();
        readonly List<bool> sekilKonveks = new List<bool>();
        readonly List<float> sekilMin = new List<float>();
        readonly List<float> sekilMaks = new List<float>();
        int sekilSayisi;
        readonly List<float> xler = new List<float>(16);
        readonly List<Vector2> araliklar = new List<Vector2>(32);
        static readonly Comparison<Vector2> aralikKiyas = (p, q) => p.x.CompareTo(q.x);

        // ---------------- durum ----------------
        public void Sifirla(float olcek)
        {
            ma = olcek; mb = 0f; mc = 0f; md = olcek; me = 0f; mf = 0f;
            alfa = 1f;
            yigin.Clear(); konumlar.Clear(); renkler.Clear(); yol.Clear();
            sekilSayisi = 0;
        }

        public void Kaydet()
        {
            yigin.Push(new Durum { ma = ma, mb = mb, mc = mc, md = md, me = me, mf = mf, alfa = alfa });
        }

        public void Geri()
        {
            if (yigin.Count == 0) return;
            Durum d = yigin.Pop();
            ma = d.ma; mb = d.mb; mc = d.mc; md = d.md; me = d.me; mf = d.mf; alfa = d.alfa;
        }

        public void Oteleme(float x, float y)
        {
            me += ma * x + mc * y;
            mf += mb * x + md * y;
        }

        public void Dondur(float r)
        {
            float cs = Mathf.Cos(r), sn = Mathf.Sin(r);
            float na = ma * cs + mc * sn;
            float nb = mb * cs + md * sn;
            float nc = -ma * sn + mc * cs;
            float nd = -mb * sn + md * cs;
            ma = na; mb = nb; mc = nc; md = nd;
        }

        public void Olcekle(float sx, float sy)
        {
            ma *= sx; mb *= sx; mc *= sy; md *= sy;
        }

        Vector2 Don(float x, float y) { return new Vector2(ma * x + mc * y + me, mb * x + md * y + mf); }
        Vector2 Don(Vector2 p) { return Don(p.x, p.y); }

        static int Dilim(float r) { return Mathf.Clamp((int)(10f + r * 0.55f), 12, 48); }

        // ---------------- ilkel emisyon ----------------
        void Ucgen(Vector2 p0, Vector2 p1, Vector2 p2, Color c0, Color c1, Color c2)
        {
            c0.a *= alfa; c1.a *= alfa; c2.a *= alfa;
            konumlar.Add(p0); renkler.Add(c0);
            konumlar.Add(p1); renkler.Add(c1);
            konumlar.Add(p2); renkler.Add(c2);
        }

        void Ucgen(Vector2 p0, Vector2 p1, Vector2 p2, Color c)
        {
            Ucgen(p0, p1, p2, c, c, c);
        }

        void Dortgen(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, Color c0, Color c1, Color c2, Color c3)
        {
            Ucgen(p0, p1, p2, c0, c1, c2);
            Ucgen(p0, p2, p3, c0, c2, c3);
        }

        void Dortgen(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, Color c)
        {
            Dortgen(p0, p1, p2, p3, c, c, c, c);
        }

        // ---------------- temel şekiller ----------------
        public void Dikdortgen(float x, float y, float w, float h, Color c)
        {
            if (w <= 0f || h <= 0f) return;
            Dortgen(Don(x, y), Don(x + w, y), Don(x + w, y + h), Don(x, y + h), c);
        }

        public void UcgenDoldur(float x0, float y0, float x1, float y1, float x2, float y2, Color c)
        {
            Ucgen(Don(x0, y0), Don(x1, y1), Don(x2, y2), c);
        }

        public void Daire(float cx, float cy, float r, Color c) { Elips(cx, cy, r, r, 0f, c); }

        public void Elips(float cx, float cy, float rx, float ry, float donus, Color c)
        {
            int n = Dilim(Mathf.Max(rx, ry));
            float cr = Mathf.Cos(donus), sr = Mathf.Sin(donus);
            Vector2 m = Don(cx, cy);
            Vector2 onceki = Vector2.zero;
            for (int i = 0; i <= n; i++)
            {
                float ang = i * TAU / n;
                float ex = Mathf.Cos(ang) * rx, ey = Mathf.Sin(ang) * ry;
                Vector2 p = Don(cx + ex * cr - ey * sr, cy + ex * sr + ey * cr);
                if (i > 0) Ucgen(m, onceki, p, c);
                onceki = p;
            }
        }

        public void YuvarlakDikdortgen(float x, float y, float w, float h, float r, Color c)
        {
            float rad = Mathf.Min(r, w * 0.5f, h * 0.5f);
            yol.Clear();
            const int adim = 6;
            // sağ-üst, sağ-alt, sol-alt, sol-üst köşeler
            KoseEkle(x + w - rad, y + rad, rad, -Mathf.PI * 0.5f, 0f, adim);
            KoseEkle(x + w - rad, y + h - rad, rad, 0f, Mathf.PI * 0.5f, adim);
            KoseEkle(x + rad, y + h - rad, rad, Mathf.PI * 0.5f, Mathf.PI, adim);
            KoseEkle(x + rad, y + rad, rad, Mathf.PI, Mathf.PI * 1.5f, adim);
            YolDoldur(c);
        }

        void KoseEkle(float cx, float cy, float r, float a0, float a1, int n)
        {
            for (int i = 0; i <= n; i++)
            {
                float a = Mathf.Lerp(a0, a1, i / (float)n);
                YolaNokta(cx + Mathf.Cos(a) * r, cy + Mathf.Sin(a) * r);
            }
        }

        public void DaireHalka(float cx, float cy, float r, float genislik, Color c)
        {
            YolBaslat();
            YolaElips(cx, cy, r, r, 0f);
            YolCizgi(genislik, c, true, false);
        }

        // ---------------- gradyanlar ----------------
        public void DikdortgenGradyan(float x, float y, float w, float h, bool dikey, float g0, float g1, Gradyan gr)
        {
            if (w <= 0f || h <= 0f || gr.konum.Count == 0) return;
            float bas = dikey ? y : x;
            float son = dikey ? y + h : x + w;
            kirilim.Clear();
            kirilim.Add(bas); kirilim.Add(son);
            float aralik = g1 - g0;
            if (Mathf.Abs(aralik) < 1e-5f) aralik = 1e-5f;
            for (int i = 0; i < gr.konum.Count; i++)
            {
                float pos = g0 + aralik * gr.konum[i];
                if (pos > bas && pos < son) kirilim.Add(pos);
            }
            kirilim.Sort();
            for (int i = 0; i < kirilim.Count - 1; i++)
            {
                float p0 = kirilim[i], p1 = kirilim[i + 1];
                if (p1 - p0 < 1e-5f) continue;
                Color c0 = gr.At((p0 - g0) / aralik);
                Color c1 = gr.At((p1 - g0) / aralik);
                if (dikey)
                    Dortgen(Don(x, p0), Don(x + w, p0), Don(x + w, p1), Don(x, p1), c0, c0, c1, c1);
                else
                    Dortgen(Don(p0, y), Don(p1, y), Don(p1, y + h), Don(p0, y + h), c0, c1, c1, c0);
            }
        }

        // Canvas radyal gradyanı: iç yarıçap r0, dış yarıçap r1 (dış yarıçap kadar daire doldurulur)
        public void RadyalDolgu(float cx, float cy, float r0, float r1, Gradyan gr)
        {
            int ns = gr.konum.Count;
            if (ns == 0 || r1 <= 0f) return;
            int n = Dilim(r1);
            Vector2 m = Don(cx, cy);

            // İlk durak konumuna kadar olan iç bölge tek renk
            float rIlk = r0 + (r1 - r0) * gr.konum[0];
            Color cIlk = gr.renk[0];
            if (rIlk > 0f) HalkaYelpaze(cx, cy, m, rIlk, cIlk, n);

            for (int s = 1; s < ns; s++)
            {
                float rA = r0 + (r1 - r0) * gr.konum[s - 1];
                float rB = r0 + (r1 - r0) * gr.konum[s];
                if (rB - rA < 1e-4f) continue;
                Color cA = gr.renk[s - 1], cB = gr.renk[s];
                Vector2 oA = Vector2.zero, oB = Vector2.zero;
                for (int i = 0; i <= n; i++)
                {
                    float ang = i * TAU / n;
                    float ca = Mathf.Cos(ang), sa = Mathf.Sin(ang);
                    Vector2 pA = Don(cx + ca * rA, cy + sa * rA);
                    Vector2 pB = Don(cx + ca * rB, cy + sa * rB);
                    if (i > 0) Dortgen(oA, oB, pB, pA, cA, cB, cB, cA);
                    oA = pA; oB = pB;
                }
            }
        }

        void HalkaYelpaze(float cx, float cy, Vector2 m, float r, Color c, int n)
        {
            Vector2 onceki = Vector2.zero;
            for (int i = 0; i <= n; i++)
            {
                float ang = i * TAU / n;
                Vector2 p = Don(cx + Mathf.Cos(ang) * r, cy + Mathf.Sin(ang) * r);
                if (i > 0) Ucgen(m, onceki, p, c);
                onceki = p;
            }
        }

        // ---------------- yol (path) ----------------
        public void YolBaslat() { yol.Clear(); }
        public void YolBaslat(float x, float y) { yol.Clear(); YolaNokta(x, y); }

        public void YolaNokta(float x, float y)
        {
            Vector2 p = new Vector2(x, y);
            if (yol.Count > 0 && (yol[yol.Count - 1] - p).sqrMagnitude < 1e-6f) return;
            yol.Add(p);
        }

        public void YolSatir(float x, float y) { YolaNokta(x, y); }

        public void YolKuad(float kx, float ky, float x, float y)
        {
            if (yol.Count == 0) { YolaNokta(x, y); return; }
            Vector2 s = yol[yol.Count - 1];
            const int n = 10;
            for (int i = 1; i <= n; i++)
            {
                float t = i / (float)n, u = 1f - t;
                YolaNokta(u * u * s.x + 2f * u * t * kx + t * t * x,
                          u * u * s.y + 2f * u * t * ky + t * t * y);
            }
        }

        public void YolaYay(float cx, float cy, float r, float a0, float a1)
        {
            int n = Mathf.Clamp(Mathf.CeilToInt(Mathf.Abs(a1 - a0) * r / 5f), 6, 64);
            for (int i = 0; i <= n; i++)
            {
                float a = Mathf.Lerp(a0, a1, i / (float)n);
                YolaNokta(cx + Mathf.Cos(a) * r, cy + Mathf.Sin(a) * r);
            }
        }

        public void YolaElips(float cx, float cy, float rx, float ry, float donus)
        {
            int n = Dilim(Mathf.Max(rx, ry));
            float cr = Mathf.Cos(donus), sr = Mathf.Sin(donus);
            for (int i = 0; i < n; i++)
            {
                float ang = i * TAU / n;
                float ex = Mathf.Cos(ang) * rx, ey = Mathf.Sin(ang) * ry;
                YolaNokta(cx + ex * cr - ey * sr, cy + ex * sr + ey * cr);
            }
        }

        void TemizYol(bool kapali)
        {
            if (yol.Count > 1 && (yol[0] - yol[yol.Count - 1]).sqrMagnitude < 1e-6f)
                yol.RemoveAt(yol.Count - 1);
        }

        public void YolDoldur(Color c)
        {
            TemizYol(true);
            DoldurListe(yol, c);
        }

        public void YolDoldurGradyan(float x0, float y0, float x1, float y1, Color c0, Color c1)
        {
            TemizYol(true);
            if (yol.Count < 3) return;
            IndeksleriHesapla(yol);
            Vector2 d = new Vector2(x1 - x0, y1 - y0);
            float uz2 = Mathf.Max(1e-6f, d.sqrMagnitude);
            for (int k = 0; k + 2 < indeks.Count; k += 3)
            {
                Vector2 a = yol[indeks[k]], b = yol[indeks[k + 1]], c = yol[indeks[k + 2]];
                Color ca = Color.Lerp(c0, c1, Mathf.Clamp01(Vector2.Dot(a - new Vector2(x0, y0), d) / uz2));
                Color cb = Color.Lerp(c0, c1, Mathf.Clamp01(Vector2.Dot(b - new Vector2(x0, y0), d) / uz2));
                Color cc = Color.Lerp(c0, c1, Mathf.Clamp01(Vector2.Dot(c - new Vector2(x0, y0), d) / uz2));
                Ucgen(Don(a), Don(b), Don(c), ca, cb, cc);
            }
        }

        // ---------------- çokgen doldurma ----------------
        void DoldurListe(List<Vector2> p, Color c)
        {
            if (p.Count < 3) return;
            IndeksleriHesapla(p);
            for (int k = 0; k + 2 < indeks.Count; k += 3)
                Ucgen(Don(p[indeks[k]]), Don(p[indeks[k + 1]]), Don(p[indeks[k + 2]]), c);
        }

        static bool Konveks(List<Vector2> p)
        {
            int n = p.Count;
            float isaret = 0f;
            for (int i = 0; i < n; i++)
            {
                Vector2 a = p[i], b = p[(i + 1) % n], c = p[(i + 2) % n];
                float cr = (b.x - a.x) * (c.y - b.y) - (b.y - a.y) * (c.x - b.x);
                if (Mathf.Abs(cr) < 1e-6f) continue;
                float s = Mathf.Sign(cr);
                if (isaret == 0f) isaret = s;
                else if (s != isaret) return false;
            }
            return true;
        }

        static bool NoktaUcgende(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = (p.x - b.x) * (a.y - b.y) - (a.x - b.x) * (p.y - b.y);
            float d2 = (p.x - c.x) * (b.y - c.y) - (b.x - c.x) * (p.y - c.y);
            float d3 = (p.x - a.x) * (c.y - a.y) - (c.x - a.x) * (p.y - a.y);
            bool neg = (d1 < 0f) || (d2 < 0f) || (d3 < 0f);
            bool poz = (d1 > 0f) || (d2 > 0f) || (d3 > 0f);
            return !(neg && poz);
        }

        void IndeksleriHesapla(List<Vector2> p)
        {
            indeks.Clear();
            int n = p.Count;
            if (n < 3) return;

            if (Konveks(p))
            {
                for (int i = 1; i < n - 1; i++) { indeks.Add(0); indeks.Add(i); indeks.Add(i + 1); }
                return;
            }

            // Kulak kesme (ear clipping) — içbükey basit çokgenler için
            float alan = 0f;
            for (int i = 0; i < n; i++)
            {
                Vector2 a = p[i], b = p[(i + 1) % n];
                alan += a.x * b.y - b.x * a.y;
            }
            float s = alan >= 0f ? 1f : -1f;

            kalan.Clear();
            for (int i = 0; i < n; i++) kalan.Add(i);

            int koruma = 0;
            while (kalan.Count > 3 && koruma++ < 4000)
            {
                bool kesildi = false;
                int m = kalan.Count;
                for (int i = 0; i < m; i++)
                {
                    int i0 = kalan[(i + m - 1) % m], i1 = kalan[i], i2 = kalan[(i + 1) % m];
                    Vector2 a = p[i0], b = p[i1], c = p[i2];
                    float cr = (b.x - a.x) * (c.y - b.y) - (b.y - a.y) * (c.x - b.x);
                    if (cr * s <= 1e-7f) continue;
                    bool icinde = false;
                    for (int j = 0; j < m; j++)
                    {
                        int k = kalan[j];
                        if (k == i0 || k == i1 || k == i2) continue;
                        if (NoktaUcgende(p[k], a, b, c)) { icinde = true; break; }
                    }
                    if (icinde) continue;
                    indeks.Add(i0); indeks.Add(i1); indeks.Add(i2);
                    kalan.RemoveAt(i);
                    kesildi = true;
                    break;
                }
                if (!kesildi)
                {
                    // Dejenere durum: kalanı yelpaze olarak doldur
                    for (int i = 1; i < kalan.Count - 1; i++)
                    { indeks.Add(kalan[0]); indeks.Add(kalan[i]); indeks.Add(kalan[i + 1]); }
                    return;
                }
            }
            if (kalan.Count == 3) { indeks.Add(kalan[0]); indeks.Add(kalan[1]); indeks.Add(kalan[2]); }
        }

        // ---------------- çizgi (stroke) ----------------
        static Vector2 Yon(Vector2 a, Vector2 b)
        {
            Vector2 d = b - a;
            return d.sqrMagnitude < 1e-10f ? Vector2.right : d.normalized;
        }

        public void YolCizgi(float genislik, Color c, bool kapali, bool yuvarlakUc)
        {
            if (kapali) TemizYol(true);
            int n = yol.Count;
            if (n < 2) return;
            float yg = genislik * 0.5f;
            sol.Clear(); sag.Clear();
            for (int i = 0; i < n; i++)
            {
                Vector2 p = yol[i];
                bool ilk = !kapali && i == 0;
                bool son = !kapali && i == n - 1;
                Vector2 d0 = ilk ? Vector2.zero : Yon(yol[(i - 1 + n) % n], p);
                Vector2 d1 = son ? Vector2.zero : Yon(p, yol[(i + 1) % n]);
                Vector2 n0 = new Vector2(-d0.y, d0.x);
                Vector2 n1 = new Vector2(-d1.y, d1.x);
                Vector2 off;
                if (ilk) off = n1 * yg;
                else if (son) off = n0 * yg;
                else
                {
                    float k = 1f + Vector2.Dot(n0, n1);
                    off = k < 0.3f ? n0 * yg : (n0 + n1) / k * yg;
                }
                sol.Add(p + off);
                sag.Add(p - off);
            }
            int seg = kapali ? n : n - 1;
            for (int i = 0; i < seg; i++)
            {
                int j = (i + 1) % n;
                Dortgen(Don(sol[i]), Don(sag[i]), Don(sag[j]), Don(sol[j]), c);
            }
            if (yuvarlakUc && !kapali)
            {
                Kapak(yol[0], Yon(yol[1], yol[0]), yg, c);
                Kapak(yol[n - 1], Yon(yol[n - 2], yol[n - 1]), yg, c);
            }
        }

        void Kapak(Vector2 m, Vector2 yon, float r, Color c)
        {
            float a0 = Mathf.Atan2(yon.y, yon.x) - Mathf.PI * 0.5f;
            const int n = 8;
            Vector2 merkez = Don(m);
            Vector2 onceki = Vector2.zero;
            for (int i = 0; i <= n; i++)
            {
                float a = a0 + Mathf.PI * i / n;
                Vector2 p = Don(m.x + Mathf.Cos(a) * r, m.y + Mathf.Sin(a) * r);
                if (i > 0) Ucgen(merkez, onceki, p, c);
                onceki = p;
            }
        }

        // ---------------- birleşik şekiller (union) ----------------
        List<Vector2> YeniSekil(bool konveks)
        {
            if (sekilSayisi == sekiller.Count)
            {
                sekiller.Add(new List<Vector2>(48));
                sekilKonveks.Add(true);
                sekilMin.Add(0f);
                sekilMaks.Add(0f);
            }
            var l = sekiller[sekilSayisi];
            sekilKonveks[sekilSayisi] = konveks;
            sekilSayisi++;
            l.Clear();
            return l;
        }

        public void SekilleriSifirla() { sekilSayisi = 0; }

        public void SekleDaire(float cx, float cy, float r)
        {
            var l = YeniSekil(true);
            int n = Dilim(r);
            for (int i = 0; i < n; i++)
            {
                float a = i * TAU / n;
                l.Add(new Vector2(cx + Mathf.Cos(a) * r, cy + Mathf.Sin(a) * r));
            }
        }

        public void SekleDikdortgen(float x, float y, float w, float h)
        {
            if (w <= 0f || h <= 0f) return;
            var l = YeniSekil(true);
            l.Add(new Vector2(x, y)); l.Add(new Vector2(x + w, y));
            l.Add(new Vector2(x + w, y + h)); l.Add(new Vector2(x, y + h));
        }

        public void SekleYol()
        {
            TemizYol(true);
            if (yol.Count < 3) return;
            var l = YeniSekil(false);
            l.AddRange(yol);
        }

        // Her şekli ayrı ayrı doldurur (alfa 1 iken iç dikiş oluşmaz)
        public void SekilleriTekTekDoldur(Color c)
        {
            for (int s = 0; s < sekilSayisi; s++) DoldurListe(sekiller[s], c);
        }

        // Tüm şekillerin birleşimini tek parça, tek alfa ile doldurur (tarama çizgisi birleşimi)
        public void SekilleriDoldur(Color c, float adim, float buyume)
        {
            if (sekilSayisi == 0) return;
            float minY = float.MaxValue, maxY = float.MinValue;
            for (int s = 0; s < sekilSayisi; s++)
            {
                var l = sekiller[s];
                float mn = float.MaxValue, mx = float.MinValue;
                for (int j = 0; j < l.Count; j++)
                {
                    float y = l[j].y;
                    if (y < mn) mn = y;
                    if (y > mx) mx = y;
                }
                sekilMin[s] = mn; sekilMaks[s] = mx;
                if (mn < minY) minY = mn;
                if (mx > maxY) maxY = mx;
            }
            minY -= buyume; maxY += buyume;
            if (maxY <= minY) return;
            int satir = Mathf.Clamp(Mathf.CeilToInt((maxY - minY) / Mathf.Max(0.05f, adim)), 1, 2500);
            float h = (maxY - minY) / satir;

            for (int r = 0; r < satir; r++)
            {
                float y0 = minY + r * h, y1 = y0 + h, yc = (y0 + y1) * 0.5f;
                araliklar.Clear();
                for (int s = 0; s < sekilSayisi; s++)
                {
                    if (buyume > 0f)
                    {
                        Tara(s, yc - buyume, buyume);
                        Tara(s, yc, buyume);
                        Tara(s, yc + buyume, buyume);
                    }
                    else Tara(s, yc, 0f);
                }
                if (araliklar.Count == 0) continue;
                araliklar.Sort(aralikKiyas);
                float bx0 = araliklar[0].x, bx1 = araliklar[0].y;
                for (int i = 1; i < araliklar.Count; i++)
                {
                    if (araliklar[i].x <= bx1) bx1 = Mathf.Max(bx1, araliklar[i].y);
                    else
                    {
                        Dortgen(Don(bx0, y0), Don(bx1, y0), Don(bx1, y1), Don(bx0, y1), c);
                        bx0 = araliklar[i].x; bx1 = araliklar[i].y;
                    }
                }
                Dortgen(Don(bx0, y0), Don(bx1, y0), Don(bx1, y1), Don(bx0, y1), c);
            }
        }

        void Tara(int s, float y, float buyume)
        {
            if (y < sekilMin[s] || y >= sekilMaks[s]) return;
            xler.Clear();
            var l = sekiller[s];
            int n = l.Count;
            for (int i = 0; i < n; i++)
            {
                Vector2 p = l[i], q = l[(i + 1) % n];
                if ((p.y <= y && q.y > y) || (q.y <= y && p.y > y))
                    xler.Add(p.x + (y - p.y) / (q.y - p.y) * (q.x - p.x));
            }
            xler.Sort();
            for (int k = 0; k + 1 < xler.Count; k += 2)
                araliklar.Add(new Vector2(xler[k] - buyume, xler[k + 1] + buyume));
        }

        // ---------------- ekrana boyama ----------------
        public void Boya(Material mat, Rect gorunum, float gen, float yuk)
        {
            if (konumlar.Count == 0 || mat == null) return;
            bool lineer = QualitySettings.activeColorSpace == ColorSpace.Linear;
            GL.PushMatrix();
            GL.Viewport(gorunum);
            GL.LoadPixelMatrix(0f, gen, yuk, 0f);
            mat.SetPass(0);
            GL.Begin(GL.TRIANGLES);
            for (int i = 0; i < konumlar.Count; i++)
            {
                GL.Color(lineer ? renkler[i].linear : renkler[i]);
                GL.Vertex3(konumlar[i].x, konumlar[i].y, 0f);
            }
            GL.End();
            GL.PopMatrix();
            GL.Viewport(new Rect(0f, 0f, Screen.width, Screen.height));
            konumlar.Clear();
            renkler.Clear();
        }
    }

    // =================================================================
    //  SES ÜRETİCİ (Web Audio API sentezinin birebir karşılığı)
    // =================================================================
    internal static class SesUretici
    {
        const int ORNEK = 44100;
        const float TAU = Mathf.PI * 2f;

        public enum DalgaTuru { Sinus, Ucgen, Testere }

        static float Salinim(float faz, DalgaTuru tur)
        {
            float x = faz / TAU;
            x -= Mathf.Floor(x);
            switch (tur)
            {
                case DalgaTuru.Ucgen:
                    if (x < 0.25f) return 4f * x;
                    if (x < 0.75f) return 2f - 4f * x;
                    return 4f * x - 4f;
                case DalgaTuru.Testere:
                    return x < 0.5f ? 2f * x : 2f * x - 2f;
                default:
                    return Mathf.Sin(faz);
            }
        }

        // exponentialRampToValueAtTime: t0'da v0, t1'de v1, sonrası v1
        static float Rampa(float t, float t0, float v0, float t1, float v1)
        {
            if (t <= t0) return v0;
            if (t >= t1) return v1;
            return v0 * Mathf.Pow(v1 / v0, (t - t0) / (t1 - t0));
        }

        static AudioClip Uret(string ad, float sure, Func<float, float> fn)
        {
            int n = Mathf.CeilToInt(sure * ORNEK);
            float[] veri = new float[n];
            for (int i = 0; i < n; i++) veri[i] = Mathf.Clamp(fn(i / (float)ORNEK), -1f, 1f);
            AudioClip clip = AudioClip.Create(ad, n, 1, ORNEK, false);
            clip.SetData(veri, 0);
            return clip;
        }

        public static AudioClip Kanat()
        {
            float faz = 0f;
            return Uret("yarasa_kanat", 0.11f, t =>
            {
                faz += TAU * Rampa(t, 0f, 190f, 0.085f, 340f) / ORNEK;
                return Salinim(faz, DalgaTuru.Ucgen) * Rampa(t, 0f, 0.12f, 0.10f, 0.001f);
            });
        }

        public static AudioClip Atilma()
        {
            float f1 = 0f, f2 = 0f;
            // lowpass biquad durumu
            float x1 = 0f, x2 = 0f, y1 = 0f, y2 = 0f;
            const float Q = 1.122f; // 1 dB
            return Uret("yarasa_atilma", 0.28f, t =>
            {
                f1 += TAU * Rampa(t, 0f, 280f, 0.18f, 860f) / ORNEK;
                f2 += TAU * Rampa(t, 0f, 520f, 0.22f, 1240f) / ORNEK;
                float x = Salinim(f1, DalgaTuru.Testere) + Salinim(f2, DalgaTuru.Sinus);

                float fc = Rampa(t, 0f, 1800f, 0.26f, 420f);
                float w0 = TAU * fc / ORNEK;
                float cs = Mathf.Cos(w0), al = Mathf.Sin(w0) / (2f * Q);
                float b0 = (1f - cs) * 0.5f, b1 = 1f - cs, b2 = (1f - cs) * 0.5f;
                float a0 = 1f + al, a1 = -2f * cs, a2 = 1f - al;
                float y = (b0 / a0) * x + (b1 / a0) * x1 + (b2 / a0) * x2 - (a1 / a0) * y1 - (a2 / a0) * y2;
                x2 = x1; x1 = x; y2 = y1; y1 = y;

                return y * Rampa(t, 0f, 0.14f, 0.27f, 0.001f);
            });
        }

        public static AudioClip Puan(int puan)
        {
            float taban = 523.25f * Mathf.Pow(1.03f, Mathf.Min(puan, 14));
            float faz = 0f;
            return Uret("yarasa_puan_" + puan, 0.23f, t =>
            {
                float f = t < 0.065f ? taban : taban * 1.25f;
                faz += TAU * f / ORNEK;
                return Salinim(faz, DalgaTuru.Sinus) * Rampa(t, 0f, 0.11f, 0.22f, 0.001f);
            });
        }

        public static AudioClip Meyve()
        {
            float faz = 0f;
            return Uret("yarasa_meyve", 0.27f, t =>
            {
                float f = t < 0.055f ? 660f : (t < 0.11f ? 880f : 1320f);
                faz += TAU * f / ORNEK;
                return Salinim(faz, DalgaTuru.Ucgen) * Rampa(t, 0f, 0.14f, 0.26f, 0.001f);
            });
        }

        public static AudioClip Carpma()
        {
            float faz = 0f;
            return Uret("yarasa_carpma", 0.37f, t =>
            {
                faz += TAU * Rampa(t, 0f, 175f, 0.34f, 42f) / ORNEK;
                return Salinim(faz, DalgaTuru.Testere) * Rampa(t, 0f, 0.18f, 0.36f, 0.001f);
            });
        }

        public static AudioClip Sonar(bool guclu)
        {
            float faz = 0f;
            float bas = guclu ? 1680f : 1420f;
            float son = guclu ? 2150f : 1760f;
            float g0 = guclu ? 0.055f : 0.025f;
            float gSure = guclu ? 0.16f : 0.11f;
            return Uret(guclu ? "yarasa_sonar_guclu" : "yarasa_sonar", 0.18f, t =>
            {
                faz += TAU * Rampa(t, 0f, bas, 0.09f, son) / ORNEK;
                return Salinim(faz, DalgaTuru.Sinus) * Rampa(t, 0f, g0, gSure, 0.0008f);
            });
        }
    }

    // =================================================================
    //  GİRDİ SOYUTLAMASI (eski Input Manager + yeni Input System)
    //  Tüm konumlar ekran pikseli, y yukarıdan aşağıya (GUI koordinatı).
    // =================================================================
    internal static class Girdi
    {
#if ENABLE_LEGACY_INPUT_MANAGER
        public static bool UcusTusu()
        {
            return Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.W);
        }

        public static bool AtilmaTusu()
        {
            return Input.GetKeyDown(KeyCode.LeftShift) || Input.GetKeyDown(KeyCode.RightShift) ||
                   Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.D) || Input.GetKeyDown(KeyCode.E);
        }

        public static bool EnterTusu() { return Input.GetKeyDown(KeyCode.Return); }

        static Vector2 Fare()
        {
            Vector3 m = Input.mousePosition;
            return new Vector2(m.x, Screen.height - m.y);
        }

        public static bool SolTik(out Vector2 konum) { konum = Fare(); return Input.GetMouseButtonDown(0); }
        public static bool SagTik(out Vector2 konum) { konum = Fare(); return Input.GetMouseButtonDown(1); }

        public static bool Dokunma(out bool basladi, out bool basili, out Vector2 konum)
        {
            basladi = false; basili = false; konum = Vector2.zero;
            if (Input.touchCount == 0) return false;
            Touch t = Input.GetTouch(0);
            konum = new Vector2(t.position.x, Screen.height - t.position.y);
            basladi = t.phase == TouchPhase.Began;
            basili = t.phase == TouchPhase.Began || t.phase == TouchPhase.Moved || t.phase == TouchPhase.Stationary;
            return true;
        }
#elif ENABLE_INPUT_SYSTEM
        public static bool UcusTusu()
        {
            var k = Keyboard.current;
            return k != null && (k.spaceKey.wasPressedThisFrame || k.upArrowKey.wasPressedThisFrame || k.wKey.wasPressedThisFrame);
        }

        public static bool AtilmaTusu()
        {
            var k = Keyboard.current;
            return k != null && (k.leftShiftKey.wasPressedThisFrame || k.rightShiftKey.wasPressedThisFrame ||
                                 k.rightArrowKey.wasPressedThisFrame || k.dKey.wasPressedThisFrame || k.eKey.wasPressedThisFrame);
        }

        public static bool EnterTusu()
        {
            var k = Keyboard.current;
            return k != null && k.enterKey.wasPressedThisFrame;
        }

        public static bool SolTik(out Vector2 konum)
        {
            konum = Vector2.zero;
            var m = Mouse.current;
            if (m == null) return false;
            Vector2 p = m.position.ReadValue();
            konum = new Vector2(p.x, Screen.height - p.y);
            return m.leftButton.wasPressedThisFrame;
        }

        public static bool SagTik(out Vector2 konum)
        {
            konum = Vector2.zero;
            var m = Mouse.current;
            if (m == null) return false;
            Vector2 p = m.position.ReadValue();
            konum = new Vector2(p.x, Screen.height - p.y);
            return m.rightButton.wasPressedThisFrame;
        }

        public static bool Dokunma(out bool basladi, out bool basili, out Vector2 konum)
        {
            basladi = false; basili = false; konum = Vector2.zero;
            var ts = Touchscreen.current;
            if (ts == null) return false;
            var t = ts.primaryTouch;
            Vector2 p = t.position.ReadValue();
            konum = new Vector2(p.x, Screen.height - p.y);
            basladi = t.press.wasPressedThisFrame;
            basili = t.press.isPressed;
            return basladi || basili || t.press.wasReleasedThisFrame;
        }
#else
        public static bool UcusTusu() { return false; }
        public static bool AtilmaTusu() { return false; }
        public static bool EnterTusu() { return false; }
        public static bool SolTik(out Vector2 konum) { konum = Vector2.zero; return false; }
        public static bool SagTik(out Vector2 konum) { konum = Vector2.zero; return false; }
        public static bool Dokunma(out bool basladi, out bool basili, out Vector2 konum)
        { basladi = false; basili = false; konum = Vector2.zero; return false; }
#endif
    }

    // =================================================================
    //  OYUN
    // =================================================================
    [DisallowMultipleComponent]
    public sealed class YarasaUcusu : MonoBehaviour
    {
        [Header("İsteğe bağlı: Cinzel / Outfit gibi bir font atayabilirsin")]
        public Font ozelFont;

        // ------------------------------------------------------------
        // 1. SABİTLER
        // ------------------------------------------------------------
        const float SANAL_YUKSEKLIK = 720f;
        const float ZEMIN_YUKSEKLIGI = 86f;
        const float OYNANABILIR_YUKSEKLIK = SANAL_YUKSEKLIK - ZEMIN_YUKSEKLIGI;

        const float YERCEKIMI = 1520f;
        const float KANAT_HIZI = -490f;
        const float MAKS_DUSUS_HIZI = 680f;
        const float TEMEL_KAYMA_HIZI = 245f;
        const float MAKS_KAYMA_HIZI = 365f;

        const float ATILMA_SURESI = 0.27f;
        const float ATILMA_BEKLEME = 2.2f;
        const float ATILMA_HIZ_CARPANI = 3.25f;
        const float ATILMA_ILERI_MESAFE = 95f;

        const float AGAC_GENISLIGI = 86f;
        const float BASLANGIC_ARALIK = 198f;
        const float MIN_ARALIK = 148f;
        const float AGAC_ARALIGI = 345f;
        const float ATLAMA_SANSI = 1f / 25f;
        const float DAR_GECIT_SANSI = 1f / 15f;
        const float DAR_GECIT_CARPANI = 5f / 6f;

        const float MEYVE_SANSI = 0.20f;
        const float MEYVE_KENAR_MESAFESI = 26f;
        const float MEYVE_TOPLAMA_YARICAPI = 23f;

        const int DONGU_PUAN_ARALIGI = 8;
        const float DONGU_GECIS_HIZI = 0.85f;
        const float SONAR_DARBE_ARALIGI = 0.54f;

        const float KOCAAYAK_KONTROL_ARALIGI = 3.5f;
        const float KOCAAYAK_DOGMA_SANSI = 0.085f;
        const float KOCAAYAK_BEKLEME = 30f;

        const string KAYIT_ANAHTARI = "yarasa_ucusu_best_score_v1";
        const float TAU = Mathf.PI * 2f;

        // ------------------------------------------------------------
        // 2. VERİ SINIFLARI
        // ------------------------------------------------------------
        enum OyunDurumu { Menu, Oynaniyor, Bitis }

        sealed class Yarasa
        {
            public float tabanX = 230f, x = 230f, y, vy, yaricap = 19f, donus, kanatFazi, kanatGucu;
            public float atilmaSayaci, atilmaBekleme, ileriOfset;
        }

        sealed class Parcacik { public float x, y, vx, vy, omur, maksOmur, r; public Color renk; }
        sealed class GolgeIzi { public float x, y, donus, kanatFazi, omur, maksOmur; }
        sealed class RuzgarCizgisi { public float x, y, uzunluk, hiz, omur, maksOmur; }
        sealed class SesDalgasi
        {
            public float x, y, vx, yaricap, genisleme, yayilim, omur, maksOmur, cizgiGenisligi;
            public bool guclu;
        }
        sealed class Yildiz { public float x, y, r, faz, hiz; }
        sealed class Bulut { public float x, y, olcek, hiz, alfa; }
        sealed class AtesBocegi { public float x, y, r, faz, hizX, salinimGenligi, tabanY; }
        sealed class YuzenYazi { public float x, y, omur, maksOmur; public string metin; public Color renk; }
        sealed class Budak { public float xOran, y, r; }
        sealed class Meyve { public bool uzum, toplandi; public float salinimTohumu; }

        sealed class Agac
        {
            public float x, genislik, ustY, aralik, tohum, sonarParlama;
            public bool darGecit, gecildi, baykusGozu;
            public Budak[] ustBudaklar, altBudaklar;
            public Meyve meyve;
        }

        sealed class KocaAyak
        {
            public bool aktif;
            public float x, olcek = 1f, yurumeFazi, kontrolSayaci = KOCAAYAK_KONTROL_ARALIGI, bekleme;
            public int yurumeYonu = -1;
        }

        // ------------------------------------------------------------
        // 3. DURUM DEĞİŞKENLERİ
        // ------------------------------------------------------------
        OyunDurumu durum = OyunDurumu.Menu;
        int puan;
        int enYuksek;
        float gecenSure, oyunBitisZamani, ekranSarsintisi, parlamaAlfa;
        bool yeniRekor;

        bool geceAsamasi;
        float geceFaktoru, sonarSayaci, sonSonarKanatZamani;
        int sonarVurusSayaci;

        float sonrakiAgacX;
        bool ilkAgacUretildi, sonYuvaAtlandi;

        float uzakOrmanKaymasi, ortaOrmanKaymasi, zeminKaymasi;

        readonly Yarasa yarasa = new Yarasa();
        readonly KocaAyak kocaAyak = new KocaAyak();

        readonly List<Agac> agaclar = new List<Agac>();
        readonly List<Parcacik> parcaciklar = new List<Parcacik>();
        readonly List<GolgeIzi> golgeIzleri = new List<GolgeIzi>();
        readonly List<RuzgarCizgisi> ruzgarCizgileri = new List<RuzgarCizgisi>();
        readonly List<SesDalgasi> sonarDalgalari = new List<SesDalgasi>();
        readonly List<Yildiz> yildizlar = new List<Yildiz>();
        readonly List<Bulut> bulutlar = new List<Bulut>();
        readonly List<AtesBocegi> atesBocekleri = new List<AtesBocegi>();
        readonly List<YuzenYazi> yuzenYazilar = new List<YuzenYazi>();

        // Atılma göstergesi (HTML'deki updateDashHUD durumu)
        float atilmaOran = 1f;
        string atilmaYazisi = "HAZIR";
        bool atilmaHazirStili = true;
        bool atilmaDugmeBekleme;

        // Ekran/tuval
        float gorunumOlcegi = 1f, sanalGenislik = 1080f;
        Vector2 sonOyunBoyutu = Vector2.zero;
        bool tuvalHazir;
        float sarsX, sarsY;

        // Düzen (ekran pikseli)
        float ui = 1f;
        Rect rcOyun, rcAtilmaHud, rcSkorHud, rcSes, rcUcusBtn, rcAtilmaBtn, rcBaslaBtn, rcTekrarBtn;

        // Panel görünürlükleri (0..1 solma)
        float baslangicAlfa = 1f, bitisAlfa = 0f;
        float uiAlfa = 1f;

        // Dokunmatik kaydırma
        Vector2 dokunmaBaslangic;
        bool dokunmaOyunda, kaydirmaTetiklendi;

        // Ses
        bool sesAcik = true;
        AudioSource kaynak;
        AudioClip sesKanat, sesAtilma, sesCarpma, sesMeyve, sesSonarGuclu, sesSonarHafif;
        readonly AudioClip[] sesPuan = new AudioClip[15];

        // Çizim araçları
        Tuval tv, tvUi;
        readonly Gradyan gr = new Gradyan();
        Material mat;
        Texture2D beyazDoku, barDoku, barHazirDoku, dugmeMorDoku, dugmeMaviDoku, anaDugmeDoku;
        GUIStyle stilYazi;

        // ------------------------------------------------------------
        // YARDIMCILAR
        // ------------------------------------------------------------
        static float R() { return UnityEngine.Random.value; }
        static float Lp(float a, float b, float t) { return a + (b - a) * t; }
        static Vector3 V(float r, float g, float b) { return new Vector3(r, g, b); }
        static Color Rk(float r, float g, float b, float a = 1f) { return new Color(r / 255f, g / 255f, b / 255f, a); }
        static Color H(int hex, float a = 1f)
        {
            return new Color(((hex >> 16) & 255) / 255f, ((hex >> 8) & 255) / 255f, (hex & 255) / 255f, a);
        }
        static Color RenkKaris(Vector3 x, Vector3 y, float t, float alfa = 1f)
        {
            return new Color(Mathf.Round(Lp(x.x, y.x, t)) / 255f, Mathf.Round(Lp(x.y, y.y, t)) / 255f,
                             Mathf.Round(Lp(x.z, y.z, t)) / 255f, alfa);
        }
        static string Sayi1(float v) { return v.ToString("0.0", CultureInfo.InvariantCulture); }

        float BirimAdim() { return Mathf.Clamp(0.8f / Mathf.Max(0.01f, gorunumOlcegi), 0.3f, 1.5f); }

        // ============================================================
        // UNITY YAŞAM DÖNGÜSÜ
        // ============================================================
        void Awake()
        {
            tv = new Tuval();
            tvUi = new Tuval();

            Shader sh = Shader.Find("Hidden/Internal-Colored");
            if (sh == null) sh = Shader.Find("Sprites/Default");
            if (sh == null) sh = Shader.Find("UI/Default");
            mat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            mat.SetInt("_ZWrite", 0);

            beyazDoku = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            beyazDoku.SetPixel(0, 0, Color.white);
            beyazDoku.Apply();

            barDoku = GradyanDoku(new[] { 0f, 1f }, new[] { H(0x8b5cf6), H(0x38bdf8) });
            barHazirDoku = GradyanDoku(new[] { 0f, 0.55f, 1f }, new[] { H(0xa855f7), H(0x22d3ee), H(0x4ade80) });
            dugmeMorDoku = GradyanDoku(new[] { 0f, 1f }, new[] { H(0x6d28d9), H(0x4c1d95) });
            dugmeMaviDoku = GradyanDoku(new[] { 0f, 0.55f, 1f }, new[] { H(0x0284c7), H(0x2563eb), H(0x7c3aed) });
            anaDugmeDoku = GradyanDoku(new[] { 0f, 0.55f, 1f }, new[] { H(0x7c3aed), H(0x4f46e5), H(0x0ea5e9) });

            kaynak = gameObject.AddComponent<AudioSource>();
            kaynak.playOnAwake = false;
            kaynak.spatialBlend = 0f;
            sesKanat = SesUretici.Kanat();
            sesAtilma = SesUretici.Atilma();
            sesCarpma = SesUretici.Carpma();
            sesMeyve = SesUretici.Meyve();
            sesSonarGuclu = SesUretici.Sonar(true);
            sesSonarHafif = SesUretici.Sonar(false);
            for (int i = 0; i < sesPuan.Length; i++) sesPuan[i] = SesUretici.Puan(i);

            enYuksek = Mathf.Max(0, PlayerPrefs.GetInt(KAYIT_ANAHTARI, 0));

            yarasa.y = OYNANABILIR_YUKSEKLIK * 0.45f;
            kocaAyak.bekleme = 14f + R() * 14f;
        }

        void OnDestroy()
        {
            if (mat != null) Destroy(mat);
            Destroy(beyazDoku); Destroy(barDoku); Destroy(barHazirDoku);
            Destroy(dugmeMorDoku); Destroy(dugmeMaviDoku); Destroy(anaDugmeDoku);
            if (sesKanat) Destroy(sesKanat);
            if (sesAtilma) Destroy(sesAtilma);
            if (sesCarpma) Destroy(sesCarpma);
            if (sesMeyve) Destroy(sesMeyve);
            if (sesSonarGuclu) Destroy(sesSonarGuclu);
            if (sesSonarHafif) Destroy(sesSonarHafif);
            for (int i = 0; i < sesPuan.Length; i++) if (sesPuan[i]) Destroy(sesPuan[i]);
        }

        static Texture2D GradyanDoku(float[] pos, Color[] renk)
        {
            const int N = 64;
            var t = new Texture2D(N, 1, TextureFormat.RGBA32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            for (int x = 0; x < N; x++)
            {
                float u = x / (float)(N - 1);
                Color c = renk[renk.Length - 1];
                if (u <= pos[0]) c = renk[0];
                else
                {
                    for (int i = 1; i < pos.Length; i++)
                    {
                        if (u <= pos[i])
                        {
                            c = Color.Lerp(renk[i - 1], renk[i], (u - pos[i - 1]) / (pos[i] - pos[i - 1]));
                            break;
                        }
                    }
                }
                t.SetPixel(x, 0, c);
            }
            t.Apply();
            return t;
        }

        void Start()
        {
            DuzenHesapla();
            BoyutlariGuncelle();
            AtilmaGostergesiniGuncelle();
        }

        void Update()
        {
            DuzenHesapla();
            BoyutlariGuncelle();

            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            GirdiIsle();
            OyunuGuncelle(dt);

            // Panel solma geçişleri (0.25 sn)
            float hedefB = durum == OyunDurumu.Menu ? 1f : 0f;
            float hedefS = durum == OyunDurumu.Bitis ? 1f : 0f;
            baslangicAlfa = Mathf.MoveTowards(baslangicAlfa, hedefB, dt / 0.25f);
            bitisAlfa = Mathf.MoveTowards(bitisAlfa, hedefS, dt / 0.25f);
        }

        // ============================================================
        // DÜZEN VE BOYUT (resizeCanvas karşılığı)
        // ============================================================
        void DuzenHesapla()
        {
            float W = Screen.width, Hh = Screen.height;
            ui = Mathf.Clamp(Mathf.Min(Hh / 900f, W / 520f), 0.75f, 2.2f);
            float kapW = Mathf.Min(980f * ui, W - 28f * ui);
            float kapX = (W - kapW) * 0.5f;
            bool dar = W / ui < 640f;

            float ustY = 12f * ui, ustH = 50f * ui;
            rcAtilmaHud = new Rect(kapX, ustY, (dar ? 118f : 155f) * ui, ustH);
            float skW = (dar ? 270f : 330f) * ui;
            rcSkorHud = new Rect(kapX + (kapW - skW) * 0.5f, ustY, skW, ustH);
            rcSes = new Rect(kapX + kapW - 44f * ui, ustY + 3f * ui, 44f * ui, 44f * ui);

            float altH = 50f * ui;
            float altY = Hh - 14f * ui - altH;
            float bw = Mathf.Min(240f * ui, (kapW - 14f * ui) * 0.5f);
            float toplam = 2f * bw + 14f * ui;
            float bx = (W - toplam) * 0.5f;
            rcUcusBtn = new Rect(bx, altY, bw, altH);
            rcAtilmaBtn = new Rect(bx + bw + 14f * ui, altY, bw, altH);

            float oy = ustY + ustH + 10f * ui;
            float oh = Mathf.Max(100f * ui, altY - 10f * ui - oy);
            rcOyun = new Rect(kapX, oy, kapW, oh);
        }

        void BoyutlariGuncelle()
        {
            if (rcOyun.width < 10f || rcOyun.height < 10f) { tuvalHazir = false; return; }

            Vector2 yeni = new Vector2(rcOyun.width, rcOyun.height);
            bool boyutDegisti = !tuvalHazir || (yeni - sonOyunBoyutu).sqrMagnitude > 0.01f;
            sonOyunBoyutu = yeni;

            gorunumOlcegi = rcOyun.height / SANAL_YUKSEKLIK;
            sanalGenislik = rcOyun.width / gorunumOlcegi;

            yarasa.tabanX = Mathf.Max(95f, Mathf.Min(sanalGenislik * 0.25f, 275f));
            yarasa.x = yarasa.tabanX + yarasa.ileriOfset;
            tuvalHazir = true;

            if (boyutDegisti || yildizlar.Count == 0) ArkaPlanVarliklariniOlustur();
        }

        void ArkaPlanVarliklariniOlustur()
        {
            if (sanalGenislik <= 0f) return;

            yildizlar.Clear();
            int yildizSayisi = Mathf.Max(42, Mathf.FloorToInt(sanalGenislik / 18f));
            for (int i = 0; i < yildizSayisi; i++)
            {
                yildizlar.Add(new Yildiz
                {
                    x = R() * sanalGenislik,
                    y = R() * (OYNANABILIR_YUKSEKLIK * 0.68f),
                    r = 0.7f + R() * 1.9f,
                    faz = R() * TAU,
                    hiz = 1.1f + R() * 2.2f
                });
            }

            atesBocekleri.Clear();
            int bocekSayisi = Mathf.Max(16, Mathf.FloorToInt(sanalGenislik / 55f));
            for (int i = 0; i < bocekSayisi; i++)
            {
                atesBocekleri.Add(new AtesBocegi
                {
                    x = R() * sanalGenislik,
                    y = 120f + R() * (OYNANABILIR_YUKSEKLIK - 140f),
                    r = 1.8f + R() * 2.2f,
                    faz = R() * TAU,
                    hizX = 14f + R() * 26f,
                    salinimGenligi = 12f + R() * 20f,
                    tabanY = 120f + R() * (OYNANABILIR_YUKSEKLIK - 140f)
                });
            }

            bulutlar.Clear();
            int bulutSayisi = Mathf.Max(5, Mathf.FloorToInt(sanalGenislik / 210f));
            for (int i = 0; i < bulutSayisi; i++)
            {
                bulutlar.Add(new Bulut
                {
                    x = ((float)i / bulutSayisi) * (sanalGenislik + 240f) - 80f + R() * 70f,
                    y = 62f + R() * 175f,
                    olcek = 0.72f + R() * 0.68f,
                    hiz = 14f + R() * 22f,
                    alfa = 0.52f + R() * 0.3f
                });
            }
        }

        // ============================================================
        // SES
        // ============================================================
        void SesCal(AudioClip c)
        {
            if (!sesAcik || c == null || kaynak == null) return;
            kaynak.PlayOneShot(c);
        }

        // ============================================================
        // OYUN KONTROLÜ
        // ============================================================
        void KaydetEnYuksek(int deger)
        {
            PlayerPrefs.SetInt(KAYIT_ANAHTARI, deger);
            PlayerPrefs.Save();
        }

        void SonarDalgasiYay(bool guclu, bool sessiz)
        {
            sonarDalgalari.Add(new SesDalgasi
            {
                x = yarasa.x + 18f,
                y = yarasa.y - 2f,
                vx = guclu ? 430f : 320f,
                yaricap = guclu ? 22f : 15f,
                genisleme = guclu ? 285f : 225f,
                yayilim = guclu ? 0.68f : 0.56f,
                omur = guclu ? 1.05f : 0.88f,
                maksOmur = guclu ? 1.05f : 0.88f,
                cizgiGenisligi = guclu ? 3.8f : 2.6f,
                guclu = guclu
            });

            if (!sessiz)
            {
                if (guclu) SesCal(sesSonarGuclu);
                else
                {
                    sonarVurusSayaci += 1;
                    if (sonarVurusSayaci % 2 == 1) SesCal(sesSonarHafif);
                }
            }
        }

        void PuanVer(float x, float y, string etiket, Color renk)
        {
            puan += 1;

            bool sonrakiGece = (puan / DONGU_PUAN_ARALIGI) % 2 == 1;
            if (sonrakiGece != geceAsamasi)
            {
                geceAsamasi = sonrakiGece;
                if (geceAsamasi)
                {
                    SonarDalgasiYay(true, false);
                    sonarSayaci = SONAR_DARBE_ARALIGI;
                }
                yuzenYazilar.Add(new YuzenYazi
                {
                    x = sanalGenislik * 0.5f,
                    y = 126f,
                    metin = geceAsamasi ? "GECE — SONAR AKTİF" : "GÜNDÜZ",
                    omur = 1.45f,
                    maksOmur = 1.45f,
                    renk = geceAsamasi ? H(0xece8dc) : H(0xfef08a)
                });
            }

            yuzenYazilar.Add(new YuzenYazi { x = x, y = y, metin = etiket, omur = 0.72f, maksOmur = 0.72f, renk = renk });
        }

        void AgacUret(float uretX)
        {
            float zorluk = Mathf.Min(puan / 32f, 1f);
            float aralik = BASLANGIC_ARALIK - (BASLANGIC_ARALIK - MIN_ARALIK) * zorluk;

            bool dar = R() < DAR_GECIT_SANSI;
            if (dar) aralik *= DAR_GECIT_CARPANI;

            float minUst = 92f;
            float maxUst = OYNANABILIR_YUKSEKLIK - aralik - 98f;
            float ustY = minUst + R() * Mathf.Max(40f, maxUst - minUst);

            var ust = new Budak[4];
            var alt = new Budak[4];
            for (int i = 0; i < 4; i++)
            {
                ust[i] = new Budak
                {
                    xOran = 0.2f + R() * 0.6f,
                    y = 30f + R() * Mathf.Max(20f, ustY - 60f),
                    r = 4f + R() * 5f
                };
                alt[i] = new Budak
                {
                    xOran = 0.2f + R() * 0.6f,
                    y = 40f + R() * Mathf.Max(20f, OYNANABILIR_YUKSEKLIK - (ustY + aralik) - 70f),
                    r = 4f + R() * 5f
                };
            }

            Meyve meyve = null;
            if (!dar && R() < MEYVE_SANSI)
            {
                meyve = new Meyve { uzum = R() < 0.5f, toplandi = false, salinimTohumu = R() * TAU };
            }

            agaclar.Add(new Agac
            {
                x = uretX,
                genislik = AGAC_GENISLIGI,
                ustY = ustY,
                aralik = aralik,
                darGecit = dar,
                gecildi = false,
                tohum = R() * 100f,
                ustBudaklar = ust,
                altBudaklar = alt,
                baykusGozu = R() < 0.22f,
                sonarParlama = 0f,
                meyve = meyve
            });
        }

        void YaklasanAgaclariDoldur()
        {
            float ufuk = sanalGenislik + AGAC_ARALIGI * 1.5f;
            while (sonrakiAgacX < ufuk)
            {
                if (!ilkAgacUretildi)
                {
                    AgacUret(sonrakiAgacX);
                    ilkAgacUretildi = true;
                    sonYuvaAtlandi = false;
                }
                else if (!sonYuvaAtlandi && R() < ATLAMA_SANSI)
                {
                    sonYuvaAtlandi = true;
                }
                else
                {
                    AgacUret(sonrakiAgacX);
                    sonYuvaAtlandi = false;
                }
                sonrakiAgacX += AGAC_ARALIGI;
            }
        }

        void OyunuSifirla()
        {
            puan = 0;
            geceAsamasi = false;
            geceFaktoru = 0f;
            sonarSayaci = 0.25f;
            sonarVurusSayaci = 0;

            yarasa.y = OYNANABILIR_YUKSEKLIK * 0.46f;
            yarasa.vy = 0f;
            yarasa.donus = 0f;
            yarasa.kanatFazi = 0f;
            yarasa.kanatGucu = 0f;
            yarasa.atilmaSayaci = 0f;
            yarasa.atilmaBekleme = 0f;
            yarasa.ileriOfset = 0f;
            yarasa.x = yarasa.tabanX;

            agaclar.Clear();
            parcaciklar.Clear();
            golgeIzleri.Clear();
            ruzgarCizgileri.Clear();
            sonarDalgalari.Clear();
            yuzenYazilar.Clear();
            ekranSarsintisi = 0f;
            parlamaAlfa = 0f;

            ilkAgacUretildi = false;
            sonYuvaAtlandi = false;
            sonrakiAgacX = Mathf.Max(sanalGenislik * 0.82f, yarasa.tabanX + 430f);
            YaklasanAgaclariDoldur();

            kocaAyak.aktif = false;
            kocaAyak.kontrolSayaci = KOCAAYAK_KONTROL_ARALIGI;
            kocaAyak.bekleme = 12f + R() * 14f;

            AtilmaGostergesiniGuncelle();
        }

        void OyunuBaslat()
        {
            OyunuSifirla();
            durum = OyunDurumu.Oynaniyor;
            KanatCirp();
        }

        float MevcutKaymaHizi()
        {
            float ilerleme = Mathf.Min(puan / 40f, 1f);
            float temel = TEMEL_KAYMA_HIZI + (MAKS_KAYMA_HIZI - TEMEL_KAYMA_HIZI) * ilerleme;
            return yarasa.atilmaSayaci > 0f ? temel * ATILMA_HIZ_CARPANI : temel;
        }

        void KanatCirp()
        {
            if (durum == OyunDurumu.Menu) { OyunuBaslat(); return; }
            if (durum != OyunDurumu.Oynaniyor) return;

            if (yarasa.atilmaSayaci > 0f) yarasa.atilmaSayaci = 0f;

            yarasa.vy = KANAT_HIZI;
            yarasa.kanatGucu = 1f;
            SesCal(sesKanat);

            if (geceFaktoru > 0.35f && gecenSure - sonSonarKanatZamani > 0.34f)
            {
                sonSonarKanatZamani = gecenSure;
                SonarDalgasiYay(false, true);
            }

            for (int i = 0; i < 6; i++)
            {
                parcaciklar.Add(new Parcacik
                {
                    x = yarasa.x - 10f + (R() - 0.5f) * 14f,
                    y = yarasa.y + 6f + (R() - 0.5f) * 10f,
                    vx = -60f - R() * 90f,
                    vy = 30f + R() * 75f,
                    omur = 0.28f + R() * 0.18f,
                    maksOmur = 0.45f,
                    r = 2.2f + R() * 2.5f,
                    renk = geceFaktoru > 0.5f ? H(0xe6e2d6) : H(0xa78bfa)
                });
            }
        }

        void AtilmaBaslat()
        {
            if (durum == OyunDurumu.Menu) { OyunuBaslat(); return; }
            if (durum != OyunDurumu.Oynaniyor) return;
            if (yarasa.atilmaBekleme > 0f || yarasa.atilmaSayaci > 0f) return;

            yarasa.atilmaSayaci = ATILMA_SURESI;
            yarasa.atilmaBekleme = ATILMA_BEKLEME;
            yarasa.vy = 0f;
            yarasa.kanatGucu = 1.25f;
            parlamaAlfa = 0.22f;
            ekranSarsintisi = 5f;

            SesCal(sesAtilma);
            AtilmaGostergesiniGuncelle();

            if (geceFaktoru > 0.25f) SonarDalgasiYay(true, false);

            for (int i = 0; i < 18; i++)
            {
                float aci = Mathf.PI + (R() - 0.5f) * 1.3f;
                float hiz = 130f + R() * 260f;
                parcaciklar.Add(new Parcacik
                {
                    x = yarasa.x - 12f,
                    y = yarasa.y + (R() - 0.5f) * 18f,
                    vx = Mathf.Cos(aci) * hiz,
                    vy = Mathf.Sin(aci) * hiz,
                    omur = 0.3f + R() * 0.25f,
                    maksOmur = 0.55f,
                    r = 2.5f + R() * 3.8f,
                    renk = i % 2 == 0 ? H(0x38bdf8) : H(0xc084fc)
                });
            }

            for (int i = 0; i < 14; i++)
            {
                ruzgarCizgileri.Add(new RuzgarCizgisi
                {
                    x = R() * sanalGenislik,
                    y = 30f + R() * (OYNANABILIR_YUKSEKLIK - 60f),
                    uzunluk = 75f + R() * 140f,
                    hiz = 950f + R() * 650f,
                    omur = 0.22f + R() * 0.16f,
                    maksOmur = 0.38f
                });
            }
        }

        void MeyveTopla(Agac agac, float fx, float fy)
        {
            Meyve meyve = agac.meyve;
            meyve.toplandi = true;
            SesCal(sesMeyve);

            bool uzum = meyve.uzum;
            string etiket = uzum ? "+1 ÜZÜM" : "+1 MUZ";
            Color etiketRengi = geceFaktoru > 0.55f ? H(0xf5f2e6) : (uzum ? H(0xd8b4fe) : H(0xfde047));

            PuanVer(fx, fy - 14f, etiket, etiketRengi);

            for (int i = 0; i < 14; i++)
            {
                float aci = R() * TAU;
                float hiz = 65f + R() * 155f;
                Color pr;
                if (geceFaktoru > 0.55f) pr = i % 2 == 0 ? H(0xf5f2e6) : H(0xd6d1c2);
                else if (uzum) pr = i % 3 == 0 ? H(0x4ade80) : (i % 2 == 0 ? H(0xc084fc) : H(0x9333ea));
                else pr = i % 3 == 0 ? H(0xfef9c3) : (i % 2 == 0 ? H(0xfacc15) : H(0xf59e0b));

                parcaciklar.Add(new Parcacik
                {
                    x = fx, y = fy,
                    vx = Mathf.Cos(aci) * hiz,
                    vy = Mathf.Sin(aci) * hiz,
                    omur = 0.32f + R() * 0.24f,
                    maksOmur = 0.56f,
                    r = 2.3f + R() * 3.1f,
                    renk = pr
                });
            }
        }

        void OyunBitti()
        {
            if (durum == OyunDurumu.Bitis) return;
            durum = OyunDurumu.Bitis;
            oyunBitisZamani = Time.realtimeSinceStartup;
            ekranSarsintisi = 14f;
            parlamaAlfa = 0.42f;
            SesCal(sesCarpma);

            for (int i = 0; i < 24; i++)
            {
                float aci = R() * TAU;
                float hiz = 80f + R() * 260f;
                parcaciklar.Add(new Parcacik
                {
                    x = yarasa.x, y = yarasa.y,
                    vx = Mathf.Cos(aci) * hiz,
                    vy = Mathf.Sin(aci) * hiz,
                    omur = 0.45f + R() * 0.35f,
                    maksOmur = 0.8f,
                    r = 2.5f + R() * 4f,
                    renk = i % 3 == 0 ? H(0xf87171) : (i % 3 == 1 ? H(0xa855f7) : H(0xfde047))
                });
            }

            yeniRekor = false;
            if (puan > enYuksek)
            {
                enYuksek = puan;
                KaydetEnYuksek(enYuksek);
                yeniRekor = true;
            }
        }

        void AtilmaGostergesiniGuncelle()
        {
            float oran = yarasa.atilmaBekleme <= 0f ? 1f : Mathf.Max(0f, Mathf.Min(1f, 1f - yarasa.atilmaBekleme / ATILMA_BEKLEME));
            atilmaOran = oran;

            if (yarasa.atilmaSayaci > 0f)
            {
                atilmaYazisi = "ATILIYOR!";
                atilmaHazirStili = true;
                atilmaDugmeBekleme = false;
            }
            else if (oran >= 1f)
            {
                atilmaYazisi = "HAZIR";
                atilmaHazirStili = true;
                atilmaDugmeBekleme = false;
            }
            else
            {
                atilmaYazisi = Sayi1(yarasa.atilmaBekleme) + "s";
                atilmaHazirStili = false;
                atilmaDugmeBekleme = true;
            }
        }

        // ============================================================
        // GİRDİ
        // ============================================================
        void GirdiIsle()
        {
            // Klavye
            if (Girdi.UcusTusu())
            {
                if (durum == OyunDurumu.Bitis)
                {
                    if (Time.realtimeSinceStartup - oyunBitisZamani > 0.38f) OyunuBaslat();
                }
                else KanatCirp();
            }
            if (Girdi.AtilmaTusu()) AtilmaBaslat();
            if (Girdi.EnterTusu() && durum != OyunDurumu.Oynaniyor)
            {
                if (durum == OyunDurumu.Menu || Time.realtimeSinceStartup - oyunBitisZamani > 0.38f) OyunuBaslat();
            }

            // Dokunmatik / fare
            bool basladi, basili;
            Vector2 konum;
            if (Girdi.Dokunma(out basladi, out basili, out konum))
            {
                if (basladi)
                {
                    Tikla(konum);
                    dokunmaBaslangic = konum;
                    dokunmaOyunda = durum == OyunDurumu.Oynaniyor && rcOyun.Contains(konum);
                    kaydirmaTetiklendi = false;
                }
                else if (basili && dokunmaOyunda && !kaydirmaTetiklendi)
                {
                    float dx = konum.x - dokunmaBaslangic.x;
                    float dy = Mathf.Abs(konum.y - dokunmaBaslangic.y);
                    if (dx > 42f * ui && dx > dy * 1.2f)
                    {
                        kaydirmaTetiklendi = true;
                        AtilmaBaslat();
                    }
                }
            }
            else
            {
                Vector2 p;
                if (Girdi.SolTik(out p)) Tikla(p);
                if (Girdi.SagTik(out p))
                {
                    if (durum == OyunDurumu.Oynaniyor && rcOyun.Contains(p)) AtilmaBaslat();
                }
            }
        }

        void Tikla(Vector2 p)
        {
            if (rcSes.Contains(p))
            {
                sesAcik = !sesAcik;
                return;
            }
            if (rcUcusBtn.Contains(p)) { KanatCirp(); return; }
            if (rcAtilmaBtn.Contains(p)) { AtilmaBaslat(); return; }

            if (durum == OyunDurumu.Menu && rcBaslaBtn.Contains(p)) OyunuBaslat();
            else if (durum == OyunDurumu.Bitis && rcTekrarBtn.Contains(p)) OyunuBaslat();
            else if (durum == OyunDurumu.Oynaniyor && rcOyun.Contains(p)) KanatCirp();
        }

        // ============================================================
        // GÜNCELLEME DÖNGÜSÜ
        // ============================================================
        void KocaAyakGuncelle(float dt, float kaymaHizi)
        {
            if (kocaAyak.aktif)
            {
                float paralaksHizi = kaymaHizi * 0.45f;
                float adimHizi = kocaAyak.yurumeYonu * 18f;
                kocaAyak.x += (adimHizi - paralaksHizi) * dt;
                kocaAyak.yurumeFazi += dt * 3.4f;

                if (kocaAyak.x < -140f)
                {
                    kocaAyak.aktif = false;
                    kocaAyak.bekleme = KOCAAYAK_BEKLEME + R() * 18f;
                    kocaAyak.kontrolSayaci = KOCAAYAK_KONTROL_ARALIGI;
                }
                return;
            }

            if (kocaAyak.bekleme > 0f)
            {
                kocaAyak.bekleme = Mathf.Max(0f, kocaAyak.bekleme - dt);
                return;
            }

            kocaAyak.kontrolSayaci -= dt;
            if (kocaAyak.kontrolSayaci <= 0f)
            {
                kocaAyak.kontrolSayaci = KOCAAYAK_KONTROL_ARALIGI;
                if (R() < KOCAAYAK_DOGMA_SANSI)
                {
                    kocaAyak.aktif = true;
                    kocaAyak.x = sanalGenislik + 95f;
                    kocaAyak.olcek = 0.88f + R() * 0.2f;
                    kocaAyak.yurumeFazi = R() * TAU;
                    kocaAyak.yurumeYonu = R() < 0.65f ? -1 : 1;
                }
            }
        }

        void OyunuGuncelle(float dt)
        {
            if (!tuvalHazir) return;
            gecenSure += dt;

            // Gece-gündüz geçiş faktörü
            float hedefGece = geceAsamasi ? 1f : 0f;
            if (geceFaktoru < hedefGece) geceFaktoru = Mathf.Min(hedefGece, geceFaktoru + DONGU_GECIS_HIZI * dt);
            else if (geceFaktoru > hedefGece) geceFaktoru = Mathf.Max(hedefGece, geceFaktoru - DONGU_GECIS_HIZI * dt);

            if (ekranSarsintisi > 0f) ekranSarsintisi = Mathf.Max(0f, ekranSarsintisi - dt * 36f);
            if (parlamaAlfa > 0f) parlamaAlfa = Mathf.Max(0f, parlamaAlfa - dt * 1.4f);

            // Bulutlar
            for (int i = 0; i < bulutlar.Count; i++)
            {
                Bulut c = bulutlar[i];
                c.x -= c.hiz * dt;
                if (c.x < -160f)
                {
                    c.x = sanalGenislik + 140f;
                    c.y = 58f + R() * 180f;
                }
            }

            // Ateşböcekleri
            for (int i = 0; i < atesBocekleri.Count; i++)
            {
                AtesBocegi f = atesBocekleri[i];
                f.faz += dt * 2.1f;
                f.x -= f.hizX * dt;
                f.y = f.tabanY + Mathf.Sin(f.faz) * f.salinimGenligi;
                if (f.x < -12f)
                {
                    f.x = sanalGenislik + 12f;
                    f.tabanY = 100f + R() * (OYNANABILIR_YUKSEKLIK - 130f);
                }
            }

            // Parçacıklar
            for (int i = parcaciklar.Count - 1; i >= 0; i--)
            {
                Parcacik p = parcaciklar[i];
                p.x += p.vx * dt;
                p.y += p.vy * dt;
                p.omur -= dt;
                if (p.omur <= 0f) parcaciklar.RemoveAt(i);
            }

            // Gölge izleri
            for (int i = golgeIzleri.Count - 1; i >= 0; i--)
            {
                GolgeIzi a = golgeIzleri[i];
                a.x -= MevcutKaymaHizi() * 0.45f * dt;
                a.omur -= dt;
                if (a.omur <= 0f) golgeIzleri.RemoveAt(i);
            }

            // Rüzgar çizgileri
            for (int i = ruzgarCizgileri.Count - 1; i >= 0; i--)
            {
                RuzgarCizgisi w = ruzgarCizgileri[i];
                w.x -= w.hiz * dt;
                w.omur -= dt;
                if (w.omur <= 0f) ruzgarCizgileri.RemoveAt(i);
            }

            // Sonar dalgaları ve ağaç yankısı
            for (int i = sonarDalgalari.Count - 1; i >= 0; i--)
            {
                SesDalgasi sw = sonarDalgalari[i];
                sw.x += sw.vx * dt;
                sw.yaricap += sw.genisleme * dt;
                sw.omur -= dt;

                float dalgaOnu = sw.x + sw.yaricap;
                for (int j = 0; j < agaclar.Count; j++)
                {
                    Agac t = agaclar[j];
                    if (dalgaOnu >= t.x - 10f && dalgaOnu <= t.x + t.genislik + 24f)
                        t.sonarParlama = Mathf.Max(t.sonarParlama, sw.guclu ? 1.0f : 0.72f);
                }

                if (sw.omur <= 0f) sonarDalgalari.RemoveAt(i);
            }

            // Yüzen yazılar
            for (int i = yuzenYazilar.Count - 1; i >= 0; i--)
            {
                YuzenYazi ft = yuzenYazilar[i];
                ft.y -= 55f * dt;
                ft.omur -= dt;
                if (ft.omur <= 0f) yuzenYazilar.RemoveAt(i);
            }

            // Menü: yarasa süzülür
            if (durum == OyunDurumu.Menu)
            {
                const float bosHiz = 75f;
                uzakOrmanKaymasi = (uzakOrmanKaymasi + bosHiz * 0.22f * dt) % 420f;
                ortaOrmanKaymasi = (ortaOrmanKaymasi + bosHiz * 0.5f * dt) % 320f;
                zeminKaymasi = (zeminKaymasi + bosHiz * dt) % 64f;

                yarasa.y = OYNANABILIR_YUKSEKLIK * 0.46f + Mathf.Sin(gecenSure * 3.2f) * 14f;
                yarasa.kanatFazi += dt * 11f;
                yarasa.donus = Mathf.Sin(gecenSure * 3.2f) * 0.08f;
                yarasa.x = yarasa.tabanX;
                return;
            }

            if (durum != OyunDurumu.Oynaniyor) return;

            // Gece: periyodik sonar
            if (geceFaktoru > 0.22f)
            {
                sonarSayaci -= dt;
                if (sonarSayaci <= 0f)
                {
                    SonarDalgasiYay(false, false);
                    sonarSayaci = SONAR_DARBE_ARALIGI;
                }
            }

            if (yarasa.atilmaBekleme > 0f) yarasa.atilmaBekleme = Mathf.Max(0f, yarasa.atilmaBekleme - dt);

            bool atiliyor = yarasa.atilmaSayaci > 0f;
            if (atiliyor)
            {
                yarasa.atilmaSayaci = Mathf.Max(0f, yarasa.atilmaSayaci - dt);
                yarasa.vy = 0f;
                yarasa.ileriOfset += (ATILMA_ILERI_MESAFE - yarasa.ileriOfset) * Mathf.Min(1f, dt * 18f);

                golgeIzleri.Add(new GolgeIzi
                {
                    x = yarasa.x, y = yarasa.y, donus = yarasa.donus, kanatFazi = yarasa.kanatFazi,
                    omur = 0.2f, maksOmur = 0.2f
                });

                if (R() < 0.75f)
                {
                    parcaciklar.Add(new Parcacik
                    {
                        x = yarasa.x - 16f,
                        y = yarasa.y + (R() - 0.5f) * 14f,
                        vx = -240f - R() * 140f,
                        vy = (R() - 0.5f) * 40f,
                        omur = 0.18f + R() * 0.14f,
                        maksOmur = 0.32f,
                        r = 2f + R() * 2.5f,
                        renk = H(0x38bdf8)
                    });
                }
            }
            else
            {
                yarasa.vy = Mathf.Min(MAKS_DUSUS_HIZI, yarasa.vy + YERCEKIMI * dt);
                yarasa.y += yarasa.vy * dt;
                yarasa.ileriOfset += (0f - yarasa.ileriOfset) * Mathf.Min(1f, dt * 7f);
            }

            yarasa.x = yarasa.tabanX + yarasa.ileriOfset;

            yarasa.kanatGucu = Mathf.Max(0f, yarasa.kanatGucu - dt * 3.2f);
            float kanatHizi = atiliyor ? 26f : (11f + yarasa.kanatGucu * 16f);
            yarasa.kanatFazi += dt * kanatHizi;

            float hedefDonus = atiliyor ? 0.04f : Mathf.Max(-0.55f, Mathf.Min(1.05f, yarasa.vy / 560f));
            yarasa.donus += (hedefDonus - yarasa.donus) * Mathf.Min(1f, dt * 12f);

            float kaymaHizi = MevcutKaymaHizi();
            uzakOrmanKaymasi = (uzakOrmanKaymasi + kaymaHizi * 0.18f * dt) % 420f;
            ortaOrmanKaymasi = (ortaOrmanKaymasi + kaymaHizi * 0.45f * dt) % 320f;
            zeminKaymasi = (zeminKaymasi + kaymaHizi * dt) % 64f;

            KocaAyakGuncelle(dt, kaymaHizi);

            // Tavan ve zemin
            if (yarasa.y - yarasa.yaricap < 6f)
            {
                yarasa.y = 6f + yarasa.yaricap;
                yarasa.vy = Mathf.Max(0f, yarasa.vy);
            }
            if (yarasa.y + yarasa.yaricap >= OYNANABILIR_YUKSEKLIK)
            {
                yarasa.y = OYNANABILIR_YUKSEKLIK - yarasa.yaricap;
                OyunBitti();
                return;
            }

            sonrakiAgacX -= kaymaHizi * dt;

            float vurmaYaricapi = atiliyor ? yarasa.yaricap * 0.72f : yarasa.yaricap * 0.82f;

            for (int i = agaclar.Count - 1; i >= 0; i--)
            {
                Agac agac = agaclar[i];
                agac.x -= kaymaHizi * dt;
                if (agac.sonarParlama > 0f) agac.sonarParlama = Mathf.Max(0f, agac.sonarParlama - dt * 1.9f);

                const float govdeKenar = 7f;
                float solKenar = agac.x + govdeKenar;
                float sagKenar = agac.x + agac.genislik - govdeKenar;

                if (yarasa.x + vurmaYaricapi > solKenar && yarasa.x - vurmaYaricapi < sagKenar)
                {
                    bool ustVurdu = yarasa.y - vurmaYaricapi < agac.ustY;
                    bool altVurdu = yarasa.y + vurmaYaricapi > agac.ustY + agac.aralik;
                    if (ustVurdu || altVurdu)
                    {
                        OyunBitti();
                        return;
                    }
                }

                // Nadir meyve
                if (agac.meyve != null && !agac.meyve.toplandi)
                {
                    float fx = agac.x + agac.genislik * 0.5f;
                    float fy = agac.meyve.uzum
                        ? agac.ustY + MEYVE_KENAR_MESAFESI
                        : (agac.ustY + agac.aralik) - MEYVE_KENAR_MESAFESI;
                    float dx = yarasa.x - fx;
                    float dy = yarasa.y - fy;
                    float mesafe = yarasa.yaricap + MEYVE_TOPLAMA_YARICAPI;
                    if (dx * dx + dy * dy <= mesafe * mesafe) MeyveTopla(agac, fx, fy);
                }

                // Ağaç geçme skoru
                if (!agac.gecildi && agac.x + agac.genislik * 0.5f < yarasa.x)
                {
                    agac.gecildi = true;
                    SesCal(sesPuan[Mathf.Min(puan + 1, 14)]);
                    PuanVer(yarasa.x + 12f, yarasa.y - 28f,
                        atiliyor ? "+1 >>" : "+1",
                        atiliyor ? H(0x38bdf8) : (geceAsamasi ? H(0xece8dc) : H(0xfde68a)));
                }

                if (agac.x + agac.genislik + 60f < 0f) agaclar.RemoveAt(i);
            }

            YaklasanAgaclariDoldur();
            AtilmaGostergesiniGuncelle();
        }

        // ============================================================
        // ÇİZİM — DÜNYA (GL)
        // ============================================================
        void DunyayiCiz()
        {
            if (!tuvalHazir || sanalGenislik <= 0f || gorunumOlcegi <= 0f) return;

            tv.Sifirla(gorunumOlcegi);
            tv.Kaydet();

            sarsX = 0f; sarsY = 0f;
            if (ekranSarsintisi > 0.2f)
            {
                sarsX = (R() - 0.5f) * ekranSarsintisi;
                sarsY = (R() - 0.5f) * ekranSarsintisi;
                tv.Oteleme(sarsX, sarsY);
            }

            GokyuzuVeAyiCiz();
            ParalaksOrmanCiz();
            AtesBocekleriCiz();

            for (int i = 0; i < agaclar.Count; i++) AgacEngeliCiz(agaclar[i]);

            ZeminCiz();
            SonarDalgalariCiz();

            for (int i = 0; i < golgeIzleri.Count; i++)
            {
                GolgeIzi a = golgeIzleri[i];
                float al = Mathf.Max(0f, (a.omur / a.maksOmur) * 0.45f);
                YarasaCiz(a.x, a.y, a.donus, a.kanatFazi, true, al);
            }

            YarasaCiz(yarasa.x, yarasa.y, yarasa.donus, yarasa.kanatFazi, yarasa.atilmaSayaci > 0f, -1f);
            EfektleriCiz();

            if (parlamaAlfa > 0.005f)
            {
                Color pc = durum == OyunDurumu.Bitis ? Rk(248, 113, 113, parlamaAlfa) : Rk(56, 189, 248, parlamaAlfa);
                tv.Dikdortgen(0f, 0f, sanalGenislik, SANAL_YUKSEKLIK, pc);
            }

            tv.Geri();
            tv.Boya(mat, new Rect(rcOyun.x, Screen.height - rcOyun.yMax, rcOyun.width, rcOyun.height), rcOyun.width, rcOyun.height);
        }

        void GokyuzuVeAyiCiz()
        {
            if (sanalGenislik <= 0f) return;

            float nf = geceFaktoru;
            float df = 1f - nf;

            gr.Temizle()
              .Ekle(0f, RenkKaris(V(56, 149, 211), V(4, 5, 10), nf))
              .Ekle(0.55f, RenkKaris(V(126, 200, 227), V(7, 10, 18), nf))
              .Ekle(1f, RenkKaris(V(214, 240, 218), V(13, 17, 27), nf));
            tv.DikdortgenGradyan(0f, 0f, sanalGenislik, SANAL_YUKSEKLIK, true, 0f, OYNANABILIR_YUKSEKLIK, gr);

            // GÜNDÜZ: güneş ve bulutlar
            if (df > 0.02f)
            {
                float gx = sanalGenislik * 0.78f;
                float gy = 114f + nf * 85f;
                const float gR = 42f;

                tv.Kaydet();
                tv.alfa = df;

                gr.Temizle()
                  .Ekle(0f, Rk(255, 248, 196, 0.72f))
                  .Ekle(0.45f, Rk(253, 224, 71, 0.24f))
                  .Ekle(1f, Rk(253, 224, 71, 0f));
                tv.RadyalDolgu(gx, gy, gR * 0.35f, gR * 4f, gr);
                tv.Daire(gx, gy, gR, H(0xfffbeb));

                float adim = BirimAdim();
                for (int i = 0; i < bulutlar.Count; i++)
                {
                    Bulut c = bulutlar[i];
                    float s = c.olcek;
                    tv.SekilleriSifirla();
                    tv.SekleDaire(c.x, c.y, 24f * s);
                    tv.SekleDaire(c.x + 24f * s, c.y - 8f * s, 29f * s);
                    tv.SekleDaire(c.x + 52f * s, c.y - 2f * s, 23f * s);
                    tv.SekleDaire(c.x + 26f * s, c.y + 8f * s, 22f * s);
                    tv.SekilleriDoldur(Rk(255, 255, 255, c.alfa * df), adim, 0f);
                }

                tv.Geri();
            }

            // GECE: yıldızlar ve ay
            if (nf > 0.02f)
            {
                for (int i = 0; i < yildizlar.Count; i++)
                {
                    Yildiz s = yildizlar[i];
                    float parilti = 0.2f + 0.45f * (0.5f + 0.5f * Mathf.Sin(gecenSure * s.hiz + s.faz));
                    tv.Daire(s.x, s.y, s.r, Rk(232, 228, 217, parilti * nf));
                }

                float ax = sanalGenislik * 0.78f;
                float ay = 122f + df * 70f;
                const float aR = 38f;

                tv.Kaydet();
                tv.alfa = nf * 0.85f;

                gr.Temizle()
                  .Ekle(0f, Rk(235, 231, 220, 0.2f))
                  .Ekle(0.5f, Rk(235, 231, 220, 0.06f))
                  .Ekle(1f, Rk(7, 10, 18, 0f));
                tv.RadyalDolgu(ax, ay, aR * 0.35f, aR * 3.4f, gr);
                tv.Daire(ax, ay, aR, H(0xe8e4d8));

                tv.Geri();
            }
        }

        void ParalaksOrmanCiz()
        {
            float nf = geceFaktoru;
            Color uzakRenk = RenkKaris(V(96, 158, 166), V(10, 13, 22), nf);
            Color ortaRenk = RenkKaris(V(50, 108, 92), V(14, 18, 29), nf);

            const float uzakAdim = 420f;
            for (float x = -uzakOrmanKaymasi - uzakAdim; x < sanalGenislik + uzakAdim; x += uzakAdim)
                CamKumesiCiz(x, OYNANABILIR_YUKSEKLIK + 12f, 1.0f, uzakRenk);

            const float ortaAdim = 320f;
            for (float x = -ortaOrmanKaymasi - ortaAdim; x < sanalGenislik + ortaAdim; x += ortaAdim)
                CamKumesiCiz(x + 40f, OYNANABILIR_YUKSEKLIK + 18f, 0.82f, ortaRenk);

            KocaAyakCiz();

            // Yer sisi
            gr.Temizle()
              .Ekle(0f, Rk(255, 255, 255, 0f))
              .Ekle(1f, RenkKaris(V(236, 250, 232), V(232, 228, 217), nf, Lp(0.28f, 0.05f, nf)));
            tv.DikdortgenGradyan(0f, OYNANABILIR_YUKSEKLIK - 125f, sanalGenislik, 125f, true,
                OYNANABILIR_YUKSEKLIK - 125f, OYNANABILIR_YUKSEKLIK, gr);
        }

        static readonly float[,] CAMLAR =
        {
            { 0f, 175f, 66f }, { 72f, 220f, 78f }, { 155f, 150f, 58f }, { 230f, 205f, 74f }, { 315f, 165f, 62f }
        };

        void CamKumesiCiz(float tabanX, float tabanY, float olcek, Color renk)
        {
            for (int i = 0; i < CAMLAR.GetLength(0); i++)
            {
                float px = tabanX + CAMLAR[i, 0] * olcek;
                float pw = CAMLAR[i, 2] * olcek;
                float ph = CAMLAR[i, 1] * olcek;
                tv.UcgenDoldur(px, tabanY - ph, px - pw * 0.5f, tabanY, px + pw * 0.5f, tabanY, renk);
            }
        }

        void KocaAyakCiz()
        {
            if (!kocaAyak.aktif) return;

            float nf = geceFaktoru;
            float s = kocaAyak.olcek;
            float adim = Mathf.Sin(kocaAyak.yurumeFazi);
            float zipla = Mathf.Abs(Mathf.Cos(kocaAyak.yurumeFazi)) * 3.5f;

            Color kurkArka = RenkKaris(V(70, 42, 26), V(32, 18, 13), nf);
            Color kurkAna = RenkKaris(V(106, 66, 40), V(48, 28, 19), nf);
            Color kurkVurgu = RenkKaris(V(132, 86, 54), V(64, 38, 26), nf);
            Color kasGolgesi = RenkKaris(V(56, 33, 21), V(24, 13, 10), nf);

            tv.Kaydet();
            tv.Oteleme(kocaAyak.x, OYNANABILIR_YUKSEKLIK + 4f);
            tv.Olcekle(kocaAyak.yurumeYonu * s, s);

            // ARKA BACAK
            tv.Kaydet();
            tv.Oteleme(-5f, -42f - zipla);
            tv.Dondur(-adim * 0.28f);
            tv.YuvarlakDikdortgen(-8f, 0f, 15f, 42f, 7f, kurkArka);
            tv.Elips(4f, 41f, 12f, 5.5f, 0f, kurkArka);
            tv.Geri();

            // ARKA KOL
            tv.Kaydet();
            tv.Oteleme(-9f, -78f - zipla);
            tv.Dondur(adim * 0.36f + 0.12f);
            tv.YuvarlakDikdortgen(-6f, 0f, 13f, 48f, 6.5f, kurkArka);
            tv.Daire(0.5f, 48f, 7f, kurkArka);
            tv.Geri();

            // GÖVDE
            tv.YolBaslat(-17f, -76f - zipla);
            tv.YolKuad(-22f, -56f - zipla, -14f, -38f - zipla);
            tv.YolSatir(13f, -38f - zipla);
            tv.YolKuad(21f, -56f - zipla, 16f, -78f - zipla);
            tv.YolKuad(4f, -89f - zipla, -17f, -76f - zipla);
            tv.YolDoldur(kurkAna);
            tv.Daire(-11f, -74f - zipla, 11f, kurkAna);
            tv.Daire(7f, -75f - zipla, 11f, kurkAna);

            tv.Elips(4f, -63f - zipla, 10f, 14f, -0.1f, kurkVurgu);

            // ÖN BACAK
            tv.Kaydet();
            tv.Oteleme(6f, -42f - zipla);
            tv.Dondur(adim * 0.28f);
            tv.YuvarlakDikdortgen(-8f, 0f, 16f, 42f, 7.5f, kurkAna);
            tv.Elips(5f, 41f, 13.5f, 6f, 0f, kurkAna);
            tv.Geri();

            // ÖN KOL
            tv.Kaydet();
            tv.Oteleme(9f, -76f - zipla);
            tv.Dondur(-adim * 0.36f - 0.08f);
            tv.YuvarlakDikdortgen(-6.5f, 0f, 13.5f, 50f, 6.5f, kurkAna);
            tv.Daire(0f, 50f, 7.2f, kurkAna);
            tv.Geri();

            // KAFA
            float basX = 5f;
            float basY = -93f - zipla;
            tv.Elips(basX, basY, 12f, 13.5f, 0.08f, kurkAna);
            tv.YolBaslat(basX - 9f, basY - 6f);
            tv.YolKuad(basX - 2f, basY - 19f, basX + 8f, basY - 8f);
            tv.YolDoldur(kurkAna);
            tv.Elips(basX + 4f, basY - 3f, 9.5f, 3.6f, 0f, kasGolgesi);

            // GÖZLER
            float gozY = basY - 1.5f;
            float solGozX = basX + 1.5f;
            float sagGozX = basX + 8.5f;

            if (nf > 0.08f)
            {
                float nabiz = 0.82f + 0.18f * Mathf.Sin(gecenSure * 4.5f + kocaAyak.yurumeFazi);
                float parlaAlfa = Mathf.Min(1f, nf * 1.15f) * nabiz;

                gr.Temizle().Ekle(0f, Rk(255, 42, 56, 0.85f * parlaAlfa)).Ekle(1f, Rk(220, 38, 38, 0f));
                tv.RadyalDolgu(solGozX, gozY, 0.5f, 9f, gr);
                tv.RadyalDolgu(sagGozX, gozY, 0.5f, 9f, gr);

                tv.Daire(solGozX, gozY, 2.3f, Rk(255, 36, 52, parlaAlfa));
                tv.Daire(sagGozX, gozY, 2.3f, Rk(255, 36, 52, parlaAlfa));
                tv.Daire(solGozX + 0.4f, gozY - 0.4f, 0.95f, Rk(254, 202, 202, 0.9f * parlaAlfa));
                tv.Daire(sagGozX + 0.4f, gozY - 0.4f, 0.95f, Rk(254, 202, 202, 0.9f * parlaAlfa));
            }
            else
            {
                Color koyu = Rk(22, 12, 8, 0.78f);
                tv.Daire(solGozX, gozY, 1.5f, koyu);
                tv.Daire(sagGozX, gozY, 1.5f, koyu);
            }

            tv.Geri();
        }

        void AtesBocekleriCiz()
        {
            float gunduzGorunurluk = 1f - geceFaktoru * 0.82f;
            if (gunduzGorunurluk <= 0.05f) return;

            for (int i = 0; i < atesBocekleri.Count; i++)
            {
                AtesBocegi f = atesBocekleri[i];
                float parilti = (0.35f + 0.5f * Mathf.Sin(f.faz * 1.6f)) * gunduzGorunurluk;
                if (parilti <= 0f) continue;
                Color ana = geceFaktoru > 0.5f ? H(0xe8e4d8) : H(0xfef9c3);
                Color hale = geceFaktoru > 0.5f ? H(0xe8e4d8) : H(0xfde047);

                tv.Kaydet();
                tv.alfa = parilti;
                gr.Temizle().Ekle(0f, new Color(hale.r, hale.g, hale.b, 0.55f)).Ekle(1f, new Color(hale.r, hale.g, hale.b, 0f));
                tv.RadyalDolgu(f.x, f.y, 0f, f.r + 10f, gr);
                tv.Daire(f.x, f.y, f.r, ana);
                tv.Geri();
            }
        }

        void AgacMeyvesiCiz(Agac agac)
        {
            Meyve meyve = agac.meyve;
            if (meyve == null || meyve.toplandi) return;

            float nf = geceFaktoru;
            float fx = agac.x + agac.genislik * 0.5f;
            float nabiz = 0.82f + 0.18f * Mathf.Sin(gecenSure * 4.2f + meyve.salinimTohumu);
            float parla = agac.sonarParlama;

            if (meyve.uzum)
            {
                float capaY = agac.ustY - 2f;
                float salinim = Mathf.Sin(gecenSure * 2.5f + meyve.salinimTohumu) * 0.085f;

                tv.Kaydet();
                tv.Oteleme(fx, capaY);
                tv.Dondur(salinim);

                // Parlama halesi
                gr.Temizle()
                  .Ekle(0f, RenkKaris(V(192, 132, 252), V(248, 244, 232), nf, (0.38f + parla * 0.25f) * nabiz))
                  .Ekle(1f, Rk(192, 132, 252, 0f));
                tv.RadyalDolgu(0f, 23f, 3f, 28f, gr);

                // Sap
                tv.YolBaslat(0f, -3f);
                tv.YolKuad(2f, 4f, 0f, 10f);
                tv.YolCizgi(2.6f, RenkKaris(V(101, 67, 33), V(220, 215, 202), nf), false, true);

                // Yaprak
                tv.Elips(7f, 4f, 6.5f, 3.2f, -0.35f, RenkKaris(V(34, 197, 94), V(235, 231, 220), nf));

                Color tane = RenkKaris(V(126, 34, 206), V(236, 232, 220), nf);
                Color taneAcik = RenkKaris(V(168, 85, 247), V(248, 245, 236), nf);
                Color taneKenar = RenkKaris(V(76, 29, 149), V(160, 155, 142), nf);

                if (nf > 0.25f)
                {
                    gr.Temizle()
                      .Ekle(0f, Rk(246, 242, 230, 0.34f))
                      .Ekle(1f, Rk(246, 242, 230, 0f));
                    tv.RadyalDolgu(0f, 22f, 4f, 30f + parla * 10f, gr);
                }

                for (int i = 0; i < UZUM_TANELERI.GetLength(0); i++)
                {
                    float bx = UZUM_TANELERI[i, 0], by = UZUM_TANELERI[i, 1], br = UZUM_TANELERI[i, 2];
                    tv.Daire(bx, by, br, i % 2 == 0 ? tane : taneAcik);
                    tv.DaireHalka(bx, by, br, 1.1f, taneKenar);
                    if (nf < 0.85f)
                        tv.Daire(bx - 1.6f, by - 1.6f, 1.4f, Rk(243, 232, 255, 0.72f * (1f - nf)));
                }

                tv.Geri();
            }
            else
            {
                float capaY = agac.ustY + agac.aralik + 2f;
                float salinim = Mathf.Sin(gecenSure * 2.3f + meyve.salinimTohumu) * 0.065f;

                tv.Kaydet();
                tv.Oteleme(fx, capaY);
                tv.Dondur(salinim);

                gr.Temizle()
                  .Ekle(0f, RenkKaris(V(250, 204, 21), V(248, 244, 232), nf, (0.38f + parla * 0.25f) * nabiz))
                  .Ekle(1f, Rk(250, 204, 21, 0f));
                tv.RadyalDolgu(0f, -23f, 3f, 29f, gr);

                if (nf > 0.25f)
                {
                    gr.Temizle()
                      .Ekle(0f, Rk(246, 242, 230, 0.34f))
                      .Ekle(1f, Rk(246, 242, 230, 0f));
                    tv.RadyalDolgu(0f, -24f, 4f, 30f + parla * 10f, gr);
                }

                Color muzArka = RenkKaris(V(234, 179, 8), V(226, 222, 210), nf);
                Color muzOn = RenkKaris(V(253, 224, 71), V(248, 245, 236), nf);
                Color muzKenar = RenkKaris(V(161, 98, 7), V(160, 155, 142), nf);
                Color uc = RenkKaris(V(92, 54, 24), V(190, 185, 172), nf);
                Color sap = RenkKaris(V(101, 130, 42), V(220, 215, 202), nf);

                // Arka muz
                tv.YolBaslat(1f, -5f);
                tv.YolKuad(-15f, -14f, -14f, -36f);
                tv.YolKuad(-12f, -39f, -9f, -37f);
                tv.YolKuad(-5f, -20f, 5f, -7f);
                tv.YolDoldur(muzArka);
                tv.YolCizgi(1.25f, muzKenar, true, false);

                // Ön muz
                tv.YolBaslat(-2f, -5f);
                tv.YolKuad(16f, -15f, 13f, -38f);
                tv.YolKuad(10.5f, -41f, 7.5f, -38.5f);
                tv.YolKuad(5f, -20f, -6f, -7f);
                tv.YolDoldur(muzOn);
                tv.YolCizgi(1.25f, muzKenar, true, false);

                // Ortadaki muz
                tv.YolBaslat(-3f, -6f);
                tv.YolKuad(-6f, -24f, 1f, -41f);
                tv.YolKuad(4f, -41.5f, 4.5f, -38.5f);
                tv.YolKuad(2f, -22f, 3f, -6f);
                tv.YolDoldur(RenkKaris(V(250, 204, 21), V(240, 236, 225), nf));
                tv.YolCizgi(1.25f, muzKenar, true, false);

                // Uç noktalar
                tv.Daire(-11.5f, -37.2f, 1.8f, uc);
                tv.Daire(10.2f, -39.2f, 1.8f, uc);
                tv.Daire(2.4f, -40.5f, 1.7f, uc);

                // Ortak sap tabanı
                tv.YuvarlakDikdortgen(-5.5f, -8f, 11f, 9f, 3f, sap);

                tv.Geri();
            }
        }

        static readonly float[,] UZUM_TANELERI =
        {
            { -8.5f, 14f, 5.2f }, { 0f, 13.5f, 5.5f }, { 8.5f, 14f, 5.2f },
            { -5.8f, 21.5f, 5.4f }, { 5.8f, 21.5f, 5.4f }, { 0f, 22.5f, 5.6f },
            { -3.6f, 29.5f, 5.0f }, { 3.6f, 29.5f, 5.0f }, { 0f, 36f, 4.8f }
        };

        void AgacEngeliCiz(Agac t)
        {
            float x = t.x;
            float w = t.genislik;
            float ustH = t.ustY;
            float altY = t.ustY + t.aralik;
            float altH = OYNANABILIR_YUKSEKLIK - altY;

            // 1) GÜNDÜZ: renkli, dokulu, köklü, yaprak taçlı
            if (geceFaktoru < 0.995f)
            {
                gr.Temizle()
                  .Ekle(0f, H(0x4a3226)).Ekle(0.28f, H(0x664636)).Ekle(0.68f, H(0x412b21)).Ekle(1f, H(0x291a14));
                Color catlak = Rk(28, 16, 12, 0.5f);

                // ÜST AĞAÇ
                if (ustH > 0f)
                {
                    tv.DikdortgenGradyan(x + 8f, 0f, w - 16f, Mathf.Max(0f, ustH - 12f), false, x, x + w, gr);

                    for (int k = 1; k <= 3; k++)
                    {
                        float lx = x + 8f + ((w - 16f) * k) / 4f;
                        tv.YolBaslat(lx, 0f);
                        tv.YolSatir(lx + Mathf.Sin(t.tohum + k) * 4f, Mathf.Max(0f, ustH - 18f));
                        tv.YolCizgi(2f, catlak, false, false);
                    }

                    Color budakRenk = Rk(28, 17, 13, 0.6f);
                    for (int i = 0; i < t.ustBudaklar.Length; i++)
                    {
                        Budak kn = t.ustBudaklar[i];
                        if (kn.y < ustH - 26f)
                            tv.Elips(x + 14f + kn.xOran * (w - 28f), kn.y, kn.r * 0.7f, kn.r * 1.3f, 0f, budakRenk);
                    }

                    TacKenariCiz(x, ustH, w, true);
                }

                // ALT AĞAÇ
                if (altH > 0f)
                {
                    tv.DikdortgenGradyan(x + 8f, altY + 12f, w - 16f, Mathf.Max(0f, altH - 12f), false, x, x + w, gr);

                    Color kok = H(0x38251d);
                    float oyn = OYNANABILIR_YUKSEKLIK;
                    tv.YolBaslat(x + 8f, oyn - 36f);
                    tv.YolKuad(x - 10f, oyn - 8f, x - 16f, oyn + 2f);
                    tv.YolSatir(x + 16f, oyn + 2f);
                    tv.YolDoldur(kok);

                    tv.YolBaslat(x + w - 8f, oyn - 32f);
                    tv.YolKuad(x + w + 10f, oyn - 6f, x + w + 16f, oyn + 2f);
                    tv.YolSatir(x + w - 16f, oyn + 2f);
                    tv.YolDoldur(kok);

                    for (int k = 1; k <= 3; k++)
                    {
                        float lx = x + 8f + ((w - 16f) * k) / 4f;
                        tv.YolBaslat(lx, altY + 18f);
                        tv.YolSatir(lx - Mathf.Sin(t.tohum + k) * 4f, oyn);
                        tv.YolCizgi(2f, catlak, false, false);
                    }

                    for (int i = 0; i < t.altBudaklar.Length; i++)
                    {
                        Budak kn = t.altBudaklar[i];
                        float ky = altY + 26f + kn.y;
                        if (ky < oyn - 28f)
                        {
                            float ex = x + 14f + kn.xOran * (w - 28f);
                            tv.Elips(ex, ky, kn.r * 0.8f, kn.r * 1.35f, 0f, Rk(24, 14, 11, 0.68f));
                            if (i == 0 && t.baykusGozu && kn.r > 5f)
                            {
                                tv.Daire(ex - 2.6f, ky, 1.5f, H(0xfacc15));
                                tv.Daire(ex + 2.6f, ky, 1.5f, H(0xfacc15));
                            }
                        }
                    }

                    TacKenariCiz(x, altY, w, false);
                }
            }

            // 2) GECE: sonar silueti
            if (geceFaktoru > 0.005f) SonarSiluetiCiz(t, geceFaktoru);

            // 3) Nadir meyve
            if (t.meyve != null && !t.meyve.toplandi) AgacMeyvesiCiz(t);
        }

        static readonly float[] PUF_OX_ORAN = { 0f, 0.3f, 0.55f, 0.8f, 1f };
        static readonly float[] PUF_R = { 20f, 23f, 24f, 22f, 19f };
        static readonly float[] PUF_OY_ABS = { 10f, 6f, 7f, 6f, 11f };

        static float PufOx(int i, float w)
        {
            if (i == 0) return 6f;
            if (i == 4) return w - 6f;
            return w * PUF_OX_ORAN[i];
        }

        void SonarSiluetiCiz(Agac t, float alfa)
        {
            float x = t.x;
            float w = t.genislik;
            float ustH = t.ustY;
            float altY = t.ustY + t.aralik;
            float altH = OYNANABILIR_YUKSEKLIK - altY;
            float oyn = OYNANABILIR_YUKSEKLIK;

            float parla = t.sonarParlama;
            Color dolgu = RenkKaris(V(228, 224, 212), V(247, 244, 234), parla);

            tv.SekilleriSifirla();

            // Üst ağaç
            if (ustH > 0f)
            {
                tv.SekleDikdortgen(x + 8f, 0f, w - 16f, Mathf.Max(0f, ustH - 8f));
                for (int i = 0; i < 5; i++)
                    tv.SekleDaire(x + PufOx(i, w), ustH - PUF_OY_ABS[i] - 2f, PUF_R[i]);
            }

            // Alt ağaç (gövde + kökler + taç)
            if (altH > 0f)
            {
                tv.SekleDikdortgen(x + 8f, altY + 8f, w - 16f, Mathf.Max(0f, altH - 6f));

                tv.YolBaslat(x + 8f, oyn - 36f);
                tv.YolSatir(x + 16f, oyn + 2f);
                tv.YolSatir(x - 16f, oyn + 2f);
                tv.YolKuad(x - 10f, oyn - 8f, x + 8f, oyn - 36f);
                tv.SekleYol();

                tv.YolBaslat(x + w - 8f, oyn - 32f);
                tv.YolKuad(x + w + 10f, oyn - 6f, x + w + 16f, oyn + 2f);
                tv.YolSatir(x + w - 16f, oyn + 2f);
                tv.YolSatir(x + w - 8f, oyn - 32f);
                tv.SekleYol();

                for (int i = 0; i < 5; i++)
                    tv.SekleDaire(x + PufOx(i, w), altY + PUF_OY_ABS[i] + 2f, PUF_R[i]);
            }

            tv.Kaydet();
            tv.alfa = alfa;
            float adim = BirimAdim();

            // Ses dalgası vurunca yumuşak parlama (shadowBlur karşılığı)
            if (parla > 0.02f)
            {
                float bulanik = 10f + parla * 16f;
                tv.SekilleriDoldur(Rk(242, 238, 226, 0.09f), adim * 2f, bulanik * 0.8f);
                tv.SekilleriDoldur(Rk(242, 238, 226, 0.13f), adim * 2f, bulanik * 0.5f);
                tv.SekilleriDoldur(Rk(242, 238, 226, 0.17f), adim * 2f, bulanik * 0.25f);
            }

            if (alfa >= 0.999f) tv.SekilleriTekTekDoldur(dolgu);
            else tv.SekilleriDoldur(dolgu, adim, 0f);

            tv.Geri();
        }

        void TacKenariCiz(float x, float kenarY, float w, bool ust)
        {
            float yon = ust ? -1f : 1f;
            Color golge = H(0x0f2d27), ana = H(0x18473c), vurgu = H(0x2a6f5e);
            for (int i = 0; i < 5; i++)
            {
                float ox = PufOx(i, w), oy = yon * PUF_OY_ABS[i], r = PUF_R[i];
                tv.Daire(x + ox, kenarY + oy + yon * 4f, r, golge);
            }
            for (int i = 0; i < 5; i++)
            {
                float ox = PufOx(i, w), oy = yon * PUF_OY_ABS[i], r = PUF_R[i];
                tv.Daire(x + ox, kenarY + oy, r * 0.88f, ana);
            }
            for (int i = 0; i < 5; i++)
            {
                float ox = PufOx(i, w), oy = yon * PUF_OY_ABS[i], r = PUF_R[i];
                tv.Daire(x + ox - 3f, kenarY + oy - 4f, r * 0.45f, vurgu);
            }
        }

        void ZeminCiz()
        {
            float nf = geceFaktoru;
            float oyn = OYNANABILIR_YUKSEKLIK;

            gr.Temizle()
              .Ekle(0f, RenkKaris(V(31, 77, 63), V(11, 14, 22), nf))
              .Ekle(0.22f, RenkKaris(V(20, 48, 39), V(7, 9, 15), nf))
              .Ekle(1f, RenkKaris(V(10, 22, 18), V(4, 5, 9), nf));
            tv.DikdortgenGradyan(0f, oyn, sanalGenislik, ZEMIN_YUKSEKLIGI, true, oyn, SANAL_YUKSEKLIK, gr);

            tv.Dikdortgen(0f, oyn, sanalGenislik, nf > 0.5f ? 6f : 10f, RenkKaris(V(45, 114, 90), V(228, 224, 212), nf));

            Color cim = RenkKaris(V(64, 145, 108), V(228, 224, 212), nf);
            const float adim = 32f;
            for (float x = -(zeminKaymasi % adim) - adim; x < sanalGenislik + adim; x += adim)
            {
                tv.UcgenDoldur(x, oyn + 2f, x + 6f, oyn - 9f, x + 12f, oyn + 2f, cim);
                tv.UcgenDoldur(x + 12f, oyn + 2f, x + 18f, oyn - 6f, x + 24f, oyn + 2f, cim);
            }
        }

        void SonarDalgalariCiz()
        {
            if (sonarDalgalari.Count == 0 || geceFaktoru <= 0.04f) return;

            for (int i = 0; i < sonarDalgalari.Count; i++)
            {
                SesDalgasi sw = sonarDalgalari[i];
                float ilerleme = Mathf.Max(0f, sw.omur / sw.maksOmur);
                float tabanAlfa = ilerleme * ilerleme * (sw.guclu ? 0.58f : 0.42f) * geceFaktoru;
                if (tabanAlfa <= 0.008f) continue;

                float yayilim = sw.yayilim + (1f - ilerleme) * 0.22f;
                float cg = Mathf.Max(1.2f, sw.cizgiGenisligi * (0.5f + 0.5f * ilerleme));

                // Ana yay (parlama katmanları + çizgi)
                tv.YolBaslat();
                tv.YolaYay(sw.x, sw.y, sw.yaricap, -yayilim, yayilim);
                tv.YolCizgi(cg + (sw.guclu ? 11f : 7f), Rk(236, 232, 220, tabanAlfa * 0.10f), false, true);
                tv.YolCizgi(cg + (sw.guclu ? 5f : 3.2f), Rk(236, 232, 220, tabanAlfa * 0.16f), false, true);
                tv.YolCizgi(cg, Rk(236, 232, 220, tabanAlfa), false, true);

                // İkinci ince yankı
                if (sw.yaricap > 24f)
                {
                    tv.YolBaslat();
                    tv.YolaYay(sw.x, sw.y, sw.yaricap - 13f, -yayilim * 0.85f, yayilim * 0.85f);
                    tv.YolCizgi(Mathf.Max(1f, sw.cizgiGenisligi * 0.42f), Rk(236, 232, 220, tabanAlfa * 0.48f), false, true);
                }
            }
        }

        void YarasaCiz(float x, float y, float donus, float kanatFazi, bool atiliyor, float alfaOverride)
        {
            bool alfaVar = alfaOverride >= 0f;

            tv.Kaydet();
            tv.Oteleme(x, y);
            tv.Dondur(donus);
            if (alfaVar) tv.alfa = alfaOverride;

            float kanatAcisi = Mathf.Sin(kanatFazi) * 0.85f;
            float kUcY = -12f + kanatAcisi * 24f;

            // Atılma aurası
            if (atiliyor && !alfaVar)
            {
                tv.Elips(-6f, 0f, 36f, 22f, 0f, Rk(56, 189, 248, 0.25f));
                tv.Elips(-6f, 0f, 42f, 28f, 0f, Rk(56, 189, 248, 0.10f));
                tv.Elips(-6f, 0f, 48f, 34f, 0f, Rk(56, 189, 248, 0.06f));
                tv.Elips(-6f, 0f, 54f, 40f, 0f, Rk(56, 189, 248, 0.03f));
            }

            // Arka kanat
            tv.YolBaslat(-2f, -2f);
            tv.YolKuad(-18f, kUcY - 14f, -36f, kUcY - 4f);
            tv.YolKuad(-24f, kUcY + 9f, -18f, 5f);
            tv.YolKuad(-11f, 2f, -2f, 6f);
            tv.YolDoldur(atiliyor ? H(0x4c1d95) : H(0x241b38));

            // Ön kanat (gradyan)
            tv.YolBaslat(0f, -1f);
            tv.YolKuad(-16f, kUcY - 10f, -34f, kUcY + 4f);
            tv.YolKuad(-25f, kUcY + 15f, -20f, 10f);
            tv.YolKuad(-12f, 6f, -8f, 12f);
            tv.YolKuad(-3f, 7f, 4f, 8f);
            tv.YolDoldurGradyan(-34f, kUcY, 6f, 10f,
                atiliyor ? H(0x38bdf8) : H(0x4c3575),
                atiliyor ? H(0x5b21b6) : H(0x1e1633));

            // Kanat kemik çizgisi
            tv.YolBaslat(-2f, 0f);
            tv.YolKuad(-15f, kUcY - 4f, -32f, kUcY + 3f);
            tv.YolCizgi(1.6f, atiliyor ? Rk(186, 230, 253, 0.8f) : Rk(196, 181, 253, 0.35f), false, false);

            // Gece sonar vurgusu
            if (geceFaktoru > 0.15f && !alfaVar)
            {
                tv.YolBaslat();
                tv.YolaElips(2f, 1f, 17f, 13f, 0f);
                tv.YolCizgi(1.6f, Rk(234, 230, 218, geceFaktoru * 0.55f), true, false);
            }

            // Gövde
            tv.Elips(2f, 1f, 16f, 12f, 0f, atiliyor ? H(0x3b1d78) : H(0x2d2246));

            // Kafa
            Color kafa = atiliyor ? H(0x4c1d95) : H(0x352854);
            tv.Daire(13f, -3f, 10.5f, kafa);

            // Kulaklar
            tv.UcgenDoldur(7f, -11f, 10f, -23f, 15f, -12f, kafa);
            tv.UcgenDoldur(14f, -12f, 20f, -22f, 21f, -10f, kafa);

            // Kulak içi
            tv.UcgenDoldur(9f, -12f, 10.5f, -19f, 13.5f, -12.5f, atiliyor ? H(0x7dd3fc) : H(0x9d6fd4));

            // Parlayan göz
            Color gozRengi = atiliyor ? H(0x7dd3fc) : (geceFaktoru > 0.5f ? H(0xf5f2e6) : H(0xfbbf24));
            Color gozHale = atiliyor ? H(0x38bdf8) : (geceFaktoru > 0.5f ? H(0xe8e4d8) : H(0xf59e0b));
            gr.Temizle().Ekle(0f, new Color(gozHale.r, gozHale.g, gozHale.b, 0.55f)).Ekle(1f, new Color(gozHale.r, gozHale.g, gozHale.b, 0f));
            tv.RadyalDolgu(17.5f, -4.5f, 0f, 10f, gr);
            tv.Daire(17.5f, -4.5f, 3f, gozRengi);

            // Göz bebeği
            tv.Daire(18.5f, -4.5f, 1.2f, H(0x0f172a));

            // Minik dişler
            tv.UcgenDoldur(17f, 2f, 18.5f, 5.5f, 20f, 2f, H(0xf8fafc));

            tv.Geri();
        }

        void EfektleriCiz()
        {
            // Hız çizgileri
            for (int i = 0; i < ruzgarCizgileri.Count; i++)
            {
                RuzgarCizgisi w = ruzgarCizgileri[i];
                float alfa = Mathf.Max(0f, w.omur / w.maksOmur) * 0.55f;
                tv.Dikdortgen(w.x, w.y - 1f, w.uzunluk, 2f, Rk(125, 211, 252, alfa));
            }

            // Parçacıklar
            for (int i = 0; i < parcaciklar.Count; i++)
            {
                Parcacik p = parcaciklar[i];
                float alfa = Mathf.Max(0f, p.omur / p.maksOmur);
                tv.alfa = alfa;
                tv.Daire(p.x, p.y, p.r * (0.4f + 0.6f * alfa), p.renk);
            }
            tv.alfa = 1f;
        }

        // ============================================================
        // ÇİZİM — ARAYÜZ (IMGUI + GL)
        // ============================================================
        void StilleriHazirla()
        {
            if (stilYazi != null) return;
            stilYazi = new GUIStyle(GUI.skin.label)
            {
                richText = true,
                clipping = TextClipping.Overflow,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            if (ozelFont != null) stilYazi.font = ozelFont;
        }

        void Kutu(Rect r, Color c, float yaricap)
        {
            c.a *= uiAlfa;
            if (c.a <= 0.002f) return;
            yaricap = Mathf.Min(yaricap, Mathf.Min(r.width, r.height) * 0.5f);
            GUI.DrawTexture(r, beyazDoku, ScaleMode.StretchToFill, true, 0f, c, 0f, yaricap);
        }

        void Cerceve(Rect r, Color c, float yaricap, float kalinlik)
        {
            c.a *= uiAlfa;
            if (c.a <= 0.002f) return;
            yaricap = Mathf.Min(yaricap, Mathf.Min(r.width, r.height) * 0.5f);
            GUI.DrawTexture(r, beyazDoku, ScaleMode.StretchToFill, true, 0f, c, Mathf.Max(1f, kalinlik), yaricap);
        }

        void DokuKutu(Rect r, Texture2D doku, float yaricap, float alfaCarpan = 1f)
        {
            float a = uiAlfa * alfaCarpan;
            if (a <= 0.002f) return;
            yaricap = Mathf.Min(yaricap, Mathf.Min(r.width, r.height) * 0.5f);
            GUI.DrawTexture(r, doku, ScaleMode.StretchToFill, true, 0f, new Color(1f, 1f, 1f, a), 0f, yaricap);
        }

        void Yazi(Rect r, string s, float boyut, Color renk, TextAnchor hiza, FontStyle stil = FontStyle.Normal, bool sar = false)
        {
            renk.a *= uiAlfa;
            if (renk.a <= 0.002f) return;
            stilYazi.fontSize = Mathf.Max(6, Mathf.RoundToInt(boyut));
            stilYazi.alignment = hiza;
            stilYazi.fontStyle = stil;
            stilYazi.wordWrap = sar;
            stilYazi.normal.textColor = renk;
            GUI.Label(r, s, stilYazi);
        }

        Vector2 YaziOlcusu(string s, float boyut, FontStyle stil)
        {
            stilYazi.fontSize = Mathf.Max(6, Mathf.RoundToInt(boyut));
            stilYazi.fontStyle = stil;
            stilYazi.wordWrap = false;
            return stilYazi.CalcSize(new GUIContent(s));
        }

        float YaziYuksekligi(string s, float boyut, float genislik, FontStyle stil)
        {
            stilYazi.fontSize = Mathf.Max(6, Mathf.RoundToInt(boyut));
            stilYazi.fontStyle = stil;
            stilYazi.wordWrap = true;
            return stilYazi.CalcHeight(new GUIContent(s), genislik) * 1.12f;
        }

        void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            if (mat == null || !tuvalHazir) return;

            StilleriHazirla();
            GUI.color = Color.white;
            uiAlfa = 1f;

            ArkaPlanCiz();
            UstGostergeCiz();
            DunyayiCiz();
            YuzenYazilariCiz();

            // Oyun alanı çerçevesi
            Cerceve(rcOyun, Rk(139, 92, 246, 0.32f), 0f, 2f);

            // Açılış / oyun sonu kartları
            if (baslangicAlfa > 0.01f) KartCiz(true, baslangicAlfa);
            if (bitisAlfa > 0.01f) KartCiz(false, bitisAlfa);

            AltDugmeleriCiz();
            uiAlfa = 1f;
        }

        void ArkaPlanCiz()
        {
            float W = Screen.width, Hh = Screen.height;
            tvUi.Sifirla(1f);
            // radial-gradient(circle at 50% 20%, #17153b 0%, #090a1a 100%)
            float cx = W * 0.5f, cy = Hh * 0.2f;
            float r1 = Mathf.Sqrt(Mathf.Pow(Mathf.Max(cx, W - cx), 2f) + Mathf.Pow(Mathf.Max(cy, Hh - cy), 2f)) + 2f;
            tvUi.Dikdortgen(0f, 0f, W, Hh, H(0x090a1a));
            gr.Temizle().Ekle(0f, H(0x17153b)).Ekle(1f, H(0x090a1a));
            tvUi.RadyalDolgu(cx, cy, 0f, r1, gr);
            tvUi.Boya(mat, new Rect(0f, 0f, W, Hh), W, Hh);
        }

        void UstGostergeCiz()
        {
            // ---------- ATILMA GÖSTERGESİ ----------
            Rect a = rcAtilmaHud;
            Kutu(a, Rk(16, 18, 42, 0.78f), 16f * ui);
            Cerceve(a, Rk(167, 139, 250, 0.28f), 16f * ui, 1f);

            float pad = 14f * ui;
            Rect baslik = new Rect(a.x + pad, a.y + 8f * ui, a.width - 2f * pad, 16f * ui);
            Yazi(baslik, "ATILMA", 12f * ui, H(0xc4b5fd), TextAnchor.MiddleLeft, FontStyle.Bold);
            Yazi(baslik, atilmaYazisi, 12f * ui, atilmaHazirStili ? H(0x4ade80) : H(0x38bdf8), TextAnchor.MiddleRight, FontStyle.Bold);

            Rect iz = new Rect(a.x + pad, a.yMax - 8f * ui - 8f * ui, a.width - 2f * pad, 8f * ui);
            Kutu(iz, new Color(1f, 1f, 1f, 0.12f), 4f * ui);
            if (atilmaOran > 0.001f)
            {
                Rect dolu = new Rect(iz.x, iz.y, iz.width * atilmaOran, iz.height);
                DokuKutu(dolu, atilmaHazirStili ? barHazirDoku : barDoku, 4f * ui);
            }

            // ---------- SKOR / REKOR / DÖNGÜ ----------
            Rect s = rcSkorHud;
            Kutu(s, Rk(16, 18, 42, 0.78f), 16f * ui);
            Cerceve(s, Rk(167, 139, 250, 0.28f), 16f * ui, 1f);

            float kol1 = 0.28f, kol2 = 0.22f; // oranlar; kalan döngü
            float x0 = s.x + 14f * ui;
            float iw = s.width - 28f * ui;
            float w1 = iw * kol1, w2 = iw * kol2, w3 = iw - w1 - w2;
            Rect c1 = new Rect(x0, s.y, w1, s.height);
            Rect c2 = new Rect(x0 + w1, s.y, w2, s.height);
            Rect c3 = new Rect(x0 + w1 + w2, s.y, w3, s.height);

            Color etiketRengi = H(0xa5b4fc);
            Yazi(new Rect(c1.x, s.y + 5f * ui, c1.width, 12f * ui), "SKOR", 10f * ui, etiketRengi, TextAnchor.MiddleCenter, FontStyle.Bold);
            Yazi(new Rect(c1.x, s.y + 15f * ui, c1.width, 32f * ui), puan.ToString(), 28f * ui, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);

            Yazi(new Rect(c2.x, s.y + 5f * ui, c2.width, 12f * ui), "REKOR", 10f * ui, etiketRengi, TextAnchor.MiddleCenter, FontStyle.Bold);
            Yazi(new Rect(c2.x, s.y + 17f * ui, c2.width, 26f * ui), enYuksek.ToString(), 18f * ui, H(0xfbbf24), TextAnchor.MiddleCenter, FontStyle.Bold);

            Yazi(new Rect(c3.x, s.y + 5f * ui, c3.width, 12f * ui), "DÖNGÜ", 10f * ui, etiketRengi, TextAnchor.MiddleCenter, FontStyle.Bold);
            string donguYazi = geceAsamasi ? "Sonar" : "Gündüz";
            Color donguRenk = geceAsamasi ? H(0xebe7dc) : H(0xfde047);
            Vector2 olcu = YaziOlcusu(donguYazi, 14f * ui, FontStyle.Bold);
            float ikon = 11f * ui;
            float toplamGen = ikon + 6f * ui + olcu.x;
            float bx = c3.x + (c3.width - toplamGen) * 0.5f;
            float by = s.y + 28f * ui;
            Kutu(new Rect(bx, by - ikon * 0.5f + 8f * ui - 1f, ikon, ikon), donguRenk, ikon * 0.5f);
            Yazi(new Rect(bx + ikon + 6f * ui, s.y + 17f * ui, olcu.x + 4f, 26f * ui), donguYazi, 14f * ui, donguRenk, TextAnchor.MiddleLeft, FontStyle.Bold);

            // Bölücü çizgiler
            Kutu(new Rect(c2.x, s.y + 11f * ui, 1f, 28f * ui), Rk(167, 139, 250, 0.25f), 0f);
            Kutu(new Rect(c3.x, s.y + 11f * ui, 1f, 28f * ui), Rk(167, 139, 250, 0.25f), 0f);

            // ---------- SES DÜĞMESİ ----------
            Rect sd = rcSes;
            Kutu(sd, Rk(27, 26, 66, 0.95f), 14f * ui);
            Cerceve(sd, Rk(167, 139, 250, 0.35f), 14f * ui, 1f);
            SesSimgesiCiz(sd);
        }

        void SesSimgesiCiz(Rect sd)
        {
            float W = Screen.width, Hh = Screen.height;
            float k = 22f * ui / 24f;
            tvUi.Sifirla(1f);
            tvUi.Kaydet();
            tvUi.Oteleme(sd.center.x - 11f * ui, sd.center.y - 11f * ui);
            tvUi.Olcekle(k, k);

            Color c = H(0xede9fe);
            tvUi.YolBaslat(11f, 5f);
            tvUi.YolSatir(6f, 9f); tvUi.YolSatir(2f, 9f); tvUi.YolSatir(2f, 15f); tvUi.YolSatir(6f, 15f); tvUi.YolSatir(11f, 19f);
            tvUi.YolCizgi(2.2f, c, true, false);

            if (sesAcik)
            {
                tvUi.YolBaslat();
                tvUi.YolaYay(12f, 12f, 5f, -Mathf.PI * 0.25f, Mathf.PI * 0.25f);
                tvUi.YolCizgi(2.2f, c, false, true);
                tvUi.YolBaslat();
                tvUi.YolaYay(12f, 12f, 10f, -Mathf.PI * 0.25f, Mathf.PI * 0.25f);
                tvUi.YolCizgi(2.2f, c, false, true);
            }
            else
            {
                tvUi.YolBaslat(23f, 9f); tvUi.YolSatir(17f, 15f);
                tvUi.YolCizgi(2.2f, c, false, true);
                tvUi.YolBaslat(17f, 9f); tvUi.YolSatir(23f, 15f);
                tvUi.YolCizgi(2.2f, c, false, true);
            }

            tvUi.Geri();
            tvUi.Boya(mat, new Rect(0f, 0f, W, Hh), W, Hh);
        }

        void YuzenYazilariCiz()
        {
            if (yuzenYazilar.Count == 0) return;
            GUI.BeginGroup(rcOyun);
            for (int i = 0; i < yuzenYazilar.Count; i++)
            {
                YuzenYazi ft = yuzenYazilar[i];
                float alfa = Mathf.Max(0f, ft.omur / ft.maksOmur);
                float sx = (ft.x + sarsX) * gorunumOlcegi;
                float sy = (ft.y + sarsY) * gorunumOlcegi;
                float boyut = 22f * gorunumOlcegi;
                Rect r = new Rect(sx - 300f * gorunumOlcegi, sy - 20f * gorunumOlcegi, 600f * gorunumOlcegi, 40f * gorunumOlcegi);

                Color golge = new Color(0f, 0f, 0f, 0.6f * alfa);
                Color renk = ft.renk; renk.a *= alfa;
                Rect rg = r; rg.y += 1.5f * gorunumOlcegi;
                Yazi(rg, ft.metin, boyut, golge, TextAnchor.MiddleCenter, FontStyle.Bold);
                Yazi(r, ft.metin, boyut, renk, TextAnchor.MiddleCenter, FontStyle.Bold);
            }
            GUI.EndGroup();
        }

        void AltDugmeleriCiz()
        {
            bool genis = Screen.width / ui >= 640f;

            DokuKutu(rcUcusBtn, dugmeMorDoku, 18f * ui);
            Cerceve(rcUcusBtn, new Color(1f, 1f, 1f, 0.22f), 18f * ui, 1f);
            DugmeIcerigi(rcUcusBtn, "Kanat Çırp", "Boşluk", genis);

            float opak = atilmaDugmeBekleme ? 0.62f : 1f;
            DokuKutu(rcAtilmaBtn, dugmeMaviDoku, 18f * ui, opak);
            Cerceve(rcAtilmaBtn, new Color(1f, 1f, 1f, 0.22f * opak), 18f * ui, 1f);
            DugmeIcerigi(rcAtilmaBtn, "İleri Atıl", "Shift", genis, opak);
        }

        void DugmeIcerigi(Rect r, string ad, string ipucu, bool ipucuGoster, float opak = 1f)
        {
            Color beyaz = new Color(1f, 1f, 1f, opak);
            Vector2 olcu = YaziOlcusu(ad, 15f * ui, FontStyle.Bold);
            float ipW = 0f;
            Vector2 ipOlcu = Vector2.zero;
            if (ipucuGoster)
            {
                ipOlcu = YaziOlcusu(ipucu, 11f * ui, FontStyle.Bold);
                ipW = ipOlcu.x + 16f * ui;
            }
            float gap = ipucuGoster ? 10f * ui : 0f;
            float toplam = olcu.x + gap + ipW;
            float x = r.x + (r.width - toplam) * 0.5f;

            Yazi(new Rect(x, r.y, olcu.x + 4f, r.height), ad, 15f * ui, beyaz, TextAnchor.MiddleLeft, FontStyle.Bold);
            if (ipucuGoster)
            {
                Rect pr = new Rect(x + olcu.x + gap, r.center.y - 11f * ui, ipW, 22f * ui);
                Kutu(pr, new Color(0f, 0f, 0f, 0.28f * opak), 8f * ui);
                Yazi(pr, ipucu, 11f * ui, new Color(0.886f, 0.91f, 0.941f, opak), TextAnchor.MiddleCenter, FontStyle.Bold);
            }
        }

        // ---------------- açılış / oyun sonu kartı ----------------
        void KartCiz(bool baslangic, float alfa)
        {
            uiAlfa = alfa;

            Kutu(rcOyun, Rk(8, 10, 26, 0.62f), 0f);

            float k = ui;
            float pw = Mathf.Min(440f * k, rcOyun.width - 36f * ui);
            float kullanilabilir = rcOyun.height - 24f * ui;
            float h = KartDuzeni(baslangic, k, Vector2.zero, pw, false);
            if (h > kullanilabilir)
            {
                k = ui * kullanilabilir / h;
                pw = Mathf.Min(440f * k, rcOyun.width - 36f * ui);
                h = KartDuzeni(baslangic, k, Vector2.zero, pw, false);
            }

            Rect pr = new Rect(rcOyun.center.x - pw * 0.5f, rcOyun.center.y - h * 0.5f, pw, h);
            Kutu(pr, Rk(18, 19, 46, 0.96f), 24f * k);
            Cerceve(pr, Rk(167, 139, 250, 0.35f), 24f * k, 1f);
            KartDuzeni(baslangic, k, new Vector2(pr.x, pr.y), pw, true);

            uiAlfa = 1f;
        }

        float KartDuzeni(bool baslangic, float k, Vector2 o, float pw, bool ciz)
        {
            float iw = pw - 48f * k;
            float y = 26f * k;

            // Rozet
            string rozet = baslangic ? "GECE-GÜNDÜZ DÖNGÜSÜ" : "AĞACA ÇARPTIN";
            Vector2 ro = YaziOlcusu(rozet, 12f * k, FontStyle.Bold);
            float rw = ro.x + 28f * k, rh = 24f * k;
            if (ciz)
            {
                Rect rr = new Rect(o.x + (pw - rw) * 0.5f, o.y + y, rw, rh);
                Kutu(rr, Rk(139, 92, 246, 0.2f), rh * 0.5f);
                Cerceve(rr, Rk(167, 139, 250, 0.35f), rh * 0.5f, 1f);
                Yazi(rr, rozet, 12f * k, H(0xd8b4fe), TextAnchor.MiddleCenter, FontStyle.Bold);
            }
            y += rh + 10f * k;

            // Başlık
            float th = 42f * k;
            if (ciz)
                Yazi(new Rect(o.x + 24f * k, o.y + y, iw, th), baslangic ? "Yarasa Uçuşu" : "Uçuş Sona Erdi",
                    34f * k, H(0xe9e4ff), TextAnchor.MiddleCenter, FontStyle.Bold);
            y += th + 10f * k;

            if (baslangic)
            {
                string aciklama =
                    "Gündüz ormanında uçuşa başla; her <b>8 puanda</b> geceye geçerek yarasanın <b>sonar görüşü</b> " +
                    "ve ses dalgalarıyla yolunu bul! Nadiren beliren <b>üzüm ve muzları</b> toplayıp ekstra <b>+1 puan</b> kazan.";
                float dh = YaziYuksekligi(aciklama, 14f * k, iw, FontStyle.Normal);
                if (ciz)
                    Yazi(new Rect(o.x + 24f * k, o.y + y, iw, dh), aciklama, 14f * k, H(0xcbd5e1), TextAnchor.UpperCenter, FontStyle.Normal, true);
                y += dh + 18f * k;

                float cw = (iw - 10f * k) * 0.5f, ch = 54f * k;
                if (ciz)
                {
                    KontrolKarti(new Rect(o.x + 24f * k, o.y + y, cw, ch), "Kanat Çırp", "Boşluk / W / ↑ / Tıkla", k);
                    KontrolKarti(new Rect(o.x + 24f * k + cw + 10f * k, o.y + y, cw, ch), "İleri Atıl", "Shift / D / → / Sağ Tık", k);
                }
                y += ch + 20f * k;
            }
            else
            {
                if (yeniRekor)
                {
                    string tag = "YENİ REKOR!";
                    Vector2 to = YaziOlcusu(tag, 12f * k, FontStyle.Bold);
                    float tw = to.x + 28f * k, thh = 26f * k;
                    if (ciz)
                    {
                        Rect tr = new Rect(o.x + (pw - tw) * 0.5f, o.y + y, tw, thh);
                        Kutu(tr, Rk(245, 158, 11, 0.3f), thh * 0.5f);
                        Cerceve(tr, Rk(251, 191, 36, 0.65f), thh * 0.5f, 1f);
                        Yazi(tr, tag, 12f * k, H(0xfde68a), TextAnchor.MiddleCenter, FontStyle.Bold);
                    }
                    y += thh + 14f * k;
                }

                float sw = (iw - 12f * k) * 0.5f, sh = 74f * k;
                if (ciz)
                {
                    IstatistikKutusu(new Rect(o.x + 24f * k, o.y + y, sw, sh), "SKOR", puan.ToString(), Color.white, k);
                    IstatistikKutusu(new Rect(o.x + 24f * k + sw + 12f * k, o.y + y, sw, sh), "EN YÜKSEK", enYuksek.ToString(), H(0xfbbf24), k);
                }
                y += sh + 20f * k;
            }

            // Ana düğme
            float bh = 48f * k;
            if (ciz)
            {
                Rect br = new Rect(o.x + 24f * k, o.y + y, iw, bh);
                if (baslangic) rcBaslaBtn = br; else rcTekrarBtn = br;
                DokuKutu(br, anaDugmeDoku, 16f * k);
                Yazi(br, baslangic ? "Uçuşa Başla" : "Tekrar Uç", 16f * k, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
            }
            y += bh + 26f * k;

            return y;
        }

        void KontrolKarti(Rect r, string baslik, string tuslar, float k)
        {
            Kutu(r, new Color(1f, 1f, 1f, 0.05f), 14f * k);
            Cerceve(r, new Color(1f, 1f, 1f, 0.10f), 14f * k, 1f);
            Yazi(new Rect(r.x + 10f * k, r.y + 9f * k, r.width - 20f * k, 16f * k), baslik, 12f * k, H(0xe9d5ff), TextAnchor.MiddleLeft, FontStyle.Bold);
            Yazi(new Rect(r.x + 10f * k, r.y + 27f * k, r.width - 20f * k, 16f * k), tuslar, 12f * k, H(0x94a3b8), TextAnchor.MiddleLeft);
        }

        void IstatistikKutusu(Rect r, string etiket, string deger, Color degerRengi, float k)
        {
            Kutu(r, new Color(1f, 1f, 1f, 0.05f), 16f * k);
            Cerceve(r, Rk(167, 139, 250, 0.22f), 16f * k, 1f);
            Yazi(new Rect(r.x, r.y + 10f * k, r.width, 14f * k), etiket, 11f * k, H(0xa5b4fc), TextAnchor.MiddleCenter, FontStyle.Bold);
            Yazi(new Rect(r.x, r.y + 28f * k, r.width, 36f * k), deger, 28f * k, degerRengi, TextAnchor.MiddleCenter, FontStyle.Bold);
        }
    }
}

