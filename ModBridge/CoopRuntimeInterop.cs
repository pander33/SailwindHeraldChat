using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using SailwindCoop.ModBridge;
using SailwindHeraldChat.Client;
using SailwindHeraldChat.Core;
using UnityEngine;

namespace SailwindHeraldChat.ModBridge
{
    /// <summary>
    /// Zero-compile-dependency reflection and soft Harmony interop into SailwindCoop when loaded.
    /// Allows SailwindHeraldChat to coexist with SailwindCoop UI/keybinds, inspect peer compatibility
    /// and player metadata, and fall back gracefully when SailwindCoop is absent.
    /// </summary>
    internal static class CoopRuntimeInterop
    {
        [ThreadStatic]
        private static int _suppressOwnHookDepth;

        private static bool _resolved;
        private static Assembly _coopAsm;
        private static Type _tCoopModApi;
        private static MethodInfo _mTryGetModHandle;
        private static Type _tCoopBehaviour;
        private static PropertyInfo _pCoopInstance;
        private static PropertyInfo _pPlayingCoop;
        private static PropertyInfo _pWorldGameplayPaused;
        private static PropertyInfo _pModalOverlayOpen;
        private static PropertyInfo _pMenuTypingText;
        private static PropertyInfo _pAvatarTypingText;
        private static PropertyInfo _pDebugTypingText;
        private static PropertyInfo _pGameMenu;
        private static PropertyInfo _pPlayers;
        private static PropertyInfo _pNet;
        private static MethodInfo _mShowToast;
        private static FieldInfo _fMoneyHand;
        private static FieldInfo _fMoneyHandOffering;

        private static Type _tCoopKeybinds;
        private static PropertyInfo _pSuppressGameplayInput;

        private static PropertyInfo _pGameMenuTyping;
        private static PropertyInfo _pGameMenuWorldOpen;

        private static PropertyInfo _pPlayersLocalBoat;
        private static MethodInfo _mResolveLocalPlayerBodyNow;
        private static MethodInfo _mPickRenderCamera;
        private static MethodInfo _mTryGetRemoteVoiceRealPos;

        private static PropertyInfo _pNetRosterRaw;
        private static FieldInfo _fMemberNetId;
        private static FieldInfo _fMemberName;

        private static MethodInfo _mHandleIsPeerCompatible;
        private static PropertyInfo _pHandleEntities;
        private static PropertyInfo _pHandleAuthority;
        private static PropertyInfo _pAuthorityIsWorldAuthority;
        private static PropertyInfo _pAuthorityLocalNetId;
        private static MethodInfo _mEntitiesTryGetPlayer;
        private static FieldInfo _fPlayerInfoName;
        private static FieldInfo _fPlayerInfoId;
        private static FieldInfo _fPlayerInfoAvatarRoot;

        private static string _cachedHandleGuid;
        private static object _cachedHandle;
        private static CoopModBridge _boundBridge;
        private static byte _lastPublishedCaptureFlags = byte.MaxValue;

        public static bool UsingOfficialBridgeV2 => CoopModBridge.HasBridgeV2 && _boundBridge != null;

        public static void BindBridge(CoopModBridge bridge)
        {
            _boundBridge = bridge;
            _lastPublishedCaptureFlags = byte.MaxValue;
        }

        public static void UpdateInputCapture(bool overlayOpen, bool composing, bool consumedEscapeThisFrame)
        {
            if (!CoopModBridge.HasBridgeV2 || _boundBridge == null)
                return;

            byte flags = CoopModBridge.CaptureNone;
            if (overlayOpen)
                flags |= CoopModBridge.CaptureSuppressGameplayInput;
            if (composing)
                flags |= (byte)(CoopModBridge.CaptureTypingText | CoopModBridge.CaptureSuppressGameplayInput);
            if (consumedEscapeThisFrame)
                flags |= CoopModBridge.CaptureConsumedEscape;

            if (!consumedEscapeThisFrame && flags == _lastPublishedCaptureFlags)
                return;

            _lastPublishedCaptureFlags = (byte)(flags & ~CoopModBridge.CaptureConsumedEscape);
            _boundBridge.SetInputCapture(flags);
        }

