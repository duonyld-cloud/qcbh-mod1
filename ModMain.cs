#if GAMEMOD
using System;
using System.IO;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

// Điểm vào theo định dạng mod của game: namespace = tên DLL = tên thư mục mod, lớp ModMain.
namespace MOD_QcbhMod
{
    // Thay cho khung MelonLoader: Unity gọi Update/OnGUI của component này mỗi khung hình.
    public class QcbhDriver : MonoBehaviour
    {
        public QcbhDriver(IntPtr ptr) : base(ptr) { }

        public void Update() { ModMain.Tick(); }
        public void OnGUI() { ModMain.Gui(); }
        public void OnApplicationQuit() { ModMain.Quit(); }
    }

    public class ModMain
    {
        private static MyQcbhMod.Mod inst;
        private static bool ready;
        private static bool driverOk;
        private static int errCount;

        public void Init()
        {
            MelonLoader.MelonLog.Write("MSG", "MOD_QcbhMod Init");
            try
            {
                // Tạo sẵn files/MelonLoader/Mods/PC_Mods để mod tìm thấy.
                try
                {
                    Directory.CreateDirectory(Path.Combine(MelonLoader.Utils.MelonEnvironment.ModsDirectory, "PC_Mods"));
                }
                catch { }

                inst = new MyQcbhMod.Mod();
                inst.HarmonyInstance = new HarmonyLib.Harmony("MOD_QcbhMod");
                driverOk = InstallDriver();
                inst.OnInitializeMelon();
                ready = true;
                MelonLoader.MelonLog.Write("MSG", "MOD_QcbhMod nạp xong, driver=" + driverOk);
            }
            catch (Exception ex)
            {
                MelonLoader.MelonLog.Write("ERR", "MOD_QcbhMod Init lỗi: " + ex);
            }
        }

        public void Destroy()
        {
            Quit();
        }

        // Nếu không gắn được component thì dùng nhịp gọi của game (khi đó không có giao diện IMGUI).
        public void OnUpdate()
        {
            if (!driverOk) Tick();
        }

        private static bool InstallDriver()
        {
            try
            {
                ClassInjector.RegisterTypeInIl2Cpp<QcbhDriver>();
                GameObject go = new GameObject("MOD_QcbhMod.Driver");
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.hideFlags = HideFlags.HideAndDontSave;
                go.AddComponent<QcbhDriver>();
                return true;
            }
            catch (Exception ex)
            {
                MelonLoader.MelonLog.Write("ERR", "Không gắn được driver giao diện: " + ex);
                return false;
            }
        }

        internal static void Tick()
        {
            if (!ready || inst == null) return;
            try { inst.OnUpdate(); }
            catch (Exception ex) { Fail("OnUpdate", ex); }
        }

        internal static void Gui()
        {
            if (!ready || inst == null) return;
            try { inst.OnGUI(); }
            catch (Exception ex) { Fail("OnGUI", ex); }
        }

        internal static void Quit()
        {
            if (!ready || inst == null) return;
            ready = false;
            try { inst.OnApplicationQuit(); }
            catch (Exception ex) { Fail("Quit", ex); }
        }

        private static void Fail(string where, Exception ex)
        {
            errCount++;
            if (errCount <= 5) MelonLoader.MelonLog.Write("ERR", where + " lỗi: " + ex);
        }
    }
}
#endif
