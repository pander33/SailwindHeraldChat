using System;
using System.Collections.Generic;
using BepInEx.Logging;
using SailwindCoop.ModBridge;
using SailwindHeraldChat.Core;
using SailwindHeraldChat.ModBridge;
using UnityEngine;

namespace SailwindHeraldChat.Client
{
    internal enum HeraldTransportMode : byte
    {
        Solo = 0,
        DedicatedServerPlugin = 1,
        LegacyP2PHost = 2,
        LegacyP2PGuest = 3,
        PeerMeshFallback = 4,
    }

    /// <summary>
    /// Diegetic Herald chat client coordinator managing scroll interactions, 3D parchment views,
    /// unread wax seals, input/compose lifecycle, and automatic 3-topology networking over CoopModBridge.
    /// </summary>
    internal sealed class HeraldChatController
    {
        private const float ProximityPollSeconds = 0.25f;
        private const float BadgePollSeconds = 0.50f;
        private const float HistoryRetrySeconds = 2.0f;
        private const int MaxHistoryRetries = 3;
        private const float SoundAlertCooldownSec = 2.0f;
        private const float DeskMaxDistanceSq = 3.2f * 3.2f;
        private const float InkNearbyRadiusSq = 8.0f * 8.0f;
        private const float TotemNearbyRadiusSq = 12.0f * 12.0f;
        private const ushort NearbyAudioRadiusMeters = 18;

        public static HeraldChatController Active { get; private set; }
        public static volatile bool IsComposingFast;
        public static volatile bool SuppressInventoryTabFast;

        private readonly CoopModBridge _bridge;
        private readonly ManualLogSource _log;
        private readonly HeraldChatModel _model = new HeraldChatModel();
        private readonly HashSet<int> _heraldScrollIds = new HashSet<int>();
        private readonly Dictionary<int, HeraldScrollSurface> _surfaces = new Dictionary<int, HeraldScrollSurface>();
        private readonly Dictionary<int, GameObject> _unreadBadges = new Dictionary<int, GameObject>();
        private readonly List<ShipItem> _itemScratch = new List<ShipItem>(32);
        private readonly List<int> _deadIdsScratch = new List<int>(16);
        private readonly List<uint> _peerIdsScratch = new List<uint>(16);
        private readonly Dictionary<ulong, Pos3D> _peerMeshSenderPos = new Dictionary<ulong, Pos3D>();
        private readonly HashSet<uint> _mergedMeshHistorySenders = new HashSet<uint>();

        private ShipItemScroll _heldScroll;
        private ShipItemScroll _deskScroll;
        private bool _hasInkNearby;
        private bool _hasTotemNearby;
        private uint _nearbyInkItemId;
        private uint _nearbyTotemItemId;
        private float _nextProximityAt;
        private float _nextBadgeAt;
        private float _lastAlertSoundAt = -99f;
        private float _lastParchmentBroadcastAt = -99f;
        private bool _heraldHintShown;
        private uint _clientNonce;
        private int _composeStartFrame = -1;
        private int _escapeConsumedFrame = -1;
        private bool _wheelHandledThisFrame;
        private GoPointer _cachedPointer;

        private bool _sessionActive;
        private byte _topology;
        private uint _localNetId;
        private bool _isWorldAuthority;
        private HeraldTransportMode _transportMode = HeraldTransportMode.Solo;
        private HeraldChatEngine _p2pHostEngine;
        private float _nextHistoryRetryAt;
        private int _historyRetriesRemaining;
        private float _reconcilePendingSince = -1f;
        private float _peerMeshHistoryWindowUntil;

        public Func<bool> EnableSoundAlerts = () => true;
        public Func<bool> EnableToastHints = () => true;
        public Func<bool> AllowSoloScrollNotes = () => true;

        public HeraldChatModel Model => _model;
        public HeraldTransportMode TransportMode => _transportMode;
        public bool IsComposing => _model.IsComposing;
        public bool ConsumedEscapeThisFrame => _escapeConsumedFrame == Time.frameCount;

        public static bool IsEscapeConsumedThisFrame()
            => Active != null && Active.ConsumedEscapeThisFrame;

        public HeraldChatController(CoopModBridge bridge, ManualLogSource log)
        {
            _bridge = bridge;
            _log = log;
            Active = this;
            CoopRuntimeInterop.BindBridge(_bridge);

            if (_bridge != null)
            {
                _bridge.SessionStarted += OnSessionStarted;
                _bridge.SessionEnded += OnSessionEnded;

                _bridge.RegisterPacketHandler(HeraldProtocol.MsgChatSend, reliable: true, OnPacketReceived);
                _bridge.RegisterPacketHandler(HeraldProtocol.MsgChatDeliver, reliable: true, OnPacketReceived);
                _bridge.RegisterPacketHandler(HeraldProtocol.MsgChatHistory, reliable: true, OnPacketReceived);
                _bridge.RegisterPacketHandler(HeraldProtocol.MsgHistoryRequest, reliable: true, OnPacketReceived);
                _bridge.RegisterPacketHandler(HeraldProtocol.MsgPeerRelay, reliable: true, OnPacketReceived);
                _bridge.RegisterPacketHandler(HeraldProtocol.MsgSoundCue, reliable: false, OnPacketReceived);
            }
        }

        public bool IsReadingHeraldActive
        {
            get
            {
                ShipItemScroll active = ResolveActiveHeraldScroll();
                return active != null && _heraldScrollIds.Contains(active.GetInstanceID());
            }
        }

        public bool IsHeraldScroll(ShipItemScroll scroll)
            => scroll != null && _heraldScrollIds.Contains(scroll.GetInstanceID());

        public bool CanUseHeraldInCurrentMode()
        {
            if (!GameState.playing || GameState.currentlyLoading)
                return false;
            if (_sessionActive)
                return CoopRuntimeInterop.IsCoopPlayingReady();
            if (CoopModBridge.IsInSession)
                return CoopRuntimeInterop.IsCoopPlayingReady();
            return AllowSoloScrollNotes == null || AllowSoloScrollNotes();
        }

        public bool CanAllowInkClickOnScroll()
        {
            if (!CanUseHeraldInCurrentMode())
                return false;
            return _model.ChatEnabled || _model.EntryCount > 0;
        }

        public void OnScrollPickup(ShipItemScroll scroll)
        {
            if (scroll == null || !scroll.sold || scroll.held == null) return;
            if (_deskScroll != null && _deskScroll != scroll)
            {
                CancelComposeInternal();
                CloseDeskScroll();
            }
            _heldScroll = scroll;
            if (_deskScroll == scroll)
                _deskScroll = null;

            if (!CanUseHeraldInCurrentMode()) return;

            if (IsHeraldScroll(scroll))
            {
                _model.MarkAllRead();
                _model.SnapToLatest();
                RefreshBadges(Time.unscaledTime);
                RenderActiveSurface();
            }
            else if (_sessionActive && !_heraldHintShown && _model.ChatEnabled)
            {
                _heraldHintShown = true;
                if (EnableToastHints == null || EnableToastHints())
                    CoopRuntimeInterop.ShowToast("Right-click scroll for Herald chat", 3.5f);
            }
        }

        public void OnScrollDrop(ShipItemScroll scroll)
        {
            if (scroll == null) return;
            if (_heldScroll == scroll)
            {
                CancelComposeInternal();
                _heldScroll = null;
            }
            if (_deskScroll == scroll)
            {
                CancelComposeInternal();
                _deskScroll = null;
            }
            if (_surfaces.TryGetValue(scroll.GetInstanceID(), out HeraldScrollSurface surface))
                surface.Hide(restoreManualPageIfHeld: false);
            RefreshBadges(Time.unscaledTime);
        }

