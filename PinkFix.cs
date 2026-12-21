using System;
using System.Collections.Generic;
using System.Reflection;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace MyQcbhMod
{
    // Sửa nền hồng của chân dung: ngay sau khi game tạo PortraitModel, quét các Renderer trong cảnh chân dung
    // (PortraitModel.root) trong vài giây và đổi shader lỗi (hồng) sang shader thay thế có sẵn.
    // Bổ sung cho RuntimeFixes (chỉ bắt được material nạp trực tiếp từ AssetBundle).
    internal static class PinkFix
    {
        private sealed class Job
        {
            public object Model;
            public float Until;
        }

        public static string Status = "chưa gắn";
        public static int Scans;

        private static Action<string> log;
        private static readonly List<Job> jobs = new List<Job>();
        private static float nextTick;
        private const float Window = 8f;   // thời gian theo dõi mỗi chân dung (giây), vì chân dung có thể tải chậm

        public static void Install(HarmonyLib.Harmony h, Action<string> logger)
        {
            log = logger;
            try
            {
                Type pm = RuntimeFixes.FindType("Il2Cpp.PortraitModel");
                if (pm == null)
                {
                    Status = "không thấy PortraitModel";
                    return;
                }
                MethodInfo post = typeof(PinkFix).GetMethod("PostCreate", BindingFlags.Static | BindingFlags.NonPublic);
                int n = 0;
                foreach (MethodInfo m in pm.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    if (!m.Name.StartsWith("Create", StringComparison.Ordinal)) continue;
                    if (m.ReturnType.Name != "PortraitModel") continue;
                    try
                    {
                        h.Patch(m, null, new HarmonyLib.HarmonyMethod(post));
                        n++;
                    }
                    catch (Exception ex)
                    {
                        Log("Sửa hồng chân dung: không gắn được " + m.Name + ": " + ex.Message);
                    }
                }
                Status = "OK (" + n + " hàm)";
                Log("Sửa hồng chân dung: đã gắn " + n + " hàm PortraitModel.Create*");
            }
            catch (Exception ex)
            {
                Status = "lỗi";
                Log("Sửa hồng chân dung lỗi: " + ex.Message);
            }
        }

        private static void Log(string s)
        {
            if (log != null) log(s);
        }

        // Sau mỗi lần game tạo chân dung: theo dõi PortraitModel vừa tạo.
        private static void PostCreate(object __result)
        {
            if (!RuntimeFixes.FixPink || __result == null) return;
            Job j = new Job();
            j.Model = __result;
            j.Until = Time.realtimeSinceStartup + Window;
            jobs.Add(j);
            if (jobs.Count > 40) jobs.RemoveRange(0, 10);
        }

        private static object Get(object o, string name)
        {
            if (o == null) return null;
            try
            {
                PropertyInfo p = o.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                return p == null ? null : p.GetValue(o, null);
            }
            catch { return null; }
        }

        // Gọi mỗi frame từ OnUpdate.
        public static void Tick()
        {
            if (jobs.Count == 0) return;
            float now = Time.realtimeSinceStartup;
            if (now < nextTick) return;
            nextTick = now + 0.2f;

            int before = RuntimeFixes.FixedCount;
            for (int i = jobs.Count - 1; i >= 0; i--)
            {
                Job j = jobs[i];
                if (now > j.Until || !RuntimeFixes.FixPink)
                {
                    jobs.RemoveAt(i);
                    continue;
                }
                try
                {
                    GameObject root = Get(j.Model, "root") as GameObject;
                    if (root == null) continue;   // chưa tạo xong (bất đồng bộ): đợi lượt sau
                    Scans++;
                    var rs = root.GetComponentsInChildren<Renderer>(true);
                    for (int k = 0; k < rs.Length; k++)
                    {
                        Renderer r = rs[k];
                        if (r == null) continue;
                        var mats = r.sharedMaterials;
                        if (mats == null) continue;
                        for (int m = 0; m < mats.Length; m++)
                        {
                            Material mat = mats[m];
                            if (mat == null) continue;
                            int fb = RuntimeFixes.FixedCount;
                            RuntimeFixes.FixMaterial(mat);
                            if (RuntimeFixes.FixedCount != fb)
                            {
                                string par = r.transform.parent != null ? r.transform.parent.name : "";
                                Log("   ở đối tượng: " + r.gameObject.name + " (cha: " + par + ", " + r.GetType().Name + ")");
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    jobs.RemoveAt(i);
                    Log("Sửa hồng chân dung: lỗi quét: " + ex.Message);
                }
            }
            int fixedNow = RuntimeFixes.FixedCount - before;
            if (fixedNow > 0) Log("Sửa hồng chân dung: đã đổi shader cho " + fixedNow + " material");
        }
    }
}
