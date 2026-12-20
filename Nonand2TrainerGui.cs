using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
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
        public const string VERSION = "1.1.1";

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main()
        {
            try { SetProcessDPIAware(); } catch { }
            Prefs.Load();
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

    // Texts in the display language. Without a saved choice the window is Japanese on a PC with
    // Japanese regional or display settings, else English.
    public static class L
    {
        public static bool En;

        public static string T(string ja, string en) { return En ? en : ja; }
    }

    // What is remembered between starts, in "nonand2_Trainer.lang" next to the exe: the language
    // on the first line (the whole file in 1.0.0), then name=value lines.
    public static class Prefs
    {
        public const int MIN_OPACITY = 40;
        public static int Opacity = 100;    // of the window, in percent
        public static int Accent = 0;       // 0 silver, 1 crimson, 2 white

        private static string FilePath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "nonand2_Trainer.lang"); }
        }

        public static void Load()
        {
            L.En = CultureInfo.CurrentCulture.TwoLetterISOLanguageName != "ja" &&
                   CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "ja";
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (string raw in File.ReadAllLines(FilePath))
                {
                    string line = raw.Trim().ToLowerInvariant();
                    int n;
                    if (line == "en") L.En = true;
                    else if (line == "ja") L.En = false;
                    else if (line.StartsWith("opacity=") && int.TryParse(line.Substring(8), out n))
                        Opacity = Math.Max(MIN_OPACITY, Math.Min(100, n));
                    else if (line.StartsWith("accent=") && int.TryParse(line.Substring(7), out n))
                        Accent = Math.Max(0, Math.Min(2, n));
                }
            }
            catch { }
        }

        public static void Save()
        {
            // A read-only folder only means that the choices are not remembered
            try
            {
                File.WriteAllLines(FilePath, new string[] { L.En ? "en" : "ja", "opacity=" + Opacity, "accent=" + Accent });
            }
            catch { }
        }
    }

    // One function: hotkeys, name, explanation
    public class CheatRow
    {
        public string TitleJa, TitleEn;
        public string InfoJa, InfoEn;
        public string Title { get { return L.T(TitleJa, TitleEn); } }
        public string Info { get { return L.T(InfoJa, InfoEn); } }
        public string NumKeyLabel;
        public string AltKeyLabel;
        public int VkNum;
        public bool NeedCtrlNum;
        public int VkAlt;
        public bool NeedCtrlAlt;
        public bool NeedAltAlt;
    }

    public class CheatToggleItem : CheatRow
    {
        public bool IsOn;
        public float Anim;          // position of the switch's knob, 0 = off, 1 = on
        public int MmfOffset;
    }

    public class CheatActionItem : CheatRow
    {
        public int CmdType;
        public int DefaultValue;
        public bool HasCustomAmount;
        public DateTime FlashUntil;
    }

    public partial class TrainerForm : Form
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
        private const int VK_INSERT = 0x2D;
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

        private const string GAME_EXE = "project_nonmp.exe";
        private const string STEAM_APP_ID = "3942480";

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
        private bool _pluginMissing = false;    // the running game has no Nonand2TrainerBridge.dll
        private int _gamePid = 0;
        private int _liveGold = 0;
        private int _liveCrystal = 0;
        private int _liveReputation = 0;
        private int _liveEnergy = 0;
        private int _liveMaxEnergy = 0;
        private int _liveTeamEnergy = 0;
        private bool _liveInCombat = false;
        private int _liveReserved = 0; // reserved commands the bridge is holding until a save is loaded

        private TextBox _goldAmountBox;
        private System.Windows.Forms.Timer _tickTimer;
        private Icon _gameIcon;
        private Image _cover, _hero;

        public TrainerForm()
        {
            try
            {
                _gameIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (_gameIcon != null) this.Icon = _gameIcon;
            }
            catch { }
            _cover = LoadPicture(new string[] { "trainer_cover.png", "trainer_cover.jpg" },
                new string[] { "library_capsule.jpg", "library_600x900.jpg" });
            _hero = LoadPicture(new string[0], new string[] { "library_hero.jpg" });

            SetNote(DefaultNote, Note.Info);
            InitSharedMemory();
            InitCheats();
            // The toggle list did not exist yet when InitSharedMemory ran, so write it now. Without
            // this, toggles left ON by a trainer that was killed stay active in the game while
            // this window shows them as OFF.
            SyncTogglesToMmf();
            InitUi();

            _tickTimer = new System.Windows.Forms.Timer();
            _tickTimer.Interval = 15;
            _tickTimer.Tick += OnTimerTick;
            _tickTimer.Start();
        }

        // The game's own pictures, read from this PC: a file next to the trainer if there is
        // one, otherwise the picture Steam keeps for the library view.
        private static Image LoadPicture(string[] own, string[] steamNames)
        {
            List<string> candidates = new List<string>();
            try
            {
                foreach (string name in own) candidates.Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name));

                string steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
                if (!string.IsNullOrEmpty(steam))
                {
                    string cache = Path.Combine(steam.Replace('/', '\\'), @"appcache\librarycache");
                    string appDir = Path.Combine(cache, STEAM_APP_ID);
                    foreach (string name in steamNames)
                    {
                        candidates.Add(Path.Combine(cache, STEAM_APP_ID + "_" + name));
                        if (Directory.Exists(appDir))
                            candidates.AddRange(Directory.GetFiles(appDir, name, SearchOption.AllDirectories));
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
                SetNote(L.T("共有メモリ初期化エラー: ", "Could not open the shared memory: ") + ex.Message, Note.Warn);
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
                InfoJa = "移動・演出・バトルを高速化します。下のスライダーで倍率を選べます。",
                InfoEn = "Speeds up movement, scenes and battles. Choose the multiplier below.",
                NumKeyLabel = "Ctrl+Num 7", AltKeyLabel = "Ctrl+7",
                VkNum = VK_NUMPAD7, NeedCtrlNum = true, VkAlt = '7', NeedCtrlAlt = true, MmfOffset = 12
            });

            // Right column: 8 instant actions
            _actions.Add(new CheatActionItem {
                TitleJa = "金貨を追加", TitleEn = "Add Gold",
                InfoJa = "右の数字ぶんの金貨をすぐに加算します。数字は書き換えられます。",
                InfoEn = "Adds the amount on the right. You can edit it.",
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

        // ------------------------------------------------------------------ logic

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
                item.IsOn ? Note.Good : Note.Info);
            this.Invalidate();
        }

        private void TriggerAction(CheatActionItem item)
        {
            // Winning is about the battle on the screen: never keep it for later
            if (item.CmdType == 8 && !(_bridgeConnected && _liveInCombat))
            {
                SetNote(_pluginMissing ? PluginMissingNote :
                        _bridgeConnected ? L.T("いまは戦闘中ではありません", "No battle is running")
                                         : L.T("ゲームに接続していないため、戦闘に勝利できません", "Not connected to the game, so the battle cannot be won"), Note.Warn);
                PlayFeedbackSound(false);
                return;
            }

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
                    SetNote(string.Format(L.T("予約がいっぱいです（{0}件）。ゲームを起動して反映させてください", "The queue is full ({0}). Start the game so that it can be applied."), waiting), Note.Warn);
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
                    SetNote(string.Format(L.T("[{0}] を実行しました", "[{0}] done"), label), Note.Good);
                }
                else
                {
                    SetNote(string.Format(L.T("[{0}] を予約しました（予約 {1}件・セーブデータ読み込み後に自動反映）", "[{0}] queued ({1} waiting, applied automatically after a save is loaded)"), label, waiting + 1), Note.Info);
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

        private bool IsTrainerInFront()
        {
            uint pid;
            GetWindowThreadProcessId(GetForegroundWindow(), out pid);
            return pid == _ownPid;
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
            if (_raised && !inFront) LowerWindow();
            if (IsKeyJustPressed(VK_INSERT) && inFront) ToggleWindow(!IsTrainerInFront());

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
            if (StepAnimations() || (_flashShown && !flashing)) this.Invalidate();
            _flashShown = flashing;

            _procCheckCounter++;
            bool changed = false;
            if (_procCheckCounter >= 25) // about twice a second; the only slow part
            {
                _procCheckCounter = 0;

                try
                {
                    Process[] procs = Process.GetProcessesByName("project_nonmp");
                    bool running = procs != null && procs.Length > 0;
                    int pid = running ? procs[0].Id : 0;
                    bool missing = running && !_bridgeConnected && IsPluginMissing(procs[0]);
                    if (missing != _pluginMissing)
                    {
                        _pluginMissing = missing;
                        changed = true;
                        if (missing) SetNote(PluginMissingNote, Note.Warn);
                    }
                    if (procs != null) { foreach (var p in procs) p.Dispose(); }
                    if (running != _processRunning || pid != _gamePid)
                    {
                        _processRunning = running;
                        _gamePid = pid;
                        changed = true;
                    }
                }
                catch { }
            }

            // The game's values, on every tick
            {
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
                        SetNote(string.Format(L.T("予約していた {0}件 をゲームに反映しました", "Queued actions applied to the game: {0}"), _liveReserved), Note.Good);
                    }
                    else if (connected && _liveReserved > 0 && reserved < 0)
                    {
                        SetNote(string.Format(L.T("予約していた {0}件 は反映できませんでした。ゲーム内でもう一度押してください", "Queued actions that could not be applied: {0}. Press them again in the game."), _liveReserved), Note.Warn);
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

        private const string PLUGIN_DLL = "Nonand2TrainerBridge.dll";

        private static string PluginMissingNote
        {
            get
            {
                return L.T("ゲームに " + PLUGIN_DLL + " が入っていないため、何も反映されません。BepInEx\\plugins に入れてゲームを再起動してください",
                    "Nothing can be applied: " + PLUGIN_DLL + " is not in the game. Put it into BepInEx\\plugins and restart the game");
            }
        }

        private static bool IsPluginMissing(Process game)
        {
            try
            {
                string plugins = Path.Combine(Path.GetDirectoryName(game.MainModule.FileName), @"BepInEx\plugins");
                return !Directory.Exists(plugins) || Directory.GetFiles(plugins, PLUGIN_DLL, SearchOption.AllDirectories).Length == 0;
            }
            catch { return false; }     // cannot tell, so do not claim it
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
                SetNote(L.T("ゲーム (" + GAME_EXE + ") を起動しています...", "Starting the game (" + GAME_EXE + ")..."), Note.Info);
            }
            catch (Exception ex)
            {
                SetNote(L.T("起動できませんでした。Steamからゲームを起動してください: ", "Could not start the game. Please start it from Steam: ") + ex.Message, Note.Warn);
            }
            this.Invalidate();
        }

        private void ResetToggles()
        {
            foreach (var t in _toggles) t.IsOn = false;
            SyncTogglesToMmf();
            PlayFeedbackSound(false);
            SetNote(L.T("すべてのスイッチを OFF にしました", "All switches turned OFF"), Note.Info);
        }

        private void SetSpeedIndex(int idx)
        {
            if (idx < 0 || idx >= _speedOptions.Length) return;
            _speedIdx = idx;
            SyncTogglesToMmf();
            SetNote(string.Format(L.T("ゲーム速度の倍率を {0:0.0} 倍にしました", "Game speed multiplier set to x{0:0.0}"), _speedOptions[_speedIdx]), Note.Info);
        }

        private void SetKeyMode(bool laptop)
        {
            if (_laptopKeyMode == laptop) return;
            _laptopKeyMode = laptop;
            SetNote(laptop ? L.T("ホットキーを ノートPC用（Alt+数字 / Ctrl+数字）に切り替えました", "Hotkeys switched to laptop mode (Alt+digit / Ctrl+digit)")
                           : L.T("ホットキーを テンキー（Num）に切り替えました", "Hotkeys switched to the numpad (Num)"), Note.Info);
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
    }
}