        public bool TryHandleScrollAltActivate(ShipItemScroll scroll)
        {
            if (scroll == null || !scroll.sold || !CanUseHeraldInCurrentMode())
                return false;

            int id = scroll.GetInstanceID();
            bool isDeskClose = scroll.held == null && _deskScroll == scroll && _heraldScrollIds.Contains(id);
            if (scroll.held == null && !isDeskClose)
                return false;

            if (!IsHeraldScroll(scroll) && !_model.ChatEnabled && _model.EntryCount == 0)
                return false;

            if (isDeskClose || _heraldScrollIds.Contains(id))
            {
                _heraldScrollIds.Remove(id);
                if (ActiveComposeScroll() == scroll)
                    CancelComposeInternal();
                if (_deskScroll == scroll)
                    _deskScroll = null;
                if (_surfaces.TryGetValue(id, out HeraldScrollSurface surface))
                    surface.Hide(restoreManualPageIfHeld: scroll.held != null);
                PlayParchmentLocalAndRemote();
                RefreshBadges(Time.unscaledTime);
                return true;
            }

            if (_deskScroll != null && _deskScroll != scroll)
                CloseDeskScroll();

            _heldScroll = scroll;
            _heraldScrollIds.Add(id);
            _model.MarkAllRead();
            _model.SnapToLatest();
            ProbeNearbyItems();
            RenderActiveSurface();
            RefreshBadges(Time.unscaledTime);
            PlayParchmentLocalAndRemote();
            return true;
        }

        public bool TryHandleInkClickOnScroll(ShipItemScroll scroll, ShipItemInkSet ink)
        {
            if (scroll == null || ink == null || !scroll.sold || !ink.sold || !CanUseHeraldInCurrentMode())
                return false;
            if (!CanStartComposing())
                return false;
            if (!_model.ChatEnabled && _model.EntryCount == 0)
                return false;

            if (_heldScroll != null && _heldScroll != scroll)
                CancelComposeInternal();

            if (_deskScroll != null && _deskScroll != scroll)
                CloseDeskScroll();

            int id = scroll.GetInstanceID();
            _heraldScrollIds.Add(id);
            if (scroll.held == null)
                _deskScroll = scroll;
            else
                _heldScroll = scroll;

            _model.MarkAllRead();
            _model.SnapToLatest();
            ProbeNearbyItems(preferredInk: ink);
            if (_model.ChatEnabled)
                BeginComposeInternal();
            else
                _model.SetNotice("Herald disabled by server.", Time.unscaledTime, 4f);
            RenderActiveSurface();
            RefreshBadges(Time.unscaledTime);
            PlayParchmentLocalAndRemote();
            return true;
        }

        public bool TryHandleScrollWheel(ShipItemScroll scroll, float input)
        {
            if (scroll == null || !scroll.sold || !CanUseHeraldInCurrentMode())
                return false;
            if (!IsHeraldScroll(scroll))
                return false;
            if (scroll != _heldScroll && scroll != _deskScroll)
                return false;
            if (!IsGameplayUiClearForScrollInput())
                return false;

            _wheelHandledThisFrame = true;
            HeraldScrollSurface surface = GetOrCreateSurface(scroll);
            if (surface != null)
                surface.EnsureCalibrated();
            int cols = surface != null ? surface.MaxCols : 32;
            int lines = surface != null ? surface.MaxLines : 9;

            if (input > 0.001f)
            {
                if (_model.ScrollPages(+1, cols, lines))
                {
                    PlayParchmentLocalAndRemote();
                    if (surface != null) surface.BounceArrow(up: true);
                    RenderActiveSurface();
                }
            }
            else if (input < -0.001f)
            {
                if (_model.ScrollPages(-1, cols, lines))
                {
                    PlayParchmentLocalAndRemote();
                    if (surface != null) surface.BounceArrow(up: false);
                    RenderActiveSurface();
                }
            }

            return true;
        }

        public void Tick()
        {
            _wheelHandledThisFrame = false;
            IsComposingFast = _model.IsComposing;

            ReconcileSessionState();

            if (!CanUseHeraldInCurrentMode())
            {
                SuppressInventoryTabFast = false;
                if (_model.IsComposing) CancelComposeInternal();
                if (_heldScroll != null || _deskScroll != null)
                {
                    HideAllSurfaces();
                    _heldScroll = null;
                    _deskScroll = null;
                }
                if (_unreadBadges.Count > 0) DestroyAllBadges();
                return;
            }

            float now = Time.unscaledTime;
            if (_sessionActive && _historyRetriesRemaining > 0 && !_model.HasHistory && now >= _nextHistoryRetryAt)
            {
                if (_transportMode == HeraldTransportMode.DedicatedServerPlugin &&
                    !CoopRuntimeInterop.IsPeerCompatible(HeraldProtocol.ModGuid, 1u))
                {
                    _transportMode = HeraldTransportMode.PeerMeshFallback;
                }
                else if (_transportMode == HeraldTransportMode.PeerMeshFallback &&
                         _topology == CoopModBridge.TopologyDedicated &&
                         CoopRuntimeInterop.IsPeerCompatible(HeraldProtocol.ModGuid, 1u))
                {
                    _transportMode = HeraldTransportMode.DedicatedServerPlugin;
                }
                SendHistoryRequest();
                _historyRetriesRemaining--;
                _nextHistoryRetryAt = now + HistoryRetrySeconds;
            }

            if (_heldScroll != null && _heldScroll.held == null)
            {
                if (_surfaces.TryGetValue(_heldScroll.GetInstanceID(), out HeraldScrollSurface hs))
                    hs.Hide(restoreManualPageIfHeld: false);
                if (_model.IsComposing && _deskScroll == null)
                    CancelComposeInternal();
                _heldScroll = null;
            }

            if (_deskScroll != null)
            {
                Transform obs = CoopRuntimeInterop.ResolveLocalObserverTransform(_bridge);
                bool validDesk = _deskScroll.sold && _deskScroll.held == null &&
                                 _heraldScrollIds.Contains(_deskScroll.GetInstanceID()) &&
                                 obs != null && (_deskScroll.transform.position - obs.position).sqrMagnitude <= DeskMaxDistanceSq;
                if (!validDesk)
                    CloseDeskScroll();
            }

            ShipItemScroll active = ResolveActiveHeraldScroll();
            bool readingHerald = active != null && _heraldScrollIds.Contains(active.GetInstanceID());

            if (_model.IsComposing && (!readingHerald || !CanContinueComposing()))
                CancelComposeInternal();

            if (readingHerald && now >= _nextProximityAt)
            {
                _nextProximityAt = now + ProximityPollSeconds;
                ProbeNearbyItems();
            }

            if (_model.IsComposing)
            {
                ReadComposeInput();
            }
            else if (readingHerald && CanStartComposing())
            {
                if (_model.AllowCrewChannel && Input.GetKeyDown(KeyCode.Tab))
                {
                    bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                    if (shift) _model.ToggleViewFilter();
                    else _model.CycleChannel(_hasTotemNearby);
                }
                else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
                {
                    ProbeNearbyItems();
                    if (!_model.ChatEnabled)
                    {
                        _model.SetNotice("Herald disabled by server.", now, 4f);
                    }
                    else if (_model.RequireInkSet && !_hasInkNearby)
                    {
                        _model.SetNotice("Need Ink Set nearby to write.", now, 4f);
                    }
                    else
                    {
                        BeginComposeInternal();
                    }
                }
            }

            if (readingHerald && active == _deskScroll && _heldScroll == null && !_wheelHandledThisFrame &&
                IsGameplayUiClearForScrollInput() &&
                !IsLocalPointerHoldingItem())
            {
                float wheel = Input.GetAxis("Mouse ScrollWheel");
                if (Mathf.Abs(wheel) > 0.001f)
                    TryHandleScrollWheel(_deskScroll, wheel);
            }

            if (readingHerald)
            {
                _model.MarkAllRead();
                RenderActiveSurface();
            }

            if (now >= _nextBadgeAt)
            {
                _nextBadgeAt = now + BadgePollSeconds;
                RefreshBadges(now);
            }

            IsComposingFast = _model.IsComposing;
            SuppressInventoryTabFast = readingHerald && _model.AllowCrewChannel && CanStartComposing();
            CoopRuntimeInterop.UpdateInputCapture(_model.IsComposing, consumedEscapeThisFrame: ConsumedEscapeThisFrame);
        }

