using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;

[assembly: MelonInfo(typeof(MyQcbhMod.Mod), "MyQcbhMod", "0.17.0", "Ban")]
[assembly: MelonGame(null, null)]

namespace MyQcbhMod
{
    // Giao dien kieu "giay do + vien ngoc/vang": tab, danh sach mod ben trai, nhat ky ben phai.
    public class Mod : MelonMod
    {
        private class ModRow
        {
            public string Name;
            public string Tag;
            public string Dir;
            public bool CanPort;
            public bool NeedFw;
            public bool HasPorted;
            public bool Enabled = true;
        }

        private Rect btn = new Rect(30f, 220f, 120f, 56f);
        private bool open;
        private bool pressing;
        private Rect panelRect;
        private bool moved;
        private Vector2 pressPos;

        private string pcModsDir = "";
        private readonly List<ModRow> rows = new List<ModRow>();
        private readonly List<ModRow> archives = new List<ModRow>();
        private string status = "";
        private string lastMsg = "";
        private volatile string portMsg = "";
        private volatile bool porting;
        private volatile bool needRescan;
        private string exportDir = "";
        private int page;
        private int zipCount;
        private readonly List<ModRow> installed = new List<ModRow>();
        private int instScroll;
        private int studioScroll;
        private int dressScroll;
        private readonly List<ModRow> dressRows = new List<ModRow>();
        private readonly List<ModRow> studioRows = new List<ModRow>();
        private string confirmGo = "";
        private string cfgPath = "";
        private bool autoDeletePc;

        private int tab;
        private int modScroll;
        private int zipScroll;
        private int logScroll;
        private bool logStick = true;
        private readonly List<string> logLines = new List<string>();
        private readonly object logLock = new object();

        // Style va texture (tao 1 lan trong OnGUI)
        private bool stylesBroken;
        private Texture2D texFrame, texGold, texParch, texRow, texBtn, texBtnHot, texTabOn;
        private GUIStyle stFrame, stGold, stParch, stRowBg, stBtn, stTabOn;
        private GUIStyle stTitle, stLabel, stSmall, stLog, stBtnText, stBtnTextDark;

        public override void OnInitializeMelon()
        {
            pcModsDir = FindPcModsDir();
            exportDir = FindExportDir();
            try
            {
                if (!string.IsNullOrEmpty(pcModsDir))
                    cfgPath = Path.GetFullPath(Path.Combine(pcModsDir, "..", "MyQcbhMod.cfg"));
            }
            catch { }
            LoadConfig();
            try
            {
                if (!string.IsNullOrEmpty(pcModsDir))
                    AlphaVideo.Root = Path.GetFullPath(Path.Combine(pcModsDir, "..", "MyQcbhAlpha"));
            }
            catch { }
            AlphaVideo.Install(AddLog, HarmonyInstance);
            RuntimeFixes.Install(HarmonyInstance, AddLog);
            NpcObserver.Install(HarmonyInstance, AddLog);
            PinkFix.Install(HarmonyInstance, AddLog);
            InputBlock.InsideTest = g => btn.Contains(g) || (open && panelRect.Contains(g));
            InputBlock.Install(HarmonyInstance, AddLog);
            try
            {
                if (!string.IsNullOrEmpty(cfgPath))
                    BodyHide.Install(HarmonyInstance, AddLog, Path.Combine(Path.GetDirectoryName(cfgPath), "MyQcbhHideHead.txt"));
            }
            catch (Exception bex)
            {
                AddLog("Ẩn đầu lỗi khởi tạo: " + bex.Message);
            }
            try
            {
                if (!string.IsNullOrEmpty(cfgPath))
                    NpcStudio.Install(HarmonyInstance, AddLog,
                        Path.Combine(Path.GetDirectoryName(cfgPath), "MyQcbhNpcStudio.txt"),
                        Path.Combine(Path.GetDirectoryName(cfgPath), "MyQcbhNpcImages"));
                NpcStudio.ScanBodies(exportDir);
            }
            catch (Exception nex)
            {
                AddLog("NPC Studio lỗi khởi tạo: " + nex.Message);
            }
            try
            {
                if (!string.IsNullOrEmpty(cfgPath))
                    Translator.Install(HarmonyInstance, AddLog, Path.GetDirectoryName(cfgPath));
            }
            catch (Exception tex)
            {
                AddLog("Dịch tự động lỗi khởi tạo: " + tex.Message);
            }
            LoggerInstance.Msg("MyQcbhMod da nap. PC_Mods = " + pcModsDir + " | ModExportData = " + exportDir);
            AddLog("Đã nạp MyQcbhMod v0.17.0");
            AddLog("PC_Mods: " + ShortPath(pcModsDir));
            Scan();
        }

        public override void OnUpdate()
        {
            RuntimeFixes.Tick();
            AlphaVideo.Tick();
            NpcStudio.Tick();
            Translator.Tick();
            PinkFix.Tick();
            BodyHide.Tick();
            UpdateInputBlock();
        }

        public override void OnApplicationQuit()
        {
            InputBlock.Release();
        }

        // Chặn chạm xuyên qua nút Mod / bảng Mod xuống giao diện game phía sau.
        private void UpdateInputBlock()
        {
            Vector2 p;
            bool inside = false;
            bool down = InputBlock.GetPointer(out p);
            if (down)
            {
                float s = Mathf.Clamp(Screen.height / 540f, 1.2f, 4f);
                Vector2 g = new Vector2(p.x / s, (Screen.height - p.y) / s);
                inside = btn.Contains(g) || (open && panelRect.Contains(g));
            }
            if (inside) InputBlock.Capture();
            InputBlock.Tick(down);
            InputBlock.Set(open || pressing || inside);
        }

        private bool guiErrorLogged;

        public override void OnGUI()
        {
            try
            {
                DrawAll();
            }
            catch (Exception ex)
            {
                if (!guiErrorLogged)
                {
                    guiErrorLogged = true;
                    LoggerInstance.Error("Loi ve giao dien: " + ex);
                }
            }
        }

        private void DrawAll()
        {
            EnsureStyles();
            if (needRescan)
            {
                needRescan = false;
                Scan();
            }

            float s = Mathf.Clamp(Screen.height / 540f, 1.2f, 4f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1f));
            float sw = Screen.width / s;
            float sh = Screen.height / s;

            btn.x = Mathf.Clamp(btn.x, 0f, Mathf.Max(0f, sw - btn.width));
            btn.y = Mathf.Clamp(btn.y, 0f, Mathf.Max(0f, sh - btn.height));
            // Cú chạm bắt đầu trong nút Mod / bảng Mod: giữ chặn cho tới khi nhấc tay.
            // Phải xét TRƯỚC khi các nút (Đóng...) đổi trạng thái "open".
            Event ge = Event.current;
            if (ge != null && ge.type == EventType.MouseDown &&
                (btn.Contains(ge.mousePosition) || (open && panelRect.Contains(ge.mousePosition))))
                InputBlock.Capture();

