using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace Nonand2TrainerBridge
{
    [BepInPlugin("com.nonand2.plustrainer.bridge", "Nonand2 Plus 17 Trainer Bridge", "1.1.1")]
    public class TrainerBridgePlugin : BasePlugin
    {
        internal static ManualLogSource LoggerInst;
        private Harmony _harmony;

        public override void Load()
        {
            LoggerInst = Log;
            LoggerInst.LogInfo("[PlusTrainer] Initializing Nonand2 Plus 17 Trainer Bridge...");

            TrainerRuntime.InitSharedMemory();

            _harmony = new Harmony("com.nonand2.plustrainer.bridge");
            TrainerPatches.ApplyAll(_harmony);

            LoggerInst.LogInfo("[PlusTrainer] All Harmony hooks installed cleanly.");
        }
    }

    internal static class TrainerRuntime
    {
        // v2: instant commands moved from a single slot (offsets 24/28) to a ring buffer.
        // The GUI must use the same name, so an old GUI never talks to a new bridge.
        private const string MMF_NAME = "Local\\Nonand2PlusTrainer_v2";
        private const int MMF_SIZE = 4096;
        private const uint MAGIC_HEADER = 0x4E4F4E32;

        // Command ring buffer: the command with sequence number s lives at
        // CMD_QUEUE_OFFSET + (s % CMD_QUEUE_CAPACITY) * 8 as { int type; int value; }.
        // Offset 20 = last sequence written by the GUI, offset 76 = last sequence taken by the bridge.
        private const int CMD_QUEUE_OFFSET = 128;
        private const int CMD_QUEUE_CAPACITY = 64;
        private const int OFFSET_RESERVED_COUNT = 108;

        // Commands queued before this game process started. They are held until a save is
        // actually loaded, because running them on the title screen has nothing to apply to.
        private const int RESERVED_PROBE_FRAMES = 15;
        private const int RESERVED_SETTLE_MS = 2000;
        private static readonly List<int[]> _reserved = new List<int[]>();
        private static int _reservedProbeCounter = 0;
        private static bool _sceneSeen = false;
        private static int _sceneSeenTick = 0;
        private static Type _tViewManager;
        private static PropertyInfo _pViewManagerScene;
        private static PropertyInfo _pGameObjectActive;

        private static MemoryMappedFile _mmf;
        private static MemoryMappedViewAccessor _acc;
        private static int _myPid;

        public static volatile bool GodMode;
        public static volatile bool OneHitKill;
        public static volatile bool InfSan;
        public static volatile bool NoCooldown;
        public static volatile bool InfTeamEnergy;
        public static volatile bool InfActionEnergy;
        public static volatile bool FreeItems;
        public static volatile bool PerfectCooking;
        public static volatile bool SpeedBoost;
        public static float SpeedMultiplier = 2.5f;

        private static bool _wasSpeedBoostOn = false;
        private static int _lastProcessedCmdSeq = 0;
        private static int _frameCounter = 0;
        private static long _lastFrameTickMs = 0;

        // Cached reflection types & members
        private static bool _typesResolved = false;
        private static Type _tPlayerModel;
        private static Type _tCharacterModel;
        private static Type _tLevelModel;
        private static Type _tItemModel;
        private static Type _tCombatManager;
        private static Type _tTime;

        private static MethodInfo _mChangeGold;
        private static MethodInfo _mChangeReputation;
        private static MethodInfo _mRecoverEnergyInt;
        private static MethodInfo _mChangeItem;
        private static MethodInfo _mIncreaseAffection;
        private static MethodInfo _mAddExp;
        private static MethodInfo _mAddAttrPoint;
        private static MethodInfo _mGetCharInfo;
        private static MethodInfo _mAddAllAttrVal;
        private static MethodInfo _mRecoverTeamEnergy;
        private static MethodInfo _mGameSuccess;
        private static MethodInfo _mGameFinish;
        private static PropertyInfo _pCombatData;
        private static PropertyInfo _pIsPlaying;
        private static PropertyInfo _pTimeScale;
        private static PropertyInfo _pRunInBackground;
        private static bool _runInBackgroundLogged = false;

        public static void InitSharedMemory()
        {
            try
            {
                _myPid = Process.GetCurrentProcess().Id;
                _mmf = MemoryMappedFile.CreateOrOpen(MMF_NAME, MMF_SIZE, MemoryMappedFileAccess.ReadWrite);
                _acc = _mmf.CreateViewAccessor(0, MMF_SIZE, MemoryMappedFileAccess.ReadWrite);

                uint magic = _acc.ReadUInt32(0);
                if (magic == MAGIC_HEADER)
                {
                    // Everything between the last acknowledged sequence and the last written one
                    // was queued while no game was running. Take those over as reservations.
                    int seq = _acc.ReadInt32(20);
                    int ack = _acc.ReadInt32(76);
                    if (ack > seq) ack = seq;
                    if (seq - ack > CMD_QUEUE_CAPACITY) ack = seq - CMD_QUEUE_CAPACITY;
                    for (int s = ack + 1; s <= seq; s++)
                    {
                        int[] cmd = ReadQueuedCommand(s);
                        if (cmd[0] != 8) _reserved.Add(cmd);    // "win this battle" is only meant for the battle of that moment
                    }
                    _lastProcessedCmdSeq = seq;
                    _acc.Write(76, seq);
                    _acc.Write(OFFSET_RESERVED_COUNT, _reserved.Count);
                    if (_reserved.Count > 0 && TrainerBridgePlugin.LoggerInst != null)
                        TrainerBridgePlugin.LoggerInst.LogInfo("[PlusTrainer] " + _reserved.Count + " reserved command(s) will run once a save is loaded.");
                }
                else
                {
                    _acc.Write(0, MAGIC_HEADER);
                    _acc.Write(16, 2.5f);
                }
                _acc.Write(64, DateTime.UtcNow.Ticks);
                _acc.Write(72, _myPid);
            }
            catch (Exception ex)
            {
                if (TrainerBridgePlugin.LoggerInst != null)
                    TrainerBridgePlugin.LoggerInst.LogError("[PlusTrainer] MMF init failed: " + ex);
            }
        }

        public static Type FindGameType(params string[] names)
        {
            // Ask each loaded assembly for the exact full name first. AccessTools.TypeByName
            // enumerates every type of every assembly instead, and on this game each such scan
            // makes HarmonyX log dozens of ReflectionTypeLoadException warnings (the game log
            // collected ~880 of them per start, mostly for the "Il2Cpp." names that never exist).
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            foreach (string nm in names)
            {
                foreach (Assembly asm in assemblies)
                {
                    Type t = null;
                    try { t = asm.GetType(nm, false); } catch { }
                    if (t != null) return t;
                }
            }

            // Not found by full name: fall back to the slow scan, which also matches simple names
            foreach (string nm in names)
            {
                Type t = AccessTools.TypeByName(nm);
                if (t != null) return t;
            }
            return null;
        }

        private static void EnsureTypesResolved()
        {
            if (_typesResolved) return;

            _tPlayerModel = FindGameType("Il2Cpp.PlayerModel", "PlayerModel");
            _tCharacterModel = FindGameType("Il2Cpp.CharacterModel", "CharacterModel");
            _tLevelModel = FindGameType("Il2Cpp.LevelModel", "LevelModel");
            _tItemModel = FindGameType("Il2CppModel.ItemModel", "Model.ItemModel");
            _tCombatManager = FindGameType("Il2Cpp.CombatManager", "CombatManager");
            _tTime = FindGameType("UnityEngine.Time", "Il2CppUnityEngine.Time");

            Type tCharInfo = FindGameType("Il2Cpp.CharacterInfo", "CharacterInfo");

            if (_tPlayerModel != null)
            {
                _mChangeGold = AccessTools.Method(_tPlayerModel, "ChangeGold", new Type[] { typeof(int) });
                _mChangeReputation = AccessTools.Method(_tPlayerModel, "ChangeReputation", new Type[] { typeof(int) });
                _mRecoverEnergyInt = AccessTools.Method(_tPlayerModel, "RecoverEnergy", new Type[] { typeof(int) });
            }
            if (_tItemModel != null)
            {
                _mChangeItem = AccessTools.Method(_tItemModel, "ChangeItem", new Type[] { typeof(int), typeof(int) });
            }
            if (_tCharacterModel != null)
            {
                _mIncreaseAffection = AccessTools.Method(_tCharacterModel, "IncreaseAffection", new Type[] { typeof(int), typeof(int) });
                _mAddExp = AccessTools.Method(_tCharacterModel, "AddExp", new Type[] { typeof(int), typeof(int) });
                _mAddAttrPoint = AccessTools.Method(_tCharacterModel, "AddAttributePoint", new Type[] { typeof(int), typeof(int) });
                _mGetCharInfo = AccessTools.Method(_tCharacterModel, "GetCharacterInfo", new Type[] { typeof(int) });
            }
            if (tCharInfo != null)
            {
                foreach (MethodInfo mi in tCharInfo.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (mi.Name == "AddAllAttributeValue" && mi.GetParameters().Length == 3)
                    {
                        _mAddAllAttrVal = mi;
                        break;
                    }
                }
            }
            if (_tLevelModel != null)
            {
                _mRecoverTeamEnergy = AccessTools.Method(_tLevelModel, "RecoverTeamEnergy", new Type[] { typeof(int) });
            }
            if (_tCombatManager != null)
            {
                _mGameSuccess = AccessTools.Method(_tCombatManager, "GameSuccess");
                _mGameFinish = AccessTools.Method(_tCombatManager, "GameFinish");
                _pCombatData = _tCombatManager.GetProperty("dataManager", BindingFlags.Public | BindingFlags.Instance);
                if (_pCombatData != null)
                    _pIsPlaying = _pCombatData.PropertyType.GetProperty("IsPlaying", BindingFlags.Public | BindingFlags.Instance);
                if (TrainerBridgePlugin.LoggerInst != null)
                    TrainerBridgePlugin.LoggerInst.LogInfo("[PlusTrainer] Instant win available: " +
                        (_mGameSuccess != null && _mGameFinish != null && _pIsPlaying != null));
            }
            if (_tTime != null)
            {
                _pTimeScale = _tTime.GetProperty("timeScale", BindingFlags.Public | BindingFlags.Static);
            }

            Type tApplication = FindGameType("UnityEngine.Application", "Il2CppUnityEngine.Application");
            if (tApplication != null)
                _pRunInBackground = tApplication.GetProperty("runInBackground", BindingFlags.Public | BindingFlags.Static);

            _typesResolved = (_tPlayerModel != null && _tCharacterModel != null);
        }

        // A click on the trainer window takes the focus from the game. If Unity then stops the
        // game's frames, nothing is applied until the player goes back to it, so keep it running.
        private static void KeepRunningInBackground()
        {
            if (_pRunInBackground == null) return;
            try
            {
                if (Convert.ToBoolean(_pRunInBackground.GetValue(null, null))) return;
                _pRunInBackground.SetValue(null, true, null);
                if (!_runInBackgroundLogged && TrainerBridgePlugin.LoggerInst != null)
                    TrainerBridgePlugin.LoggerInst.LogInfo("[PlusTrainer] The game paused in the background; it now keeps running there.");
                _runInBackgroundLogged = true;
            }
            catch { _pRunInBackground = null; }
        }

        private static object GetSingletonInstance(Type modelType)
        {
            if (modelType == null) return null;
            Type cur = modelType;
            while (cur != null && cur != typeof(object))
            {
                PropertyInfo pi = cur.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
                if (pi != null) return pi.GetValue(null, null);
                MethodInfo getter = cur.GetMethod("get_Instance", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
                if (getter != null) return getter.Invoke(null, null);
                cur = cur.BaseType;
            }
            return null;
        }

        private static int ReadIntProp(object obj, string propName)
        {
            if (obj == null) return 0;
            PropertyInfo pi = obj.GetType().GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
            if (pi != null)
            {
                object v = pi.GetValue(obj, null);
                if (v != null) return Convert.ToInt32(v);
            }
            return 0;
        }

        public static void OnMainThreadUpdate()
        {
            if (_acc == null) return;

            // Deduplicate within ~8ms so multiple fallback Update hooks don't double-run
            long nowMs = Environment.TickCount;
            if (nowMs == _lastFrameTickMs) return;
            _lastFrameTickMs = nowMs;

            try
            {
                EnsureTypesResolved();

                uint magic = _acc.ReadUInt32(0);
                if (magic == MAGIC_HEADER)
                {
                    GodMode = _acc.ReadByte(4) != 0;
                    OneHitKill = _acc.ReadByte(5) != 0;
                    InfSan = _acc.ReadByte(6) != 0;
                    NoCooldown = _acc.ReadByte(7) != 0;
                    InfTeamEnergy = _acc.ReadByte(8) != 0;
                    InfActionEnergy = _acc.ReadByte(9) != 0;
                    FreeItems = _acc.ReadByte(10) != 0;
                    PerfectCooking = _acc.ReadByte(11) != 0;
                    SpeedBoost = _acc.ReadByte(12) != 0;

                    float mult = _acc.ReadSingle(16);
                    if (mult >= 0.5f && mult <= 10.0f) SpeedMultiplier = mult;

                    // Apply speed boost safely without clobbering game pause when OFF
                    if (_pTimeScale != null)
                    {
                        if (SpeedBoost)
                        {
                            float curTs = Convert.ToSingle(_pTimeScale.GetValue(null, null));
                            if (curTs > 0.05f && Math.Abs(curTs - SpeedMultiplier) > 0.05f)
                            {
                                _pTimeScale.SetValue(null, SpeedMultiplier, null);
                            }
                            _wasSpeedBoostOn = true;
                        }
                        else if (_wasSpeedBoostOn)
                        {
                            // While the game is paused (timeScale 0) leave it alone and restore
                            // normal speed once it resumes; writing 1.0 here would un-pause it.
                            float curTs = Convert.ToSingle(_pTimeScale.GetValue(null, null));
                            if (curTs > 0.05f)
                            {
                                _pTimeScale.SetValue(null, 1.0f, null);
                                _wasSpeedBoostOn = false;
                            }
                        }
                    }

                    MaintainTeamEnergy();

                    // Drain every pending instant command, oldest first
                    int cmdSeq = _acc.ReadInt32(20);
                    if (cmdSeq < _lastProcessedCmdSeq) _lastProcessedCmdSeq = cmdSeq;
                    if (cmdSeq - _lastProcessedCmdSeq > CMD_QUEUE_CAPACITY)
                        _lastProcessedCmdSeq = cmdSeq - CMD_QUEUE_CAPACITY;

                    bool ranCommand = false;
                    while (_lastProcessedCmdSeq < cmdSeq)
                    {
                        int next = _lastProcessedCmdSeq + 1;
                        int[] cmd = ReadQueuedCommand(next);
                        _lastProcessedCmdSeq = next;
                        ExecuteCommand(cmd[0], cmd[1]);
                        _acc.Write(76, next);
                        ranCommand = true;
                    }
                    if (ranCommand) WriteTelemetry(); // Immediate refresh after command!
                }

                if (_reserved.Count > 0) ProcessReservedCommands();

                _frameCounter++;
                if (_frameCounter >= 4)
                {
                    _frameCounter = 0;
                    KeepRunningInBackground();
                    WriteTelemetry();
                }
            }
            catch (Exception ex)
            {
                if (TrainerBridgePlugin.LoggerInst != null && (_frameCounter % 300 == 0))
                    TrainerBridgePlugin.LoggerInst.LogWarning("[PlusTrainer] Update tick warning: " + ex.Message);
            }
        }

        // "Infinite team energy" without a hook on LevelModel.CostTeamEnergy. That method starts
        // with "sub [rcx+48h],edx / jns short", and a detour over a short conditional jump in the
        // first bytes is what crashed the game in ActorInfo.SANCost (see TrainerPatches.ApplyAll).
        // Instead, remember the highest energy seen while the toggle is on and put back whatever
        // the game takes away. HasEnoughEnergy is still patched, so a move is never refused.
        private static bool _teamEnergyHeld = false;
        private static int _teamEnergyHold = 0;

        private static void MaintainTeamEnergy()
        {
            if (!InfTeamEnergy || _tLevelModel == null || _mRecoverTeamEnergy == null)
            {
                _teamEnergyHeld = false;
                return;
            }
            object lm = GetExistingSingleton(_tLevelModel);
            if (lm == null)
            {
                _teamEnergyHeld = false;
                return;
            }

            int cur = ReadIntProp(lm, "TeamEnergy");
            if (!_teamEnergyHeld)
            {
                _teamEnergyHeld = true;
                _teamEnergyHold = cur;
            }
            else if (cur < _teamEnergyHold)
            {
                _mRecoverTeamEnergy.Invoke(lm, new object[] { _teamEnergyHold - cur });
            }
            else
            {
                _teamEnergyHold = cur;
            }
        }

        private static int[] ReadQueuedCommand(int seq)
        {
            int slot = CMD_QUEUE_OFFSET + (seq % CMD_QUEUE_CAPACITY) * 8;
            return new int[] { _acc.ReadInt32(slot), _acc.ReadInt32(slot + 4) };
        }

        private static void ProcessReservedCommands()
        {
            _reservedProbeCounter++;
            if (_reservedProbeCounter < RESERVED_PROBE_FRAMES) return;
            _reservedProbeCounter = 0;

            if (!IsGameSceneOpen())
            {
                _sceneSeen = false;
                return;
            }

            // Wait until the scene has stayed open for a moment so the load transition is over
            int now = Environment.TickCount;
            if (!_sceneSeen)
            {
                _sceneSeen = true;
                _sceneSeenTick = now;
                return;
            }
            if (unchecked(now - _sceneSeenTick) < RESERVED_SETTLE_MS) return;

            // Empty the list first so a failing command can never be replayed
            int[][] pending = _reserved.ToArray();
            _reserved.Clear();
            _acc.Write(OFFSET_RESERVED_COUNT, 0);
            foreach (int[] cmd in pending)
            {
                ExecuteCommand(cmd[0], cmd[1]);
            }
            WriteTelemetry();
            if (TrainerBridgePlugin.LoggerInst != null)
                TrainerBridgePlugin.LoggerInst.LogInfo("[PlusTrainer] Ran " + pending.Length + " reserved command(s).");
        }

        // True while the game has an in-game scene open (the title screen is a plain view, not a scene).
        private static bool IsGameSceneOpen()
        {
            if (!_typesResolved) return false;
            try
            {
                if (_tViewManager == null)
                {
                    _tViewManager = FindGameType("Il2Cpp.ViewManager", "ViewManager");
                    if (_tViewManager != null)
                        _pViewManagerScene = _tViewManager.GetProperty("_scene", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (_pViewManagerScene == null)
                    {
                        DiscardReservedCommands("ViewManager._scene was not found");
                        return false;
                    }
                }

                object vm = GetExistingSingleton(_tViewManager);
                if (vm == null) return false;
                object scene = _pViewManagerScene.GetValue(vm, null);
                if (scene == null) return false;

                if (_pGameObjectActive == null)
                    _pGameObjectActive = scene.GetType().GetProperty("activeInHierarchy", BindingFlags.Public | BindingFlags.Instance);
                if (_pGameObjectActive == null) return true;
                return Convert.ToBoolean(_pGameObjectActive.GetValue(scene, null));
            }
            catch
            {
                // A destroyed scene object throws when touched: treat it as "no scene"
                return false;
            }
        }

        // Without a way to tell when a save is loaded, running reservations blindly could hit
        // uninitialised game state, so they are dropped instead.
        private static void DiscardReservedCommands(string reason)
        {
            int dropped = _reserved.Count;
            _reserved.Clear();
            if (_acc != null) _acc.Write(OFFSET_RESERVED_COUNT, -1); // -1 tells the GUI they were dropped, not run
            if (TrainerBridgePlugin.LoggerInst != null)
                TrainerBridgePlugin.LoggerInst.LogWarning("[PlusTrainer] Dropped " + dropped + " reserved command(s): " + reason);
        }

        // Like GetSingletonInstance, but reads the backing "_instance" so it never creates the singleton.
        private static object GetExistingSingleton(Type type)
        {
            Type cur = type;
            while (cur != null && cur != typeof(object))
            {
                PropertyInfo pi = cur.GetProperty("_instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly);
                if (pi != null) return pi.GetValue(null, null);
                cur = cur.BaseType;
            }
            return null;
        }

        // The battle that is being fought right now, or null. The game clears IsPlaying as soon as
        // a battle is decided, while the CombatManager object lives on a little longer.
        private static object GetRunningBattle()
        {
            object cbm = GetSingletonInstance(_tCombatManager);
            if (cbm == null || _pCombatData == null || _pIsPlaying == null) return null;
            object data = _pCombatData.GetValue(cbm, null);
            return data != null && Convert.ToBoolean(_pIsPlaying.GetValue(data, null)) ? cbm : null;
        }

        private static void ExecuteCommand(int cmdType, int cmdVal)
        {
            try
            {
                switch (cmdType)
                {
                    case 1: // Add Gold
                    {
                        object pm = GetSingletonInstance(_tPlayerModel);
                        if (pm != null && _mChangeGold != null)
                            _mChangeGold.Invoke(pm, new object[] { cmdVal });
                        break;
                    }
                    case 2: // Max Affection (1001..1005)
                    {
                        object cm = GetSingletonInstance(_tCharacterModel);
                        if (cm != null && _mIncreaseAffection != null)
                        {
                            for (int id = 1001; id <= 1005; id++)
                            {
                                // Step 16 times by +500 so every affection level-up threshold fires cleanly
                                for (int step = 0; step < 16; step++)
                                    _mIncreaseAffection.Invoke(cm, new object[] { id, 500 });
                            }
                        }
                        break;
                    }
                    case 3: // Add Black Crystal (Item ID 2008)
                    {
                        object im = GetSingletonInstance(_tItemModel);
                        if (im != null && _mChangeItem != null)
                            _mChangeItem.Invoke(im, new object[] { 2008, cmdVal });
                        break;
                    }
                    case 4: // Add Reputation
                    {
                        object pm = GetSingletonInstance(_tPlayerModel);
                        if (pm != null && _mChangeReputation != null)
                            _mChangeReputation.Invoke(pm, new object[] { cmdVal });
                        break;
                    }
                    case 5: // Add EXP All (1000..1005)
                    {
                        object cm = GetSingletonInstance(_tCharacterModel);
                        if (cm != null && _mAddExp != null)
                        {
                            for (int id = 1000; id <= 1005; id++)
                                _mAddExp.Invoke(cm, new object[] { id, cmdVal });
                        }
                        break;
                    }
                    case 6: // Add Attribute Points All (1000..1005)
                    {
                        object cm = GetSingletonInstance(_tCharacterModel);
                        if (cm != null && _mAddAttrPoint != null)
                        {
                            for (int id = 1000; id <= 1005; id++)
                                _mAddAttrPoint.Invoke(cm, new object[] { id, cmdVal });
                        }
                        break;
                    }
                    case 7: // All Base Attributes +50 (1000..1005)
                    {
                        object cm = GetSingletonInstance(_tCharacterModel);
                        if (cm != null && _mGetCharInfo != null && _mAddAllAttrVal != null)
                        {
                            // Game signature: AddAllAttributeValue(AttributeSourceType sourceType, int value, float percent)
                            ParameterInfo[] ps = _mAddAllAttrVal.GetParameters();
                            if (!ps[0].ParameterType.IsEnum || ps[1].ParameterType != typeof(int) || ps[2].ParameterType != typeof(float))
                            {
                                if (TrainerBridgePlugin.LoggerInst != null)
                                    TrainerBridgePlugin.LoggerInst.LogWarning("[PlusTrainer] AddAllAttributeValue has an unexpected signature; +stats skipped.");
                                break;
                            }
                            object srcEnum = Enum.ToObject(ps[0].ParameterType, 3); // AttributeSourceType.Training = 3
                            int delta = cmdVal > 0 ? cmdVal : 50;
                            for (int id = 1000; id <= 1005; id++)
                            {
                                object ci = _mGetCharInfo.Invoke(cm, new object[] { id });
                                if (ci != null)
                                    _mAddAllAttrVal.Invoke(ci, new object[] { srcEnum, delta, 0f });
                            }
                        }
                        break;
                    }
                    case 8: // Instant Battle Victory
                    {
                        // The same two calls as the game's own debug key for winning: GameSuccess
                        // gives the rewards and opens the result, GameFinish takes the battle down.
                        // Only while a battle runs, so a second press cannot give the rewards twice.
                        object cbm = GetRunningBattle();
                        if (cbm != null && _mGameSuccess != null && _mGameFinish != null)
                        {
                            _mGameSuccess.Invoke(cbm, null);
                            _mGameFinish.Invoke(cbm, null);
                        }
                        if (TrainerBridgePlugin.LoggerInst != null)
                            TrainerBridgePlugin.LoggerInst.LogInfo("[PlusTrainer] Instant win: " + (cbm != null ? "battle won." : "no battle is running."));
                        break;
                    }
                    case 9: // Refill Stamina & Team Energy
                    {
                        object pm = GetSingletonInstance(_tPlayerModel);
                        if (pm != null && _mRecoverEnergyInt != null)
                            _mRecoverEnergyInt.Invoke(pm, new object[] { 999 });
                        object lm = GetSingletonInstance(_tLevelModel);
                        if (lm != null && _mRecoverTeamEnergy != null)
                            _mRecoverTeamEnergy.Invoke(lm, new object[] { 100 });
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                if (TrainerBridgePlugin.LoggerInst != null)
                    TrainerBridgePlugin.LoggerInst.LogWarning("[PlusTrainer] Command error: " + ex);
            }
        }

        private static void WriteTelemetry()
        {
            if (_acc == null) return;
            _acc.Write(64, DateTime.UtcNow.Ticks);
            _acc.Write(72, _myPid);

            try
            {
                object pm = GetSingletonInstance(_tPlayerModel);
                if (pm != null)
                {
                    _acc.Write(80, ReadIntProp(pm, "Gold"));
                    _acc.Write(84, ReadIntProp(pm, "BlackCrystal"));
                    _acc.Write(88, ReadIntProp(pm, "Reputation"));
                    _acc.Write(92, ReadIntProp(pm, "Energy"));
                    _acc.Write(96, ReadIntProp(pm, "MaxEnergy"));
                }
                object lm = GetSingletonInstance(_tLevelModel);
                if (lm != null)
                {
                    _acc.Write(100, ReadIntProp(lm, "TeamEnergy"));
                }
                _acc.Write(104, (byte)(GetRunningBattle() != null ? 1 : 0));
            }
            catch { }
        }
    }

    internal static class TrainerPatches
    {
        private static PropertyInfo _pActorType;
        private static FieldInfo _fActorType;
        private static PropertyInfo _pSkillOwner;
        private static PropertyInfo _pSkillCd;
        private static PropertyInfo _pCookHighStart;
        private static PropertyInfo _pCookHighEnd;

        public static void ApplyAll(Harmony h)
        {
            // 1. Main-thread frame hooks (hook EventSystem.Update + UILetterboxBorder.LateUpdate + SceneController.Update)
            PatchPostfix(h, new[] { "UnityEngine.EventSystems.EventSystem" }, "Update", "PostFrameUpdate");
            PatchPostfix(h, new[] { "Il2Cpp.UILetterboxBorder", "UILetterboxBorder" }, "LateUpdate", "PostFrameUpdate");
            PatchPostfix(h, new[] { "Il2Cpp.SceneController", "SceneController" }, "Update", "PostFrameUpdate");

            // 2. ActorInfo combat & exploration damage/SAN hooks
            string[] actorNames = new[] { "Il2Cpp.ActorInfo", "ActorInfo" };
            PatchPrefix(h, actorNames, "Injure", "PreActorInjure");
            PatchPrefix(h, actorNames, "ModifyHP", "PreActorModifyHP");
            PatchPrefix(h, actorNames, "LvDamageHp", "PreActorLvDamageHp");
            PatchPrefix(h, actorNames, "ModifySAN", "PreActorModifySAN");
            PatchPrefix(h, actorNames, "LvDamageSan", "PreActorLvDamageSan");
            PatchPrefix(h, actorNames, "HaveEnoughSanToUse", "PreActorHaveEnoughSan");
            // ActorInfo.SANCost is deliberately NOT hooked. Its native code begins with
            //   cmp dword ptr [rcx+2Ch],1 / jne short ...
            // and the detour cannot relocate a short conditional jump that sits in the bytes it
            // overwrites: calling the original through the trampoline crashed the game with an
            // AccessViolation (BepInEx/ErrorLog.log, two sessions) whenever a skill cost SAN.
            // Nothing is lost: for allies SANCost(value) is just a tail call to ModifySAN(-value),
            // which the ModifySAN patch above already turns into a full SAN refill.

            // 3. Skill cooldown hooks (Ally only!)
            string[] skillNames = new[] { "Il2Cpp.Skill", "Skill" };
            PatchPrefix(h, skillNames, "EnterCoolDown", "PreSkillEnterCoolDown");
            PatchPrefix(h, skillNames, "get_IsInCooldown", "PreSkillIsInCooldown");

            // 4. Exploration Team Energy & Daily Action Stamina hooks
            string[] levelNames = new[] { "Il2Cpp.LevelModel", "LevelModel" };
            // LevelModel.CostTeamEnergy is not hooked for the same reason as SANCost (it starts with
            // "sub [rcx+48h],edx / jns short"); TrainerRuntime.MaintainTeamEnergy covers it instead.
            PatchPrefix(h, levelNames, "HasEnoughEnergy", "PreHasEnoughTeamEnergy");

            string[] playerNames = new[] { "Il2Cpp.PlayerModel", "PlayerModel" };
            PatchPrefix(h, playerNames, "CostEnergy", "PreCostPlayerEnergy");

            // 5. Free Items & Talent upgrades
            string[] itemNames = new[] { "Il2CppModel.ItemModel", "Model.ItemModel" };
            PatchPrefix(h, itemNames, "Cost", "PreItemCost");
            PatchPrefix(h, itemNames, "AreItemsEnough", "PreAreItemsEnough");

            string[] talentNames = new[] { "Il2CppModel.TalentPointModel", "Model.TalentPointModel" };
            PatchPrefix(h, talentNames, "IsResourcesEnough", "PreIsTalentResEnough");

            // 6. Cooking Roulette Always Perfect
            string[] cookNames = new[] { "Il2CppScript.View.Cook.CookRoulette", "Script.View.Cook.CookRoulette" };
            Type tCook = TrainerRuntime.FindGameType(cookNames);
            if (tCook != null)
            {
                MethodInfo target = AccessTools.Method(tCook, "OnPointerDown");
                if (target != null)
                {
                    MethodInfo pre = typeof(TrainerPatches).GetMethod("PreCookPointerDown", BindingFlags.Static | BindingFlags.Public);
                    MethodInfo post = typeof(TrainerPatches).GetMethod("PostCookPointerDown", BindingFlags.Static | BindingFlags.Public);
                    h.Patch(target, new HarmonyMethod(pre), new HarmonyMethod(post));
                }
            }
        }

        private static void PatchPrefix(Harmony h, string[] typeNames, string methodName, string patchMethodName)
        {
            Type t = TrainerRuntime.FindGameType(typeNames);
            if (t == null)
            {
                TrainerBridgePlugin.LoggerInst.LogWarning("[PlusTrainer] Type not found: " + typeNames[0]);
                return;
            }
            MethodInfo target = AccessTools.Method(t, methodName);
            if (target == null)
            {
                TrainerBridgePlugin.LoggerInst.LogWarning("[PlusTrainer] Method not found: " + t.FullName + "." + methodName);
                return;
            }
            MethodInfo prefix = typeof(TrainerPatches).GetMethod(patchMethodName, BindingFlags.Static | BindingFlags.Public);
            h.Patch(target, prefix: new HarmonyMethod(prefix));
        }

        private static void PatchPostfix(Harmony h, string[] typeNames, string methodName, string patchMethodName)
        {
            Type t = TrainerRuntime.FindGameType(typeNames);
            if (t == null) return;
            MethodInfo target = AccessTools.Method(t, methodName);
            if (target == null) return;
            MethodInfo postfix = typeof(TrainerPatches).GetMethod(patchMethodName, BindingFlags.Static | BindingFlags.Public);
            h.Patch(target, postfix: new HarmonyMethod(postfix));
        }

        private static int GetActorTypeInt(object actor)
        {
            if (actor == null) return -1;
            if (_pActorType == null && _fActorType == null)
            {
                Type t = actor.GetType();
                _pActorType = t.GetProperty("type", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (_pActorType == null)
                    _fActorType = t.GetField("type", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            }
            if (_pActorType != null) return Convert.ToInt32(_pActorType.GetValue(actor, null));
            if (_fActorType != null) return Convert.ToInt32(_fActorType.GetValue(actor));
            return -1;
        }

        private static bool IsAllySkill(object skill)
        {
            if (skill == null) return false;
            if (_pSkillOwner == null)
            {
                Type t = skill.GetType();
                _pSkillOwner = t.GetProperty("Owner", BindingFlags.Public | BindingFlags.Instance)
                             ?? t.GetProperty("_owner", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            }
            if (_pSkillOwner == null) return false;
            object owner = _pSkillOwner.GetValue(skill, null);
            return GetActorTypeInt(owner) == 0; // ActorType.Ally == 0
        }

        private static void ResetSkillCd(object skill)
        {
            if (skill == null) return;
            if (_pSkillCd == null)
            {
                _pSkillCd = skill.GetType().GetProperty("CD", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            }
            if (_pSkillCd != null && _pSkillCd.CanWrite)
            {
                try { _pSkillCd.SetValue(skill, 0, null); } catch { }
            }
        }

        // --- Harmony Callbacks ---

        public static void PostFrameUpdate()
        {
            TrainerRuntime.OnMainThreadUpdate();
        }

        public static bool PreActorInjure(object __instance, ref float __0)
        {
            int type = GetActorTypeInt(__instance);
            if (type == 0 && TrainerRuntime.GodMode)
            {
                __0 = 0f;
                return false;
            }
            if (type == 1 && TrainerRuntime.OneHitKill && __0 > 0f)
            {
                __0 = 9999999f;
            }
            return true;
        }

        public static void PreActorModifyHP(object __instance, ref float __0)
        {
            if (__0 >= 0f) return;
            int type = GetActorTypeInt(__instance);
            if (type == 0 && TrainerRuntime.GodMode)
            {
                __0 = 9999999f; // Clamped to MaxHP by ModifyHP!
            }
            else if (type == 1 && TrainerRuntime.OneHitKill)
            {
                __0 = -9999999f;
            }
        }

        public static bool PreActorLvDamageHp(object __instance, ref float __0)
        {
            if (GetActorTypeInt(__instance) == 0 && TrainerRuntime.GodMode)
            {
                __0 = 0f;
                return false;
            }
            return true;
        }

        public static void PreActorModifySAN(object __instance, ref float __0)
        {
            if (__0 < 0f && GetActorTypeInt(__instance) == 0 && TrainerRuntime.InfSan)
            {
                __0 = 9999999f; // Clamped to MaxSAN by ModifySAN!
            }
        }

        public static bool PreActorLvDamageSan(object __instance, ref float __0)
        {
            if (GetActorTypeInt(__instance) == 0 && TrainerRuntime.InfSan)
            {
                __0 = 0f;
                return false;
            }
            return true;
        }

        public static bool PreActorHaveEnoughSan(object __instance, ref bool __result)
        {
            if (GetActorTypeInt(__instance) == 0 && TrainerRuntime.InfSan)
            {
                __result = true;
                return false;
            }
            return true;
        }

        public static bool PreSkillEnterCoolDown(object __instance)
        {
            if (TrainerRuntime.NoCooldown && IsAllySkill(__instance))
            {
                ResetSkillCd(__instance);
                return false;
            }
            return true;
        }

        public static bool PreSkillIsInCooldown(object __instance, ref bool __result)
        {
            if (TrainerRuntime.NoCooldown && IsAllySkill(__instance))
            {
                ResetSkillCd(__instance);
                __result = false;
                return false;
            }
            return true;
        }

        public static bool PreHasEnoughTeamEnergy(ref bool __result)
        {
            if (TrainerRuntime.InfTeamEnergy)
            {
                __result = true;
                return false;
            }
            return true;
        }

        public static bool PreCostPlayerEnergy()
        {
            return !TrainerRuntime.InfActionEnergy;
        }

        public static bool PreItemCost()
        {
            return !TrainerRuntime.FreeItems;
        }

        public static bool PreAreItemsEnough(ref bool __result)
        {
            if (TrainerRuntime.FreeItems)
            {
                __result = true;
                return false;
            }
            return true;
        }

        public static bool PreIsTalentResEnough(ref bool __result)
        {
            if (TrainerRuntime.FreeItems)
            {
                __result = true;
                return false;
            }
            return true;
        }

        public static void PreCookPointerDown(object __instance, ref float[] __state)
        {
            __state = null;
            if (!TrainerRuntime.PerfectCooking || __instance == null) return;
            try
            {
                if (_pCookHighStart == null || _pCookHighEnd == null)
                {
                    Type t = __instance.GetType();
                    _pCookHighStart = t.GetProperty("_highStart", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _pCookHighEnd = t.GetProperty("_highEnd", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                }
                if (_pCookHighStart != null && _pCookHighEnd != null)
                {
                    float s = Convert.ToSingle(_pCookHighStart.GetValue(__instance, null));
                    float e = Convert.ToSingle(_pCookHighEnd.GetValue(__instance, null));
                    __state = new float[] { s, e };
                    _pCookHighStart.SetValue(__instance, 9999f, null);
                    _pCookHighEnd.SetValue(__instance, -9999f, null);
                }
            }
            catch { }
        }

        public static void PostCookPointerDown(object __instance, float[] __state)
        {
            if (__state == null || __instance == null) return;
            try
            {
                if (_pCookHighStart != null && _pCookHighEnd != null)
                {
                    _pCookHighStart.SetValue(__instance, __state[0], null);
                    _pCookHighEnd.SetValue(__instance, __state[1], null);
                }
            }
            catch { }
        }
    }
}
