using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Nonand2PlusTrainer
{
    // Everything that is seen: layout, mouse and painting. The trainer's functions are in
    // Nonand2TrainerGui.cs.
    //
    //   header   title, connection badge, opacity, fold / minimize / close
    //   HUD      live values from the game, over the game's key art
    //   body     tabs on the left, cards on the right
    //   log      what was done, newest at the bottom
    public partial class TrainerForm
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hWnd, int attr, ref int value, int size);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int cmd);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        // ---- layout: laid out for 96 DPI and multiplied by _scale ----
        private const int BASE_W = 860;
        private const int HEADER_H = 48;
        private const int HUD_H = 62;
        private const int BODY_Y = HEADER_H + HUD_H;
        private const int BODY_H = 364;
        private const int LOG_Y = BODY_Y + BODY_H;
        private const int LOG_H = 100;
        private const int BASE_H = LOG_Y + LOG_H;
        private const int SIDE_W = 184;
        private const int CX = SIDE_W + 16;             // content area
        private const int CY = BODY_Y + 16;
        private const int CW = BASE_W - CX - 16;
        private const int COL_W = (CW - 8) / 2;
        private const int LOG_LINES = 4;

        private const int TAB_COMBAT = 0, TAB_EXPLORE = 1, TAB_GROWTH = 2, TAB_SETTINGS = 3;
        private static readonly int[] CombatToggles = new int[] { 0, 1, 2, 3 };
        private static readonly int[] ExploreToggles = new int[] { 4, 5, 6, 7 };
        private const int SPEED_TOGGLE = 8;
        private const int GOLD_ACTION = 0;
        private const int WIN_ACTION = 7;

        // What can be clicked
        private const int ID_CLOSE = 1, ID_MIN = 2, ID_SOUND = 3, ID_NUMPAD = 4, ID_LAPTOP = 5, ID_LAUNCH = 6,
                          ID_RESET = 7, ID_JA = 8, ID_EN = 9, ID_FOLD = 10, ID_OPACITY_HEAD = 11, ID_OPACITY = 12,
                          ID_SPEED = 13, ID_TAB = 20, ID_ACCENT = 30, ID_TOGGLE = 100, ID_ACTION = 200;

        private class Zone
        {
            public int Id;
            public Rectangle Rect;
        }

        private class LogLine
        {
            public string Time, Text;
            public Note Kind;
        }

        private readonly List<Zone> _zones = new List<Zone>();
        private readonly List<LogLine> _log = new List<LogLine>();
        private int _logScroll = 0;         // lines scrolled back from the newest
        private int _tab = TAB_COMBAT;
        private bool _folded = false;
        private bool _raised = false;       // shown over the game with the Insert key
        private bool _dwmBorder = false;
        private int _hoverId = -1;
        private int _dragId = 0;            // slider being dragged
        private float _soundAnim = 1f;

        private float _scale = 1f;
        private Font _fTitle, _fHead, _fRow, _fSmall, _fMono, _fMonoSmall, _fValue;
        private Bitmap _backdrop, _coverScaled;
        private Rectangle _goldBoxRect;

        // ---- colours: black and white, with the silver blue of the game's key art and the
        //      crimson / cyan of its title logo
        private static readonly Color Ink = Color.FromArgb(4, 6, 14);
        private static readonly Color CardFill = Color.FromArgb(14, 18, 30);
        private static readonly Color CardHot = Color.FromArgb(22, 28, 44);
        private static readonly Color CardEdge = Color.FromArgb(38, 46, 66);
        private static readonly Color TrackOff = Color.FromArgb(32, 39, 56);
        private static readonly Color White = Color.FromArgb(250, 250, 252);
        private static readonly Color Soft = Color.FromArgb(158, 168, 186);
        private static readonly Color Dim = Color.FromArgb(112, 122, 142);
        private static readonly Color Silver = Color.FromArgb(156, 196, 221);
        private static readonly Color Crimson = Color.FromArgb(226, 78, 90);
        private static readonly Color GlitchCyan = Color.FromArgb(70, 200, 210);
        private static readonly Color[] Accents = new Color[] { Silver, Crimson, Color.FromArgb(240, 240, 244) };

        private static Color Accent { get { return Accents[Prefs.Accent]; } }

        private static string AccentName(int i)
        {
            return i == 0 ? L.T("銀葱", "Silver") : i == 1 ? L.T("緋", "Crimson") : L.T("白", "White");
        }

        private static string TabName(int i)
        {
            switch (i)
            {
                case TAB_COMBAT: return L.T("戦闘", "Combat");
                case TAB_EXPLORE: return L.T("探索・日常", "Exploration");
                case TAB_GROWTH: return L.T("通貨・育成", "Growth");
                default: return L.T("設定", "Settings");
            }
        }

        private static string GameTitle
        {
            get { return L.T("存在/しない逐夢者：銀葱の森", "The Forest of Silver Shallots"); }
        }

        private static string DefaultNote
        {
            get
            {
                return L.T("ホットキーは、ゲームかこの画面が前面にあるときだけ反応します。",
                    "Hotkeys only work while the game or this window is in front.");
            }
        }

        private void InitUi()
        {
            this.Text = GameTitle + " Plus 17 Trainer";
            this.FormBorderStyle = FormBorderStyle.None;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = Ink;
            this.DoubleBuffered = true;
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

            _goldAmountBox = new TextBox();
            _goldAmountBox.Text = "999999";
            _goldAmountBox.MaxLength = 10;
            _goldAmountBox.BackColor = Ink;
            _goldAmountBox.ForeColor = White;
            _goldAmountBox.BorderStyle = BorderStyle.None;
            _goldAmountBox.TextAlign = HorizontalAlignment.Center;
            // Not a tab stop: as the only control it would otherwise take the focus at start,
            // show its text selected, and block the hotkeys while this window is in front.
            _goldAmountBox.TabStop = false;
            _goldAmountBox.Visible = false;
            this.Controls.Add(_goldAmountBox);

            float dpiScale = 1f;
            try
            {
                using (Graphics g = this.CreateGraphics()) dpiScale = g.DpiX / 96f;
            }
            catch { }
            ApplyScale(dpiScale);
            this.Opacity = Prefs.Opacity / 100.0;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyWindowFrame();
        }

        // Rounded corners and an accent outline, drawn by Windows 11. Older versions return an
        // error, and the window then stays rectangular with an outline of its own.
        private void ApplyWindowFrame()
        {
            try
            {
                int round = 2;
                DwmSetWindowAttribute(this.Handle, 33, ref round, 4);
                Color c = Mix(Ink, Accent, 0.5f);
                int colorRef = c.R | (c.G << 8) | (c.B << 16);
                _dwmBorder = DwmSetWindowAttribute(this.Handle, 34, ref colorRef, 4) == 0;
            }
            catch { _dwmBorder = false; }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            this.ActiveControl = null;      // start with nothing focused (see InitUi)
        }

        // ------------------------------------------------------------------ log

        private enum Note { Info, Good, Warn }

        private void SetNote(string text, Note kind)
        {
            _log.Add(new LogLine { Time = DateTime.Now.ToString("HH:mm:ss"), Text = text, Kind = kind });
            if (_log.Count > 200) _log.RemoveAt(0);
            _logScroll = 0;
            this.Invalidate();
        }

        // ------------------------------------------------------------------ layout

        private int S(int v) { return (int)Math.Round(v * _scale); }

        private Rectangle R(int x, int y, int w, int h) { return new Rectangle(S(x), S(y), S(w), S(h)); }

        private Font MakeFont(string family, float px, FontStyle style)
        {
            return new Font(family, px * _scale, style, GraphicsUnit.Pixel);
        }

        private static int TextWidth(string text, Font font)
        {
            return TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
        }

        // Sizes the window for a display scale (1.0 = 96 DPI) and lays everything out again.
        private void ApplyScale(float scale)
        {
            _scale = scale < 0.5f ? 1f : scale;

            Font[] old = new Font[] { _fTitle, _fHead, _fRow, _fSmall, _fMono, _fMonoSmall, _fValue };
            string ui = L.En ? "Segoe UI" : "Yu Gothic UI";
            _fTitle = MakeFont(ui, 17f, FontStyle.Bold);
            _fHead = MakeFont(ui, 14f, FontStyle.Bold);
            _fRow = MakeFont(ui, 14f, FontStyle.Bold);
            _fSmall = MakeFont(ui, 12f, FontStyle.Regular);
            _fMono = MakeFont("Consolas", 13f, FontStyle.Bold);
            _fMonoSmall = MakeFont("Consolas", 11f, FontStyle.Regular);
            _fValue = MakeFont("Consolas", 17f, FontStyle.Bold);
            _goldAmountBox.Font = _fMono;
            foreach (Font f in old) if (f != null) f.Dispose();

            BuildPictures();
            LayoutWindow();
        }

        private void LayoutWindow()
        {
            this.ClientSize = new Size(S(BASE_W), S(_folded ? HEADER_H : BASE_H));
            _zones.Clear();

            AddZone(ID_CLOSE, R(BASE_W - 40, 10, 28, 28));
            AddZone(ID_MIN, R(BASE_W - 74, 10, 28, 28));
            AddZone(ID_FOLD, R(BASE_W - 108, 10, 28, 28));
            AddZone(ID_OPACITY_HEAD, R(BASE_W - 198, 12, 78, 24));

            if (!_folded)
            {
                for (int i = 0; i < 4; i++) AddZone(ID_TAB + i, R(12, BODY_Y + 12 + i * 46, SIDE_W - 24, 42));
                AddZone(ID_LAUNCH, R(20, LOG_Y - 12 - 40, SIDE_W - 40, 32));

                if (_tab == TAB_COMBAT)
                {
                    for (int i = 0; i < CombatToggles.Length; i++)
                        AddZone(ID_TOGGLE + CombatToggles[i], R(CX, CY + i * 68, CW, 60));
                    AddZone(ID_ACTION + WIN_ACTION, R(CX, CY + 272, CW, 60));
                }
                else if (_tab == TAB_EXPLORE)
                {
                    for (int i = 0; i < ExploreToggles.Length; i++)
                        AddZone(ID_TOGGLE + ExploreToggles[i], R(CX, CY + i * 62, CW, 54));
                    AddZone(ID_SPEED, R(CX + 14, CY + 248 + 50, CW - 28, 24));      // before the card: it lies on it
                    AddZone(ID_TOGGLE + SPEED_TOGGLE, R(CX, CY + 248, CW, 84));
                }
                else if (_tab == TAB_GROWTH)
                {
                    AddZone(ID_ACTION + GOLD_ACTION, R(CX + CW - 102, CY + 16, 88, 36));
                    _goldBoxRect = R(CX + CW - 226, CY + 16, 116, 36);
                    int boxH = _goldAmountBox.PreferredHeight;
                    _goldAmountBox.Bounds = new Rectangle(_goldBoxRect.X + S(8), _goldBoxRect.Y + (_goldBoxRect.Height - boxH) / 2,
                        _goldBoxRect.Width - S(16), boxH);
                    for (int i = 0; i < 6; i++)
                        AddZone(ID_ACTION + 1 + i, R(CX + (i % 2) * (COL_W + 8), CY + 76 + (i / 2) * 88, COL_W, 80));
                }
                else
                {
                    AddZone(ID_NUMPAD, R(CX + CW - 14 - 216, CY + 21, 104, 34));
                    AddZone(ID_LAPTOP, R(CX + CW - 14 - 104, CY + 21, 104, 34));
                    AddZone(ID_SOUND, R(CX, CY + 84, COL_W, 76));
                    AddZone(ID_JA, R(CX + CW - 14 - 152, CY + 84 + 21, 72, 34));
                    AddZone(ID_EN, R(CX + CW - 14 - 72, CY + 84 + 21, 72, 34));
                    AddZone(ID_OPACITY, R(CX + 14, CY + 168 + 54, COL_W - 28, 24));
                    for (int i = 0; i < Accents.Length; i++)
                        AddZone(ID_ACCENT + i, R(CX + COL_W + 8 + 14 + i * 98, CY + 168 + 48, 90, 36));
                    AddZone(ID_RESET, R(CX, CY + 276, CW, 56));
                }
            }

            bool showBox = !_folded && _tab == TAB_GROWTH;
            if (!showBox && _goldAmountBox.Focused) this.ActiveControl = null;
            _goldAmountBox.Visible = showBox;
            this.Invalidate();
        }

        private void AddZone(int id, Rectangle r)
        {
            _zones.Add(new Zone { Id = id, Rect = r });
        }

        private Rectangle ZoneRect(int id)
        {
            foreach (Zone z in _zones) if (z.Id == id) return z.Rect;
            return Rectangle.Empty;
        }

        private void SetTab(int tab)
        {
            _tab = tab;
            LayoutWindow();
        }

        private void SetFolded(bool folded)
        {
            _folded = folded;
            LayoutWindow();
        }

        private void SetLanguage(bool en)
        {
            if (L.En == en) return;
            L.En = en;
            Prefs.Save();
            this.Text = GameTitle + " Plus 17 Trainer";
            ApplyScale(_scale);     // other font and text widths: lay everything out again
            SetNote(DefaultNote, Note.Info);
        }

        // ------------------------------------------------------------------ window, Insert key

        private void MinimizeWindow()
        {
            if (_raised) SetWindowPos(this.Handle, new IntPtr(-2), 0, 0, 0, 0, 0x13);   // no longer topmost
            _raised = false;
            this.WindowState = FormWindowState.Minimized;
        }

        // Insert: bring the window over the game without taking the focus from it, or put it away
        private void ToggleWindow(bool gameInFront)
        {
            if (this.WindowState == FormWindowState.Minimized || (gameInFront && !_raised))
            {
                if (this.WindowState == FormWindowState.Minimized) ShowWindow(this.Handle, 4);  // SW_SHOWNOACTIVATE
                SetWindowPos(this.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x13);    // topmost; no size, move, activate
                _raised = true;
            }
            else MinimizeWindow();
        }

        // Once another program comes to the front, stop covering it
        private void LowerWindow()
        {
            _raised = false;
            SetWindowPos(this.Handle, new IntPtr(1), 0, 0, 0, 0, 0x13);         // HWND_BOTTOM also ends topmost
        }

        // Moves the switches' knobs a step; true while something still moves
        private bool StepAnimations()
        {
            bool moving = Step(ref _soundAnim, _soundEnabled);
            foreach (CheatToggleItem t in _toggles) moving |= Step(ref t.Anim, t.IsOn);
            return moving;
        }

        private static bool Step(ref float value, bool on)
        {
            float target = on ? 1f : 0f;
            if (value == target) return false;
            value = on ? Math.Min(1f, value + 0.34f) : Math.Max(0f, value - 0.34f);
            return true;
        }

        // ------------------------------------------------------------------ mouse

        private int HitTest(Point p)
        {
            foreach (Zone z in _zones)
            {
                if (!z.Rect.Contains(p)) continue;
                if (z.Id == ID_LAUNCH && _processRunning) continue;
                return z.Id;
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragId != 0)
            {
                DragSlider(e.X);
                return;
            }
            int hit = HitTest(e.Location);
            this.Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
            if (hit != _hoverId)
            {
                _hoverId = hit;
                this.Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverId == -1) return;
            _hoverId = -1;
            this.Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragId == ID_OPACITY || _dragId == ID_OPACITY_HEAD) Prefs.Save();
            _dragId = 0;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_folded || e.Y < S(LOG_Y)) return;
            int max = Math.Max(0, _log.Count - LOG_LINES);
            _logScroll = Math.Max(0, Math.Min(max, _logScroll + (e.Delta > 0 ? 1 : -1)));
            this.Invalidate();
        }

        private void DragSlider(int mouseX)
        {
            Rectangle r = ZoneRect(_dragId);
            int pad = S(8);
            float f = Math.Max(0f, Math.Min(1f, (mouseX - r.X - pad) / (float)(r.Width - pad * 2)));
            if (_dragId == ID_SPEED)
            {
                int idx = (int)Math.Round(f * (_speedOptions.Length - 1));
                if (idx != _speedIdx) SetSpeedIndex(idx);
                return;
            }
            int opacity = Prefs.MIN_OPACITY + (int)Math.Round(f * (100 - Prefs.MIN_OPACITY));
            if (opacity == Prefs.Opacity) return;
            Prefs.Opacity = opacity;
            this.Opacity = opacity / 100.0;
            this.Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (_goldAmountBox.Focused) this.ActiveControl = null;

            int hit = HitTest(e.Location);
            if (hit >= ID_ACTION) { TriggerAction(_actions[hit - ID_ACTION]); return; }
            if (hit >= ID_TOGGLE) { ToggleCheat(_toggles[hit - ID_TOGGLE]); return; }
            if (hit >= ID_ACCENT)
            {
                Prefs.Accent = hit - ID_ACCENT;
                Prefs.Save();
                ApplyWindowFrame();
                SetNote(string.Format(L.T("アクセントカラーを「{0}」にしました", "Accent color: {0}"), AccentName(Prefs.Accent)), Note.Info);
                return;
            }
            if (hit >= ID_TAB) { SetTab(hit - ID_TAB); return; }
            switch (hit)
            {
                case ID_CLOSE: this.Close(); return;
                case ID_MIN: MinimizeWindow(); return;
                case ID_FOLD: SetFolded(!_folded); return;
                case ID_SOUND:
                    _soundEnabled = !_soundEnabled;
                    if (_soundEnabled) PlayFeedbackSound(true);
                    this.Invalidate();
                    return;
                case ID_NUMPAD: SetKeyMode(false); return;
                case ID_LAPTOP: SetKeyMode(true); return;
                case ID_LAUNCH: LaunchGame(); return;
                case ID_RESET: ResetToggles(); return;
                case ID_JA: SetLanguage(false); return;
                case ID_EN: SetLanguage(true); return;
                case ID_SPEED:
                case ID_OPACITY:
                case ID_OPACITY_HEAD:
                    _dragId = hit;
                    DragSlider(e.X);
                    return;
            }

            // Anywhere else drags the window
            ReleaseCapture();
            SendMessage(this.Handle, WM_NCLBUTTONDOWN, HT_CAPTION, 0);
        }

        // ------------------------------------------------------------------ pictures

        // Scales the game's pictures once per window size instead of on every repaint
        private void BuildPictures()
        {
            if (_backdrop != null) _backdrop.Dispose();
            if (_coverScaled != null) { _coverScaled.Dispose(); _coverScaled = null; }

            int w = S(BASE_W), h = S(BASE_H), artH = S(BODY_Y);
            _backdrop = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(_backdrop))
            {
                g.Clear(Ink);
                if (_hero != null)
                {
                    DrawCropped(g, _hero, new Rectangle(0, 0, w, artH), 0.42f);
                    // darker to the left, where the title and the first values stand
                    using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(0, 0, w, artH),
                        Color.FromArgb(236, Ink), Color.FromArgb(176, Ink), LinearGradientMode.Horizontal))
                        g.FillRectangle(b, 0, 0, w, artH);
                }
                using (SolidBrush b = new SolidBrush(Color.FromArgb(150, Ink)))
                    g.FillRectangle(b, 0, 0, w, S(HEADER_H));
                using (SolidBrush b = new SolidBrush(Color.FromArgb(8, 11, 20)))
                    g.FillRectangle(b, S(SIDE_W), artH, w - S(SIDE_W), S(BODY_H));
            }

            if (_cover != null)
            {
                Rectangle r = CoverRect;
                _coverScaled = new Bitmap(r.Width, r.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (Graphics g = Graphics.FromImage(_coverScaled))
                {
                    Rectangle all = new Rectangle(0, 0, r.Width, r.Height);
                    DrawCropped(g, _cover, all, 0.42f);
                    using (LinearGradientBrush b = new LinearGradientBrush(all, Color.FromArgb(0, Ink), Color.FromArgb(235, Ink), LinearGradientMode.Vertical))
                        g.FillRectangle(b, all);
                }
            }
        }

        // Fills the frame with the picture; focusY says which height of it to keep in the middle
        private static void DrawCropped(Graphics g, Image img, Rectangle r, float focusY)
        {
            float scale = Math.Max((float)r.Width / img.Width, (float)r.Height / img.Height);
            float sw = r.Width / scale, sh = r.Height / scale;
            float sy = Math.Max(0f, Math.Min(img.Height - sh, img.Height * focusY - sh / 2f));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(img, r, new RectangleF((img.Width - sw) / 2f, sy, sw, sh), GraphicsUnit.Pixel);
        }

        private Rectangle CoverRect { get { return R(12, BODY_Y + 200, SIDE_W - 24, BODY_H - 212); } }

        // ------------------------------------------------------------------ painting helpers

        private const TextFormatFlags Line = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                                             TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        private const TextFormatFlags LeftMid = Line | TextFormatFlags.Left | TextFormatFlags.EndEllipsis;
        private const TextFormatFlags RightMid = Line | TextFormatFlags.Right;
        private const TextFormatFlags CenterMid = Line | TextFormatFlags.HorizontalCenter;
        private const TextFormatFlags Wrapped = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak |
                                                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;

        private static void DrawString(Graphics g, string text, Font font, Rectangle r, Color c, TextFormatFlags flags)
        {
            TextRenderer.DrawText(g, text, font, r, c, flags);
        }

        private static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        private static GraphicsPath RoundPath(float x, float y, float w, float h, float radius)
        {
            float d = Math.Max(1f, Math.Min(radius * 2f, Math.Min(w, h)));
            GraphicsPath gp = new GraphicsPath();
            gp.AddArc(x, y, d, d, 180, 90);
            gp.AddArc(x + w - d, y, d, d, 270, 90);
            gp.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            gp.AddArc(x, y + h - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }

        private void DrawBox(Graphics g, Rectangle r, int radius, Color fill, Color edge)
        {
            using (GraphicsPath gp = RoundPath(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1, radius * _scale))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, gp);
                using (Pen p = new Pen(edge, 1f)) g.DrawPath(p, gp);
            }
        }

        // Soft light around a shape, built up from a few wide translucent outlines
        private void DrawGlow(Graphics g, Rectangle r, float radius, Color c, float strength)
        {
            for (int i = 3; i >= 1; i--)
            {
                using (GraphicsPath gp = RoundPath(r.X, r.Y, r.Width, r.Height, radius))
                using (Pen p = new Pen(Color.FromArgb((int)(34 * strength), c), i * 3f * _scale))
                    g.DrawPath(p, gp);
            }
        }

        private void DrawToggle(Graphics g, Rectangle card, float on)
        {
            int w = S(44), h = S(24);
            Rectangle r = new Rectangle(card.Right - S(14) - w, card.Y + (card.Height - h) / 2, w, h);
            if (on > 0f) DrawGlow(g, r, h / 2f, Accent, on);
            DrawBox(g, r, 12, Mix(TrackOff, Mix(Ink, Accent, 0.36f), on), Mix(Color.FromArgb(62, 72, 96), Accent, on));
            float d = 18f * _scale;
            float x = r.X + 3f * _scale + (w - d - 6f * _scale) * on;
            using (SolidBrush b = new SolidBrush(Mix(Soft, White, on)))
                g.FillEllipse(b, x, r.Y + (h - d) / 2f, d, d);
        }

        private void DrawSlider(Graphics g, Rectangle r, float value, bool hover)
        {
            int pad = S(8);
            float cy = r.Y + r.Height / 2f;
            float th = 6f * _scale, x0 = r.X + pad, x1 = r.Right - pad, xv = x0 + (x1 - x0) * value;
            using (GraphicsPath gp = RoundPath(x0, cy - th / 2f, x1 - x0, th, th / 2f))
            using (SolidBrush b = new SolidBrush(TrackOff)) g.FillPath(b, gp);
            if (xv - x0 > 1f)
                using (GraphicsPath gp = RoundPath(x0, cy - th / 2f, xv - x0, th, th / 2f))
                using (SolidBrush b = new SolidBrush(Accent)) g.FillPath(b, gp);
            float d = (hover ? 17f : 15f) * _scale;
            using (SolidBrush b = new SolidBrush(Color.FromArgb(60, Accent)))
                g.FillEllipse(b, xv - d * 0.8f, cy - d * 0.8f, d * 1.6f, d * 1.6f);
            using (SolidBrush b = new SolidBrush(Ink)) g.FillEllipse(b, xv - d / 2f, cy - d / 2f, d, d);
            d -= 4f * _scale;
            using (SolidBrush b = new SolidBrush(White)) g.FillEllipse(b, xv - d / 2f, cy - d / 2f, d, d);
        }

        // The hotkey in a small frame that ends at x = right; returns where it starts
        private int DrawKey(Graphics g, CheatRow row, int right, int centerY)
        {
            string key = _laptopKeyMode ? row.AltKeyLabel : row.NumKeyLabel;
            int w = TextWidth(key, _fMonoSmall) + S(14), h = S(20);
            Rectangle r = new Rectangle(right - w, centerY - h / 2, w, h);
            DrawBox(g, r, 5, Color.FromArgb(26, 32, 48), Color.FromArgb(54, 64, 88));
            DrawString(g, key, _fMonoSmall, r, Soft, CenterMid);
            return r.X;
        }

        private void DrawCard(Graphics g, Rectangle r, bool hover, float active)
        {
            Color edge = Mix(hover ? Mix(CardEdge, Accent, 0.35f) : CardEdge, Accent, active * 0.6f);
            DrawBox(g, r, 11, Mix(hover ? CardHot : CardFill, Accent, active * 0.07f), edge);
        }

        // Title with one line of explanation under it, left in a card
        private void DrawCaption(Graphics g, int x, int top, int right, string title, string info)
        {
            DrawString(g, title, _fRow, new Rectangle(x, top, right - x, S(20)), White, LeftMid);
            DrawString(g, info, _fSmall, new Rectangle(x, top + S(20), right - x, S(17)), Soft, LeftMid);
        }

        private void DrawChoice(Graphics g, int id, string text, bool selected)
        {
            Rectangle r = ZoneRect(id);
            bool hover = _hoverId == id;
            DrawBox(g, r, 8, selected ? Mix(Ink, Accent, 0.24f) : (hover ? CardHot : Ink), selected ? Accent : CardEdge);
            DrawString(g, text, _fSmall, r, selected ? White : Soft, CenterMid);
        }

        // ------------------------------------------------------------------ painting

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.DrawImageUnscaled(_backdrop, 0, 0);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            DrawHeader(g);
            if (!_folded)
            {
                DrawHud(g);
                DrawSidebar(g);
                if (_tab == TAB_COMBAT) DrawCombatTab(g);
                else if (_tab == TAB_EXPLORE) DrawExploreTab(g);
                else if (_tab == TAB_GROWTH) DrawGrowthTab(g);
                else DrawSettingsTab(g);
                DrawLog(g);

                using (Pen p = new Pen(Color.FromArgb(70, Accent), 1f))
                {
                    g.DrawLine(p, 0, S(HEADER_H) + 0.5f, ClientSize.Width, S(HEADER_H) + 0.5f);
                    g.DrawLine(p, 0, S(BODY_Y) + 0.5f, ClientSize.Width, S(BODY_Y) + 0.5f);
                    g.DrawLine(p, 0, S(LOG_Y) + 0.5f, ClientSize.Width, S(LOG_Y) + 0.5f);
                    g.DrawLine(p, S(SIDE_W) + 0.5f, S(BODY_Y), S(SIDE_W) + 0.5f, S(LOG_Y));
                }
            }
            if (!_dwmBorder)
                using (Pen p = new Pen(Mix(Ink, Accent, 0.5f), 1f))
                    g.DrawRectangle(p, 0.5f, 0.5f, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        private void DrawHeader(Graphics g)
        {
            Rectangle dot = R(18, 19, 10, 10);
            DrawGlow(g, dot, dot.Width / 2f, Accent, 1f);
            using (SolidBrush b = new SolidBrush(Accent)) g.FillEllipse(b, dot);

            // The title with the red / cyan fringe of the game's logo
            int x = S(40), shift = Math.Max(1, S(1));
            int tw = TextWidth(GameTitle, _fTitle) + S(4);
            Rectangle tr = new Rectangle(x, 0, tw, S(HEADER_H));
            DrawString(g, GameTitle, _fTitle, new Rectangle(tr.X - shift, tr.Y, tw, tr.Height), GlitchCyan, Line);
            DrawString(g, GameTitle, _fTitle, new Rectangle(tr.X + shift, tr.Y, tw, tr.Height), Crimson, Line);
            DrawString(g, GameTitle, _fTitle, tr, White, Line);
            x = tr.Right + S(6);
            string version = "+17 v" + Program.VERSION;
            DrawString(g, version, _fMono, new Rectangle(x, S(1), S(110), S(HEADER_H)), Accent, LeftMid);
            x += TextWidth(version, _fMono) + S(12);

            // connection badge
            string state;
            Color c;
            if (_bridgeConnected)
            {
                state = L.T("接続済み", "Connected") + (_liveInCombat ? L.T("・戦闘中", ", in battle") : "") +
                        (_liveReserved > 0 ? string.Format(L.T("・予約 {0}件", ", {0} queued"), _liveReserved) : "");
                c = Silver;
            }
            else if (_pluginMissing) { state = L.T("DLLが入っていません", "Plugin DLL missing"); c = Crimson; }
            else if (_processRunning) { state = L.T("要ゲーム再起動", "Restart the game"); c = Crimson; }
            else { state = L.T("ゲームの起動待ち", "Waiting for the game"); c = Soft; }
            int bw = TextWidth(state, _fSmall) + S(30);
            Rectangle br = new Rectangle(x, S(13), bw, S(22));
            DrawBox(g, br, 6, Mix(Ink, c, 0.12f), Mix(Ink, c, 0.5f));
            using (SolidBrush b = new SolidBrush(c))
                g.FillEllipse(b, br.X + S(9), br.Y + (br.Height - S(6)) / 2f, S(6), S(6));
            DrawString(g, state, _fSmall, new Rectangle(br.X + S(20), br.Y, bw - S(20), br.Height), c, Line);

            Rectangle sr = ZoneRect(ID_OPACITY_HEAD);
            string opacityLabel = L.T("透過", "Opacity");
            int ow = TextWidth(opacityLabel, _fSmall);
            if (sr.X - S(4) - ow > br.Right + S(8))
                DrawString(g, opacityLabel, _fSmall, new Rectangle(sr.X - S(4) - ow, sr.Y, ow + S(2), sr.Height), Soft, Line);
            DrawSlider(g, sr, OpacityFraction, _hoverId == ID_OPACITY_HEAD);

            DrawHeaderButton(g, ID_FOLD);
            DrawHeaderButton(g, ID_MIN);
            DrawHeaderButton(g, ID_CLOSE);
        }

        private static float OpacityFraction
        {
            get { return (Prefs.Opacity - Prefs.MIN_OPACITY) / (float)(100 - Prefs.MIN_OPACITY); }
        }

        private void DrawHeaderButton(Graphics g, int id)
        {
            Rectangle r = ZoneRect(id);
            bool hover = _hoverId == id;
            bool danger = id == ID_CLOSE && hover;
            DrawBox(g, r, 8, danger ? Crimson : (hover ? CardHot : CardFill), danger ? Crimson : CardEdge);
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, u = 4.5f * _scale;
            using (Pen p = new Pen(hover ? White : Soft, 1.7f * _scale))
            {
                p.StartCap = p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                if (id == ID_CLOSE)
                {
                    g.DrawLine(p, cx - u, cy - u, cx + u, cy + u);
                    g.DrawLine(p, cx + u, cy - u, cx - u, cy + u);
                }
                else if (id == ID_MIN) g.DrawLine(p, cx - u, cy + u * 0.8f, cx + u, cy + u * 0.8f);
                else
                {
                    float dir = _folded ? 1f : -1f;     // points where the body will go
                    g.DrawLines(p, new PointF[] { new PointF(cx - u, cy - dir * u * 0.5f),
                        new PointF(cx, cy + dir * u * 0.5f), new PointF(cx + u, cy - dir * u * 0.5f) });
                }
            }
        }

        private void DrawHud(Graphics g)
        {
            string[] names = new string[] { L.T("金貨", "Gold"), L.T("黒晶", "Black Crystal"), L.T("名声", "Reputation"),
                L.T("行動体力", "Personal Stamina"), L.T("探索体力", "Team Stamina") };
            string none = "---";
            string[] values = new string[] {
                _bridgeConnected ? _liveGold.ToString("N0") : none,
                _bridgeConnected ? _liveCrystal.ToString("N0") : none,
                _bridgeConnected ? _liveReputation.ToString("N0") : none,
                _bridgeConnected ? _liveEnergy + " / " + _liveMaxEnergy : none,
                _bridgeConnected ? _liveTeamEnergy.ToString("N0") : none };

            int cell = (BASE_W - 40) / names.Length;
            for (int i = 0; i < names.Length; i++)
            {
                int x = 20 + i * cell;
                if (i > 0)
                    using (Pen p = new Pen(Crimson, 1.4f * _scale))     // the slash of the logo
                        g.DrawLine(p, S(x - 10), S(HEADER_H + 18), S(x - 18), S(HEADER_H + 46));
                DrawString(g, names[i], _fSmall, R(x, HEADER_H + 9, cell - 22, 18), Soft, LeftMid);
                DrawString(g, values[i], _fValue, R(x, HEADER_H + 29, cell - 22, 22), _bridgeConnected ? White : Dim, LeftMid);
            }
        }

        private void DrawSidebar(Graphics g)
        {
            for (int i = 0; i < 4; i++)
            {
                Rectangle r = ZoneRect(ID_TAB + i);
                bool selected = _tab == i, hover = _hoverId == ID_TAB + i;
                if (selected) DrawBox(g, r, 11, Mix(Ink, Accent, 0.18f), Mix(Ink, Accent, 0.6f));
                else if (hover) DrawBox(g, r, 11, CardFill, CardEdge);
                Color c = selected ? White : (hover ? White : Soft);
                DrawTabIcon(g, i, r.X + 23f * _scale, r.Y + r.Height / 2f, selected ? Accent : c);
                DrawString(g, TabName(i), _fHead, new Rectangle(r.X + S(42), r.Y, r.Width - S(42), r.Height), c, LeftMid);

                // how many switches of this tab are on, so they are not forgotten on another tab
                int on = 0;
                if (i == TAB_COMBAT) foreach (int t in CombatToggles) on += _toggles[t].IsOn ? 1 : 0;
                if (i == TAB_EXPLORE)
                {
                    foreach (int t in ExploreToggles) on += _toggles[t].IsOn ? 1 : 0;
                    on += _toggles[SPEED_TOGGLE].IsOn ? 1 : 0;
                }
                if (on == 0) continue;
                Rectangle n = new Rectangle(r.Right - S(30), r.Y + (r.Height - S(20)) / 2, S(20), S(20));
                DrawBox(g, n, 10, Accent, Accent);
                DrawString(g, on.ToString(), _fMonoSmall, n, Ink, CenterMid);
            }

            Rectangle cr = CoverRect;
            using (GraphicsPath gp = RoundPath(cr.X + 0.5f, cr.Y + 0.5f, cr.Width - 1, cr.Height - 1, 11f * _scale))
            {
                if (_coverScaled != null)
                {
                    using (TextureBrush tb = new TextureBrush(_coverScaled, WrapMode.Clamp))
                    {
                        tb.TranslateTransform(cr.X, cr.Y);
                        g.FillPath(tb, gp);
                    }
                }
                else
                {
                    using (SolidBrush b = new SolidBrush(CardFill)) g.FillPath(b, gp);
                    if (_gameIcon != null)
                        g.DrawIcon(_gameIcon, new Rectangle(cr.X + (cr.Width - S(48)) / 2, cr.Y + S(26), S(48), S(48)));
                }
                using (Pen p = new Pen(CardEdge, 1f)) g.DrawPath(p, gp);
            }

            if (_processRunning)
            {
                DrawString(g, GAME_EXE, _fMonoSmall, new Rectangle(cr.X + S(10), cr.Bottom - S(40), cr.Width - S(16), S(16)), White, LeftMid);
                DrawString(g, "PID " + _gamePid, _fMonoSmall, new Rectangle(cr.X + S(10), cr.Bottom - S(24), cr.Width - S(16), S(16)), Soft, LeftMid);
            }
            else
            {
                Rectangle b = ZoneRect(ID_LAUNCH);
                bool hover = _hoverId == ID_LAUNCH;
                DrawBox(g, b, 8, hover ? White : Mix(Ink, White, 0.1f), hover ? White : Soft);
                DrawString(g, L.T("▶ ゲームを起動", "▶ Start the game"), _fSmall, b, hover ? Ink : White, CenterMid);
            }
        }

        private void DrawTabIcon(Graphics g, int tab, float cx, float cy, Color c)
        {
            float u = _scale;
            using (Pen p = new Pen(c, 1.6f * u))
            using (SolidBrush b = new SolidBrush(c))
            {
                p.StartCap = p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                if (tab == TAB_COMBAT)              // crossed swords
                {
                    for (int s = -1; s <= 1; s += 2)
                    {
                        g.DrawLine(p, cx + s * 7 * u, cy - 7 * u, cx - s * 5 * u, cy + 5 * u);
                        g.DrawLine(p, cx - s * 6.5f * u, cy + 1.5f * u, cx - s * 1.5f * u, cy + 6.5f * u);
                        g.DrawLine(p, cx - s * 5 * u, cy + 5 * u, cx - s * 7 * u, cy + 7 * u);
                    }
                }
                else if (tab == TAB_EXPLORE)        // compass
                {
                    g.DrawEllipse(p, cx - 8 * u, cy - 8 * u, 16 * u, 16 * u);
                    g.FillPolygon(b, new PointF[] { new PointF(cx + 4 * u, cy - 4.5f * u), new PointF(cx + 1.6f * u, cy + 1.6f * u),
                        new PointF(cx - 4 * u, cy + 4.5f * u), new PointF(cx - 1.6f * u, cy - 1.6f * u) });
                }
                else if (tab == TAB_GROWTH)         // crystal
                {
                    PointF top = new PointF(cx, cy - 8.5f * u), bottom = new PointF(cx, cy + 8.5f * u);
                    PointF left = new PointF(cx - 6 * u, cy - 1.5f * u), right = new PointF(cx + 6 * u, cy - 1.5f * u);
                    g.DrawPolygon(p, new PointF[] { top, right, bottom, left });
                    g.DrawLines(p, new PointF[] { left, new PointF(cx, cy + 1.5f * u), right });
                }
                else                                // sliders
                {
                    float[] knob = new float[] { -3f, 4f, -1f };
                    for (int i = 0; i < 3; i++)
                    {
                        float y = cy + (i - 1) * 6 * u;
                        g.DrawLine(p, cx - 8 * u, y, cx + 8 * u, y);
                        g.FillEllipse(b, cx + (knob[i] - 2.6f) * u, y - 2.6f * u, 5.2f * u, 5.2f * u);
                    }
                }
            }
        }

        private void DrawToggleCard(Graphics g, int index)
        {
            CheatToggleItem t = _toggles[index];
            Rectangle r = ZoneRect(ID_TOGGLE + index);
            DrawCard(g, r, _hoverId == ID_TOGGLE + index, t.Anim);
            Rectangle line = index == SPEED_TOGGLE ? new Rectangle(r.X, r.Y, r.Width, S(52)) : r;
            DrawToggle(g, line, t.Anim);
            int left = DrawKey(g, t, line.Right - S(72), line.Y + line.Height / 2);
            DrawCaption(g, r.X + S(14), line.Y + (line.Height - S(38)) / 2, left - S(10), t.Title, t.Info);
        }

        private bool IsFlashing(int action) { return DateTime.UtcNow < _actions[action].FlashUntil; }

        private void DrawCombatTab(Graphics g)
        {
            foreach (int i in CombatToggles) DrawToggleCard(g, i);

            CheatActionItem win = _actions[WIN_ACTION];
            Rectangle r = ZoneRect(ID_ACTION + WIN_ACTION);
            bool hot = _hoverId == ID_ACTION + WIN_ACTION || IsFlashing(WIN_ACTION);
            Color fill = hot ? Mix(Accent, Color.White, 0.45f) : Accent;
            DrawBox(g, r, 11, fill, fill);
            DrawTabIcon(g, TAB_COMBAT, r.X + 30f * _scale, r.Y + r.Height / 2f, Ink);
            int left = DrawKey(g, win, r.Right - S(14), r.Y + r.Height / 2);
            int top = r.Y + (r.Height - S(38)) / 2, x = r.X + S(56);
            DrawString(g, win.Title, _fRow, new Rectangle(x, top, left - x, S(20)), Ink, LeftMid);
            DrawString(g, win.Info, _fSmall, new Rectangle(x, top + S(20), left - x, S(17)), Ink, LeftMid);
        }

        private void DrawExploreTab(Graphics g)
        {
            foreach (int i in ExploreToggles) DrawToggleCard(g, i);
            DrawToggleCard(g, SPEED_TOGGLE);

            Rectangle s = ZoneRect(ID_SPEED);
            int pad = S(8), n = _speedOptions.Length;
            DrawSlider(g, s, _speedIdx / (float)(n - 1), _hoverId == ID_SPEED || _dragId == ID_SPEED);
            for (int i = 0; i < n; i++)
            {
                int x = s.X + pad + (s.Width - pad * 2) * i / (n - 1);
                string text = _speedOptions[i].ToString("0.0") + "x";
                int tw = TextWidth(text, _fMonoSmall) + S(2);
                int tx = Math.Max(s.X, Math.Min(s.Right - tw, x - tw / 2));
                DrawString(g, text, _fMonoSmall, new Rectangle(tx, s.Y + S(18), tw, S(14)), i == _speedIdx ? Accent : Dim, Line);
            }
        }

        private void DrawGrowthTab(Graphics g)
        {
            CheatActionItem gold = _actions[GOLD_ACTION];
            Rectangle card = R(CX, CY, CW, 68);
            DrawCard(g, card, false, IsFlashing(GOLD_ACTION) ? 1f : 0f);
            DrawBox(g, _goldBoxRect, 8, Ink, _goldAmountBox.Focused ? Accent : CardEdge);
            Rectangle add = ZoneRect(ID_ACTION + GOLD_ACTION);
            Color fill = _hoverId == ID_ACTION + GOLD_ACTION ? Mix(Accent, Color.White, 0.45f) : Accent;
            DrawBox(g, add, 8, fill, fill);
            DrawString(g, L.T("追加", "Add"), _fRow, add, Ink, CenterMid);
            int left = DrawKey(g, gold, _goldBoxRect.X - S(10), card.Y + card.Height / 2);
            DrawCaption(g, card.X + S(14), card.Y + (card.Height - S(38)) / 2, left - S(10), gold.Title, gold.Info);

            for (int i = 1; i <= 6; i++)
            {
                CheatActionItem a = _actions[i];
                Rectangle r = ZoneRect(ID_ACTION + i);
                DrawCard(g, r, _hoverId == ID_ACTION + i, IsFlashing(i) ? 1f : 0f);
                int keyX = DrawKey(g, a, r.Right - S(12), r.Y + S(21));
                DrawString(g, a.Title, _fRow, new Rectangle(r.X + S(14), r.Y + S(11), keyX - r.X - S(20), S(20)), White, LeftMid);
                DrawString(g, a.Info, _fSmall, new Rectangle(r.X + S(14), r.Y + S(36), r.Width - S(26), S(36)), Soft, Wrapped);
            }
        }

        private void DrawSettingsTab(Graphics g)
        {
            int pad = S(14);
            Rectangle keys = R(CX, CY, CW, 76);
            DrawCard(g, keys, false, 0f);
            DrawCaption(g, keys.X + pad, keys.Y + S(19), ZoneRect(ID_NUMPAD).X - S(10), L.T("ホットキー", "Hotkeys"),
                _laptopKeyMode ? L.T("Alt+数字 / Ctrl+数字 で操作します。", "Alt+digit / Ctrl+digit")
                               : L.T("テンキーと Ctrl+テンキー で操作します。", "Numpad and Ctrl+numpad"));
            DrawChoice(g, ID_NUMPAD, L.T("テンキー", "Numpad"), !_laptopKeyMode);
            DrawChoice(g, ID_LAPTOP, L.T("ノートPC", "Laptop"), _laptopKeyMode);

            Rectangle sound = ZoneRect(ID_SOUND);
            DrawCard(g, sound, _hoverId == ID_SOUND, _soundAnim);
            DrawToggle(g, sound, _soundAnim);
            DrawCaption(g, sound.X + pad, sound.Y + S(19), sound.Right - S(66), L.T("効果音", "Sound"), L.T("切り替えたときに音を鳴らします。", "Beeps when something changes."));

            Rectangle lang = R(CX + COL_W + 8, CY + 84, COL_W, 76);
            DrawCard(g, lang, false, 0f);
            DrawCaption(g, lang.X + pad, lang.Y + S(19), ZoneRect(ID_JA).X - S(8), L.T("言語", "Language"), L.T("Language", "言語"));
            DrawChoice(g, ID_JA, "日本語", !L.En);
            DrawChoice(g, ID_EN, "English", L.En);

            Rectangle op = R(CX, CY + 168, COL_W, 100);
            DrawCard(g, op, false, 0f);
            Rectangle line = new Rectangle(op.X + pad, op.Y + S(16), op.Width - pad * 2, S(22));
            DrawString(g, L.T("ウィンドウの不透明度", "Window opacity"), _fRow, line, White, LeftMid);
            DrawString(g, Prefs.Opacity + "%", _fMono, line, Accent, RightMid);
            DrawSlider(g, ZoneRect(ID_OPACITY), OpacityFraction, _hoverId == ID_OPACITY || _dragId == ID_OPACITY);

            Rectangle ac = R(CX + COL_W + 8, CY + 168, COL_W, 100);
            DrawCard(g, ac, false, 0f);
            DrawString(g, L.T("アクセントカラー", "Accent color"), _fRow, new Rectangle(ac.X + pad, ac.Y + S(16), ac.Width - pad * 2, S(22)), White, LeftMid);
            for (int i = 0; i < Accents.Length; i++)
            {
                Rectangle r = ZoneRect(ID_ACCENT + i);
                bool selected = Prefs.Accent == i;
                DrawBox(g, r, 8, Mix(Ink, Accents[i], selected ? 0.24f : 0.06f), selected ? Accents[i] : (_hoverId == ID_ACCENT + i ? Soft : CardEdge));
                using (SolidBrush b = new SolidBrush(Accents[i]))
                    g.FillEllipse(b, r.X + S(11), r.Y + (r.Height - S(10)) / 2f, S(10), S(10));
                DrawString(g, AccentName(i), _fSmall, new Rectangle(r.X + S(28), r.Y, r.Width - S(30), r.Height), selected ? White : Soft, LeftMid);
            }

            Rectangle reset = ZoneRect(ID_RESET);
            bool hot = _hoverId == ID_RESET;
            DrawBox(g, reset, 11, Mix(Ink, Crimson, hot ? 0.34f : 0.16f), Mix(Ink, Crimson, hot ? 1f : 0.6f));
            DrawString(g, L.T("すべてのスイッチを OFF", "Turn all switches OFF"), _fRow, reset, White, CenterMid);
        }

        private void DrawLog(Graphics g)
        {
            DrawString(g, L.T("実行ログ", "LOG"), _fSmall, R(20, LOG_Y + 6, 200, 18), Soft, LeftMid);
            DrawString(g, L.T("Insert: 表示 / 最小化", "Insert: show / minimize"), _fSmall, R(BASE_W - 320, LOG_Y + 6, 300, 18), Dim, RightMid);

            int first = Math.Max(0, _log.Count - LOG_LINES - _logScroll);
            for (int i = 0; i < LOG_LINES && first + i < _log.Count; i++)
            {
                LogLine l = _log[first + i];
                int y = LOG_Y + 25 + i * 17;
                DrawString(g, "[" + l.Time + "]", _fMonoSmall, R(20, y, 70, 17), Dim, LeftMid);
                DrawString(g, l.Text, _fSmall, R(92, y, BASE_W - 112, 17),
                    l.Kind == Note.Good ? Silver : l.Kind == Note.Warn ? Crimson : White, LeftMid);
            }
        }
    }
}