            HandleButton(sw, sh);

            string floatText = open ? "ĐÓNG" : "MOD";
            if (stGold != null && stBtn != null && stBtnText != null)
            {
                Box(Expand(btn, 3f), "", stGold);
                Box(btn, "", stBtn);
                CenterText(btn, floatText, stBtnText);
            }
            else
            {
                GUI.Box(btn, floatText);
            }

            if (open) DrawPanel(sw, sh);

            InputBlock.Set(open || pressing);
        }

        // ---------- Nhat ky ----------

        private static List<string> Wrap(string s, int max)
        {
            List<string> res = new List<string>();
            while (s.Length > max)
            {
                int cut = s.LastIndexOf(' ', max);
                if (cut < max / 2) cut = max;
                res.Add(s.Substring(0, cut));
                s = s.Substring(cut).TrimStart();
            }
            res.Add(s);
            return res;
        }

        private bool logFileReady;

        // Ghi thêm ra file MyQcbhMod.log (cạnh thư mục Mods) để gửi lại khi báo lỗi.
        private void AppendLogFile(string line)
        {
            try
            {
                if (string.IsNullOrEmpty(cfgPath)) return;
                string path = Path.Combine(Path.GetDirectoryName(cfgPath), "MyQcbhMod.log");
                if (!logFileReady)
                {
                    logFileReady = true;
                    FileInfo fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 300 * 1024) fi.Delete();
                    File.AppendAllText(path, "\n=== Phiên mới " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===\n");
                }
                File.AppendAllText(path, line + "\n");
            }
            catch { }
        }

        private void AddLog(string msg)
        {
            AppendLogFile(DateTime.Now.ToString("HH:mm:ss") + "  " + msg);
            string stamp = DateTime.Now.ToString("HH:mm:ss") + "  ";
            lock (logLock)
            {
                List<string> parts = Wrap(msg, 40);
                for (int i = 0; i < parts.Count; i++)
                    logLines.Add((i == 0 ? stamp : "            ") + parts[i]);
                if (logLines.Count > 400) logLines.RemoveRange(0, logLines.Count - 400);
                logStick = true;
            }
        }

        // ---------- Style ----------

        private static Texture2D MakeTex(Color c)
        {
            var t = new Texture2D(2, 2);
            for (int x = 0; x < 2; x++)
                for (int y = 0; y < 2; y++)
                    t.SetPixel(x, y, c);
            t.Apply();
            t.hideFlags = HideFlags.HideAndDontSave;
            return t;
        }

        private static void SetBg(GUIStyle st, Texture2D normal, Texture2D hover)
        {
            st.normal.background = normal;
            st.focused.background = normal;
            st.hover.background = hover;
            st.active.background = hover;
            st.border = new RectOffset(0, 0, 0, 0);
        }

        private static void SetText(GUIStyle st, Color c)
        {
            st.normal.textColor = c;
            st.focused.textColor = c;
            st.hover.textColor = c;
            st.active.textColor = c;
        }

        private void EnsureStyles()
        {
            if (stylesBroken) return;
            try
            {
                if (stFrame != null && texFrame != null) return;

                texFrame = MakeTex(new Color(0.07f, 0.25f, 0.24f, 1f));   // ngoc dam
                texGold = MakeTex(new Color(0.79f, 0.64f, 0.29f, 1f));    // vang
                texParch = MakeTex(new Color(0.92f, 0.87f, 0.77f, 1f));   // giay do
                texRow = MakeTex(new Color(0.96f, 0.93f, 0.84f, 1f));
                texBtn = MakeTex(new Color(0.12f, 0.48f, 0.43f, 1f));
                texBtnHot = MakeTex(new Color(0.17f, 0.58f, 0.52f, 1f));
                texTabOn = MakeTex(new Color(0.89f, 0.73f, 0.31f, 1f));

                stFrame = new GUIStyle(); SetBg(stFrame, texFrame, texFrame);
                stGold = new GUIStyle(); SetBg(stGold, texGold, texGold);
                stParch = new GUIStyle(); SetBg(stParch, texParch, texParch);
                stRowBg = new GUIStyle(); SetBg(stRowBg, texRow, texRow);
                stBtn = new GUIStyle(); SetBg(stBtn, texBtn, texBtnHot);
                stTabOn = new GUIStyle(); SetBg(stTabOn, texTabOn, texTabOn);

                Color ink = new Color(0.17f, 0.13f, 0.09f, 1f);
                Color muted = new Color(0.36f, 0.30f, 0.20f, 1f);

                stTitle = new GUIStyle(); stTitle.fontSize = 24; SetText(stTitle, new Color(0.95f, 0.84f, 0.54f, 1f));
                stLabel = new GUIStyle(); stLabel.fontSize = 19; stLabel.richText = true; SetText(stLabel, ink);
                stSmall = new GUIStyle(); stSmall.fontSize = 15; stSmall.richText = true; SetText(stSmall, muted);
                stLog = new GUIStyle(); stLog.fontSize = 16; SetText(stLog, ink);
                stBtnText = new GUIStyle(); stBtnText.fontSize = 18; SetText(stBtnText, Color.white);
                stBtnTextDark = new GUIStyle(); stBtnTextDark.fontSize = 18; SetText(stBtnTextDark, ink);
            }
            catch (Exception ex)
            {
                stylesBroken = true;
                LoggerInstance.Error("Khong tao duoc style, dung giao dien mac dinh: " + ex);
            }
        }

        // Cat ten dai cho vua o (uoc luong theo co chu).
        private static string Fit(string t, float width, float fontSize)
        {
            int max = (int)(width / (fontSize * 0.55f));
            if (max < 4) max = 4;
            return t.Length > max ? t.Substring(0, max - 2) + ".." : t;
        }

        private static Rect Expand(Rect r, float d)
        {
            return new Rect(r.x - d, r.y - d, r.width + 2f * d, r.height + 2f * d);
        }

        // Neu style loi thi tu dong dung kieu mac dinh.
        private static void Box(Rect r, string t, GUIStyle st)
        {
            if (st != null) GUI.Box(r, t, st); else GUI.Box(r, t);
        }

        private static void Lbl(Rect r, string t, GUIStyle st)
        {
            if (st != null) GUI.Label(r, t, st); else GUI.Label(r, t);
        }

        private static void CenterText(Rect r, string t, GUIStyle txt)
        {
            if (txt == null)
            {
                GUI.Label(r, t);
                return;
            }
            Vector2 sz = txt.CalcSize(new GUIContent(t));
            GUI.Label(new Rect(r.x + (r.width - sz.x) / 2f, r.y + (r.height - sz.y) / 2f,
                               sz.x + 8f, sz.y + 2f), t, txt);
        }

