using System;
using System.Threading.Tasks;

namespace MyQcbhMod
{
    // Đổi ảnh DXT5 (BC3) sang ETC2 RGBA8 (cùng 16 byte / khối 4x4 nên dung lượng không đổi).
    // Lý do: nhiều GPU Android (nhất là Mali) không hỗ trợ DXT5, Unity sẽ giải nén sang RGBA32 lúc nạp
    // (tốn gấp 4 lần RAM, dễ giật/crash hoặc hiện hồng/đen). ETC2 thì mọi máy OpenGL ES 3 đều hỗ trợ.
    // Mã hóa: màu = ETC1 (chế độ differential/individual, không dùng T/H/planar), alpha = EAC.
    // Chỉ dùng cho dữ liệu đã nằm trong RAM; mỗi khối độc lập nên chạy song song theo hàng khối.
    internal static class TexCodec
    {
        // Bảng điều chỉnh độ sáng ETC1: mỗi bảng 2 giá trị (nhỏ, lớn); chỉ số điểm ảnh 0..3 = +nhỏ, +lớn, -nhỏ, -lớn.
        private static readonly int[] Etc1Mod = { 2, 8, 5, 17, 9, 29, 13, 42, 18, 60, 24, 80, 33, 106, 47, 183 };

        // Bảng điều chỉnh EAC: 16 bảng x 8 giá trị.
        private static readonly int[] EacTab =
        {
            -3, -6, -9, -15, 2, 5, 8, 14,
            -3, -7, -10, -13, 2, 6, 9, 12,
            -2, -5, -8, -13, 1, 4, 7, 12,
            -2, -4, -6, -13, 1, 3, 5, 12,
            -3, -6, -8, -12, 2, 5, 7, 11,
            -3, -7, -9, -11, 2, 6, 8, 10,
            -4, -7, -8, -11, 3, 6, 7, 10,
            -3, -5, -8, -11, 2, 4, 7, 10,
            -2, -6, -8, -10, 1, 5, 7, 9,
            -2, -5, -8, -10, 1, 4, 7, 9,
            -2, -4, -8, -10, 1, 3, 7, 9,
            -2, -5, -7, -10, 1, 4, 6, 9,
            -3, -4, -7, -10, 2, 3, 6, 9,
            -1, -2, -3, -10, 0, 1, 2, 9,
            -4, -6, -8, -9, 3, 5, 7, 8,
            -3, -5, -7, -9, 2, 4, 6, 8
        };

        // Chỉ số điểm ảnh (cột trước: id = x*4 + y) của 2 nửa khối: [flip][nửa][8 điểm].
        private static readonly int[][][] SubIds =
        {
            new int[][] { new int[] { 0, 1, 2, 3, 4, 5, 6, 7 }, new int[] { 8, 9, 10, 11, 12, 13, 14, 15 } },
            new int[][] { new int[] { 0, 1, 4, 5, 8, 9, 12, 13 }, new int[] { 2, 3, 6, 7, 10, 11, 14, 15 } }
        };

        private sealed class Ctx
        {
            public int[] Rgb = new int[48];   // id*3 + kênh
            public int[] Al = new int[16];
            public int[] Mi = new int[16];    // chỉ số điều chỉnh (0..3) của từng điểm, theo id
            public int[] Tmp = new int[8];
            public int[] TmpBest = new int[8];
            public byte[] Best = new byte[8];
            public int[] At = new int[8];
            public int[] Col = new int[12];
            public float[] Avg = new float[6];
            public int[] Q5 = new int[6];
            public int[] Q = new int[6];
            public int[] Bs = new int[6];
        }

        private static int Clamp(int v)
        {
            return v < 0 ? 0 : (v > 255 ? 255 : v);
        }

        // Chuyển một ảnh DXT5 (kèm các mip) từ src[so..] sang ETC2 RGBA8 ghi vào dst[dof..] (cùng kích thước).
        public static void Dxt5ToEtc2Rgba8(byte[] src, int so, byte[] dst, int dof, int w, int h, int mips)
        {
            int cw = w, ch = h;
            int pos = 0;
            for (int m = 0; m < mips; m++)
            {
                int bw = Math.Max(1, (cw + 3) / 4);
                int bh = Math.Max(1, (ch + 3) / 4);
                ConvertLevel(src, so + pos, dst, dof + pos, bw, bh);
                pos += bw * bh * 16;
                cw = Math.Max(1, cw / 2);
                ch = Math.Max(1, ch / 2);
            }
        }

