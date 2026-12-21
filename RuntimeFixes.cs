using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace MyQcbhMod
{
    // Vá lúc game nạp asset (không đụng vào file mod):
    //  - Giảm cỡ ảnh quá lớn để đỡ tràn RAM.
    //  - Material mất shader (hồng) -> gán shader thay thế có sẵn trong game.
    // Tìm AssetBundle bằng reflection vì libs/ không có UnityEngine.AssetBundleModule.dll.
    internal static class RuntimeFixes
    {
        // 0 = giữ ảnh gốc
        public static int DownscaleMax = 1024;
        public static bool FixPink = true;
        // true = chỉ giảm ảnh của bundle nạp từ ModExportData, không đụng ảnh gốc của game
        public static bool OnlyMod = true;

        private static readonly Dictionary<IntPtr, bool> bundleIsMod = new Dictionary<IntPtr, bool>();

        public static string HookStatus = "chưa gắn";
        public static string BundleHookStatus = "chưa gắn";
        public static int DownscaledCount;
        public static int FixedCount;

        private static Action<string> log;
        private static readonly HashSet<int> done = new HashSet<int>();
        private static float nextClean;

        public static void Install(HarmonyLib.Harmony h, Action<string> logger)
        {
            log = logger;
            try
            {
                Type ab = FindType("UnityEngine.AssetBundle");
                if (ab == null)
                {
                    HookStatus = "lỗi: không thấy AssetBundle";
                    Log("Không thấy UnityEngine.AssetBundle, bỏ qua vá lúc nạp");
                    return;
                }

                MethodInfo target = null;
                foreach (MethodInfo m in ab.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (m.Name == "LoadAsset_Internal" && m.GetParameters().Length == 2)
                    {
                        target = m;
                        break;
                    }
                }
                if (target == null)
                {
                    HookStatus = "lỗi: không thấy LoadAsset_Internal";
                    Log("Không thấy AssetBundle.LoadAsset_Internal, bỏ qua vá lúc nạp");
                    return;
                }

                MethodInfo post = typeof(RuntimeFixes).GetMethod("PostAsset", BindingFlags.Static | BindingFlags.NonPublic);
                h.Patch(target, null, new HarmonyMethod(post));
                HookStatus = "OK";

                // Ghi nhớ bundle nào được nạp từ ModExportData.
                MethodInfo postB = typeof(RuntimeFixes).GetMethod("PostBundle", BindingFlags.Static | BindingFlags.NonPublic);
                int hooked = 0;
                foreach (MethodInfo m in ab.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                {
                    if (m.Name != "LoadFromFile" && m.Name != "LoadFromFile_Internal") continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length == 0 || ps[0].ParameterType != typeof(string)) continue;
                    try
                    {
                        h.Patch(m, null, new HarmonyMethod(postB));
                        hooked++;
                    }
                    catch (Exception ex)
                    {
                        Log("Không gắn được " + m.Name + ": " + ex.Message);
                    }
                }
                BundleHookStatus = hooked > 0 ? "OK (" + hooked + ")" : "lỗi";
                if (hooked == 0) Log("Không gắn được LoadFromFile: giảm ảnh 'chỉ mod' sẽ không hoạt động");
                Log("Đã gắn vá lúc nạp asset (giảm ảnh + sửa hồng)");
            }
            catch (Exception ex)
            {
                HookStatus = "lỗi: " + ex.Message;
                Log("Lỗi gắn vá: " + ex.Message);
            }
        }

        internal static Type FindType(string name)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    Type t = a.GetType(name, false);
                    if (t != null) return t;
                }
                catch { }
            }
            return null;
        }

        private static void Log(string s)
        {
            if (log != null) log(s);
        }

        // Postfix của AssetBundle.LoadFromFile: lưu bundle này có thuộc mod hay không.
        private static void PostBundle(object __result, string __0)
        {
            try
            {
                Il2CppObjectBase b = __result as Il2CppObjectBase;
                if (b == null || b.Pointer == IntPtr.Zero || __0 == null) return;
                bool mod = __0.Replace('\\', '/').IndexOf("/ModExportData/", StringComparison.OrdinalIgnoreCase) >= 0;
                bundleIsMod[b.Pointer] = mod;
            }
            catch { }
        }

        private static bool FromMod(object bundle)
        {
            if (!OnlyMod) return true;
            Il2CppObjectBase b = bundle as Il2CppObjectBase;
            bool mod;
            return b != null && bundleIsMod.TryGetValue(b.Pointer, out mod) && mod;
        }

        // Postfix của AssetBundle.LoadAsset_Internal.
        private static void PostAsset(object __instance, ref UnityEngine.Object __result)
        {
            try
            {
                if (__result == null) return;

                bool fromMod = FromMod(__instance);

                Texture2D tex = __result.TryCast<Texture2D>();
                if (tex != null)
                {
                    if (fromMod)
                    {
                        Texture2D small = Downscale(tex);
                        if (small != null) __result = small;
                    }
                    return;
                }

                Material mat = __result.TryCast<Material>();
                if (mat != null)
                {
                    if (FixPink) FixMaterial(mat);
                    Texture main = fromMod ? mat.mainTexture : null;
                    if (main != null)
                    {
                        Texture2D t2 = main.TryCast<Texture2D>();
                        if (t2 != null)
                        {
                            Texture2D small = Downscale(t2);
                            if (small != null) mat.mainTexture = small;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log("Lỗi vá asset: " + ex.Message);
            }
        }

        // Trả về ảnh đã thu nhỏ, hoặc null nếu không cần / lỗi.
        private static Texture2D Downscale(Texture2D tex)
        {
            if (DownscaleMax <= 0) return null;
            int w0 = tex.width, h0 = tex.height;
            int big = Math.Max(w0, h0);
            if (big <= DownscaleMax) return null;

            int id = tex.GetInstanceID();
            if (!done.Add(id)) return null;

            float k = (float)DownscaleMax / big;
            int w = Math.Max(4, ((int)(w0 * k)) / 4 * 4);
            int h = Math.Max(4, ((int)(h0 * k)) / 4 * 4);

            RenderTexture rt = null;
            RenderTexture prev = RenderTexture.active;
            try
            {
                rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;

                Texture2D n = new Texture2D(w, h, TextureFormat.RGBA32, false);
                n.ReadPixels(new Rect(0f, 0f, w, h), 0, 0);
                n.Apply(false, false);
                n.name = tex.name;
                n.wrapMode = tex.wrapMode;
                n.filterMode = tex.filterMode;
                n.hideFlags = HideFlags.DontUnloadUnusedAsset;
                done.Add(n.GetInstanceID());

                DownscaledCount++;
                Log("Giảm ảnh " + tex.name + ": " + w0 + "x" + h0 + " -> " + w + "x" + h);
                return n;
            }
            catch (Exception ex)
            {
                Log("Không giảm được ảnh " + tex.name + ": " + ex.Message);
                return null;
            }
            finally
            {
                RenderTexture.active = prev;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
            }
        }

        // Material mất shader -> thử các shader thay thế theo thứ tự.
        internal static void FixMaterial(Material mat)
        {
            Shader sh = mat.shader;
            bool bad = sh == null || sh.name == "Hidden/InternalErrorShader" || !sh.isSupported;
            if (!bad) return;

            string oldShader = sh == null ? "null" : sh.name;
            string n = (mat.name ?? "").ToLowerInvariant();
            bool spine = n.Contains("spine") || n.Contains("skel");
            string[] order = spine
                ? new[] { "Spine/Skeleton", "Sprites/Default", "UI/Default" }
                : new[] { "Sprites/Default", "UI/Default", "Unlit/Transparent" };

            for (int i = 0; i < order.Length; i++)
            {
                Shader alt = Shader.Find(order[i]);
                if (alt != null)
                {
                    mat.shader = alt;
                    FixedCount++;
                    Log("Sửa hồng " + mat.name + " (shader cũ: " + oldShader + ") -> " + order[i]);
                    return;
                }
            }
            Log("Không có shader thay cho " + mat.name);
        }

        // Gọi mỗi frame: dọn RAM định kỳ 45 giây (giống LuongG).
        public static void Tick()
        {
            if (DownscaleMax <= 0) return;
            float now = Time.realtimeSinceStartup;
            if (now < nextClean) return;
            nextClean = now + 45f;
            try
            {
                Resources.UnloadUnusedAssets();
                GC.Collect();
            }
            catch { }
        }
    }
}