        private static bool Btn(Rect r, string t, GUIStyle bg, GUIStyle txt)
        {
            if (bg == null || txt == null) return GUI.Button(r, t);
            bool clicked = GUI.Button(r, "", bg);
            CenterText(r, t, txt);
            return clicked;
        }

        // Nut co vien vang. active = tab dang chon (nen vang, chu toi).
        private bool GBtn(Rect r, string t, bool active)
        {
            if (stGold == null) return GUI.Button(r, t);
            Box(Expand(r, 2f), "", stGold);
            return Btn(r, t, active ? stTabOn : stBtn, active ? stBtnTextDark : stBtnText);
        }

        // ---------- Nut noi ----------

        // Keo de di chuyen, cham nhanh de mo/dong bang.
        private void HandleButton(float sw, float sh)
        {
            Event e = Event.current;
            if (e == null) return;
            Vector2 m = e.mousePosition;

            switch (e.type)
            {
                case EventType.MouseDown:
                    if (btn.Contains(m))
                    {
                        pressing = true;
                        moved = false;
                        pressPos = m;
                        e.Use();
                    }
                    break;

                case EventType.MouseDrag:
                    if (pressing)
                    {
                        if (!moved && (m - pressPos).magnitude > 8f) moved = true;
                        if (moved)
                        {
                            btn.x = Mathf.Clamp(m.x - btn.width / 2f, 0f, sw - btn.width);
                            btn.y = Mathf.Clamp(m.y - btn.height / 2f, 0f, sh - btn.height);
                        }
                        e.Use();
                    }
                    break;

                case EventType.MouseUp:
                    if (pressing)
                    {
                        pressing = false;
                        if (!moved)
                        {
                            open = !open;
                            if (open)
                            {
                                lastMsg = "";
                                Scan();
                            }
                        }
                        else
                        {
                            SaveConfig();
                        }
                        e.Use();
                    }
                    break;
            }
        }

        // ---------- Bang chinh ----------

        private void DrawCorner(float cx, float cy)
        {
            Box(new Rect(cx, cy, 26f, 26f), "", stGold);
            Box(new Rect(cx + 4f, cy + 4f, 18f, 18f), "", stFrame);
            Box(new Rect(cx + 9f, cy + 9f, 8f, 8f), "", stGold);
        }

