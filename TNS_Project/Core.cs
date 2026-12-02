using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using HarmonyLib;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;

#if IL2CPP
using TimeManager = Il2CppScheduleOne.GameTime.TimeManager;
using SleepController = Il2CppScheduleOne.GameTime.SleepController;
using EDay = Il2CppScheduleOne.GameTime.EDay;
using Player = Il2CppScheduleOne.PlayerScripts.Player;
using HUD = Il2CppScheduleOne.UI.HUD;
using UI = Il2CppScheduleOne.UI;
using GameManager = Il2CppScheduleOne.DevUtilities.GameManager;
using Il2CppScheduleOne.DevUtilities;
using PlayerCamera = Il2CppScheduleOne.PlayerScripts.PlayerCamera;
using MonoState = Il2CppScheduleOne.State.MonoState;
using BlackOverlay = Il2CppScheduleOne.UI.BlackOverlay;
using SleepMessage = Il2CppScheduleOne.UI.SleepMessage.SleepMessage;
using SleepMessageInterface = Il2CppScheduleOne.UI.SleepMessage.SleepMessageInterface;
using SpecialCustomerCutscene = Il2CppScheduleOne.SpecialCustomers.SpecialCustomerCutscene;
using IncomingSpecialCustomerInfoPopup = Il2CppScheduleOne.SpecialCustomers.UI.IncomingSpecialCustomerInfoPopup;
using OverlayCallback = Il2CppSystem.Action;
using EMapRegion = Il2CppScheduleOne.Map.EMapRegion;
#else // MONO
using TimeManager = ScheduleOne.GameTime.TimeManager;
using SleepController = ScheduleOne.GameTime.SleepController;
using EDay = ScheduleOne.GameTime.EDay;
using Player = ScheduleOne.PlayerScripts.Player;
using HUD = ScheduleOne.UI.HUD;
using UI = ScheduleOne.UI;
using GameManager = ScheduleOne.DevUtilities.GameManager;
using ScheduleOne.DevUtilities;
using PlayerCamera = ScheduleOne.PlayerScripts.PlayerCamera;
using MonoState = ScheduleOne.State.MonoState;
using BlackOverlay = ScheduleOne.UI.BlackOverlay;
using SleepMessage = ScheduleOne.UI.SleepMessage.SleepMessage;
using SleepMessageInterface = ScheduleOne.UI.SleepMessage.SleepMessageInterface;
using SpecialCustomerCutscene = ScheduleOne.SpecialCustomers.SpecialCustomerCutscene;
using IncomingSpecialCustomerInfoPopup = ScheduleOne.SpecialCustomers.UI.IncomingSpecialCustomerInfoPopup;
using OverlayCallback = System.Action;
using EMapRegion = ScheduleOne.Map.EMapRegion;
#endif

[assembly: MelonInfo(typeof(Time_Never_Stops.Core), "Time Never Stops", Time_Never_Stops.BuildVersion.Value, "DropDaDeuce", null)]
[assembly: MelonGame("TVGS", "Schedule I")]

namespace Time_Never_Stops
{
    internal static class TNSLog
    {
        // Toggle comes from config.
        private static bool DebugEnabled => Core.cfgDebugLogging?.Value == true;

        // Info
        public static void Msg(string message) => MelonLogger.Msg(message);
        public static void Msg(string format, params object[] args) => MelonLogger.Msg(string.Format(format, args));

        // Debug (hidden unless enabled)
        public static void Debug(string message)
        {
            if (DebugEnabled)
                MelonLogger.Msg($"[Debug] {message}");
        }
        public static void Debug(string format, params object[] args)
        {
            if (DebugEnabled)
                MelonLogger.Msg("[Debug] " + string.Format(format, args));
        }

        // Warning
        public static void Warning(string message) => MelonLogger.Warning(message);
        public static void Warning(string format, params object[] args) => MelonLogger.Warning(string.Format(format, args));

        // Error
        public static void Error(string message) => MelonLogger.Error(message);
        public static void Error(string format, params object[] args) => MelonLogger.Error(string.Format(format, args));
    }

    public class Core : MelonMod
    {
        internal static bool IsHost
            => Player.Local != null && Player.Local.IsHost;

        private static MelonPreferences_Category cfgCategory;
        /// <summary>
        /// Whether tonight's sleep should be hidden. Asked ONCE per night, at sleep start, by
        /// SleepFlow.BeginNight, which latches the answer into SleepFlow.SilentSleepEngaged — read
        /// that, not this, for "is tonight silent". This value can change underneath a running night
        /// (the config hot-reloads within a second, the app can report a failure); the latch cannot.
        ///
        /// READ THIS BEFORE CHANGING ANYTHING UNDER IT. "Silent" means the VISIBLE and BLOCKING half
        /// only. Since Schedule I 0.4.7 the game's own SleepController coroutine runs every night in
        /// full, in vanilla order — OnSleepStart, the sleep events, the wake skip, OnSleepEnd, the
        /// host's save, the post-sleep events — and silent sleep only stops it taking the screen.
        /// See SleepFlow for the full accounting.
        ///
        /// THE THIRD CLAUSE IS NOT OPTIONAL, AND IT IS THE ONE THAT LOOKS WRONG UNTIL YOU CHECK.
        /// The vanilla summary popup cannot exist without the sleep screen: DailySummary.Start()
        /// parents its state to SleepController.SleepingState, which silent sleep never pushes, so
        /// the popup would open in a state that never becomes active — cursor locked, nothing to
        /// click — while the sleep loop waits on it with no timeout. The night would never end. So
        /// silent sleep engages ONLY when the popup was going to stay hidden anyway: the phone app
        /// has taken over, or the player set EnableDailySummaryAwake=false. Without S1API, or with a
        /// failed app, this falls back to the vanilla sleep screen WITH its popup — the same
        /// fail-safe direction as the rest of the app gate. The player is never left with no
        /// summary at all.
        /// </summary>
        internal static bool SilentSleepActive =>
            cfgMultiplierOnly?.Value != true
            && cfgSilentSleep?.Value == true
            && DailySummaryPatch.ShouldSuppressSummaryUI();

        public static MelonPreferences_Entry<string> cfgDaySpeedStr;
        public static MelonPreferences_Entry<bool> cfgEnableSummaryAwake;
        public static MelonPreferences_Entry<bool> cfgEnableSummaryApp;
        public static MelonPreferences_Entry<bool> cfgSilentSleep;
        public static MelonPreferences_Entry<bool> cfgLocalMultiplayer;
        public static MelonPreferences_Entry<float> cfgLegacyDaySpeed;
        public static MelonPreferences_Entry<bool> cfgMultiplierOnly; // NEW
        public static MelonPreferences_Entry<bool> cfgDebugLogging; // NEW
        public static MelonPreferences_Entry<int> cfgDailySummaryCutoffHHMM;

        private bool _updatingPref;
        private bool _lastEnableSummaryAwake;

        public const float DefaultSpeed = 1.0f;
        private const float MinSpeed = 0.1f;
        private const float MaxSpeed = 100.0f;

        // New: file watcher to avoid polling disk every second
        private FileSystemWatcher _cfgWatcher;
        private volatile bool _cfgFileChanged;

        // Time synchronization manager
        private TimeSyncManager? _timeSyncManager;
        private bool _timeSyncInitialized;
        private bool _timeSyncRetrying;
        // Handle for TimeSyncUpdateLoop. Kept so the loop can be stopped: without it every
        // save load started another never-ending coroutine that ran for the rest of the process.
        private object? _timeSyncUpdateHandle;

        public static float CurrentDaySpeed => Sanitize(ParseFloatOrDefault(cfgDaySpeedStr?.Value, DefaultSpeed));
        internal static int DailySummaryCutoffHHMM => SanitizeHHMM(cfgDailySummaryCutoffHHMM?.Value ?? 800);

