using System;
using System.Collections.Generic;
using System.Reflection;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace MyQcbhMod
{
    // Chặn chạm xuyên qua giao diện của mod xuống giao diện game phía sau.
    // Giao diện mod vẽ bằng IMGUI nên không "ăn" sự kiện của EventSystem (uGUI) của game.
    // Cách làm: khi cần chặn, tắt tạm các BaseInputModule đang bật (EventSystem.current vẫn còn,
    // nên game gọi IsPointerOverGameObject() không bị lỗi); nhả ra là bật lại đúng những cái đã tắt.
    internal static class InputBlock
    {
        public static bool Blocked;
        public static string Status = "chưa gắn";

        // Do Mod.cs đặt: kiểm tra 1 điểm (tọa độ GUI, gốc trên-trái) có nằm trong nút Mod / bảng Mod không.
        public static Func<Vector2, bool> InsideTest;

        private static Action<string> log;
        [ThreadStatic] private static bool reading;
        private static int cacheFrame = -1;
        private static bool cacheInside;
        private static bool loggedEs, loggedInput;
        private static bool captured;
        private static float releaseAt = -1f;

        // Cú chạm này bắt đầu trong giao diện mod: giữ chặn cho tới khi nhấc tay hẳn (kể cả sau khi bảng đã đóng).
        public static void Capture()
        {
            captured = true;
            releaseAt = -1f;
        }

        // Gọi mỗi frame: down = có ngón tay/chuột đang giữ.
        public static void Tick(bool down)
        {
            if (!captured) return;
            if (down)
            {
                releaseAt = -1f;
                return;
            }
            float now = Time.realtimeSinceStartup;
            if (releaseAt < 0f) releaseAt = now + 0.35f;
            else if (now >= releaseAt)
            {
                captured = false;
                releaseAt = -1f;
            }
        }

        private static readonly List<Behaviour> disabled = new List<Behaviour>();
        private static Type moduleType;
        private static bool init;
        private static float nextRescan;

        // Đọc con trỏ qua UnityEngine.Input (reflection: libs không có InputLegacyModule).
        private static Type inputType;
        private static PropertyInfo pTouchCount, pMousePos;
        private static MethodInfo mGetTouch, mGetMouseButton;
        private static bool inputOk = true;

        private static void Init()
        {
            if (init) return;
            init = true;
            moduleType = RuntimeFixes.FindType("UnityEngine.EventSystems.BaseInputModule");
            inputType = RuntimeFixes.FindType("UnityEngine.Input");
            if (inputType != null)
            {
                pTouchCount = inputType.GetProperty("touchCount", BindingFlags.Public | BindingFlags.Static);
                pMousePos = inputType.GetProperty("mousePosition", BindingFlags.Public | BindingFlags.Static);
                mGetTouch = inputType.GetMethod("GetTouch", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(int) }, null);
                mGetMouseButton = inputType.GetMethod("GetMouseButton", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(int) }, null);
            }
            if (pTouchCount == null || pMousePos == null || mGetTouch == null || mGetMouseButton == null) inputOk = false;
        }

        // Vị trí con trỏ (tọa độ màn hình, gốc dưới-trái) nếu đang chạm/bấm.
        public static bool GetPointer(out Vector2 pos)
        {
            pos = Vector2.zero;
            Init();
            if (!inputOk) return false;
            reading = true;   // đọc của chính mod: không bị các hook bên dưới chặn
            try
            {
                int tc = Convert.ToInt32(pTouchCount.GetValue(null, null));
                if (tc > 0)
                {
                    object t = mGetTouch.Invoke(null, new object[] { 0 });
                    PropertyInfo pp = t.GetType().GetProperty("position", BindingFlags.Public | BindingFlags.Instance);
                    pos = (Vector2)pp.GetValue(t, null);
                    return true;
                }
                if ((bool)mGetMouseButton.Invoke(null, new object[] { 0 }))
                {
                    Vector3 mp = (Vector3)pMousePos.GetValue(null, null);
                    pos = new Vector2(mp.x, mp.y);
                    return true;
                }
                return false;
            }
            catch
            {
                inputOk = false;   // Input cũ bị tắt: bỏ phát hiện sớm, vẫn chặn theo sự kiện IMGUI
                return false;
            }
            finally
            {
                reading = false;
            }
        }

        // Ngón tay đang đặt trong vùng giao diện mod ngay tại frame này?
        private static bool InsideNow()
        {
            int f = Time.frameCount;
            if (f == cacheFrame) return cacheInside;
            cacheFrame = f;
            cacheInside = false;
            if (InsideTest == null) return false;
            Vector2 p;
            if (GetPointer(out p))
            {
                float s = Mathf.Clamp(Screen.height / 540f, 1.2f, 4f);
                cacheInside = InsideTest(new Vector2(p.x / s, (Screen.height - p.y) / s));
            }
            return cacheInside;
        }

        // Có nên giấu cú chạm này khỏi game không (bảng đang mở, đang giữ nút, hoặc đang chạm vào vùng mod).
        public static bool ShouldBlock()
        {
            if (reading) return false;
            return Blocked || captured || InsideNow();
        }

        private static void Log(string s)
        {
            if (log != null) log(s);
        }

        // Chặn ngay tại chỗ game đọc cú chạm: EventSystem.Update (uGUI) và Input.* (game đọc trực tiếp).
        public static void Install(HarmonyLib.Harmony h, Action<string> logger)
        {
            log = logger;
            Init();
            int es = 0, inp = 0;
            try
            {
                Type est = RuntimeFixes.FindType("UnityEngine.EventSystems.EventSystem");
                MethodInfo upd = est == null ? null : est.GetMethod("Update",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                if (upd != null)
                {
                    h.Patch(upd, new HarmonyLib.HarmonyMethod(typeof(InputBlock).GetMethod("PreEsUpdate", BindingFlags.Static | BindingFlags.NonPublic)));
                    es = 1;
                }
            }
            catch (Exception ex)
            {
                Log("Chặn chạm: không gắn được EventSystem.Update: " + ex.Message);
            }

            try
            {
                if (inputType != null)
                {
                    MethodInfo postB = typeof(InputBlock).GetMethod("PostBool", BindingFlags.Static | BindingFlags.NonPublic);
                    MethodInfo postI = typeof(InputBlock).GetMethod("PostInt", BindingFlags.Static | BindingFlags.NonPublic);
                    foreach (MethodInfo m in inputType.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
                    {
                        string n = m.Name;
                        try
                        {
                            if ((n == "GetMouseButtonDown" || n == "GetMouseButton" || n == "GetMouseButtonUp") && m.ReturnType == typeof(bool))
                            {
                                h.Patch(m, null, new HarmonyLib.HarmonyMethod(postB));
                                inp++;
                            }
                            else if (n == "get_touchCount")
                            {
                                h.Patch(m, null, new HarmonyLib.HarmonyMethod(postI));
                                inp++;
                            }
                        }
                        catch (Exception ex)
                        {
                            Log("Chặn chạm: không gắn được Input." + n + ": " + ex.Message);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log("Chặn chạm: lỗi gắn Input: " + ex.Message);
            }
            Status = "EventSystem:" + es + " Input:" + inp;
            Log("Chặn chạm: đã gắn (EventSystem " + es + ", Input " + inp + " hàm)");
        }

        // Bỏ qua cả EventSystem.Update khi cú chạm thuộc về mod.
        private static bool PreEsUpdate()
        {
            if (!ShouldBlock()) return true;
            if (!loggedEs)
            {
                loggedEs = true;
                Log("Chặn chạm: đã chặn EventSystem của game (lần đầu)");
            }
            return false;
        }

        private static void PostBool(ref bool __result)
        {
            if (!__result || !ShouldBlock()) return;
            __result = false;
            if (!loggedInput)
            {
                loggedInput = true;
                Log("Chặn chạm: game đọc chạm trực tiếp qua Input và đã bị chặn (lần đầu)");
            }
        }

        private static void PostInt(ref int __result)
        {
            if (__result > 0 && ShouldBlock()) __result = 0;
        }

        private static void DisableModules()
        {
            Init();
            if (moduleType == null) return;
            var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(moduleType));
            foreach (UnityEngine.Object o in arr)
            {
                try
                {
                    Behaviour b = o.TryCast<Behaviour>();
                    if (b == null || !b.enabled || !b.gameObject.activeInHierarchy) continue;
                    b.enabled = false;
                    disabled.Add(b);
                }
                catch { }
            }
        }

        public static void Set(bool block)
        {
            try
            {
                if (block)
                {
                    float now = Time.realtimeSinceStartup;
                    if (!Blocked)
                    {
                        DisableModules();
                        Blocked = true;
                        nextRescan = now + 1f;
                    }
                    else if (now >= nextRescan)
                    {
                        nextRescan = now + 1f;
                        DisableModules();   // EventSystem mới (đổi cảnh) cũng bị chặn
                    }
                }
                else if (Blocked)
                {
                    for (int i = 0; i < disabled.Count; i++)
                    {
                        try
                        {
                            if (disabled[i] != null) disabled[i].enabled = true;
                        }
                        catch { }
                    }
                    disabled.Clear();
                    Blocked = false;
                }
            }
            catch { }
        }

        public static void Release()
        {
            Set(false);
        }
    }
}