        private void DrawPanel(float sw, float sh)
        {
            float w = Mathf.Min(1000f, sw - 24f);
            float h = Mathf.Min(500f, sh - 16f);
            float x = (sw - w) / 2f;
            float y = (sh - h) / 2f;
            panelRect = new Rect(x - 4f, y - 4f, w + 8f, h + 8f);

            // Khung: vien ngoc dam - vien vang - nen giay do, 4 goc trang tri
            Box(new Rect(x, y, w, h), "", stFrame);
            Box(new Rect(x + 6f, y + 6f, w - 12f, h - 12f), "", stGold);
            Box(new Rect(x + 9f, y + 9f, w - 18f, h - 18f), "", stParch);
            Box(new Rect(x + 9f, y + 9f, w - 18f, 54f), "", stFrame);
            DrawCorner(x - 2f, y - 2f);
            DrawCorner(x + w - 24f, y - 2f);
            DrawCorner(x - 2f, y + h - 24f);
            DrawCorner(x + w - 24f, y + h - 24f);

            Lbl(new Rect(x + 34f, y + 18f, w - 200f, 36f), "MYQCBHMOD  ·  KHO PC_MODS", stTitle);
            Lbl(new Rect(x + w - 120f, y + 24f, 90f, 24f), "v0.17.0", stSmall);

            // Hang tab + nut goc phai
            float ty = y + 76f;
            string[] tabs = { "Chuyển đổi", "Giải nén", "Đã cài", "NPC Studio", "Cài đặt", "Dịch", "Y phục" };
            for (int i = 0; i < tabs.Length; i++)
            {
                if (GBtn(new Rect(x + 30f + i * 100f, ty, 96f, 42f), tabs[i], tab == i)) tab = i;
            }
            if (GBtn(new Rect(x + w - 30f - 100f, ty, 100f, 42f), "Đóng", false))
            {
                open = false;
                return;
            }
            if (GBtn(new Rect(x + w - 30f - 100f - 8f - 120f, ty, 120f, 42f), "Quét lại", false))
            {
                lastMsg = "";
                if (!porting) portMsg = "";
                Scan();
                AddLog("Đã quét lại PC_Mods");
            }

            // Vung noi dung
            float cy = y + 128f;
            float by = y + h - 72f;
            float innerW = w - 60f;
            float lw = innerW * 0.52f;
            float lx = x + 30f;
            float rx = lx + lw + 14f;
            float rw = innerW - lw - 14f;
            float listY = cy + 26f;
            float listH = by - listY - 8f;

            if (tab == 0)
            {
                Lbl(new Rect(lx, cy, lw, 24f), "MOD TRONG PC_MODS (" + rows.Count + ")", stLabel);
                Lbl(new Rect(rx, cy, rw, 24f), "NHẬT KÝ", stLabel);
                DrawList(new Rect(lx, listY, lw, listH), rows, 1, ref modScroll);
                DrawLog(new Rect(rx, listY, rw, listH));
            }
            else if (tab == 1)
            {
                Lbl(new Rect(lx, cy, lw, 24f), "FILE NÉN TRONG PC_MODS (" + archives.Count + ")", stLabel);
                Lbl(new Rect(rx, cy, rw, 24f), "NHẬT KÝ", stLabel);
                DrawList(new Rect(lx, listY, lw, listH), archives, 0, ref zipScroll);
                DrawLog(new Rect(rx, listY, rw, listH));
            }
            else if (tab == 2)
            {
                Lbl(new Rect(lx, cy, lw, 24f), "MOD ĐÃ CÀI (" + installed.Count + ")", stLabel);
                Lbl(new Rect(rx, cy, rw, 24f), "NHẬT KÝ", stLabel);
                DrawList(new Rect(lx, listY, lw, listH), installed, 2, ref instScroll);
                DrawLog(new Rect(rx, listY, rw, listH));
            }
            else if (tab == 3)
            {
                Lbl(new Rect(lx, cy, lw, 24f), "NPC VỪA XEM (mới nhất ở trên)", stLabel);
                Lbl(new Rect(rx, cy, rw, 24f), "NHẬT KÝ", stLabel);

                studioRows.Clear();
                for (int si = 0; si < NpcStudio.Recent.Count; si++)
                {
                    NpcStudio.Seen sn = NpcStudio.Recent[si];
                    ModRow sr = new ModRow();
                    sr.Name = (sn.Name.Length > 0 ? sn.Name + " · " : "") + sn.Id;
                    sr.Dir = sn.Id;
                    sr.Tag = (si == 0 ? "[mới nhất] " : "") + "body gốc " + sn.Body + "  →  " + NpcStudio.LabelOf(sn.Id);
                    studioRows.Add(sr);
                }
                DrawList(new Rect(lx, listY, lw, listH), studioRows, 3, ref studioScroll);
                DrawLog(new Rect(rx, listY, rw, listH));
            }
            else if (tab == 6)
            {
                Lbl(new Rect(lx, cy, lw - 330f, 24f), "Y PHỤC VỪA XEM", stLabel);
                Lbl(new Rect(rx, cy, rw, 24f), "NHẬT KÝ", stLabel);

                // Nút lớn cho y phục đang hiện trên màn hình (dòng trên cùng) + bỏ ẩn tất cả.
                if (BodyHide.Recent.Count > 0)
                {
                    int cur = BodyHide.Recent[0];
                    if (GBtn(new Rect(lx + lw - 330f, cy - 4f, 250f, 32f),
                        (BodyHide.IsHidden(cur) ? "Hiện đầu: y phục đang xem" : "Ẩn đầu: y phục đang xem"), false))
                        BodyHide.Toggle(cur);
                }
                if (GBtn(new Rect(lx + lw - 76f, cy - 4f, 70f, 32f), "Bỏ hết", false))
                    BodyHide.ClearAll();

                dressRows.Clear();
                ModRow autoRow = new ModRow();
                autoRow.Name = "Tự ẩn đầu cho MỌI y phục mod";
                autoRow.Dir = "auto";
                autoRow.Enabled = BodyHide.AutoMod;
                autoRow.Tag = "áp dụng cho y phục có mã body từ 9 chữ số  ·  " + (BodyHide.AutoMod ? "đang bật" : "đang tắt");
                dressRows.Add(autoRow);
                for (int di = 0; di < BodyHide.Recent.Count; di++)
                {
                    int bid = BodyHide.Recent[di];
                    ModRow dr = new ModRow();
                    string dname = BodyHide.NameOf(bid);
                    bool keyLike = dname.Length == 0 || dname.IndexOf('_') >= 0;   // "common_yifu" chỉ là nhãn loại
                    dr.Name = (di == 0 ? "[đang xem] " : "") + "body " + bid + (keyLike ? "" : "  ·  " + dname);
                    dr.Dir = bid.ToString();
                    dr.Enabled = BodyHide.IsHidden(bid);
                    dr.Tag = (bid >= 100000000 ? "y phục mod" : "y phục gốc") + "  ·  " + (dr.Enabled ? "đang ẩn đầu" : "bình thường");
                    dressRows.Add(dr);
                }
                DrawList(new Rect(lx, listY, lw, listH), dressRows, 4, ref dressScroll);
                DrawLog(new Rect(rx, listY, rw, listH));
            }
            else if (tab == 5)
            {
                Lbl(new Rect(lx, cy, innerW, 24f), "DỊCH TỰ ĐỘNG SANG TIẾNG VIỆT", stLabel);
                Lbl(new Rect(lx + 14f, listY + 8f, innerW - 28f, 24f), "Trạng thái: " + Translator.Status, stSmall);
                Lbl(new Rect(lx + 14f, listY + 32f, innerW - 28f, 24f),
                    "Dịch vụ: " + Translator.ProviderName + "  ·  đã dịch: " + Translator.Translated +
                    "  ·  lỗi: " + Translator.Failed + "  ·  bộ nhớ: " + Translator.CacheCount, stSmall);
                Lbl(new Rect(lx + 14f, listY + 56f, innerW - 28f, 24f),
                    "Lỗi gần nhất: " + (Translator.LastError.Length > 0 ? Translator.LastError : "không"), stSmall);

                if (GBtn(new Rect(lx + 14f, listY + 100f, 300f, 44f), "Dịch tự động: " + (Translator.Enabled ? "Bật" : "Tắt"), false))
                {
                    Translator.Enabled = !Translator.Enabled;
                    SaveConfig();
                    AddLog("Dịch tự động: " + (Translator.Enabled ? "Bật (chữ trung/nhật/hàn/anh sẽ được gửi đi dịch)" : "Tắt"));
                }
                if (GBtn(new Rect(lx + 322f, listY + 100f, 300f, 44f), "Xóa bộ nhớ dịch", false))
                {
                    Translator.ClearCache();
                }
                Lbl(new Rect(lx + 14f, listY + 160f, innerW - 28f, 24f), "Chữ của game được gửi tới dịch vụ dịch qua mạng (cần internet).", stSmall);
                Lbl(new Rect(lx + 14f, listY + 184f, innerW - 28f, 24f), "Đổi dịch vụ hoặc khóa API: sửa file MyQcbhTranslate.txt (cạnh MyQcbhMod.log).", stSmall);
            }
            else
            {
                Lbl(new Rect(lx, cy, innerW, 24f), "THÔNG TIN & CÀI ĐẶT", stLabel);
                Rect box = new Rect(lx, listY, innerW, listH);
                Box(box, "", stFrame);
                Box(Expand(box, -2f), "", stParch);
                Lbl(new Rect(lx + 14f, listY + 8f, innerW - 28f, 22f), "PC_Mods: " + (string.IsNullOrEmpty(pcModsDir) ? "(chưa tìm thấy)" : pcModsDir), stSmall);
                Lbl(new Rect(lx + 14f, listY + 30f, innerW - 28f, 22f), "ModExportData: " + (string.IsNullOrEmpty(exportDir) ? "(chưa tìm thấy)" : exportDir), stSmall);
                Lbl(new Rect(lx + 14f, listY + 52f, innerW - 28f, 20f), "Hook asset: " + RuntimeFixes.HookStatus + "  ·  LoadFromFile: " + RuntimeFixes.BundleHookStatus +
                    "  ·  ảnh đã giảm: " + RuntimeFixes.DownscaledCount + "  ·  đã sửa hồng: " + RuntimeFixes.FixedCount, stSmall);
                Lbl(new Rect(lx + 14f, listY + 72f, innerW - 28f, 20f), "Alpha video: " + AlphaVideo.Status, stSmall);

                string dsText = RuntimeFixes.DownscaleMax <= 0 ? "Gốc" : RuntimeFixes.DownscaleMax + "px";
                if (GBtn(new Rect(lx + 14f, listY + 102f, 300f, 40f), "Giảm ảnh: " + dsText, false))
                {
                    int cur = RuntimeFixes.DownscaleMax;
                    RuntimeFixes.DownscaleMax = cur == 512 ? 1024 : cur == 1024 ? 2048 : cur == 2048 ? 0 : 512;
                    SaveConfig();
                    AddLog("Giảm ảnh: " + (RuntimeFixes.DownscaleMax <= 0 ? "Gốc" : RuntimeFixes.DownscaleMax + "px") + " (áp dụng từ lần nạp sau, thoát game mở lại)");
                }
                if (GBtn(new Rect(lx + 322f, listY + 102f, 300f, 40f), "Tự sửa hồng: " + (RuntimeFixes.FixPink ? "Bật" : "Tắt"), false))
                {
                    RuntimeFixes.FixPink = !RuntimeFixes.FixPink;
                    SaveConfig();
                    AddLog("Tự sửa hồng: " + (RuntimeFixes.FixPink ? "Bật" : "Tắt") + " (áp dụng từ lần nạp sau)");
                }
                if (GBtn(new Rect(lx + 630f, listY + 102f, 300f, 40f), "Tách alpha WebM: " + (AlphaVideo.Enabled ? "Bật" : "Tắt"), false))
                {
                    AlphaVideo.Enabled = !AlphaVideo.Enabled;
                    SaveConfig();
                    AddLog("Tách alpha WebM: " + (AlphaVideo.Enabled ? "Bật (port lại mod có video để tạo alpha)" : "Tắt"));
                }
                if (GBtn(new Rect(lx + 14f, listY + 148f, 300f, 40f), "Chỉ giảm ảnh mod: " + (RuntimeFixes.OnlyMod ? "Bật" : "Tắt"), false))
                {
                    RuntimeFixes.OnlyMod = !RuntimeFixes.OnlyMod;
                    SaveConfig();
                    AddLog("Chỉ giảm ảnh mod: " + (RuntimeFixes.OnlyMod ? "Bật" : "Tắt (giảm cả ảnh gốc của game)") + " (áp dụng từ lần nạp sau)");
                }
                if (GBtn(new Rect(lx + 322f, listY + 148f, 300f, 40f), "Xóa PC sau port: " + (autoDeletePc ? "Bật" : "Tắt"), false))
                {
                    autoDeletePc = !autoDeletePc;
                    SaveConfig();
                    AddLog("Xóa bản PC sau khi port: " + (autoDeletePc ? "Bật" : "Tắt"));
                }
                if (GBtn(new Rect(lx + 630f, listY + 148f, 300f, 40f), "Đổi ảnh DXT5→ETC2: " + (BundlePorter.ConvertDxt ? "Bật" : "Tắt"), false))
                {
                    BundlePorter.ConvertDxt = !BundlePorter.ConvertDxt;
                    SaveConfig();
                    AddLog("Đổi ảnh DXT5→ETC2 lúc port: " + (BundlePorter.ConvertDxt ? "Bật (nhẹ RAM hơn, port lâu hơn; cần Port lại mod)" : "Tắt"));
                }
                if (GBtn(new Rect(lx + 14f, listY + 194f, 300f, 40f), GameDump.Running ? "Đang xuất..." : "Xuất dữ liệu game", false))
                {
                    if (!GameDump.Running && !string.IsNullOrEmpty(cfgPath))
                    {
                        string dumpPath = Path.Combine(Path.GetDirectoryName(cfgPath), "MyQcbhDump.txt");
                        AddLog("Đang xuất dữ liệu game, vui lòng đợi...");
                        System.Threading.Thread th = new System.Threading.Thread(() =>
                        {
                            string r = GameDump.Run(dumpPath);
                            AddLog(r + " -> MyQcbhDump.txt");
                        });
                        th.IsBackground = true;
                        th.Start();
                    }
                }

            }

            // Thanh duoi: nut + trang thai
            if (GBtn(new Rect(lx, by + 4f, 150f, 44f), "Giải nén zip", false))
            {
                ExtractZips();
            }
            if (GBtn(new Rect(lx + 158f, by + 4f, 150f, 44f), "Xóa nhật ký", false))
            {
                lock (logLock)
                {
                    logLines.Clear();
                    logScroll = 0;
                }
            }

            float sx = lx + 316f;
            Box(new Rect(sx, by + 4f, x + w - 30f - sx, 44f), "", stFrame);
            Box(new Rect(sx + 2f, by + 6f, x + w - 30f - sx - 4f, 40f), "", stRowBg);
            int ported = 0;
            for (int i = 0; i < rows.Count; i++) if (rows[i].HasPorted) ported++;
            string line = !string.IsNullOrEmpty(portMsg)
                ? portMsg
                : "PC_Mods: " + rows.Count + " mod  ·  zip: " + zipCount + "  ·  đã port: " + ported;
            Lbl(new Rect(sx + 12f, by + 15f, x + w - 30f - sx - 24f, 24f), line, stSmall);
        }