        public override void OnInitializeMelon()
        {
            var legacyCat = MelonPreferences.CreateCategory("TimeNeverStops");
            cfgLegacyDaySpeed = legacyCat.GetEntry<float>("DaySpeedMultiplier")
                ?? legacyCat.CreateEntry(
                    "DaySpeedMultiplier",
                    DefaultSpeed,
                    "Day Speed Multiplier",
                    "Sets the in-game time speed multiplier. 1.0 = normal speed, 0.5 = half speed, 2.0 = double speed.Minimum 0.1, Maximum 3.0. Default = 1.0 (Vanilla Game Speed)",
                    false, false);
            legacyCat.DeleteEntry("DaySpeedMultiplier");

            if (cfgLegacyDaySpeed.Value != DefaultSpeed)
                TNSLog.Warning($"Legacy DaySpeedMultiplier found with value {cfgLegacyDaySpeed.Value}. Migrating to new config system.");

            string migratedDefaultStr = Math.Clamp(cfgLegacyDaySpeed.Value, MinSpeed, MaxSpeed)
                                            .ToString("R", CultureInfo.InvariantCulture);

            var cfgDir = Path.Combine(MelonEnvironment.UserDataDirectory, "DropDaDeuce-TimeNeverStops");
            var cfgFile = Path.Combine(cfgDir, "TimeNeverStops.cfg");
            Directory.CreateDirectory(cfgDir);

            cfgCategory = legacyCat;
            legacyCat = null;
            cfgCategory.SetFilePath(cfgFile, autoload: File.Exists(cfgFile), printmsg: true);

            // New master toggle
            cfgMultiplierOnly = cfgCategory.GetEntry<bool>("TimeMultiplierOnlyMode")
                ?? cfgCategory.CreateEntry(
                    "TimeMultiplierOnlyMode",
                    false,
                    "Multiplier Only Mode",
                    "If true the mod ONLY changes the day speed multiplier.\nDisables:\n- 4AM freeze bypass\n- Daily summary while awake\n- Sleep prompt hiding.\nChange at runtime is applied but a restart is safest.",
                    false, false);

            cfgDaySpeedStr = cfgCategory.GetEntry<string>("DaySpeedMultiplier")
                         ?? cfgCategory.CreateEntry(
                                "DaySpeedMultiplier",
                                migratedDefaultStr,
                                "Day Speed Multiplier",
                                "String parsed to float by the mod.\n1.0 = normal, 0.5 = half, 2.0 = double.\nMin 0.1, Max 100.0, Default 1.0.",
                                false, false);

            cfgEnableSummaryAwake = cfgCategory.GetEntry<bool>("EnableDailySummaryAwake")
                ?? cfgCategory.CreateEntry(
                    "EnableDailySummaryAwake",
                    true,
                    "Enable Daily Summary While Awake",
                    "If enabled, the daily summary popup will be shown while awake (unless Multiplier Only Mode is ON).\n" +
                    "Ignored while the Daily Summary phone app is active — the app replaces the popup.",
                    false, false);

            cfgEnableSummaryApp = cfgCategory.GetEntry<bool>("EnableDailySummaryApp")
                ?? cfgCategory.CreateEntry(
                    "EnableDailySummaryApp",
                    true,
                    "Enable Daily Summary Phone App",
                    "If enabled, yesterday's summary is available on demand from a phone app instead of\n" +
                    "interrupting you with the popup. Requires S1API. If S1API is missing or the app fails\n" +
                    "to load, the popup is used instead so the summary is never lost.",
                    false, false);

            cfgSilentSleep = cfgCategory.GetEntry<bool>("EnableSilentSleep")
                ?? cfgCategory.CreateEntry(
                    "EnableSilentSleep",
                    true,
                    "Enable Silent Sleep",
                    "If enabled, the nightly sleep sequence runs with no screen takeover at all:\n" +
                    "no fade to black, no HUD drop, no cursor, no waiting.\n" +
                    "Everything the game does overnight still happens, including the daily save,\n" +
                    "so expect a brief hitch while it writes. Turn this off to get the vanilla\n" +
                    "sleep screen back (ignored while Multiplier Only Mode is ON).",
                    false, false);

            // MONO ONLY, AND THE ENTRY EXISTS ON BOTH ARMS ON PURPOSE. A key that is simply
            // absent on IL2CPP would be a silent no-op for anyone who copied a Mono config across —
            // exactly the failure this repo keeps hitting. Here it is visible, documented, and
            // warns once at startup if it is switched on where it cannot work.
            cfgLocalMultiplayer = cfgCategory.GetEntry<bool>("EnableLocalMultiplayer")
                ?? cfgCategory.CreateEntry(
                    "EnableLocalMultiplayer",
                    false,
                    "Enable Local Multiplayer (Mono only)",
                    "MONO BUILD ONLY. Lets a SECOND copy of the game on the SAME PC join your session\n" +
                    "over loopback, with no second Steam account. Host a normal single-player save,\n" +
                    "then press F6 in the other instance. Same machine only - this is not LAN.\n" +
                    "Time sync over Steam lobby data does not run in a local session; keep\n" +
                    "DaySpeedMultiplier identical in both instances. Off by default.",
                    false, false);

#if IL2CPP
            if (cfgLocalMultiplayer.Value)
            {
                TNSLog.Warning("EnableLocalMultiplayer is set, but it is a MONO-only feature and does nothing on the " +
                               "IL2CPP build. Multiplayer on IL2CPP is Steam-only; single-player is unaffected.");
            }
#endif

            cfgDebugLogging = cfgCategory.GetEntry<bool>("EnableDebugLogging")
                ?? cfgCategory.CreateEntry(
                    "EnableDebugLogging",
                    false,
                    "Enable Debug Logging",
                    "If true, prints additional debug messages from the mod to help diagnose issues.",
                    false, false);

            cfgDailySummaryCutoffHHMM = cfgCategory.GetEntry<int>("ForceDailySummaryWhileInUITime")
                ?? cfgCategory.CreateEntry(
                    "ForceDailySummaryWhileInUITime",
                    800,
                    "Force Daily Summary While In UI Time",
                    "The time the mod will force the daily summary to show if the user is still in a UI.",
                    false, false);

            cfgDailySummaryCutoffHHMM.OnEntryValueChanged.Subscribe((_, newVal) =>
            {
                if (_updatingPref) return;
                int sanitized = SanitizeHHMM(newVal);
                if (sanitized != newVal)
                {
                    _updatingPref = true;
                    cfgDailySummaryCutoffHHMM.Value = sanitized;
                    cfgCategory.SaveToFile(false);
                    _updatingPref = false;
                }
                TNSLog.Msg($"Daily summary cutoff set to {FormatHHMM(sanitized)} ({sanitized:D4}).");
            });

            if (!cfgMultiplierOnly.Value)
            {
                _lastEnableSummaryAwake = cfgEnableSummaryAwake.Value;
                MelonCoroutines.Start(SleepStateWatcher());
            }
            else
            {
                TNSLog.Msg("TimeMultiplierOnlyMode enabled: all non-multiplier features disabled.");
            }

            var initial = Sanitize(ParseFloatOrDefault(cfgDaySpeedStr.Value, DefaultSpeed));
            if (!IsStringValidAndInRange(cfgDaySpeedStr.Value))
                cfgDaySpeedStr.Value = initial.ToString(CultureInfo.InvariantCulture);

            // Debounced initial save
            _updatingPref = true;
            cfgCategory.SaveToFile();
            _updatingPref = false;

            cfgDaySpeedStr.OnEntryValueChanged.Subscribe((_, newV) =>
            {
                if (_updatingPref) return;
                var parsed = ParseFloatOrDefault(newV, DefaultSpeed);
                var clamped = Sanitize(parsed);
                if (!IsStringValidAndInRange(newV))
                {
                    _updatingPref = true;
                    cfgDaySpeedStr.Value = clamped.ToString(CultureInfo.InvariantCulture);
                    cfgCategory.SaveToFile(false);
                    _updatingPref = false;
                }
                ApplyDaySpeed(clamped);

                // If host, sync multiplier to lobby immediately when changed
                if (_timeSyncManager != null)
                {
                    try
                    {
                        _timeSyncManager.SyncHostMultiplierNow();
                    }
                    catch (Exception ex)
                    {
                        TNSLog.Warning($"Error syncing multiplier change to lobby: {ex.Message}");
                    }
                }
            });

            cfgEnableSummaryAwake.OnEntryValueChanged.Subscribe((_, newVal) =>
            {
                if (_updatingPref) return;
                _lastEnableSummaryAwake = newVal;
                TNSLog.Msg($"EnableDailySummaryAwake: {(newVal ? "ON" : "OFF")}");
                _updatingPref = true;
                cfgCategory.SaveToFile(false);
                _updatingPref = false;
            });

            cfgDebugLogging.OnEntryValueChanged.Subscribe((_, newVal) =>
            {
                if (_updatingPref) return;
                cfgDebugLogging.Value = newVal;
                TNSLog.Msg($"DebugLogging: {(newVal ? "Enabled" : "Disabled")}");
                _updatingPref = true;
                cfgCategory.SaveToFile(false);
                _updatingPref = false;
            });

            // Setup file watcher to react to external config edits without tight polling
            try
            {
                _cfgWatcher = new FileSystemWatcher(cfgDir, Path.GetFileName(cfgFile))
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                    IncludeSubdirectories = false,
                    EnableRaisingEvents = true
                };
                void markDirty(object _, FileSystemEventArgs __) => _cfgFileChanged = true;
                void markDirtyRename(object _, RenamedEventArgs __) => _cfgFileChanged = true;
                _cfgWatcher.Changed += markDirty;
                _cfgWatcher.Created += markDirty;
                _cfgWatcher.Renamed += markDirtyRename;
            }
            catch (Exception ex)
            {
                TNSLog.Warning($"Config watcher init failed: {ex.Message}. Falling back to in-process updates only.");
            }

            // Always run multiplier loop
            MelonCoroutines.Start(SetDaySpeedLoop());

            TNSLog.Debug($"Init complete. DaySpeed={cfgDaySpeedStr.Value}, MultiplierOnly={cfgMultiplierOnly.Value}, " +
                         $"SummaryAwake={cfgEnableSummaryAwake.Value}, DebugLogging={cfgDebugLogging.Value}, " +
                         $"DailySummaryCutoff={FormatHHMM(cfgDailySummaryCutoffHHMM.Value)} ({cfgDailySummaryCutoffHHMM.Value:D4}).");

            if (cfgDebugLogging.Value)
                LogPatchedMethods();
        }

        /// <summary>
        /// Debug only: lists every game method Harmony actually attached to.
        ///
        /// MelonLoader logs a patch that FAILS to attach as an error, but says nothing about the
        /// ones that succeed, so a log could not show the difference between "attached" and "this
        /// build never tried". After a game update that is the first question (see CLAUDE.md, Hard
        /// rules), and this answers it in one line. Attached is not the same as firing — on IL2CPP
        /// an inlined call site bypasses an attached patch — which is what the per-night
        /// "Night starting" / "Silent sleep: ..." lines are for.
        /// </summary>
        private void LogPatchedMethods()
        {
            try
            {
                var targets = new List<string>();
                foreach (var m in HarmonyInstance.GetPatchedMethods())
                    targets.Add($"{m.DeclaringType?.Name}.{m.Name}");
                targets.Sort(StringComparer.Ordinal);
                TNSLog.Debug($"[Harmony] {targets.Count} game method(s) patched: {string.Join(", ", targets)}");
            }
            catch (Exception ex)
            {
                TNSLog.Debug($"[Harmony] Could not list patched methods: {ex.Message}");
            }
        }

        /// <summary>
        /// One bool test per frame when local multiplayer is off, which it is by default. The
        /// config hot-reloads, so the check has to be live rather than latched at startup.
        /// </summary>
        public override void OnUpdate() => LocalMultiplayer.Tick();

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            TNSLog.Debug($"Scene initialized: '{sceneName}' (buildIndex={buildIndex}).");

