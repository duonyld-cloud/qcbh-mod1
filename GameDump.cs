using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;

namespace MyQcbhMod
{
    // Xuất danh sách lớp/hàm của game (liên quan NPC, chân dung, hội thoại...) ra file văn bản
    // để biết cách game quản lý NPC trước khi làm NPC Studio. Chỉ đọc metadata, không gọi vào game.
    internal static class GameDump
    {
        public static volatile bool Running;
        public static string Status = "";

        // Từ khóa cho phần chi tiết (có cả trường và hàm)
        private static readonly string[] Strong =
        {
            "npc", "portrait", "drama", "avatar", "roledress", "rolemodel", "humanmodel", "modelhuman",
            "worldunitbase", "worldunitdata", "worldunitmgr", "unitctrlhuman", "unitctrlbase",
            "dataunit", "unitinfodata", "unitproperty", "battlemodelhuman", "initpropertydata",
            "cutout", "headmask", "spritecut"
        };

        // Từ khóa cho phần chỉ liệt kê tên lớp
        private static readonly string[] Weak =
        {
            "role", "human", "world", "save", "story", "unit", "mod", "dress", "video", "spine", "live2d"
        };

        private const int DetailCap = 3000 * 1024;
        private const int NamesCap = 600 * 1024;

        private static bool Has(string name, string[] keys)
        {
            string n = name.ToLowerInvariant();
            for (int i = 0; i < keys.Length; i++)
                if (n.Contains(keys[i])) return true;
            return false;
        }

        private static string T(Type t)
        {
            try { return t.Name; }
            catch { return "?"; }
        }

        private static Type[] SafeTypes(Assembly a)
        {
            try
            {
                return a.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                List<Type> ok = new List<Type>();
                for (int i = 0; i < ex.Types.Length; i++)
                    if (ex.Types[i] != null) ok.Add(ex.Types[i]);
                return ok.ToArray();
            }
            catch
            {
                return new Type[0];
            }
        }

        private static void Describe(StringBuilder sb, Type t)
        {
            string bt = "";
            try { if (t.BaseType != null) bt = " : " + t.BaseType.Name; } catch { }
            sb.Append(t.FullName).Append(bt).Append('\n');

            BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                             BindingFlags.Static | BindingFlags.DeclaredOnly;
            try
            {
                foreach (PropertyInfo p in t.GetProperties(f))
                {
                    if (p.Name.StartsWith("NativeFieldInfoPtr_", StringComparison.Ordinal)) continue;
                    sb.Append("  P ").Append(p.Name).Append(" : ").Append(T(p.PropertyType)).Append('\n');
                }
            }
            catch { }
            try
            {
                foreach (FieldInfo fi in t.GetFields(f))
                {
                    if (fi.Name.StartsWith("NativeFieldInfoPtr_", StringComparison.Ordinal)) continue;
                    sb.Append("  F ").Append(fi.Name).Append(" : ").Append(T(fi.FieldType)).Append('\n');
                }
            }
            catch { }
            try
            {
                foreach (MethodInfo m in t.GetMethods(f))
                {
                    string n = m.Name;
                    if (n.StartsWith("get_", StringComparison.Ordinal) || n.StartsWith("set_", StringComparison.Ordinal)) continue;
                    if (n.StartsWith("NativeMethodInfoPtr_", StringComparison.Ordinal)) continue;
                    sb.Append("  M ").Append(T(m.ReturnType)).Append(' ').Append(n).Append('(');
                    try
                    {
                        ParameterInfo[] ps = m.GetParameters();
                        for (int i = 0; i < ps.Length; i++)
                        {
                            if (i > 0) sb.Append(", ");
                            sb.Append(T(ps[i].ParameterType)).Append(' ').Append(ps[i].Name);
                        }
                    }
                    catch { }
                    sb.Append(")\n");
                }
            }
            catch { }
        }

        public static string Run(string outPath)
        {
            if (Running) return "Đang xuất, vui lòng đợi";
            Running = true;
            try
            {
                StringBuilder head = new StringBuilder();
                StringBuilder detail = new StringBuilder();
                StringBuilder names = new StringBuilder();
                head.Append("MyQcbhMod dump ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append('\n');

                Assembly[] all = AppDomain.CurrentDomain.GetAssemblies();
                List<Assembly> game = new List<Assembly>();
                for (int i = 0; i < all.Length; i++)
                {
                    string n = "";
                    try { n = all[i].GetName().Name; } catch { }
                    if (n.StartsWith("Assembly-CSharp", StringComparison.Ordinal)) game.Add(all[i]);
                }

                head.Append("Assembly đã nạp: ").Append(all.Length).Append('\n');
                head.Append("Assembly game: ");
                for (int i = 0; i < game.Count; i++) head.Append(game[i].GetName().Name).Append("; ");
                head.Append('\n');

                if (game.Count == 0)
                {
                    head.Append("KHÔNG thấy Assembly-CSharp. Danh sách assembly:\n");
                    for (int i = 0; i < all.Length && i < 120; i++)
                    {
                        try { head.Append("  ").Append(all[i].GetName().Name).Append('\n'); } catch { }
                    }
                }

                int typeCount = 0, detailTypes = 0;
                for (int g = 0; g < game.Count; g++)
                {
                    Type[] types = SafeTypes(game[g]);
                    typeCount += types.Length;
                    for (int i = 0; i < types.Length; i++)
                    {
                        Type t = types[i];
                        string full;
                        try { full = t.FullName ?? t.Name; }
                        catch { continue; }

                        if (Has(full, Strong))
                        {
                            if (detail.Length < DetailCap)
                            {
                                Describe(detail, t);
                                detailTypes++;
                            }
                        }
                        else if (Has(full, Weak))
                        {
                            if (names.Length < NamesCap) names.Append(full).Append('\n');
                        }
                    }
                }

                head.Append("Tổng số lớp game: ").Append(typeCount).Append('\n');
                head.Append("Lớp chi tiết: ").Append(detailTypes).Append('\n');

                StringBuilder outp = new StringBuilder();
                outp.Append(head);
                outp.Append("\n===== CHI TIẾT (npc/portrait/drama/avatar...) =====\n");
                outp.Append(detail);
                outp.Append("\n===== TÊN LỚP LIÊN QUAN KHÁC =====\n");
                outp.Append(names);

                File.WriteAllText(outPath, outp.ToString(), new UTF8Encoding(false));
                long kb = new FileInfo(outPath).Length / 1024;
                Status = "Đã xuất " + detailTypes + " lớp chi tiết (" + kb + " KB)";
                return Status;
            }
            catch (Exception ex)
            {
                Status = "Lỗi xuất: " + ex.Message;
                return Status;
            }
            finally
            {
                Running = false;
            }
        }
    }
}