        // Danh sach co 2 nut "Len/Xuong" ben phai (khong dung ScrollView).
        // mode: 0 = chỉ xem, 1 = Port/Cài, 2 = Bật/Tắt/Gỡ
        private void DrawList(Rect r, List<ModRow> list, int mode, ref int scroll)
        {
            Box(r, "", stFrame);
            Box(Expand(r, -2f), "", stParch);

            float trackW = 64f;
            float rowH = 62f;
            int vis = Mathf.Max(1, (int)((r.height - 12f) / (rowH + 6f)));
            if (scroll > list.Count - vis) scroll = Mathf.Max(0, list.Count - vis);
            if (scroll < 0) scroll = 0;

            float inner = r.width - trackW - 22f;
            for (int i = 0; i < vis; i++)
            {
                int idx = scroll + i;
                if (idx >= list.Count) break;
                ModRow m = list[idx];
                Rect rr = new Rect(r.x + 8f, r.y + 8f + i * (rowH + 6f), inner, rowH);
                Box(rr, "", stRowBg);

                bool showBtns = mode == 1 && m.CanPort;
                float btnsW = mode == 4 ? 120f : mode == 3 ? 230f : mode == 2 ? 160f : (showBtns ? (m.HasPorted ? 160f : 86f) : 0f);
                float labelW = inner - 16f - btnsW;
                Lbl(new Rect(rr.x + 10f, rr.y + 4f, labelW, 28f), Fit(m.Name, labelW, 19f), stLabel);
                Lbl(new Rect(rr.x + 10f, rr.y + 33f, labelW, 22f), m.Tag, stSmall);
                if (mode == 4)
                {
                    int bodyId;
                    if (m.Dir == "auto")
                    {
                        if (GBtn(new Rect(rr.x + rr.width - 118f, rr.y + 12f, 110f, 38f), m.Enabled ? "Tắt" : "Bật", false))
                            BodyHide.ToggleAuto();
                    }
                    else if (int.TryParse(m.Dir, out bodyId) &&
                        GBtn(new Rect(rr.x + rr.width - 118f, rr.y + 12f, 110f, 38f), m.Enabled ? "Hiện đầu" : "Ẩn đầu", false))
                        BodyHide.Toggle(bodyId);
                }
                if (mode == 3)
                {
                    if (GBtn(new Rect(rr.x + rr.width - 84f, rr.y + 12f, 76f, 38f), "Gốc", false)) NpcStudio.SetRule(m.Dir, 0);
                    if (GBtn(new Rect(rr.x + rr.width - 148f, rr.y + 12f, 56f, 38f), ">", false)) NpcStudio.Cycle(m.Dir, 1);
                    if (GBtn(new Rect(rr.x + rr.width - 212f, rr.y + 12f, 56f, 38f), "<", false)) NpcStudio.Cycle(m.Dir, -1);
                }
                if (mode == 2)
                {
                    if (GBtn(new Rect(rr.x + rr.width - 84f, rr.y + 12f, 76f, 38f), "Gỡ", false)) RemoveMod(m);
                    if (GBtn(new Rect(rr.x + rr.width - 158f, rr.y + 12f, 66f, 38f), m.Enabled ? "Tắt" : "Bật", false)) ToggleMod(m);
                }
                if (showBtns)
                {
                    if (GBtn(new Rect(rr.x + rr.width - 84f, rr.y + 12f, 76f, 38f), m.NeedFw ? "Thử" : "Port", false)) StartPort(m);
                    if (m.HasPorted && GBtn(new Rect(rr.x + rr.width - 158f, rr.y + 12f, 66f, 38f), "Cài", false)) StartInstall(m);
                }
            }

            float half = (r.height - 20f) / 2f;
            Rect up = new Rect(r.x + r.width - trackW - 6f, r.y + 8f, trackW, half);
            Rect dn = new Rect(up.x, up.y + half + 4f, trackW, half);
            if (GBtn(up, "Lên", false) && scroll > 0) scroll--;
            if (GBtn(dn, "Xuống", false) && scroll + vis < list.Count) scroll++;
        }