        public void Clear()
        {
            CancelComposeInternal();
            _heraldScrollIds.Clear();
            HideAllSurfaces();
            DestroyAllSurfaces();
            DestroyAllBadges();
            HeraldItemTracker.Clear();
            CoopRuntimeInterop.ResetSessionCache();
            _heldScroll = null;
            _deskScroll = null;
            _hasInkNearby = false;
            _hasTotemNearby = false;
            _nearbyInkItemId = 0u;
            _nearbyTotemItemId = 0u;
            _heraldHintShown = false;
            _p2pHostEngine = null;
            _cachedPointer = null;
            _wheelHandledThisFrame = false;
            _sessionActive = false;
            _topology = CoopModBridge.TopologyOffline;
            _localNetId = 0u;
            _isWorldAuthority = false;
            _transportMode = HeraldTransportMode.Solo;
            _historyRetriesRemaining = 0;
            _reconcilePendingSince = -1f;
            _peerMeshHistoryWindowUntil = 0f;
            _peerMeshSenderPos.Clear();
            _mergedMeshHistorySenders.Clear();
            _model.Reset();
            IsComposingFast = false;
            SuppressInventoryTabFast = false;
        }

        public void Dispose()
        {
            if (_bridge != null)
            {
                _bridge.SessionStarted -= OnSessionStarted;
                _bridge.SessionEnded -= OnSessionEnded;
            }
            Clear();
            CoopRuntimeInterop.BindBridge(null);
            HeraldScrollAssets.DisposeStatic();
            if (ReferenceEquals(Active, this))
                Active = null;
        }

        private void ReconcileSessionState()
        {
            bool inSession = CoopModBridge.IsInSession;
            if (_sessionActive && !inSession)
            {
                _reconcilePendingSince = -1f;
                OnSessionEnded("Session inactive");
            }
            else if (!_sessionActive && inSession)
            {
                if (!CoopRuntimeInterop.IsCoopPlayingReady())
                {
                    _reconcilePendingSince = -1f;
                    return;
                }
                float now = Time.unscaledTime;
                if (_reconcilePendingSince < 0f)
                {
                    _reconcilePendingSince = now;
                    return;
                }
                // Wait briefly for SailwindCoop's asynchronous ModStateBaseline SessionStarted event before falling back.
                if (now - _reconcilePendingSince < 1.5f)
                    return;

                _reconcilePendingSince = -1f;
                byte topo = CoopModBridge.Topology;
                uint localId = CoopRuntimeInterop.GetLocalNetId(HeraldProtocol.ModGuid);
                bool isAuth = CoopRuntimeInterop.IsWorldAuthority(HeraldProtocol.ModGuid);
                OnSessionStarted(topo, localId, Guid.Empty, isAuth, isAuth);
            }
            else
            {
                _reconcilePendingSince = -1f;
                if (_sessionActive && _localNetId == 0u)
                {
                    uint localId = CoopRuntimeInterop.GetLocalNetId(HeraldProtocol.ModGuid);
                    if (localId != 0u) _localNetId = localId;
                }
            }
        }

        private void OnSessionStarted(byte topology, uint localNetId, Guid localPlayerId, bool isBubbleLeader, bool isWorldAuthority)
        {
            _ = localPlayerId;
            _ = isBubbleLeader;
            _reconcilePendingSince = -1f;

            if (_sessionActive && _topology == topology && (_localNetId == 0u || _localNetId == localNetId))
            {
                if (localNetId != 0u) _localNetId = localNetId;
                _isWorldAuthority = isWorldAuthority;
                return;
            }

            Clear();

            _sessionActive = topology != CoopModBridge.TopologyOffline;
            _topology = topology;
            _localNetId = localNetId;
            _isWorldAuthority = isWorldAuthority;

            if (topology == CoopModBridge.TopologyDedicated)
            {
                bool serverPluginReady = CoopRuntimeInterop.IsPeerCompatible(HeraldProtocol.ModGuid, 1u);
                _transportMode = serverPluginReady
                    ? HeraldTransportMode.DedicatedServerPlugin
                    : HeraldTransportMode.PeerMeshFallback;
                if (!serverPluginReady)
                    _model.ConfigureLocalFallback(true, ChatPolicyFlags.ShowSenderRegion);
                ScheduleHistoryRequests();
            }
            else if (topology == CoopModBridge.TopologyLegacyP2P)
            {
                if (isWorldAuthority || localNetId == 1u)
                {
                    _transportMode = HeraldTransportMode.LegacyP2PHost;
                    EnsureP2PEngine();
                    _model.ApplyHistory(
                        true,
                        (byte)_p2pHostEngine.GetPolicyFlags(),
                        0UL,
                        ChatEntryDto.DefaultMaxTextChars,
                        Array.Empty<ChatEntryDto>(),
                        currentlyReadingHerald: false);
                }
                else
                {
                    _transportMode = HeraldTransportMode.LegacyP2PGuest;
                    ScheduleHistoryRequests();
                }
            }
            else if (topology == CoopModBridge.TopologyEmbeddedBubble)
            {
                _transportMode = HeraldTransportMode.PeerMeshFallback;
                _model.ConfigureLocalFallback(true, ChatPolicyFlags.ShowSenderRegion);
                if (isWorldAuthority)
                {
                    _model.ApplyHistory(
                        true,
                        (byte)ChatPolicyFlags.ShowSenderRegion,
                        0UL,
                        ChatEntryDto.DefaultMaxTextChars,
                        Array.Empty<ChatEntryDto>(),
                        currentlyReadingHerald: false);
                }
                else
                {
                    ScheduleHistoryRequests();
                }
            }
            else
            {
                _sessionActive = false;
                _transportMode = HeraldTransportMode.Solo;
            }

            _log?.LogInfo("[HeraldChat] Session ready: mode=" + _transportMode + " netId=" + localNetId + " auth=" + isWorldAuthority);
        }

        private void OnSessionEnded(string reason)
        {
            _ = reason;
            Clear();
        }

        private void ScheduleHistoryRequests()
        {
            _historyRetriesRemaining = MaxHistoryRetries;
            _nextHistoryRetryAt = Time.unscaledTime;
            _mergedMeshHistorySenders.Clear();
            _peerMeshHistoryWindowUntil = Time.unscaledTime + 8.0f;
        }

        private void SendHistoryRequest()
        {
            if (_bridge == null || !_sessionActive) return;
            _peerMeshHistoryWindowUntil = Math.Max(_peerMeshHistoryWindowUntil, Time.unscaledTime + 8.0f);

            bool hasPos = TryResolveLocalObserverRealPos(out Pos3D viewerPos);
            byte[] payload = HeraldProtocol.EncodeHistoryRequest(new HistoryRequestMsg
            {
                LastKnownMessageId = _model.LatestMessageId,
                HasViewerPos = hasPos,
                ViewerPos = viewerPos,
            });

            if (_transportMode == HeraldTransportMode.DedicatedServerPlugin)
                _bridge.SendPacket(CoopModBridge.RouteToWorldServer, HeraldProtocol.MsgHistoryRequest, payload, reliable: true);
            else if (_transportMode == HeraldTransportMode.LegacyP2PGuest)
                _bridge.SendPacket(CoopModBridge.RouteToSpecificPlayer, HeraldProtocol.MsgHistoryRequest, payload, targetNetId: 1u, reliable: true);
            else if (_transportMode == HeraldTransportMode.PeerMeshFallback)
                _bridge.SendPacket(CoopModBridge.RouteToAllSessionPeers, HeraldProtocol.MsgHistoryRequest, payload, reliable: true);
        }

