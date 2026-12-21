using System;
using System.Collections.Generic;
using System.IO;

namespace MyQcbhMod
{
    // Tách kênh alpha của WebM (VP8/VP9 có alpha) thành 1 file WebM riêng.
    // Alpha nằm trong BlockAdditional (BlockAddID = 1) của từng khung; mỗi phần đó là 1 khung VP8/VP9 độc lập.
    // File kết quả: giữ Info/Tracks gốc, thay nội dung mỗi khung bằng khung alpha, có Cues để tua/lặp.
    internal static class WebmAlpha
    {
        private struct El
        {
            public uint Id;
            public int Start;
            public int Data;
            public int Size;
        }

        private sealed class Frame
        {
            public short Rel;
            public byte[] Pl;
        }

        private sealed class Clu
        {
            public long Tc;
            public List<Frame> Frames = new List<Frame>();
        }

        private static int Len(byte b)
        {
            for (int l = 1; l <= 8; l++)
                if ((b & (0x80 >> (l - 1))) != 0) return l;
            return 0;
        }

        private static bool Next(byte[] d, int o, int end, out El e)
        {
            e = new El();
            if (o >= end) return false;
            int l1 = Len(d[o]);
            if (l1 == 0 || l1 > 4 || o + l1 > end) return false;
            uint id = 0;
            for (int i = 0; i < l1; i++) id = (id << 8) | d[o + i];

            int p = o + l1;
            if (p >= end) return false;
            int l2 = Len(d[p]);
            if (l2 == 0 || p + l2 > end) return false;
            long v = d[p] & (0xFF >> l2);
            for (int i = 1; i < l2; i++) v = (v << 8) | d[p + i];
            int data = p + l2;
            long size = v;
            if (v == (1L << (7 * l2)) - 1) size = end - data;
            if (data + size > end) size = end - data;

            e.Id = id;
            e.Start = o;
            e.Data = data;
            e.Size = (int)size;
            return true;
        }

        private static long ReadUInt(byte[] d, int p, int s)
        {
            long v = 0;
            for (int i = 0; i < s && i < 8; i++) v = (v << 8) | d[p + i];
            return v;
        }

        // ---------- Ghi EBML ----------

        private static void WId(MemoryStream ms, uint id)
        {
            int n = id > 0xFFFFFF ? 4 : id > 0xFFFF ? 3 : id > 0xFF ? 2 : 1;
            for (int i = n - 1; i >= 0; i--) ms.WriteByte((byte)(id >> (8 * i)));
        }

        private static void WSize(MemoryStream ms, long v)
        {
            int l = 1;
            while (v >= (1L << (7 * l)) - 1) l++;
            ms.WriteByte((byte)((0x80 >> (l - 1)) | (int)(v >> (8 * (l - 1)))));
            for (int i = l - 2; i >= 0; i--) ms.WriteByte((byte)(v >> (8 * i)));
        }

        private static byte[] Elem(uint id, byte[] payload)
        {
            MemoryStream ms = new MemoryStream();
            WId(ms, id);
            WSize(ms, payload.Length);
            ms.Write(payload, 0, payload.Length);
            return ms.ToArray();
        }

        private static byte[] UIntMin(long v)
        {
            int n = 1;
            while (n < 8 && (v >> (8 * n)) != 0) n++;
            byte[] b = new byte[n];
            for (int i = 0; i < n; i++) b[i] = (byte)(v >> (8 * (n - 1 - i)));
            return b;
        }