        private void DrawLog(Rect r)
        {
            Box(r, "", stFrame);
            Box(Expand(r, -2f), "", stParch);

            float trackW = 64f;
            float lineH = 22f;
            int vis = Mathf.Max(1, (int)((r.height - 12f) / lineH));

            lock (logLock)
            {
                int max = Mathf.Max(0, logLines.Count - vis);
                if (logStick)
                {
                    logScroll = max;
                    logStick = false;
                }
                if (logScroll > max) logScroll = max;
                if (logScroll < 0) logScroll = 0;
                for (int i = 0; i < vis; i++)
                {
                    int idx = logScroll + i;
                    if (idx >= logLines.Count) break;
                    Lbl(new Rect(r.x + 10f, r.y + 6f + i * lineH, r.width - trackW - 20f, lineH), logLines[idx], stLog);
                }
            }

            float half = (r.height - 20f) / 2f;
            Rect up = new Rect(r.x + r.width - trackW - 6f, r.y + 8f, trackW, half);
            Rect dn = new Rect(up.x, up.y + half + 4f, trackW, half);
            if (GBtn(up, "Lên", false)) logScroll = Mathf.Max(0, logScroll - 3);
            if (GBtn(dn, "Xuống", false)) logScroll += 3;
        }

        private static string ShortPath(string p)
        {
            if (string.IsNullOrEmpty(p)) return "(chưa tìm thấy đường dẫn PC_Mods)";
            return p.Length > 56 ? "..." + p.Substring(p.Length - 53) : p;
        }


        // ---------- Quet PC_Mods ----------

        private static bool IsModRoot(string d)
        {
            return File.Exists(Path.Combine(d, "ModConfig.json"))
                || Directory.Exists(Path.Combine(d, "ModExcel"))
                || Directory.Exists(Path.Combine(d, "ModAssets"))
                || Directory.Exists(Path.Combine(d, "ModCode"))
                || Directory.Exists(Path.Combine(d, "ModRes"));
        }