        private void OnPacketReceived(uint senderNetId, ushort messageId, bool reliable, byte[] payload)
        {
            _ = reliable;
            if (payload == null) return;

            try
            {
                switch (messageId)
                {
                    case HeraldProtocol.MsgChatHistory:
                        HandleHistoryPacket(senderNetId, payload);
                        break;
                    case HeraldProtocol.MsgChatDeliver:
                        HandleDeliverPacket(senderNetId, payload);
                        break;
                    case HeraldProtocol.MsgChatSend:
                        HandleSendPacket(senderNetId, payload);
                        break;
                    case HeraldProtocol.MsgHistoryRequest:
                        HandleHistoryRequestPacket(senderNetId, payload);
                        break;
                    case HeraldProtocol.MsgPeerRelay:
                        HandlePeerRelayPacket(senderNetId, payload);
                        break;
                    case HeraldProtocol.MsgSoundCue:
                        HandleSoundCuePacket(senderNetId, payload);
                        break;
                }
            }
            catch (Exception e)
            {
                _log?.LogWarning("[HeraldChat] Ignored malformed packet msg#" + messageId + " from #" + senderNetId + ": " + e.Message);
            }
        }

        private void HandleHistoryPacket(uint senderNetId, byte[] payload)
        {
            ChatHistoryMsg hist = HeraldProtocol.DecodeChatHistory(payload);
            bool fromAuthority = senderNetId == 0u || senderNetId == 1u;

            if (fromAuthority)
            {
                if (_topology == CoopModBridge.TopologyDedicated && _transportMode == HeraldTransportMode.PeerMeshFallback)
                    _transportMode = HeraldTransportMode.DedicatedServerPlugin;

                _model.ApplyHistory(
                    hist.ChatEnabled,
                    hist.PolicyFlags,
                    hist.LatestMessageId,
                    hist.MaxMessageChars,
                    hist.Entries,
                    IsReadingHeraldActive);
            }
            else if (_transportMode == HeraldTransportMode.PeerMeshFallback)
            {
                if (Time.unscaledTime > _peerMeshHistoryWindowUntil && _model.HasHistory)
                    return;
                if (!_mergedMeshHistorySenders.Add(senderNetId))
                    return;

                bool hasLocalPos = TryResolveLocalObserverRealPos(out Pos3D localPos);
                var filtered = new List<ChatEntryDto>(hist.Entries.Length);
                for (int i = 0; i < hist.Entries.Length; i++)
                {
                    ChatEntryDto e = hist.Entries[i];
                    if (e.MessageId == 0UL || e.Channel == (byte)ChatChannel.Crew || e.Channel == (byte)ChatChannel.System)
                        continue;

                    e.SenderName = HeraldChatEngine.SanitizeSenderName(e.SenderName);
                    e.Text = HeraldChatEngine.SanitizeText(e.Text, _model.MaxComposeChars);
                    if (string.IsNullOrEmpty(e.Text))
                        continue;

                    if (e.Channel == (byte)ChatChannel.Region)
                    {
                        if (!hasLocalPos) continue;
                        if (!HeraldChatEngine.IsRegionMessageVisibleTo(
                                Pos3D.Zero, false, (ChatRegionKind)e.SenderRegion, localPos))
                        {
                            continue;
                        }
                    }
                    filtered.Add(e);
                }
                _model.MergePeerMeshHistory(filtered.ToArray(), IsReadingHeraldActive);
            }
            else
            {
                return;
            }

            _historyRetriesRemaining = 0;
            if (IsReadingHeraldActive)
                RenderActiveSurface();
            RefreshBadges(Time.unscaledTime);
        }

        private void HandleDeliverPacket(uint senderNetId, byte[] payload)
        {
            if (senderNetId != 0u && senderNetId != 1u)
                return;

            if (_topology == CoopModBridge.TopologyDedicated && _transportMode == HeraldTransportMode.PeerMeshFallback)
                _transportMode = HeraldTransportMode.DedicatedServerPlugin;

            ChatDeliverMsg deliver = HeraldProtocol.DecodeChatDeliver(payload);
            if (!deliver.IsNotice && deliver.Entry.MessageId == 0UL)
                return;
            ApplyIncomingClientMessage(deliver);
        }

        private void HandleSendPacket(uint senderNetId, byte[] payload)
        {
            if (_transportMode != HeraldTransportMode.LegacyP2PHost || senderNetId == 0u)
                return;
            ChatSendMsg req = HeraldProtocol.DecodeChatSend(payload);
            HandleP2PHostSubmit(req, senderNetId);
        }

        private void HandleHistoryRequestPacket(uint senderNetId, byte[] payload)
        {
            if (_bridge == null || senderNetId == 0u || senderNetId == _localNetId)
                return;

            HistoryRequestMsg req = HeraldProtocol.DecodeHistoryRequest(payload);
            bool hasViewerPos = CoopRuntimeInterop.TryGetPeerRealPos(HeraldProtocol.ModGuid, senderNetId, out Pos3D viewerPos);
            if (!hasViewerPos && req.HasViewerPos && req.ViewerPos.IsFiniteXZ)
            {
                viewerPos = req.ViewerPos;
                hasViewerPos = true;
            }

            if (_transportMode == HeraldTransportMode.LegacyP2PHost)
            {
                EnsureP2PEngine();
                ChatHistoryMsg hist = _p2pHostEngine.BuildHistoryForViewer(Guid.Empty, viewerPos, hasViewerPos, ChatHistoryMsg.MaxEntries);
                byte[] histBytes = HeraldProtocol.EncodeChatHistory(hist);
                _bridge.SendPacket(CoopModBridge.RouteToSpecificPlayer, HeraldProtocol.MsgChatHistory, histBytes, targetNetId: senderNetId, reliable: true);
                return;
            }

            if (_transportMode == HeraldTransportMode.PeerMeshFallback &&
                (_isWorldAuthority || (_topology == CoopModBridge.TopologyDedicated && _model.EntryCount > 0)))
            {
                ChatEntryDto[] snapshot = _model.SnapshotEntries(ChatHistoryMsg.MaxEntries);
                var visible = new List<ChatEntryDto>(snapshot.Length);
                for (int i = 0; i < snapshot.Length; i++)
                {
                    ChatEntryDto e = snapshot[i];
                    if (e.Channel == (byte)ChatChannel.Crew || e.Channel == (byte)ChatChannel.System)
                        continue;
                    if (e.Channel == (byte)ChatChannel.Region)
                    {
                        if (!hasViewerPos) continue;
                        bool hasSenderPos = _peerMeshSenderPos.TryGetValue(e.MessageId, out Pos3D senderPos) && senderPos.IsFiniteXZ;
                        if (!HeraldChatEngine.IsRegionMessageVisibleTo(
                                senderPos, hasSenderPos, (ChatRegionKind)e.SenderRegion, viewerPos))
                        {
                            continue;
                        }
                    }
                    visible.Add(e);
                }

                var hist = new ChatHistoryMsg
                {
                    ChatEnabled = _model.ChatEnabled,
                    PolicyFlags = (byte)_model.PolicyFlags,
                    LatestMessageId = _model.LatestMessageId,
                    MaxMessageChars = (ushort)_model.MaxComposeChars,
                    Entries = visible.ToArray(),
                };
                byte[] histBytes = HeraldProtocol.EncodeChatHistory(hist);
                _bridge.SendPacket(CoopModBridge.RouteToSpecificPlayer, HeraldProtocol.MsgChatHistory, histBytes, targetNetId: senderNetId, reliable: true);
            }
        }