        private static byte[] Elem4(uint id, uint v)
        {
            return Elem(id, new byte[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
        }

        private static byte[] Cat(params byte[][] parts)
        {
            MemoryStream ms = new MemoryStream();
            for (int i = 0; i < parts.Length; i++) ms.Write(parts[i], 0, parts[i].Length);
            return ms.ToArray();
        }

        // Đọc kích thước video (PixelWidth/PixelHeight) từ Tracks.
        public static bool GetSize(byte[] d, out int w, out int h)
        {
            w = 0;
            h = 0;
            El e;
            int o = 0;
            while (Next(d, o, d.Length, out e))
            {
                int next = e.Data + e.Size;
                if (e.Id == 0x18538067)
                {
                    El e2;
                    int o2 = e.Data;
                    while (Next(d, o2, next, out e2))
                    {
                        int n2 = e2.Data + e2.Size;
                        if (e2.Id == 0x1654AE6B)
                        {
                            El e3;
                            int o3 = e2.Data;
                            while (Next(d, o3, n2, out e3))
                            {
                                int n3 = e3.Data + e3.Size;
                                if (e3.Id == 0xAE)
                                {
                                    El e4;
                                    int o4 = e3.Data;
                                    while (Next(d, o4, n3, out e4))
                                    {
                                        int n4 = e4.Data + e4.Size;
                                        if (e4.Id == 0xE0)
                                        {
                                            El e5;
                                            int o5 = e4.Data;
                                            while (Next(d, o5, n4, out e5))
                                            {
                                                if (e5.Id == 0xB0) w = (int)ReadUInt(d, e5.Data, e5.Size);
                                                else if (e5.Id == 0xBA) h = (int)ReadUInt(d, e5.Data, e5.Size);
                                                o5 = e5.Data + e5.Size;
                                            }
                                            return w > 0 && h > 0;
                                        }
                                        o4 = n4;
                                    }
                                }
                                o3 = n3;
                            }
                        }
                        o2 = n2;
                    }
                }
                o = next;
            }
            return false;
        }

        // ---------- Tách alpha ----------

        // Trả về WebM chỉ chứa alpha, hoặc null nếu file không có alpha.
        public static byte[] ExtractAlpha(byte[] d)
        {
            byte[] ebmlRaw = null;
            byte[] info = new byte[0];
            byte[] tracks = new byte[0];
            List<Clu> clusters = new List<Clu>();

            El e;
            int o = 0;
            while (Next(d, o, d.Length, out e))
            {
                int next = e.Data + e.Size;
                if (e.Id == 0x1A45DFA3)
                {
                    ebmlRaw = Sub(d, e.Start, next);
                }
                else if (e.Id == 0x18538067)
                {
                    ParseSegment(d, e.Data, next, ref info, ref tracks, clusters);
                }
                o = next;
            }

            if (ebmlRaw == null || clusters.Count == 0) return null;

            // Dựng các cluster + vị trí
            List<byte[]> cbytes = new List<byte[]>();
            List<long> cpos = new List<long>();
            long off = 0;
            for (int i = 0; i < clusters.Count; i++)
            {
                Clu c = clusters[i];
                MemoryStream body = new MemoryStream();
                byte[] tcEl = Elem(0xE7, UIntMin(c.Tc));
                body.Write(tcEl, 0, tcEl.Length);
                for (int k = 0; k < c.Frames.Count; k++)
                {
                    Frame f = c.Frames[k];
                    bool key = (f.Pl[0] & 1) == 0;
                    MemoryStream blk = new MemoryStream();
                    blk.WriteByte(0x81);
                    blk.WriteByte((byte)((ushort)f.Rel >> 8));
                    blk.WriteByte((byte)f.Rel);
                    blk.WriteByte((byte)(key ? 0x80 : 0));
                    blk.Write(f.Pl, 0, f.Pl.Length);
                    byte[] sb = Elem(0xA3, blk.ToArray());
                    body.Write(sb, 0, sb.Length);
                }
                byte[] cb = Elem(0x1F43B675, body.ToArray());
                cbytes.Add(cb);
                cpos.Add(off);
                off += cb.Length;
            }

            // Cues đặt trước cluster (để tua được ngay); độ dài cố định nên tính 2 lượt.
            int cuesLen = BuildCues(clusters, cpos, 0).Length;
            long baseOff = info.Length + tracks.Length + cuesLen;
            byte[] cues = BuildCues(clusters, cpos, baseOff);

            MemoryStream seg = new MemoryStream();
            seg.Write(info, 0, info.Length);
            seg.Write(tracks, 0, tracks.Length);
            seg.Write(cues, 0, cues.Length);
            for (int i = 0; i < cbytes.Count; i++) seg.Write(cbytes[i], 0, cbytes[i].Length);
            byte[] segBytes = seg.ToArray();

            MemoryStream outp = new MemoryStream();
            outp.Write(ebmlRaw, 0, ebmlRaw.Length);
            WId(outp, 0x18538067);
            outp.WriteByte(0x01); // size 8 byte
            for (int i = 6; i >= 0; i--) outp.WriteByte((byte)((long)segBytes.Length >> (8 * i)));
            outp.Write(segBytes, 0, segBytes.Length);
            return outp.ToArray();
        }

        private static byte[] BuildCues(List<Clu> clusters, List<long> cpos, long baseOff)
        {
            MemoryStream pts = new MemoryStream();
            for (int i = 0; i < clusters.Count; i++)
            {
                Clu c = clusters[i];
                if ((c.Frames[0].Pl[0] & 1) != 0) continue; // chỉ lập chỉ mục cluster bắt đầu bằng keyframe
                byte[] pos = Cat(Elem(0xF7, new byte[] { 1 }), Elem4(0xF1, (uint)(baseOff + cpos[i])));
                byte[] pt = Elem(0xBB, Cat(Elem4(0xB3, (uint)c.Tc), Elem(0xB7, pos)));
                pts.Write(pt, 0, pt.Length);
            }
            return Elem(0x1C53BB6B, pts.ToArray());
        }

        private static byte[] Sub(byte[] d, int from, int to)
        {
            byte[] r = new byte[to - from];
            Buffer.BlockCopy(d, from, r, 0, r.Length);
            return r;
        }

        private static void ParseSegment(byte[] d, int start, int end, ref byte[] info, ref byte[] tracks, List<Clu> clusters)
        {
            El e;
            int o = start;
            while (Next(d, o, end, out e))
            {
                int next = e.Data + e.Size;
                if (e.Id == 0x1549A966) info = Sub(d, e.Start, next);
                else if (e.Id == 0x1654AE6B) tracks = Sub(d, e.Start, next);
                else if (e.Id == 0x1F43B675)
                {
                    Clu c = ParseCluster(d, e.Data, next);
                    if (c.Frames.Count > 0) clusters.Add(c);
                }
                o = next;
            }
        }

        private static Clu ParseCluster(byte[] d, int start, int end)
        {
            Clu c = new Clu();
            El e;
            int o = start;
            while (Next(d, o, end, out e))
            {
                int next = e.Data + e.Size;
                if (e.Id == 0xE7) c.Tc = ReadUInt(d, e.Data, e.Size);
                else if (e.Id == 0xA0) ParseGroup(d, e.Data, next, c);
                o = next;
            }
            return c;
        }

        private static void ParseGroup(byte[] d, int start, int end, Clu c)
        {
            int blkStart = -1;
            byte[] alpha = null;
            El e;
            int o = start;
            while (Next(d, o, end, out e))
            {
                int next = e.Data + e.Size;
                if (e.Id == 0xA1) blkStart = e.Data;
                else if (e.Id == 0x75A1) alpha = FindAlpha(d, e.Data, next);
                o = next;
            }

            if (blkStart < 0 || alpha == null || alpha.Length < 4) return;
            int l = Len(d[blkStart]);
            if (l == 0) return;
            short rel = (short)((d[blkStart + l] << 8) | d[blkStart + l + 1]);
            Frame f = new Frame();
            f.Rel = rel;
            f.Pl = alpha;
            c.Frames.Add(f);
        }

        // Tìm BlockMore có BlockAddID = 1 và lấy BlockAdditional.
        private static byte[] FindAlpha(byte[] d, int start, int end)
        {
            El e;
            int o = start;
            while (Next(d, o, end, out e))
            {
                int next = e.Data + e.Size;
                if (e.Id == 0xA6)
                {
                    long id = 1;
                    byte[] pl = null;
                    El e2;
                    int o2 = e.Data;
                    while (Next(d, o2, next, out e2))
                    {
                        int n2 = e2.Data + e2.Size;
                        if (e2.Id == 0xEE) id = ReadUInt(d, e2.Data, e2.Size);
                        else if (e2.Id == 0xA5) pl = Sub(d, e2.Data, n2);
                        o2 = n2;
                    }
                    if (id == 1 && pl != null) return pl;
                }
                o = next;
            }
            return null;
        }
    }
}