        public static bool IsCoopAssemblyLoaded
        {
            get
            {
                if (CoopModBridge.IsCoopLoaded) return true;
                EnsureResolved();
                return _coopAsm != null;
            }
        }

        public static void ResetSessionCache()
        {
            _cachedHandle = null;
            _cachedHandleGuid = null;
            if (UsingOfficialBridgeV2)
            {
                _boundBridge.SetInputCapture(CoopModBridge.CaptureNone);
                _lastPublishedCaptureFlags = CoopModBridge.CaptureNone;
            }
            else
            {
                _lastPublishedCaptureFlags = byte.MaxValue;
            }
        }

        public static void InstallOptionalPatches(Harmony harmony, ManualLogSource log)
        {
            if (UsingOfficialBridgeV2)
            {
                log?.LogInfo("[HeraldChat] Using official SailwindCoop Bridge v2 input capture (0 Harmony hooks on SailwindCoop).");
                return;
            }
            if (harmony == null) return;
            EnsureResolved();
            if (_coopAsm == null) return;

            int installed = 0;
            try
            {
                if (_tCoopBehaviour != null)
                {
                    MethodInfo getMenuTyping = AccessTools.PropertyGetter(_tCoopBehaviour, "MenuTypingText");
                    if (getMenuTyping != null)
                    {
                        harmony.Patch(
                            getMenuTyping,
                            postfix: new HarmonyMethod(typeof(CoopRuntimeInterop), nameof(PostfixMenuTypingText)));
                        installed++;
                    }
                }
                if (_tCoopKeybinds != null)
                {
                    MethodInfo getSuppress = AccessTools.PropertyGetter(_tCoopKeybinds, "SuppressGameplayInput");
                    if (getSuppress != null)
                    {
                        harmony.Patch(
                            getSuppress,
                            postfix: new HarmonyMethod(typeof(CoopRuntimeInterop), nameof(PostfixSuppressGameplayInput)));
                        installed++;
                    }
                }
            }
            catch (Exception e)
            {
                log?.LogWarning("[HeraldChat] Optional SailwindCoop interop patch failed: " + e.Message);
            }

            if (log != null)
                log.LogInfo("[HeraldChat] SailwindCoop optional input hooks installed: " + installed + "/2");
        }

        private static void PostfixMenuTypingText(ref bool __result)
        {
            try
            {
                if (_suppressOwnHookDepth == 0 && HeraldChatController.IsComposingFast)
                    __result = true;
            }
            catch { }
        }

        private static void PostfixSuppressGameplayInput(ref bool __result)
        {
            try
            {
                if (_suppressOwnHookDepth == 0 &&
                    (HeraldChatController.SuppressGameplayFast ||
                     HeraldChatController.IsEscapeConsumedThisFrame()))
                {
                    __result = true;
                }
            }
            catch { }
        }

        public static bool IsCoopPlayingReady()
        {
            if (CoopModBridge.HasBridgeV2)
                return CoopModBridge.IsInSession && GameState.playing && !GameState.currentlyLoading;
            EnsureResolved();
            object coop = GetCoopInstance();
            if (coop == null || _pPlayingCoop == null)
                return CoopModBridge.IsInSession;
            try
            {
                return (bool)_pPlayingCoop.GetValue(coop, null);
            }
            catch
            {
                return CoopModBridge.IsInSession;
            }
        }

        public static bool IsWorldGameplayPaused()
        {
            if (UsingOfficialBridgeV2)
                return (_boundBridge.GetExternalUiBlocks() & CoopModBridge.UiBlockWorldGameplayPaused) != 0u;
            EnsureResolved();
            object coop = GetCoopInstance();
            if (coop == null || _pWorldGameplayPaused == null) return false;
            try { return (bool)_pWorldGameplayPaused.GetValue(coop, null); }
            catch { return false; }
        }