        private void HandlePeerRelayPacket(uint senderNetId, byte[] payload)
        {
            if (_transportMode != HeraldTransportMode.PeerMeshFallback || senderNetId == 0u || senderNetId == _localNetId)
                return;

            PeerRelayMsg relay = HeraldProtocol.DecodePeerRelay(payload);
            if (relay.EventId == Guid.Empty || relay.Entry.MessageId == 0UL)
                return;
            if (!_model.TryAcceptPeerRelayEvent(relay.EventId))
                return;

            ChatEntryDto e = relay.Entry;
            if (e.Channel == (byte)ChatChannel.Crew || e.Channel == (byte)ChatChannel.System)
                return;

            if (e.Channel == (byte)ChatChannel.Region)
            {
                if (!TryResolveLocalObserverRealPos(out Pos3D viewerPos))
                    return;
                if (!HeraldChatEngine.IsRegionMessageVisibleTo(relay.SenderPos, relay.HasSenderPos, (ChatRegionKind)e.SenderRegion, viewerPos))
                    return;
            }

            e.SenderNetId = senderNetId;
            e.SenderName = HeraldChatEngine.SanitizeSenderName(e.SenderName);
            e.Text = HeraldChatEngine.SanitizeText(e.Text, _model.MaxComposeChars);
            if (string.IsNullOrEmpty(e.Text))
                return;

            RecordPeerMeshSenderPos(e.MessageId, relay.HasSenderPos, relay.SenderPos);
            ApplyIncomingClientMessage(new ChatDeliverMsg { IsNotice = false, Entry = e });
        }

        private void HandleSoundCuePacket(uint senderNetId, byte[] payload)
        {
            if (senderNetId == 0u || senderNetId == _localNetId)
                return;
            if (EnableSoundAlerts != null && !EnableSoundAlerts())
                return;
            if (!HeraldProtocol.TryDecodeSoundCue(payload, out HeraldSoundCueKind cue))
                return;

            try
            {
                if (UISoundPlayer.instance == null) return;
                if (cue == HeraldSoundCueKind.ParchmentRustle)
                    UISoundPlayer.instance.PlayParchmentSound();
                else if (cue == HeraldSoundCueKind.ChartWrite)
                    UISoundPlayer.instance.PlayWritingSound();
            }
            catch { }
        }

        private void ApplyIncomingClientMessage(ChatDeliverMsg deliver)
        {
            if (deliver == null) return;
            bool reading = IsReadingHeraldActive;
            HeraldChatModel.IncomingOutcome outcome = _model.ApplyIncoming(
                deliver.IsNotice, deliver.Entry, _localNetId, reading, Time.unscaledTime);

            if (reading)
                RenderActiveSurface();

            if (outcome == HeraldChatModel.IncomingOutcome.NewRemoteMessage)
            {
                bool isSelf = _localNetId != 0u && deliver.Entry.SenderNetId == _localNetId;
                if (!isSelf)
                    NotifyIncomingDispatch(deliver.Entry, reading);
            }
            RefreshBadges(Time.unscaledTime);
        }

        private void NotifyIncomingDispatch(ChatEntryDto entry, bool currentlyReading)
        {
            float now = Time.unscaledTime;
            bool soundAllowed = EnableSoundAlerts == null || EnableSoundAlerts();
            if (soundAllowed && now - _lastAlertSoundAt >= SoundAlertCooldownSec && HasOwnedScrollAvailable())
            {
                _lastAlertSoundAt = now;
                try { if (UISoundPlayer.instance != null) UISoundPlayer.instance.PlayParchmentSound(); } catch { }
            }

            bool toastAllowed = EnableToastHints == null || EnableToastHints();
            if (toastAllowed && !currentlyReading)
            {
                string sender = string.IsNullOrEmpty(entry.SenderName) ? "Sailor" : entry.SenderName;
                if (entry.Channel == (byte)ChatChannel.System)
                    sender = "Harbormaster";
                CoopRuntimeInterop.ShowToast("Herald: " + sender + " sent a dispatch", 3f);
            }
        }

        private void HandleP2PHostSubmit(ChatSendMsg req, uint senderNetId)
        {
            EnsureP2PEngine();
            string senderName = ResolvePeerDisplayName(senderNetId);
            bool hasSenderPos = CoopRuntimeInterop.TryGetPeerRealPos(HeraldProtocol.ModGuid, senderNetId, out Pos3D realPos);
            if (!hasSenderPos && senderNetId == _localNetId)
                hasSenderPos = TryResolveLocalObserverRealPos(out realPos);
            Pos3D stampedPos = hasSenderPos ? realPos : Pos3D.Invalid;
            int day = GameState.day;
            float tod = Sun.sun != null ? Sun.sun.globalTime : 10f;
            long utcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            Guid senderGuid = senderNetId == 0u
                ? Guid.Empty
                : new Guid(senderNetId, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

            if (!_p2pHostEngine.TrySubmitPlayerMessage(
                    senderGuid,
                    senderNetId,
                    senderName,
                    Guid.Empty,
                    stampedPos,
                    day,
                    tod,
                    req,
                    utcMs,
                    out ChatEntryDto entry,
                    out _,
                    out string rejectNotice))
            {
                var noticeMsg = new ChatDeliverMsg
                {
                    IsNotice = true,
                    Entry = new ChatEntryDto
                    {
                        GameDay = Math.Max(0, day),
                        GameTimeOfDay = HeraldChatEngine.NormalizeTimeOfDay(tod),
                        SenderName = "Herald",
                        Channel = (byte)ChatChannel.System,
                        MediumKind = (byte)ChatMediumKind.ServerConsole,
                        Text = rejectNotice ?? "Message rejected.",
                    },
                };
                if (senderNetId == _localNetId)
                {
                    ApplyIncomingClientMessage(noticeMsg);
                }
                else if (_bridge != null)
                {
                    byte[] noticeBytes = HeraldProtocol.EncodeChatDeliver(noticeMsg);
                    _bridge.SendPacket(CoopModBridge.RouteToSpecificPlayer, HeraldProtocol.MsgChatDeliver, noticeBytes, targetNetId: senderNetId, reliable: true);
                }
                return;
            }

            var deliver = new ChatDeliverMsg { IsNotice = false, Entry = entry };
            byte[] deliverBytes = HeraldProtocol.EncodeChatDeliver(deliver);

            if (entry.Channel == (byte)ChatChannel.Region)
            {
                ChatRegionKind senderRegion = (ChatRegionKind)entry.SenderRegion;
                CoopRuntimeInterop.GetRemotePeerNetIds(_localNetId, _peerIdsScratch);
                for (int i = 0; i < _peerIdsScratch.Count; i++)
                {
                    uint targetId = _peerIdsScratch[i];
                    if (targetId == senderNetId ||
                        (CoopRuntimeInterop.TryGetPeerRealPos(HeraldProtocol.ModGuid, targetId, out Pos3D targetPos) &&
                         HeraldChatEngine.IsRegionMessageVisibleTo(realPos, hasSenderPos, senderRegion, targetPos)))
                    {
                        _bridge?.SendPacket(CoopModBridge.RouteToSpecificPlayer, HeraldProtocol.MsgChatDeliver, deliverBytes, targetNetId: targetId, reliable: true);
                    }
                }
                if (senderNetId == _localNetId ||
                    (TryResolveLocalObserverRealPos(out Pos3D hostPos) &&
                     HeraldChatEngine.IsRegionMessageVisibleTo(realPos, hasSenderPos, senderRegion, hostPos)))
                {
                    ApplyIncomingClientMessage(deliver);
                }
            }
            else
            {
                _bridge?.SendPacket(CoopModBridge.RouteToAllSessionPeers, HeraldProtocol.MsgChatDeliver, deliverBytes, reliable: true);
                ApplyIncomingClientMessage(deliver);
            }
        }

        private void EnsureP2PEngine()
        {
            if (_p2pHostEngine != null) return;
            var p2pConfig = new HeraldServerConfig
            {
                ChatEnabled = true,
                ChatPolicy = HeraldServerConfig.ChatPolicyRelaxed,
                ChatShowSenderRegion = true,
                CrewMode = HeraldServerConfig.CrewModeSingleCrew,
            };
            _p2pHostEngine = new HeraldChatEngine(p2pConfig);
            _model.ConfigureLocalFallback(true, _p2pHostEngine.GetPolicyFlags());
        }

        private string ResolvePeerDisplayName(uint netId)
        {
            if (CoopRuntimeInterop.TryGetPeerName(HeraldProtocol.ModGuid, netId, out string name) &&
                !string.IsNullOrWhiteSpace(name))
            {
                return HeraldChatEngine.SanitizeSenderName(name);
            }
            return netId == 1u ? "Host" : "Sailor";
        }

        private bool TryResolveLocalObserverRealPos(out Pos3D realPos)
        {
            Transform obs = CoopRuntimeInterop.ResolveLocalObserverTransform(_bridge);
            if (obs != null)
            {
                Vector3 rp = CoopModBridge.ToRealPos(obs.position);
                realPos = new Pos3D(rp.x, rp.y, rp.z);
                if (realPos.IsFiniteXZ) return true;
            }
            realPos = Pos3D.Zero;
            return false;
        }

        private void ReadComposeInput()
        {
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                _escapeConsumedFrame = Time.frameCount;
                CancelComposeInternal(consumedEscapeThisFrame: true);
                RenderActiveSurface();
                return;
            }

            if (Input.GetKeyDown(KeyCode.Tab))
            {
                bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                if (shift) _model.ToggleViewFilter();
                else _model.CycleChannel(_hasTotemNearby);
                RenderActiveSurface();
                return;
            }

            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (ctrl && Input.GetKeyDown(KeyCode.V))
                _model.Paste(GUIUtility.systemCopyBuffer);

            string typed = Input.inputString;
            if (string.IsNullOrEmpty(typed)) return;

            for (int i = 0; i < typed.Length; i++)
            {
                char c = typed[i];
                if (c == '\b')
                {
                    _model.Backspace();
                }
                else if (c == '\r' || c == '\n')
                {
                    if (_composeStartFrame == Time.frameCount)
                        continue;
                    SubmitDraft();
                    return;
                }
                else if (!char.IsControl(c))
                {
                    _model.AppendChar(c);
                }
            }
        }

