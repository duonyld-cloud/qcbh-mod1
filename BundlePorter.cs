using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MyQcbhMod
{
    // Doi nen tang AssetBundle (Windows -> Android) khong can thu vien ngoai.
    // Gom: giai nen LZMA / LZ4, nen lai LZ4, doc/ghi UnityFS, sua truong target platform.
    internal static partial class BundlePorter
    {
        // File đánh dấu mod do MyQcbhMod cài vào ModExportData.
        public const string Marker = ".myqcbh_installed";
        private const int WinPlatform = 19;
        private const int WinPlatform32 = 5;
        private const int AndroidPlatform = 13;
        private const int ChunkSize = 131072;
        // false = ghi khong nen, 1 khoi (giong LuongG, da biet chay duoc). true = nen LZ4 cho nhe.
        private const bool UseLz4 = false;

        // ---------- Ham tien ich dinh dang big-endian ----------

        private static uint BE32(byte[] b, int o)
        {
            return ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3];
        }

        private static ulong BE64(byte[] b, int o)
        {
            return ((ulong)BE32(b, o) << 32) | BE32(b, o + 4);
        }

        private static ushort BE16(byte[] b, int o)
        {
            return (ushort)((b[o] << 8) | b[o + 1]);
        }

        private static void W16(MemoryStream ms, ushort v)
        {
            ms.WriteByte((byte)(v >> 8));
            ms.WriteByte((byte)v);
        }

        private static void W32(MemoryStream ms, uint v)
        {
            ms.WriteByte((byte)(v >> 24));
            ms.WriteByte((byte)(v >> 16));
            ms.WriteByte((byte)(v >> 8));
            ms.WriteByte((byte)v);
        }

        private static void W64(MemoryStream ms, ulong v)
        {
            W32(ms, (uint)(v >> 32));
            W32(ms, (uint)v);
        }

        private static void WStr(MemoryStream ms, string s)
        {
            byte[] raw = Encoding.UTF8.GetBytes(s);
            ms.Write(raw, 0, raw.Length);
            ms.WriteByte(0);
        }

        private static string CStr(byte[] d, ref int o)
        {
            int start = o;
            while (d[o] != 0) o++;
            string s = Encoding.UTF8.GetString(d, start, o - start);
            o++;
            return s;
        }

        private static byte[] Slice(byte[] d, int off, int len)
        {
            byte[] r = new byte[len];
            Buffer.BlockCopy(d, off, r, 0, len);
            return r;
        }

        // ---------- Cau truc bundle ----------

        private sealed class Blk
        {
            public uint U;
            public uint C;
            public ushort F;
        }

        private sealed class Node
        {
            public long Off;
            public long Size;
            public uint Flags;
            public string Name;
        }

        private sealed class Bundle
        {
            public uint Version;
            public string PlayerVer;
            public string UnityVer;
            public uint Flags;
            public List<Blk> Blocks = new List<Blk>();
            public List<Node> Nodes = new List<Node>();
            public byte[] Data;
        }

        private static byte[] Decomp(byte[] raw, int usize, int type)
        {
            if (type == 0) return raw;
            if (type == 1) return LzmaUnity.Decode(raw, usize);
            if (type == 2 || type == 3) return Lz4.Decompress(raw, usize);
            throw new Exception("kieu nen khong ho tro: " + type);
        }

        private static Bundle Read(byte[] d)
        {
            int o = 0;
            string sig = CStr(d, ref o);
            if (sig != "UnityFS") throw new Exception("khong phai UnityFS");

            Bundle bd = new Bundle();
            bd.Version = BE32(d, o); o += 4;
            bd.PlayerVer = CStr(d, ref o);
            bd.UnityVer = CStr(d, ref o);

            uint csz = BE32(d, o + 8);
            uint usz = BE32(d, o + 12);
            bd.Flags = BE32(d, o + 16);
            o += 20;
            if (bd.Version >= 7) o = (o + 15) & ~15;

            byte[] bi;
            int dpos;
            if ((bd.Flags & 0x80) != 0)
            {
                bi = Slice(d, d.Length - (int)csz, (int)csz);
                dpos = o;
            }
            else
            {
                bi = Slice(d, o, (int)csz);
                dpos = o + (int)csz;
            }
            if ((bd.Flags & 0x200) != 0) dpos = (dpos + 15) & ~15;

            byte[] b = Decomp(bi, (int)usz, (int)(bd.Flags & 0x3f));

            int p = 16;
            int nb = (int)BE32(b, p); p += 4;
            for (int i = 0; i < nb; i++)
            {
                Blk k = new Blk();
                k.U = BE32(b, p);
                k.C = BE32(b, p + 4);
                k.F = BE16(b, p + 8);
                p += 10;
                bd.Blocks.Add(k);
            }

            int nn = (int)BE32(b, p); p += 4;
            for (int i = 0; i < nn; i++)
            {
                Node n = new Node();
                n.Off = (long)BE64(b, p);
                n.Size = (long)BE64(b, p + 8);
                n.Flags = BE32(b, p + 16);
                p += 20;
                n.Name = CStr(b, ref p);
                bd.Nodes.Add(n);
            }

            long total = 0;
            for (int i = 0; i < bd.Blocks.Count; i++) total += bd.Blocks[i].U;
            byte[] data = new byte[total];
            long wp = 0;
            int q = dpos;
            for (int i = 0; i < bd.Blocks.Count; i++)
            {
                Blk k = bd.Blocks[i];
                byte[] raw = Slice(d, q, (int)k.C);
                q += (int)k.C;
                byte[] un = Decomp(raw, (int)k.U, k.F & 0x3f);
                Buffer.BlockCopy(un, 0, data, (int)wp, un.Length);
                wp += un.Length;
            }
            bd.Data = data;
            return bd;
        }

        private static byte[] Write(Bundle bd)
        {
            byte[] data = bd.Data;
            ushort streamedBit = (ushort)(bd.Blocks.Count > 0 ? (bd.Blocks[0].F & 0x40) : 0x40);

            List<byte[]> payload = new List<byte[]>();
            List<Blk> blks = new List<Blk>();

            if (!UseLz4)
            {
                Blk one = new Blk();
                one.U = (uint)data.Length;
                one.C = (uint)data.Length;
                one.F = streamedBit;
                blks.Add(one);
                payload.Add(data);
            }

            for (int pos = 0; UseLz4 && pos < data.Length; pos += ChunkSize)
            {
                int len = Math.Min(ChunkSize, data.Length - pos);
                byte[] chunk = Slice(data, pos, len);
                byte[] c = Lz4.Compress(chunk);
                Blk k = new Blk();
                k.U = (uint)len;
                if (c.Length < len)
                {
                    k.C = (uint)c.Length;
                    k.F = (ushort)(streamedBit | 2);
                    payload.Add(c);
                }
                else
                {
                    k.C = (uint)len;
                    k.F = streamedBit;
                    payload.Add(chunk);
                }
                blks.Add(k);
            }

            MemoryStream bi = new MemoryStream();
            for (int i = 0; i < 16; i++) bi.WriteByte(0);
            W32(bi, (uint)blks.Count);
            for (int i = 0; i < blks.Count; i++)
            {
                W32(bi, blks[i].U);
                W32(bi, blks[i].C);
                W16(bi, blks[i].F);
            }
            W32(bi, (uint)bd.Nodes.Count);
            for (int i = 0; i < bd.Nodes.Count; i++)
            {
                Node n = bd.Nodes[i];
                W64(bi, (ulong)n.Off);
                W64(bi, (ulong)n.Size);
                W32(bi, n.Flags);
                WStr(bi, n.Name);
            }
            byte[] biBytes = bi.ToArray();

            MemoryStream head = new MemoryStream();
            WStr(head, "UnityFS");
            W32(head, bd.Version);
            WStr(head, bd.PlayerVer);
            WStr(head, bd.UnityVer);
            int headLen = (int)head.Length + 20;
            int pos2 = headLen;
            if (bd.Version >= 7) pos2 = (pos2 + 15) & ~15;

            long payloadLen = 0;
            for (int i = 0; i < payload.Count; i++) payloadLen += payload[i].Length;
            long totalSize = pos2 + biBytes.Length + payloadLen;

            uint newFlags = bd.Flags & ~(uint)(0x3f | 0x80 | 0x200);

            MemoryStream outp = new MemoryStream();
            byte[] hb = head.ToArray();
            outp.Write(hb, 0, hb.Length);
            W64(outp, (ulong)totalSize);
            W32(outp, (uint)biBytes.Length);
            W32(outp, (uint)biBytes.Length);
            W32(outp, newFlags);
            while (outp.Length < pos2) outp.WriteByte(0);
            outp.Write(biBytes, 0, biBytes.Length);
            for (int i = 0; i < payload.Count; i++) outp.Write(payload[i], 0, payload[i].Length);
            return outp.ToArray();
        }

        // Doi truong target platform trong cac SerializedFile. Tra ve so tep da sua.
        private static int PatchPlatform(Bundle bd)
        {
            int patched = 0;
            for (int i = 0; i < bd.Nodes.Count; i++)
            {
                Node n = bd.Nodes[i];
                if ((n.Flags & 4) == 0) continue;

                int b0 = (int)n.Off;
                uint ver = BE32(bd.Data, b0 + 8);
                int p = b0 + 16;
                byte endian = 0;
                if (ver >= 9)
                {
                    endian = bd.Data[p];
                    p += 4;
                }
                if (ver >= 22) p += 28;
                while (bd.Data[p] != 0) p++;
                p++;

                int plat;
                if (endian == 0)
                    plat = bd.Data[p] | (bd.Data[p + 1] << 8) | (bd.Data[p + 2] << 16) | (bd.Data[p + 3] << 24);
                else
                    plat = (bd.Data[p] << 24) | (bd.Data[p + 1] << 16) | (bd.Data[p + 2] << 8) | bd.Data[p + 3];

                if (plat == WinPlatform || plat == WinPlatform32)
                {
                    if (endian == 0)
                    {
                        bd.Data[p] = (byte)AndroidPlatform;
                        bd.Data[p + 1] = 0;
                        bd.Data[p + 2] = 0;
                        bd.Data[p + 3] = 0;
                    }
                    else
                    {
                        bd.Data[p] = 0;
                        bd.Data[p + 1] = 0;
                        bd.Data[p + 2] = 0;
                        bd.Data[p + 3] = (byte)AndroidPlatform;
                    }
                    patched++;
                }
            }
            return patched;
        }

        private static bool IsBundle(string path)
        {
            try
            {
                using (FileStream fs = File.OpenRead(path))
                {
                    if (fs.Length < 8) return false;
                    byte[] m = new byte[7];
                    int got = fs.Read(m, 0, 7);
                    return got == 7 && m[0] == (byte)'U' && m[1] == (byte)'n' && m[2] == (byte)'i' &&
                           m[3] == (byte)'t' && m[4] == (byte)'y' && m[5] == (byte)'F' && m[6] == (byte)'S';
                }
            }
            catch
            {
                return false;
            }
        }

        // Tìm m_OriginalPath của VideoClip trong SerializedFile: chuỗi (độ dài int32 + UTF-8) kết thúc bằng ".webm".
        private static string FindWebmPath(byte[] data, long off, long size)
        {
            string best = null;
            long end = off + size;
            for (long i = off + 4; i + 5 <= end; i++)
            {
                if (data[i] != (byte)'.' || data[i + 1] != (byte)'w' || data[i + 2] != (byte)'e' ||
                    data[i + 3] != (byte)'b' || data[i + 4] != (byte)'m') continue;
                long e = i + 5;
                for (int len = 5; len <= 512 && e - len - 4 >= off; len++)
                {
                    long st = e - len;
                    int v = data[st - 4] | (data[st - 3] << 8) | (data[st - 2] << 16) | (data[st - 1] << 24);
                    if (v == len)
                    {
                        best = Encoding.UTF8.GetString(data, (int)st, len);
                        break;
                    }
                }
            }
            return best;
        }

        private static string Fnv(string s)
        {
            ulong h = 14695981039346656037UL;
            byte[] b = Encoding.UTF8.GetBytes(s);
            for (int i = 0; i < b.Length; i++)
            {
                h ^= b[i];
                h *= 1099511628211UL;
            }
            return h.ToString("x16");
        }

        // Tách alpha của các video WebM (.resource) trong bundle. Trả về số video đã tách.
        private static int SplitAlphaFromBundle(Bundle bd, string alphaDir, List<string> index)
        {
            int cnt = 0;
            for (int i = 0; i < bd.Nodes.Count; i++)
            {
                Node n = bd.Nodes[i];
                if (!n.Name.EndsWith(".resource", StringComparison.Ordinal) || n.Size < 64) continue;
                if (bd.Data[n.Off] != 0x1A || bd.Data[n.Off + 1] != 0x45 ||
                    bd.Data[n.Off + 2] != 0xDF || bd.Data[n.Off + 3] != 0xA3) continue;

                string path = null;
                for (int j = 0; j < bd.Nodes.Count && path == null; j++)
                {
                    if ((bd.Nodes[j].Flags & 4) != 0) path = FindWebmPath(bd.Data, bd.Nodes[j].Off, bd.Nodes[j].Size);
                }
                if (path == null) continue;

                byte[] alpha = WebmAlpha.ExtractAlpha(Slice(bd.Data, (int)n.Off, (int)n.Size));
                if (alpha == null) continue;

                Directory.CreateDirectory(alphaDir);
                string key = AlphaVideo.NormKey(path);
                string file = "a_" + Fnv(key) + ".webm";
                File.WriteAllBytes(Path.Combine(alphaDir, file), alpha);
                index.Add(key + "\t" + file);
                cnt++;
            }
            return cnt;
        }

        // Chep thu muc mod da port vao thu muc game doc (ModExportData/<ten mod>).
        public static string InstallMod(string src, string dst, Action<string> progress)
        {
            if (!Directory.Exists(src)) throw new Exception("Chưa port mod này");
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            Directory.CreateDirectory(dst);

            string[] files = Directory.GetFiles(src, "*", SearchOption.AllDirectories);
            for (int i = 0; i < files.Length; i++)
            {
                string rel = Path.GetRelativePath(src, files[i]);
                string t = Path.Combine(dst, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(t));
                File.Copy(files[i], t, true);
                if (progress != null && (i % 20 == 0)) progress("Đang cài " + (i + 1) + "/" + files.Length);
            }
            try { File.WriteAllText(Path.Combine(dst, Marker), "1"); } catch { }
            return "Đã cài " + files.Length + " file";
        }

        // Port ca thu muc mod. Bo qua thu muc Assets (ma nguon du an Unity, game khong can).
        public static string PortMod(string src, string dst, Action<string> progress)
        {
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            Directory.CreateDirectory(dst);

            string[] files = Directory.GetFiles(src, "*", SearchOption.AllDirectories);
            int total = files.Length;
            int done = 0, ported = 0, kept = 0, failed = 0, skipped = 0;
            string firstErr = "";
            int alphaCount = 0;
            int texCount = 0, texFail = 0;
            string modName = Path.GetFileName(dst.TrimEnd(Path.DirectorySeparatorChar));
            string alphaDir = string.IsNullOrEmpty(AlphaVideo.Root) ? "" : Path.Combine(AlphaVideo.Root, modName);
            List<string> alphaIndex = new List<string>();
            if (alphaDir.Length > 0 && Directory.Exists(alphaDir)) Directory.Delete(alphaDir, true);

            for (int i = 0; i < files.Length; i++)
            {
                string f = files[i];
                string rel = Path.GetRelativePath(src, f);
                done++;

                string firstPart = rel.Split(Path.DirectorySeparatorChar)[0];
                if (firstPart == "Assets" && rel.IndexOf(Path.DirectorySeparatorChar) > 0)
                {
                    skipped++;
                    continue;
                }

                if (progress != null) progress("Đang port " + done + "/" + total);

                string t = Path.Combine(dst, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(t));

                if (!IsBundle(f))
                {
                    File.Copy(f, t, true);
                    continue;
                }

                try
                {
                    byte[] d = File.ReadAllBytes(f);
                    Bundle bd = Read(d);
                    int n = PatchPlatform(bd);
                    if (AlphaVideo.Enabled && alphaDir.Length > 0)
                    {
                        try
                        {
                            alphaCount += SplitAlphaFromBundle(bd, alphaDir, alphaIndex);
                        }
                        catch (Exception aex)
                        {
                            if (firstErr.Length == 0) firstErr = "alpha: " + aex.Message;
                        }
                    }
                    if (n > 0)
                    {
                        if (ConvertDxt)
                        {
                            try
                            {
                                texCount += TranscodeTextures(bd, progress);
                            }
                            catch (Exception tex)
                            {
                                texFail++;
                                if (firstErr.Length == 0) firstErr = "ảnh: " + tex.Message;
                            }
                        }
                        File.WriteAllBytes(t, Write(bd));
                        ported++;
                    }
                    else
                    {
                        File.Copy(f, t, true);
                        kept++;
                    }
                }
                catch (Exception ex)
                {
                    File.Copy(f, t, true);
                    failed++;
                    if (firstErr.Length == 0) firstErr = ex.Message;
                }
            }

            if (alphaIndex.Count > 0)
                File.WriteAllLines(Path.Combine(alphaDir, "index.txt"), alphaIndex.ToArray(), new UTF8Encoding(false));

            string msg = "Xong: " + ported + " bundle sang Android";
            if (alphaCount > 0) msg += ", tách alpha " + alphaCount + " video";
            if (texCount > 0) msg += ", đổi " + texCount + " ảnh DXT5→ETC2";
            if (texFail > 0) msg += ", " + texFail + " bundle đổi ảnh lỗi (" + firstErr + ")";
            if (kept > 0) msg += ", " + kept + " giữ nguyên";
            if (failed > 0) msg += ", " + failed + " lỗi (" + firstErr + ")";
            return msg;
        }
    }

    // ---------- LZ4 ----------
    internal static class Lz4
    {
        public static byte[] Decompress(byte[] src, int usize)
        {
            byte[] dst = new byte[usize];
            int ip = 0, op = 0, n = src.Length;
            while (ip < n)
            {
                int tok = src[ip++];
                int lit = tok >> 4;
                if (lit == 15)
                {
                    int b;
                    do
                    {
                        b = src[ip++];
                        lit += b;
                    } while (b == 255);
                }
                Buffer.BlockCopy(src, ip, dst, op, lit);
                ip += lit;
                op += lit;
                if (ip >= n) break;

                int off = src[ip] | (src[ip + 1] << 8);
                ip += 2;
                int ml = tok & 15;
                if (ml == 15)
                {
                    int b;
                    do
                    {
                        b = src[ip++];
                        ml += b;
                    } while (b == 255);
                }
                ml += 4;
                int s = op - off;
                for (int k = 0; k < ml; k++) dst[op++] = dst[s++];
            }
            return dst;
        }

        private static uint ReadU32(byte[] b, int o)
        {
            return (uint)b[o] | ((uint)b[o + 1] << 8) | ((uint)b[o + 2] << 16) | ((uint)b[o + 3] << 24);
        }

        private static void WriteLen(byte[] dst, ref int op, int rest)
        {
            while (rest >= 255)
            {
                dst[op++] = 255;
                rest -= 255;
            }
            dst[op++] = (byte)rest;
        }

        public static byte[] Compress(byte[] src)
        {
            int n = src.Length;
            byte[] dst = new byte[n + n / 255 + 64];
            int op = 0, ip = 0, anchor = 0;

            if (n >= 13)
            {
                int[] table = new int[1 << 16];
                int mflimit = n - 12;
                int matchlimit = n - 5;
                while (ip < mflimit)
                {
                    uint seq = ReadU32(src, ip);
                    int h = (int)((seq * 2654435761u) >> 16);
                    int refPos = table[h] - 1;
                    table[h] = ip + 1;

                    if (refPos >= 0 && ip - refPos <= 65535 && ReadU32(src, refPos) == seq)
                    {
                        int mlen = 4;
                        while (ip + mlen < matchlimit && src[refPos + mlen] == src[ip + mlen]) mlen++;

                        int lit = ip - anchor;
                        int tokenPos = op++;
                        if (lit >= 15)
                        {
                            dst[tokenPos] = 0xF0;
                            WriteLen(dst, ref op, lit - 15);
                        }
                        else
                        {
                            dst[tokenPos] = (byte)(lit << 4);
                        }
                        Buffer.BlockCopy(src, anchor, dst, op, lit);
                        op += lit;

                        int offset = ip - refPos;
                        dst[op++] = (byte)offset;
                        dst[op++] = (byte)(offset >> 8);

                        int ml = mlen - 4;
                        if (ml >= 15)
                        {
                            dst[tokenPos] |= 0x0F;
                            WriteLen(dst, ref op, ml - 15);
                        }
                        else
                        {
                            dst[tokenPos] |= (byte)ml;
                        }

                        ip += mlen;
                        anchor = ip;
                    }
                    else
                    {
                        ip++;
                    }
                }
            }

            int last = n - anchor;
            int tp = op++;
            if (last >= 15)
            {
                dst[tp] = 0xF0;
                WriteLen(dst, ref op, last - 15);
            }
            else
            {
                dst[tp] = (byte)(last << 4);
            }
            Buffer.BlockCopy(src, anchor, dst, op, last);
            op += last;

            byte[] res = new byte[op];
            Buffer.BlockCopy(dst, 0, res, 0, op);
            return res;
        }
    }

    // ---------- LZMA (kieu Unity: 5 byte props, khong co truong kich thuoc) ----------
    internal static class LzmaUnity
    {
        private const int kNumPosBitsMax = 4;
        private const int kNumLenToPosStates = 4;
        private const int kNumAlignBits = 4;
        private const int kEndPosModelIndex = 14;
        private const int kNumFullDistances = 128;
        private const int kMatchMinLen = 2;

        private sealed class Rc
        {
            private readonly byte[] buf;
            private int pos;
            private uint range;
            private uint code;

            public Rc(byte[] b, int start)
            {
                buf = b;
                pos = start + 1;
                range = 0xFFFFFFFFu;
                code = 0;
                for (int i = 0; i < 4; i++) code = (code << 8) | Next();
            }

            private uint Next()
            {
                uint v = pos < buf.Length ? buf[pos] : 0u;
                pos++;
                return v;
            }

            private void Norm()
            {
                if (range < (1u << 24))
                {
                    range <<= 8;
                    code = (code << 8) | Next();
                }
            }

            public int Bit(ushort[] p, int i)
            {
                uint v = p[i];
                uint bound = (range >> 11) * v;
                int sym;
                if (code < bound)
                {
                    v += (2048u - v) >> 5;
                    range = bound;
                    sym = 0;
                }
                else
                {
                    v -= v >> 5;
                    code -= bound;
                    range -= bound;
                    sym = 1;
                }
                p[i] = (ushort)v;
                Norm();
                return sym;
            }

            public uint Direct(int n)
            {
                uint res = 0;
                do
                {
                    range >>= 1;
                    code -= range;
                    uint t = 0u - (code >> 31);
                    code += range & t;
                    Norm();
                    res = (res << 1) + t + 1;
                } while (--n > 0);
                return res;
            }
        }

        private static ushort[] NewProbs(int n)
        {
            ushort[] a = new ushort[n];
            for (int i = 0; i < n; i++) a[i] = 1024;
            return a;
        }

        private static int Tree(Rc rc, ushort[] p, int off, int bits)
        {
            int m = 1;
            for (int i = 0; i < bits; i++) m = (m << 1) + rc.Bit(p, off + m);
            return m - (1 << bits);
        }

        private static int TreeRev(Rc rc, ushort[] p, int off, int bits)
        {
            int m = 1;
            int sym = 0;
            for (int i = 0; i < bits; i++)
            {
                int bit = rc.Bit(p, off + m);
                m = (m << 1) + bit;
                sym |= bit << i;
            }
            return sym;
        }

        private sealed class LenDec
        {
            private readonly ushort[] choice = NewProbs(2);
            private readonly ushort[] low = NewProbs(16 << 3);
            private readonly ushort[] mid = NewProbs(16 << 3);
            private readonly ushort[] high = NewProbs(256);

            public int Decode(Rc rc, int posState)
            {
                if (rc.Bit(choice, 0) == 0) return Tree(rc, low, posState << 3, 3);
                if (rc.Bit(choice, 1) == 0) return 8 + Tree(rc, mid, posState << 3, 3);
                return 16 + Tree(rc, high, 0, 8);
            }
        }

        public static byte[] Decode(byte[] raw, int usize)
        {
            int props = raw[0];
            int lc = props % 9;
            props /= 9;
            int lp = props % 5;
            int pb = props / 5;

            Rc rc = new Rc(raw, 5);
            byte[] outb = new byte[usize];
            int op = 0;

            ushort[] lit = NewProbs(0x300 << (lc + lp));
            ushort[] isMatch = NewProbs(12 << kNumPosBitsMax);
            ushort[] isRep = NewProbs(12);
            ushort[] isRepG0 = NewProbs(12);
            ushort[] isRepG1 = NewProbs(12);
            ushort[] isRepG2 = NewProbs(12);
            ushort[] isRep0Long = NewProbs(12 << kNumPosBitsMax);
            ushort[] posSlot = NewProbs(kNumLenToPosStates << 6);
            ushort[] posDec = NewProbs(1 + kNumFullDistances - kEndPosModelIndex);
            ushort[] align = NewProbs(1 << kNumAlignBits);
            LenDec lenDec = new LenDec();
            LenDec repLen = new LenDec();

            uint rep0 = 0, rep1 = 0, rep2 = 0, rep3 = 0;
            int state = 0;

            while (op < usize)
            {
                int posState = op & ((1 << pb) - 1);

                if (rc.Bit(isMatch, (state << kNumPosBitsMax) + posState) == 0)
                {
                    int prev = op > 0 ? outb[op - 1] : 0;
                    int litState = ((op & ((1 << lp) - 1)) << lc) + (prev >> (8 - lc));
                    int baseIdx = 0x300 * litState;
                    int symbol = 1;
                    if (state >= 7)
                    {
                        int matchByte = outb[op - (int)rep0 - 1];
                        do
                        {
                            int matchBit = (matchByte >> 7) & 1;
                            matchByte <<= 1;
                            int bit = rc.Bit(lit, baseIdx + ((1 + matchBit) << 8) + symbol);
                            symbol = (symbol << 1) | bit;
                            if (matchBit != bit) break;
                        } while (symbol < 0x100);
                    }
                    while (symbol < 0x100) symbol = (symbol << 1) | rc.Bit(lit, baseIdx + symbol);
                    outb[op++] = (byte)(symbol - 0x100);
                    state = state < 4 ? 0 : (state < 10 ? state - 3 : state - 6);
                    continue;
                }

                int len;
                if (rc.Bit(isRep, state) != 0)
                {
                    if (op == 0) throw new Exception("LZMA: du lieu hong");
                    if (rc.Bit(isRepG0, state) == 0)
                    {
                        if (rc.Bit(isRep0Long, (state << kNumPosBitsMax) + posState) == 0)
                        {
                            state = state < 7 ? 9 : 11;
                            outb[op] = outb[op - (int)rep0 - 1];
                            op++;
                            continue;
                        }
                    }
                    else
                    {
                        uint dist;
                        if (rc.Bit(isRepG1, state) == 0)
                        {
                            dist = rep1;
                        }
                        else
                        {
                            if (rc.Bit(isRepG2, state) == 0)
                            {
                                dist = rep2;
                            }
                            else
                            {
                                dist = rep3;
                                rep3 = rep2;
                            }
                            rep2 = rep1;
                        }
                        rep1 = rep0;
                        rep0 = dist;
                    }
                    len = repLen.Decode(rc, posState);
                    state = state < 7 ? 8 : 11;
                }
                else
                {
                    rep3 = rep2;
                    rep2 = rep1;
                    rep1 = rep0;
                    len = lenDec.Decode(rc, posState);
                    state = state < 7 ? 7 : 10;

                    int lenState = len < kNumLenToPosStates - 1 ? len : kNumLenToPosStates - 1;
                    int slot = Tree(rc, posSlot, lenState << 6, 6);
                    uint dist;
                    if (slot < 4)
                    {
                        dist = (uint)slot;
                    }
                    else
                    {
                        int nd = (slot >> 1) - 1;
                        dist = (2u | (uint)(slot & 1)) << nd;
                        if (slot < kEndPosModelIndex)
                        {
                            int baseOff = (int)dist - slot;
                            dist += (uint)TreeRev(rc, posDec, baseOff, nd);
                        }
                        else
                        {
                            dist += rc.Direct(nd - kNumAlignBits) << kNumAlignBits;
                            dist += (uint)TreeRev(rc, align, 0, kNumAlignBits);
                        }
                    }
                    rep0 = dist;
                    if (rep0 == 0xFFFFFFFFu) break;
                }

                len += kMatchMinLen;
                if (len > usize - op) len = usize - op;
                int srcPos = op - (int)rep0 - 1;
                if (srcPos < 0) throw new Exception("LZMA: khoang cach sai");
                for (int k = 0; k < len; k++) outb[op++] = outb[srcPos++];
            }
            return outb;
        }
    }
}