        public static bool IsMoneyHandOffering()
        {
            if (UsingOfficialBridgeV2)
                return (_boundBridge.GetExternalUiBlocks() & CoopModBridge.UiBlockMoneyHandOffering) != 0u;
            EnsureResolved();
            object coop = GetCoopInstance();
            if (coop == null || _fMoneyHand == null || _fMoneyHandOffering == null) return false;
            try
            {
                object hand = _fMoneyHand.GetValue(coop);
                return hand != null && (bool)_fMoneyHandOffering.GetValue(hand);
            }
            catch { return false; }
        }

        public static bool IsExternalCoopUiBlockingStart()
        {
            if (UsingOfficialBridgeV2)
            {
                uint blocks = _boundBridge.GetExternalUiBlocks();
                const uint startMask =
                    CoopModBridge.UiBlockModalOverlay |
                    CoopModBridge.UiBlockTypingText |
                    CoopModBridge.UiBlockKeybindCapture |
                    CoopModBridge.UiBlockWorldGameplayPaused |
                    CoopModBridge.UiBlockMoneyHandOffering |
                    CoopModBridge.UiBlockOtherModSuppressingInput |
                    CoopModBridge.UiBlockWorldMenuOpen;
                return (blocks & startMask) != 0u;
            }
            EnsureResolved();
            object coop = GetCoopInstance();
            if (coop == null) return false;

            _suppressOwnHookDepth++;
            try
            {
                if (_pModalOverlayOpen != null && (bool)_pModalOverlayOpen.GetValue(coop, null))
                    return true;
                if (_pMenuTypingText != null && (bool)_pMenuTypingText.GetValue(coop, null))
                    return true;
                if (_pSuppressGameplayInput != null && (bool)_pSuppressGameplayInput.GetValue(null, null))
                    return true;
                object menu = _pGameMenu != null ? _pGameMenu.GetValue(coop, null) : null;
                if (menu != null && _pGameMenuWorldOpen != null && (bool)_pGameMenuWorldOpen.GetValue(menu, null))
                    return true;
                return false;
            }
            catch
            {
                return false;
            }
            finally
            {
                _suppressOwnHookDepth--;
            }
        }

