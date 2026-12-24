using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using SailwindCoop.ModBridge;
using SailwindHeraldChat.Client;
using SailwindHeraldChat.Core;
using UnityEngine;

namespace SailwindHeraldChat
{
    /// <summary>
    /// BepInEx entrypoint for SailwindHeraldChat: registers with SailwindCoop via CoopModBridge,
    /// installs Sailwind ShipItemScroll / input patches, and drives the Herald controller from a persistent runner.
    /// </summary>
    [BepInPlugin(HeraldProtocol.ModGuid, "SailwindHeraldChat", ModVersion)]
    [BepInDependency("com.sailwind.coop", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class HeraldChatPlugin : BaseUnityPlugin
    {
        public const string ModVersion = "0.1.2";

        internal static ManualLogSource Log { get; private set; }
        internal static HeraldChatPlugin Instance { get; private set; }

        private Harmony _harmony;
        private HeraldScrollCatalog _scrollCatalog;
        private CoopModBridge _bridge;
        private HeraldChatController _controller;
        private GameObject _runnerGo;
        private bool _wasPlayingScene;

        private ConfigEntry<bool> _cfgSoundAlerts;
        private ConfigEntry<bool> _cfgSoloScrollNotes;
        private ConfigEntry<KeyCode> _cfgPointerToggleKey;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            _cfgSoundAlerts = Config.Bind("Herald", "EnableSoundAlerts", true,
                "Play parchment rustle sounds on incoming Herald dispatches.");
            _cfgSoloScrollNotes = Config.Bind("Herald", "AllowSoloScrollNotes", true,
                "Allow opening a scroll in Herald mode for local session notes when playing Solo.");
            _cfgPointerToggleKey = Config.Bind("Herald", "PointerToggleKey", KeyCode.F5,
                "Toggle mouse tabs while a native Herald scroll is open on desktop. Set None to disable.");

            if (CoopModBridge.IsCoopLoaded)
            {
                _bridge = new CoopModBridge(
                    HeraldProtocol.ModGuid,
                    "Sailwind Herald Chat",
                    ModVersion,
                    HeraldProtocol.SchemaVersion,
                    CoopModBridge.PolicyClientOptional);
            }

            _controller = new HeraldChatController(_bridge, Log)
            {
                EnableSoundAlerts = () => _cfgSoundAlerts == null || _cfgSoundAlerts.Value,
                AllowSoloScrollNotes = () => _cfgSoloScrollNotes == null || _cfgSoloScrollNotes.Value,
                TogglePointerKey = () => _cfgPointerToggleKey?.Value ?? KeyCode.F5,
            };

            bool worldContent = Config.Bind("Herald", "EnableScrollWorldContent", false,
                "Enable Herald Scroll in worlds with the matching World Content catalog. Restart after changing. Leave off for unsupported worlds; chat is then unavailable in multiplayer.").Value;
            _scrollCatalog = new HeraldScrollCatalog(_bridge, worldContent);

            _harmony = new Harmony(HeraldProtocol.ModGuid);
            HeraldHarmonyPatches.Apply(_harmony, Log);
            if (PrefabsDirectory.instance) HeraldHarmonyPatches.BindScrollDirectory(PrefabsDirectory.instance);

            _runnerGo = new GameObject("SailwindHeraldChat_Runner");
            _runnerGo.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(_runnerGo);
            _runnerGo.AddComponent<HeraldRunnerBehaviour>().Init(this);

            Log.LogInfo("[HeraldChat] Initialized v" + ModVersion +
                        " (SailwindCoop=" + (CoopModBridge.IsCoopLoaded ? "detected" : "absent/solo") + ")");
        }

        internal void OnRunnerUpdate()
        {
            bool playing = GameState.playing && !GameState.currentlyLoading;
            if (!playing && _wasPlayingScene)
            {
                if (!CoopModBridge.IsInSession && _controller != null && _controller.TransportMode == HeraldTransportMode.Solo)
                    _controller.Clear();
                else
                    HeraldItemTracker.InvalidateSeed();
            }
            _wasPlayingScene = playing;
            try { _scrollCatalog?.Tick(); } catch (Exception e) { Log?.LogWarning("Herald Scroll starter: " + e.Message); }

            if (_controller != null)
            {
                if (_bridge != null)
                    _bridge.RunGuarded(() => _controller.Tick());
                else
                    _controller.Tick();
            }
        }

        internal void OnRunnerLateUpdate()
        {
            if (_controller != null)
            {
                if (_bridge != null)
                    _bridge.RunGuarded(() => _controller.LateTick());
                else
                    _controller.LateTick();
            }
        }

        internal void OnRunnerFocusLost() => _controller?.HandleLostFocus();

        private void OnDestroy()
        {
            _scrollCatalog?.Dispose();
            if (_controller != null)
            {
                _controller.Dispose();
                _controller = null;
            }
            if (_runnerGo != null)
            {
                Destroy(_runnerGo);
                _runnerGo = null;
            }
            if (_harmony != null)
            {
                try { _harmony.UnpatchSelf(); } catch { }
                _harmony = null;
            }
            if (ReferenceEquals(Instance, this))
                Instance = null;
        }
    }

    internal sealed class HeraldRunnerBehaviour : MonoBehaviour
    {
        private HeraldChatPlugin _owner;

        public void Init(HeraldChatPlugin owner)
        {
            _owner = owner;
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused && _owner != null) _owner.OnRunnerFocusLost();
        }

        private void Update()
        {
            if (_owner != null)
                _owner.OnRunnerUpdate();
        }

        private void LateUpdate()
        {
            if (_owner != null)
                _owner.OnRunnerLateUpdate();
        }
    }
}
