using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Il2CppInterop.Runtime.InteropTypes;

namespace MyQcbhMod
{
    // Bước đầu của NPC Studio: quan sát game tạo chân dung NPC (PortraitModel.Create*)
    // và ghi lại NPC được nhận biết bằng thông tin gì (id, tên...). Chưa thay đổi gì trong game.
    internal static class NpcObserver
    {
        private static Action<string> log;
        private static readonly HashSet<string> seen = new HashSet<string>();
        private static int logged;
        private const int MaxLogs = 60;

        public static string Status = "chưa gắn";

        public static void Install(HarmonyLib.Harmony h, Action<string> logger)
        {
            log = logger;
            try
            {
                Type pm = RuntimeFixes.FindType("Il2Cpp.PortraitModel");
                if (pm == null)
                {
                    Status = "không thấy PortraitModel";
                    Log("Quan sát NPC: không thấy Il2Cpp.PortraitModel");
                    return;
                }

                MethodInfo post = typeof(NpcObserver).GetMethod("PostCreate", BindingFlags.Static | BindingFlags.NonPublic);
                int n = 0;
                foreach (MethodInfo m in pm.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    string name = m.Name;
                    if (name == "CreateTexture" || name == "CreateModel" ||
                        name == "CreateTextureInModelData" || name == "CreateHumanTexture")
                    {
                        try
                        {
                            h.Patch(m, null, new HarmonyLib.HarmonyMethod(post));
                            n++;
                        }
                        catch (Exception ex)
                        {
                            Log("Quan sát NPC: không gắn được " + name + ": " + ex.Message);
                        }
                    }
                }
                Status = "OK (" + n + " hàm)";
                Log("Quan sát NPC: đã gắn " + n + " hàm PortraitModel.Create*");
            }
            catch (Exception ex)
            {
                Status = "lỗi";
                Log("Quan sát NPC lỗi: " + ex.Message);
            }
        }

        private static void Log(string s)
        {
            if (log != null) log(s);
        }

        private static void PostCreate(object[] __args, MethodBase __originalMethod)
        {
            try
            {
                if (logged >= MaxLogs || __args == null) return;

                StringBuilder sb = new StringBuilder();
                sb.Append(__originalMethod.Name).Append(": ");
                for (int i = 0; i < __args.Length; i++)
                {
                    object a = __args[i];
                    if (a == null) continue;
                    string s = a as string;
                    if (s != null)
                    {
                        sb.Append("[str]").Append(s).Append(' ');
                        continue;
                    }
                    Il2CppObjectBase o = a as Il2CppObjectBase;
                    if (o != null)
                    {
                        string tn = a.GetType().Name;
                        if (tn.IndexOf("WorldUnit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            tn.IndexOf("PortraitModelData", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            sb.Append('{').Append(tn).Append(": ").Append(Props(a, 0)).Append("} ");
                        }
                    }
                }

                string line = sb.ToString();
                if (seen.Add(line))
                {
                    logged++;
                    Log("[NPC] " + line);
                }
            }
            catch (Exception ex)
            {
                if (logged < MaxLogs)
                {
                    logged++;
                    Log("[NPC] lỗi đọc: " + ex.Message);
                }
            }
        }

        private static bool Simple(Type t)
        {
            return t == typeof(string) || t == typeof(int) || t == typeof(long) || t == typeof(ulong) ||
                   t == typeof(uint) || t == typeof(short) || t == typeof(bool) || t == typeof(float) ||
                   t == typeof(double) || t.IsEnum;
        }

        // Kiểu đối tượng nên đọc sâu hơn (dữ liệu đơn vị/NPC).
        private static bool Deep(Type t)
        {
            string n = t.Name;
            return n.IndexOf("WorldUnit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("UnitInfo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("UnitProp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("InitProperty", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("DynData", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("ModelData", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Đọc các thuộc tính đơn giản (chuỗi, số, bool, enum); đi sâu tối đa 3 lớp vào dữ liệu đơn vị.
        private static string Props(object o, int depth)
        {
            StringBuilder sb = new StringBuilder();
            int count = 0;
            foreach (PropertyInfo p in o.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (count >= 40) break;
                Type t = p.PropertyType;
                if (p.GetIndexParameters().Length > 0) continue;
                try
                {
                    if (Simple(t))
                    {
                        object v = p.GetValue(o, null);
                        sb.Append(p.Name).Append('=').Append(v).Append(' ');
                        count++;
                    }
                    else if (depth < 3 && Deep(t))
                    {
                        object child = p.GetValue(o, null);
                        if (child != null)
                        {
                            sb.Append(p.Name).Append("{").Append(Props(child, depth + 1)).Append("} ");
                            count++;
                        }
                    }
                }
                catch { }
            }
            return sb.ToString().TrimEnd();
        }
    }
}