        public static bool IsExternalCoopUiBlockingContinue()
        {
            if (UsingOfficialBridgeV2)
            {
                uint blocks = _boundBridge.GetExternalUiBlocks();
                const uint continueMask =
                    CoopModBridge.UiBlockModalOverlay |
                    CoopModBridge.UiBlockTypingText |
                    CoopModBridge.UiBlockKeybindCapture |
                    CoopModBridge.UiBlockWorldGameplayPaused |
                    CoopModBridge.UiBlockMoneyHandOffering |
                    CoopModBridge.UiBlockOtherModSuppressingInput |
                    CoopModBridge.UiBlockWorldMenuOpen;
                return (blocks & continueMask) != 0u;
            }
            EnsureResolved();
            object coop = GetCoopInstance();
            if (coop == null) return false;

            _suppressOwnHookDepth++;
            try
            {
                if (_pModalOverlayOpen != null && (bool)_pModalOverlayOpen.GetValue(coop, null))
                    return true;
                if (_pAvatarTypingText != null && (bool)_pAvatarTypingText.GetValue(coop, null))
                    return true;
                if (_pDebugTypingText != null && (bool)_pDebugTypingText.GetValue(coop, null))
                    return true;
                if (_pSuppressGameplayInput != null && (bool)_pSuppressGameplayInput.GetValue(null, null))
                    return true;
                object menu = _pGameMenu != null ? _pGameMenu.GetValue(coop, null) : null;
                if (menu != null)
                {
                    if (_pGameMenuWorldOpen != null && (bool)_pGameMenuWorldOpen.GetValue(menu, null))
                        return true;
                    if (_pGameMenuTyping != null && (bool)_pGameMenuTyping.GetValue(menu, null))
                        return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
            finally
            {
                _suppressOwnHookDepth--;
            }
        }

        public static bool IsWorldAuthority(string modGuid)
        {
            if (UsingOfficialBridgeV2)
                return _boundBridge.IsWorldAuthority();
            object handle = ResolveHandle(modGuid);
            if (handle == null || _pHandleAuthority == null || _pAuthorityIsWorldAuthority == null)
                return false;
            try
            {
                object auth = _pHandleAuthority.GetValue(handle, null);
                if (auth == null) return false;
                return (bool)_pAuthorityIsWorldAuthority.GetValue(auth, null);
            }
            catch
            {
                return false;
            }
        }

        public static uint GetLocalNetId(string modGuid)
        {
            if (UsingOfficialBridgeV2)
                return _boundBridge.GetLocalNetId();
            object handle = ResolveHandle(modGuid);
            if (handle == null || _pHandleAuthority == null || _pAuthorityLocalNetId == null)
                return 0u;
            try
            {
                object auth = _pHandleAuthority.GetValue(handle, null);
                if (auth == null) return 0u;
                object val = _pAuthorityLocalNetId.GetValue(auth, null);
                return val is uint nid ? nid : 0u;
            }
            catch
            {
                return 0u;
            }
        }

        public static bool IsPeerCompatible(string modGuid, uint peerNetId)
        {
            if (peerNetId == 0u) return false;
            if (UsingOfficialBridgeV2)
                return _boundBridge.IsPeerCompatible(peerNetId);
            object handle = ResolveHandle(modGuid);
            if (handle == null || _mHandleIsPeerCompatible == null)
                return false;
            try
            {
                return (bool)_mHandleIsPeerCompatible.Invoke(handle, new object[] { peerNetId });
            }
            catch
            {
                return false;
            }
        }

        public static bool TryGetPeerName(string modGuid, uint netId, out string playerName)
        {
            if (netId == 0u)
            {
                playerName = "";
                return false;
            }
            if (UsingOfficialBridgeV2)
                return _boundBridge.TryGetPlayerName(netId, out playerName) && !string.IsNullOrWhiteSpace(playerName);

            if (TryGetPlayerInfo(modGuid, netId, out playerName, out _, out _) && !string.IsNullOrWhiteSpace(playerName))
                return true;
            playerName = ResolveMemberNameFallback(netId);
            return !string.IsNullOrWhiteSpace(playerName);
        }

        public static bool TryGetPlayerInfo(string modGuid, uint netId, out string playerName, out Guid playerId, out Transform avatarRoot)
        {
            playerName = "";
            playerId = Guid.Empty;
            avatarRoot = null;
            if (netId == 0u) return false;

            object handle = ResolveHandle(modGuid);
            if (handle == null || _pHandleEntities == null || _mEntitiesTryGetPlayer == null)
                return false;

            try
            {
                object entities = _pHandleEntities.GetValue(handle, null);
                if (entities == null) return false;
                object[] args = new object[] { netId, null };
                bool ok = (bool)_mEntitiesTryGetPlayer.Invoke(entities, args);
                object info = args[1];
                if (!ok || info == null) return false;
                if (_fPlayerInfoName != null)
                    playerName = _fPlayerInfoName.GetValue(info) as string ?? "";
                if (_fPlayerInfoId != null && _fPlayerInfoId.GetValue(info) is Guid pid)
                    playerId = pid;
                if (_fPlayerInfoAvatarRoot != null)
                    avatarRoot = _fPlayerInfoAvatarRoot.GetValue(info) as Transform;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static Camera PickRenderCamera()
        {
            if (UsingOfficialBridgeV2)
            {
                Camera v2Cam = _boundBridge.PickRenderCamera();
                if (v2Cam != null) return v2Cam;
                return Camera.main;
            }
            EnsureResolved();
            object coop = GetCoopInstance();
            if (coop != null && _pPlayers != null && _mPickRenderCamera != null)
            {
                try
                {
                    object players = _pPlayers.GetValue(coop, null);
                    if (players != null)
                    {
                        Camera c = _mPickRenderCamera.Invoke(players, null) as Camera;
                        if (c != null) return c;
                    }
                }
                catch { }
            }
            return Camera.main;
        }

        public static Transform GetLocalBoat()
        {
            if (UsingOfficialBridgeV2)
                return _boundBridge.GetLocalBoat();
            EnsureResolved();
            object coop = GetCoopInstance();
            if (coop == null || _pPlayers == null || _pPlayersLocalBoat == null)
                return null;
            try
            {
                object players = _pPlayers.GetValue(coop, null);
                return players != null ? _pPlayersLocalBoat.GetValue(players, null) as Transform : null;
            }
            catch
            {
                return null;
            }
        }

        public static Transform ResolveLocalObserverTransform(CoopModBridge bridge)
        {
            if (bridge != null)
            {
                Transform bBody = bridge.GetLocalPlayerRenderBody();
                if (bBody != null) return bBody;
            }

            if (UsingOfficialBridgeV2)
            {
                Camera v2Cam = _boundBridge.PickRenderCamera();
                if (v2Cam != null) return v2Cam.transform;
                Camera mainCam = Camera.main;
                return mainCam != null ? mainCam.transform : null;
            }

            EnsureResolved();
            object coop = GetCoopInstance();
            if (coop != null && _pPlayers != null && _mResolveLocalPlayerBodyNow != null)
            {
                try
                {
                    object players = _pPlayers.GetValue(coop, null);
                    if (players != null)
                    {
                        Transform t = _mResolveLocalPlayerBodyNow.Invoke(players, null) as Transform;
                        if (t != null) return t;
                    }
                }
                catch { }
            }

            Camera cam = Camera.main;
            return cam != null ? cam.transform : null;
        }

        public static bool TryGetPeerRealPos(string modGuid, uint netId, out Pos3D realPos)
        {
            realPos = Pos3D.Zero;
            if (netId == 0u) return false;

            if (UsingOfficialBridgeV2)
            {
                if (_boundBridge.TryGetPlayerRealPos(netId, out Vector3 v2Pos, out _))
                {
                    realPos = new Pos3D(v2Pos.x, v2Pos.y, v2Pos.z);
                    return realPos.IsFiniteXZ;
                }
                return false;
            }

            EnsureResolved();
            object coop = GetCoopInstance();
            if (coop != null && _pPlayers != null && _mTryGetRemoteVoiceRealPos != null)
            {
                try
                {
                    object players = _pPlayers.GetValue(coop, null);
                    if (players != null)
                    {
                        object[] args = new object[] { netId, Vector3.zero };
                        if ((bool)_mTryGetRemoteVoiceRealPos.Invoke(players, args) && args[1] is Vector3 v)
                        {
                            realPos = new Pos3D(v.x, v.y, v.z);
                            if (realPos.IsFiniteXZ) return true;
                        }
                    }
                }
                catch { }
            }

            if (TryGetPlayerInfo(modGuid, netId, out _, out _, out Transform avatar) &&
                avatar != null &&
                avatar.gameObject.activeInHierarchy)
            {
                Vector3 rp = CoopModBridge.ToRealPos(avatar.position);
                realPos = new Pos3D(rp.x, rp.y, rp.z);
                return realPos.IsFiniteXZ;
            }

            return false;
        }

        public static void GetRemotePeerNetIds(uint selfNetId, List<uint> dest)
        {
            dest.Clear();
            if (UsingOfficialBridgeV2)
            {
                uint[] peers = _boundBridge.GetSessionPeerNetIds();
                if (peers != null)
                {
                    for (int i = 0; i < peers.Length; i++)
                    {
                        uint nid = peers[i];
                        if (nid != 0u && nid != selfNetId)
                            dest.Add(nid);
                    }
                }
                return;
            }
            EnsureResolved();
            object coop = GetCoopInstance();
            if (coop == null || _pNet == null || _pNetRosterRaw == null)
                return;
            try
            {
                object net = _pNet.GetValue(coop, null);
                if (net == null) return;
                Array roster = _pNetRosterRaw.GetValue(net, null) as Array;
                if (roster == null) return;
                for (int i = 0; i < roster.Length; i++)
                {
                    object entry = roster.GetValue(i);
                    if (entry == null || _fMemberNetId == null) continue;
                    object rawId = _fMemberNetId.GetValue(entry);
                    if (rawId is uint nid && nid != 0u && nid != selfNetId)
                        dest.Add(nid);
                }
            }
            catch { }
        }

        public static string ResolveMemberNameFallback(uint netId)
        {
            EnsureResolved();
            object coop = GetCoopInstance();
            if (coop == null || _pNet == null || _pNetRosterRaw == null || _fMemberNetId == null || _fMemberName == null)
                return "";
            try
            {
                object net = _pNet.GetValue(coop, null);
                if (net == null) return "";
                Array roster = _pNetRosterRaw.GetValue(net, null) as Array;
                if (roster == null) return "";
                for (int i = 0; i < roster.Length; i++)
                {
                    object entry = roster.GetValue(i);
                    if (entry == null) continue;
                    if (_fMemberNetId.GetValue(entry) is uint nid && nid == netId)
                    {
                        string name = _fMemberName.GetValue(entry) as string;
                        if (!string.IsNullOrWhiteSpace(name))
                            return name;
                    }
                }
            }
            catch { }
            return "";
        }

        public static void ShowToast(string text, float durationSec)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                if (NotificationUi.instance != null)
                {
                    NotificationUi.instance.ShowNotification(text, durationSec);
                    return;
                }
            }
            catch { }

            if (UsingOfficialBridgeV2)
            {
                _boundBridge.ShowToast(text, durationSec);
                return;
            }

            EnsureResolved();
            object coop = GetCoopInstance();
            if (coop != null && _mShowToast != null)
            {
                try { _mShowToast.Invoke(coop, new object[] { text, durationSec }); }
                catch { }
            }
        }

        private static object GetCoopInstance()
        {
            if (_pCoopInstance == null) return null;
            try { return _pCoopInstance.GetValue(null, null); }
            catch { return null; }
        }

        private static object ResolveHandle(string modGuid)
        {
            EnsureResolved();
            if (_mTryGetModHandle == null || string.IsNullOrEmpty(modGuid))
                return null;
            if (_cachedHandle != null && string.Equals(_cachedHandleGuid, modGuid, StringComparison.Ordinal))
                return _cachedHandle;

            try
            {
                object[] args = new object[] { modGuid, null };
                if ((bool)_mTryGetModHandle.Invoke(null, args) && args[1] != null)
                {
                    object handle = args[1];
                    if (_mHandleIsPeerCompatible == null)
                    {
                        Type hType = handle.GetType();
                        _mHandleIsPeerCompatible = hType.GetMethod("IsPeerCompatible", new[] { typeof(uint) });
                        _pHandleEntities = hType.GetProperty("Entities");
                        _pHandleAuthority = hType.GetProperty("Authority");
                        if (_pHandleAuthority != null)
                        {
                            _pAuthorityIsWorldAuthority = _pHandleAuthority.PropertyType.GetProperty("IsWorldAuthority");
                            _pAuthorityLocalNetId = _pHandleAuthority.PropertyType.GetProperty("LocalNetId");
                        }
                        if (_pHandleEntities != null)
                        {
                            _mEntitiesTryGetPlayer = _pHandleEntities.PropertyType.GetMethod("TryGetPlayer");
                            if (_mEntitiesTryGetPlayer != null)
                            {
                                ParameterInfo[] parms = _mEntitiesTryGetPlayer.GetParameters();
                                if (parms.Length == 2)
                                {
                                    Type pInfoType = parms[1].ParameterType.GetElementType();
                                    if (pInfoType != null)
                                    {
                                        _fPlayerInfoName = pInfoType.GetField("PlayerName");
                                        _fPlayerInfoId = pInfoType.GetField("PlayerId");
                                        _fPlayerInfoAvatarRoot = pInfoType.GetField("AvatarRoot");
                                    }
                                }
                            }
                        }
                    }
                    _cachedHandleGuid = modGuid;
                    _cachedHandle = handle;
                    return handle;
                }
            }
            catch { }
            return null;
        }

        private static void EnsureResolved()
        {
            if (_resolved) return;
            _resolved = true;

            try
            {
                Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < asms.Length; i++)
                {
                    if (string.Equals(asms[i].GetName().Name, "SailwindCoop", StringComparison.Ordinal))
                    {
                        _coopAsm = asms[i];
                        break;
                    }
                }
                if (_coopAsm == null) return;

                _tCoopModApi = _coopAsm.GetType("SailwindCoop.ModApi.CoopModApi", throwOnError: false);
                if (_tCoopModApi != null)
                    _mTryGetModHandle = _tCoopModApi.GetMethod("TryGetModHandle", BindingFlags.Public | BindingFlags.Static);

                const BindingFlags allInst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                const BindingFlags allStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

                _tCoopBehaviour = _coopAsm.GetType("SailwindCoop.Runtime.CoopBehaviour", throwOnError: false);
                if (_tCoopBehaviour != null)
                {
                    _pCoopInstance = _tCoopBehaviour.GetProperty("Instance", allStatic);
                    _pPlayingCoop = _tCoopBehaviour.GetProperty("PlayingCoop", allInst);
                    _pWorldGameplayPaused = _tCoopBehaviour.GetProperty("WorldGameplayPaused", allInst);
                    _pModalOverlayOpen = _tCoopBehaviour.GetProperty("ModalOverlayOpen", allInst);
                    _pMenuTypingText = _tCoopBehaviour.GetProperty("MenuTypingText", allInst);
                    _pAvatarTypingText = _tCoopBehaviour.GetProperty("AvatarTypingText", allInst);
                    _pDebugTypingText = _tCoopBehaviour.GetProperty("DebugTypingText", allInst);
                    _pGameMenu = _tCoopBehaviour.GetProperty("GameMenu", allInst);
                    _pPlayers = _tCoopBehaviour.GetProperty("Players", allInst);
                    _pNet = _tCoopBehaviour.GetProperty("Net", allInst);
                    _fMoneyHand = _tCoopBehaviour.GetField("_moneyHand", allInst);
                    _mShowToast = _tCoopBehaviour.GetMethod("ShowToast", allInst);

                    if (_fMoneyHand != null)
                        _fMoneyHandOffering = _fMoneyHand.FieldType.GetField("_offering", allInst);

                    if (_pGameMenu != null)
                    {
                        _pGameMenuTyping = _pGameMenu.PropertyType.GetProperty("Typing", allInst);
                        _pGameMenuWorldOpen = _pGameMenu.PropertyType.GetProperty("WorldMenuOpen", allInst);
                    }
                    if (_pPlayers != null)
                    {
                        Type pt = _pPlayers.PropertyType;
                        _pPlayersLocalBoat = pt.GetProperty("LocalBoat", allInst);
                        _mResolveLocalPlayerBodyNow = pt.GetMethod("ResolveLocalPlayerBodyNow", allInst);
                        _mPickRenderCamera = pt.GetMethod("PickRenderCamera", allInst);
                        _mTryGetRemoteVoiceRealPos = pt.GetMethod("TryGetRemoteVoiceRealPos", allInst);
                    }
                    if (_pNet != null)
                    {
                        _pNetRosterRaw = _pNet.PropertyType.GetProperty("RosterRaw", allInst);
                    }
                }

                Type tMember = _coopAsm.GetType("SailwindCoop.Net.SessionMemberInfo", throwOnError: false);
                if (tMember != null)
                {
                    _fMemberNetId = tMember.GetField("NetId", allInst);
                    _fMemberName = tMember.GetField("Name", allInst);
                }

                _tCoopKeybinds = _coopAsm.GetType("SailwindCoop.Runtime.CoopKeybinds", throwOnError: false);
                if (_tCoopKeybinds != null)
                    _pSuppressGameplayInput = _tCoopKeybinds.GetProperty("SuppressGameplayInput", allStatic);
            }
            catch { }
        }
    }
}
