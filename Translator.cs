using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace MyQcbhMod
{
    // Dịch tự động chữ hiện trên màn hình sang tiếng Việt.
    //  - Hook setter Text.text (và TMP_Text.text nếu có): gặp chữ Trung/Nhật/Hàn/Anh thì tra bộ nhớ dịch.
    //  - Chưa có bản dịch: hiện chữ gốc, đưa vào hàng đợi; luồng nền gọi dịch vụ dịch qua mạng,
    //    xong thì gán lại chữ để hiện bản dịch. Kết quả lưu file nên lần sau dịch ngay, không cần mạng.
    //  - Mặc định TẮT vì chữ game được gửi tới dịch vụ dịch bên ngoài.
    internal static class Translator
    {
        private sealed class Job
        {
            public string Src;
            public string Seg;
            public string Key;
            public int Tries;
        }

        private sealed class Refresh
        {
            public UnityEngine.Object Obj;
            public object Inst;
            public string Orig;
        }

        public static bool Enabled;
        public static string Status = "tắt";
        public static string LastError = "";
        public static int Translated;
        public static int Failed;

        public static string ProviderName
        {
            get { return provider == "google" ? "Google Cloud (khóa API)" : "MyMemory (miễn phí)"; }
        }
        public static int QueueCount { get { return queue.Count; } }
        public static int CacheCount { get { return cache.Count; } }

        private static Action<string> log;
        private static string cachePath = "";
        private static string settingsPath = "";
        private static string provider = "mymemory";
        private static string apiKey = "";
        private static string email = "";

        private static readonly ConcurrentDictionary<string, string> cache = new ConcurrentDictionary<string, string>();
        private static readonly ConcurrentQueue<Job> queue = new ConcurrentQueue<Job>();
        private static readonly ConcurrentQueue<string> done = new ConcurrentQueue<string>();
        private static readonly HashSet<string> inFlight = new HashSet<string>();
        private static readonly HashSet<string> failedKeys = new HashSet<string>();
        private static readonly object gate = new object();
        private static readonly List<Refresh> refresh = new List<Refresh>();
        private static readonly Regex TagRx = new Regex("(<[^>]*>)", RegexOptions.Compiled);
        private static Thread worker;
        private static volatile bool stop;
        private static DateTime pauseUntil = DateTime.MinValue;
        private static float nextStatus;

        // ---------- khởi tạo ----------

        public static void Install(HarmonyLib.Harmony h, Action<string> logger, string dir)
        {
            log = logger;
            try
            {
                settingsPath = System.IO.Path.Combine(dir, "MyQcbhTranslate.txt");
                cachePath = System.IO.Path.Combine(dir, "MyQcbhTranslate.cache.txt");
                LoadSettings();
                LoadCache();

                MethodInfo pre = typeof(Translator).GetMethod("PreSetText", BindingFlags.Static | BindingFlags.NonPublic);
                string[] names = { "UnityEngine.UI.Text", "TMPro.TMP_Text", "Il2CppTMPro.TMP_Text" };
                int n = 0;
                for (int i = 0; i < names.Length; i++)
                {
                    Type t = RuntimeFixes.FindType(names[i]);
                    if (t == null) continue;
                    PropertyInfo p = t.GetProperty("text", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                    MethodInfo set = p == null ? null : p.GetSetMethod();
                    if (set == null) continue;
                    try
                    {
                        h.Patch(set, new HarmonyLib.HarmonyMethod(pre));
                        n++;
                        Log("Dịch tự động: đã gắn " + names[i] + ".text");
                    }
                    catch (Exception ex)
                    {
                        Log("Dịch tự động: không gắn được " + names[i] + ": " + ex.Message);
                    }
                }
                Status = Enabled ? "bật" : "tắt";
                if (n == 0) Status = "lỗi: không gắn được Text.text";

                worker = new Thread(Loop);
                worker.IsBackground = true;
                worker.Start();
            }
            catch (Exception ex)
            {
                Status = "lỗi: " + ex.Message;
                Log("Dịch tự động lỗi: " + ex.Message);
            }
        }

        private static void Log(string s)
        {
            if (log != null) log(s);
        }

        private static void LoadSettings()
        {
            try
            {
                if (!File.Exists(settingsPath))
                {
                    File.WriteAllText(settingsPath,
                        "# Cài đặt dịch tự động (sửa rồi mở lại game)\n" +
                        "# provider: mymemory (miễn phí, giới hạn số chữ mỗi ngày) hoặc google (cần khóa API Google Cloud Translation)\n" +
                        "provider=mymemory\n" +
                        "# apikey: khóa API Google Cloud (chỉ dùng khi provider=google)\n" +
                        "apikey=\n" +
                        "# email: thêm email thật để MyMemory tăng hạn mức miễn phí mỗi ngày (tùy chọn)\n" +
                        "email=\n", new UTF8Encoding(false));
                    return;
                }
                foreach (string line in File.ReadAllLines(settingsPath))
                {
                    string t = line.Trim();
                    if (t.Length == 0 || t[0] == '#') continue;
                    int i = t.IndexOf('=');
                    if (i <= 0) continue;
                    string k = t.Substring(0, i).Trim().ToLowerInvariant();
                    string v = t.Substring(i + 1).Trim();
                    if (k == "provider") provider = v.ToLowerInvariant() == "google" ? "google" : "mymemory";
                    else if (k == "apikey") apiKey = v;
                    else if (k == "email") email = v;
                }
            }
            catch (Exception ex)
            {
                Log("Dịch tự động: không đọc được cài đặt: " + ex.Message);
            }
        }

        // ---------- bộ nhớ dịch ----------

        private static string Esc(string s)
        {
            return s.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\t", "\\t");
        }

        private static string Unesc(string s)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char d = s[++i];
                    sb.Append(d == 'n' ? '\n' : d == 't' ? '\t' : d);
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static void LoadCache()
        {
            try
            {
                if (!File.Exists(cachePath)) return;
                foreach (string line in File.ReadAllLines(cachePath, Encoding.UTF8))
                {
                    int t = line.IndexOf('\t');
                    if (t <= 0) continue;
                    cache[Unesc(line.Substring(0, t))] = Unesc(line.Substring(t + 1));
                }
                Log("Dịch tự động: nạp " + cache.Count + " câu đã dịch từ bộ nhớ");
            }
            catch (Exception ex)
            {
                Log("Dịch tự động: không đọc được bộ nhớ dịch: " + ex.Message);
            }
        }

        public static void ClearCache()
        {
            cache.Clear();
            lock (gate) { failedKeys.Clear(); inFlight.Clear(); }
            Translated = 0;
            Failed = 0;
            try { if (File.Exists(cachePath)) File.Delete(cachePath); } catch { }
            Log("Dịch tự động: đã xóa bộ nhớ dịch");
        }

        // ---------- nhận diện ngôn ngữ ----------

        // Trả về mã ngôn ngữ nguồn cần dịch (zh-CN, ja, ko, en) hoặc null nếu không cần dịch.
        private static string Detect(string s)
        {
            int n = s.Length;
            if (n < 2) return null;
            int cjk = 0, kana = 0, hangul = 0, ascLetters = 0, other = 0, words = 0, wl = 0;
            for (int i = 0; i < n; i++)
            {
                char c = s[i];
                if ((c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF)) { cjk++; wl = 0; }
                else if (c >= 0x3040 && c <= 0x30FF) { kana++; wl = 0; }
                else if (c >= 0xAC00 && c <= 0xD7AF) { hangul++; wl = 0; }
                else if (c < 128)
                {
                    if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')) { ascLetters++; wl++; }
                    else
                    {
                        if (wl >= 2) words++;
                        wl = 0;
                        if (c == '_' || c == '/' || c == '\\') return null;   // giống đường dẫn/khóa, không phải câu
                    }
                }
                else if (char.IsLetter(c)) { other++; wl++; }
                else { if (wl >= 2) words++; wl = 0; }
            }
            if (wl >= 2) words++;
            if (hangul > 0) return "ko";
            if (kana > 0) return "ja";
            if (cjk > 0) return "zh-CN";
            if (other > 0) return null;      // có chữ có dấu (đã là tiếng Việt hoặc ngôn ngữ khác): bỏ qua
            if (words >= 2 && ascLetters >= 6 && ascLetters * 10 >= n * 6) return "en";
            return null;
        }

        // ---------- hook ----------

        // Prefix của Text.text setter: thay chữ bằng bản dịch nếu đã có.
        private static void PreSetText(object __instance, ref string value)
        {
            if (!Enabled || string.IsNullOrEmpty(value)) return;
            try
            {
                bool need;
                string tr = Compose(value, out need);
                if (tr != null) value = tr;
                else if (need) AddRefresh(__instance, value);
            }
            catch { }
        }

        // Dịch từng đoạn chữ (bỏ qua thẻ <color=...>). Trả về chuỗi đã dịch nếu đủ bản dịch, ngược lại null.
        private static string Compose(string value, out bool need)
        {
            need = false;
            string[] parts = value.IndexOf('<') >= 0 ? TagRx.Split(value) : new[] { value };
            StringBuilder sb = new StringBuilder();
            bool missing = false;
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.Length == 0) continue;
                if (part[0] == '<' && part[part.Length - 1] == '>') { sb.Append(part); continue; }

                string core = part.Trim();
                if (core.Length == 0) { sb.Append(part); continue; }
                string src = Detect(core);
                if (src == null) { sb.Append(part); continue; }

                need = true;
                string key = src + "|" + core;
                string tr;
                if (cache.TryGetValue(key, out tr))
                {
                    int lead = part.IndexOf(core[0]);
                    int trailLen = part.Length - lead - core.Length;
                    sb.Append(part, 0, lead).Append(tr).Append(part, lead + core.Length, trailLen);
                }
                else
                {
                    missing = true;
                    Enqueue(src, core, key);
                    sb.Append(part);
                }
            }
            return (need && !missing) ? sb.ToString() : null;
        }

        private static void Enqueue(string src, string seg, string key)
        {
            if (seg.Length > 450) return;   // quá dài cho dịch vụ miễn phí
            lock (gate)
            {
                if (failedKeys.Contains(key) || inFlight.Contains(key)) return;
                inFlight.Add(key);
            }
            Job j = new Job();
            j.Src = src;
            j.Seg = seg;
            j.Key = key;
            queue.Enqueue(j);
        }

        private static void AddRefresh(object inst, string orig)
        {
            Il2CppObjectBase b = inst as Il2CppObjectBase;
            UnityEngine.Object obj = b == null ? null : b.TryCast<UnityEngine.Object>();
            if (obj == null) return;
            for (int i = refresh.Count - 1; i >= 0 && i >= refresh.Count - 20; i--)
                if (refresh[i].Orig == orig && refresh[i].Obj != null && refresh[i].Obj.GetInstanceID() == obj.GetInstanceID()) return;
            Refresh r = new Refresh();
            r.Obj = obj;
            r.Inst = inst;
            r.Orig = orig;
            refresh.Add(r);
            if (refresh.Count > 400) refresh.RemoveRange(0, 100);
        }

        // Gọi mỗi frame: khi có bản dịch mới thì gán lại chữ cho các ô đang hiện chữ gốc.
        public static void Tick()
        {
            if (!Enabled && queue.Count == 0 && refresh.Count == 0) return;

            bool any = false;
            string k;
            while (done.TryDequeue(out k)) any = true;

            if (any && refresh.Count > 0)
            {
                for (int i = refresh.Count - 1; i >= 0; i--)
                {
                    Refresh r = refresh[i];
                    try
                    {
                        if (r.Obj == null) { refresh.RemoveAt(i); continue; }
                        PropertyInfo p = r.Inst.GetType().GetProperty("text", BindingFlags.Public | BindingFlags.Instance);
                        string cur = p == null ? null : p.GetValue(r.Inst, null) as string;
                        if (cur != r.Orig) { refresh.RemoveAt(i); continue; }
                        bool need;
                        if (Compose(r.Orig, out need) != null)
                        {
                            p.SetValue(r.Inst, r.Orig, null);   // qua prefix sẽ hiện bản dịch
                            refresh.RemoveAt(i);
                        }
                    }
                    catch { refresh.RemoveAt(i); }
                }
            }

            float now = Time.realtimeSinceStartup;
            if (now >= nextStatus)
            {
                nextStatus = now + 1f;
                if (!Enabled) Status = "tắt";
                else if (DateTime.UtcNow < pauseUntil) Status = "tạm dừng (hết hạn mức hoặc lỗi mạng)";
                else Status = "bật · chờ " + queue.Count + " · đã dịch " + Translated;
            }
        }

        // ---------- luồng nền gọi dịch vụ ----------

        private static void Loop()
        {
            HttpClient http = null;
            try
            {
                http = new HttpClient();
                http.Timeout = TimeSpan.FromSeconds(10);
            }
            catch (Exception ex)
            {
                LastError = "không tạo được HttpClient: " + ex.Message;
                return;
            }

            while (!stop)
            {
                Job j;
                if (!Enabled || DateTime.UtcNow < pauseUntil || !queue.TryDequeue(out j))
                {
                    Thread.Sleep(300);
                    continue;
                }

                string res = null;
                try
                {
                    res = provider == "google" ? RequestGoogle(http, j) : RequestMyMemory(http, j);
                }
                catch (Exception ex)
                {
                    LastError = ex.GetType().Name + ": " + ex.Message;
                }

                if (!string.IsNullOrEmpty(res))
                {
                    cache[j.Key] = res;
                    Translated++;
                    try { File.AppendAllText(cachePath, Esc(j.Key) + "\t" + Esc(res) + "\n", Encoding.UTF8); } catch { }
                    lock (gate) { inFlight.Remove(j.Key); }
                    done.Enqueue(j.Key);
                }
                else
                {
                    j.Tries++;
                    if (j.Tries < 3 && DateTime.UtcNow >= pauseUntil)
                    {
                        queue.Enqueue(j);
                        Thread.Sleep(2000);
                    }
                    else if (j.Tries >= 3)
                    {
                        Failed++;
                        lock (gate) { inFlight.Remove(j.Key); failedKeys.Add(j.Key); }
                    }
                    else
                    {
                        lock (gate) { inFlight.Remove(j.Key); }   // đang tạm dừng: bỏ, lần sau gặp lại sẽ xếp hàng lại
                    }
                }
                Thread.Sleep(provider == "google" ? 80 : 1100);
            }
        }

        private static string RequestMyMemory(HttpClient http, Job j)
        {
            string url = "https://api.mymemory.translated.net/get?q=" + Uri.EscapeDataString(j.Seg) +
                         "&langpair=" + j.Src + "|vi" +
                         (email.Length > 0 ? "&de=" + Uri.EscapeDataString(email) : "");
            string body = http.GetStringAsync(url).GetAwaiter().GetResult();
            using (JsonDocument doc = JsonDocument.Parse(body))
            {
                JsonElement root = doc.RootElement;
                string text = root.GetProperty("responseData").GetProperty("translatedText").GetString();
                if (text == null) return null;
                if (text.StartsWith("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase))
                {
                    pauseUntil = DateTime.UtcNow.AddMinutes(30);
                    LastError = "MyMemory đã hết hạn mức hôm nay (thêm email vào MyQcbhTranslate.txt để tăng)";
                    return null;
                }
                JsonElement st;
                if (root.TryGetProperty("responseStatus", out st))
                {
                    int code = st.ValueKind == JsonValueKind.Number ? st.GetInt32() : 200;
                    if (code != 200) { LastError = "MyMemory trả mã " + code; return null; }
                }
                return WebUtility.HtmlDecode(text);
            }
        }

        private static string RequestGoogle(HttpClient http, Job j)
        {
            if (apiKey.Length == 0)
            {
                LastError = "chưa có apikey trong MyQcbhTranslate.txt";
                pauseUntil = DateTime.UtcNow.AddMinutes(5);
                return null;
            }
            string url = "https://translation.googleapis.com/language/translate/v2?key=" + Uri.EscapeDataString(apiKey) +
                         "&q=" + Uri.EscapeDataString(j.Seg) + "&source=" + j.Src + "&target=vi&format=text";
            string body = http.GetStringAsync(url).GetAwaiter().GetResult();
            using (JsonDocument doc = JsonDocument.Parse(body))
            {
                string text = doc.RootElement.GetProperty("data").GetProperty("translations")[0].GetProperty("translatedText").GetString();
                return text == null ? null : WebUtility.HtmlDecode(text);
            }
        }
    }
}
