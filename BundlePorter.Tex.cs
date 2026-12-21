using System;
using System.Collections.Generic;
using System.Text;

namespace MyQcbhMod
{
    // Đổi ảnh DXT5 trong bundle (Windows) sang ETC2 RGBA8 lúc port, xem TexCodec.cs.
    // Không đổi kích thước bundle: chỉ ghi đè dữ liệu .resS tại chỗ và sửa m_TextureFormat (12 -> 47).
    internal static partial class BundlePorter
    {
        // Bật/tắt trong tab Cài đặt (lưu trong MyQcbhMod.cfg, khóa convertDxt).
        public static bool ConvertDxt = true;

        private const int FmtDxt5 = 12;
        private const int FmtEtc2Rgba8 = 47;
        private static readonly byte[] ArchiveTag = Encoding.ASCII.GetBytes("archive:/");

        private static int I32(byte[] d, long o)
        {
            return d[o] | (d[o + 1] << 8) | (d[o + 2] << 16) | (d[o + 3] << 24);
        }

        // Số byte của ảnh DXT5 gồm cả chuỗi mip.
        private static long Dxt5Bytes(int w, int h, int mips)
        {
            long t = 0;
            for (int i = 0; i < mips; i++)
            {
                t += (long)Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * 16;
                w = Math.Max(1, w / 2);
                h = Math.Max(1, h / 2);
            }
            return t;
        }

        private static long FindTag(byte[] d, long from, long to)
        {
            for (long i = from; i + ArchiveTag.Length <= to; i++)
            {
                int k = 0;
                while (k < ArchiveTag.Length && d[i + k] == ArchiveTag[k]) k++;
                if (k == ArchiveTag.Length) return i;
            }
            return -1;
        }

        // Quét các SerializedFile trong bundle, tìm Texture2D DXT5 có dữ liệu nằm ở file .resS, đổi sang ETC2.
        // Trả về số ảnh đã đổi. Mỗi ảnh được đổi trọn vẹn (dữ liệu + định dạng) hoặc không đổi gì.
        private static int TranscodeTextures(Bundle bd, Action<string> progress)
        {
            int count = 0;
            HashSet<long> done = new HashSet<long>();

            for (int ni = 0; ni < bd.Nodes.Count; ni++)
            {
                Node sf = bd.Nodes[ni];
                if ((sf.Flags & 4) == 0) continue;
                long s0 = sf.Off;
                long s1 = sf.Off + sf.Size;

                for (long pos = s0; pos + 24 <= s1; pos += 4)
                {
                    int w = I32(bd.Data, pos);
                    if (w < 4 || w > 8192) continue;
                    int h = I32(bd.Data, pos + 4);
                    if (h < 4 || h > 8192) continue;
                    int cs = I32(bd.Data, pos + 8);
                    int x = I32(bd.Data, pos + 12);
                    long fo;
                    if (x == 0 && I32(bd.Data, pos + 16) == FmtDxt5) fo = pos + 16;   // có m_MipsStripped (Unity 2020.2+)
                    else if (x == FmtDxt5) fo = pos + 12;                              // bản cũ hơn
                    else continue;
                    int mc = I32(bd.Data, fo + 4);
                    if (mc < 1 || mc > 16) continue;
                    if (cs != Dxt5Bytes(w, h, mc)) continue;

                    // StreamData: offset(u64) + size(u32) + đường dẫn "archive:/CAB-xxx/CAB-xxx.resS"
                    long q = FindTag(bd.Data, fo + 8, Math.Min(s1, fo + 8 + 400));
                    if (q < 0) continue;                       // dữ liệu nằm trong file (inline): chưa hỗ trợ
                    int plen = I32(bd.Data, q - 4);
                    if (plen < 9 || plen > 300 || q + plen > s1) continue;
                    long off = (long)(uint)I32(bd.Data, q - 16) | ((long)(uint)I32(bd.Data, q - 12) << 32);
                    int size = I32(bd.Data, q - 8);
                    if (size != cs || off < 0) continue;

                    string path = Encoding.UTF8.GetString(bd.Data, (int)q, plen);
                    string name = path.Substring(path.LastIndexOf('/') + 1);
                    int rn = -1;
                    for (int j = 0; j < bd.Nodes.Count; j++)
                    {
                        if ((bd.Nodes[j].Flags & 4) == 0 && bd.Nodes[j].Name == name) { rn = j; break; }
                    }
                    if (rn < 0) continue;
                    Node res = bd.Nodes[rn];
                    if (off + size > res.Size) continue;

                    long start = res.Off + off;
                    long key = ((long)rn << 40) ^ off;
                    if (done.Add(key))
                    {
                        byte[] tmp = new byte[size];
                        TexCodec.Dxt5ToEtc2Rgba8(bd.Data, (int)start, tmp, 0, w, h, mc);
                        Buffer.BlockCopy(tmp, 0, bd.Data, (int)start, size);
                    }
                    bd.Data[fo] = (byte)FmtEtc2Rgba8;
                    bd.Data[fo + 1] = 0;
                    bd.Data[fo + 2] = 0;
                    bd.Data[fo + 3] = 0;

                    count++;
                    if (progress != null && (count % 4 == 1)) progress("Đổi ảnh DXT5→ETC2: " + count);
                }
            }
            return count;
        }
    }
}
