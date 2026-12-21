using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace MyQcbhMod
{
    // NPC Studio v1: đổi "body" (trang phục chân dung) của từng NPC có sẵn.
    //  - Nhận NPC qua unitID: game gọi PortraitModel.CreateTexture(unitID / WorldUnitBase) trước khi
    //    tạo chân dung từ PortraitModelData. Lớp ngoài ghi nhớ unitID, lớp trong thay body.
    //  - Không sửa dữ liệu NPC trong save: PortraitModelData được sao chép rồi mới thay body.
    //  - Hoặc dùng ảnh riêng (PNG/JPG trong MyQcbhNpcImages): thay ảnh trong RawImage của chân dung.
    //  - Quy tắc lưu ở MyQcbhNpcStudio.txt (mỗi dòng: unitID body=<mã> hoặc unitID img=<tên file>).
    internal static class NpcStudio
    {
        public sealed class Seen
        {
            public string Id;
            public string Name = "";
            public int Body;
            public int Sex;
            public float Time;
        }

        public sealed class Cand
        {
            public int Id;
            public string Img;   // khác null: ảnh riêng của người dùng
            public string Label;
        }

        // Bộ video dùng chung cho 1 file WebM: player màu (+ player alpha nếu video có alpha).
        private sealed class VSet
        {
            public string Key;
            public GameObject ColorGo;
            public GameObject AlphaGo;
            public object Color;
            public object Alpha;
            public RenderTexture Rt;
            public RenderTexture ARt;
            public bool HasAlpha;
            public int Refs;
        }

        private sealed class Ov
        {
            public object Rimg;
            public UnityEngine.Object Obj;
            public Texture Tex;
            public string Unit;
            public string File;
            public VSet Set;
            public bool UsesMat;
        }

        // Game đã có sẵn "Thay đổi ngoại hình" nên mặc định không đưa trang phục mod vào danh sách chọn.
        public static bool IncludeModBodies = false;

        public static string Status = "chưa gắn";
        public static readonly List<Seen> Recent = new List<Seen>();
        public static readonly List<Cand> Candidates = new List<Cand>();

        private static Action<string> log;
        private static string rulesPath = "";
        private static readonly Dictionary<string, int> rules = new Dictionary<string, int>();
        private static readonly Dictionary<string, string> imgRules = new Dictionary<string, string>();
        private static readonly Dictionary<string, Texture2D> texCache = new Dictionary<string, Texture2D>();
        private static readonly List<Ov> ovs = new List<Ov>();
        private static readonly Dictionary<string, VSet> sets = new Dictionary<string, VSet>();
        // Tự khớp: tên file (đã chuẩn hóa) -> tên file thật; tên NPC đã biết theo unitID.
        private static readonly Dictionary<string, string> autoFiles = new Dictionary<string, string>();
        private static readonly Dictionary<string, string> names = new Dictionary<string, string>();
        private static string imgSig = "";
        private static float nextWatch;
        private static string imagesDir = "";
        private static float nextTick;
        [ThreadStatic] private static string ctxId;
        [ThreadStatic] private static int ctxDepth;
        [ThreadStatic] private static bool applied;
        private static int appliedLogs;

        public static void Install(HarmonyLib.Harmony h, Action<string> logger, string path, string imgDir)
        {
            log = logger;
            rulesPath = path;
            imagesDir = imgDir;
            try
            {
                if (!string.IsNullOrEmpty(imagesDir)) Directory.CreateDirectory(imagesDir);
            }
            catch { }
            LoadRules();
            try
            {
                Type pm = RuntimeFixes.FindType("Il2Cpp.PortraitModel");
                if (pm == null)
                {
                    Status = "không thấy PortraitModel";
                    return;
                }

                MethodInfo preCtx = typeof(NpcStudio).GetMethod("PreCtx", BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo postCtx = typeof(NpcStudio).GetMethod("PostCtx", BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo preData = typeof(NpcStudio).GetMethod("PreData", BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo postData = typeof(NpcStudio).GetMethod("PostData", BindingFlags.Static | BindingFlags.NonPublic);

                int nc = 0, nd = 0;
                foreach (MethodInfo m in pm.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length == 0) continue;
                    string first = ps[0].ParameterType.Name;
                    string name = m.Name;
                    try
                    {
                        if ((name == "CreateTexture" || name == "CreateModel" || name == "CreateHumanTexture") &&
                            (first == "String" || first == "WorldUnitBase" || first == "WorldUnitData"))
                        {
                            h.Patch(m, new HarmonyLib.HarmonyMethod(preCtx), new HarmonyLib.HarmonyMethod(postCtx));
                            nc++;
                        }
                        else if ((name == "CreateTextureInModelData" || name == "CreateModel") && first == "PortraitModelData")
                        {
                            h.Patch(m, new HarmonyLib.HarmonyMethod(preData), new HarmonyLib.HarmonyMethod(postData));
                            nd++;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log("NPC Studio: không gắn được " + name + ": " + ex.Message);
                    }
                }
                Status = "OK (" + nc + "+" + nd + " hàm), " + (rules.Count + imgRules.Count) + " quy tắc";
                Log("NPC Studio: đã gắn " + nc + " hàm nhận NPC và " + nd + " hàm áp dụng; " + (rules.Count + imgRules.Count) + " quy tắc");
            }
            catch (Exception ex)
            {
                Status = "lỗi";
                Log("NPC Studio lỗi: " + ex.Message);
            }
        }

        private static void Log(string s)
        {
            if (log != null) log(s);
        }

        // ---------- reflection helpers ----------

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

        private static object Path(object o, params string[] names)
        {
            for (int i = 0; i < names.Length && o != null; i++) o = Get(o, names[i]);
            return o;
        }

        private static int GetInt(object o, string name)
        {
            try { return Convert.ToInt32(Get(o, name)); }
            catch { return 0; }
        }

        private static bool SetInt(object o, string name, int v)
        {
            try
            {
                PropertyInfo p = o.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                if (p == null || !p.CanWrite) return false;
                p.SetValue(o, v, null);
                return true;
            }
            catch { return false; }
        }

        // ---------- nhận NPC ----------

        private static string UnitIdOf(object a)
        {
            string s = a as string;
            if (s != null) return s;
            object ud = Path(a, "data", "dynUnitData", "unitData");   // WorldUnitBase
            if (ud == null) ud = Path(a, "dynUnitData", "unitData");   // WorldUnitData
            if (ud == null) ud = Path(a, "data", "unitData");
            if (ud == null) ud = Path(a, "unitData");
            return Get(ud, "unitID") as string;
        }

        private static void Remember(object a, string id)
        {
            object dyn = Path(a, "data", "dynUnitData");
            if (dyn == null) dyn = Get(a, "dynUnitData");
            object md = Get(dyn, "modelData");

            Seen s = null;
            for (int i = 0; i < Recent.Count; i++)
                if (Recent[i].Id == id) { s = Recent[i]; Recent.RemoveAt(i); break; }
            if (s == null) s = new Seen();
            s.Id = id;
            if (md != null)
            {
                s.Body = GetInt(md, "body");
                s.Sex = GetInt(md, "sex");
            }
            if (s.Name.Length == 0) s.Name = TryName(a);
            if (s.Name.Length > 0) names[id] = s.Name;
            s.Time = Time.realtimeSinceStartup;
            Recent.Insert(0, s);
            while (Recent.Count > 12) Recent.RemoveAt(Recent.Count - 1);
        }

        // Thử tìm tên NPC trong PropertyData (chưa biết chắc tên trường nên tìm theo "name").
        private static string TryName(object a)
        {
            try
            {
                object ud = Path(a, "data", "dynUnitData", "unitData");
                if (ud == null) ud = Path(a, "data", "unitData");
                object pd = Get(ud, "propertyData");
                if (pd == null) return "";
                // PropertyData.name là mảng chuỗi (họ + tên): ghép lại.
                System.Collections.IEnumerable parts = Get(pd, "name") as System.Collections.IEnumerable;
                if (parts != null)
                {
                    StringBuilder sb = new StringBuilder();
                    foreach (object x in parts)
                    {
                        string t = x as string;
                        if (string.IsNullOrEmpty(t)) continue;
                        if (sb.Length > 0) sb.Append(' ');
                        sb.Append(t);
                    }
                    if (sb.Length > 0) return sb.ToString();
                }
            }
            catch { }
            return "";
        }

        // Lớp ngoài: ghi nhớ NPC đang được tạo chân dung.
        private static void PreCtx(object[] __args)
        {
            ctxDepth++;
            try
            {
                if (__args == null || __args.Length == 0 || __args[0] == null) return;
                string id = UnitIdOf(__args[0]);
                if (string.IsNullOrEmpty(id)) return;
                ctxId = id;
                if (!(__args[0] is string)) Remember(__args[0], id);
            }
            catch { }
        }

        private static void PostCtx(object[] __args)
        {
            string id = ctxId;
            if (ctxDepth > 0) ctxDepth--;
            if (ctxDepth != 0) return;
            ctxId = null;
            if (id == null) return;
            try
            {
                TryImage(id, __args);
            }
            catch (Exception ex)
            {
                if (appliedLogs++ < 5) Log("NPC Studio: lỗi gán ảnh: " + ex.Message);
            }
        }

        // Lớp trong: thay body nếu NPC này có quy tắc.
        private static void PreData(object[] __args, MethodBase __originalMethod)
        {
            applied = false;
            try
            {
                if (ctxId == null || __args == null || __args.Length == 0 || __args[0] == null) return;

                // Có ảnh riêng: tắt chân dung động để khỏi tạo video thừa (ảnh sẽ thay vào sau).
                if (ImgOf(ctxId) != null)
                {
                    ParameterInfo[] ps = __originalMethod.GetParameters();
                    for (int i = 0; i < ps.Length && i < __args.Length; i++)
                        if (ps[i].Name == "useDyn" && __args[i] is bool) __args[i] = false;
                    return;
                }

                int body;
                if (!rules.TryGetValue(ctxId, out body) || body <= 0) return;

                object src = __args[0];
                object clone = Activator.CreateInstance(src.GetType());
                foreach (PropertyInfo p in src.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (p.PropertyType != typeof(int) || !p.CanRead || !p.CanWrite) continue;
                    p.SetValue(clone, p.GetValue(src, null), null);
                }
                SetInt(clone, "body", body);
                __args[0] = clone;
                applied = true;
            }
            catch (Exception ex)
            {
                if (appliedLogs++ < 5) Log("NPC Studio: lỗi áp dụng: " + ex.Message);
            }
        }

        private static void PostData(object __result)
        {
            if (!applied) return;
            applied = false;
            try
            {
                if (appliedLogs++ >= 12) return;
                object d = Get(__result, "data");
                Log("NPC Studio: " + ctxId + " -> body=" + GetInt(d, "body") + (d == null ? " (không đọc lại được)" : ""));
            }
            catch { }
        }

        // ---------- ảnh riêng ----------

        private static Texture2D LoadTex(string file)
        {
            string path = System.IO.Path.Combine(imagesDir, file);
            if (!File.Exists(path)) return null;
            string key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
            Texture2D t;
            if (texCache.TryGetValue(key, out t) && t != null) return t;

            byte[] bytes = File.ReadAllBytes(path);
            t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            Type ic = RuntimeFixes.FindType("UnityEngine.ImageConversion");
            MethodInfo m = ic == null ? null : ic.GetMethod("LoadImage", new[] { typeof(Texture2D), typeof(Il2CppStructArray<byte>) });
            if (m == null)
            {
                Log("NPC Studio: không có ImageConversion.LoadImage");
                return null;
            }
            bool ok = (bool)m.Invoke(null, new object[] { t, new Il2CppStructArray<byte>(bytes) });
            if (!ok)
            {
                Log("NPC Studio: không đọc được ảnh " + file);
                return null;
            }
            t.name = file;
            t.hideFlags = HideFlags.DontUnloadUnusedAsset;
            t.filterMode = FilterMode.Bilinear;
            t.wrapMode = TextureWrapMode.Clamp;
            t = Shrink(t, 2048);
            texCache[key] = t;
            Log("NPC Studio: đã nạp ảnh " + file + " (" + t.width + "x" + t.height + ")");
            return t;
        }

        // Ảnh quá lớn thì thu nhỏ để đỡ tốn RAM.
        private static Texture2D Shrink(Texture2D tex, int max)
        {
            int w0 = tex.width, h0 = tex.height;
            int big = Math.Max(w0, h0);
            if (big <= max) return tex;
            float k = (float)max / big;
            int w = Math.Max(4, (int)(w0 * k)), h = Math.Max(4, (int)(h0 * k));
            RenderTexture prev = RenderTexture.active;
            RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
            try
            {
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                Texture2D n = new Texture2D(w, h, TextureFormat.RGBA32, false);
                n.ReadPixels(new Rect(0f, 0f, w, h), 0, 0);
                n.Apply(false, false);
                n.name = tex.name;
                n.hideFlags = HideFlags.DontUnloadUnusedAsset;
                n.filterMode = FilterMode.Bilinear;
                n.wrapMode = TextureWrapMode.Clamp;
                UnityEngine.Object.Destroy(tex);
                return n;
            }
            catch
            {
                return tex;
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        // Khung có cạnh ngắn dưới ngưỡng này (đơn vị canvas) coi là khung nhỏ (hình đại diện).
        private const float SmallFrame = 220f;

        private static bool FrameSize(object rimg, out float w, out float h)
        {
            w = 0f;
            h = 0f;
            try
            {
                object rc = Get(Get(rimg, "rectTransform"), "rect");
                if (rc is Rect)
                {
                    Rect r = (Rect)rc;
                    w = r.width;
                    h = r.height;
                    return w > 1f && h > 1f;
                }
            }
            catch { }
            return false;
        }

        // Ảnh riêng cho khung nhỏ: <tên>_icon.png / .jpg / .jpeg cùng thư mục.
        private static string FindIcon(string file)
        {
            string b = System.IO.Path.GetFileNameWithoutExtension(file);
            string[] exts = { ".png", ".jpg", ".jpeg" };
            for (int i = 0; i < exts.Length; i++)
            {
                string c = b + "_icon" + exts[i];
                if (File.Exists(System.IO.Path.Combine(imagesDir, c))) return c;
            }
            return null;
        }

        // Cắt phần đầu (giữa, phía trên) của ảnh dọc cho vừa khung nhỏ.
        private static Rect HeadUv(object rimg, Texture tex)
        {
            float fw, fh;
            if (!FrameSize(rimg, out fw, out fh) || tex.height <= 0) return new Rect(0f, 0f, 1f, 1f);
            float ta = (float)tex.width / tex.height;
            float fa = fw / fh;
            float cw = 0.6f;
            float ch = cw * ta / fa;
            if (ch > 0.7f)
            {
                ch = 0.7f;
                cw = Math.Min(1f, ch * fa / ta);
            }
            return new Rect(0.5f - cw / 2f, 1f - ch, cw, ch);
        }

        private static bool IsVideo(string file)
        {
            return file.EndsWith(".webm", StringComparison.OrdinalIgnoreCase);
        }

        // Sau khi game tạo chân dung: thay ảnh của RawImage bằng ảnh/video của người dùng.
        private static void TryImage(string id, object[] args)
        {
            if (args == null) return;
            string file = ImgOf(id);
            if (file == null) return;

            object rimg = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] != null && args[i].GetType().Name == "RawImage") { rimg = args[i]; break; }
            }
            if (rimg == null) return;

            float fw, fh;
            bool small = FrameSize(rimg, out fw, out fh) && Math.Min(fw, fh) < SmallFrame;

            if (IsVideo(file))
            {
                VSet vs = GetVideoSet(file);
                if (vs == null) return;
                ApplyTex(rimg, vs.Rt, id, file, vs, small);
            }
            else
            {
                // Khung nhỏ: ưu tiên ảnh <tên>_icon.png nếu có, không thì cắt phần đầu của ảnh chính.
                string use = file;
                if (small)
                {
                    string ic = FindIcon(file);
                    if (ic != null) use = ic;
                }
                Texture2D tex = LoadTex(use);
                if (tex == null) return;
                ApplyTex(rimg, tex, id, file, null, small && use == file);
            }
            if (appliedLogs++ < 14)
                Log("NPC Studio: " + id + " -> " + (IsVideo(file) ? "video " : "ảnh ") + file +
                    " (khung " + (int)fw + "x" + (int)fh + (small ? ", nhỏ" : "") + ")");
        }

        // Tạo (hoặc dùng lại) bộ video cho 1 file WebM.
        private static VSet GetVideoSet(string file)
        {
            VSet vs;
            if (sets.TryGetValue(file, out vs)) return vs;

            string path = System.IO.Path.Combine(imagesDir, file);
            if (!File.Exists(path)) return null;
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                int w, h;
                if (!WebmAlpha.GetSize(bytes, out w, out h)) { w = 1024; h = 1024; }
                float k = Math.Min(1f, 1024f / Math.Max(w, h));
                int rw = Math.Max(16, (int)(w * k)), rh = Math.Max(16, (int)(h * k));

                vs = new VSet();
                vs.Key = file;
                vs.Rt = new RenderTexture(rw, rh, 0, RenderTextureFormat.ARGB32);
                vs.Rt.Create();
                if (!AlphaVideo.MakePlayer("file://" + path, vs.Rt, true, out vs.ColorGo, out vs.Color))
                {
                    Log("NPC Studio: không tạo được VideoPlayer (chưa có module video?)");
                    return null;
                }

                byte[] alpha = WebmAlpha.ExtractAlpha(bytes);
                if (alpha != null)
                {
                    string cache = string.IsNullOrEmpty(AlphaVideo.Root) ? imagesDir : System.IO.Path.Combine(AlphaVideo.Root, "_npc");
                    Directory.CreateDirectory(cache);
                    string ap = System.IO.Path.Combine(cache, file + ".alpha.webm");
                    File.WriteAllBytes(ap, alpha);
                    vs.ARt = new RenderTexture(rw, rh, 0, RenderTextureFormat.ARGB32);
                    vs.ARt.Create();
                    if (AlphaVideo.MakePlayer("file://" + ap, vs.ARt, true, out vs.AlphaGo, out vs.Alpha))
                        vs.HasAlpha = true;
                }

                sets[file] = vs;
                Log("NPC Studio: nạp video " + file + " (" + w + "x" + h + (vs.HasAlpha ? ", có alpha" : ", không alpha") + ")");
                return vs;
            }
            catch (Exception ex)
            {
                Log("NPC Studio: lỗi nạp video " + file + ": " + ex.Message);
                return null;
            }
        }

        private static void ReleaseSet(VSet vs)
        {
            if (vs == null) return;
            vs.Refs--;
            if (vs.Refs > 0) return;
            sets.Remove(vs.Key);
            try
            {
                if (vs.ColorGo != null) UnityEngine.Object.Destroy(vs.ColorGo);
                if (vs.AlphaGo != null) UnityEngine.Object.Destroy(vs.AlphaGo);
                if (vs.Rt != null) { vs.Rt.Release(); UnityEngine.Object.Destroy(vs.Rt); }
                if (vs.ARt != null) { vs.ARt.Release(); UnityEngine.Object.Destroy(vs.ARt); }
            }
            catch { }
        }

        private static void ReleaseOv(Ov ov)
        {
            try
            {
                if (ov.UsesMat && ov.Obj != null)
                {
                    PropertyInfo pm = ov.Rimg.GetType().GetProperty("material", BindingFlags.Public | BindingFlags.Instance);
                    if (pm != null) pm.SetValue(ov.Rimg, null, null);   // về material mặc định
                }
            }
            catch { }
            ReleaseSet(ov.Set);
        }

        private static void SetProp(object o, string name, object v)
        {
            PropertyInfo p = o.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (p != null) p.SetValue(o, v, null);
        }

        private static void ApplyTex(object rimg, Texture tex, string unit, string file, VSet set, bool crop)
        {
            SetProp(rimg, "texture", tex);
            SetProp(rimg, "uvRect", crop ? HeadUv(rimg, tex) : new Rect(0f, 0f, 1f, 1f));

            bool usesMat = false;
            if (set != null && set.HasAlpha)
            {
                Shader sh = Shader.Find("Sprites/Default");
                if (sh != null)
                {
                    Material m = new Material(sh);
                    m.SetTexture("_AlphaTex", set.ARt);
                    m.SetFloat("_EnableExternalAlpha", 1f);
                    m.EnableKeyword("ETC1_EXTERNAL_ALPHA");
                    SetProp(rimg, "material", m);
                    usesMat = true;
                }
            }

            UnityEngine.Object obj = rimg as UnityEngine.Object;
            if (obj == null) return;
            int oid = obj.GetInstanceID();
            for (int i = 0; i < ovs.Count; i++)
            {
                if (ovs[i].Obj != null && ovs[i].Obj.GetInstanceID() == oid)
                {
                    ReleaseSet(ovs[i].Set);
                    ovs[i].Tex = tex;
                    ovs[i].Unit = unit;
                    ovs[i].File = file;
                    ovs[i].Set = set;
                    ovs[i].UsesMat = usesMat;
                    if (set != null) set.Refs++;
                    return;
                }
            }
            Ov ov = new Ov();
            ov.Rimg = rimg;
            ov.Obj = obj;
            ov.Tex = tex;
            ov.Unit = unit;
            ov.File = file;
            ov.Set = set;
            ov.UsesMat = usesMat;
            if (set != null) set.Refs++;
            ovs.Add(ov);
            while (ovs.Count > 30)
            {
                ReleaseOv(ovs[0]);
                ovs.RemoveAt(0);
            }
        }

        // Giữ ảnh/video: gán đè lại nếu game vẽ đè; gỡ khi quy tắc bị xóa hoặc RawImage bị hủy.
        public static void Tick()
        {
            float now = Time.realtimeSinceStartup;
            if (now >= nextWatch)
            {
                nextWatch = now + 2f;
                WatchImages();
            }
            if (ovs.Count == 0) return;
            if (now < nextTick) return;
            nextTick = now + 0.1f;

            for (int i = ovs.Count - 1; i >= 0; i--)
            {
                Ov ov = ovs[i];
                try
                {
                    if (ov.Obj == null || ov.Tex == null)
                    {
                        ReleaseOv(ov);
                        ovs.RemoveAt(i);
                        continue;
                    }
                    if (ImgOf(ov.Unit) != ov.File)
                    {
                        ReleaseOv(ov);
                        ovs.RemoveAt(i);
                        continue;
                    }
                    UnityEngine.Object cur = Get(ov.Rimg, "texture") as UnityEngine.Object;
                    if (cur == null || cur.GetInstanceID() != ov.Tex.GetInstanceID())
                        SetProp(ov.Rimg, "texture", ov.Tex);
                }
                catch
                {
                    ovs.RemoveAt(i);
                }
            }

            foreach (KeyValuePair<string, VSet> kv in sets)
            {
                VSet vs = kv.Value;
                if (vs.HasAlpha) AlphaVideo.SyncTime(vs.Color, vs.Alpha);
            }
        }

        // ---------- quy tắc ----------

        public static int RuleOf(string id)
        {
            int b;
            return rules.TryGetValue(id, out b) ? b : 0;
        }

        // Quy tắc rõ ràng (chọn trong tab) ưu tiên; "-" nghĩa là đã chọn Gốc. Không có thì tự khớp theo tên file.
        public static string ImgOf(string id)
        {
            string f;
            if (imgRules.TryGetValue(id, out f)) return f == "-" ? null : f;
            return AutoFileFor(id);
        }

        public static bool IsAuto(string id)
        {
            return !imgRules.ContainsKey(id) && AutoFileFor(id) != null;
        }

        private static string AutoFileFor(string id)
        {
            if (autoFiles.Count == 0) return null;
            string file;
            if (autoFiles.TryGetValue(Norm(id), out file)) return file;
            string nm;
            if (names.TryGetValue(id, out nm) && nm.Length > 0 && autoFiles.TryGetValue(Norm(nm), out file)) return file;
            return null;
        }

        private static readonly string[] VGroups =
        {
            "aàáạảãâầấậẩẫăằắặẳẵ", "eèéẹẻẽêềếệểễ", "iìíịỉĩ", "oòóọỏõôồốộổỗơờớợởỡ",
            "uùúụủũưừứựửữ", "yỳýỵỷỹ", "dđ"
        };
        private static Dictionary<char, char> vmap;

        // Chuẩn hóa tên để so khớp: bỏ dấu tiếng Việt, bỏ khoảng trắng/ký tự lạ, chữ thường.
        private static string Norm(string src)
        {
            if (string.IsNullOrEmpty(src)) return "";
            if (vmap == null)
            {
                vmap = new Dictionary<char, char>();
                for (int g = 0; g < VGroups.Length; g++)
                    for (int i = 1; i < VGroups[g].Length; i++) vmap[VGroups[g][i]] = VGroups[g][0];
            }
            StringBuilder sb = new StringBuilder();
            string low = src.ToLowerInvariant();
            for (int i = 0; i < low.Length; i++)
            {
                char c = low[i];
                char b;
                if (vmap.TryGetValue(c, out b)) c = b;
                if (c < 128 ? char.IsLetterOrDigit(c) : char.IsLetter(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        // Xóa mọi quy tắc của NPC rồi đặt body (hoặc ảnh nếu img khác null). body <= 0 và img == null: về gốc.
        public static void SetRule(string id, int body, string img = null)
        {
            rules.Remove(id);
            imgRules.Remove(id);
            if (img != null) imgRules[id] = img;
            else if (body > 0) rules[id] = body;
            else imgRules[id] = "-";   // Gốc: tắt luôn việc tự khớp theo tên file
            SaveRules();
        }

        private static void LoadRules()
        {
            rules.Clear();
            imgRules.Clear();
            try
            {
                if (string.IsNullOrEmpty(rulesPath) || !File.Exists(rulesPath)) return;
                foreach (string line in File.ReadAllLines(rulesPath))
                {
                    string[] t = line.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (t.Length < 2) continue;
                    for (int i = 1; i < t.Length; i++)
                    {
                        if (t[i].StartsWith("body=", StringComparison.Ordinal))
                        {
                            int v;
                            if (int.TryParse(t[i].Substring(5), out v)) rules[t[0]] = v;
                        }
                        else if (t[i].StartsWith("img=", StringComparison.Ordinal))
                        {
                            imgRules[t[0]] = Uri.UnescapeDataString(t[i].Substring(4));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log("NPC Studio: không đọc được quy tắc: " + ex.Message);
            }
        }

        private static void SaveRules()
        {
            try
            {
                if (string.IsNullOrEmpty(rulesPath)) return;
                StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<string, int> kv in rules)
                    sb.Append(kv.Key).Append(" body=").Append(kv.Value).Append('\n');
                foreach (KeyValuePair<string, string> kv in imgRules)
                    sb.Append(kv.Key).Append(" img=").Append(Uri.EscapeDataString(kv.Value)).Append('\n');
                File.WriteAllText(rulesPath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Log("NPC Studio: không lưu được quy tắc: " + ex.Message);
            }
        }

        // ---------- danh sách trang phục mod ----------

        // Quét mod đã cài: thư mục có tên toàn số (>= 6 chữ số) nằm ngay dưới thư mục "body...".
        public static void ScanBodies(string exportDir)
        {
            Candidates.Clear();
            try
            {
                if (!IncludeModBodies || string.IsNullOrEmpty(exportDir) || !Directory.Exists(exportDir)) goto scanImages;
                HashSet<int> seen = new HashSet<int>();
                foreach (string modDir in Directory.GetDirectories(exportDir))
                {
                    string root = System.IO.Path.Combine(modDir, "ModRes");
                    if (!Directory.Exists(root)) continue;
                    foreach (string d in Directory.GetDirectories(root, "*", SearchOption.AllDirectories))
                    {
                        string name = System.IO.Path.GetFileName(d);
                        if (name.Length < 6 || name.Length > 9) continue;
                        bool digits = true;
                        for (int i = 0; i < name.Length; i++) if (name[i] < '0' || name[i] > '9') { digits = false; break; }
                        if (!digits) continue;
                        string parent = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(d)).ToLowerInvariant();
                        if (!parent.StartsWith("body", StringComparison.Ordinal)) continue;
                        int id;
                        if (!int.TryParse(name, out id) || !seen.Add(id)) continue;

                        string low = d.Replace('\\', '/').ToLowerInvariant();
                        string sex = low.Contains("/woman/") ? "nữ" : low.Contains("/man/") ? "nam" : "?";
                        Cand c = new Cand();
                        c.Id = id;
                        c.Label = id + " (" + sex + ", " + System.IO.Path.GetFileName(modDir) + ")";
                        Candidates.Add(c);
                    }
                }
            }
            catch (Exception ex)
            {
                Log("NPC Studio: lỗi quét trang phục mod: " + ex.Message);
            }

        scanImages:
            ScanImages(false);
        }

        private static string ImgSignature()
        {
            StringBuilder sb = new StringBuilder();
            try
            {
                if (string.IsNullOrEmpty(imagesDir) || !Directory.Exists(imagesDir)) return "";
                foreach (string f in Directory.GetFiles(imagesDir))
                    sb.Append(f).Append(File.GetLastWriteTimeUtc(f).Ticks).Append(';');
            }
            catch { }
            return sb.ToString();
        }

        // Quét thư mục ảnh/video: tạo danh sách lựa chọn và bảng tự khớp theo tên file.
        public static void ScanImages(bool quiet)
        {
            Candidates.RemoveAll(c => c.Img != null);
            autoFiles.Clear();
            try
            {
                int imgCount = 0;
                if (!string.IsNullOrEmpty(imagesDir) && Directory.Exists(imagesDir))
                {
                    string[] files = Directory.GetFiles(imagesDir);
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < files.Length; i++)
                    {
                        string ext = System.IO.Path.GetExtension(files[i]).ToLowerInvariant();
                        if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".webm") continue;
                        if (files[i].EndsWith(".alpha.webm", StringComparison.OrdinalIgnoreCase)) continue;
                        if (System.IO.Path.GetFileNameWithoutExtension(files[i]).EndsWith("_icon", StringComparison.OrdinalIgnoreCase)) continue;
                        Cand c = new Cand();
                        c.Img = System.IO.Path.GetFileName(files[i]);
                        c.Label = (ext == ".webm" ? "video " : "ảnh ") + c.Img;
                        Candidates.Add(c);
                        string key = Norm(System.IO.Path.GetFileNameWithoutExtension(files[i]));
                        if (key.Length > 0 && !autoFiles.ContainsKey(key)) autoFiles[key] = c.Img;
                        imgCount++;
                    }
                }
                imgSig = ImgSignature();
                if (imgCount == 0 && !quiet)
                    Log("NPC Studio: bỏ ảnh PNG/JPG hoặc video WebM vào thư mục MyQcbhNpcImages. Đặt tên file theo tên NPC để tự gắn");
                else if (quiet)
                    Log("NPC Studio: thư mục ảnh có " + imgCount + " file (tự cập nhật)");
            }
            catch (Exception ex)
            {
                Log("NPC Studio: lỗi quét ảnh: " + ex.Message);
            }
        }

        private static void WatchImages()
        {
            if (ImgSignature() != imgSig) ScanImages(true);
        }

        // Chuyển sang lựa chọn kế tiếp/trước (vòng: gốc -> trang phục mod -> ảnh riêng -> gốc).
        public static void Cycle(string id, int dir)
        {
            int n = Candidates.Count;
            if (n == 0)
            {
                Log("NPC Studio: chưa có ảnh/video nào. Bỏ ảnh PNG/JPG hoặc video WebM vào thư mục MyQcbhNpcImages rồi bấm Quét lại");
                return;
            }
            string curImg = ImgOf(id);
            int curBody = RuleOf(id);
            int idx = -1; // -1 = gốc
            for (int i = 0; i < n; i++)
            {
                Cand c = Candidates[i];
                if (curImg != null ? c.Img == curImg : (c.Img == null && c.Id == curBody && curBody > 0)) { idx = i; break; }
            }
            idx += dir;
            if (idx >= n) idx = -1;
            if (idx < -1) idx = n - 1;

            if (idx < 0) SetRule(id, 0);
            else if (Candidates[idx].Img != null) SetRule(id, 0, Candidates[idx].Img);
            else SetRule(id, Candidates[idx].Id);
            Log("NPC Studio: " + id + " -> " + (idx < 0 ? "gốc" : Candidates[idx].Label) + " (mở lại chân dung NPC để thấy)");
        }

        public static string LabelOf(string id)
        {
            string img = ImgOf(id);
            if (img != null) return (IsVideo(img) ? "video " : "ảnh ") + img + (IsAuto(id) ? " (tự khớp tên)" : "");
            int cur = RuleOf(id);
            if (cur <= 0) return "gốc";
            for (int i = 0; i < Candidates.Count; i++) if (Candidates[i].Img == null && Candidates[i].Id == cur) return Candidates[i].Label;
            return "body " + cur;
        }
    }
}
