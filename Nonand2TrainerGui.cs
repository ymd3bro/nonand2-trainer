using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Nonand2PlusTrainer
{
    static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main()
        {
            try { SetProcessDPIAware(); } catch { }
            L.Load();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool createdNew;
            using (Mutex mtx = new Mutex(true, "Local\\Nonand2PlusTrainerGuiMutex", out createdNew))
            {
                // A second window would fight the first one over the toggle bytes in shared memory
                if (!createdNew)
                {
                    MessageBox.Show(L.T("トレーナーはすでに起動しています。", "The trainer is already running."), "Plus 17 Trainer",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Application.Run(new TrainerForm());
            }
        }
    }

    // Display language. The choice is kept in "nonand2_Trainer.lang" next to the exe; without that
    // file the window is Japanese on a PC with Japanese regional or display settings, else English.
    public static class L
    {
        public static bool En;

        public static string T(string ja, string en) { return En ? en : ja; }

        private static string FilePath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "nonand2_Trainer.lang"); }
        }

        public static void Load()
        {
            En = CultureInfo.CurrentCulture.TwoLetterISOLanguageName != "ja" &&
                 CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "ja";
            try
            {
                if (!File.Exists(FilePath)) return;
                string saved = File.ReadAllText(FilePath).Trim().ToLowerInvariant();
                if (saved == "en") En = true;
                else if (saved == "ja") En = false;
            }
            catch { }
        }

        public static void Save()
        {
            // A read-only folder only means that the choice is not remembered
            try { File.WriteAllText(FilePath, En ? "en" : "ja"); } catch { }
        }
    }

    // One line of the option list: hotkey, switch, name
    public class CheatRow
    {
        public string TitleJa, TitleEn;
        public string InfoJa, InfoEn;
        public string Title { get { return L.T(TitleJa, TitleEn); } }
        public string Info { get { return L.T(InfoJa, InfoEn); } }   // shown as a tooltip on the "!" mark
        public string NumKeyLabel;
        public string AltKeyLabel;
        public int VkNum;
        public bool NeedCtrlNum;
        public int VkAlt;
        public bool NeedCtrlAlt;
        public bool NeedAltAlt;
        public Rectangle RowRect;    // click area
        public Rectangle KeyRect;
        public Rectangle SwitchRect;
        public Rectangle LabelRect;
        public Rectangle InfoRect;
    }

    public class CheatToggleItem : CheatRow
    {
        public bool IsOn;
        public int MmfOffset;
    }

    public class CheatActionItem : CheatRow
    {
        public int CmdType;
        public int DefaultValue;
        public bool HasCustomAmount;
        public DateTime FlashUntil;
    }

    public class TrainerForm : Form
    {
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);

        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HT_CAPTION = 0x2;

        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12; // Alt
        private const int VK_NUMPAD0 = 0x60;
        private const int VK_NUMPAD1 = 0x61;
        private const int VK_NUMPAD2 = 0x62;
        private const int VK_NUMPAD3 = 0x63;
        private const int VK_NUMPAD4 = 0x64;
        private const int VK_NUMPAD5 = 0x65;
        private const int VK_NUMPAD6 = 0x66;
        private const int VK_NUMPAD7 = 0x67;
        private const int VK_NUMPAD8 = 0x68;
        private const int VK_NUMPAD9 = 0x69;

        // Must match Nonand2TrainerBridge.cs (v2 = instant commands go through a ring buffer)
        private const string MMF_NAME = "Local\\Nonand2PlusTrainer_v2";
        private const int MMF_SIZE = 4096;
        private const uint MAGIC_HEADER = 0x4E4F4E32; // "NON2"
        private const int CMD_QUEUE_OFFSET = 128;
        private const int CMD_QUEUE_CAPACITY = 64;
        private const int OFFSET_RESERVED_COUNT = 108;

        private static string GameTitle
        {
            get
            {
                return L.T("存在/しない逐夢者：銀葱の森",
                    "The NOexistenceN of Morphean Paradox : The Forest of Silver Shallots");
            }
        }
        private const string GAME_EXE = "project_nonmp.exe";
        private const string STEAM_APP_ID = "3942480";
        private static string DefaultNote
        {
            get
            {
                return L.T("ホットキーは、ゲームかこの画面が前面にあるときだけ反応します。",
                    "Hotkeys only work while the game or this window is in front.");
            }
        }

        private MemoryMappedFile _mmf;
        private MemoryMappedViewAccessor _acc;

        private List<CheatToggleItem> _toggles = new List<CheatToggleItem>();
        private List<CheatActionItem> _actions = new List<CheatActionItem>();
        private Dictionary<int, bool> _prevKeyDown = new Dictionary<int, bool>();

        private bool _soundEnabled = true;
        private bool _laptopKeyMode = false; // false = Numpad, true = Alt/Ctrl + top row digits
        private float[] _speedOptions = new float[] { 1.5f, 2.0f, 2.5f, 3.0f, 4.0f };
        private int _speedIdx = 2; // 2.5x default

        private int _cmdSeq = 1;
        private int _lastAckSeq = 0;

        private bool _processRunning = false;
        private bool _bridgeConnected = false;
        private int _gamePid = 0;
        private int _liveGold = 0;
        private int _liveCrystal = 0;
        private int _liveReputation = 0;
        private int _liveEnergy = 0;
        private int _liveMaxEnergy = 0;
        private int _liveTeamEnergy = 0;
        private bool _liveInCombat = false;
        private int _liveReserved = 0; // reserved commands the bridge is holding until a save is loaded

        private string _statusToast = DefaultNote;
        private Color _statusToastColor;

        private TextBox _goldAmountBox;
        private ToolTip _tip;
        private CheatRow _tipRow;
        private System.Windows.Forms.Timer _tickTimer;
        private Icon _gameIcon;
        private Image _cover;

        // ---- layout: everything is laid out for 96 DPI and multiplied by _scale ----
        private const int BASE_W = 980;
        private const int BASE_H = 478;
        private const int ROW_H = 25;
        private const int ROWS_Y = 92;
        private const int GROUP_GAP = 10;        // gap between hotkey groups, as in the list above
        private const int LEFT_KEY_X = 196, LEFT_SWITCH_X = 296, LEFT_LABEL_X = 330;
        private const int RIGHT_KEY_X = 592, RIGHT_SWITCH_X = 692, RIGHT_LABEL_X = 726;
        private const int SPEED_ROW = 8;         // index of the game speed toggle

        private float _scale = 1f;
        private Font _fTitle, _fSub, _fHead, _fRow, _fSmall, _fLink, _fMark;

        private Rectangle _btnCloseRect;
        private Rectangle _btnMinRect;
        private Rectangle _btnSoundRect;
        private Rectangle _btnKeyNumRect;
        private Rectangle _btnKeyLaptopRect;
        private Rectangle _btnLangRect;
        private Rectangle _btnLaunchRect;
        private Rectangle _btnSpeedDownRect;
        private Rectangle _btnSpeedUpRect;
        private Rectangle _speedValueRect;
        private Rectangle _btnResetAllRect;
        private Rectangle _coverRect;
        private Point _mousePos = new Point(-1, -1);
        private int _hoverId = -1;

        // Theme: dark panel, orange accents, white bold text
        private readonly Color Bg = Color.FromArgb(33, 33, 33);
        private readonly Color Orange = Color.FromArgb(255, 140, 0);
        private readonly Color OrangeHot = Color.FromArgb(255, 178, 80);
        private readonly Color TextWhite = Color.FromArgb(255, 255, 255);
        private readonly Color TextGray = Color.FromArgb(200, 200, 200);
        private readonly Color TextDim = Color.FromArgb(140, 140, 140);
        private readonly Color LineGray = Color.FromArgb(96, 96, 96);
        private readonly Color SwitchTrack = Color.FromArgb(78, 78, 78);
        private readonly Color SwitchKnob = Color.FromArgb(226, 226, 226);
        private readonly Color GoodGreen = Color.FromArgb(130, 220, 130);

        public TrainerForm()
        {
            this.Text = GameTitle + " Plus 17 Trainer";
            this.FormBorderStyle = FormBorderStyle.None;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = Bg;
            this.DoubleBuffered = true;
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            _statusToastColor = TextGray;

            try
            {
                _gameIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (_gameIcon != null) this.Icon = _gameIcon;
            }
            catch { }
            _cover = LoadCover();

            InitSharedMemory();
            InitCheats();
            // The toggle list did not exist yet when InitSharedMemory ran, so write it now. Without
            // this, toggles left ON by a trainer that was killed stay active in the game while
            // this window shows them as OFF.
            SyncTogglesToMmf();
            InitControls();

            float dpiScale = 1f;
            try
            {
                using (Graphics g = this.CreateGraphics()) dpiScale = g.DpiX / 96f;
            }
            catch { }
            ApplyScale(dpiScale);

            _tickTimer = new System.Windows.Forms.Timer();
            _tickTimer.Interval = 45;
            _tickTimer.Tick += OnTimerTick;
            _tickTimer.Start();
        }

        // The game's own cover picture, read from this PC: a "trainer_cover" file next to the
        // trainer if there is one, otherwise the picture Steam keeps for the library view.
        private static Image LoadCover()
        {
            List<string> candidates = new List<string>();
            try
            {
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                candidates.Add(Path.Combine(dir, "trainer_cover.png"));
                candidates.Add(Path.Combine(dir, "trainer_cover.jpg"));

                string steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
                if (!string.IsNullOrEmpty(steam))
                {
                    string cache = Path.Combine(steam.Replace('/', '\\'), @"appcache\librarycache");
                    candidates.Add(Path.Combine(cache, STEAM_APP_ID + "_library_600x900.jpg"));
                    string appDir = Path.Combine(cache, STEAM_APP_ID);
                    if (Directory.Exists(appDir))
                    {
                        candidates.AddRange(Directory.GetFiles(appDir, "library_capsule.jpg", SearchOption.AllDirectories));
                        candidates.AddRange(Directory.GetFiles(appDir, "library_600x900.jpg", SearchOption.AllDirectories));
                    }
                }
            }
            catch { }

            foreach (string path in candidates)
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    // from memory, so the file is not kept locked
                    return new Bitmap(new MemoryStream(File.ReadAllBytes(path)));
                }
                catch { }
            }
            return null;
        }

        private void InitSharedMemory()
        {
            try
            {
                _mmf = MemoryMappedFile.CreateOrOpen(MMF_NAME, MMF_SIZE, MemoryMappedFileAccess.ReadWrite);
                _acc = _mmf.CreateViewAccessor(0, MMF_SIZE, MemoryMappedFileAccess.ReadWrite);
                _acc.Write(0, MAGIC_HEADER);
                _acc.Write(16, _speedOptions[_speedIdx]);
                int existingSeq = _acc.ReadInt32(20);
                _cmdSeq = existingSeq > 0 ? existingSeq : 0;
                _lastAckSeq = _acc.ReadInt32(76);
                SyncTogglesToMmf();
            }
            catch (Exception ex)
            {
                _statusToast = L.T("共有メモリ初期化エラー: ", "Could not open the shared memory: ") + ex.Message;
                _statusToastColor = Orange;
            }
        }

        private void InitCheats()
        {
            // Left column: 9 toggles
            _toggles.Add(new CheatToggleItem {
                TitleJa = "無敵モード", TitleEn = "God Mode",
                InfoJa = "味方のHPダメージ・罠ダメージを完全に無効化します。",
                InfoEn = "Your party takes no HP damage, including trap damage.",
                NumKeyLabel = "Num 1", AltKeyLabel = "Alt+1",
                VkNum = VK_NUMPAD1, NeedCtrlNum = false, VkAlt = '1', NeedAltAlt = true, MmfOffset = 4
            });
            _toggles.Add(new CheatToggleItem {
                TitleJa = "一撃必殺", TitleEn = "One-Hit Kill",
                InfoJa = "敵へのあらゆる攻撃が 9,999,999 ダメージになります。",
                InfoEn = "Every attack on an enemy deals 9,999,999 damage.",
                NumKeyLabel = "Num 2", AltKeyLabel = "Alt+2",
                VkNum = VK_NUMPAD2, NeedCtrlNum = false, VkAlt = '2', NeedAltAlt = true, MmfOffset = 5
            });
            _toggles.Add(new CheatToggleItem {
                TitleJa = "SAN値 無限", TitleEn = "Infinite SAN",
                InfoJa = "スキルのSAN消費がゼロになり、SANダメージも無効になります。",
                InfoEn = "Skills cost no SAN, and SAN damage is blocked.",
                NumKeyLabel = "Num 3", AltKeyLabel = "Alt+3",
                VkNum = VK_NUMPAD3, NeedCtrlNum = false, VkAlt = '3', NeedAltAlt = true, MmfOffset = 6
            });
            _toggles.Add(new CheatToggleItem {
                TitleJa = "スキルクールダウンなし", TitleEn = "No Skill Cooldown",
                InfoJa = "味方全員のスキルを毎ターン続けて使えます。",
                InfoEn = "The whole party can use its skills every turn.",
                NumKeyLabel = "Num 4", AltKeyLabel = "Alt+4",
                VkNum = VK_NUMPAD4, NeedCtrlNum = false, VkAlt = '4', NeedAltAlt = true, MmfOffset = 7
            });
            _toggles.Add(new CheatToggleItem {
                TitleJa = "探索チーム体力 無限", TitleEn = "Infinite Team Stamina",
                InfoJa = "マップ移動で体力が減らなくなり、全回復します。",
                InfoEn = "Moving on the map no longer costs team stamina. Also refills it.",
                NumKeyLabel = "Num 5", AltKeyLabel = "Alt+5",
                VkNum = VK_NUMPAD5, NeedCtrlNum = false, VkAlt = '5', NeedAltAlt = true, MmfOffset = 8
            });
            _toggles.Add(new CheatToggleItem {
                TitleJa = "行動体力 無限", TitleEn = "Infinite Personal Stamina",
                InfoJa = "日常パートの行動スタミナ（時間帯）が減らなくなります。",
                InfoEn = "Daily activities no longer cost stamina.",
                NumKeyLabel = "Num 6", AltKeyLabel = "Alt+6",
                VkNum = VK_NUMPAD6, NeedCtrlNum = false, VkAlt = '6', NeedAltAlt = true, MmfOffset = 9
            });
            _toggles.Add(new CheatToggleItem {
                TitleJa = "アイテム・天賦素材 消費なし", TitleEn = "Unlimited Items / Materials",
                InfoJa = "素材が足りなくても天賦を解放でき、アイテムも減りません。",
                InfoEn = "Unlock talents without enough materials. Items are not used up either.",
                NumKeyLabel = "Num 7", AltKeyLabel = "Alt+7",
                VkNum = VK_NUMPAD7, NeedCtrlNum = false, VkAlt = '7', NeedAltAlt = true, MmfOffset = 10
            });
            _toggles.Add(new CheatToggleItem {
                TitleJa = "料理ルーレット 常に大成功", TitleEn = "Cooking: Always Perfect",
                InfoJa = "どのタイミングで押しても最高判定になります。",
                InfoEn = "You get the best result no matter when you press.",
                NumKeyLabel = "Num 8", AltKeyLabel = "Alt+8",
                VkNum = VK_NUMPAD8, NeedCtrlNum = false, VkAlt = '8', NeedAltAlt = true, MmfOffset = 11
            });
            _toggles.Add(new CheatToggleItem {
                TitleJa = "ゲーム速度を変更", TitleEn = "Game Speed",
                InfoJa = "移動・演出・バトルを高速化します。< > で倍率を選べます。",
                InfoEn = "Speeds up movement, scenes and battles. Choose the multiplier with < >.",
                NumKeyLabel = "Ctrl+Num 7", AltKeyLabel = "Ctrl+7",
                VkNum = VK_NUMPAD7, NeedCtrlNum = true, VkAlt = '7', NeedCtrlAlt = true, MmfOffset = 12
            });

            // Right column: 8 instant actions
            _actions.Add(new CheatActionItem {
                TitleJa = "金貨を追加", TitleEn = "Add Gold",
                InfoJa = "右の数字ぶんの金貨をすぐに加算します。数字は書き換えられます。",
                InfoEn = "Adds the amount on the right at once. You can edit the number.",
                NumKeyLabel = "Num 9", AltKeyLabel = "Alt+9",
                VkNum = VK_NUMPAD9, NeedCtrlNum = false, VkAlt = '9', NeedAltAlt = true,
                CmdType = 1, DefaultValue = 999999, HasCustomAmount = true
            });
            _actions.Add(new CheatActionItem {
                TitleJa = "全仲間の好感度 MAX", TitleEn = "Max Affection (All)",
                InfoJa = "リリス・カレン・シャトールー・フーコ・グリーンの好感度を最大にします。",
                InfoEn = "Maxes out the affection of Lilith, Karen, Sartre, Fouco and Green.",
                NumKeyLabel = "Num 0", AltKeyLabel = "Alt+0",
                VkNum = VK_NUMPAD0, NeedCtrlNum = false, VkAlt = '0', NeedAltAlt = true,
                CmdType = 2, DefaultValue = 9999
            });
            _actions.Add(new CheatActionItem {
                TitleJa = "黒晶 +99,999", TitleEn = "Black Crystal +99,999",
                InfoJa = "天賦ツリー強化用の黒晶を追加します。",
                InfoEn = "Adds Black Crystal, used to upgrade the talent tree.",
                NumKeyLabel = "Ctrl+Num 1", AltKeyLabel = "Ctrl+1",
                VkNum = VK_NUMPAD1, NeedCtrlNum = true, VkAlt = '1', NeedCtrlAlt = true,
                CmdType = 3, DefaultValue = 99999
            });
            _actions.Add(new CheatActionItem {
                TitleJa = "名声 +10,000", TitleEn = "Reputation +10,000",
                InfoJa = "ギルド・街の名声値を 10,000 加算します。",
                InfoEn = "Adds 10,000 reputation.",
                NumKeyLabel = "Ctrl+Num 2", AltKeyLabel = "Ctrl+2",
                VkNum = VK_NUMPAD2, NeedCtrlNum = true, VkAlt = '2', NeedCtrlAlt = true,
                CmdType = 4, DefaultValue = 10000
            });
            _actions.Add(new CheatActionItem {
                TitleJa = "全キャラ経験値 +50,000", TitleEn = "EXP +50,000 (All)",
                InfoJa = "主人公と仲間全員に経験値を加算します。",
                InfoEn = "Gives EXP to the main character and all companions.",
                NumKeyLabel = "Ctrl+Num 3", AltKeyLabel = "Ctrl+3",
                VkNum = VK_NUMPAD3, NeedCtrlNum = true, VkAlt = '3', NeedCtrlAlt = true,
                CmdType = 5, DefaultValue = 50000
            });
            _actions.Add(new CheatActionItem {
                TitleJa = "全キャラ割り振りPt +99", TitleEn = "Allocatable Points +99 (All)",
                InfoJa = "全員の自由ステータス割り振りポイントを 99 加算します。",
                InfoEn = "Gives everyone 99 attribute points to allocate.",
                NumKeyLabel = "Ctrl+Num 4", AltKeyLabel = "Ctrl+4",
                VkNum = VK_NUMPAD4, NeedCtrlNum = true, VkAlt = '4', NeedCtrlAlt = true,
                CmdType = 6, DefaultValue = 99
            });
            _actions.Add(new CheatActionItem {
                TitleJa = "全員の全基礎ステータス +50", TitleEn = "All Attributes +50 (All)",
                InfoJa = "筋力・知力・敏捷・体質・意志・魅力・幸運・狡猾を 50 ずつ上げます。",
                InfoEn = "Strength, Intelligence, Agility, Constitution, Willpower, Charisma, Luck and Cunning +50 each.",
                NumKeyLabel = "Ctrl+Num 5", AltKeyLabel = "Ctrl+5",
                VkNum = VK_NUMPAD5, NeedCtrlNum = true, VkAlt = '5', NeedCtrlAlt = true,
                CmdType = 7, DefaultValue = 50
            });
            _actions.Add(new CheatActionItem {
                TitleJa = "戦闘に即時勝利", TitleEn = "Win Battle Instantly",
                InfoJa = "現在のバトルをすぐ勝利で終わらせ、報酬を受け取ります。",
                InfoEn = "Ends the current battle with a victory and gives its rewards.",
                NumKeyLabel = "Ctrl+Num 6", AltKeyLabel = "Ctrl+6",
                VkNum = VK_NUMPAD6, NeedCtrlNum = true, VkAlt = '6', NeedCtrlAlt = true,
                CmdType = 8, DefaultValue = 1
            });
        }

        private void InitControls()
        {
            // The amount after "金貨を追加": orange digits on the panel, underlined in OnPaint
            _goldAmountBox = new TextBox();
            _goldAmountBox.Text = "999999";
            _goldAmountBox.MaxLength = 10;
            _goldAmountBox.BackColor = Bg;
            _goldAmountBox.ForeColor = Orange;
            _goldAmountBox.BorderStyle = BorderStyle.None;
            _goldAmountBox.TextAlign = HorizontalAlignment.Center;
            // Not a tab stop: as the only control it would otherwise take the focus at start,
            // show its text selected, and block the hotkeys while this window is in front.
            _goldAmountBox.TabStop = false;
            this.Controls.Add(_goldAmountBox);

            _tip = new ToolTip();
            _tip.BackColor = Color.FromArgb(50, 50, 50);
            _tip.ForeColor = Color.White;
            _tip.UseAnimation = false;
            _tip.UseFading = false;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            this.ActiveControl = null;      // start with nothing focused (see InitControls)
        }

        // ------------------------------------------------------------------ layout

        private int S(int v) { return (int)Math.Round(v * _scale); }

        private Rectangle R(int x, int y, int w, int h) { return new Rectangle(S(x), S(y), S(w), S(h)); }

        private Font MakeFont(float px, FontStyle style)
        {
            return new Font(L.En ? "Segoe UI" : "Yu Gothic UI", px * _scale, style, GraphicsUnit.Pixel);
        }

        private int TextWidth(string text, Font font)
        {
            return TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding).Width;
        }

        // Sizes the window for a display scale (1.0 = 96 DPI) and lays everything out again.
        private void ApplyScale(float scale)
        {
            _scale = scale < 0.5f ? 1f : scale;

            Font[] old = new Font[] { _fTitle, _fSub, _fHead, _fRow, _fSmall, _fLink, _fMark };
            _fTitle = MakeFont(19f, FontStyle.Bold);
            _fSub = MakeFont(15f, FontStyle.Bold);
            _fHead = MakeFont(16f, FontStyle.Bold);
            _fRow = MakeFont(14f, FontStyle.Bold);
            _fSmall = MakeFont(12f, FontStyle.Regular);
            _fLink = MakeFont(12f, FontStyle.Underline);
            _fMark = MakeFont(10f, FontStyle.Bold);
            foreach (Font f in old) if (f != null) f.Dispose();

            this.ClientSize = new Size(S(BASE_W), S(BASE_H));
            if (_goldAmountBox != null) _goldAmountBox.Font = _fRow;
            ComputeLayoutRects();
            this.Invalidate();
        }

        private void ComputeLayoutRects()
        {
            int w = ClientSize.Width;

            // top right: [English / 日本語] [o テンキー] [o ノートPC] [o 効果音] [_] [X]
            _btnCloseRect = new Rectangle(w - S(32), S(19), S(18), S(18));
            _btnMinRect = new Rectangle(_btnCloseRect.X - S(27), S(19), S(18), S(18));
            int radioPad = S(10) + S(7);          // dot + gap before the text
            int rx = _btnMinRect.X - S(20);
            _btnSoundRect = RadioRect(ref rx, L.T("効果音", "Sound"), radioPad);
            _btnKeyLaptopRect = RadioRect(ref rx, L.T("ノートPC", "Laptop"), radioPad);
            _btnKeyNumRect = RadioRect(ref rx, L.T("テンキー", "Numpad"), radioPad);
            int langW = TextWidth(OtherLanguage, _fLink) + S(4);
            _btnLangRect = new Rectangle(rx - S(4) - langW, S(19), langW, S(19));

            _coverRect = R(10, 62, 172, 230);

            // left panel links
            _btnLaunchRect = new Rectangle(S(10), S(404), TextWidth(L.T("ゲームを起動 (▶)", "Start the game (▶)"), _fLink) + S(4), S(17));
            _btnResetAllRect = new Rectangle(S(10), S(423), TextWidth(L.T("すべてのスイッチを OFF", "Turn all switches OFF"), _fLink) + S(4), S(17));

            for (int i = 0; i < _toggles.Count; i++)
            {
                int y = ROWS_Y + i * ROW_H + (i >= SPEED_ROW ? GROUP_GAP : 0);
                LayoutRow(_toggles[i], LEFT_KEY_X, LEFT_SWITCH_X, LEFT_LABEL_X, y);
            }
            for (int i = 0; i < _actions.Count; i++)
            {
                int y = ROWS_Y + i * ROW_H + (i >= 2 ? GROUP_GAP : 0);
                LayoutRow(_actions[i], RIGHT_KEY_X, RIGHT_SWITCH_X, RIGHT_LABEL_X, y);
            }

            // game speed:  name  <  2.5  >  (!)
            CheatRow speed = _toggles[SPEED_ROW];
            int sx = speed.LabelRect.Right + S(8);
            _btnSpeedDownRect = new Rectangle(sx, speed.LabelRect.Y, S(14), speed.LabelRect.Height);
            _speedValueRect = new Rectangle(_btnSpeedDownRect.Right, speed.LabelRect.Y, S(44), speed.LabelRect.Height);
            _btnSpeedUpRect = new Rectangle(_speedValueRect.Right, speed.LabelRect.Y, S(14), speed.LabelRect.Height);
            speed.InfoRect = InfoRectAt(_btnSpeedUpRect.Right + S(6), speed.LabelRect);

            // gold:  name  999999  (!)
            CheatRow gold = _actions[0];
            if (_goldAmountBox != null)
            {
                int boxH = _goldAmountBox.PreferredHeight;
                _goldAmountBox.Bounds = new Rectangle(gold.LabelRect.Right + S(8),
                    gold.LabelRect.Y + (gold.LabelRect.Height - boxH) / 2, S(76), boxH);
                gold.InfoRect = InfoRectAt(_goldAmountBox.Right + S(8), gold.LabelRect);
            }
        }

        private Rectangle RadioRect(ref int right, string text, int radioPad)
        {
            int width = radioPad + TextWidth(text, _fHead);
            Rectangle r = new Rectangle(right - width, S(16), width, S(24));
            right = r.X - S(16);
            return r;
        }

        private void LayoutRow(CheatRow row, int keyX, int switchX, int labelX, int y)
        {
            int labelW = TextWidth(row.Title, _fRow);
            row.KeyRect = R(keyX, y, switchX - keyX - 4, ROW_H);
            row.SwitchRect = new Rectangle(S(switchX), S(y) + (S(ROW_H) - S(14)) / 2, S(27), S(14));
            row.LabelRect = new Rectangle(S(labelX), S(y), labelW, S(ROW_H));
            row.RowRect = Rectangle.FromLTRB(S(keyX), S(y), row.LabelRect.Right, S(y + ROW_H));
            row.InfoRect = InfoRectAt(row.LabelRect.Right + S(6), row.LabelRect);
        }

        private Rectangle InfoRectAt(int x, Rectangle line)
        {
            int d = S(13);
            return new Rectangle(x, line.Y + (line.Height - d) / 2, d, d);
        }

        // ------------------------------------------------------------------ logic (unchanged)

        private void SyncTogglesToMmf()
        {
            if (_acc == null) return;
            _acc.Write(0, MAGIC_HEADER);
            foreach (var t in _toggles)
            {
                _acc.Write(t.MmfOffset, (byte)(t.IsOn ? 1 : 0));
            }
            _acc.Write(16, _speedOptions[_speedIdx]);
        }

        private void PlayFeedbackSound(bool activate)
        {
            if (!_soundEnabled) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (activate)
                    {
                        Console.Beep(880, 55);
                        Console.Beep(1175, 65);
                    }
                    else
                    {
                        Console.Beep(660, 65);
                    }
                }
                catch
                {
                    try { SystemSounds.Asterisk.Play(); } catch { }
                }
            });
        }

        private void SetNote(string text, Color color)
        {
            _statusToast = text;
            _statusToastColor = color;
        }

        private void ToggleCheat(CheatToggleItem item)
        {
            item.IsOn = !item.IsOn;
            SyncTogglesToMmf();

            // When infinite stamina toggles turn ON, also queue a stamina refill!
            if (item.IsOn && (item.MmfOffset == 8 || item.MmfOffset == 9))
            {
                SendCommand(9, 999, null);
            }

            PlayFeedbackSound(item.IsOn);
            SetNote(string.Format(L.T("[{0}] を {1} にしました", "[{0}] turned {1}"), item.Title, item.IsOn ? "ON" : "OFF"),
                item.IsOn ? Orange : TextGray);
            this.Invalidate();
        }

        private void TriggerAction(CheatActionItem item)
        {
            int val = item.DefaultValue;
            if (item.HasCustomAmount)
            {
                if (!int.TryParse(_goldAmountBox.Text.Trim().Replace(",", ""), out val) || val == 0)
                {
                    val = 999999;
                    _goldAmountBox.Text = "999999";
                }
            }
            item.FlashUntil = DateTime.UtcNow.AddMilliseconds(350);
            SendCommand(item.CmdType, val, item.Title);
            PlayFeedbackSound(true);
            this.Invalidate();
        }

        private void SendCommand(int cmdType, int cmdVal, string label)
        {
            if (_acc == null) return;

            // Commands wait in a ring buffer until the game takes them, so several can be
            // queued while the game is not running. Refuse new ones rather than overwrite.
            int waiting = _cmdSeq - _acc.ReadInt32(76);
            if (waiting >= CMD_QUEUE_CAPACITY)
            {
                if (!string.IsNullOrEmpty(label))
                {
                    SetNote(string.Format(L.T("予約がいっぱいです（{0}件）。ゲームを起動して反映させてください", "The queue is full ({0}). Start the game so that it can be applied."), waiting), Orange);
                }
                return;
            }

            int next = _cmdSeq + 1;
            int slot = CMD_QUEUE_OFFSET + (next % CMD_QUEUE_CAPACITY) * 8;
            _acc.Write(slot, cmdType);
            _acc.Write(slot + 4, cmdVal);
            Thread.MemoryBarrier();
            _acc.Write(20, next);
            _cmdSeq = next;

            if (!string.IsNullOrEmpty(label))
            {
                if (_bridgeConnected)
                {
                    SetNote(string.Format(L.T("[{0}] を実行しました", "[{0}] done"), label), GoodGreen);
                }
                else
                {
                    SetNote(string.Format(L.T("[{0}] を予約しました（予約 {1}件・セーブデータ読み込み後に自動反映）", "[{0}] queued ({1} waiting, applied automatically after a save is loaded)"), label, waiting + 1), Orange);
                }
            }
        }

        private bool IsKeyJustPressed(int vk)
        {
            bool down = (GetAsyncKeyState(vk) & 0x8000) != 0;
            bool wasDown = false;
            _prevKeyDown.TryGetValue(vk, out wasDown);
            _prevKeyDown[vk] = down;
            return down && !wasDown;
        }

        // Hotkeys are read with GetAsyncKeyState, which sees keys typed into ANY program. Only act
        // on them while the game or this window is in front, so typing digits elsewhere (a
        // spreadsheet, Ctrl+1 in a browser) cannot flip cheats or queue commands.
        private readonly uint _ownPid = (uint)Process.GetCurrentProcess().Id;

        private bool IsGameOrTrainerInFront()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            uint pid;
            GetWindowThreadProcessId(fg, out pid);
            return pid == _ownPid || (_gamePid != 0 && pid == (uint)_gamePid);
        }

        private bool HotkeyMatches(CheatRow row, int vk, bool ctrl, bool alt)
        {
            if (!_laptopKeyMode) return row.VkNum == vk && row.NeedCtrlNum == ctrl && !alt;
            return row.VkAlt == vk && row.NeedCtrlAlt == ctrl && row.NeedAltAlt == alt;
        }

        private void PollHotkeys()
        {
            // Do not trigger single-key combos while typing in the Gold textbox
            if (_goldAmountBox != null && _goldAmountBox.Focused) return;

            bool inFront = IsGameOrTrainerInFront();

            bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
            bool alt = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;

            // Scan all distinct VKs we care about
            int[] vks = _laptopKeyMode
                ? new int[] { '0', '1', '2', '3', '4', '5', '6', '7', '8', '9' }
                : new int[] { VK_NUMPAD0, VK_NUMPAD1, VK_NUMPAD2, VK_NUMPAD3, VK_NUMPAD4, VK_NUMPAD5, VK_NUMPAD6, VK_NUMPAD7, VK_NUMPAD8, VK_NUMPAD9 };

            foreach (int vk in vks)
            {
                // Always poll so the key state stays current, but ignore presses made elsewhere
                if (!IsKeyJustPressed(vk)) continue;
                if (!inFront) continue;

                foreach (var t in _toggles)
                {
                    if (HotkeyMatches(t, vk, ctrl, alt))
                    {
                        ToggleCheat(t);
                        return;
                    }
                }
                foreach (var a in _actions)
                {
                    if (HotkeyMatches(a, vk, ctrl, alt))
                    {
                        TriggerAction(a);
                        return;
                    }
                }
            }
        }

        private int _procCheckCounter = 0;
        private bool _flashShown = false;
        private void OnTimerTick(object sender, EventArgs e)
        {
            PollHotkeys();

            // Repaint once when a switch's flash runs out; nothing else would redraw the
            // row, so after a hotkey press it used to stay highlighted until the mouse moved.
            bool flashing = false;
            DateTime nowUtc = DateTime.UtcNow;
            foreach (var a in _actions)
            {
                if (nowUtc < a.FlashUntil) { flashing = true; break; }
            }
            if (_flashShown && !flashing) this.Invalidate();
            _flashShown = flashing;

            _procCheckCounter++;
            if (_procCheckCounter >= 6) // every ~270ms
            {
                _procCheckCounter = 0;
                bool changed = false;

                try
                {
                    Process[] procs = Process.GetProcessesByName("project_nonmp");
                    bool running = procs != null && procs.Length > 0;
                    int pid = running ? procs[0].Id : 0;
                    if (procs != null) { foreach (var p in procs) p.Dispose(); }
                    if (running != _processRunning || pid != _gamePid)
                    {
                        _processRunning = running;
                        _gamePid = pid;
                        changed = true;
                    }
                }
                catch { }

                if (_acc != null)
                {
                    long hbTicks = _acc.ReadInt64(64);
                    long ageMs = (DateTime.UtcNow.Ticks - hbTicks) / TimeSpan.TicksPerMillisecond;
                    bool connected = _processRunning && hbTicks > 0 && ageMs < 2500;

                    int ack = _acc.ReadInt32(76);
                    int g = _acc.ReadInt32(80);
                    int c = _acc.ReadInt32(84);
                    int r = _acc.ReadInt32(88);
                    int en = _acc.ReadInt32(92);
                    int men = _acc.ReadInt32(96);
                    int ten = _acc.ReadInt32(100);
                    bool comb = _acc.ReadByte(104) != 0;
                    // The count is only meaningful while a bridge is alive; a stale value from a
                    // closed game must not be mistaken for reservations of the next one.
                    int reserved = connected ? _acc.ReadInt32(OFFSET_RESERVED_COUNT) : 0;

                    if (connected && _liveReserved > 0 && reserved == 0)
                    {
                        SetNote(string.Format(L.T("予約していた {0}件 をゲームに反映しました", "Queued actions applied to the game: {0}"), _liveReserved), GoodGreen);
                    }
                    else if (connected && _liveReserved > 0 && reserved < 0)
                    {
                        SetNote(string.Format(L.T("予約していた {0}件 は反映できませんでした。ゲーム内でもう一度押してください", "Queued actions that could not be applied: {0}. Press them again in the game."), _liveReserved), Orange);
                    }

                    if (connected != _bridgeConnected || g != _liveGold || c != _liveCrystal ||
                        r != _liveReputation || en != _liveEnergy || men != _liveMaxEnergy || ten != _liveTeamEnergy ||
                        comb != _liveInCombat || reserved != _liveReserved)
                    {
                        _liveReserved = reserved;
                        _bridgeConnected = connected;
                        _liveGold = g;
                        _liveCrystal = c;
                        _liveReputation = r;
                        _liveEnergy = en;
                        _liveMaxEnergy = men;
                        _liveTeamEnergy = ten;
                        _liveInCombat = comb;
                        changed = true;
                    }

                    if (ack != _lastAckSeq && ack > 0)
                    {
                        _lastAckSeq = ack;
                        changed = true;
                    }
                }

                if (changed) this.Invalidate();
            }
        }

        private void LaunchGame()
        {
            // The game exe next to the trainer if the trainer sits in the game folder,
            // otherwise ask Steam to start the game.
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, GAME_EXE);
                if (File.Exists(path))
                {
                    ProcessStartInfo psi = new ProcessStartInfo(path);
                    psi.WorkingDirectory = Path.GetDirectoryName(path);
                    Process.Start(psi);
                }
                else
                {
                    Process.Start("steam://rungameid/" + STEAM_APP_ID);
                }
                SetNote(L.T("ゲーム (" + GAME_EXE + ") を起動しています...", "Starting the game (" + GAME_EXE + ")..."), Orange);
            }
            catch (Exception ex)
            {
                SetNote(L.T("起動できませんでした。Steamからゲームを起動してください: ", "Could not start the game. Please start it from Steam: ") + ex.Message, Orange);
            }
            this.Invalidate();
        }

        // ------------------------------------------------------------------ mouse

        // What the mouse is over: -1 nothing, 1..10 header/panel controls, 100+ toggle rows, 200+ action rows
        private int HitTest(Point p)
        {
            if (_btnCloseRect.Contains(p)) return 1;
            if (_btnMinRect.Contains(p)) return 2;
            if (_btnSoundRect.Contains(p)) return 3;
            if (_btnKeyNumRect.Contains(p)) return 4;
            if (_btnKeyLaptopRect.Contains(p)) return 5;
            if (!_processRunning && _btnLaunchRect.Contains(p)) return 6;
            if (_btnResetAllRect.Contains(p)) return 7;
            if (_btnSpeedDownRect.Contains(p)) return 8;
            if (_btnSpeedUpRect.Contains(p)) return 9;
            if (_btnLangRect.Contains(p)) return 10;
            for (int i = 0; i < _toggles.Count; i++) if (_toggles[i].RowRect.Contains(p)) return 100 + i;
            for (int i = 0; i < _actions.Count; i++) if (_actions[i].RowRect.Contains(p)) return 200 + i;
            return -1;
        }

        private CheatRow InfoMarkAt(Point p)
        {
            foreach (var t in _toggles) if (t.InfoRect.Contains(p)) return t;
            foreach (var a in _actions) if (a.InfoRect.Contains(p)) return a;
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _mousePos = e.Location;

            int hit = HitTest(e.Location);
            this.Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
            if (hit != _hoverId)
            {
                _hoverId = hit;
                this.Invalidate();
            }

            CheatRow mark = InfoMarkAt(e.Location);
            if (mark != _tipRow)
            {
                _tipRow = mark;
                if (mark == null) _tip.Hide(this);
                else _tip.Show(mark.Info, this, mark.InfoRect.Right + S(6), mark.InfoRect.Bottom + S(4), 8000);
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _mousePos = new Point(-1, -1);
            if (_hoverId != -1)
            {
                _hoverId = -1;
                this.Invalidate();
            }
        }

        private void SetSpeedIndex(int idx)
        {
            if (idx < 0 || idx >= _speedOptions.Length) return;
            _speedIdx = idx;
            SyncTogglesToMmf();
            SetNote(string.Format(L.T("ゲーム速度の倍率を {0:0.0} 倍にしました", "Game speed multiplier set to x{0:0.0}"), _speedOptions[_speedIdx]), Orange);
            this.Invalidate();
        }

        // The link shows the language it switches to, in that language
        private static string OtherLanguage { get { return L.En ? "日本語" : "English"; } }

        private void SwitchLanguage()
        {
            L.En = !L.En;
            L.Save();
            this.Text = GameTitle + " Plus 17 Trainer";
            _tipRow = null;
            _tip.Hide(this);
            SetNote(DefaultNote, TextGray);
            ApplyScale(_scale);     // other font and text widths: lay everything out again
        }

        private void SetKeyMode(bool laptop)
        {
            if (_laptopKeyMode == laptop) return;
            _laptopKeyMode = laptop;
            SetNote(laptop ? L.T("ホットキーを ノートPC用（Alt+数字 / Ctrl+数字）に切り替えました", "Hotkeys switched to laptop mode (Alt+digit / Ctrl+digit)")
                           : L.T("ホットキーを テンキー（Num）に切り替えました", "Hotkeys switched to the numpad (Num)"), Orange);
            this.Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            if (_goldAmountBox != null && _goldAmountBox.Focused && !_goldAmountBox.Bounds.Contains(e.Location))
            {
                this.ActiveControl = null;
            }

            int hit = HitTest(e.Location);
            switch (hit)
            {
                case 1:
                    this.Close();
                    return;
                case 2:
                    this.WindowState = FormWindowState.Minimized;
                    return;
                case 3:
                    _soundEnabled = !_soundEnabled;
                    if (_soundEnabled) PlayFeedbackSound(true);
                    this.Invalidate();
                    return;
                case 4:
                    SetKeyMode(false);
                    return;
                case 5:
                    SetKeyMode(true);
                    return;
                case 6:
                    LaunchGame();
                    return;
                case 7:
                    foreach (var t in _toggles) t.IsOn = false;
                    SyncTogglesToMmf();
                    PlayFeedbackSound(false);
                    SetNote(L.T("すべてのスイッチを OFF にしました", "All switches turned OFF"), TextGray);
                    this.Invalidate();
                    return;
                case 8:
                    SetSpeedIndex(_speedIdx - 1);
                    return;
                case 9:
                    SetSpeedIndex(_speedIdx + 1);
                    return;
                case 10:
                    SwitchLanguage();
                    return;
            }
            if (hit >= 200)
            {
                TriggerAction(_actions[hit - 200]);
                return;
            }
            if (hit >= 100)
            {
                ToggleCheat(_toggles[hit - 100]);
                return;
            }

            // Anywhere else drags the window
            ReleaseCapture();
            SendMessage(this.Handle, WM_NCLBUTTONDOWN, HT_CAPTION, 0);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            try
            {
                if (_tickTimer != null) _tickTimer.Stop();
                if (_acc != null)
                {
                    // Reset toggles & speed cleanly when closing Trainer so game returns to normal state
                    for (int i = 4; i <= 12; i++) _acc.Write(i, (byte)0);
                    _acc.Write(16, 1.0f);
                    _acc.Dispose();
                }
                if (_mmf != null) _mmf.Dispose();
            }
            catch { }
            base.OnFormClosing(e);
        }

        // ------------------------------------------------------------------ painting

        private const TextFormatFlags LeftMid = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                                                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        private const TextFormatFlags CenterMid = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                                                  TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;

        private static GraphicsPath Pill(Rectangle r)
        {
            int d = r.Height;
            GraphicsPath gp = new GraphicsPath();
            gp.AddArc(r.X, r.Y, d, d, 90, 180);
            gp.AddArc(r.Right - d, r.Y, d, d, 270, 180);
            gp.CloseFigure();
            return gp;
        }

        // Round knob on a short track: knob left = off, knob right on an orange track = on
        private void DrawSwitch(Graphics g, Rectangle r, bool on)
        {
            int inset = Math.Max(1, S(2));
            Rectangle track = new Rectangle(r.X + inset, r.Y + inset, r.Width - inset * 2, r.Height - inset * 2);
            using (GraphicsPath gp = Pill(track))
            using (SolidBrush br = new SolidBrush(on ? Orange : SwitchTrack))
                g.FillPath(br, gp);
            int d = r.Height;
            int kx = on ? r.Right - d : r.X;
            using (SolidBrush kb = new SolidBrush(on ? Color.White : SwitchKnob))
                g.FillEllipse(kb, kx, r.Y, d, d);
        }

        // Option in the title bar: white dot = off, orange ring and orange text = selected
        private void DrawRadio(Graphics g, Rectangle r, string text, bool selected, bool hover)
        {
            int d = S(10);
            int cy = r.Y + (r.Height - d) / 2 + 1;
            Color c = selected ? Orange : (hover ? OrangeHot : TextWhite);
            if (selected)
            {
                using (Pen p = new Pen(Orange, Math.Max(1.5f, 2f * _scale)))
                    g.DrawEllipse(p, r.X + 1, cy + 1, d - 2, d - 2);
            }
            else
            {
                using (SolidBrush b = new SolidBrush(c))
                    g.FillEllipse(b, r.X, cy, d, d);
            }
            Rectangle tr = new Rectangle(r.X + d + S(7), r.Y, r.Width - d - S(7), r.Height);
            TextRenderer.DrawText(g, text, _fHead, tr, c, LeftMid);
        }

        private void DrawInfoMark(Graphics g, Rectangle r)
        {
            using (SolidBrush b = new SolidBrush(Color.FromArgb(170, 170, 170)))
                g.FillEllipse(b, r);
            TextRenderer.DrawText(g, "!", _fMark, new Rectangle(r.X, r.Y, r.Width + 1, r.Height), Bg, CenterMid);
        }

        private void DrawRow(Graphics g, CheatRow row, bool on, bool hover)
        {
            string key = _laptopKeyMode ? row.AltKeyLabel : row.NumKeyLabel;
            TextRenderer.DrawText(g, key, _fRow, row.KeyRect, TextWhite, LeftMid);
            DrawSwitch(g, row.SwitchRect, on);
            TextRenderer.DrawText(g, row.Title, _fRow, row.LabelRect, hover ? OrangeHot : TextWhite, LeftMid);
            DrawInfoMark(g, row.InfoRect);
        }

        private void DrawCover(Graphics g, Rectangle r)
        {
            if (_cover != null)
            {
                // fill the frame, cropping the picture around its centre
                float scale = Math.Max((float)r.Width / _cover.Width, (float)r.Height / _cover.Height);
                float sw = r.Width / scale, sh = r.Height / scale;
                RectangleF srcRect = new RectangleF((_cover.Width - sw) / 2f, (_cover.Height - sh) / 2f, sw, sh);
                InterpolationMode old = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(_cover, r, srcRect, GraphicsUnit.Pixel);
                g.InterpolationMode = old;
                return;
            }
            using (SolidBrush b = new SolidBrush(Color.FromArgb(24, 24, 24)))
                g.FillRectangle(b, r);
            using (Pen p = new Pen(LineGray, 1f))
                g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
            if (_gameIcon != null)
            {
                int d = S(64);
                g.DrawIcon(_gameIcon, new Rectangle(r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2 - S(14), d, d));
            }
            TextRenderer.DrawText(g, GameTitle, _fSmall, new Rectangle(r.X + S(6), r.Bottom - S(64), r.Width - S(12), S(50)),
                TextGray, TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak);
        }

        private void DrawLeftPanel(Graphics g)
        {
            DrawCover(g, _coverRect);

            int x = S(10);
            int wd = S(178);
            TextRenderer.DrawText(g, L.T("ゲームプロセス名:", "Game process name:"), _fSmall, new Rectangle(x, S(302), wd, S(16)), TextGray, LeftMid);
            TextRenderer.DrawText(g, GAME_EXE, _fSmall, new Rectangle(x, S(317), wd, S(16)), TextGray, LeftMid);

            string pid = _processRunning ? _gamePid.ToString() : L.T("未検出", "not found");
            TextRenderer.DrawText(g, L.T("プロセスID: ", "Process ID: ") + pid, _fSmall, new Rectangle(x, S(341), wd, S(16)), TextGray, LeftMid);

            string state;
            Color stateColor;
            if (_bridgeConnected)
            {
                state = L.T("接続済み", "Connected") + (_liveInCombat ? L.T("（戦闘中）", " (battle)") : "") +
                        (_liveReserved > 0 ? string.Format(L.T(" 予約 {0}件", ", {0} queued"), _liveReserved) : "");
                stateColor = GoodGreen;
            }
            else if (_processRunning)
            {
                state = L.T("検出（ゲーム再起動で有効）", "Found (restart the game)");
                stateColor = Orange;
            }
            else
            {
                state = L.T("ゲームの起動待ち", "Waiting for the game");
                stateColor = Orange;
            }
            TextRenderer.DrawText(g, L.T("状態:", "Status:"), _fSmall, new Rectangle(x, S(365), wd, S(16)), TextGray, LeftMid);
            TextRenderer.DrawText(g, state, _fSmall, new Rectangle(x, S(380), wd, S(16)), stateColor, LeftMid);

            if (!_processRunning)
            {
                TextRenderer.DrawText(g, L.T("ゲームを起動 (▶)", "Start the game (▶)"), _fLink, _btnLaunchRect, _hoverId == 6 ? OrangeHot : TextGray, LeftMid);
            }
            TextRenderer.DrawText(g, L.T("すべてのスイッチを OFF", "Turn all switches OFF"), _fLink, _btnResetAllRect, _hoverId == 7 ? OrangeHot : TextGray, LeftMid);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            int w = ClientSize.Width;
            int h = ClientSize.Height;

            // ---- title block (centred over the left part) and the options at the top right
            Rectangle titleArea = new Rectangle(0, S(6), S(390), S(26));
            // the English name is too long for one line, so its second half moves down
            TextRenderer.DrawText(g, L.T(GameTitle, "The NOexistenceN of Morphean Paradox"), _fTitle, titleArea, Orange, CenterMid);
            TextRenderer.DrawText(g, L.T("v1.0+ Plus 17 Trainer", "The Forest of Silver Shallots - Plus 17 Trainer"), _fSub, new Rectangle(0, S(31), S(390), S(20)), TextWhite, CenterMid);

            TextRenderer.DrawText(g, OtherLanguage, _fLink, _btnLangRect, _hoverId == 10 ? OrangeHot : TextGray, LeftMid);
            DrawRadio(g, _btnKeyNumRect, L.T("テンキー", "Numpad"), !_laptopKeyMode, _hoverId == 4);
            DrawRadio(g, _btnKeyLaptopRect, L.T("ノートPC", "Laptop"), _laptopKeyMode, _hoverId == 5);
            DrawRadio(g, _btnSoundRect, L.T("効果音", "Sound"), _soundEnabled, _hoverId == 3);

            float penW = Math.Max(1.5f, 2f * _scale);
            using (Pen op = new Pen(_hoverId == 2 ? OrangeHot : Orange, penW))
            {
                g.DrawRectangle(op, _btnMinRect.X, _btnMinRect.Y, _btnMinRect.Width - 1, _btnMinRect.Height - 1);
                int by = _btnMinRect.Bottom - S(5);
                g.DrawLine(op, _btnMinRect.X + S(4), by, _btnMinRect.Right - S(5), by);
            }
            using (Pen op = new Pen(_hoverId == 1 ? OrangeHot : Orange, penW))
            {
                g.DrawRectangle(op, _btnCloseRect.X, _btnCloseRect.Y, _btnCloseRect.Width - 1, _btnCloseRect.Height - 1);
                int m = S(4);
                g.DrawLine(op, _btnCloseRect.X + m, _btnCloseRect.Y + m, _btnCloseRect.Right - m - 1, _btnCloseRect.Bottom - m - 1);
                g.DrawLine(op, _btnCloseRect.Right - m - 1, _btnCloseRect.Y + m, _btnCloseRect.X + m, _btnCloseRect.Bottom - m - 1);
            }

            DrawLeftPanel(g);

            // ---- column headings with a rule under them
            TextRenderer.DrawText(g, L.T("ホットキー", "Hotkeys"), _fHead, R(LEFT_KEY_X, 60, 110, 24), TextWhite, LeftMid);
            TextRenderer.DrawText(g, L.T("オプション", "Options"), _fHead, R(LEFT_LABEL_X, 60, 160, 24), TextWhite, LeftMid);
            using (Pen lp = new Pen(LineGray, 1f))
                g.DrawLine(lp, S(192), S(86), w - S(10), S(86));

            // ---- left column: switches
            for (int i = 0; i < _toggles.Count; i++)
            {
                DrawRow(g, _toggles[i], _toggles[i].IsOn, _hoverId == 100 + i);
            }
            Color arrowDown = _speedIdx > 0 ? (_hoverId == 8 ? OrangeHot : Orange) : TextDim;
            Color arrowUp = _speedIdx < _speedOptions.Length - 1 ? (_hoverId == 9 ? OrangeHot : Orange) : TextDim;
            TextRenderer.DrawText(g, "<", _fRow, _btnSpeedDownRect, arrowDown, CenterMid);
            TextRenderer.DrawText(g, string.Format("{0:0.0}", _speedOptions[_speedIdx]), _fRow, _speedValueRect, Orange, CenterMid);
            TextRenderer.DrawText(g, ">", _fRow, _btnSpeedUpRect, arrowUp, CenterMid);
            using (Pen up = new Pen(Orange, 1f))
            {
                int uy = _speedValueRect.Y + _speedValueRect.Height - S(4);
                g.DrawLine(up, _speedValueRect.X + S(2), uy, _speedValueRect.Right - S(2), uy);
            }

            // ---- right column: one-shot options (the switch flicks on for a moment)
            DateTime now = DateTime.UtcNow;
            for (int i = 0; i < _actions.Count; i++)
            {
                DrawRow(g, _actions[i], now < _actions[i].FlashUntil, _hoverId == 200 + i);
            }
            if (_goldAmountBox != null)
            {
                using (Pen up = new Pen(Orange, 1f))
                {
                    int uy = _goldAmountBox.Bottom + 1;
                    g.DrawLine(up, _goldAmountBox.Left, uy, _goldAmountBox.Right, uy);
                }
            }

            // ---- live values from the game
            int statY = ROWS_Y + _actions.Count * ROW_H + GROUP_GAP + 14;
            TextRenderer.DrawText(g, L.T("現在のステータス", "Current Status"), _fHead, R(RIGHT_KEY_X, statY, 300, 24), Orange, LeftMid);
            if (_bridgeConnected)
            {
                // the English words are longer, so they get one more line
                string[] lines = L.En
                    ? new string[] {
                        string.Format("Gold {0:N0}      Reputation {1:N0}", _liveGold, _liveReputation),
                        string.Format("Black Crystal {0:N0}", _liveCrystal),
                        string.Format("Personal Stamina {0} / {1}      Team Stamina {2}", _liveEnergy, _liveMaxEnergy, _liveTeamEnergy) }
                    : new string[] {
                        string.Format("金貨 {0:N0}　　黒晶 {1:N0}　　名声 {2:N0}", _liveGold, _liveCrystal, _liveReputation),
                        string.Format("行動体力 {0} / {1}　　探索体力 {2}", _liveEnergy, _liveMaxEnergy, _liveTeamEnergy) };
                for (int i = 0; i < lines.Length; i++)
                    TextRenderer.DrawText(g, lines[i], _fRow, R(RIGHT_KEY_X, statY + 28 + i * ROW_H, 378, ROW_H), TextWhite, LeftMid);
            }
            else
            {
                TextRenderer.DrawText(g, L.T("ゲームに接続すると 金貨・黒晶・名声・体力 を表示します。", "Your gold, crystals, reputation and stamina appear here."), _fSmall,
                    R(RIGHT_KEY_X, statY + 28, 378, ROW_H), TextDim, LeftMid);
            }

            // ---- notes line at the bottom
            using (Pen lp = new Pen(LineGray, 1f))
                g.DrawLine(lp, S(192), h - S(36), w - S(10), h - S(36));
            TextRenderer.DrawText(g, L.T("メモ: ", "Note: ") + _statusToast, _fSmall, new Rectangle(S(192), h - S(34), w - S(202), S(30)),
                _statusToastColor, CenterMid | TextFormatFlags.EndEllipsis);

            using (Pen borderPen = new Pen(Color.FromArgb(70, 70, 70), 1f))
                g.DrawRectangle(borderPen, 0, 0, w - 1, h - 1);
        }
    }
}