        private void Scan()
        {
            rows.Clear();
            archives.Clear();
            installed.Clear();
            page = 0;
            zipCount = 0;

            if (string.IsNullOrEmpty(pcModsDir) || !Directory.Exists(pcModsDir))
            {
                status = "Không thấy thư mục PC_Mods";
                return;
            }

            try
            {
                int modCount = 0;
                int zips = 0;

                foreach (string d in Directory.GetDirectories(pcModsDir))
                {
                    string name = Path.GetFileName(d);
                    if (name.StartsWith("_")) continue; // thu muc tam / zip da giai nen

                    bool needFw = HasFile(d, "M_Framework.dll") || HasFile(d, "MFrameNative.dll");
                    bool hasMod = IsModRoot(d);

                    string tag;
                    if (needFw && hasMod) tag = "<color=#A3262A>Cần M_Framework: bấm Thử, chỉ phần dữ liệu thường chạy được</color>";
                    else if (needFw) tag = "<color=#A3262A>CẦN M_Framework - khó port</color>";
                    else if (!hasMod) tag = "<color=#8A5A00>Không thấy file mod - có thể lồng thư mục</color>";
                    else tag = "<color=#1B6B3A>OK - có thể port</color>";

                    rows.Add(new ModRow { Name = name, Tag = tag, Dir = d, CanPort = hasMod, NeedFw = needFw,
                        HasPorted = Directory.Exists(Path.Combine(pcModsDir, "_da_port", name)) });
                    modCount++;
                }

                foreach (string f in Directory.GetFiles(pcModsDir))
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    string fn = Path.GetFileName(f);
                    if (ext == ".zip")
                    {
                        zips++;
                        archives.Add(new ModRow { Name = fn, Tag = "<color=#8A5A00>File zip - bấm \"Giải nén zip\" ở thanh dưới</color>" });
                    }
                    else if (ext == ".rar" || ext == ".7z")
                    {
                        archives.Add(new ModRow { Name = fn, Tag = "<color=#A3262A>Chưa hỗ trợ - hãy giải nén bằng ZArchiver</color>" });
                    }
                }

                ScanInstalled();
                NpcStudio.ScanBodies(exportDir);
                status = "Tìm thấy " + modCount + " mod";
                zipCount = zips;
                if (zips > 0) status += ", " + zips + " zip chờ";
            }
            catch (Exception ex)
            {
                status = "Lỗi quét: " + ex.Message;
                LoggerInstance.Error(ex.ToString());
            }
        }

        // ---------- Port bundle (Windows -> Android) ----------

        private void StartPort(ModRow r)
        {
            if (porting)
            {
                portMsg = "Đang port mod khác, vui lòng đợi";
                return;
            }

            porting = true;
            portMsg = "Bắt đầu port " + r.Name + "...";
            AddLog("Bắt đầu port " + r.Name);
            string src = r.Dir;
            string dst = Path.Combine(pcModsDir, "_da_port", r.Name);
            string name = r.Name;

            System.Threading.Thread th = new System.Threading.Thread(() =>
            {
                try
                {
                    string res = BundlePorter.PortMod(src, dst, s => { portMsg = s; });
                    portMsg = res + " -> _da_port/" + name;
                    AddLog(name + ": " + res + " -> _da_port/" + name);
                    if (autoDeletePc && res.IndexOf("lỗi", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        try
                        {
                            Directory.Delete(src, true);
                            AddLog("Đã xóa bản PC " + name + " (đã có bản port)");
                        }
                        catch (Exception dex)
                        {
                            AddLog("Không xóa được bản PC: " + dex.Message);
                        }
                    }
                }
                catch (Exception ex)
                {
                    portMsg = "Lỗi port: " + ex.Message;
                    AddLog(name + ": LỖI port - " + ex.Message);
                    LoggerInstance.Error("Port loi: " + ex);
                }
                finally
                {
                    porting = false;
                    needRescan = true;
                }
            });
            th.IsBackground = true;
            th.Start();
        }

        // Chep ban da port vao ModExportData/<ten mod> (noi game doc mod).
        private void StartInstall(ModRow r)
        {
            if (porting)
            {
                portMsg = "Đang xử lý mod khác, vui lòng đợi";
                return;
            }
            if (string.IsNullOrEmpty(exportDir))
            {
                portMsg = "Không tìm thấy thư mục ModExportData";
                return;
            }

            porting = true;
            string src = Path.Combine(pcModsDir, "_da_port", r.Name);
            string dst = Path.Combine(exportDir, r.Name);
            string name = r.Name;
            portMsg = "Bắt đầu cài " + name + "...";

            System.Threading.Thread th = new System.Threading.Thread(() =>
            {
                try
                {
                    string res = BundlePorter.InstallMod(src, dst, s => { portMsg = s; });
                    portMsg = res + ". Thoát hẳn game rồi mở lại";
                    AddLog(name + ": " + res + " vào ModExportData. Thoát hẳn game rồi mở lại");
                }
                catch (Exception ex)
                {
                    portMsg = "Lỗi cài: " + ex.Message;
                    AddLog(name + ": LỖI cài - " + ex.Message);
                    LoggerInstance.Error("Cai loi: " + ex);
                }
                finally
                {
                    porting = false;
                    needRescan = true;
                }
            });
            th.IsBackground = true;
            th.Start();
        }

        // ModExportData nam o <files>/ModExportData, ngang hang voi thu muc MelonLoader.
        private string FindExportDir()
        {
            var cands = new List<string>();
            try
            {
                if (!string.IsNullOrEmpty(pcModsDir))
                    cands.Add(Path.GetFullPath(Path.Combine(pcModsDir, "..", "..", "..", "ModExportData")));
            }
            catch { }
            try { cands.Add(Path.Combine(Application.persistentDataPath, "ModExportData")); } catch { }
            try
            {
                cands.Add("/storage/emulated/0/Android/data/" + Application.identifier + "/files/ModExportData");
            }
            catch { }

            foreach (string c in cands)
            {
                try
                {
                    if (Directory.Exists(c)) return c;
                }
                catch { }
            }
            return cands.Count > 0 ? cands[0] : "";
        }

        // ---------- Mod đã cài: bật / tắt / gỡ ----------

        // Mod bị tắt được chuyển sang PC_Mods/_da_tat/<tên>, bật lại sẽ chuyển ngược về ModExportData.
        private void ScanInstalled()
        {
            try
            {
                if (!string.IsNullOrEmpty(exportDir) && Directory.Exists(exportDir))
                {
                    foreach (string d in Directory.GetDirectories(exportDir))
                    {
                        string n = Path.GetFileName(d);
                        bool mine = File.Exists(Path.Combine(d, BundlePorter.Marker))
                                 || Directory.Exists(Path.Combine(pcModsDir, "_da_port", n));
                        if (!mine) continue;
                        installed.Add(new ModRow { Name = n, Dir = d, Enabled = true,
                            Tag = "<color=#1B6B3A>Đang bật</color>" });
                    }
                }

                string off = Path.Combine(pcModsDir, "_da_tat");
                if (Directory.Exists(off))
                {
                    foreach (string d in Directory.GetDirectories(off))
                    {
                        installed.Add(new ModRow { Name = Path.GetFileName(d), Dir = d, Enabled = false,
                            Tag = "<color=#8A5A00>Đã tắt - bấm Bật rồi khởi động lại game</color>" });
                    }
                }
            }
            catch (Exception ex)
            {
                LoggerInstance.Error("Lỗi quét mod đã cài: " + ex);
            }
        }

        private void ToggleMod(ModRow r)
        {
            if (porting)
            {
                portMsg = "Đang xử lý, vui lòng đợi";
                return;
            }
            try
            {
                string off = Path.Combine(pcModsDir, "_da_tat");
                string target;
                if (r.Enabled)
                {
                    Directory.CreateDirectory(off);
                    target = Path.Combine(off, r.Name);
                }
                else
                {
                    if (string.IsNullOrEmpty(exportDir)) throw new Exception("Không thấy ModExportData");
                    Directory.CreateDirectory(exportDir);
                    target = Path.Combine(exportDir, r.Name);
                }
                if (Directory.Exists(target)) Directory.Delete(target, true);
                Directory.Move(r.Dir, target);

                string msg = (r.Enabled ? "Đã tắt " : "Đã bật ") + r.Name + ". Thoát hẳn game rồi mở lại";
                portMsg = msg;
                AddLog(msg);
            }
            catch (Exception ex)
            {
                portMsg = "Lỗi: " + ex.Message;
                AddLog(r.Name + ": LỖI - " + ex.Message);
                LoggerInstance.Error(ex.ToString());
            }
            needRescan = true;
        }

        // Gỡ cần bấm 2 lần để tránh xoá nhầm.
        private void RemoveMod(ModRow r)
        {
            if (porting)
            {
                portMsg = "Đang xử lý, vui lòng đợi";
                return;
            }
            string key = r.Name + "|" + r.Enabled;
            if (confirmGo != key)
            {
                confirmGo = key;
                portMsg = "Bấm Gỡ lần nữa để xóa " + r.Name;
                AddLog("Bấm Gỡ lần nữa để xác nhận xóa " + r.Name);
                return;
            }
            confirmGo = "";
            try
            {
                if (Directory.Exists(r.Dir)) Directory.Delete(r.Dir, true);
                string ported = Path.Combine(pcModsDir, "_da_port", r.Name);
                if (Directory.Exists(ported)) Directory.Delete(ported, true);
                if (!string.IsNullOrEmpty(AlphaVideo.Root))
                {
                    string ad = Path.Combine(AlphaVideo.Root, r.Name);
                    if (Directory.Exists(ad)) Directory.Delete(ad, true);
                }
                portMsg = "Đã gỡ " + r.Name;
                AddLog("Đã gỡ " + r.Name + " (gồm cả bản đã port)");
            }
            catch (Exception ex)
            {
                portMsg = "Lỗi gỡ: " + ex.Message;
                AddLog(r.Name + ": LỖI gỡ - " + ex.Message);
                LoggerInstance.Error(ex.ToString());
            }
            needRescan = true;
        }

        // ---------- Cấu hình (vị trí nút nổi) ----------

        private void LoadConfig()
        {
            try
            {
                if (string.IsNullOrEmpty(cfgPath) || !File.Exists(cfgPath)) return;
                foreach (string line in File.ReadAllLines(cfgPath))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string k = line.Substring(0, i).Trim();
                    float f;
                    if (!float.TryParse(line.Substring(i + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out f)) continue;
                    if (k == "btnX") btn.x = f;
                    else if (k == "btnY") btn.y = f;
                    else if (k == "downscaleMax") RuntimeFixes.DownscaleMax = (int)f;
                    else if (k == "fixPink") RuntimeFixes.FixPink = f != 0f;
                    else if (k == "onlyMod") RuntimeFixes.OnlyMod = f != 0f;
                    else if (k == "splitAlpha") AlphaVideo.Enabled = f != 0f;
                    else if (k == "translate") Translator.Enabled = f != 0f;
                    else if (k == "autoDeletePc") autoDeletePc = f != 0f;
                    else if (k == "convertDxt") BundlePorter.ConvertDxt = f != 0f;
                }
            }
            catch (Exception ex)
            {
                LoggerInstance.Warning("Không đọc được cấu hình: " + ex.Message);
            }
        }

        private void SaveConfig()
        {
            try
            {
                if (string.IsNullOrEmpty(cfgPath)) return;
                File.WriteAllText(cfgPath,
                    "btnX=" + btn.x.ToString(CultureInfo.InvariantCulture) + "\n" +
                    "btnY=" + btn.y.ToString(CultureInfo.InvariantCulture) + "\n" +
                    "downscaleMax=" + RuntimeFixes.DownscaleMax + "\n" +
                    "fixPink=" + (RuntimeFixes.FixPink ? 1 : 0) + "\n" +
                    "onlyMod=" + (RuntimeFixes.OnlyMod ? 1 : 0) + "\n" +
                    "splitAlpha=" + (AlphaVideo.Enabled ? 1 : 0) + "\n" +
                    "translate=" + (Translator.Enabled ? 1 : 0) + "\n" +
                    "autoDeletePc=" + (autoDeletePc ? 1 : 0) + "\n" +
                    "convertDxt=" + (BundlePorter.ConvertDxt ? 1 : 0) + "\n");
            }
            catch (Exception ex)
            {
                LoggerInstance.Warning("Không lưu được cấu hình: " + ex.Message);
            }
        }

        // ---------- Giai nen zip ----------

        private void ExtractZips()
        {
            int ok = 0, fail = 0;
            string err = "";

            if (string.IsNullOrEmpty(pcModsDir) || !Directory.Exists(pcModsDir))
            {
                lastMsg = "Không thấy thư mục PC_Mods";
                return;
            }

            try
            {
                foreach (string zip in Directory.GetFiles(pcModsDir, "*.zip", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        ExtractOne(zip);
                        ok++;
                    }
                    catch (Exception ex)
                    {
                        fail++;
                        err = ex.Message;
                        LoggerInstance.Error("Giải nén lỗi " + zip + ": " + ex);
                    }
                }
            }
            catch (Exception ex)
            {
                fail++;
                err = ex.Message;
                LoggerInstance.Error(ex.ToString());
            }

            if (ok == 0 && fail == 0) lastMsg = "Không có file zip nào để giải nén";
            else lastMsg = "Đã giải nén " + ok + " zip" + (fail > 0 ? ", lỗi " + fail + ": " + err : "");
            AddLog(lastMsg);
            Scan();
        }

        // Giai nen 1 zip -> PC_Mods/<ten>/, tu dong lam phang thu muc long nhau.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ExtractOne(string zip)
        {
            string name = Path.GetFileNameWithoutExtension(zip);
            string tmp = Path.Combine(pcModsDir, "_tmp_" + name);
            string dest = Path.Combine(pcModsDir, name);

            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            Directory.CreateDirectory(tmp);

            string tmpFull = Path.GetFullPath(tmp);
            if (!tmpFull.EndsWith(Path.DirectorySeparatorChar.ToString()))
                tmpFull += Path.DirectorySeparatorChar;

            using (FileStream fs = File.OpenRead(zip))
            using (ZipArchive za = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry e in za.Entries)
                {
                    string rel = e.FullName.Replace('\\', '/');
                    if (string.IsNullOrEmpty(rel)) continue;

                    string target = Path.GetFullPath(Path.Combine(tmp, rel));
                    if (!target.StartsWith(tmpFull, StringComparison.Ordinal)) continue; // chan duong dan doc hai

                    if (rel.EndsWith("/"))
                    {
                        Directory.CreateDirectory(target);
                        continue;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (Stream src = e.Open())
                    using (FileStream dst = File.Create(target))
                    {
                        src.CopyTo(dst);
                    }
                }
            }

            string root = FindModRoot(tmp);
            string finalDest = dest;
            int n = 2;
            while (Directory.Exists(finalDest)) finalDest = dest + "_" + n++;

            Directory.Move(root, finalDest);
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);

            string doneDir = Path.Combine(pcModsDir, "_zip_da_giai_nen");
            Directory.CreateDirectory(doneDir);
            string doneZip = Path.Combine(doneDir, Path.GetFileName(zip));
            if (File.Exists(doneZip)) File.Delete(doneZip);
            File.Move(zip, doneZip);
        }

        // Tim thu muc co ModExcel/ModAssets/... (toi da 4 cap long nhau).
        private static string FindModRoot(string start)
        {
            var queue = new Queue<KeyValuePair<string, int>>();
            queue.Enqueue(new KeyValuePair<string, int>(start, 0));
            while (queue.Count > 0)
            {
                KeyValuePair<string, int> cur = queue.Dequeue();
                if (IsModRoot(cur.Key)) return cur.Key;
                if (cur.Value >= 4) continue;
                foreach (string sub in Directory.GetDirectories(cur.Key))
                    queue.Enqueue(new KeyValuePair<string, int>(sub, cur.Value + 1));
            }
            return start;
        }

        private static bool HasFile(string dir, string fileName)
        {
            try
            {
                return Directory.GetFiles(dir, fileName, SearchOption.AllDirectories).Length > 0;
            }
            catch
            {
                return false;
            }
        }

        // Thu lan luot cac duong dan co the co cua thu muc PC_Mods.
        private string FindPcModsDir()
        {
            var cands = new List<string>();
            try { cands.Add(Path.Combine(MelonEnvironment.ModsDirectory, "PC_Mods")); } catch { }
            try { cands.Add(Path.Combine(Application.persistentDataPath, "MelonLoader", "Mods", "PC_Mods")); } catch { }
            try
            {
                cands.Add("/storage/emulated/0/Android/data/" + Application.identifier +
                          "/files/MelonLoader/Mods/PC_Mods");
            }
            catch { }

            foreach (string c in cands)
            {
                try
                {
                    if (Directory.Exists(c)) return c;
                }
                catch { }
            }
            return cands.Count > 0 ? cands[0] : "";
        }
    }
}
