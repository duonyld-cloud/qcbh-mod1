#if GAMEMOD
using System;
using System.IO;
using UnityEngine;

// Lớp thay thế tối thiểu cho MelonLoader, để mã của MyQcbhMod chạy được như một "mod gốc của game"
// (thư mục MOD_xxx/ModCode/dll, lớp ModMain) mà không cần MelonLoader.
namespace MelonLoader
{
    [AttributeUsage(AttributeTargets.Assembly)]
    public sealed class MelonInfoAttribute : Attribute
    {
        public MelonInfoAttribute(Type type, string name, string version, string author) { }
        public MelonInfoAttribute(Type type, string name, string version, string author, string downloadLink) { }
    }

    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class MelonGameAttribute : Attribute
    {
        public MelonGameAttribute(string developer = null, string name = null) { }
    }

    // Thay cho MelonLogger: ghi vào files/MelonLoader/MOD_QcbhMod.shim.log (tự cắt khi quá 2 MB).
    public sealed class MelonLog
    {
        private static readonly object Gate = new object();
        private static string path;

        public void Msg(string s) { Write("MSG", s); }
        public void Msg(object o) { Write("MSG", o == null ? "" : o.ToString()); }
        public void Warning(string s) { Write("WARN", s); }
        public void Warning(object o) { Write("WARN", o == null ? "" : o.ToString()); }
        public void Error(string s) { Write("ERR", s); }
        public void Error(object o) { Write("ERR", o == null ? "" : o.ToString()); }

        internal static void Write(string level, string text)
        {
            try
            {
                lock (Gate)
                {
                    if (path == null)
                    {
                        string dir = Path.Combine(Application.persistentDataPath, "MelonLoader");
                        Directory.CreateDirectory(dir);
                        path = Path.Combine(dir, "MOD_QcbhMod.shim.log");
                        try
                        {
                            if (File.Exists(path) && new FileInfo(path).Length > 2 * 1024 * 1024) File.Delete(path);
                        }
                        catch { }
                    }
                    File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff") + " [" + level + "] " + text + "\n");
                }
            }
            catch { }
        }
    }

    public abstract class MelonMod
    {
        public HarmonyLib.Harmony HarmonyInstance { get; set; }
        public MelonLog LoggerInstance { get; set; } = new MelonLog();

        public virtual void OnInitializeMelon() { }
        public virtual void OnUpdate() { }
        public virtual void OnGUI() { }
        public virtual void OnApplicationQuit() { }
    }
}

namespace MelonLoader.Utils
{
    public static class MelonEnvironment
    {
        public static string ModsDirectory
        {
            get { return Path.Combine(Application.persistentDataPath, "MelonLoader", "Mods"); }
        }
    }
}
#endif