        private void SubmitDraft()
        {
            if (!_model.TakeSubmitDraft(out string text))
            {
                IsComposingFast = false;
                CoopRuntimeInterop.UpdateInputCapture(composing: false, consumedEscapeThisFrame: false);
                RenderActiveSurface();
                return;
            }
            IsComposingFast = false;
            CoopRuntimeInterop.UpdateInputCapture(composing: false, consumedEscapeThisFrame: false);

            ProbeNearbyItems();
            ChatMediumKind medium = (_hasInkNearby && _hasTotemNearby) ? ChatMediumKind.ScrollWithInkAndTotem
                : _hasTotemNearby ? ChatMediumKind.ScrollWithTotem
                : _hasInkNearby ? ChatMediumKind.ScrollWithInk
                : ChatMediumKind.Scroll;
            ChatChannel channel = _model.EffectiveSendChannel(_hasTotemNearby);

            if (!_sessionActive)
            {
                long utcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                string soloText = HeraldChatEngine.SanitizeText(text, _model.MaxComposeChars);
                if (soloText.Length > 0)
                {
                    var soloEntry = new ChatEntryDto
                    {
                        MessageId = _model.AllocatePeerMeshMessageId(1u, utcMs),
                        ServerUtcMs = utcMs,
                        GameDay = Math.Max(0, GameState.day),
                        GameTimeOfDay = HeraldChatEngine.NormalizeTimeOfDay(Sun.sun != null ? Sun.sun.globalTime : 10f),
                        SenderNetId = 1u,
                        SenderName = "Captain",
                        SenderRegion = (byte)ChatRegionKind.Unknown,
                        Channel = (byte)ChatChannel.Global,
                        MediumKind = (byte)medium,
                        Text = soloText,
                    };
                    ApplyIncomingClientMessage(new ChatDeliverMsg { IsNotice = false, Entry = soloEntry });
                }
            }
            else
            {
                var req = new ChatSendMsg
                {
                    Channel = (byte)channel,
                    MediumKind = (byte)medium,
                    ClientNonce = ++_clientNonce,
                    Text = text,
                    InkItemId = _hasInkNearby ? _nearbyInkItemId : 0u,
                    TotemItemId = _hasTotemNearby ? _nearbyTotemItemId : 0u,
                };

                switch (_transportMode)
                {
                    case HeraldTransportMode.DedicatedServerPlugin:
                        _bridge?.SendPacket(
                            CoopModBridge.RouteToWorldServer,
                            HeraldProtocol.MsgChatSend,
                            HeraldProtocol.EncodeChatSend(req),
                            reliable: true);
                        break;

                    case HeraldTransportMode.LegacyP2PHost:
                        HandleP2PHostSubmit(req, _localNetId != 0u ? _localNetId : 1u);
                        break;

                    case HeraldTransportMode.LegacyP2PGuest:
                        _bridge?.SendPacket(
                            CoopModBridge.RouteToSpecificPlayer,
                            HeraldProtocol.MsgChatSend,
                            HeraldProtocol.EncodeChatSend(req),
                            targetNetId: 1u,
                            reliable: true);
                        break;

                    case HeraldTransportMode.PeerMeshFallback:
                        SubmitPeerMeshRelay(channel, medium, text);
                        break;
                }
            }

            _model.SnapToLatest();
            try { if (UISoundPlayer.instance != null) UISoundPlayer.instance.PlayWritingSound(); } catch { }
            BroadcastNearbySoundCue(HeraldSoundCueKind.ChartWrite);
            RenderActiveSurface();
        }

        private void SubmitPeerMeshRelay(ChatChannel channel, ChatMediumKind medium, string text)
        {
            long utcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string cleanText = HeraldChatEngine.SanitizeText(text, _model.MaxComposeChars);
            if (cleanText.Length == 0) return;

            bool hasPos = TryResolveLocalObserverRealPos(out Pos3D realPos);
            ChatRegionKind region = _model.ShowSenderRegion
                ? (hasPos ? HeraldChatEngine.ClassifyRegion(realPos) : ChatRegionKind.Unknown)
                : ChatRegionKind.Unknown;
            uint myNet = _localNetId != 0u ? _localNetId : 1u;

            var entry = new ChatEntryDto
            {
                MessageId = _model.AllocatePeerMeshMessageId(myNet, utcMs),
                ServerUtcMs = utcMs,
                GameDay = Math.Max(0, GameState.day),
                GameTimeOfDay = HeraldChatEngine.NormalizeTimeOfDay(Sun.sun != null ? Sun.sun.globalTime : 10f),
                SenderNetId = myNet,
                SenderName = ResolvePeerDisplayName(myNet),
                SenderRegion = (byte)region,
                Channel = (byte)(channel == ChatChannel.Crew ? ChatChannel.Global : channel),
                MediumKind = (byte)medium,
                Text = cleanText,
            };

            Guid eventId = Guid.NewGuid();
            _model.TryAcceptPeerRelayEvent(eventId);
            RecordPeerMeshSenderPos(entry.MessageId, hasPos, realPos);
            ApplyIncomingClientMessage(new ChatDeliverMsg { IsNotice = false, Entry = entry });

            if (_bridge != null)
            {
                byte[] relayBytes = HeraldProtocol.EncodePeerRelay(new PeerRelayMsg
                {
                    EventId = eventId,
                    HasSenderPos = hasPos,
                    SenderPos = realPos,
                    Entry = entry,
                });
                _bridge.SendPacket(CoopModBridge.RouteToAllSessionPeers, HeraldProtocol.MsgPeerRelay, relayBytes, reliable: true);
            }
        }

        private void RecordPeerMeshSenderPos(ulong messageId, bool hasPos, Pos3D pos)
        {
            if (!hasPos || messageId == 0UL || !pos.IsFiniteXZ) return;
            if (_peerMeshSenderPos.Count >= 200)
                _peerMeshSenderPos.Clear();
            _peerMeshSenderPos[messageId] = pos;
        }

        private void BeginComposeInternal()
        {
            _composeStartFrame = Time.frameCount;
            _model.BeginCompose();
            IsComposingFast = true;
            CoopRuntimeInterop.UpdateInputCapture(composing: true, consumedEscapeThisFrame: false);
        }

        private void CancelComposeInternal(bool consumedEscapeThisFrame = false)
        {
            _model.CancelCompose();
            IsComposingFast = false;
            CoopRuntimeInterop.UpdateInputCapture(composing: false, consumedEscapeThisFrame: consumedEscapeThisFrame);
        }

