using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace MyQcbhMod
{
    // "Ẩn đầu" cho từng y phục (body): với y phục như cây cỏ, đầu/tóc/mặt của người chơi không nên hiện đè lên.
    // Khi game tạo chân dung từ PortraitModelData, nếu body nằm trong danh sách ẩn thì mod sao chép dữ liệu
    // và đặt các bộ phận đầu về 0 (không sửa dữ liệu nhân vật trong save).
    internal static class BodyHide
    {
        public static readonly List<int> Recent = new List<int>();
        public static string Status = "chưa gắn";

        // Tự ẩn đầu cho mọi y phục mod (mã body từ 9 chữ số trở lên), khỏi phải chọn từng cái.
        public static bool AutoMod;

        // Theo dõi cảnh chân dung vừa tạo: ghi lại danh sách lớp và tắt các lớp đầu/tóc/mặt nếu y phục đang ẩn đầu.
        private sealed class Job
        {
            public object Model;
            public float Until;
            public int Body;
            public bool Logged;
            public Dictionary<string, int> Orig;   // mã bộ phận GỐC (trước khi mod đặt về 0)
        }

        private static bool lastBig;
        private static readonly Dictionary<string, int> lastOrig = new Dictionary<string, int>();
        private static readonly List<Job> jobs = new List<Job>();
        private static readonly HashSet<int> treeLogged = new HashSet<int>();
        private static float nextTick;

        // Từ khóa tên đối tượng thuộc đầu (tên trường PortraitModelData và vài tên pinyin hay gặp).
        private static readonly string[] Keys =
        {
            "hair", "head", "face", "eye", "brow", "mouth", "nose", "hat", "forehead",
            "toufa", "lian", "yanjing", "meimao", "bizi", "maozi"
        };
        private static readonly HashSet<string> diagSeen = new HashSet<string>();
        private static int diagCount;

        private static readonly HashSet<int> hide = new HashSet<int>();
        private static string path = "";
        private static Action<string> log;

        // Bộ phận của người chơi cần giấu (đầu, tóc, mặt, mũ và lưng). Không đụng tới "body" (thân).
        private static readonly string[] Parts =
        {
            "head", "hair", "hairFront", "hat", "eyes", "eyebrows", "nose", "mouth",
            "forehead", "faceFull", "faceLeft", "faceRight", "back"
        };

        public static void Install(HarmonyLib.Harmony h, Action<string> logger, string filePath)
        {
            log = logger;
            path = filePath;
            Load();
            try
            {
                Type pm = RuntimeFixes.FindType("Il2Cpp.PortraitModel");
                if (pm == null)
                {
                    Status = "không thấy PortraitModel";
                    return;
                }
                MethodInfo pre = typeof(BodyHide).GetMethod("PreData", BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo post = typeof(BodyHide).GetMethod("PostCreate", BindingFlags.Static | BindingFlags.NonPublic);
                int n = 0;
                foreach (MethodInfo m in pm.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length == 0 || ps[0].ParameterType.Name != "PortraitModelData") continue;
                    if (m.Name != "CreateTextureInModelData" && m.Name != "CreateModel") continue;
                    try
                    {
                        h.Patch(m, new HarmonyLib.HarmonyMethod(pre), new HarmonyLib.HarmonyMethod(post));
                        n++;
                    }
                    catch (Exception ex)
                    {
                        Log("Ẩn đầu: không gắn được " + m.Name + ": " + ex.Message);
                    }
                }
                Status = "OK (" + n + " hàm), " + hide.Count + " y phục";
                Log("Ẩn đầu: đã gắn " + n + " hàm; " + hide.Count + " y phục đang ẩn đầu");
            }
            catch (Exception ex)
            {
                Status = "lỗi";
                Log("Ẩn đầu lỗi: " + ex.Message);
            }
        }

        private static void Log(string s)
        {
            if (log != null) log(s);
        }

        private static int GetInt(object o, string name)
        {
            try
            {
                PropertyInfo p = o.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                return p == null ? 0 : Convert.ToInt32(p.GetValue(o, null));
            }
            catch { return 0; }
        }

        private static void Remember(int body)
        {
            int i = Recent.IndexOf(body);
            if (i == 0) return;
            if (i > 0) Recent.RemoveAt(i);
            Recent.Insert(0, body);
            while (Recent.Count > 14) Recent.RemoveAt(Recent.Count - 1);
        }

        // Khung hiển thị của RawImage có đủ lớn không (xem trước y phục / chân dung to) hay chỉ là hình nhỏ trong lưới.
        private static bool FrameBig(object rimg, out float w, out float h)
        {
            w = 0f;
            h = 0f;
            try
            {
                object rt = rimg.GetType().GetProperty("rectTransform", BindingFlags.Public | BindingFlags.Instance).GetValue(rimg, null);
                object rc = rt.GetType().GetProperty("rect", BindingFlags.Public | BindingFlags.Instance).GetValue(rt, null);
                if (rc is UnityEngine.Rect)
                {
                    UnityEngine.Rect r = (UnityEngine.Rect)rc;
                    w = r.width;
                    h = r.height;
                    if (w > 1f && h > 1f) return Math.Min(w, h) >= 220f;
                }
            }
            catch { }
            return true;   // không đọc được: coi như khung lớn
        }

        private static void PreData(object[] __args)
        {
            try
            {
                if (__args == null || __args.Length == 0 || __args[0] == null) return;
                object src = __args[0];
                int body = GetInt(src, "body");
                if (body <= 0) return;

                // Chỉ ghi nhớ khi vẽ vào khung lớn: các hình nhỏ trong lưới y phục không được tính là "đang xem".
                bool big = true;
                float fw = 0f, fh = 0f;
                bool hasRimg = false;
                for (int i = 1; i < __args.Length && i < 4; i++)
                {
                    object a = __args[i];
                    if (a != null && a.GetType().Name == "RawImage") { big = FrameBig(a, out fw, out fh); hasRimg = true; break; }
                }
                if (big) Remember(body);

                // Ghi lại mã bộ phận gốc để PostCreate biết tên các lớp cần tắt / cần ghi cây lớp.
                lastBig = big;
                lastOrig.Clear();
                if (Effective(body) || ((big || body >= 100000000) && treeLogged.Count < 6 && !treeLogged.Contains(body)))
                {
                    lastOrig["body"] = body;
                    for (int pi = 0; pi < Parts.Length; pi++) lastOrig[Parts[pi]] = GetInt(src, Parts[pi]);
                }

                // Nhật ký chẩn đoán: mỗi cặp (body, loại khung) ghi 1 lần để biết game vẽ y phục nào, vào khung nào.
                if (diagCount < 40 && diagSeen.Add(body + "|" + (hasRimg ? (big ? "L" : "S") : "N")))
                {
                    diagCount++;
                    Log("Y phục: body " + body + (hasRimg ? (big ? " vào khung lớn " : " vào khung nhỏ ") + (int)fw + "x" + (int)fh : " (không có khung)"));
                }

                if (!hide.Contains(body) && !(AutoMod && body >= 100000000)) return;

                object clone = Activator.CreateInstance(src.GetType());
                foreach (PropertyInfo p in src.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (p.PropertyType != typeof(int) || !p.CanRead || !p.CanWrite) continue;
                    p.SetValue(clone, p.GetValue(src, null), null);
                }
                for (int i = 0; i < Parts.Length; i++)
                {
                    PropertyInfo p = clone.GetType().GetProperty(Parts[i], BindingFlags.Public | BindingFlags.Instance);
                    if (p != null && p.CanWrite) p.SetValue(clone, 0, null);
                }
                __args[0] = clone;
            }
            catch { }
        }

        // ---------- tên y phục (ConfRoleDress.GetItem(id).name) ----------

        private static object confDress;
        private static bool confSearched;
        private static readonly Dictionary<int, string> nameCache = new Dictionary<int, string>();

        private static Type[] SafeTypes(Assembly a)
        {
            try
            {
                return a.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                List<Type> ok = new List<Type>();
                for (int i = 0; i < ex.Types.Length; i++) if (ex.Types[i] != null) ok.Add(ex.Types[i]);
                return ok.ToArray();
            }
            catch { return new Type[0]; }
        }

        // Tìm đối tượng ConfRoleDress đang dùng trong game: thuộc tính static (hoặc static -> Conf... -> thuộc tính).
        private static object FindConf()
        {
            Type cd = RuntimeFixes.FindType("Il2Cpp.ConfRoleDress");
            if (cd == null) return null;
            BindingFlags sf = BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly;
            BindingFlags inst = BindingFlags.Public | BindingFlags.Instance;

            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                string an = "";
                try { an = a.GetName().Name; } catch { }
                if (!an.StartsWith("Assembly-CSharp", StringComparison.Ordinal)) continue;

                foreach (Type t in SafeTypes(a))
                {
                    PropertyInfo[] ps;
                    try { ps = t.GetProperties(sf); }
                    catch { continue; }
                    for (int i = 0; i < ps.Length; i++)
                    {
                        PropertyInfo p = ps[i];
                        try
                        {
                            if (p.GetIndexParameters().Length > 0) continue;
                            if (p.PropertyType == cd)
                            {
                                object o = p.GetValue(null, null);
                                if (o != null) return o;
                            }
                            else if (p.PropertyType.Name.IndexOf("Conf", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                PropertyInfo q = p.PropertyType.GetProperty("roleDress", inst);
                                if (q != null && q.PropertyType == cd)
                                {
                                    object holder = p.GetValue(null, null);
                                    object o = holder == null ? null : q.GetValue(holder, null);
                                    if (o != null) return o;
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            return null;
        }

        // Tên y phục theo mã body; rỗng nếu chưa tra được.
        public static string NameOf(int body)
        {
            string n;
            if (nameCache.TryGetValue(body, out n)) return n;
            if (confDress == null)
            {
                if (confSearched) return "";
                confSearched = true;
                try { confDress = FindConf(); } catch { }
                Log(confDress != null ? "Ẩn đầu: đã tìm thấy bảng y phục (tra tên)" : "Ẩn đầu: không tìm thấy bảng y phục, chỉ hiện mã body");
                if (confDress == null) return "";
            }
            string name = "";
            try
            {
                MethodInfo gi = confDress.GetType().GetMethod("GetItem", new[] { typeof(int) });
                object item = gi == null ? null : gi.Invoke(confDress, new object[] { body });
                if (item != null)
                {
                    PropertyInfo pn = item.GetType().GetProperty("name", BindingFlags.Public | BindingFlags.Instance);
                    name = pn == null ? "" : (pn.GetValue(item, null) as string ?? "");
                }
            }
            catch { }
            nameCache[body] = name;
            return name;
        }

        private static bool Effective(int body)
        {
            return hide.Contains(body) || (AutoMod && body >= 100000000);
        }

        // Sau khi game tạo chân dung: theo dõi cảnh vừa dựng (chỉ khi cần ghi cây lớp hoặc cần tắt lớp đầu).
        private static void PostCreate(object[] __args, object __result)
        {
            try
            {
                if (__result == null || __args == null || __args.Length == 0 || __args[0] == null) return;
                int body = GetInt(__args[0], "body");
                if (body <= 0) return;
                bool needTree = (lastBig || body >= 100000000) && treeLogged.Count < 6 && !treeLogged.Contains(body);
                if (!Effective(body) && !needTree) return;

                Job j = new Job();
                j.Model = __result;
                j.Body = body;
                j.Orig = new Dictionary<string, int>(lastOrig);
                j.Until = Time.realtimeSinceStartup + 8f;
                jobs.Add(j);
                if (jobs.Count > 30) jobs.RemoveRange(0, 10);
            }
            catch { }
        }

        private static object GetProp(object o, string name)
        {
            if (o == null) return null;
            try
            {
                PropertyInfo p = o.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                return p == null ? null : p.GetValue(o, null);
            }
            catch { return null; }
        }

        private static string PathOf(Transform t, Transform root)
        {
            StringBuilder sb = new StringBuilder();
            int guard = 0;
            while (t != null && guard++ < 8)
            {
                if (sb.Length > 0) sb.Insert(0, "/");
                sb.Insert(0, t.name);
                if (root != null && t.GetInstanceID() == root.GetInstanceID()) break;
                t = t.parent;
            }
            return sb.ToString();
        }

        private static bool MatchHead(string pathLower)
        {
            for (int i = 0; i < Keys.Length; i++)
                if (pathLower.Contains(Keys[i])) return true;
            return false;
        }

        // Gọi mỗi frame từ OnUpdate.
        public static void Tick()
        {
            if (jobs.Count == 0) return;
            float now = Time.realtimeSinceStartup;
            if (now < nextTick) return;
            nextTick = now + 0.25f;

            for (int i = jobs.Count - 1; i >= 0; i--)
            {
                Job j = jobs[i];
                if (now > j.Until) { jobs.RemoveAt(i); continue; }
                try
                {
                    GameObject root = GetProp(j.Model, "root") as GameObject;
                    if (root == null) continue;
                    var rs = root.GetComponentsInChildren<Renderer>(true);
                    if (rs == null || rs.Length == 0) continue;

                    if (!j.Logged)
                    {
                        j.Logged = true;
                        if (treeLogged.Add(j.Body))
                        {
                            StringBuilder ps = new StringBuilder();
                            if (j.Orig != null)
                                foreach (KeyValuePair<string, int> kv in j.Orig) if (kv.Value != 0) ps.Append(kv.Key).Append('=').Append(kv.Value).Append(' ');
                            Log("Cây lớp chân dung body " + j.Body + " (" + rs.Length + " lớp); bộ phận gốc: " + ps);
                            for (int k = 0; k < rs.Length && k < 40; k++)
                            {
                                Renderer r = rs[k];
                                if (r == null) continue;
                                string sh = "";
                                try { sh = r.sharedMaterial != null && r.sharedMaterial.shader != null ? r.sharedMaterial.shader.name : ""; } catch { }
                                Log("  " + PathOf(r.transform, root.transform) + " [thứ tự " + r.sortingOrder + (r.enabled ? "" : ", tắt") + (sh.Length > 0 ? ", " + sh : "") + "]");
                            }
                        }
                    }

                    if (!Effective(j.Body)) continue;

                    // Tên lớp = 100 + 3 chữ số cuối của mã bộ phận (suy ra từ log: thân 18047 -> 147, mắt 17011 -> 111...).
                    HashSet<string> hideNames = new HashSet<string>();
                    if (j.Orig != null)
                    {
                        for (int pi = 0; pi < Parts.Length; pi++)
                        {
                            int id;
                            if (!j.Orig.TryGetValue(Parts[pi], out id) || id <= 0 || id == 90001 || id == 91001) continue;
                            hideNames.Add((100 + id % 1000) + "(Clone)");
                        }
                        hideNames.Remove((100 + j.Body % 1000) + "(Clone)");   // không tắt lớp thân
                    }

                    int off = 0;
                    StringBuilder names = new StringBuilder();
                    for (int k = 0; k < rs.Length; k++)
                    {
                        Renderer r = rs[k];
                        if (r == null || !r.enabled) continue;
                        string path = PathOf(r.transform, root.transform);
                        string[] seg = path.Split('/');
                        bool byName = seg.Length > 1 && hideNames.Contains(seg[1]);
                        if (!byName && !MatchHead(path.ToLowerInvariant())) continue;
                        r.enabled = false;
                        off++;
                        if (names.Length < 160) names.Append(path).Append("; ");
                    }
                    if (off > 0) Log("Ẩn đầu: đã tắt " + off + " lớp: " + names);
                }
                catch (Exception ex)
                {
                    jobs.RemoveAt(i);
                    Log("Ẩn đầu: lỗi quét cảnh: " + ex.Message);
                }
            }
        }

        public static bool IsHidden(int body)
        {
            return hide.Contains(body);
        }

        public static void ToggleAuto()
        {
            AutoMod = !AutoMod;
            Save();
            Log("Ẩn đầu: tự ẩn đầu cho y phục mod: " + (AutoMod ? "Bật" : "Tắt") + " (mở lại y phục để thấy)");
        }

        public static void ClearAll()
        {
            AutoMod = false;
            hide.Clear();
            Save();
            Log("Ẩn đầu: đã bỏ ẩn tất cả y phục");
        }

        public static void Toggle(int body)
        {
            if (!hide.Remove(body)) hide.Add(body);
            Save();
            Log("Ẩn đầu: body " + body + (hide.Contains(body) ? " -> ẩn đầu" : " -> bình thường") + " (mở lại y phục để thấy)");
        }

        private static void Load()
        {
            hide.Clear();
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                foreach (string line in File.ReadAllLines(path))
                {
                    string t = line.Trim();
                    int v;
                    if (t == "auto=1") AutoMod = true;
                    else if (t.Length > 0 && t[0] != '#' && int.TryParse(t, out v)) hide.Add(v);
                }
            }
            catch (Exception ex)
            {
                Log("Ẩn đầu: không đọc được danh sách: " + ex.Message);
            }
        }

        private static void Save()
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return;
                StringBuilder sb = new StringBuilder("# Mã body các y phục ẩn đầu (mỗi dòng một số)\n");
                if (AutoMod) sb.Append("auto=1\n");
                foreach (int b in hide) sb.Append(b).Append('\n');
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Log("Ẩn đầu: không lưu được danh sách: " + ex.Message);
            }
        }
    }
}
