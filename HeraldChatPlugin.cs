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
        public const string ModVersion = "0.1.4";

        internal static ManualLogSource Log { get; private set; }
        internal static HeraldChatPlugin Instance { get; private set; }

        private Harmony _harmony;
        private HeraldScrollCatalog _scrollCatalog;
        private CoopModBridge _bridge, _mirrorBridge;
        private HeraldChatController _controller;
        private GameObject _runnerGo;
        private bool _wasPlayingScene;

        private ConfigEntry<bool> _cfgSoundAlerts;
        private ConfigEntry<bool> _cfgSoloScrollNotes;
        private ConfigEntry<bool> _cfgNearbyPageMirror, _cfgNearbyPageViewing;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            _cfgSoundAlerts = Config.Bind("Herald", "EnableSoundAlerts", true,
                "Play parchment rustle sounds on incoming Herald dispatches.");
            _cfgSoloScrollNotes = Config.Bind("Herald", "AllowSoloScrollNotes", true,
                "Allow the standalone Herald Scroll to open for local session notes when playing Solo.");

            _cfgNearbyPageMirror = Config.Bind("Herald", "EnableNearbyPageMirroring", false,
                "Opt in: allow nearby sailors to see your open visible Herald page, including its selected channel and visible draft. A warning appears while sharing.");
            _cfgNearbyPageViewing = Config.Bind("Herald", "EnableNearbyPageViewing", true,
                "See the visible Herald pages of nearby sailors who opted in to sharing. Does not publish your own page.");

            if (CoopModBridge.IsCoopLoaded)
            {
                _bridge = new CoopModBridge(
                    HeraldProtocol.ModGuid,
                    "Sailwind Herald Chat",
                    ModVersion,
                    HeraldProtocol.SchemaVersion,
                    CoopModBridge.PolicyClientOptional);
                // Separate optional schema and authenticated Ready handshake;
                // old servers never receive a private page through chat.
                _mirrorBridge = new CoopModBridge(HeraldMirrorFrame.ModGuid, "Nearby Herald Page View",
                    ModVersion, HeraldMirrorFrame.Schema, CoopModBridge.PolicyClientOptional);
            }

            _controller = new HeraldChatController(_bridge, Log, _mirrorBridge)
            {
                EnableSoundAlerts = () => _cfgSoundAlerts == null || _cfgSoundAlerts.Value,
                AllowSoloScrollNotes = () => _cfgSoloScrollNotes == null || _cfgSoloScrollNotes.Value,
                EnableNearbyPageMirroring = () => _cfgNearbyPageMirror != null && _cfgNearbyPageMirror.Value,
                EnableNearbyPageViewing = () => _cfgNearbyPageViewing == null || _cfgNearbyPageViewing.Value,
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