        private static void ConvertLevel(byte[] src, int so, byte[] dst, int dof, int bw, int bh)
        {
            ParallelOptions po = new ParallelOptions();
            po.MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2));
            Parallel.For(0, bh, po, () => new Ctx(), (by, state, ctx) =>
            {
                for (int bx = 0; bx < bw; bx++)
                {
                    int p = (by * bw + bx) * 16;
                    DecodeDxt5(src, so + p, ctx);
                    EncodeEac(ctx, dst, dof + p);
                    EncodeEtc1(ctx, dst, dof + p + 8);
                }
                return ctx;
            }, ctx => { });
        }

        // ---------- Giải DXT5 ----------

        private static void DecodeDxt5(byte[] d, int p, Ctx c)
        {
            int a0 = d[p];
            int a1 = d[p + 1];
            long ab = 0;
            for (int i = 7; i >= 2; i--) ab = (ab << 8) | d[p + i];

            int[] at = c.At;
            at[0] = a0;
            at[1] = a1;
            if (a0 > a1)
            {
                for (int k = 1; k <= 6; k++) at[k + 1] = ((7 - k) * a0 + k * a1) / 7;
            }
            else
            {
                for (int k = 1; k <= 4; k++) at[k + 1] = ((5 - k) * a0 + k * a1) / 5;
                at[6] = 0;
                at[7] = 255;
            }

            int c0 = d[p + 8] | (d[p + 9] << 8);
            int c1 = d[p + 10] | (d[p + 11] << 8);
            uint cb = (uint)(d[p + 12] | (d[p + 13] << 8) | (d[p + 14] << 16) | (d[p + 15] << 24));

            int r0 = ((c0 >> 11) & 31) * 255 / 31, g0 = ((c0 >> 5) & 63) * 255 / 63, b0 = (c0 & 31) * 255 / 31;
            int r1 = ((c1 >> 11) & 31) * 255 / 31, g1 = ((c1 >> 5) & 63) * 255 / 63, b1 = (c1 & 31) * 255 / 31;
            int[] col = c.Col;
            col[0] = r0; col[1] = g0; col[2] = b0;
            col[3] = r1; col[4] = g1; col[5] = b1;
            col[6] = (2 * r0 + r1) / 3; col[7] = (2 * g0 + g1) / 3; col[8] = (2 * b0 + b1) / 3;
            col[9] = (r0 + 2 * r1) / 3; col[10] = (g0 + 2 * g1) / 3; col[11] = (b0 + 2 * b1) / 3;

            for (int n = 0; n < 16; n++)
            {
                int px = n & 3;
                int py = n >> 2;
                int id = px * 4 + py; // ETC xếp điểm theo cột
                int ci = (int)((cb >> (2 * n)) & 3) * 3;
                c.Rgb[id * 3] = col[ci];
                c.Rgb[id * 3 + 1] = col[ci + 1];
                c.Rgb[id * 3 + 2] = col[ci + 2];
                c.Al[id] = at[(int)((ab >> (3 * n)) & 7)];
            }
        }

        // ---------- EAC (alpha) ----------

        private static void PackEac(byte[] o, int p, int baseV, int mul, int tab, ulong bits)
        {
            o[p] = (byte)baseV;
            o[p + 1] = (byte)((mul << 4) | tab);
            for (int i = 0; i < 6; i++) o[p + 2 + i] = (byte)(bits >> (8 * (5 - i)));
        }

        private static void EncodeEac(Ctx c, byte[] o, int p)
        {
            int[] al = c.Al;
            int mn = 255, mx = 0;
            for (int i = 0; i < 16; i++)
            {
                if (al[i] < mn) mn = al[i];
                if (al[i] > mx) mx = al[i];
            }
            if (mn == mx)
            {
                // Hằng số: base = alpha, bảng 13 có phần tử 0 ở chỉ số 4.
                PackEac(o, p, mn, 1, 13, 0x924924924924UL);
                return;
            }

            int rng = mx - mn;
            int mid = (mn + mx) / 2;
            int bestErr = int.MaxValue, bestMul = 1, bestTab = 0;
            ulong bestBits = 0;

            for (int tab = 0; tab < 16; tab++)
            {
                int t0 = tab * 8;
                int trng = EacTab[t0 + 7] - EacTab[t0];
                int mul = (int)(rng / (float)trng + 0.5f);
                if (mul < 1) mul = 1;
                if (mul > 15) mul = 15;

                int err = 0;
                ulong bits = 0;
                for (int i = 0; i < 16; i++)
                {
                    int a = al[i];
                    int be = int.MaxValue, bk = 0;
                    for (int k = 0; k < 8; k++)
                    {
                        int e = a - Clamp(mid + EacTab[t0 + k] * mul);
                        e *= e;
                        if (e < be) { be = e; bk = k; }
                    }
                    err += be;
                    if (err >= bestErr) break;
                    bits |= (ulong)bk << (45 - 3 * i);
                }
                if (err < bestErr)
                {
                    bestErr = err;
                    bestMul = mul;
                    bestTab = tab;
                    bestBits = bits;
                }
            }
            PackEac(o, p, mid, bestMul, bestTab, bestBits);
        }

        // ---------- ETC1 (màu) ----------

        private static int Quant4(float v)
        {
            int q = (int)(v / 17f + 0.5f);
            return q < 0 ? 0 : (q > 15 ? 15 : q);
        }

        private static int Quant5(float v)
        {
            int q = (int)(v * 31f / 255f + 0.5f);
            return q < 0 ? 0 : (q > 31 ? 31 : q);
        }

        private static int Ext4(int q)
        {
            return q * 17;
        }

        private static int Ext5(int q)
        {
            return (q << 3) | (q >> 2);
        }

        // Tìm bảng điều chỉnh tốt nhất cho 8 điểm với màu nền cho trước; ghi chỉ số vào mi[id]. Trả về sai số.
        private static int BestTable(Ctx c, int[] ids, int bR, int bG, int bB, out int table)
        {
            int[] rgb = c.Rgb;
            int bestE = int.MaxValue;
            table = 0;
            int[] tmp = c.Tmp;
            int[] tmpBest = c.TmpBest;

            for (int t = 0; t < 8; t++)
            {
                int m0 = Etc1Mod[t * 2];
                int m1 = Etc1Mod[t * 2 + 1];
                int e = 0;
                bool dead = false;
                for (int j = 0; j < 8; j++)
                {
                    int id = ids[j];
                    int r = rgb[id * 3], g = rgb[id * 3 + 1], b = rgb[id * 3 + 2];
                    int be = int.MaxValue, bm = 0;
                    for (int mi = 0; mi < 4; mi++)
                    {
                        int mod = mi == 0 ? m0 : (mi == 1 ? m1 : (mi == 2 ? -m0 : -m1));
                        int dr = r - Clamp(bR + mod);
                        int dg = g - Clamp(bG + mod);
                        int db = b - Clamp(bB + mod);
                        int ee = dr * dr + dg * dg + db * db;
                        if (ee < be) { be = ee; bm = mi; }
                    }
                    e += be;
                    tmp[j] = bm;
                    if (e >= bestE) { dead = true; break; }
                }
                if (dead) continue;
                bestE = e;
                table = t;
                for (int j = 0; j < 8; j++) tmpBest[j] = tmp[j];
            }
            if (bestE == int.MaxValue) bestE = int.MaxValue - 1;
            for (int j = 0; j < 8; j++) c.Mi[ids[j]] = tmpBest[j];
            return bestE;
        }

        private static void EncodeEtc1(Ctx c, byte[] o, int p)
        {
            int[] rgb = c.Rgb;

            // Khối một màu: chế độ individual, mọi điểm cùng một chỉ số.
            bool same = true;
            for (int i = 3; i < 48; i++)
            {
                if (rgb[i] != rgb[i % 3]) { same = false; break; }
            }
            if (same)
            {
                int qr = Quant4(rgb[0]), qg = Quant4(rgb[1]), qb = Quant4(rgb[2]);
                int bR = Ext4(qr), bG = Ext4(qg), bB = Ext4(qb);
                int bestE = int.MaxValue, bt = 0, bm = 0;
                for (int t = 0; t < 8; t++)
                {
                    for (int mi = 0; mi < 4; mi++)
                    {
                        int m0 = Etc1Mod[t * 2], m1 = Etc1Mod[t * 2 + 1];
                        int mod = mi == 0 ? m0 : (mi == 1 ? m1 : (mi == 2 ? -m0 : -m1));
                        int dr = rgb[0] - Clamp(bR + mod);
                        int dg = rgb[1] - Clamp(bG + mod);
                        int db = rgb[2] - Clamp(bB + mod);
                        int e = dr * dr + dg * dg + db * db;
                        if (e < bestE) { bestE = e; bt = t; bm = mi; }
                    }
                }
                o[p] = (byte)((qr << 4) | qr);
                o[p + 1] = (byte)((qg << 4) | qg);
                o[p + 2] = (byte)((qb << 4) | qb);
                o[p + 3] = (byte)((bt << 5) | (bt << 2)); // diff = 0, flip = 0
                uint v1 = 0;
                if ((bm & 2) != 0) v1 |= 0xFFFF0000u;
                if ((bm & 1) != 0) v1 |= 0x0000FFFFu;
                o[p + 4] = (byte)(v1 >> 24);
                o[p + 5] = (byte)(v1 >> 16);
                o[p + 6] = (byte)(v1 >> 8);
                o[p + 7] = (byte)v1;
                return;
            }

            int bestErr = int.MaxValue;
            for (int flip = 0; flip < 2; flip++)
            {
                int[] ids0 = SubIds[flip][0];
                int[] ids1 = SubIds[flip][1];

                float[] avg = c.Avg;
                for (int k = 0; k < 6; k++) avg[k] = 0f;
                for (int j = 0; j < 8; j++)
                {
                    int a = ids0[j] * 3, b = ids1[j] * 3;
                    for (int k = 0; k < 3; k++)
                    {
                        avg[k] += rgb[a + k];
                        avg[3 + k] += rgb[b + k];
                    }
                }
                for (int k = 0; k < 6; k++) avg[k] /= 8f;

                int[] q5 = c.Q5;
                for (int k = 0; k < 6; k++) q5[k] = Quant5(avg[k]);
                bool diffOk = true;
                for (int k = 0; k < 3; k++)
                {
                    int dd = q5[3 + k] - q5[k];
                    if (dd < -4 || dd > 3) diffOk = false;
                }

                int diff;
                int[] q = c.Q;
                int[] bs = c.Bs;
                if (diffOk)
                {
                    diff = 1;
                    for (int k = 0; k < 6; k++) { q[k] = q5[k]; bs[k] = Ext5(q[k]); }
                }
                else
                {
                    diff = 0;
                    for (int k = 0; k < 6; k++) { q[k] = Quant4(avg[k]); bs[k] = Ext4(q[k]); }
                }

                int t0, t1;
                int e0 = BestTable(c, ids0, bs[0], bs[1], bs[2], out t0);
                int e1 = BestTable(c, ids1, bs[3], bs[4], bs[5], out t1);
                long total = (long)e0 + e1;
                if (total >= bestErr) continue;
                bestErr = (int)total;

                byte[] b8 = c.Best;
                if (diff == 1)
                {
                    for (int k = 0; k < 3; k++) b8[k] = (byte)((q[k] << 3) | ((q[3 + k] - q[k]) & 7));
                }
                else
                {
                    for (int k = 0; k < 3; k++) b8[k] = (byte)((q[k] << 4) | q[3 + k]);
                }
                b8[3] = (byte)((t0 << 5) | (t1 << 2) | (diff << 1) | flip);
                uint v = 0;
                for (int id = 0; id < 16; id++)
                {
                    int m = c.Mi[id];
                    v |= (uint)((m >> 1) & 1) << (16 + id);
                    v |= (uint)(m & 1) << id;
                }
                b8[4] = (byte)(v >> 24);
                b8[5] = (byte)(v >> 16);
                b8[6] = (byte)(v >> 8);
                b8[7] = (byte)v;
            }

            for (int i = 0; i < 8; i++) o[p + i] = c.Best[i];
        }
    }
}