            if (sceneName == "Menu")
            {
                // Reset time sync state between sessions so every new save load starts clean.
                _timeSyncRetrying = false;
                _timeSyncInitialized = false;
                StopTimeSyncUpdateLoop();
                if (_timeSyncManager != null)
                {
                    try { _timeSyncManager.Dispose(); } catch { }
                    _timeSyncManager = null;
                }

                // Yesterday's summary belongs to the save that was just left. Clearing it also
                // clears any capture error, so a bad night does not haunt the next save.
                DailySummaryStore.Reset();
                // S1API rebuilds the phone app on the next HomeScreen.Start; until it does, the
                // vanilla popup is the fallback again.
                S1APIBridge.Reset();

                // Drop any loopback listener state with the session that owned it.
                LocalMultiplayer.Reset();

                // Clear per-session rollover and night latches so reloading a save starts fresh
                // instead of comparing the loaded clock against the previous session's lastHHmm.
                SleepFlow.Reset();
                Patch_Tick_XPMenu.Reset();
            }
            else if (sceneName == "Main" && !_timeSyncInitialized && !_timeSyncRetrying)
            {
                _timeSyncRetrying = true;
                MelonCoroutines.Start(InitTimeSyncWithRetry());
                LocalMultiplayer.OnGameSceneLoaded();
            }
        }

        private IEnumerator InitTimeSyncWithRetry()
        {
            const int maxFastAttempts = 3;
            const float fastRetryDelay = 2f;
            const float pollInterval = 15f;

            // Fast initial burst — covers the normal case where Steamworks is up at load time.
            for (int attempt = 1; attempt <= maxFastAttempts; attempt++)
            {
                if (TryInitTimeSync())
                {
                    TNSLog.Msg("Time synchronization enabled.");
                    yield break;
                }

                if (attempt < maxFastAttempts)
                {
                    TNSLog.Debug($"Steamworks not ready — retrying in {fastRetryDelay}s...");
                    yield return new WaitForSecondsRealtime(fastRetryDelay);
                }
            }

            // Switch to a slow background poll.
            // Covers the common case: solo session that a friend joins later,
            // which is when the game actually spins up its Steam networking.
            TNSLog.Debug($"Fast attempts exhausted. Polling every {pollInterval}s " +
                         "in case a multiplayer session starts later...");
            var pollWait = new WaitForSecondsRealtime(pollInterval);
            int polls = 0;
            while (TimeManager.Instance != null && !_timeSyncInitialized)
            {
                yield return pollWait;
                polls++;
                TNSLog.Debug($"TimeSyncManager poll {polls}: attempting init...");
                if (TryInitTimeSync())
                {
                    TNSLog.Msg($"Time synchronization enabled (connected after {polls} " +
                               $"poll{(polls == 1 ? "" : "s")}).");
                    yield break;
                }
            }

            if (!_timeSyncInitialized)
                TNSLog.Debug("TimeSyncManager polling stopped (session ended or scene changed).");
            _timeSyncRetrying = false;
        }

        /// <summary>
        /// Single init attempt. Disposes any partial state first.
        /// Sets _timeSyncInitialized and _timeSyncRetrying on success.
        /// </summary>
        private void StopTimeSyncUpdateLoop()
        {
            if (_timeSyncUpdateHandle == null) return;
            try { MelonCoroutines.Stop(_timeSyncUpdateHandle); } catch { /* ignore */ }
            _timeSyncUpdateHandle = null;
        }

        private bool TryInitTimeSync()
        {
            // Every retry attempt lands here, so the old loop has to go before a new one starts.
            StopTimeSyncUpdateLoop();
            if (_timeSyncManager != null)
            {
                try { _timeSyncManager.Dispose(); } catch { }
                _timeSyncManager = null;
            }
            try
            {
                _timeSyncManager = new TimeSyncManager();
                _timeSyncManager.SetHostMultiplierCallback(() =>
                    Sanitize(ParseFloatOrDefault(cfgDaySpeedStr.Value, DefaultSpeed)));
                _timeSyncManager.Initialize();

                if (_timeSyncManager.IsInitialized)
                {
                    _timeSyncUpdateHandle = MelonCoroutines.Start(TimeSyncUpdateLoop());
                    _timeSyncInitialized = true;
                    _timeSyncRetrying = false;
                    return true;
                }
                TNSLog.Debug("TryInitTimeSync: Initialize() returned but IsInitialized is false.");
            }
            catch (Exception ex)
            {
                TNSLog.Debug($"TryInitTimeSync failed: {ex.Message}");
            }
            return false;
        }

        public override void OnDeinitializeMelon()
        {
            try { _cfgWatcher?.Dispose(); } catch { /* ignore */ }
            _cfgWatcher = null;

            StopTimeSyncUpdateLoop();
            try { _timeSyncManager?.Dispose(); } catch { /* ignore */ }
            _timeSyncManager = null;
        }

        /// <summary>
        /// Edge-detects SleepController.IsSleepInProgress. Since 0.4.7 that stays true for the WHOLE
        /// night — from StartSleep until the post-sleep events have finished and the coroutine resets
        /// its phase — so the falling edge means "the night is completely over", which is exactly
        /// what SleepFlow.EndNight needs.
        ///
        /// The rising edge is only a fallback. SleepFlow.BeginNight normally runs a frame earlier,
        /// from the RpcLogic___StartSleep prefix, and EnsureNightStarted makes this call a no-op.
        /// </summary>
        private IEnumerator SleepStateWatcher()
        {
            bool last = false;
            SleepController lastSc = null;
            while (true)
            {
                var sc = SleepController.Instance;
                if (sc == null)
                {
                    // Scene unloaded mid-night (quit to menu). Close the night so no per-night latch
                    // survives into the next save.
                    if (last) SleepFlow.EndNight("SleepController gone");
                    lastSc = null;
                    last = false;
                    yield return null;
                    continue;
                }

                if (sc != lastSc) { lastSc = sc; last = sc.IsSleepInProgress; }
                bool cur = sc.IsSleepInProgress;
                if (cur && !last) SleepFlow.EnsureNightStarted();
                else if (!cur && last) SleepFlow.EndNight("watcher");
                last = cur;
                yield return null;
            }
        }

        public static bool TryParseFloatInvariant(string s, out float value) =>
            float.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value);

        public static float ParseFloatOrDefault(string s, float fallback) =>
            (TryParseFloatInvariant(s, out var v) && float.IsFinite(v)) ? v : fallback;

        public static float Sanitize(float v) =>
            Math.Clamp(float.IsFinite(v) ? v : DefaultSpeed, MinSpeed, MaxSpeed);

        private static bool IsStringValidAndInRange(string s) =>
            TryParseFloatInvariant(s, out var v) && float.IsFinite(v) && v >= MinSpeed && v <= MaxSpeed;

        private IEnumerator SetDaySpeedLoop()
        {
            // Use realtime so timeScale changes do not stall preference enforcement
            var tick = new WaitForSecondsRealtime(1f);
            while (true)
            {
                while (TimeManager.Instance == null) yield return null;
                var tm = TimeManager.Instance;
                float last = ReadPrefAndNormalize();
                TNSLog.Debug($"TimeManager acquired. IsHost={IsHost}, speed={last:0.########}x.");

                // Only the host enforces the config value onto TimeManager
                if (IsHost)
                    ApplyDaySpeed(last);

                while (TimeManager.Instance == tm)
                {
                    // Reload if external edits occurred
                    if (_cfgFileChanged)
                    {
                        _cfgFileChanged = false;
                        cfgCategory.LoadFromFile(false);
                    }

                    float desired = ReadPrefAndNormalize();

                    // Host: keep TM in sync with config (and external tampering)
                    if (IsHost)
                    {
                        if (Differs(desired, last) || Differs(desired, tm.TimeSpeedMultiplier))
                        {
                            last = desired;
                            ApplyDaySpeed(last);
                        }
                    }

                    yield return tick;
                }
            }

            float ReadPrefAndNormalize()
            {
                var raw = ParseFloatOrDefault(cfgDaySpeedStr.Value, DefaultSpeed);
                var val = Sanitize(float.IsFinite(raw) ? raw : DefaultSpeed);
                var s = val.ToString(CultureInfo.InvariantCulture);
                if (cfgDaySpeedStr.Value != s)
                {
                    _updatingPref = true;
                    cfgDaySpeedStr.Value = s;
                    cfgCategory.SaveToFile(false);
                    _updatingPref = false;
                }
                return val;
            }

            static bool Differs(float a, float b, float eps = 1e-4f) => Mathf.Abs(a - b) > eps;
        }

        private IEnumerator TimeSyncUpdateLoop()
        {
            // Use realtime so timeScale changes do not stall update processing
            var tick = new WaitForSecondsRealtime(0.1f); // Update every 100ms for responsive sync
            while (true)
            {
                try
                {
                    _timeSyncManager?.Update();
                }
                catch (Exception ex)
                {
                    TNSLog.Warning($"Error in time sync update loop: {ex.Message}");
                }

                yield return tick;
            }
        }

        public static void ApplyDaySpeed(float newSpeed)
        {
            var tm = TimeManager.Instance;
            if (tm == null) return;
            var safe = Sanitize(newSpeed);
            if (Mathf.Abs(tm.TimeSpeedMultiplier - safe) > 0.0001f)
            {
                tm.SetTimeSpeedMultiplier(safe);
                TNSLog.Msg($"Day speed set to {safe:0.########}x");
            }
        }

        internal static int SanitizeHHMM(int v)
        {
            if (v < 0) v = 0;
            int hh = v / 100;
            int mm = v % 100;
            if (hh < 0) hh = 0; else if (hh > 23) hh = 23;
            if (mm < 0) mm = 0; else if (mm > 59) mm = 59;
            return hh * 100 + mm;
        }

        internal static string FormatHHMM(int hhmm)
        {
            try { return TimeManager.Get12HourTime(hhmm); }
            catch
            { // Fallback HH:mm
                int hh = Mathf.Clamp(hhmm / 100, 0, 23);
                int mm = Mathf.Clamp(hhmm % 100, 0, 59);
                return $"{hh:00}:{mm:00}";
            }
        }
    }

    public static class PatchLogger
    {
        public static void LogPatchLoad(string patchName) =>
            TNSLog.Msg($"[Harmony] {patchName} loaded.");
    }

    [HarmonyPatch(typeof(TimeManager), "RpcLogic___PassMinute_Client_3316948804")]
    [HarmonyPriority(Priority.High)]
    public static class Patch_Tick_XPMenu
    {
        private static bool firedToday;
        private static int lastHHmm;
        private static int lastHH = -1;
        private static bool suppressForSleep;
        public static bool startupSkip = true;
        private static int lastElapsedDays = -1;
        private static bool wouldFreeze = false;

        static Patch_Tick_XPMenu()
        {
            PatchLogger.LogPatchLoad(nameof(Patch_Tick_XPMenu));
            startupSkip = true;
        }

        internal static void Reset()
        {
            firedToday = false;
            lastHHmm = 0;
            lastHH = -1;
            suppressForSleep = false;
            startupSkip = true;
            lastElapsedDays = -1;
            wouldFreeze = false;
            TNSLog.Debug("Patch_Tick_XPMenu.Reset: rollover state cleared for next session.");
        }

        private static bool IsDailySummaryOpen()
        {
            try
            {
                // 0.4.7 replaced DailySummary.IsOpen with ISleepEvent.IsInProgress, which is true
                // from StartEvent until the popup is closed.
                var ds = NetworkSingleton<UI.DailySummary>.Instance;
                return ds != null && ds.IsInProgress;
            }
            catch { return false; }
        }

        private static void LogState(string tag, TimeManager tm)
        {
            TNSLog.Debug($"{tag}: t={tm.CurrentTime:D4}, day={tm.CurrentDay}, elapsed={tm.ElapsedDays}, " +
                         $"firedToday={firedToday}, startupSkip={startupSkip}, suppress={suppressForSleep}, " +
                         $"sleep={SleepFlow.IsSleepInProgress}, dsOpen={IsDailySummaryOpen()}, lastHHmm={lastHHmm}, " +
                         $"lastElapsedDays={lastElapsedDays}, wouldFreeze={wouldFreeze}");
        }

        public static void SuppressDuringSleep(bool on) => suppressForSleep = on;

        /// <summary>
        /// Marks today's rollover as done. Sets lastHHmm to the wake time on purpose: a night that
        /// started at 23:00 would otherwise leave lastHHmm at 2300, the first minute after waking
        /// (07:01) would read as a midnight wrap, re-arm the trigger, and start a second rollover
        /// straight away.
        /// </summary>
        public static void MarkHandledForToday()
        {
            firedToday = true;
            lastHHmm = SleepFlow.WakeTime;
            TNSLog.Debug($"MarkHandledForToday: firedToday=true, lastHHmm={SleepFlow.WakeTime:D4}");
        }

        [HarmonyPrefix]
        public static bool Prefix(TimeManager __instance, int oldTime)
        {
            if (__instance == null || __instance.enabled == false) return true;

            // Only the host enforces the local config value
            if (Core.IsHost)
            {
                var desired = Core.CurrentDaySpeed;
                if (Mathf.Abs(__instance.TimeSpeedMultiplier - desired) > 0.0001f)
                    Core.ApplyDaySpeed(desired);
            }

            if (Core.cfgMultiplierOnly?.Value == true)
                return true; // vanilla behavior when multiplier-only mode

            float staggerTime = TimeManager.MinuteDuration / (Time.timeScale * 0.9f);

            // The wake hold goes FIRST, ahead of the 4AM bypass: a sleep that has run up to its own
            // wake time must not advance, whatever the hour. This is the phantom-day fix — see
            // SleepFlow.ShouldHoldClock.
            if (SleepFlow.ShouldHoldClock(__instance, oldTime))
            {
                SleepFlow.OnClockHeld(oldTime);
                // Exactly vanilla's own branch for a minute that does not pass: only the uncapped
                // listeners tick, and nothing about the clock changes.
                __instance.onUncappedMinutePass?.InvokeAllStaggered(staggerTime);
                return false;
            }

            wouldFreeze = (__instance.CurrentTime == 400) ||
                          (__instance.IsCurrentTimeWithinRange(400, 600) && !GameManager.IS_TUTORIAL);

            if (!wouldFreeze) return true;

            if ((UnityEngine.Object)Player.Local == null)
            {
                TNSLog.Warning("Local player does not exist. Waiting for player spawn.");
                return false;
            }

            // Mirror what RpcLogic___PassMinute_Client does in its happy path:
            // set CurrentTime from the RPC param first, then advance.
            TMAccess.SetCurrentTime(__instance, oldTime);
            TMAccess.SetTimeOnCurrentMinute(__instance, 0f);

            if (__instance.CurrentTime == 2359)
            {
                TMAccess.SetElapsedDays(__instance, __instance.ElapsedDays + 1);
                TMAccess.SetCurrentTime(__instance, 0);
                TMAccess.SetDailyMinSum(__instance, 0);
                // Order matters and matches the game: RpcLogic___PassMinute_Client fires
                // onHourPass BEFORE onDayPass at the rollover. Do not swap these.
                __instance.onHourPass?.Invoke();
                __instance.onDayPass?.Invoke();
                if (__instance.CurrentDay == EDay.Monday)
                    __instance.onWeekPass?.Invoke();
            }
            else if (__instance.CurrentTime % 100 >= 59)
            {
                TMAccess.SetCurrentTime(__instance, __instance.CurrentTime + 41);
                __instance.onHourPass?.Invoke();
            }
            else
            {
                TMAccess.SetCurrentTime(__instance, __instance.CurrentTime + 1);
            }

            TMAccess.SetDailyMinSum(__instance, TimeManager.GetMinSumFrom24HourTime(__instance.CurrentTime));
            __instance.HasChanged = true;
            __instance.onMinutePass?.InvokeAllStaggered(staggerTime);
            __instance.onUncappedMinutePass?.InvokeAllStaggered(staggerTime);
            __instance.onTimeChanged?.Invoke();

            return false;
        }

        [HarmonyPostfix]
        public static void Postfix(TimeManager __instance)
        {
            if (Core.cfgMultiplierOnly?.Value == true)
                return;

            lastElapsedDays = __instance.ElapsedDays;

            if (lastHH != (int)(__instance.CurrentTime / 100))
                LogState("PassMinute/Postfix/start", __instance);
            lastHH = (int)(__instance.CurrentTime / 100);

            bool sleeping = SleepFlow.IsSleepInProgress;

            // The night is over but nobody closed it yet. The watcher normally does, on the frame the
            // coroutine finishes; a minute can land in that one-frame gap. Closing it here is
            // equivalent, and the watcher's own call then finds nothing left to do.
            if (suppressForSleep && !sleeping)
                SleepFlow.EndNight("PassMinute");

            if (sleeping)
                return;

            if (IsDailySummaryOpen())
            {
                TNSLog.Debug("Skip: DailySummary is open.");
                return;
            }

            if (startupSkip)
            {
                startupSkip = false;
                lastHHmm = __instance.CurrentTime;
                firedToday = (__instance.CurrentTime > 658);
                TNSLog.Debug($"Startup init: lastHHmm={lastHHmm}, firedToday={firedToday}");
            }

            int hhmm = __instance.CurrentTime;

            if (lastHHmm > hhmm)
            {
                firedToday = false;
                TNSLog.Debug("Rearm: midnight wrap detected (lastHHmm > hhmm).");
            }

            if (!firedToday && hhmm > 658 && __instance.ElapsedDays > 0)
            {
                // A night started past WakeTime (07:00) skips backwards to 07:00 and adds a
                // phantom day (see SleepFlow.ShouldHoldClock), so only trigger inside 06:59-07:00.
                if (hhmm <= SleepFlow.WakeTime)
                {
                    TriggerDayRollover(__instance);
                }
                else
                {
                    firedToday = true;
                    TNSLog.Debug($"Skipping day rollover: t={hhmm:D4} is past wake time ({SleepFlow.WakeTime:D4}); " +
                                 "calling StartSleep now would skip the rest of the day.");
                }
            }

            lastHHmm = hhmm;
        }

        /// <summary>
        /// The awake rollover: when the player has stayed up past 06:58, run the game's own night
        /// so the day still turns over — employees, NPCs, deals, quests, the summary and the save
        /// all hang off SleepController's events, and nothing else in the game fires them.
        ///
        /// HOST ONLY, and this guard is load-bearing. SleepController.StartSleep is
        /// [ObserversRpc(RunLocally = true)]: when the host calls it every client runs the night as
        /// well. When a CLIENT calls it the RPC writer refuses ("server is not active") and only the
        /// local logic runs — a night on one machine whose clients wait on IsHostReadyToProceed, a
        /// SyncVar only the host writes and which still holds LAST night's value. That client would
        /// run OnSleepEnd with no wake skip behind it and fall out of step with the host.
        ///
        /// No menu deferral any more, deliberately. Up to 0.4.6 the mod held the sleep back while a
        /// menu was open, because SleepCanvas trampled open menus. 0.4.7's state machine suspends
        /// whatever was on top under SleepingState and restores it when the night ends — exactly
        /// what the deferral was protecting — and starting late is now actively harmful: the night
        /// must begin before 07:00 for its wake skip to land correctly (see SleepFlow.ShouldHoldClock).
        /// </summary>
        private static void TriggerDayRollover(TimeManager tm)
        {
            if (!Core.IsHost)
            {
                // Mark it handled locally so the client does not re-evaluate this every minute for
                // the rest of the day while it waits for the host's RPC.
                firedToday = true;
                TNSLog.Debug($"Skipping the day rollover: not host (t={tm.CurrentTime:D4}). " +
                             "Waiting for the host's ObserversRpc to drive the night.");
                return;
            }

            var sc = SleepController.Instance;
            if (sc == null)
            {
                TNSLog.Debug($"Day rollover due at t={tm.CurrentTime:D4} but there is no SleepController yet; retrying next minute.");
                return;
            }

            firedToday = true;
            TNSLog.Debug($"Triggering the day rollover (SleepController.StartSleep): t={tm.CurrentTime:D4}, " +
                         $"elapsed={tm.ElapsedDays}, silent={Core.SilentSleepActive}.");
            try { sc.StartSleep(); }
            catch (Exception ex) { TNSLog.Error($"Day rollover: StartSleep threw: {ex}"); }
        }

        /// <summary>
        /// The ForceDailySummaryWhileInUITime release valve: closes post-sleep screens a player has
        /// left open, so the night can finish and the morning can start.
        ///
        /// Driven by HELD minutes, not by the clock, and that is the only way it can still fire:
        /// since 0.4.7 the clock is held at 07:00 while a night is running (SleepFlow.ShouldHoldClock),
        /// so "08:30 on the clock" never arrives while one of these is open. SleepFlow counts the
        /// minutes the hold swallowed and calls this when they reach the configured time + 30.
        ///
        /// Every call is the game's own close path, and each returns early unless its event really
        /// is running, so a screen that is not open is left untouched. The 2s gaps let the sleep
        /// loop move on to the next queued event (it waits 0.5s before each) before it is checked.
        /// </summary>
        internal static IEnumerator ClosePostSleepCanvases()
        {
            try
            {
                var ds = NetworkSingleton<UI.DailySummary>.Instance;
                if (ds != null && ds.IsInProgress)
                {
                    ds.Close();
                    TNSLog.Debug("Release valve: closed DailySummary.");
                }
            }
            catch (Exception ex)
            {
                TNSLog.Warning($"Release valve: closing DailySummary failed: {ex.Message}");
            }

            yield return new WaitForSecondsRealtime(2f);

            try
            {
                var ranks = Resources.FindObjectsOfTypeAll<UI.RankUpCanvas>();
                if (ranks != null)
                {
                    foreach (var r in ranks)
                    {
                        if (r == null || !r.IsInProgress) continue;
                        r.EndEvent();
                        TNSLog.Debug("Release valve: ended RankUpCanvas.");
                    }
                }
            }
            catch (Exception ex)
            {
                TNSLog.Warning($"Release valve: ending RankUpCanvas failed: {ex.Message}");
            }

            yield return new WaitForSecondsRealtime(2f);

            try
            {
                var region = Singleton<UI.RegionUnlockedCanvas>.Instance;
                if (region != null && region.IsInProgress)
                {
                    region.EndEvent();
                    TNSLog.Debug("Release valve: ended RegionUnlockedCanvas.");
                }
            }
            catch (Exception ex)
            {
                TNSLog.Warning($"Release valve: ending RegionUnlockedCanvas failed: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(HUD), "Update")]
    [HarmonyPriority(Priority.Low)]
    public static class Patch_HUD_HideSleepPrompt
    {
        static void Postfix(HUD __instance)
        {
            if (Core.cfgMultiplierOnly?.Value == true) return; // disabled in multiplier-only mode
            if (__instance?.SleepPrompt != null)
                __instance.SleepPrompt.gameObject.SetActive(false);
        }
    }

    [HarmonyPatch(typeof(UI.RankUpCanvas), "StartEvent")]
    public static class Patch_RankUpCanvas_StartEvent
    {
        static Patch_RankUpCanvas_StartEvent() => PatchLogger.LogPatchLoad(nameof(Patch_RankUpCanvas_StartEvent));

        [HarmonyPrefix]
        public static bool Prefix(UI.RankUpCanvas __instance)
        {
            // Gated on the SAME test as the daily-summary popup. The point of the phone app is that
            // nothing seizes the screen at 07:00, and since 0.4.7 this canvas queues itself EVERY
            // night (it is the XP bar, not only the rank-up), with a Continue button. The rank-up
            // shows up as a line in the app instead; see DailySummaryStore.CaptureRankUp.
            //
            // Suppressing it means NEVER STARTING it: StartEvent sets IsInProgress on its first line
            // and only EndEvent (a prefab button, no code callers) clears it, while the sleep loop
            // waits on IsInProgress with no timeout. EndEvent here is a no-op unless an earlier night
            // left the canvas running, in which case it is the release.
            if (DailySummaryPatch.ShouldSuppressSleepPopups())
            {
                TNSLog.Debug("Rank Up Canvas Skipping");
                if (__instance.Canvas != null) __instance.Canvas.enabled = false;
                __instance.EndEvent();
                return false; // Skip original method
            }

            TNSLog.Debug("Rank Up Canvas Running");
            return true; // Run original method
        }
    }

    [HarmonyPatch(typeof(UI.RegionUnlockedCanvas), "StartEvent")]
    public static class Patch_RegionUnlockedCanvas_StartEvent
    {
        static Patch_RegionUnlockedCanvas_StartEvent() => PatchLogger.LogPatchLoad(nameof(Patch_RegionUnlockedCanvas_StartEvent));

        [HarmonyPrefix]
        public static bool Prefix(UI.RegionUnlockedCanvas __instance)
        {
            // Same reasoning as the rank-up canvas above. The unlocked region is reported in the
            // app instead — captured by Patch_RegionUnlockedCanvas_QueueUnlocked below, which runs
            // whether or not this canvas is allowed to draw.
            if (DailySummaryPatch.ShouldSuppressSleepPopups())
            {
                TNSLog.Debug("Region Unlocked Canvas Skipping");
                __instance.EndEvent();
                return false; // Skip original method
            }

            TNSLog.Debug("Region Unlocked Canvas Running");
            return true; // Run original method
        }
    }

    /// <summary>
    /// The incoming-special-customers notice, new in 0.4.7: a sleep event with a Continue button,
    /// queued on the night a group starts heading to town. Suppressed and recorded for the app on
    /// the same test as every other popup, for the same two reasons — and under silent sleep it is
    /// not optional: its state is parented to SleepingState, which silent sleep never pushes, so it
    /// would open with the cursor locked and the night would wait on its Continue button forever.
    /// </summary>
    [HarmonyPatch(typeof(IncomingSpecialCustomerInfoPopup), "StartEvent")]
    public static class Patch_IncomingSpecialCustomerInfoPopup_StartEvent
    {
        static Patch_IncomingSpecialCustomerInfoPopup_StartEvent() =>
            PatchLogger.LogPatchLoad(nameof(Patch_IncomingSpecialCustomerInfoPopup_StartEvent));

        [HarmonyPrefix]
        public static bool Prefix(IncomingSpecialCustomerInfoPopup __instance)
        {
            if (!DailySummaryPatch.ShouldSuppressSleepPopups())
            {
                TNSLog.Debug("Incoming special customers popup running.");
                return true;
            }

            DailySummaryStore.NoteIncomingSpecialCustomers(__instance);
            TNSLog.Debug("Incoming special customers popup skipped; recorded for the summary app.");
            return false;
        }
    }

    /// <summary>
    /// Records which region was unlocked so the app can report it.
    ///
    /// Hooked at QUEUE time rather than at StartEvent, because StartEvent is the thing being
    /// suppressed — and because the region is held in a private field that QueueUnlocked is the
    /// only writer of. Runs during sleep, so the store holds it pending until the ClearStats
    /// capture folds it into the night's summary.
    /// </summary>
    [HarmonyPatch(typeof(UI.RegionUnlockedCanvas), "QueueUnlocked")]
    public static class Patch_RegionUnlockedCanvas_QueueUnlocked
    {
        static Patch_RegionUnlockedCanvas_QueueUnlocked() => PatchLogger.LogPatchLoad(nameof(Patch_RegionUnlockedCanvas_QueueUnlocked));

        [HarmonyPostfix]
        public static void Postfix(EMapRegion _region)
        {
            if (Core.cfgMultiplierOnly?.Value == true) return;
            DailySummaryStore.NoteRegionUnlocked(_region);
        }
    }

    [HarmonyPatch(typeof(UI.DailySummary))]
    public static class DailySummaryPatch
    {
        // Logged like the other patch classes so a log can prove the capture hook attached.
        // Worth having: when the app showed nothing after a night, "did the capture patch even
        // load?" was the first question and nothing in the log answered it.
        static DailySummaryPatch() => PatchLogger.LogPatchLoad(nameof(DailySummaryPatch));

        /// <summary>
        /// Whether the vanilla summary UI — the popup AND the post-sleep canvases behind it —
        /// should stay hidden this night, as far as the player's settings go.
        ///
        /// Two independent reasons, and they are NOT the same thing:
        ///   - the player turned the popup off (EnableDailySummaryAwake=false), the pre-existing
        ///     behaviour; or
        ///   - the phone app is up and has taken over as the place to read it.
        /// Multiplier-only mode outranks both and always yields vanilla behaviour.
        ///
        /// This is the input to Core.SilentSleepActive. The popups themselves gate on
        /// ShouldSuppressSleepPopups below, which adds the one reason that is not a setting.
        /// </summary>
        internal static bool ShouldSuppressSummaryUI()
        {
            if (Core.cfgMultiplierOnly?.Value == true) return false;
            if (Core.cfgEnableSummaryAwake?.Value == false) return true;
            return S1APIBridge.ShouldGateSummaryBehindApp();
        }

        /// <summary>
        /// THE test every sleep-event popup gates on — summary, rank-up, region, incoming special
        /// customers. If a new one shows up in a game update, it gates here too.
        ///
        /// The extra clause is not a preference, it is a deadlock guard. Tonight's silent decision
        /// is latched at sleep start, but ShouldSuppressSummaryUI can flip mid-night (config
        /// hot-reload, the app reporting a failure). A popup that starts during a SILENT night opens
        /// with no SleepingState under it — cursor locked, nothing clickable — and the sleep loop
        /// waits on it with no timeout. So once a night is silent, every popup in it stays shut.
        /// </summary>
        internal static bool ShouldSuppressSleepPopups() =>
            (SleepFlow.NightOpen && SleepFlow.SilentSleepEngaged) || ShouldSuppressSummaryUI();

        /// <summary>
        /// The popup's entry point since 0.4.7, when DailySummary became an ISleepEvent.
        ///
        /// THIS IS WHERE IT MUST BE STOPPED, NOT AT Open(). StartEvent sets IsInProgress = true and
        /// THEN calls Open(); the sleep loop waits on IsInProgress with no timeout, and only Close()
        /// clears it. Up to 0.4.6 the mod blocked Open() and Close() instead — against 0.4.7 that
        /// leaves IsInProgress stuck true and the night never ends: no wake, no OnSleepEnd, no save.
        /// A StartEvent that never runs never sets the flag, and the loop moves straight on.
        /// </summary>
        [HarmonyPrefix]
        [HarmonyPatch("StartEvent")]
        public static bool StartEventPrefix()
        {
            if (ShouldSuppressSleepPopups())
            {
                TNSLog.Debug("Daily Summary popup skipped (never started, so the night does not wait on it).");
                return false;
            }
            TNSLog.Debug("Daily Summary popup running.");
            return true;
        }

        /// <summary>
        /// Snapshot the day's numbers before the game destroys them.
        ///
        /// DailySummary.SleepEnd is subscribed to SleepController.OnSleepEnd and its whole body is
        /// ClearStats(), so a PREFIX here runs once per night, on every machine, immediately before
        /// the wipe.
        ///
        /// WHY SleepEnd AND NOT ClearStats, which this used to patch: SleepEnd is only ever reached
        /// through the OnSleepEnd delegate, so nothing can bypass a patch on it, on either arm.
        /// (ClearStats would ALSO have worked on IL2CPP 0.4.7 — b39's xref-cache decode showed the
        /// compiler folded the two identical bodies into ONE native function, so a hook on either
        /// hooks the body the delegate calls. Its CallerCount(0) is folding, not inlining. The
        /// delegate target is still the safer choice: it cannot be folded away from its caller.)
        ///
        /// This never returns false — the game must always get its ClearStats.
        /// </summary>
        [HarmonyPrefix]
        [HarmonyPatch("SleepEnd")]
        public static void SleepEndPrefix(UI.DailySummary __instance)
        {
            if (Core.cfgMultiplierOnly?.Value == true) return;
            SleepFlow.SleepEndReached = true;
            TNSLog.Debug("DailySummary.SleepEnd reached — capturing the night's summary before ClearStats wipes it.");
            DailySummaryStore.Capture(__instance);
        }
    }

    /// <summary>
    /// The mod's side of the night, as of Schedule I 0.4.7. READ THIS BEFORE TOUCHING SLEEP.
    ///
    /// 0.4.7 DELETED SleepCanvas and moved the whole sequence into GameTime.SleepController, a
    /// NetworkSingleton whose StartSleep ObserversRpc runs one coroutine on every machine:
    ///
    ///   RpcLogic___StartSleep  phase=Starting; push SleepingState; BlackOverlay.Open; host:
    ///                          IsHostReadyToProceed=false; OnSleepStart; start the coroutine.
    ///   coroutine              0.5s; phase=RunningSleepEvents; each queued ISleepEvent by
    ///                          EventOrder (0.5s, StartEvent, WaitUntil(!IsInProgress) — NO TIMEOUT);
    ///                          host: IsHostReadyToProceed=true / client: wait for it behind
    ///                          "Waiting for host..."; 0.5s; host: SkipToTimeAndSync(700) and
    ///                          Sleep_Count++; SetReadyToSleep(false); OnSleepEnd; host: Save();
    ///                          0.5s; each post-sleep event; OnPostSleepEventsComplete;
    ///                          BlackOverlay.Close; StopTransformOverride(0, false); pop
    ///                          SleepingState; phase=None.
    ///
    /// Unlike SleepCanvas, logic and presentation are now SEPARATE CALLS, so the mod no longer
    /// re-implements the night as b26 had to. Vanilla's coroutine runs in full every night — every
    /// callback, the wake skip, the save — and silent sleep intercepts only the presentation, each
    /// piece with its own narrow patch:
    ///   SleepingState push / pop ............. Patch_MonoState_PushToDefaultParent / _Pop
    ///   the fade to black as the night starts . Patch_BlackOverlay_Open
    ///   "Waiting for host..." on a client ..... Patch_SleepMessageInterface_Open / _Close
    ///   the camera reset at the very end ...... Patch_PlayerCamera_StopTransformOverride
    ///   the popups and the overnight text ..... their StartEvent prefixes, content kept for the app
    ///
    /// TWO RULES, both from the decompile rather than from play:
    ///  * A suppressed sleep event must NEVER START. See DailySummaryPatch.StartEventPrefix.
    ///  * The clock must not run past the wake time during a sleep. See ShouldHoldClock.
    /// </summary>
    internal static class SleepFlow
    {
        /// <summary>
        /// SleepController.WakeTime. A const on both arms, mirrored rather than read because a const
        /// has no storage for Il2CppInterop to read through. The tutorial wakes at 03:00 instead,
        /// which is why the hold stands aside in the tutorial.
        /// </summary>
        internal const int WakeTime = 700;

        /// <summary>True from the start of a night until it is completely over.</summary>
        internal static bool NightOpen { get; private set; }

        /// <summary>
        /// Whether THIS night went silent. Latched by BeginNight from Core.SilentSleepActive and
        /// never re-read mid-night: every patch below must answer the same question the push did.
        /// False whenever no night is open, which is what lets the per-push check bail cheaply.
        /// </summary>
        internal static bool SilentSleepEngaged { get; private set; }

        // Set and consumed within one night. Each one exists so a patch undoes ONLY what another
        // patch did, never something the game or another mod did.
        internal static bool SleepingStatePushSkipped;
        internal static bool SleepMessageOpenSkipped;
        internal static bool CameraTakenBySleep;
        internal static bool SleepEndReached;

        private static int _startDay = -1;
        private static int _startTime = -1;
        private static int _wakeDay = -1;

        private static int _heldMinutes;
        private static int _heldAt = -1;
        private static bool _valveDone;

        internal static void Reset()
        {
            NightOpen = false;
            SilentSleepEngaged = false;
            SleepingStatePushSkipped = false;
            SleepMessageOpenSkipped = false;
            CameraTakenBySleep = false;
            SleepEndReached = false;
            _startDay = -1;
            _startTime = -1;
            _wakeDay = -1;
            _heldMinutes = 0;
            _heldAt = -1;
            _valveDone = false;
            TNSLog.Debug("SleepFlow.Reset: night state cleared for next session.");
        }

        internal static bool IsSleepInProgress
        {
            get
            {
                try
                {
                    var sc = SleepController.Instance;
                    return sc != null && sc.IsSleepInProgress;
                }
                catch { return false; }
            }
        }

        internal static bool IsInStartingPhase
        {
            get
            {
                try
                {
                    var sc = SleepController.Instance;
                    return sc != null && sc.CurrentPhase == SleepController.EPhase.Starting;
                }
                catch { return false; }
            }
        }

        /// <summary>
        /// Compared as UnityEngine.Object on purpose: on IL2CPP every read of SleepingState hands
        /// back a fresh wrapper object, so reference equality would never match. Unity's operator
        /// compares the native object underneath, on both arms.
        /// </summary>
        internal static bool IsSleepingState(MonoState state)
        {
            try
            {
                var sc = SleepController.Instance;
                return sc != null && state != null &&
                       (UnityEngine.Object)sc.SleepingState == (UnityEngine.Object)state;
            }
            catch { return false; }
        }

        /// <summary>
        /// Opens a night. Called from the RpcLogic___StartSleep prefix — the first thing every
        /// machine does for the night, BEFORE the SleepingState push and the fade it might suppress.
        /// </summary>
        internal static void BeginNight(bool allowSilent)
        {
            NightOpen = true;
            SilentSleepEngaged = allowSilent && Core.SilentSleepActive;

            SleepingStatePushSkipped = false;
            SleepMessageOpenSkipped = false;
            CameraTakenBySleep = false;
            SleepEndReached = false;
            _heldMinutes = 0;
            _heldAt = -1;
            _valveDone = false;

            var tm = TimeManager.Instance;
            _startDay = tm != null ? tm.ElapsedDays : -1;
            _startTime = tm != null ? tm.CurrentTime : -1;
            // Bed sleeps can only start 18:00-04:00 (Bed.CanSleep) and the mod's own rollover starts
            // at 06:59, so noon cleanly separates "wakes tomorrow" from "wakes this morning". Every
            // machine computes this from its own clock at the same RPC, so host and clients agree.
            _wakeDay = _startDay < 0 ? -1 : (_startTime >= 1200 ? _startDay + 1 : _startDay);

            Patch_Tick_XPMenu.SuppressDuringSleep(true);
            Patch_Tick_XPMenu.MarkHandledForToday();
            DailySummaryStore.BeginNight();

            TNSLog.Debug($"Night starting: t={_startTime:D4}, elapsed={_startDay}, wakes on day {_wakeDay} at {WakeTime:D4}, " +
                         $"silent={SilentSleepEngaged}, IsHost={Core.IsHost}.");
        }

        /// <summary>
        /// The watcher's fallback for a night it sees start without BeginNight having run. Never
        /// silent: by the time a frame has passed, the game has already pushed SleepingState and
        /// faded to black, and half-suppressing a night that is already on screen is worse than
        /// leaving it alone.
        /// </summary>
        internal static void EnsureNightStarted()
        {
            if (NightOpen) return;
            TNSLog.Debug("A night started without the StartSleep prefix having run — opening it late, not silent.");
            BeginNight(allowSilent: false);
        }

        internal static void EndNight(string source)
        {
            if (!NightOpen) return;
            NightOpen = false;

            TNSLog.Debug($"Night over ({source}): silent={SilentSleepEngaged}, clock held {_heldMinutes} min, " +
                         $"cutscene={CameraTakenBySleep}, sleepEnd={SleepEndReached}.");

            // The one log line that can tell a broken capture hook apart from a normal night. A
            // night cut short by quitting to the menu, or the tutorial's, is not evidence of either.
            if (!SleepEndReached && SleepController.Instance != null && !GameManager.IS_TUTORIAL)
                TNSLog.Warning("A night ended without DailySummary.SleepEnd being seen — the capture hook did not fire, " +
                               "so the summary app is out of date. Please report this with your MelonLoader log.");

            SilentSleepEngaged = false;
            SleepingStatePushSkipped = false;
            SleepMessageOpenSkipped = false;
            CameraTakenBySleep = false;
            SleepEndReached = false;
            _wakeDay = -1;

            Patch_Tick_XPMenu.SuppressDuringSleep(false);
            Patch_Tick_XPMenu.MarkHandledForToday();
            DailySummaryStore.EndNight();
        }

        /// <summary>
        /// THE WAKE HOLD, and the reason it exists is a phantom day.
        ///
        /// The night ends with the host calling SkipToTimeAndSync(700), and TimeManager treats any
        /// target EARLIER than the current time as "tomorrow": OnTimeSkip_Client increments
        /// ElapsedDays and fires onDayPass whenever newTime is less than oldTime. Vanilla can never
        /// get there — its clock freezes at 04:00 — so its sleeps always reach the skip before 07:00.
        /// This mod keeps the clock running all night, and a night takes real seconds (0.5s per
        /// queued event, plus however long a popup stays open), which at a high DaySpeedMultiplier
        /// is hours of game time. Any night still running at 07:01 would skip "back" to 07:00 and
        /// add a whole day. The mod's own 06:59 rollover would hit it every single morning.
        ///
        /// So while a night is running, the clock may reach the wake time but not pass it — the
        /// same guarantee vanilla's 04:00 freeze gives for free. The skip then lands on 07:00
        /// itself, which OnTimeSkip_Client treats as a no-op.
        ///
        /// WHY HERE AND NOT ON SkipToTimeAndSync: whether the coroutine's call to it is a real call
        /// on IL2CPP cannot be proven — Il2CppInterop's xref scan of that coroutine stops at its
        /// first `ret`, before the call (b39). RpcLogic___PassMinute_Client, by contrast, is a
        /// PROVEN direct call from both TimeLoop (host) and the RPC reader (clients) in the 0.4.7
        /// xref cache, and it is the patch this mod has run on both arms since the start.
        /// </summary>
        internal static bool ShouldHoldClock(TimeManager tm, int oldTime)
        {
            if (_wakeDay < 0 || GameManager.IS_TUTORIAL) return false;
            if (!IsSleepInProgress) return false;
            int day = tm.ElapsedDays;
            return day > _wakeDay || (day == _wakeDay && oldTime >= WakeTime);
        }

        /// <summary>
        /// Called for every minute the hold swallows. Counts them, and fires the
        /// ForceDailySummaryWhileInUITime release valve once they reach the time it names (+30,
        /// as it always has) — which the real clock can no longer reach during a night.
        /// </summary>
        internal static void OnClockHeld(int oldTime)
        {
            if (_heldMinutes == 0)
            {
                _heldAt = oldTime;
                TNSLog.Debug($"Wake hold: the night is still running at {oldTime:D4}; holding the clock until the game's wake skip.");
            }
            _heldMinutes++;

            if (_valveDone) return;

            int valveTime = TimeManager.AddMinutesTo24HourTime(Core.DailySummaryCutoffHHMM, 30);
            int minutesToValve = TimeManager.GetMinSumFrom24HourTime(valveTime) - TimeManager.GetMinSumFrom24HourTime(_heldAt);
            if (minutesToValve <= 0)
            {
                // The configured time is at or before the wake time, so it has already gone by.
                // Up to 0.4.6 that meant the valve had fired before the popup ever opened; same now.
                _valveDone = true;
                return;
            }

            if (_heldMinutes >= minutesToValve)
            {
                _valveDone = true;
                TNSLog.Debug($"Release valve: {Core.FormatHHMM(valveTime)} reached on the held clock; closing post-sleep screens.");
                MelonCoroutines.Start(Patch_Tick_XPMenu.ClosePostSleepCanvases());
            }
        }
    }

    /// <summary>
    /// Opens the night. A prefix on the RPC LOGIC rather than on StartSleep: StartSleep is
    /// [ObserversRpc(RunLocally = true)], so the host runs RpcLogic directly and every client runs
    /// it from the RPC reader. This is the one method every machine executes once per night, and
    /// it is the first thing the night does — the SleepingState push and the fade are its next lines.
    ///
    /// The suffix is FishNet's hash of the RPC's PARAMETER LIST (see CLAUDE.md, Hard rules), and
    /// 2166136261 is 0x811C9DC5, the FNV-1a offset basis, i.e. the hash of an empty list. Every
    /// parameterless RPC in the game carries it; typeof(SleepController) is what pins this one.
    /// </summary>
    [HarmonyPatch(typeof(SleepController), "RpcLogic___StartSleep_2166136261")]
    public static class Patch_SleepController_StartSleep
    {
        static Patch_SleepController_StartSleep() => PatchLogger.LogPatchLoad(nameof(Patch_SleepController_StartSleep));

        [HarmonyPrefix]
        public static void Prefix(SleepController __instance)
        {
            if (Core.cfgMultiplierOnly?.Value == true) return;
            // Vanilla ignores a StartSleep while one is running ("Sleep sequence already in
            // progress"). Opening a second night over the first would reset its latches mid-flight.
            if (__instance == null || __instance.IsSleepInProgress) return;
            SleepFlow.BeginNight(allowSilent: true);
        }
    }

    /// <summary>
    /// Silent sleep: keep SleepingState off the in-game state stack.
    ///
    /// SleepingState is what turns the night into a screen takeover in 0.4.7. Pushing it
    /// deactivates whatever the player was doing — walking, a menu, a vehicle — and applies the
    /// sleep state's properties: cursor, HUD, movement, look. Not pushing it means none of that
    /// happens and the player simply keeps playing.
    ///
    /// Patched on MonoState because that is where PushToDefaultParent lives: SleepingState is a
    /// MonoStateMachine, but the method is MonoState's and is not virtual. It runs for EVERY state
    /// push in the game, so the cheapest test goes first.
    /// </summary>
    [HarmonyPatch(typeof(MonoState), nameof(MonoState.PushToDefaultParent))]
    public static class Patch_MonoState_PushToDefaultParent
    {
        [HarmonyPrefix]
        public static bool Prefix(MonoState __instance)
        {
            if (!SleepFlow.SilentSleepEngaged) return true;
            if (!SleepFlow.IsSleepingState(__instance)) return true;
            SleepFlow.SleepingStatePushSkipped = true;
            TNSLog.Debug("Silent sleep: SleepingState push suppressed — no screen takeover.");
            return false;
        }
    }

    /// <summary>
    /// The matching pop at the end of the night. PopFromDefaultParent logs an ERROR when the state
    /// is not on top, so the pop of a state we never pushed must be swallowed too — and only that
    /// one: the flag is set by the push suppressed above and consumed here.
    /// </summary>
    [HarmonyPatch(typeof(MonoState), nameof(MonoState.PopFromDefaultParent))]
    public static class Patch_MonoState_PopFromDefaultParent
    {
        [HarmonyPrefix]
        public static bool Prefix(MonoState __instance)
        {
            if (!SleepFlow.SleepingStatePushSkipped) return true;
            if (!SleepFlow.IsSleepingState(__instance)) return true;
            SleepFlow.SleepingStatePushSkipped = false;
            TNSLog.Debug("Silent sleep: the matching SleepingState pop suppressed.");
            return false;
        }
    }

    /// <summary>
    /// Silent sleep: no fade to black as the night starts.
    ///
    /// Only fades issued while the night is STARTING, and only ones nobody is waiting on. The
    /// overlay is used again later in a silent night on purpose — the special-customer cutscene
    /// fades through it, and vanilla's own Close() at the end of the night lifts whatever is left —
    /// so neither of those may be touched.
    /// </summary>
    [HarmonyPatch(typeof(BlackOverlay), nameof(BlackOverlay.Open))]
    public static class Patch_BlackOverlay_Open
    {
        [HarmonyPrefix]
        public static bool Prefix(OverlayCallback onComplete)
        {
            if (!SleepFlow.SilentSleepEngaged) return true;
            if (onComplete != null) return true; // never swallow a caller's callback
            if (!SleepFlow.IsInStartingPhase) return true;
            TNSLog.Debug("Silent sleep: fade to black suppressed.");
            return false;
        }
    }

    /// <summary>
    /// Silent sleep: no "Waiting for host..." text floating over a client's game while it waits on
    /// the host. Nothing else reaches this during a silent night — the one other caller is
    /// SleepMessage, which is stopped at its own StartEvent below.
    ///
    /// BEST EFFORT ON IL2CPP, and harmless if it misses: b39's xref-cache decode found Close's body
    /// inlined into SleepMessage's own coroutine, so the same may be true at SleepController's
    /// call sites and this may never fire. The
    /// worst case is a few seconds of text, never a stuck night — Close is only skipped when Open
    /// was.
    /// </summary>
    [HarmonyPatch(typeof(SleepMessageInterface), nameof(SleepMessageInterface.Open))]
    public static class Patch_SleepMessageInterface_Open
    {
        [HarmonyPrefix]
        public static bool Prefix(string message)
        {
            if (!SleepFlow.SilentSleepEngaged || !SleepFlow.IsSleepInProgress) return true;
            SleepFlow.SleepMessageOpenSkipped = true;
            TNSLog.Debug($"Silent sleep: sleep-screen text suppressed (\"{message}\").");
            return false;
        }
    }

    [HarmonyPatch(typeof(SleepMessageInterface), nameof(SleepMessageInterface.Close))]
    public static class Patch_SleepMessageInterface_Close
    {
        [HarmonyPrefix]
        public static bool Prefix()
        {
            if (!SleepFlow.SleepMessageOpenSkipped) return true;
            SleepFlow.SleepMessageOpenSkipped = false;
            return false;
        }
    }

    /// <summary>
    /// The overnight story text, which 0.4.7 turned into a sleep event of its own. Today the game
    /// queues exactly one — a special-customer group's arrival message, as a post-sleep event — but
    /// any future one lands here too.
    ///
    /// Recorded for the app EVERY night, silent or not, so the app keeps the record either way.
    /// Only a silent night stops it drawing: it is designed to sit on the black sleep screen, and a
    /// silent night has none.
    /// </summary>
    [HarmonyPatch(typeof(SleepMessage), nameof(SleepMessage.StartEvent))]
    public static class Patch_SleepMessage_StartEvent
    {
        static Patch_SleepMessage_StartEvent() => PatchLogger.LogPatchLoad(nameof(Patch_SleepMessage_StartEvent));

        [HarmonyPrefix]
        public static bool Prefix(SleepMessage __instance)
        {
            if (Core.cfgMultiplierOnly?.Value == true) return true;
            DailySummaryStore.NoteSleepMessage(__instance);
            if (!(SleepFlow.NightOpen && SleepFlow.SilentSleepEngaged)) return true;
            TNSLog.Debug("Silent sleep: overnight message kept for the summary app instead of the sleep screen.");
            return false;
        }
    }

    /// <summary>
    /// The special-customer arrival cutscene, a post-sleep event new in 0.4.7. ALLOWED TO PLAY
    /// even on a silent night, deliberately: Cutscene.Play and End fire prefab-wired onPlay/onEnd
    /// UnityEvents that no decompile can show (the same reason b26 invoked onSleepEndFade rather
    /// than skipping it), and the cutscene manages its own state and camera.
    ///
    /// What silent sleep has to put back is the black screen vanilla would have had up already:
    /// StartEvent moves the camera to the cutscene the instant it runs and only fades in from black
    /// a beat later, so without this the player watches the camera jump. And the night's final
    /// camera reset must be allowed through afterwards — it is what puts the view back where it was
    /// before the cutscene — which is what CameraTakenBySleep tells the patch below.
    /// </summary>
    [HarmonyPatch(typeof(SpecialCustomerCutscene), nameof(SpecialCustomerCutscene.StartEvent))]
    public static class Patch_SpecialCustomerCutscene_StartEvent
    {
        static Patch_SpecialCustomerCutscene_StartEvent() => PatchLogger.LogPatchLoad(nameof(Patch_SpecialCustomerCutscene_StartEvent));

        [HarmonyPrefix]
        public static void Prefix()
        {
            if (!(SleepFlow.NightOpen && SleepFlow.SilentSleepEngaged)) return;
            SleepFlow.CameraTakenBySleep = true;
            try
            {
                var overlay = Singleton<BlackOverlay>.Instance;
                if (overlay != null) overlay.Open(0f, null);
            }
            catch (Exception ex)
            {
                TNSLog.Warning($"Silent sleep: could not black out before the special-customer cutscene: {ex.Message}");
            }
            TNSLog.Debug("Silent sleep: special-customer cutscene playing; cut to black first, as the sleep screen would have.");
        }
    }

    /// <summary>
    /// Silent sleep: no camera reset at the end of the night.
    ///
    /// Vanilla ends every night with StopTransformOverride(0f, false), which does not check that
    /// anything is overriding the camera: it unconditionally re-parents it to the player and snaps
    /// its rotation to cameraLocalRot_PriorOverride — a value left over from whatever last
    /// overrode the camera. Behind the sleep screen that is invisible. On a silent night the player
    /// is looking around, maybe at a station or in a vehicle, and it yanks the view.
    ///
    /// Identified by its exact arguments, (0f, false, true): in the whole 0.4.7 decompile that call
    /// appears once, in SleepController — the other two callers that can produce it are the dev
    /// bird's-eye camera and free-cam. Narrowed further to the window between OnSleepEnd and the
    /// end of the night. Let through when this night's cutscene took the camera, because then the
    /// reset is what puts the view back.
    /// </summary>
    [HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.StopTransformOverride))]
    public static class Patch_PlayerCamera_StopTransformOverride
    {
        [HarmonyPrefix]
        public static bool Prefix(float lerpTime, bool reenableCameraLook, bool returnToOriginalRotation)
        {
            if (!SleepFlow.SilentSleepEngaged || !SleepFlow.SleepEndReached || SleepFlow.CameraTakenBySleep) return true;
            if (lerpTime != 0f || reenableCameraLook || !returnToOriginalRotation) return true;
            if (!SleepFlow.IsSleepInProgress) return true;
            TNSLog.Debug("Silent sleep: end-of-night camera reset suppressed.");
            return false;
        }
    }

#if !IL2CPP
    internal static class TMAccess
    {
        private static readonly Action<TimeManager, int>   _setCurrentTime;
        private static readonly Action<TimeManager, int>   _setElapsedDays;
        private static readonly Action<TimeManager, int>   _setDailyMinSum;
        private static readonly FieldInfo                  _secondsOnCurrentMinute;
        // TimeSpeedMultiplier has private set + server-only guard in SetTimeSpeedMultiplier(),
        // so we write the backing field directly for client-side multiplier sync.
        private static readonly FieldInfo                  _timeSpeedMultiplierField;

        static TMAccess()
        {
            _setCurrentTime          = BuildSetter<int>("CurrentTime");
            _setElapsedDays          = BuildSetter<int>("ElapsedDays");
            _setDailyMinSum          = BuildSetter<int>("DailyMinSum");
            _secondsOnCurrentMinute  = AccessTools.Field(typeof(TimeManager), "_secondsOnCurrentMinute");
            _timeSpeedMultiplierField = AccessTools.Field(typeof(TimeManager), "<TimeSpeedMultiplier>k__BackingField");
        }

        private static Action<TimeManager, T> BuildSetter<T>(string propName)
        {
            var setter = AccessTools.PropertySetter(typeof(TimeManager), propName);
            if (setter == null) return (_, __) => { };
            return (Action<TimeManager, T>)Delegate.CreateDelegate(typeof(Action<TimeManager, T>), null, setter);
        }

        public static void SetCurrentTime(TimeManager tm, int v)                => _setCurrentTime(tm, v);
        public static void SetElapsedDays(TimeManager tm, int v)                => _setElapsedDays(tm, v);
        public static void SetDailyMinSum(TimeManager tm, int v)                => _setDailyMinSum(tm, v);
        public static void SetTimeOnCurrentMinute(TimeManager tm, float v)      => _secondsOnCurrentMinute?.SetValue(tm, v);
        public static void SetTimeSpeedMultiplierDirect(TimeManager tm, float v) => _timeSpeedMultiplierField?.SetValue(tm, Mathf.Max(v, 0f));
    }
#else
    internal static class TMAccess
    {
        private static readonly MethodInfo _setCurrentTime          = AccessTools.PropertySetter(typeof(TimeManager), "CurrentTime");
        private static readonly MethodInfo _setElapsedDays          = AccessTools.PropertySetter(typeof(TimeManager), "ElapsedDays");
        private static readonly MethodInfo _setDailyMinSum          = AccessTools.PropertySetter(typeof(TimeManager), "DailyMinSum");

        // _secondsOnCurrentMinute and the TimeSpeedMultiplier backing field are NOT reached by
        // reflection here, and that was the bug rather than a limitation.
        //
        // Il2CppInterop does not drop native instance fields — it REGENERATES each one as a
        // 'public unsafe' PROPERTY on the wrapper, with a getter and a setter, reading and writing
        // the native offset via NativeFieldInfoPtr_*. So AccessTools.Field / GetDeclaredFields find
        // nothing (they look for FIELDS), which is the entire reason both setters used to be silent
        // no-ops on this arm. Direct member access works and is checked by the compiler.
        //
        // Two naming rules, confirmed 2026-08-23 against the decompile in References\:
        //   ordinary fields keep their name        -> _secondsOnCurrentMinute
        //   auto-property backing fields renamed   -> <Name>k__BackingField becomes _Name_k__BackingField
        // See CLAUDE.md, "TMAccess — the reflection layer". Do NOT reintroduce a FindField lookup for these.

        static TMAccess()
        {
            // Dump the member list when debug logging is on — use this to find renamed members
            // after a game update.
            if (Core.cfgDebugLogging?.Value == true)
                LogTimeManagerMembers();
        }

        /// <summary>
        /// Dumps TimeManager's declared members to the debug log.
        /// Run with EnableDebugLogging=true to identify renamed members after a game update.
        ///
        /// PROPERTIES ARE THE IMPORTANT HALF ON THIS ARM and the field list will look almost empty,
        /// which is not a bug: Il2CppInterop regenerates native instance fields as properties. An
        /// earlier version of this dump listed fields only, which is precisely why the two setters
        /// above were believed unreachable for so long. If a member moved, look in the PROPERTIES
        /// list first.
        /// </summary>
        private static void LogTimeManagerMembers()
        {
            try
            {
                var fields = AccessTools.GetDeclaredFields(typeof(TimeManager));
                TNSLog.Debug($"[TMAccess] TimeManager declared fields ({fields.Count}) — expected to be sparse on IL2CPP:");
                foreach (var f in fields)
                    TNSLog.Debug($"  field [{f.FieldType.Name}] {f.Name}");

                var props = AccessTools.GetDeclaredProperties(typeof(TimeManager));
                TNSLog.Debug($"[TMAccess] TimeManager declared properties ({props.Count}) — native fields land here:");
                foreach (var p in props)
                    TNSLog.Debug($"  prop  [{p.PropertyType.Name}] {p.Name}{(p.CanWrite ? " (writable)" : "")}");
            }
            catch (Exception ex)
            {
                TNSLog.Warning($"[TMAccess] Member probe failed: {ex.Message}");
            }
        }

        public static void SetCurrentTime(TimeManager tm, int v)                 => _setCurrentTime?.Invoke(tm, new object[] { v });
        public static void SetElapsedDays(TimeManager tm, int v)                 => _setElapsedDays?.Invoke(tm, new object[] { v });
        public static void SetDailyMinSum(TimeManager tm, int v)                 => _setDailyMinSum?.Invoke(tm, new object[] { v });

        // Generated field-properties — see the note above. These are real writes on IL2CPP now,
        // not the no-ops they were before 2026-08-23.
        public static void SetTimeOnCurrentMinute(TimeManager tm, float v)       => tm._secondsOnCurrentMinute = v;
        public static void SetTimeSpeedMultiplierDirect(TimeManager tm, float v) => tm._TimeSpeedMultiplier_k__BackingField = Mathf.Max(v, 0f);
    }
#endif
}