        private void CloseDeskScroll()
        {
            if (_deskScroll != null)
            {
                int id = _deskScroll.GetInstanceID();
                _heraldScrollIds.Remove(id);
                if (_surfaces.TryGetValue(id, out HeraldScrollSurface ds))
                    ds.Hide(restoreManualPageIfHeld: false);
            }
            if (_heldScroll == null)
                CancelComposeInternal();
            _deskScroll = null;
        }

        private ShipItemScroll ResolveActiveHeraldScroll()
        {
            if (_heldScroll != null && _heldScroll.held != null && _heraldScrollIds.Contains(_heldScroll.GetInstanceID()))
                return _heldScroll;
            if (_deskScroll != null && _deskScroll.held == null && _heraldScrollIds.Contains(_deskScroll.GetInstanceID()))
                return _deskScroll;
            return null;
        }

        private ShipItemScroll ActiveComposeScroll()
        {
            if (_heldScroll != null && _heldScroll.held != null) return _heldScroll;
            return _deskScroll;
        }

        private static bool IsGameplayUiClearForScrollInput()
        {
            if (!GameState.playing || GameState.currentlyLoading) return false;
            if (GameState.inCursorMenu || GameState.sleeping || GameState.inBed != null ||
                BoatCamera.on || GameState.currentShipyard != null)
            {
                return false;
            }
            if (CoopRuntimeInterop.UsingOfficialBridgeV2)
                return !CoopRuntimeInterop.IsExternalCoopUiBlockingStart();
            if (CoopRuntimeInterop.IsExternalCoopUiBlockingStart() ||
                CoopRuntimeInterop.IsWorldGameplayPaused() ||
                CoopRuntimeInterop.IsMoneyHandOffering())
            {
                return false;
            }
            return true;
        }

        private static bool CanStartComposing()
        {
            return IsGameplayUiClearForScrollInput();
        }

        private static bool CanContinueComposing()
        {
            if (!GameState.playing || GameState.currentlyLoading) return false;
            if (GameState.inBed != null || GameState.inCursorMenu ||
                GameState.sleeping || BoatCamera.on || GameState.currentShipyard != null)
            {
                return false;
            }
            if (CoopRuntimeInterop.UsingOfficialBridgeV2)
                return !CoopRuntimeInterop.IsExternalCoopUiBlockingContinue();
            if (CoopRuntimeInterop.IsExternalCoopUiBlockingContinue() ||
                CoopRuntimeInterop.IsWorldGameplayPaused() ||
                CoopRuntimeInterop.IsMoneyHandOffering())
            {
                return false;
            }
            return true;
        }

        private void RenderActiveSurface()
        {
            ShipItemScroll active = ResolveActiveHeraldScroll();
            if (active == null) return;
            HeraldScrollSurface surface = GetOrCreateSurface(active);
            if (surface == null) return;

            surface.EnsureCalibrated();
            float now = Time.unscaledTime;
            bool hasNotice = !string.IsNullOrEmpty(_model.NoticeText) && now <= _model.NoticeUntilSec;
            HeraldChatModel.FormattedHeraldPage formatted = _model.FormatPage(
                surface.MaxCols,
                surface.MaxLines,
                now,
                _hasInkNearby,
                _hasTotemNearby);
            surface.Show(deskMode: active == _deskScroll, formatted, _model.IsComposing, hasNotice);
        }

        private HeraldScrollSurface GetOrCreateSurface(ShipItemScroll scroll)
        {
            if (scroll == null) return null;
            int id = scroll.GetInstanceID();
            if (_surfaces.TryGetValue(id, out HeraldScrollSurface existing) && existing.IsValid)
                return existing;

            if (!HeraldScrollAssets.TryGetScrollParts(
                    scroll,
                    out Renderer pageRenderer,
                    out GameObject arrowUp,
                    out GameObject arrowDown,
                    out MeshFilter filter,
                    out Mesh openMesh,
                    out Mesh closedMesh))
            {
                return null;
            }

            var created = new HeraldScrollSurface(scroll, pageRenderer, arrowUp, arrowDown, filter, openMesh, closedMesh);
            _surfaces[id] = created;
            return created;
        }

        private void HideAllSurfaces()
        {
            foreach (HeraldScrollSurface surface in _surfaces.Values)
                surface.Hide(restoreManualPageIfHeld: true);
        }

        private void DestroyAllSurfaces()
        {
            foreach (HeraldScrollSurface surface in _surfaces.Values)
                surface.Destroy();
            _surfaces.Clear();
        }

        private void DestroyAllBadges()
        {
            foreach (GameObject go in _unreadBadges.Values)
            {
                if (go != null) UnityEngine.Object.Destroy(go);
            }
            _unreadBadges.Clear();
        }

        private void ProbeNearbyItems(ShipItemInkSet preferredInk = null)
        {
            bool foundInk = false;
            bool foundTotem = false;
            uint inkItemId = 0u;
            uint totemItemId = 0u;

            // Priority 1: Explicit ink used to click the scroll, and local player's hand-held item.
            if (preferredInk != null && preferredInk.sold)
            {
                foundInk = true;
                if (_bridge != null && _bridge.TryGetItemId(preferredInk, out uint prefId))
                    inkItemId = prefId;
            }

            ShipItem heldItem = GetLocalHeldShipItem();
            if (heldItem != null && heldItem.sold)
            {
                if (heldItem is ShipItemInkSet)
                {
                    foundInk = true;
                    if (inkItemId == 0u && _bridge != null && _bridge.TryGetItemId(heldItem, out uint iid))
                        inkItemId = iid;
                }
                else if (heldItem is ShipItemTotem && heldItem.health > -1f)
                {
                    foundTotem = true;
                    if (totemItemId == 0u && _bridge != null && _bridge.TryGetItemId(heldItem, out uint tid))
                        totemItemId = tid;
                }
            }

            // Priority 2: Local belt inventory slots (authoritative PlayerBelt owned by local player).
            GPButtonInventorySlot[] slots = GPButtonInventorySlot.inventorySlots;
            if (slots != null)
            {
                for (int i = 0; i < slots.Length; i++)
                {
                    GPButtonInventorySlot slot = slots[i];
                    if (slot == null || slot.currentItem == null) continue;
                    ShipItem item = slot.currentItem;
                    if (!item.sold) continue;
                    if (item is ShipItemInkSet)
                    {
                        foundInk = true;
                        if (inkItemId == 0u && _bridge != null && _bridge.TryGetItemId(item, out uint iid))
                            inkItemId = iid;
                    }
                    else if (item is ShipItemTotem && item.health > -1f)
                    {
                        foundTotem = true;
                        if (totemItemId == 0u && _bridge != null && _bridge.TryGetItemId(item, out uint tid))
                            totemItemId = tid;
                    }
                }
            }

            // Priority 3: Nearby / same-boat world items (skip items held by another pointer or with non-local owner if avoidable).
            if (!foundInk || !foundTotem || (_bridge != null && (inkItemId == 0u || totemItemId == 0u)))
            {
                Transform observer = CoopRuntimeInterop.ResolveLocalObserverTransform(_bridge);
                Transform localBoat = CoopRuntimeInterop.GetLocalBoat();

                HeraldItemTracker.SnapshotRelevant(_itemScratch);
                for (int i = 0; i < _itemScratch.Count; i++)
                {
                    ShipItem item = _itemScratch[i];
                    if (item == null || !item.sold) continue;
                    if (item == heldItem) continue;
                    if (item.held != null) continue;

                    bool isInk = item is ShipItemInkSet;
                    bool isTotem = item is ShipItemTotem && item.health > -1f;
                    if (!isInk && !isTotem) continue;

                    bool sameBoat = localBoat != null && item.currentActualBoat == localBoat;
                    bool nearPlayer = observer != null &&
                        (item.transform.position - observer.position).sqrMagnitude <= (isTotem ? TotemNearbyRadiusSq : InkNearbyRadiusSq);
                    if (sameBoat || nearPlayer)
                    {
                        if (isInk)
                        {
                            foundInk = true;
                            if (inkItemId == 0u && _bridge != null && _bridge.TryGetItemId(item, out uint iid))
                                inkItemId = iid;
                        }
                        if (isTotem)
                        {
                            foundTotem = true;
                            if (totemItemId == 0u && _bridge != null && _bridge.TryGetItemId(item, out uint tid))
                                totemItemId = tid;
                        }
                    }
                    if (foundInk && foundTotem && (_bridge == null || (inkItemId != 0u && totemItemId != 0u)))
                        break;
                }
            }

            _hasInkNearby = foundInk;
            _hasTotemNearby = foundTotem;
            _nearbyInkItemId = foundInk ? inkItemId : 0u;
            _nearbyTotemItemId = foundTotem ? totemItemId : 0u;
        }

