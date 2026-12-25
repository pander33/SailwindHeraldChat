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
        private enum PageCloseReason
        {
            ScrollPickedUp, ScrollDropped, RightClick, NotPlaying, HandLost, DeskOutOfReach,
            Reset, SwitchingScroll, BindFailed, ViewUnavailable, ResumeFailed, SuspendFailed, RendererUnavailable, Escape
        }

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
        public static bool SuppressGameplayFast => IsComposingFast || Active?.OwnsPointerInput == true;

        private readonly CoopModBridge _bridge;
        private readonly ManualLogSource _log;
        private readonly HeraldChatModel _model = new HeraldChatModel();
        private readonly HeraldParchmentUi _parchmentUi = new HeraldParchmentUi();
        private readonly Dictionary<HeraldUiTab, string> _draftsByTab = new Dictionary<HeraldUiTab, string>();
        private readonly List<ChatEntryDto> _filteredEntriesScratch = new List<ChatEntryDto>(64);
        private readonly HashSet<int> _heraldScrollIds = new HashSet<int>();
        private readonly HeraldNativePage _nativePage = new HeraldNativePage();
        private readonly HeraldPublicPageProjection _publicPages = new HeraldPublicPageProjection();
        private readonly HeraldMirrorClient _mirror;
        private readonly Dictionary<int, GameObject> _unreadBadges = new Dictionary<int, GameObject>();
        private readonly List<ShipItem> _itemScratch = new List<ShipItem>(32);
        private readonly List<int> _deadIdsScratch = new List<int>(16);
        private readonly List<uint> _peerIdsScratch = new List<uint>(16);
        private readonly Dictionary<ulong, Pos3D> _peerMeshSenderPos = new Dictionary<ulong, Pos3D>();
        private readonly HashSet<uint> _mergedMeshHistorySenders = new HashSet<uint>();

        private ShipItemScroll _heldScroll;
        private readonly HeraldHeldRollLeases<ShipItemScroll, GoPointer> _rolledHeld =
            new HeraldHeldRollLeases<ShipItemScroll, GoPointer>();
        private ShipItemScroll _deskScroll;
        private bool _deskShared;
        private bool _hasInkNearby;
        private bool _hasTotemNearby;
        private uint _nearbyInkItemId;
        private uint _nearbyTotemItemId;
        private float _nextProximityAt;
        private float _nextBadgeAt;
        private float _lastAlertSoundAt = -99f;
        private float _lastParchmentBroadcastAt = -99f;
        private uint _clientNonce;
        private int _escapeConsumedFrame = -1;
        private int _rmbConsumedFrame = -1;
        private int _rmbConsumedScrollId;
        private int _overlayEnterConsumedFrame = -1;
        private int _beltHandoffFrame = -1;

        private int _wheelHandledThisFrame = -1;
        private float _nextContinuousWheelAt;
        private GoPointer _cachedPointer;

        private HeraldUiTab _activeUiTab = HeraldUiTab.World;
        private bool _overlayOpen;
        private bool _pointerMode;
        private bool _releasePointerClicks;
        private int _mouseReleasedAt = -1;
        private bool _restoreCursorAfterModal;
        private CursorLockMode _previousCursorLock;
        private bool _previousCursorVisible;
        private bool _previousMouseLook;
        private bool OwnsPointerInput => _pointerMode || _releasePointerClicks;
        private bool _overlaySuspendedByExternalUi;
        private bool _overlaySuspendedForBelt;
        private ShipItemScroll _pendingBeltPickup;
        private GoPointer _pendingBeltHand;
        private ShipItemScroll _pendingSharedDesk;
        private ShipItemInkSet _pendingSharedInk;
        private bool _pendingSharedOpen, _pendingSharedFocus;
        private float _pendingSharedDeadline;
        private ulong _pendingSharedToken;
        private bool _parchmentUiDirty;
        private bool _lastOverlayNoticeVisible;
        private bool _lastOverlayInputFocused;
        private ChatRegionKind _lastOverlayRegion = ChatRegionKind.Unknown;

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
        public Func<bool> AllowSoloScrollNotes = () => true;
        public Func<bool> EnableNearbyPageMirroring = () => false;
        public Func<bool> EnableNearbyPageViewing = () => true;
        internal bool MirrorPublishingEnabled => _sessionActive && EnableNearbyPageMirroring?.Invoke() == true;
        internal bool MirrorWatchingEnabled => _sessionActive && EnableNearbyPageViewing?.Invoke() == true;
        internal bool MirrorEnabled => MirrorPublishingEnabled || MirrorWatchingEnabled;


        public HeraldChatModel Model => _model;
        internal HeraldNativePage NativePageForCoopProjection => _nativePage;
        public HeraldTransportMode TransportMode => _transportMode;
        public bool IsComposing => _overlayOpen && !_overlaySuspendedByExternalUi && _parchmentUi.IsEditing;
        public bool IsReadingInputActive => _overlayOpen && !_overlaySuspendedByExternalUi && CanStartComposing();
        public bool ConsumedEscapeThisFrame => _escapeConsumedFrame == Time.frameCount;
        internal bool AllowsNativeBeltInputThisFrame => _beltHandoffFrame == Time.frameCount;

        public static bool IsEscapeConsumedThisFrame()
            => Active != null && Active.ConsumedEscapeThisFrame;

        public static bool IsRmbConsumedThisFrame()
            => Active != null && Active._rmbConsumedFrame == Time.frameCount;

        public bool TryHandleDeskAltActivate(GoPointer pointer)
        {
            if (pointer == null || !(pointer.GetPointedAtItem() is ShipItemScroll scroll) ||
                scroll.held != null || (pointer.GetHeldItem() != null && !(pointer.GetHeldItem() is ShipItemInkSet))) return false;
            return TryHandleScrollAltActivate(scroll);
        }

        public HeraldChatController(CoopModBridge bridge, ManualLogSource log, CoopModBridge mirrorBridge = null)
        {
            _bridge = bridge;
            _log = log;
            Active = this;
            CoopRuntimeInterop.BindBridge(_bridge);
            _mirror = new HeraldMirrorClient(mirrorBridge, bridge, _parchmentUi, this, _publicPages, log);

            _parchmentUi.ResolveCompositionAnchor = ResolveImeCandidateAnchor;
            _parchmentUi.TabSelected += OnOverlayTabSelected;

            _parchmentUi.SubmitRequested += OnOverlaySubmitRequested;
            _parchmentUi.DraftChanged += OnOverlayDraftChanged;
            _parchmentUi.ComposingFocusChanged += OnOverlayFocusChanged;
            _parchmentUi.InputEscapeConsumed += OnOverlayInputEscapeConsumed;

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
                return _overlayOpen && !_overlaySuspendedByExternalUi && _nativePage.IsBoundTo(active);
            }
        }

        // Only a genuinely visible, active local reader can author a mirror.
        // Modal/belt suspension preserves physical paper but not sharing.
        internal ShipItemScroll CurrentMirrorReader()
        {
            if (!MirrorPublishingEnabled || !Application.isFocused || !CanUseHeraldInCurrentMode() ||
                !_overlayOpen || _overlaySuspendedByExternalUi || GameState.sleeping || GameState.inBed != null ||
                BoatCamera.on || GameState.currentShipyard != null || !CanContinueComposing()) return null;
            ShipItemScroll active = ResolveActiveHeraldScroll();
            if (active == null || !_nativePage.HasEffectiveLiveTexture(active, _parchmentUi.PageTexture)) return null;
            Renderer page = HeraldScrollAssets.CurrentPageRenderer(active);
            if (page == null || !page.enabled || !page.gameObject.activeInHierarchy || !page.isVisible) return null;
            if (IsExactLocalHeld(active)) return active;
            return _deskShared && active == _deskScroll && active.held == null &&
                HeraldScrollCoopProjection.TryGetSharedGround(active, out bool open) && open ? active : null;
        }

        public bool IsHeraldScroll(ShipItemScroll scroll)
            => HeraldScrollCatalog.IsScroll(scroll) && _heraldScrollIds.Contains(scroll.GetInstanceID());

        public bool CanUseHeraldInCurrentMode()
        {
            if (!GameState.playing || GameState.currentlyLoading)
                return false;
            var catalog = HeraldScrollCatalog.Active;
            if (_sessionActive || CoopModBridge.IsInSession || (catalog != null && catalog.NetworkWorld))
                return catalog != null && catalog.NetworkContentReady && CoopRuntimeInterop.IsCoopPlayingReady();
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
            if (!HeraldScrollCatalog.IsScroll(scroll) || !scroll.sold || !IsExactLocalHeld(scroll)) return;
            _mirror.RemoveWatch(scroll);
            try
            {
                ClearRolledHeld(scroll);
                ClearSharedDeskIntent();
                ClearPendingBeltPickup();
                if (_overlayOpen) CloseNativePage(PageCloseReason.ScrollPickedUp, vanillaTransition: IsHeraldScroll(scroll));
                _heldScroll = scroll;
                _deskScroll = null;
                if (!CanUseHeraldInCurrentMode() || (!_model.ChatEnabled && _model.EntryCount == 0)) return;
                if (IsGameplayUiClearForScrollInput())
                    TryOpenNativePage(scroll, null, focusInput: false, announceHeldFailure: false);
                else if (CanPreserveForNativeBelt())
                {
                    // Native belt pickup does not close inventory. Bind now;
                    // a failed attempt stays rolled until the belt-close retry.
                    if (TryOpenNativePage(scroll, null, focusInput: false, announceHeldFailure: false))
                        SuspendNativePage(scroll, belt: true);
                    else
                    {
                        _pendingBeltPickup = scroll;
                        _pendingBeltHand = scroll.held;
                    }
                }
            }
            finally
            {
                // Native pickup already opened its page. No reader lease means
                // the held geometry must be rolled, including disabled chat,
                // external UI, early load or a pending belt retry. The outer
                // pickup capture sends that physical bit; no premature State.
                if (IsExactLocalHeld(scroll) && (!_overlayOpen || !IsHeraldScroll(scroll) || !_nativePage.IsBoundTo(scroll)))
                {
                    if (IsHeraldScroll(scroll))
                        CloseNativePage(PageCloseReason.BindFailed, announceHeldRoll: false);
                    BeginRolledHeld(scroll, announce: false);
                }
            }
        }
        public void OnScrollDrop(ShipItemScroll scroll)
        {
            if (!HeraldScrollCatalog.IsScroll(scroll)) return;
            _mirror.RemoveWatch(scroll);
            ClearRolledHeld(scroll);
            if (_pendingSharedDesk == scroll) ClearSharedDeskIntent();
            if (_pendingBeltPickup == scroll) ClearPendingBeltPickup();
            try
            {
                if (_heraldScrollIds.Contains(scroll.GetInstanceID()))
                    CloseNativePage(PageCloseReason.ScrollDropped, vanillaTransition: true);
            }
            finally
            {
                // Release the local texture lease first. Neither its restored
                // base material nor a previously held roll state is the free pose.
                if (_heldScroll == scroll) _heldScroll = null;
                if (_deskScroll == scroll) _deskScroll = null;
                if (!HeraldScrollCoopProjection.IsRemoteInHand(scroll))
                    HeraldScrollCatalog.RollClosed(scroll);
            }
            RefreshBadges(Time.unscaledTime);
        }

        public bool TryHandleScrollAltActivate(ShipItemScroll scroll)
        {
            if (!HeraldScrollCatalog.IsScroll(scroll) || !scroll.sold || !CanUseHeraldInCurrentMode()) return false;
            // Co-op can replay a remote item action using a temporary local
            // pointer reference. Only the pointer's actual held item may open.
            if (scroll.held != null && !IsExactLocalHeld(scroll)) return false;
            // More than one input adapter can deliver the same native press.
            int scrollId = scroll.GetInstanceID();
            if (_rmbConsumedFrame == Time.frameCount && _rmbConsumedScrollId == scrollId) return true;
            int ground = scroll.held == null ? HeraldScrollCoopProjection.SharedGroundAvailability(scroll) : 0;
            if (ground != 0)
            {
                _rmbConsumedFrame = Time.frameCount;
                _rmbConsumedScrollId = scrollId;
                if (ground != 2 || !HeraldScrollCoopProjection.TryGetSharedGround(scroll, out bool sharedOpen))
                    return true; // unknown route, frozen deck or pending custody
                if (!IsDeskScrollInReach(scroll)) return true;
                if (!sharedOpen && (!IsGameplayUiClearForScrollInput() || (!_model.ChatEnabled && _model.EntryCount == 0)))
                    return true;
                RequestSharedDesk(scroll, !sharedOpen, null, false);
                return true; // do not speculate native page geometry
            }
            if (IsHeraldScroll(scroll))
            {
                _rmbConsumedFrame = Time.frameCount;
                _rmbConsumedScrollId = scrollId;
                // CloseNativePage owns every terminal reader release,
                // including the single physical held roll and its publication.
                CloseNativePage(PageCloseReason.RightClick);
                PlayParchmentLocalAndRemote();
                return true;
            }
            if ((scroll.held == null && !IsDeskScrollInReach(scroll)) || !IsGameplayUiClearForScrollInput() ||
                (!_model.ChatEnabled && _model.EntryCount == 0))
                return false;
            if (!TryOpenNativePage(scroll, null, focusInput: false)) return false;
            _rmbConsumedFrame = Time.frameCount;
            _rmbConsumedScrollId = scrollId;
            return true;
        }

        public bool TryHandleInkClickOnScroll(ShipItemScroll scroll, ShipItemInkSet ink)
        {
            if (!HeraldScrollCatalog.IsScroll(scroll) || ink == null || !scroll.sold || !ink.sold ||
                !CanUseHeraldInCurrentMode() || !CanStartComposing() ||
                (!_model.ChatEnabled && _model.EntryCount == 0))
                return false;
            if (scroll.held != null ? !IsExactLocalHeld(scroll) : !IsDeskScrollInReach(scroll)) return false;
            if (scroll.held == null)
            {
                int ground = HeraldScrollCoopProjection.SharedGroundAvailability(scroll);
                if (ground != 0)
                {
                    if (ground != 2 || !HeraldScrollCoopProjection.TryGetSharedGround(scroll, out bool sharedOpen))
                        return true;
                    if (!sharedOpen)
                        return RequestSharedDesk(scroll, true, ink, _model.ChatEnabled);
                }
            }
            return TryOpenNativePage(scroll, ink, focusInput: _model.ChatEnabled);
        }

        public bool TryHandleScrollWheel(ShipItemScroll scroll, float input)
        {
            if (!_overlayOpen || _overlaySuspendedByExternalUi ||
                !HeraldScrollCatalog.IsScroll(scroll) || !_nativePage.IsBoundTo(scroll) || !IsGameplayUiClearForScrollInput())
                return false;

            // Pointer mode routes wheel via the actual page UV hit test; the
            // native scroll callback must not consume the same gesture again.
            if (!_pointerMode)
            {
                // The native axis also contains continuous key/VR trigger
                // repeats. A desktop wheel detent must remain immediate.
                float mouseWheel = Input.GetAxis("Mouse ScrollWheel");
                if (Mathf.Abs(mouseWheel) > .001f) RouteWheel(scroll, mouseWheel, history: IsComposing);
                else if (GameState.VREnabled &&
                    (Input.GetAxis("Oculus_CrossPlatform_SecondaryIndexTrigger") >= .2f ||
                     Input.GetAxis("Oculus_CrossPlatform_PrimaryIndexTrigger") >= .2f ||
                     GameInput.GetKey(InputName.ScrollUp) || GameInput.GetKey(InputName.ScrollDown)))
                    RouteWheel(scroll, input, history: IsComposing, continuous: true);
            }
            return true;
        }

        private void RouteWheel(ShipItemScroll active, float input, bool history, bool continuous = false)
        {
            if (_wheelHandledThisFrame == Time.frameCount || Mathf.Abs(input) <= 0.001f) return;
            if (continuous && Time.unscaledTime < _nextContinuousWheelAt) return;
            if (continuous) _nextContinuousWheelAt = Time.unscaledTime + .25f;
            _wheelHandledThisFrame = Time.frameCount;
            if (!history)
            {
                CycleVisibleChannel(reverse: input > 0f);
                return;
            }
            if (_parchmentUi.ScrollPage(Mathf.Sign(input)))
            {
                if (!EnsureNativePageOrClose(active)) return;
                _nativePage.BounceArrow(older: input > 0f);
                PlayParchmentLocalAndRemote();
            }
        }

        internal bool IsExactLocalHeld(ShipItemScroll scroll)
        {
            if (!HeraldScrollCatalog.IsScroll(scroll) || scroll.held == null || !scroll.held.gameObject.activeInHierarchy ||
                scroll.held.GetHeldItem() != scroll) return false;
            // Desktop has one local active pointer. VR has one per hand; both
            // own their actual GetHeldItem slot, not a remote visual proxy.
            return GameState.VREnabled || GetLocalHeldShipItem() == scroll;
        }

        internal bool OwnsRolledHeld(ShipItemScroll scroll)
        {
            bool exactPair = scroll != null && scroll.held != null && _rolledHeld.Contains(scroll, scroll.held);
            return HeraldScrollContent.HoldsRollLease(exactPair, exactPair,
                IsExactLocalHeld(scroll), GameState.playing, GameState.currentlyLoading);
        }

        private bool RequestSharedDesk(ShipItemScroll scroll, bool open, ShipItemInkSet ink, bool focusInput)
        {
            if (_pendingSharedDesk == scroll && Time.unscaledTime < _pendingSharedDeadline &&
                HeraldScrollCoopProjection.SharedGroundRequestResult(scroll, _pendingSharedToken) == 1) return true;
            ClearSharedDeskIntent();
            ulong token = HeraldScrollCoopProjection.RequestSharedGround(scroll, open);
            if (token == 0) return false;
            _pendingSharedToken = token;
            _pendingSharedDesk = scroll;
            _pendingSharedOpen = open;
            _pendingSharedInk = ink;
            _pendingSharedFocus = focusInput;
            _pendingSharedDeadline = Time.unscaledTime + 3f;
            return true;
        }

        private void ClearSharedDeskIntent()
        {
            _pendingSharedDesk = null;
            _pendingSharedInk = null;
            _pendingSharedFocus = false;
            _pendingSharedDeadline = 0f;
            _pendingSharedToken = 0;
        }

        private void MaintainSharedDeskIntent()
        {
            var scroll = _pendingSharedDesk;
            if (scroll == null) { ClearSharedDeskIntent(); return; }
            bool reached = IsDeskScrollInReach(scroll);
            bool current = Time.unscaledTime <= _pendingSharedDeadline && CanUseHeraldInCurrentMode();
            bool ready = HeraldScrollCoopProjection.SharedGroundAvailability(scroll) == 2;
            bool known = HeraldScrollCoopProjection.TryGetSharedGround(scroll, out bool accepted);
            if (!reached || !current || !ready || !known) { ClearSharedDeskIntent(); return; }
            bool desired = _pendingSharedOpen;
            int receipt = HeraldScrollCoopProjection.SharedGroundRequestResult(scroll, _pendingSharedToken);
            if (!HeraldScrollContent.CanCompleteSharedDeskIntent(scroll == _pendingSharedDesk,
                reached, desired, accepted, known, current, receipt))
            {
                // A public open received from another sailor cannot activate
                // our editor. Only wait while this exact local token is pending.
                if (receipt != 1) ClearSharedDeskIntent();
                return;
            }
            var ink = _pendingSharedInk;
            bool focus = _pendingSharedFocus;
            ClearSharedDeskIntent();
            if (!desired)
            {
                ReleaseSharedDesk(scroll);
                return;
            }
            if (IsGameplayUiClearForScrollInput() && (_model.ChatEnabled || _model.EntryCount > 0) &&
                !IsHeraldScroll(scroll))
                TryOpenNativePage(scroll, ink, focus);
        }

        private void ClearPendingBeltPickup()
        {
            _pendingBeltPickup = null;
            _pendingBeltHand = null;
        }

        private void ResumePendingBeltPickup()
        {
            var scroll = _pendingBeltPickup;
            if (scroll == null || _pendingBeltHand == null || scroll.held != _pendingBeltHand || !IsExactLocalHeld(scroll))
            {
                ClearPendingBeltPickup();
                return;
            }
            if (_overlayOpen) { ClearPendingBeltPickup(); return; }
            if (!IsGameplayUiClearForScrollInput()) return;
            ClearPendingBeltPickup();
            TryOpenNativePage(scroll, null, focusInput: false);
        }

        private void BeginRolledHeld(ShipItemScroll scroll, bool announce = true)
        {
            bool alreadyRolled = OwnsRolledHeld(scroll);
            if (!IsExactLocalHeld(scroll) || !HeraldScrollCatalog.RollClosed(scroll)) return;
            MaintainRolledHeld(); // discard stale pointers before claiming one of two slots
            if (!_rolledHeld.TrySet(scroll, scroll.held)) return;
            if (announce && !alreadyRolled) PublishHeldScrollChange(scroll, "herald-roll");
        }

        private void ClearRolledHeld(ShipItemScroll scroll = null)
        {
            if (ReferenceEquals(scroll, null)) _rolledHeld.Clear();
            else _rolledHeld.Remove(scroll);
        }

        private void PublishHeldScrollChange(ShipItemScroll scroll, string reason)
        {
            if (CoopModBridge.IsInSession && CanUseHeraldInCurrentMode() && IsExactLocalHeld(scroll))
                HeraldScrollCoopProjection.NotifyHeldChange(scroll, reason);
        }

        internal void ReassertRolledHeld(ShipItemScroll scroll)
        {
            if (OwnsRolledHeld(scroll)) HeraldScrollCatalog.RollClosed(scroll);
        }

        private void MaintainRolledHeld()
        {
            for (int i = 0; i < HeraldHeldRollLeases<ShipItemScroll, GoPointer>.Capacity; i++)
            {
                ShipItemScroll scroll = _rolledHeld.ItemAt(i);
                if (!OwnsRolledHeld(scroll)) _rolledHeld.RemoveAt(i);
                else ReassertRolledHeld(scroll);
            }
        }

        public void Tick()
        {
            UpdatePointerDrain();
            if (!Application.isFocused)
                ReleasePointerMode();
            RestoreCursorAfterModalIfReady();
            IsComposingFast = IsComposing;

            ReconcileSessionState();

            if (!CanUseHeraldInCurrentMode())
            {
                _mirror.Clear();
                _publicPages.Clear();
                MaintainRolledHeld();
                ClearPendingBeltPickup();
                CloseNativePage(PageCloseReason.NotPlaying);
                _heldScroll = null;
                _deskScroll = null;
                if (_unreadBadges.Count > 0) DestroyAllBadges();
                CoopRuntimeInterop.UpdateInputCapture(overlayOpen: false, composing: false, consumedEscapeThisFrame: false);
                return;
            }

            ResumePendingBeltPickup();
            MaintainSharedDeskIntent();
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

            if (_heldScroll != null && !IsExactLocalHeld(_heldScroll))
            {
                if (IsHeraldScroll(_heldScroll)) CloseNativePage(PageCloseReason.HandLost);
                _heldScroll = null;
            }

            if (_deskScroll != null && (_deskScroll.held != null || !IsDeskScrollInReach(_deskScroll)))
                CloseNativePage(PageCloseReason.DeskOutOfReach);
            else if (_deskScroll != null)
            {
                if (HeraldScrollCoopProjection.TryGetSharedGround(_deskScroll, out bool sharedOpen))
                {
                    if (!sharedOpen) ReleaseSharedDesk(_deskScroll);
                }
                else ReleaseRetiredSharedDesk(_deskScroll);
            }

            ShipItemScroll active = ResolveActiveHeraldScroll();
            bool readingHerald = active != null && _heraldScrollIds.Contains(active.GetInstanceID());

            if (readingHerald && now >= _nextProximityAt)
            {
                _nextProximityAt = now + ProximityPollSeconds;
                bool prevInk = _hasInkNearby;
                bool prevTotem = _hasTotemNearby;
                ProbeNearbyItems();
                if (_overlayOpen && (prevInk != _hasInkNearby || prevTotem != _hasTotemNearby))
                    _parchmentUiDirty = true;
                if (_overlayOpen && TryResolveLocalObserverRealPos(out Pos3D pollPos))
                {
                    ChatRegionKind reg = HeraldChatEngine.ClassifyRegion(pollPos);
                    if (reg != _lastOverlayRegion)
                    {
                        _lastOverlayRegion = reg;
                        _parchmentUiDirty = true;
                    }
                }
            }

            if (_overlayOpen)
                TickNativePage(active, now);
            else
                PublishInput(false);

            _mirror.Tick(now);
            TickPublicPages(now);

            if (now >= _nextBadgeAt)
            {
                _nextBadgeAt = now + BadgePollSeconds;
                RefreshBadges(now);
            }
        }

        internal void ReleaseObserverPage(ShipItemScroll scroll)
        {
            _mirror.RemoveWatch(scroll);
            _publicPages.Release(scroll);
        }

        internal void BeginMirrorWatchScan() => _mirror.BeginWatchScan();
        internal void ObserveMirrorWatch(ShipItemScroll scroll) => _mirror.ObserveVisible(scroll);
        internal void EndMirrorWatchScan() => _mirror.EndWatchScan();
        internal void RemoveMirrorWatch(ShipItemScroll scroll) => _mirror.RemoveWatch(scroll);
        internal bool TryGetMirrorTexture(ShipItemScroll scroll, out Texture texture) =>
            _mirror.TryGetMirrorTexture(scroll, out texture);
        internal bool TryGetExistingMirrorTexture(ShipItemScroll scroll, out Texture texture) =>
            _mirror.TryGetMirrorTexture(scroll, out texture, allowBake: false);

        internal void ReapplyObserverPage(ShipItemScroll scroll)
        {
            if (_sessionActive && GameState.playing && !GameState.currentlyLoading)
                _publicPages.ReapplyExisting(scroll, this, _nativePage);
            else _publicPages.Release(scroll);
        }


        internal void RestoreObserverAfterReader(ShipItemScroll scroll)
        {
            // Called only after local reader geometry/texture release. A true
            // shared desk may stay physically open; never retain its private RT.
            if (_sessionActive && CanUseHeraldInCurrentMode() && scroll != null &&
                HeraldScrollCoopProjection.TryGetSharedGround(scroll, out bool sharedOpen) && sharedOpen)
                _publicPages.RestoreAfterReader(scroll, _model, _bridge, this, _nativePage);
            else
                _publicPages.Release(scroll);
        }

        private void TickPublicPages(float now)
        {
            if (_sessionActive)
                _publicPages.Tick(now, _model, _bridge, this, _nativePage);
        }

        public void LateTick()
        {
            MaintainRolledHeld();
            if (!_overlayOpen) return;

            ShipItemScroll active = ResolveActiveHeraldScroll();
            if (active == null) return;
            if (_overlaySuspendedByExternalUi)
            {
                if ((_overlaySuspendedForBelt && CanPreserveForNativeBelt()) || IsExactLocalHeld(active))
                    EnsureSuspendedHeldVisual(active);
                return;
            }
            EnsureNativePageOrClose(active);
        }

        public void Clear()
        {
            _mirror.Clear();
            _publicPages.Clear();
            ClearPendingBeltPickup();
            CloseNativePage(PageCloseReason.Reset, announceHeldRoll: false);
            ClearRolledHeld();
            _draftsByTab.Clear();
            _activeUiTab = HeraldUiTab.World;
            DestroyAllBadges();
            HeraldItemTracker.Clear();
            CoopRuntimeInterop.ResetSessionCache();
            _heldScroll = null;
            _deskScroll = null;
            _hasInkNearby = false;
            _hasTotemNearby = false;
            _nearbyInkItemId = 0u;
            _nearbyTotemItemId = 0u;
            _p2pHostEngine = null;
            _cachedPointer = null;
            _sessionActive = false;
            _topology = CoopModBridge.TopologyOffline;
            _localNetId = 0u;
            _isWorldAuthority = false;
            _transportMode = HeraldTransportMode.Solo;
            _beltHandoffFrame = -1;
            _nextContinuousWheelAt = 0f;
            _historyRetriesRemaining = 0;
            _reconcilePendingSince = -1f;
            _peerMeshHistoryWindowUntil = 0f;
            _peerMeshSenderPos.Clear();
            _mergedMeshHistorySenders.Clear();
            _model.Reset();
            IsComposingFast = false;
        }

        public void Dispose()
        {
            _parchmentUi.TabSelected -= OnOverlayTabSelected;

            _parchmentUi.SubmitRequested -= OnOverlaySubmitRequested;
            _parchmentUi.DraftChanged -= OnOverlayDraftChanged;
            _parchmentUi.ComposingFocusChanged -= OnOverlayFocusChanged;
            _parchmentUi.InputEscapeConsumed -= OnOverlayInputEscapeConsumed;

            if (_bridge != null)
            {
                _bridge.SessionStarted -= OnSessionStarted;
                _bridge.SessionEnded -= OnSessionEnded;
            }
            Clear();
            _mirror.Dispose(); // shared painter uses parchment assets, retire before UI disposal
            _parchmentUi.Dispose();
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
                    currentlyReadingHerald: false);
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
                _model.MergePeerMeshHistory(filtered.ToArray(), currentlyReadingHerald: false);
            }
            else
            {
                return;
            }

            _beltHandoffFrame = -1;
            _nextContinuousWheelAt = 0f;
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
            bool pageVisible = IsReadingHeraldActive;
            bool inTab = pageVisible && HeraldChatModel.InViewChannel(deliver.Entry, GetViewChannel());
            bool readingLatest = inTab && _parchmentUi.IsAtLatest;
            HeraldChatModel.IncomingOutcome outcome = _model.ApplyIncoming(
                deliver.IsNotice, deliver.Entry, _localNetId, currentlyReadingHerald: false, Time.unscaledTime);
            if (readingLatest)
                MarkVisibleChannelRead();

            if (pageVisible)
            {
                if (_overlayOpen && !_overlaySuspendedByExternalUi)
                {
                    _parchmentUiDirty = true;
                    RefreshParchmentUi(forceRebuild: false);
                    if (!deliver.IsNotice && inTab && outcome != HeraldChatModel.IncomingOutcome.None)
                        _parchmentUi.NotifyNewMessageArrived();
                }
                else
                {
                    RenderActiveSurface();
                }
            }

            if (outcome == HeraldChatModel.IncomingOutcome.NewRemoteMessage)
            {
                bool isSelf = _localNetId != 0u && deliver.Entry.SenderNetId == _localNetId;
                if (!isSelf)
                    NotifyIncomingDispatch();
            }
            RefreshBadges(Time.unscaledTime);
        }

        private void NotifyIncomingDispatch()
        {
            float now = Time.unscaledTime;
            bool soundAllowed = EnableSoundAlerts == null || EnableSoundAlerts();
            if (soundAllowed && now - _lastAlertSoundAt >= SoundAlertCooldownSec && HasOwnedScrollAvailable())
            {
                _lastAlertSoundAt = now;
                try { if (UISoundPlayer.instance != null) UISoundPlayer.instance.PlayParchmentSound(); } catch { }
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

        private void SendChatTextInternal(string text, ChatChannel channel)
        {
            ProbeNearbyItems();
            ChatMediumKind medium = (_hasInkNearby && _hasTotemNearby) ? ChatMediumKind.ScrollWithInkAndTotem
                : _hasTotemNearby ? ChatMediumKind.ScrollWithTotem
                : _hasInkNearby ? ChatMediumKind.ScrollWithInk
                : ChatMediumKind.Scroll;

            if (!_sessionActive)
            {
                long utcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                string soloText = HeraldChatEngine.SanitizeText(text, _model.MaxComposeChars);
                if (soloText.Length > 0)
                {
                    bool hasPos = TryResolveLocalObserverRealPos(out Pos3D realPos);
                    ChatRegionKind soloRegion = hasPos ? HeraldChatEngine.ClassifyRegion(realPos) : ChatRegionKind.Unknown;
                    var soloEntry = new ChatEntryDto
                    {
                        MessageId = _model.AllocatePeerMeshMessageId(1u, utcMs),
                        ServerUtcMs = utcMs,
                        GameDay = Math.Max(0, GameState.day),
                        GameTimeOfDay = HeraldChatEngine.NormalizeTimeOfDay(Sun.sun != null ? Sun.sun.globalTime : 10f),
                        SenderNetId = 1u,
                        SenderName = "Captain",
                        SenderRegion = (byte)soloRegion,
                        Channel = (byte)channel,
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
            if (_overlayOpen && !_overlaySuspendedByExternalUi)
                RefreshParchmentUi(forceRebuild: false);
            else
                RenderActiveSurface();
        }

        private void SubmitPeerMeshRelay(ChatChannel channel, ChatMediumKind medium, string text)
        {
            if (channel == ChatChannel.Crew)
            {
                _model.SetNotice("Crew channel is unavailable in this session.", Time.unscaledTime, 4f);
                return;
            }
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
                Channel = (byte)channel,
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

        private bool IsDeskScrollInReach(ShipItemScroll scroll)
        {
            Transform observer = CoopRuntimeInterop.ResolveLocalObserverTransform(_bridge);
            return scroll != null && scroll.sold && scroll.held == null &&
                !HeraldScrollCoopProjection.IsRemoteInHand(scroll) &&
                observer != null && (scroll.transform.position - observer.position).sqrMagnitude <= DeskMaxDistanceSq;
        }

        private bool TryOpenNativePage(ShipItemScroll scroll, ShipItemInkSet ink, bool focusInput, bool announceHeldFailure = true)
        {
            if (!HeraldScrollCatalog.IsScroll(scroll) ||
                (scroll.held != null ? !IsExactLocalHeld(scroll) : !IsDeskScrollInReach(scroll))) return false;
            CloseNativePage(PageCloseReason.SwitchingScroll, sameHeldRebind: scroll);
            if (scroll.held == null)
                _deskScroll = scroll;
            else
                _heldScroll = scroll;
            _heraldScrollIds.Add(scroll.GetInstanceID());
            _overlayOpen = true;
            // Capture intended shared desk before any bind/renderer operation
            // can fail, so terminal cleanup hands the actual leaf back.
            _deskShared = scroll.held == null &&
                HeraldScrollCoopProjection.TryGetSharedGround(scroll, out bool sharedOpen) && sharedOpen;
            try
            {
                ProbeNearbyItems(preferredInk: ink);
                if (!TryPresentNativePage(scroll))
                {
                    CloseNativePage(PageCloseReason.BindFailed, announceHeldRoll: announceHeldFailure);
                    return false;
                }
            }
            catch (Exception e)
            {
                _log?.LogWarning("[HeraldChat] Could not acquire the scroll reader: " + e.Message);
                CloseNativePage(PageCloseReason.BindFailed, announceHeldRoll: announceHeldFailure);
                return false;
            }

            ClearPendingBeltPickup();
            if (OwnsRolledHeld(scroll))
            {
                ClearRolledHeld(scroll);
                PublishHeldScrollChange(scroll, "herald-unroll");
            }
            TraceScrollPresentation("opened", scroll);
            MarkVisibleChannelRead();
            _model.SnapToLatest();
            if (focusInput) _parchmentUi.FocusInput();
            PublishInput(IsComposing);
            RefreshBadges(Time.unscaledTime);
            PlayParchmentLocalAndRemote();
            return true;
        }

        private bool TryPresentNativePage(ShipItemScroll scroll)
        {
            try
            {
                _mirror.EndReader();
                _mirror.RemoveWatch(scroll);
                _publicPages.Release(scroll); // local interactive reader takes precedence over passive texture
                RefreshParchmentUi(forceRebuild: true);
                bool desk = scroll == _deskScroll;
                bool? sharedOpen = desk && HeraldScrollCoopProjection.TryGetSharedGround(scroll, out bool accepted)
                    ? (bool?)accepted : null;
                if (!_nativePage.Bind(scroll, desk: desk, renderedTexture: _parchmentUi.PageTexture,
                    authoritativeSharedOpen: sharedOpen))
                    return false;
                _nativePage.UpdateArrows(_parchmentUi.CanScrollOlder, _parchmentUi.CanScrollNewer);
                return true;
            }
            catch (Exception e)
            {
                _log?.LogWarning("[HeraldChat] Could not render the native scroll page: " + e.Message);
                return false;
            }
        }

        private bool EnsureNativePageOrClose(ShipItemScroll scroll)
        {
            try
            {
                if (_nativePage.IsBoundTo(scroll) &&
                    _nativePage.EnsurePresentation(_parchmentUi.CanScrollOlder, _parchmentUi.CanScrollNewer))
                    return true;
            }
            catch (Exception e)
            {
                // A renderer mutation can throw before returning false. Follow the
                // same rebind/close path so a dead page cannot keep gameplay input.
                _log?.LogWarning("[HeraldChat] Could not update the native scroll page: " + e.Message);
            }
            if (TryPresentNativePage(scroll))
            {
                TraceScrollPresentation("rebound", scroll);
                return true;
            }
            CloseNativePage(PageCloseReason.RendererUnavailable);
            return false;
        }

        private void TraceScrollPresentation(string action, ShipItemScroll scroll)
        {
            _log?.LogDebug("[HeraldChat] Scroll " + action + " frame=" + Time.frameCount +
                " item=" + (scroll != null ? scroll.GetInstanceID() : 0) +
                " transport=" + _transportMode);
        }

        internal void ReleaseRemoteDesk(ShipItemScroll scroll)
        {
            if (scroll != null && _deskScroll == scroll)
                CloseNativePage(PageCloseReason.ScrollPickedUp, vanillaTransition: true);
        }

        internal void ReleaseSharedDesk(ShipItemScroll scroll)
        {
            if (scroll != null && _deskScroll == scroll)
                CloseNativePage(PageCloseReason.RightClick, vanillaTransition: true);
        }

        internal bool ReleaseRetiredSharedDesk(ShipItemScroll scroll)
        {
            if (!_deskShared || scroll == null || _deskScroll != scroll) return false;
            ReleaseSharedDesk(scroll);
            return true;
        }

        private void CloseNativePage(PageCloseReason reason, bool vanillaTransition = false,
            ShipItemScroll sameHeldRebind = null, bool announceHeldRoll = true)
        {
            _mirror.EndReader(); // stop private output before releasing physical/UI lease
            bool wasOpen = _overlayOpen;
            ShipItemScroll oldHeld = _heldScroll; // exact old reader, not the incoming pickup/rebind
            bool rollHeld = HeraldScrollContent.ShouldRollTerminalHeldReader(
                wasOpen && IsHeraldScroll(oldHeld), IsExactLocalHeld(oldHeld), vanillaTransition,
                oldHeld != null && oldHeld == sameHeldRebind);
            ShipItemScroll oldSharedDesk = _deskShared ? _deskScroll : null;
            _deskShared = false;
            ClearSharedDeskIntent();
            ClearPendingBeltPickup();
            _overlayOpen = false;
            try
            {
                if (wasOpen)
                {
                    TraceScrollPresentation("closed:" + reason, _deskScroll != null ? _deskScroll : _heldScroll);
                    try { SaveCurrentTabDraft(); }
                    finally { _parchmentUi.Hide(preserveDraft: true); }
                }
            }
            finally
            {
                try { ReleasePointerMode(); }
                finally
                {
                    try { _nativePage.Restore(vanillaTransition); }
                    finally
                    {
                        _heraldScrollIds.Clear();
                        _deskScroll = null;
                        _overlaySuspendedByExternalUi = false;
                        _overlaySuspendedForBelt = false;
                        try
                        {
                            if (rollHeld) BeginRolledHeld(oldHeld, announce: announceHeldRoll);
                        }
                        finally
                        {
                            try { PublishInput(false); }
                            finally
                            {
                                if (reason != PageCloseReason.Reset && reason != PageCloseReason.NotPlaying && !vanillaTransition)
                                {
                                    if (oldSharedDesk != null) HeraldScrollCatalog.ProjectAcceptedGroundPresentation(oldSharedDesk);
                                    RestoreObserverAfterReader(oldSharedDesk);
                                }
                            }
                        }
                    }
                }
            }
        }

        private static void PublishInput(bool typing)
        {
            IsComposingFast = typing;
            CoopRuntimeInterop.UpdateInputCapture(overlayOpen: Active?.OwnsPointerInput == true, composing: typing,
                consumedEscapeThisFrame: IsEscapeConsumedThisFrame());
        }

        // Tab remains a native belt shortcut even if the Herald pointer or
        // composer temporarily owns gameplay input. An IME candidate retains
        // its own controls; do not steal Tab from it to open the belt.
        internal void PrepareNativeBeltInput()
        {
            if (!SuppressGameplayFast || !IsReadingHeraldActive || !CanStartComposing() || _parchmentUi.ImeOwnsControls) return;
            _beltHandoffFrame = Time.frameCount;
            SaveCurrentTabDraft();
            ReleasePointerMode();
            _parchmentUi.BlurInput();
            if (_releasePointerClicks && !Input.GetMouseButton(0) && !Input.GetMouseButton(1) && !Input.GetMouseButton(2))
            {
                _releasePointerClicks = false;
                _mouseReleasedAt = -1;
            }
            PublishInput(false);
        }

        private static bool CanPreserveForNativeBelt()
        {
            if (!GameState.playing || GameState.currentlyLoading || !HeraldHarmonyPatches.IsNativeBeltOpen()) return false;
            // StartMenu.menuEnabled is a title/startup flag, not the current pause UI:
            // it can still be true with a live held item and the native belt open.
            // GameToSettings closes PlayerNeedsUI before pausing; also reject a
            // frozen game or an actual Co-op modal without dropping the belt's page.
            bool otherNative = Time.timeScale <= 0f || StartMenu.islandMenuEnabled || GameState.inPortMissionList ||
                (EconomyUI.instance != null && EconomyUI.instance.uiActive) ||
                (CurrencyExchangeUI.instance != null && CurrencyExchangeUI.instance.uiActive);
            // A simultaneous real Co-op modal/pause/other mod must still revoke
            // the visual lease just as before; only the ordinary belt is special.
            bool external = CoopRuntimeInterop.IsExternalCoopUiBlockingContinue() ||
                CoopRuntimeInterop.IsWorldGameplayPaused() || CoopRuntimeInterop.IsMoneyHandOffering();
            return HeraldScrollContent.CanPreserveBeltPage(nativeBelt: true, otherNativeModal: otherNative, externalModal: external);
        }

        private void SuspendNativePage(ShipItemScroll active, bool belt)
        {
            _mirror.EndReader(); // a preserved visual is not an active sharing lease
            _overlaySuspendedByExternalUi = true;
            _overlaySuspendedForBelt = belt;
            try
            {
                SaveCurrentTabDraft();
                TraceScrollPresentation(belt ? "suspended:inventory-belt" : "suspended:external-ui", active);
                ReleasePointerMode();
                bool held = IsExactLocalHeld(active);
                if (belt || HeraldScrollContent.CanKeepSuspendedHeldVisual(held, _nativePage.IsBoundTo(active)))
                {
                    // Suspend controls, not the valid local physical page.
                    // Hiding/restoring the latter exposes native fallback art
                    // and leaves an unwanted open held sheet in front of us.
                    _parchmentUi.BlurInput();
                    _parchmentUi.TickVisuals();
                }
                else if (held)
                    CloseNativePage(PageCloseReason.SuspendFailed);
                else
                {
                    _parchmentUi.Hide(preserveDraft: true);
                    _nativePage.Restore();
                    if (_deskShared)
                    {
                        HeraldScrollCatalog.ProjectAcceptedGroundPresentation(active);
                        RestoreObserverAfterReader(active);
                    }
                }
            }
            catch (Exception e)
            {
                _log?.LogWarning("[HeraldChat] Could not suspend the native scroll page: " + e.Message);
                CloseNativePage(PageCloseReason.SuspendFailed);
            }
            finally { PublishInput(false); }
        }

        private void EnsureSuspendedHeldVisual(ShipItemScroll active)
        {
            // Do not invoke TryPresentNativePage or re-open controls under a
            // foreign modal. A still valid existing visual can repair itself;
            // otherwise end the local reader and roll the exact held scroll.
            try
            {
                if (_nativePage.IsBoundTo(active))
                {
                    Texture texture = _parchmentUi.PageTexture;
                    // A RenderTexture object can survive GPU backing loss.
                    // TickVisuals recreates/paints it without focusing input.
                    if (texture == null)
                    {
                        _parchmentUi.TickVisuals();
                        texture = _parchmentUi.PageTexture;
                    }
                    if (_nativePage.HasLiveTexture(texture) &&
                        _nativePage.EnsurePresentation(_parchmentUi.CanScrollOlder, _parchmentUi.CanScrollNewer)) return;
                }
            }
            catch (Exception e) { _log?.LogWarning("[HeraldChat] Suspended held page unavailable: " + e.Message); }
            CloseNativePage(PageCloseReason.SuspendFailed);
        }

        private void TickNativePage(ShipItemScroll active, float now)
        {
            if (active == null || GameState.sleeping || GameState.inBed != null ||
                BoatCamera.on || GameState.currentShipyard != null)
            {
                CloseNativePage(PageCloseReason.ViewUnavailable);
                return;
            }

            if (!CanContinueComposing())
            {
                // The native belt cursor menu coexists with the physical page.
                // Preserve the actual texture lease, history and draft while
                // it is open, but do not route any Herald typing or clicks.
                bool nativeBelt = CanPreserveForNativeBelt();
                // A native cargo/mission pane can return to inventory without
                // closing PlayerNeedsUI. Restore the same reading lease only
                // once the belt is again the sole modal and the item is valid.
                if (nativeBelt && _overlaySuspendedByExternalUi && !_overlaySuspendedForBelt)
                {
                    _overlaySuspendedByExternalUi = false;
                    if (!_nativePage.IsBoundTo(active) && !TryPresentNativePage(active))
                    {
                        CloseNativePage(PageCloseReason.ResumeFailed);
                        return;
                    }
                }
                bool belt = nativeBelt && _nativePage.IsBoundTo(active);
                if (!_overlaySuspendedByExternalUi || (_overlaySuspendedForBelt && !belt))
                    SuspendNativePage(active, belt);
                if (_overlaySuspendedForBelt || (_overlayOpen && IsExactLocalHeld(active)))
                    EnsureSuspendedHeldVisual(active);
                return;
            }

            if (_overlaySuspendedByExternalUi)
            {
                bool preserved = (_overlaySuspendedForBelt || IsExactLocalHeld(active)) && _nativePage.IsBoundTo(active);
                _overlaySuspendedByExternalUi = false;
                _overlaySuspendedForBelt = false;
                if (!preserved && !TryPresentNativePage(active))
                {
                    CloseNativePage(PageCloseReason.ResumeFailed);
                    return;
                }
                // Apply messages/draft updates accumulated while the belt was
                // open without reopening the composer or taking cursor ownership.
                _parchmentUiDirty = true;
                TraceScrollPresentation("resumed", active);
            }
            if (!EnsureNativePageOrClose(active)) return;
            // Raw desktop RMB is needed while composing or owning the pointer:
            // Harmony intentionally suppresses the native gameplay input then.
            if ((OwnsPointerInput || IsComposing) && !GameState.VREnabled && Input.GetMouseButtonDown(1) && !_parchmentUi.ImeOwnsControls &&
                TryHandleScrollAltActivate(active)) return;
            TickPointerMode(active);
            bool typing = IsComposing;
            if (typing != _lastOverlayInputFocused)
            {
                _lastOverlayInputFocused = typing;
                _parchmentUiDirty = true;
            }

            bool noticeVisible = !string.IsNullOrEmpty(_model.NoticeText) && now <= _model.NoticeUntilSec;
            if (noticeVisible != _lastOverlayNoticeVisible)
            {
                _lastOverlayNoticeVisible = noticeVisible;
                _parchmentUiDirty = true;
            }

            if (_activeUiTab == HeraldUiTab.Letters && !_model.AllowCrewChannel)
                OnOverlayTabSelected(HeraldUiTab.World);

            // History retains keyboard paging in reader/cursor/compose mode.
            // IME candidate navigation has priority over page shortcuts.
            if (!_parchmentUi.ImeOwnsControls)
            {
                if (Input.GetKeyDown(KeyCode.PageUp)) RouteWheel(active, 1f, history: true);
                else if (Input.GetKeyDown(KeyCode.PageDown)) RouteWheel(active, -1f, history: true);
                else if (typing && !_pointerMode && !GameState.VREnabled)
                    RouteWheel(active, Input.GetAxis("Mouse ScrollWheel"), history: true);
            }

            if (!typing)
            {
                if (Input.GetKeyDown(KeyCode.Escape) && !ConsumedEscapeThisFrame && CanStartComposing())
                {
                    _escapeConsumedFrame = Time.frameCount;
                    CloseNativePage(PageCloseReason.Escape);
                    PlayParchmentLocalAndRemote();
                    return;
                }
                if (!_pointerMode && active == _deskScroll && !GameState.VREnabled)
                {
                    if (_cachedPointer == null)
                        _cachedPointer = UnityEngine.Object.FindObjectOfType<GoPointer>();
                    // Only route ordinary gameplay wheel input when pointed at the desk scroll.
                    if (_cachedPointer != null &&
                        (_cachedPointer.GetHeldItem() == null || _cachedPointer.GetHeldItem() is ShipItemInkSet) &&
                        _cachedPointer.GetPointedAtItem() == active)
                    {
                        float wheel = Input.GetAxis("Mouse ScrollWheel");
                        if (Mathf.Abs(wheel) > 0.001f) TryHandleScrollWheel(active, wheel);
                    }
                }

                if ((Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) &&
                         _overlayEnterConsumedFrame != Time.frameCount && CanStartComposing())
                {
                    TryBeginComposing(now);
                }
            }

            try
            {
                if (_parchmentUiDirty)
                    RefreshParchmentUi(forceRebuild: false);
                _parchmentUi.TickVisuals();
            }
            catch (Exception e)
            {
                _log?.LogWarning("[HeraldChat] Could not render the scroll: " + e.Message);
                CloseNativePage(PageCloseReason.RendererUnavailable);
                return;
            }
            if (_parchmentUi.IsAtLatest && _model.CountUnread(GetViewChannel()) > 0)
            {
                MarkVisibleChannelRead();
                _parchmentUiDirty = true;
                RefreshBadges(now);
            }
            if (!EnsureNativePageOrClose(active)) return;
            PublishInput(IsComposing);
        }

        private string FormatPointerHint()
        {
            if (GameState.VREnabled) return "";
            return _pointerMode ? "MMB Look" : "MMB Cursor";
        }

        private Vector2? ResolveImeCandidateAnchor(Vector2 pageUv)
        {
            Camera camera = CoopRuntimeInterop.PickRenderCamera();
            return _nativePage.TryScreenAnchor(camera, pageUv, out Vector2 position) ? position : (Vector2?)null;
        }

        private void TickPointerMode(ShipItemScroll active)
        {
            if (!Application.isFocused || GameState.VREnabled || !_nativePage.IsBoundTo(active))
            {
                ReleasePointerMode();
                return;
            }

            if (Input.GetMouseButtonDown(2) && !_parchmentUi.ImeOwnsControls && CanStartComposing())
            {
                if (_pointerMode) ReleasePointerMode();
                else AcquirePointerMode();
            }

            if (!_pointerMode) return;
            if (Input.GetKeyDown(KeyCode.Escape) && !IsComposing && !ConsumedEscapeThisFrame)
            {
                _escapeConsumedFrame = Time.frameCount;
                ReleasePointerMode();
                return;
            }

            if (_parchmentUi.ImeOwnsControls) return;
            bool click = Input.GetMouseButtonDown(0);
            float wheel = Input.GetAxis("Mouse ScrollWheel");
            if (!click && Mathf.Abs(wheel) <= 0.001f) return;
            Camera camera = CoopRuntimeInterop.PickRenderCamera();
            if (!_nativePage.TryPointerUv(camera, Input.mousePosition, out Vector2 uv)) return;
            if (click)
            {
                HeraldPageClickAction hit = _parchmentUi.TryClickPage(uv);
                if (hit == HeraldPageClickAction.Composer)
                {
                    if (IsComposing)
                        _parchmentUi.FocusInput();
                    else if (CanStartComposing())
                        TryBeginComposing(Time.unscaledTime);
                }
                else if (hit == HeraldPageClickAction.SendSeal)
                {
                    string draft = _parchmentUi.CurrentDraft;
                    if (!string.IsNullOrWhiteSpace(draft))
                        OnOverlaySubmitRequested(draft);
                    else if (IsComposing)
                        OnOverlaySubmitRequested("");
                    else if (CanStartComposing())
                        TryBeginComposing(Time.unscaledTime);
                }
            }
            if (Mathf.Abs(wheel) > 0.001f) RouteWheel(active, wheel, history: _parchmentUi.IsHistoryArea(uv) || IsComposing);
        }

        private void TryBeginComposing(float now)
        {
            ProbeNearbyItems();
            if (!_model.ChatEnabled)
                _model.SetNotice("Herald disabled by server.", now, 4f);
            else if (_model.RequireInkSet && !_hasInkNearby)
                _model.SetNotice("Keep an Ink Set nearby to write.", now, 4f);
            else
            {
                _overlayEnterConsumedFrame = Time.frameCount;
                _parchmentUi.FocusInput();
            }
            _parchmentUiDirty = true;
        }

        private void AcquirePointerMode()
        {
            if (_pointerMode || _restoreCursorAfterModal || GameState.inCursorMenu ||
                CoopRuntimeInterop.IsExternalCoopUiBlockingStart())
                return;
            _previousCursorLock = Cursor.lockState;
            _previousCursorVisible = Cursor.visible;
            _previousMouseLook = MouseLook.MouseLookIsEnabled();
            _pointerMode = true;
            _releasePointerClicks = false;
            MouseLook.ToggleMouseLook(false);
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            _parchmentUiDirty = true;
            PublishInput(IsComposing);
        }

        public void HandleLostFocus()
        {
            _mirror.Clear();
            ReleasePointerMode();
            if (IsComposing) _parchmentUi.BlurInput();
            PublishInput(false);
        }

        private void ReleasePointerMode()
        {
            if (!_pointerMode) return;
            _pointerMode = false;
            // Keep routing mouse releases to Herald until all buttons have been up for a frame.
            _releasePointerClicks = true;
            _mouseReleasedAt = -1;
            _parchmentUiDirty = true;
            if (ExternalUiOwnsCursor())
                _restoreCursorAfterModal = GameState.playing;
            else
                RestorePriorCursor();
            PublishInput(IsComposing);
        }

        private static bool ExternalUiOwnsCursor()
            => GameState.inCursorMenu || CoopRuntimeInterop.IsExternalCoopUiBlockingContinue();

        private void RestoreCursorAfterModalIfReady()
        {
            if (!_restoreCursorAfterModal) return;
            if (!GameState.playing || GameState.currentlyLoading)
            {
                _restoreCursorAfterModal = false;
                return;
            }
            if (ExternalUiOwnsCursor()) return;
            _restoreCursorAfterModal = false;
            if (MouseLook.MouseLookIsEnabled()) return;
            // Do not clobber cursor settings the external modal already restored itself.
            if (Cursor.lockState == CursorLockMode.None && Cursor.visible)
                RestorePriorCursor();
            else if (_previousMouseLook && Cursor.lockState == _previousCursorLock &&
                     Cursor.visible == _previousCursorVisible)
            {
                // Vanilla pause can restore the gameplay cursor but retain the
                // MouseLook=false value it observed while Herald owned the mouse.
                MouseLook.ToggleMouseLook(true);
            }
        }

        private void RestorePriorCursor()
        {
            MouseLook.ToggleMouseLook(_previousMouseLook);
            Cursor.lockState = _previousCursorLock;
            Cursor.visible = _previousCursorVisible;
        }

        private void UpdatePointerDrain()
        {
            if (!_releasePointerClicks) return;
            if (Input.GetMouseButton(0) || Input.GetMouseButton(1) || Input.GetMouseButton(2))
                _mouseReleasedAt = -1;
            else if (_mouseReleasedAt < 0)
                _mouseReleasedAt = Time.frameCount;
            else if (_mouseReleasedAt != Time.frameCount)
            {
                _releasePointerClicks = false;
                // The Co-op bridge retains flags until explicitly replaced. A
                // suspended page will not reach the normal PublishInput call.
                PublishInput(IsComposing);
            }
        }

        private ChatChannel GetViewChannel()
        {
            switch (_activeUiTab)
            {
                case HeraldUiTab.Region: return ChatChannel.Region;
                case HeraldUiTab.Letters: return ChatChannel.Crew;
                default: return ChatChannel.Global;
            }
        }

        private void MarkVisibleChannelRead() => _model.MarkChannelRead(GetViewChannel());

        private void RefreshParchmentUi(bool forceRebuild)
        {
            if (!_overlayOpen || _overlaySuspendedByExternalUi) return;
            _parchmentUiDirty = false;

            float now = Time.unscaledTime;
            bool hasPos = TryResolveLocalObserverRealPos(out Pos3D localPos);
            ChatRegionKind localRegion = hasPos ? HeraldChatEngine.ClassifyRegion(localPos) : ChatRegionKind.Unknown;
            _lastOverlayRegion = localRegion;

            ChatEntryDto[] all = _model.SnapshotEntries(HeraldChatModel.MaxStoredEntries);
            _filteredEntriesScratch.Clear();
            for (int i = 0; i < all.Length; i++)
            {
                ChatEntryDto e = all[i];
                if (HeraldChatModel.InViewChannel(e, GetViewChannel()))
                    _filteredEntriesScratch.Add(e);
            }

            bool hasNotice = !string.IsNullOrEmpty(_model.NoticeText) && now <= _model.NoticeUntilSec;
            bool canCompose = _model.ChatEnabled && (!_model.RequireInkSet || _hasInkNearby);
            string blockedReason = "";
            if (!_model.ChatEnabled)
                blockedReason = "Herald is disabled on this server.";
            else if (_model.RequireInkSet && !_hasInkNearby)
                blockedReason = "Keep an Ink Set nearby to write.";

            string promptLabel;
            switch (_activeUiTab)
            {
                case HeraldUiTab.World:
                    promptLabel = (_model.RegionRangeWithoutTotem && !_hasTotemNearby)
                        ? "No totem: sends to Region"
                        : "Send to World";
                    break;
                case HeraldUiTab.Region:
                    promptLabel = "Send to Region";
                    break;
                case HeraldUiTab.Letters:
                    promptLabel = _model.AllowCrewChannel
                        ? "Send to Crew"
                        : "Crew channel unavailable";
                    break;
                default:
                    promptLabel = "";
                    break;
            }

            _draftsByTab.TryGetValue(_activeUiTab, out string savedDraft);
            uint localSenderNetId = _localNetId != 0u ? _localNetId : 1u;
            string localSenderName = ResolvePeerDisplayName(localSenderNetId);
            int currentGameDay = Math.Max(0, GameState.day);

            var state = new HeraldParchmentViewState
            {
                ActiveTab = _activeUiTab,
                LocalRegion = localRegion,
                LocalSenderNetId = localSenderNetId,
                LocalSenderName = localSenderName,
                CurrentGameDay = currentGameDay,
                StatusSubtitle = BuildSubtitleForTab(_activeUiTab, localRegion),
                ChannelPromptLabel = promptLabel,
                NoticeText = hasNotice ? _model.NoticeText : "",
                ChatEnabled = _model.ChatEnabled,
                CanCompose = canCompose,
                ComposeBlockedReason = blockedReason,
                MaxChars = _model.MaxComposeChars,
                DraftText = savedDraft ?? "",
                WorldUnread = _model.CountUnread(ChatChannel.Global),
                RegionUnread = _model.CountUnread(ChatChannel.Region),
                LettersUnread = _model.CountUnread(ChatChannel.Crew),
                AllowCrewInLetters = _model.AllowCrewChannel,
                TransportLabel = FormatTransportBadge(_transportMode),
                PointerHint = FormatPointerHint(),
            };

            if (!_parchmentUi.IsVisible)
                _parchmentUi.Show(state, _filteredEntriesScratch);
            else
                _parchmentUi.ApplyState(state, _filteredEntriesScratch, forceRebuildFeed: forceRebuild);
        }

        private void SaveCurrentTabDraft()
        {
            if (_parchmentUi.IsVisible)
                _draftsByTab[_activeUiTab] = _parchmentUi.CurrentDraft;
        }

        private void CycleVisibleChannel(bool reverse)
        {

            int next = HeraldScrollContent.NextChannelTab((int)_activeUiTab, _model.AllowCrewChannel, reverse);
            OnOverlayTabSelected((HeraldUiTab)next);
        }

        private void OnOverlayTabSelected(HeraldUiTab tab)
        {

            if (_activeUiTab == tab || (tab == HeraldUiTab.Letters && !_model.AllowCrewChannel)) return;
            _mirror.EndReader(); // the previous tab's visible private content is no longer shared
            SaveCurrentTabDraft();
            bool wasFocused = _parchmentUi.IsInputFocused || _lastOverlayInputFocused;
            _activeUiTab = tab;
            MarkVisibleChannelRead();
            _draftsByTab.TryGetValue(tab, out string nextDraft);
            _parchmentUi.SetDraftText(nextDraft ?? "");
            PlayParchmentLocalAndRemote();
            _parchmentUiDirty = true;
            RefreshParchmentUi(forceRebuild: true);
            if (wasFocused)
                _parchmentUi.FocusInput();
        }

        private void OnOverlayDraftChanged(string draft)
        {
            if (string.IsNullOrEmpty(draft) && _draftsByTab.TryGetValue(_activeUiTab, out string old) && !string.IsNullOrEmpty(old))
                _mirror.EndReader(); // no stale private draft after clearing the field
            _draftsByTab[_activeUiTab] = draft ?? "";
        }

        private void OnOverlayFocusChanged(bool focused)
        {
            if (!focused) _mirror.EndReader();
            _lastOverlayInputFocused = focused;
            _parchmentUiDirty = true;
            IsComposingFast = focused;
            PublishInput(focused);
        }

        private void OnOverlayInputEscapeConsumed()
        {
            _mirror.EndReader(); // draft remains local; reacquire only the newly visible page
            _escapeConsumedFrame = Time.frameCount;
            SaveCurrentTabDraft();
            _lastOverlayInputFocused = false;
            _parchmentUiDirty = true;
            IsComposingFast = false;
            PublishInput(false);
        }

        private void OnOverlaySubmitRequested(string rawText)
        {
            if (_parchmentUi.ImeOwnsControls) return;
            _overlayEnterConsumedFrame = Time.frameCount;
            float now = Time.unscaledTime;
            string trimmed = (rawText ?? "").Trim();
            if (trimmed.Length == 0)
            {
                _parchmentUi.BlurInput();
                _parchmentUiDirty = true;
                return;
            }

            ProbeNearbyItems();
            if (!_model.ChatEnabled)
            {
                _model.SetNotice("Herald is disabled on this server.", now, 4f);
                _parchmentUiDirty = true;
                RefreshParchmentUi(forceRebuild: false);
                return;
            }
            if (_model.RequireInkSet && !_hasInkNearby)
            {
                _model.SetNotice("Keep an Ink Set nearby to write.", now, 4f);
                _parchmentUiDirty = true;
                RefreshParchmentUi(forceRebuild: false);
                return;
            }

            ChatChannel targetChannel;
            switch (_activeUiTab)
            {
                case HeraldUiTab.World:
                    targetChannel = (_model.RegionRangeWithoutTotem && !_hasTotemNearby) ? ChatChannel.Region : ChatChannel.Global;
                    break;
                case HeraldUiTab.Region:
                    targetChannel = ChatChannel.Region;
                    break;
                case HeraldUiTab.Letters:
                    if (_model.AllowCrewChannel)
                    {
                        targetChannel = ChatChannel.Crew;
                    }
                    else
                    {
                        _model.SetNotice("Crew channel unavailable.", now, 4f);
                        _parchmentUiDirty = true;
                        RefreshParchmentUi(forceRebuild: false);
                        return;
                    }
                    break;
                default:
                    targetChannel = ChatChannel.Global;
                    break;
            }

            _mirror.EndReader();
            _draftsByTab[_activeUiTab] = "";
            _parchmentUi.SetDraftText("");
            _parchmentUi.BlurInput();
            _parchmentUiDirty = true;
            SendChatTextInternal(trimmed, targetChannel);
        }

        private static string BuildSubtitleForTab(HeraldUiTab tab, ChatRegionKind region)
        {
            switch (tab)
            {
                case HeraldUiTab.World:
                    return "Dispatches from all archipelagos";
                case HeraldUiTab.Region:
                    return region == ChatRegionKind.OpenSea
                        ? "Open waters · 25 km"
                        : "Dispatches from this region";
                case HeraldUiTab.Letters:
                    return "Private crew dispatches";
                default:
                    return "Maritime Dispatches";
            }
        }

        private static string FormatTransportBadge(HeraldTransportMode mode)
        {
            switch (mode)
            {
                case HeraldTransportMode.DedicatedServerPlugin: return "Dedicated";
                case HeraldTransportMode.LegacyP2PHost: return "P2P Host";
                case HeraldTransportMode.LegacyP2PGuest: return "P2P";
                case HeraldTransportMode.PeerMeshFallback: return "PeerMesh";
                default: return "Solo";
            }
        }

        private ShipItemScroll ResolveActiveHeraldScroll()
        {
            if (_heldScroll != null && IsExactLocalHeld(_heldScroll) && _heraldScrollIds.Contains(_heldScroll.GetInstanceID()))
                return _heldScroll;
            if (_deskScroll != null && IsDeskScrollInReach(_deskScroll) && _heraldScrollIds.Contains(_deskScroll.GetInstanceID()))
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
            if (_overlayOpen && !_overlaySuspendedByExternalUi)
                RefreshParchmentUi(forceRebuild: false);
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
                    if (slots[i] != null && slots[i].currentItem is ShipItemScroll sc && HeraldScrollCatalog.IsScroll(sc) && sc.sold)
                        return true;
                }
            }

            Transform observer = CoopRuntimeInterop.ResolveLocalObserverTransform(_bridge);
            Transform localBoat = CoopRuntimeInterop.GetLocalBoat();

            HeraldItemTracker.SnapshotRelevant(_itemScratch);
            for (int i = 0; i < _itemScratch.Count; i++)
            {
                if (!(_itemScratch[i] is ShipItemScroll scroll) || !HeraldScrollCatalog.IsScroll(scroll) || !scroll.sold) continue;
                if (scroll.held != null) return true;
                if (localBoat != null && scroll.currentActualBoat == localBoat) return true;
                if (observer != null && (scroll.transform.position - observer.position).sqrMagnitude <= 18f * 18f)
                    return true;
            }
            return false;
        }

        private void RefreshBadges(float now)
        {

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
                if (!(_itemScratch[i] is ShipItemScroll scroll) || !HeraldScrollCatalog.IsScroll(scroll)) continue;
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
