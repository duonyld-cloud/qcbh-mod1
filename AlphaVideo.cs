using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace MyQcbhMod
{
    // Sửa nền đen của video WebM có alpha:
    //  - Lúc port: BundlePorter tách alpha ra file riêng (MyQcbhAlpha/<mod>/*.webm + index.txt).
    //  - Lúc chạy: tìm VideoPlayer đang chiếu clip có alpha, tạo VideoPlayer thứ hai chiếu video alpha
    //    vào RenderTexture, rồi gán cho RawImage đang hiển thị video qua shader Sprites/Default (_AlphaTex).
    // Dùng reflection vì libs/ không có UnityEngine.VideoModule / UnityEngine.UI.
    internal static class AlphaVideo
    {
        public static bool Enabled = true;
        public static string Root = "";
        public static string Status = "chưa chạy";
        public static int ActiveCount;
        public static int AppliedCount;

        private sealed class Pair
        {
            public UnityEngine.Object MainObj;
            public Component MainComp;
            public object Main;
            public object Alpha;
            public GameObject Go;
            public RenderTexture Rt;
            public int MainId;
            public bool Applied;
            public int Tries;
            public bool Warned;
        }

        private static Action<string> log;
        private static readonly Dictionary<string, string> index = new Dictionary<string, string>();
        private static readonly Dictionary<int, Pair> pairs = new Dictionary<int, Pair>();
        private static readonly HashSet<int> ours = new HashSet<int>();
        private static readonly HashSet<string> unknownLogged = new HashSet<string>();
        private static Type vpType;
        private static Type rawType;
        private static float nextScan;
        private static float nextIndex;
        private static bool errLogged;
        private static readonly MethodInfo tryCast = typeof(Il2CppObjectBase).GetMethod("TryCast");

        public static void Install(Action<string> logger, HarmonyLib.Harmony h)
        {
            log = logger;
            try
            {
                LoadIndex();
                vpType = RuntimeFixes.FindType("UnityEngine.Video.VideoPlayer");
                rawType = RuntimeFixes.FindType("UnityEngine.UI.RawImage");
                if (vpType == null)
                {
                    Log("Không thấy VideoPlayer, bỏ qua hook video");
                    return;
                }

                // Hook Play/Prepare để gán alpha ngay khi video vừa bật (không chờ vòng quét).
                MethodInfo post = typeof(AlphaVideo).GetMethod("PostPlay", BindingFlags.Static | BindingFlags.NonPublic);
                int n = 0;
                foreach (MethodInfo m in vpType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if ((m.Name == "Play" || m.Name == "Prepare") && m.GetParameters().Length == 0)
                    {
                        h.Patch(m, null, new HarmonyLib.HarmonyMethod(post));
                        n++;
                    }
                }
                Log("Đã gắn hook VideoPlayer.Play/Prepare: " + n);
            }
            catch (Exception ex)
            {
                Log("Lỗi gắn hook video: " + ex.Message);
            }
        }

        // Tạo 1 VideoPlayer phụ chiếu file url vào RenderTexture (dùng cho NPC Studio).
        internal static bool MakePlayer(string url, RenderTexture rt, bool loop, out GameObject go, out object vp)
        {
            go = null;
            vp = null;
            if (vpType == null) return false;
            go = new GameObject("MyQcbh_NpcVP");
            UnityEngine.Object.DontDestroyOnLoad(go);
            Component comp = go.AddComponent(Il2CppType.From(vpType));
            ours.Add(comp.GetInstanceID());
            vp = Cast(comp, vpType);
            Set(vp, "playOnAwake", false);
            Set(vp, "source", 1);            // Url
            Set(vp, "url", url);
            Set(vp, "audioOutputMode", 0);   // None
            Set(vp, "renderMode", 2);        // RenderTexture
            Set(vp, "targetTexture", rt);
            Set(vp, "isLooping", loop);
            Call(vp, "Prepare");
            Call(vp, "Play");
            return true;
        }

        // Giữ video phụ (alpha) chạy cùng nhịp video chính.
        internal static void SyncTime(object main, object alpha)
        {
            try
            {
                if (!IsTrue(Get(main, "isPlaying")) || !IsTrue(Get(alpha, "isPrepared"))) return;
                double mt = Convert.ToDouble(Get(main, "time"));
                double at = Convert.ToDouble(Get(alpha, "time"));
                if (Math.Abs(mt - at) > 0.15) Set(alpha, "time", mt);
            }
            catch { }
        }

        private static void PostPlay(object __instance)
        {
            try
            {
                if (!Enabled || index.Count == 0) return;
                Il2CppObjectBase b = __instance as Il2CppObjectBase;
                UnityEngine.Object o = b == null ? null : b.TryCast<UnityEngine.Object>();
                if (o != null) TryMake(o);
            }
            catch (Exception ex)
            {
                if (!errLogged)
                {
                    errLogged = true;
                    Log("Lỗi hook Play: " + ex.Message);
                }
            }
        }

        private static void Log(string s)
        {
            if (log != null) log(s);
        }

        public static string NormKey(string p)
        {
            return p == null ? "" : p.Replace('\\', '/').ToLowerInvariant();
        }

        // ---------- reflection helpers ----------

        internal static object Cast(Il2CppObjectBase o, Type t)
        {
            if (o == null || tryCast == null) return null;
            return tryCast.MakeGenericMethod(t).Invoke(o, null);
        }

        internal static object Get(object o, string name)
        {
            if (o == null) return null;
            PropertyInfo p = o.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            return p == null ? null : p.GetValue(o, null);
        }

        internal static void Set(object o, string name, object v)
        {
            if (o == null) return;
            PropertyInfo p = o.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (p == null) return;
            if (v is int && p.PropertyType.IsEnum) v = Enum.ToObject(p.PropertyType, (int)v);
            p.SetValue(o, v, null);
        }

        internal static void Call(object o, string name)
        {
            if (o == null) return;
            MethodInfo m = o.GetType().GetMethod(name, BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (m != null) m.Invoke(o, null);
        }

        internal static bool IsTrue(object v)
        {
            return v is bool && (bool)v;
        }

        // ---------- chỉ mục ----------

        private static void LoadIndex()
        {
            index.Clear();
            try
            {
                if (string.IsNullOrEmpty(Root) || !Directory.Exists(Root)) return;
                foreach (string dir in Directory.GetDirectories(Root))
                {
                    string idx = Path.Combine(dir, "index.txt");
                    if (!File.Exists(idx)) continue;
                    foreach (string line in File.ReadAllLines(idx))
                    {
                        int t = line.IndexOf('\t');
                        if (t <= 0) continue;
                        string key = line.Substring(0, t);
                        string file = Path.Combine(dir, line.Substring(t + 1).Trim());
                        if (File.Exists(file)) index[key] = file;
                    }
                }
            }
            catch (Exception ex)
            {
                Log("Lỗi đọc chỉ mục alpha: " + ex.Message);
            }
        }

        // ---------- vòng lặp ----------

        public static void Tick()
        {
            if (!Enabled) return;
            float now = Time.realtimeSinceStartup;
            if (now < nextScan) return;
            nextScan = now + 0.1f; // quét nhanh để giảm thời gian loé đen khi vừa trang bị

            try
            {
                if (now >= nextIndex)
                {
                    nextIndex = now + 10f;
                    LoadIndex();
                }
                if (index.Count == 0)
                {
                    Status = "chưa có video alpha (hãy Port lại mod có WebM)";
                    return;
                }

                if (vpType == null)
                {
                    vpType = RuntimeFixes.FindType("UnityEngine.Video.VideoPlayer");
                    rawType = RuntimeFixes.FindType("UnityEngine.UI.RawImage");
                    if (vpType == null)
                    {
                        Status = "lỗi: không thấy VideoPlayer";
                        return;
                    }
                }

                Scan();
                Sync();
                Status = "chạy: " + index.Count + " video alpha, đang dùng " + pairs.Count + ", đã áp " + AppliedCount;
            }
            catch (Exception ex)
            {
                Status = "lỗi: " + ex.Message;
                if (!errLogged)
                {
                    errLogged = true;
                    Log("Lỗi alpha video: " + ex);
                }
            }
        }

        private static void Scan()
        {
            var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(vpType));
            foreach (UnityEngine.Object o in arr)
            {
                TryMake(o);
            }
        }

        // Tạo cặp video alpha cho 1 VideoPlayer nếu clip của nó có alpha trong chỉ mục.
        private static void TryMake(UnityEngine.Object o)
        {
            if (o == null) return;
            int id = o.GetInstanceID();
            if (ours.Contains(id) || pairs.ContainsKey(id)) return;

            // Bỏ qua VideoPlayer đang ẩn (tránh tạo video alpha thừa tốn bộ giải mã).
            Component mc = o.TryCast<Component>();
            if (mc == null || !mc.gameObject.activeInHierarchy) return;

            object vp = Cast(o, vpType);
            if (vp == null) return;
            object clip = Get(vp, "clip");
            if (clip == null) return;

            string op = Get(clip, "originalPath") as string;
            string key = NormKey(op);
            string path;
            if (!index.TryGetValue(key, out path))
            {
                if (unknownLogged.Count < 5 && unknownLogged.Add(key))
                    Log("Clip không có alpha trong chỉ mục: " + op);
                return;
            }
            MakePair(o, vp, clip, key, path, id);
        }

        private static void MakePair(UnityEngine.Object mainObj, object vp, object clip, string key, string path, int id)
        {
            int cw = 1024, ch = 1024;
            try
            {
                cw = Convert.ToInt32(Get(clip, "width"));
                ch = Convert.ToInt32(Get(clip, "height"));
            }
            catch { }
            if (cw < 16 || ch < 16) { cw = 1024; ch = 1024; }
            float k = Math.Min(1f, 1024f / Math.Max(cw, ch));
            int rw = Math.Max(16, (int)(cw * k));
            int rh = Math.Max(16, (int)(ch * k));

            Pair p = new Pair();
            p.MainObj = mainObj;
            p.MainComp = mainObj.TryCast<Component>();
            p.Main = vp;
            p.MainId = id;
            p.Go = new GameObject("MyQcbh_AlphaVP");
            UnityEngine.Object.DontDestroyOnLoad(p.Go);

            Component comp = p.Go.AddComponent(Il2CppType.From(vpType));
            ours.Add(comp.GetInstanceID());
            p.Alpha = Cast(comp, vpType);

            p.Rt = new RenderTexture(rw, rh, 0, RenderTextureFormat.ARGB32);
            p.Rt.Create();

            Set(p.Alpha, "playOnAwake", false);
            Set(p.Alpha, "source", 1);              // VideoSource.Url
            Set(p.Alpha, "url", "file://" + path);
            Set(p.Alpha, "audioOutputMode", 0);     // None
            Set(p.Alpha, "renderMode", 2);          // RenderTexture
            Set(p.Alpha, "targetTexture", p.Rt);
            Set(p.Alpha, "isLooping", Get(vp, "isLooping") ?? false);
            Set(p.Alpha, "playbackSpeed", Get(vp, "playbackSpeed") ?? 1f);
            Call(p.Alpha, "Prepare");
            Call(p.Alpha, "Play");

            pairs[id] = p;
            ActiveCount++;
            // Gán alpha ngay khi tạo, không chờ lượt đồng bộ kế tiếp.
            try
            {
                if (ApplyToRenderer(p) || ApplyToRawImages(p)) p.Applied = true;
            }
            catch (Exception ex)
            {
                Log("Lỗi gán alpha ngay: " + ex.Message);
            }
            Log("Tạo video alpha cho clip (" + cw + "x" + ch + ") renderMode=" + Get(vp, "renderMode") +
                " targetTexture=" + (Get(vp, "targetTexture") != null ? "có" : "không"));
        }

        private static void Sync()
        {
            List<int> dead = null;
            foreach (KeyValuePair<int, Pair> kv in pairs)
            {
                Pair p = kv.Value;
                bool gone = p.MainObj == null;
                if (!gone)
                {
                    try
                    {
                        gone = p.MainComp == null || !p.MainComp.gameObject.activeInHierarchy;
                    }
                    catch { gone = true; }
                }
                if (gone)
                {
                    if (dead == null) dead = new List<int>();
                    dead.Add(kv.Key);
                    continue;
                }

                bool mainPlaying = IsTrue(Get(p.Main, "isPlaying"));
                bool alphaPlaying = IsTrue(Get(p.Alpha, "isPlaying"));
                if (mainPlaying && !alphaPlaying) Call(p.Alpha, "Play");
                else if (!mainPlaying && alphaPlaying) Call(p.Alpha, "Pause");

                if (mainPlaying && IsTrue(Get(p.Alpha, "isPrepared")))
                {
                    try
                    {
                        double mt = Convert.ToDouble(Get(p.Main, "time"));
                        double at = Convert.ToDouble(Get(p.Alpha, "time"));
                        if (Math.Abs(mt - at) > 0.15) Set(p.Alpha, "time", mt);
                    }
                    catch { }
                }

                if (!p.Applied)
                {
                    p.Tries++;
                    if (ApplyToRenderer(p) || ApplyToRawImages(p)) p.Applied = true;
                    else if (p.Tries == 20 && !p.Warned)
                    {
                        p.Warned = true;
                        Log("Chưa thấy nơi hiển thị video này (không có Renderer lẫn RawImage khớp)");
                    }
                }
            }

            if (dead != null)
            {
                for (int i = 0; i < dead.Count; i++)
                {
                    Pair p = pairs[dead[i]];
                    pairs.Remove(dead[i]);
                    try
                    {
                        if (p.Go != null) UnityEngine.Object.Destroy(p.Go);
                        if (p.Rt != null)
                        {
                            p.Rt.Release();
                            UnityEngine.Object.Destroy(p.Rt);
                        }
                    }
                    catch { }
                    ActiveCount--;
                }
            }
        }

        // Kiểu MaterialOverride: video chính chiếu thẳng lên material của 1 Renderer.
        // Đổi shader của material đó sang Sprites/Default (hỗ trợ _AlphaTex), giữ nguyên texture video.
        private static bool ApplyToRenderer(Pair p)
        {
            Renderer r = Get(p.Main, "targetMaterialRenderer") as Renderer;
            bool fromGo = false;
            if (r == null && p.MainComp != null)
            {
                // targetMaterialRenderer để trống: Unity dùng Renderer cùng GameObject (hoặc con) với VideoPlayer.
                r = p.MainComp.GetComponent<Renderer>();
                if (r == null) r = p.MainComp.GetComponentInChildren<Renderer>(true);
                fromGo = r != null;
            }
            if (r == null)
            {
                if (p.Tries == 20 && p.MainComp != null)
                    Log("Không thấy Renderer cho video; GameObject: " + p.MainComp.gameObject.name);
                return false;
            }

            Shader sh = Shader.Find("Sprites/Default");
            if (sh == null)
            {
                Log("Không thấy shader Sprites/Default");
                return false;
            }

            Material m = r.material;
            if (m == null) return false;
            string old = m.shader != null ? m.shader.name : "?";
            string prop = Get(p.Main, "targetMaterialProperty") as string;

            m.shader = sh;
            m.SetTexture("_AlphaTex", p.Rt);
            m.SetFloat("_EnableExternalAlpha", 1f);
            m.EnableKeyword("ETC1_EXTERNAL_ALPHA");
            if (!string.IsNullOrEmpty(prop) && prop != "_MainTex") Set(p.Main, "targetMaterialProperty", "_MainTex");

            AppliedCount++;
            Log("Đã gán alpha cho Renderer " + r.name + (fromGo ? " (lấy từ GameObject)" : "") +
                " (shader cũ: " + old + ", property: " + prop + ")");
            return true;
        }

        // Gán material có _AlphaTex cho RawImage đang hiển thị RenderTexture của video chính.
        private static bool ApplyToRawImages(Pair p)
        {
            if (rawType == null) return false;
            object mainRt = Get(p.Main, "targetTexture");
            UnityEngine.Object mainRtObj = mainRt as UnityEngine.Object;
            if (mainRtObj == null) return false;
            int rtId = mainRtObj.GetInstanceID();

            bool any = false;
            var raws = Resources.FindObjectsOfTypeAll(Il2CppType.From(rawType));
            foreach (UnityEngine.Object ro in raws)
            {
                if (ro == null) continue;
                object raw = Cast(ro, rawType);
                if (raw == null) continue;
                UnityEngine.Object tex = Get(raw, "texture") as UnityEngine.Object;
                if (tex == null || tex.GetInstanceID() != rtId) continue;

                Shader sh = Shader.Find("Sprites/Default");
                if (sh == null)
                {
                    Log("Không thấy shader Sprites/Default");
                    return false;
                }
                Material m = new Material(sh);
                m.SetTexture("_AlphaTex", p.Rt);
                m.SetFloat("_EnableExternalAlpha", 1f);
                m.EnableKeyword("ETC1_EXTERNAL_ALPHA");
                Set(raw, "material", m);
                any = true;
            }

            if (any)
            {
                AppliedCount++;
                Log("Đã gán alpha cho RawImage hiển thị video");
            }
            return any;
        }
    }
}