        private ShipItem GetLocalHeldShipItem()
        {
            if (_cachedPointer == null)
                _cachedPointer = UnityEngine.Object.FindObjectOfType<GoPointer>();
            if (_cachedPointer == null) return null;
            return _cachedPointer.GetHeldItem() as ShipItem;
        }

        private bool HasOwnedScrollAvailable()
        {
            GPButtonInventorySlot[] slots = GPButtonInventorySlot.inventorySlots;
            if (slots != null)
            {
                for (int i = 0; i < slots.Length; i++)
                {
                    if (slots[i] != null && slots[i].currentItem is ShipItemScroll sc && sc.sold)
                        return true;
                }
            }

            Transform observer = CoopRuntimeInterop.ResolveLocalObserverTransform(_bridge);
            Transform localBoat = CoopRuntimeInterop.GetLocalBoat();

            HeraldItemTracker.SnapshotRelevant(_itemScratch);
            for (int i = 0; i < _itemScratch.Count; i++)
            {
                if (!(_itemScratch[i] is ShipItemScroll scroll) || !scroll.sold) continue;
                if (scroll.held != null) return true;
                if (localBoat != null && scroll.currentActualBoat == localBoat) return true;
                if (observer != null && (scroll.transform.position - observer.position).sqrMagnitude <= 18f * 18f)
                    return true;
            }
            return false;
        }

        private bool IsLocalPointerHoldingItem()
        {
            if (_cachedPointer == null)
                _cachedPointer = UnityEngine.Object.FindObjectOfType<GoPointer>();
            return _cachedPointer != null && _cachedPointer.GetHeldItem() != null;
        }

        private void PruneDeadSurfaces()
        {
            if (_surfaces.Count == 0) return;
            _deadIdsScratch.Clear();
            foreach (KeyValuePair<int, HeraldScrollSurface> kv in _surfaces)
            {
                if (!kv.Value.IsValid)
                    _deadIdsScratch.Add(kv.Key);
            }
            for (int i = 0; i < _deadIdsScratch.Count; i++)
            {
                int id = _deadIdsScratch[i];
                _surfaces[id].Destroy();
                _surfaces.Remove(id);
                _heraldScrollIds.Remove(id);
            }
        }

        private void RefreshBadges(float now)
        {
            PruneDeadSurfaces();

            bool wantBadges = CanUseHeraldInCurrentMode() && _model.UnreadCount > 0;
            if (!wantBadges && _unreadBadges.Count == 0)
                return;

            var aliveScrolls = new HashSet<int>();
            Transform observer = CoopRuntimeInterop.ResolveLocalObserverTransform(_bridge);
            Transform localBoat = CoopRuntimeInterop.GetLocalBoat();

            HeraldItemTracker.SnapshotRelevant(_itemScratch);
            Material badgeMat = wantBadges ? HeraldScrollAssets.EnsureBadgeMaterial() : null;

            for (int i = 0; i < _itemScratch.Count; i++)
            {
                if (!(_itemScratch[i] is ShipItemScroll scroll)) continue;
                int id = scroll.GetInstanceID();
                aliveScrolls.Add(id);

                bool inBeltOrCarrier = scroll.itemRigidbodyC != null && scroll.GetCurrentInventorySlot() >= 0;
                bool inContainer = scroll.itemRigidbodyC != null &&
                    (scroll.itemRigidbodyC.GetCurrentBox() != null || scroll.itemRigidbodyC.inStove);
                MeshRenderer baseRenderer = scroll.GetComponent<MeshRenderer>();
                bool hiddenVisual = !scroll.gameObject.activeInHierarchy ||
                    (baseRenderer != null && !baseRenderer.enabled);

                bool showOnThisScroll = wantBadges && scroll.sold && scroll.held == null && scroll != _deskScroll &&
                    !inBeltOrCarrier && !inContainer && !hiddenVisual;
                if (showOnThisScroll && localBoat != null && scroll.currentActualBoat != localBoat && observer != null)
                    showOnThisScroll = (scroll.transform.position - observer.position).sqrMagnitude <= 18f * 18f;

                if (!showOnThisScroll)
                {
                    if (_unreadBadges.TryGetValue(id, out GameObject existing) && existing != null && existing.activeSelf)
                        existing.SetActive(false);
                    continue;
                }

                if (!_unreadBadges.TryGetValue(id, out GameObject badge) || badge == null)
                {
                    badge = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    badge.name = "SailwindHeraldChat_UnreadSeal";
                    badge.layer = scroll.gameObject.layer;
                    Collider col = badge.GetComponent<Collider>();
                    if (col != null)
                    {
                        col.enabled = false;
                        UnityEngine.Object.Destroy(col);
                    }
                    badge.transform.SetParent(scroll.transform, false);
                    MeshFilter mf = scroll.GetComponent<MeshFilter>();
                    Vector3 pos = (mf != null && mf.sharedMesh != null)
                        ? mf.sharedMesh.bounds.center + new Vector3(0f, mf.sharedMesh.bounds.extents.y + 0.010f, 0f)
                        : new Vector3(0f, 0.035f, 0f);
                    badge.transform.localPosition = pos;
                    badge.transform.localScale = new Vector3(0.020f, 0.012f, 0.020f);
                    MeshRenderer mr = badge.GetComponent<MeshRenderer>();
                    if (mr != null && badgeMat != null)
                        mr.sharedMaterial = badgeMat;
                    _unreadBadges[id] = badge;
                }

                if (!badge.activeSelf)
                    badge.SetActive(true);
                float pulse = 1f + 0.14f * Mathf.Sin(now * 4.5f);
                badge.transform.localScale = new Vector3(0.020f * pulse, 0.012f * pulse, 0.020f * pulse);
            }

            _deadIdsScratch.Clear();
            foreach (int id in _unreadBadges.Keys)
            {
                if (!aliveScrolls.Contains(id) || _unreadBadges[id] == null)
                    _deadIdsScratch.Add(id);
            }
            for (int i = 0; i < _deadIdsScratch.Count; i++)
            {
                int id = _deadIdsScratch[i];
                if (_unreadBadges[id] != null) UnityEngine.Object.Destroy(_unreadBadges[id]);
                _unreadBadges.Remove(id);
            }
        }

        private void PlayParchmentLocalAndRemote()
        {
            try { if (UISoundPlayer.instance != null) UISoundPlayer.instance.PlayParchmentSound(); } catch { }
            float now = Time.unscaledTime;
            if (now - _lastParchmentBroadcastAt >= 0.45f)
            {
                _lastParchmentBroadcastAt = now;
                BroadcastNearbySoundCue(HeraldSoundCueKind.ParchmentRustle);
            }
        }

        private void BroadcastNearbySoundCue(HeraldSoundCueKind cue)
        {
            if (_bridge == null || !_sessionActive) return;
            _bridge.SendPacket(
                CoopModBridge.RouteToNearbyPeers,
                HeraldProtocol.MsgSoundCue,
                HeraldProtocol.EncodeSoundCue(cue),
                scopeRef: NearbyAudioRadiusMeters,
                reliable: false);
        }
    }
}
