using System;
using System.Collections.Generic;
using System.Globalization;
using SailwindHeraldChat.Core;
using SailwindHeraldChat.ModBridge;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SailwindHeraldChat.Client
{
    internal enum HeraldUiTab : byte
    {
        World = 0,
        Region = 1,
        Letters = 2,
    }

    internal enum HeraldPageClickAction : byte
    {
        None = 0,
        Tab = 1,
        Composer = 2,
        SendSeal = 3,
        JumpToBottom = 4,
    }

    internal struct HeraldParchmentViewState
    {
        public HeraldUiTab ActiveTab;
        public ChatRegionKind LocalRegion;
        public uint LocalSenderNetId;
        public string LocalSenderName;
        public int CurrentGameDay;
        public string StatusSubtitle;
        public string ChannelPromptLabel;
        public string NoticeText;
        public bool ChatEnabled;
        public bool CanCompose;
        public string ComposeBlockedReason;
        public int MaxChars;
        public string DraftText;
        public int WorldUnread;
        public int RegionUnread;
        public int LettersUnread;
        public bool AllowCrewInLetters;
        public string TransportLabel;
        public string PointerHint;
    }

    /// <summary>
    /// Renders the Herald layout into a local texture for the native scroll page.
    /// The canvas is private to the disabled offscreen camera; it is not part of the player HUD.
    /// </summary>
    internal sealed class HeraldParchmentUi
    {
        private const float ScrollWidth = 860f; // Native page mesh is square with UV0 spanning [0,1].
        private const float ScrollHeight = 860f;
        private const float TabWidth = 148f;
        private const float TabHeight = 36f;
        private const float TabPosY = -130f;
        private const float FeedTopOffset = -164f;
        private const float ComposerBottomY = 66f;
        private const float MinComposerHeight = 84f;
        private const float MaxComposerHeight = 186f;
        private const int MaxRenderedMessages = 80;
        private const int MaxMessagesPerGroup = 6;
        private const float MaxGroupGapGameHours = 0.50f;

        // PBR-calibrated matte parchment & deep sepia ink palette (avoids HDR bloom in direct sun)
        private static readonly Color ParchmentDayTint = new Color(0.76f, 0.69f, 0.56f, 1f);
        private static readonly Color InkDark = new Color(0.025f, 0.016f, 0.010f, 1f);
        private static readonly Color InkTitle = new Color(0.085f, 0.042f, 0.018f, 1f);
        private static readonly Color InkMuted = new Color(0.18f, 0.11f, 0.06f, 1f);
        private static readonly Color InkDivider = new Color(0.28f, 0.18f, 0.10f, 0.64f);
        private static readonly Color InkRuleStrong = new Color(0.16f, 0.095f, 0.050f, 0.85f);
        private static readonly Color InkNotice = new Color(0.54f, 0.09f, 0.06f, 1f);
        private static readonly Color InkSystem = new Color(0.48f, 0.09f, 0.05f, 1f);
        private static readonly Color InkCrew = new Color(0.06f, 0.17f, 0.36f, 1f);
        private static readonly Color CreamInk = new Color(0.95f, 0.90f, 0.79f, 1f);
        private static readonly Color SelectionTint = new Color(0.58f, 0.38f, 0.14f, 0.38f);

        private static readonly Color SelfAccentBar = new Color(0.58f, 0.38f, 0.10f, 0.92f);
        private static readonly Color SelfCardTint = new Color(0.58f, 0.42f, 0.16f, 0.09f);
        private static readonly Color CrewAccentBar = new Color(0.09f, 0.22f, 0.44f, 0.92f);
        private static readonly Color CrewCardTint = new Color(0.10f, 0.22f, 0.40f, 0.08f);

        private static readonly Color SealEnabledTint = new Color(0.92f, 0.90f, 0.88f, 1f);
        private static readonly Color SealDisabledTint = new Color(0.48f, 0.44f, 0.40f, 0.70f);
        private static readonly Color PillRed = new Color(0.56f, 0.11f, 0.08f, 0.96f);

        private static readonly Color TabWorldColor = new Color(0.56f, 0.37f, 0.11f, 1f);
        private static readonly Color TabRegionColor = new Color(0.14f, 0.34f, 0.20f, 1f);
        private static readonly Color TabLettersColor = new Color(0.48f, 0.12f, 0.10f, 1f);

        // Curated dark fountain-pen ink palette for distinguishing sailors on parchment
        private static readonly Color[] AuthorInkPalette =
        {
            new Color(0.06f, 0.15f, 0.34f, 1f), // Maritime indigo
            new Color(0.08f, 0.24f, 0.13f, 1f), // Pine forest ink
            new Color(0.36f, 0.15f, 0.05f, 1f), // Burnt umber
            new Color(0.38f, 0.08f, 0.11f, 1f), // Claret burgundy
            new Color(0.05f, 0.23f, 0.28f, 1f), // Deep slate teal
            new Color(0.28f, 0.10f, 0.26f, 1f), // Aged plum sepia
            new Color(0.24f, 0.12f, 0.05f, 1f), // Dark chestnut
        };

        private sealed class TabButtonRefs
        {
            public HeraldUiTab Tab;
            public RectTransform Rect;
            public Image Background;
            public Image AccentBar;
            public GameObject ActiveUnderline;
            public Text Label;
            public GameObject BadgeGo;
            public Text BadgeText;
            public Color BaseColor;
            public int LastActiveState = -1;
            public int LastUnread = -1;
        }

        private GameObject _canvasRoot;
        private Canvas _canvas;
        private Camera _pageCamera;
        private RenderTexture _pageTexture;
        private bool _renderDirty;
        private RectTransform _scrollContainer;
        private Text _titleText;
        private Text _subtitleText;
        private RectTransform _feedViewportRect;
        private ScrollRect _scrollRect;
        private RectTransform _contentRect;
        private GameObject _emptyStateGo;
        private Text _emptyStateText;
        private RectTransform _scrollbarTrackRect;
        private GameObject _scrollbarTrackGo;
        private RectTransform _scrollbarThumbRect;
        private RectTransform _newMsgPillRect;
        private GameObject _newMsgPillGo;
        private RectTransform _composerRuleRect;
        private RectTransform _composerRuleThinRect;
        private RectTransform _targetDotRect;
        private Image _targetDotImg;
        private RectTransform _targetLabelRect;
        private RectTransform _charCountRect;
        private RectTransform _composerBoxRect;
        private Image _composerBg;
        private Text _composerTargetLabel;
        private Text _charCountText;
        private Text _noticeText;
        private Text _footerHintText;
        private Text _inputText;
        private HeraldInputField _inputField;
        private Text _inputPlaceholder;
        private RectTransform _sendButtonRect;
        private Button _sendButton;
        private Image _sendButtonBg;
        private readonly TabButtonRefs[] _tabs = new TabButtonRefs[3];
        private readonly List<GameObject> _entryPool = new List<GameObject>(32);

        private GameObject _ownedEventSystemGo;
        private Texture2D _parchmentTex;
        private Sprite _parchmentSprite;
        private Texture2D _whiteTex;
        private Sprite _whiteSprite;
        private Texture2D _waxSealTex;
        private Sprite _waxSealSprite;
        private Texture2D _circleTex;
        private Sprite _circleSprite;
        private Texture2D _pillTex;
        private Sprite _pillSprite;
        private Texture2D _tabActiveTex;
        private Sprite _tabActiveSprite;
        private Texture2D _tabInactiveTex;
        private Sprite _tabInactiveSprite;
        private Texture2D _composerIdleTex;
        private Sprite _composerIdleSprite;
        private Texture2D _composerActiveTex;
        private Sprite _composerActiveSprite;
        private Texture2D _systemBannerTex;
        private Sprite _systemBannerSprite;

        private Font _font;
        private bool _ownsFont;
        private Font _displayFont;
        private readonly Vector3[] _tabCorners = new Vector3[4];

        private bool _visible;
        private bool _stickToBottom = true;
        private int _pendingScrollBottomFrames;
        private int _lastContentHash;
        private int _lastRenderedCount = -1;
        private HeraldUiTab _lastRenderedTab = (HeraldUiTab)255;
        private float _lastComposerHeight = -1f;
        private int _cachedCrewTabVisible = -1;

        // Cached UI state to avoid redundant per-frame text/color writes that break Button hover tints
        private string _cachedTitle;
        private string _cachedSubtitle;
        private string _cachedTargetLabel;
        private string _cachedPlaceholder;
        private string _cachedNotice;
        private string _cachedFooter;
        private int _cachedCanType = -1;
        private int _cachedFocusedBg = -1;
        private int _cachedCharLen = -1;
        private int _cachedCharLimit = -1;
        private HeraldUiTab _cachedTargetDotTab = (HeraldUiTab)255;

        public event Action<HeraldUiTab> TabSelected;
        public event Action<bool> TabCycleRequested;
        public event Action<string> SubmitRequested;
        public event Action<string> DraftChanged;
        public event Action<bool> ComposingFocusChanged;
        public event Action InputEscapeConsumed;

        public bool IsVisible => _visible;
        public bool IsAtLatest => !Scrollable || _scrollRect.verticalNormalizedPosition <= 0.001f;
        public Texture PageTexture => _pageTexture != null && _pageTexture.IsCreated() ? _pageTexture : null;
        public bool CanScrollOlder => _scrollRect != null && Scrollable && _scrollRect.verticalNormalizedPosition < 0.999f;
        public bool CanScrollNewer => _scrollRect != null && Scrollable && _scrollRect.verticalNormalizedPosition > 0.001f;
        private bool Scrollable => _contentRect != null && _feedViewportRect != null &&
            _contentRect.rect.height > _feedViewportRect.rect.height + 1f;
        public bool IsInputFocused => _visible && _inputField != null && _inputField.isFocused;
        public bool IsEditing => _visible && _inputField != null && _inputField.IsEditing;
        public bool ImeOwnsControls => _inputField != null && _inputField.CompositionOwnsControls;
        public Func<Vector2, Vector2?> ResolveCompositionAnchor;

        public HeraldPageClickAction TryClickPage(Vector2 uv)
        {
            if (!_visible || _pageCamera == null || ImeOwnsControls) return HeraldPageClickAction.None;

            foreach (TabButtonRefs tab in _tabs)
            {
                if (tab == null || !RectContainsUv(tab.Rect, uv)) continue;
                TabSelected?.Invoke(tab.Tab);
                return HeraldPageClickAction.Tab;
            }

            if (_newMsgPillGo != null && _newMsgPillGo.activeInHierarchy && RectContainsUv(_newMsgPillRect, uv))
            {
                JumpToBottom();
                _renderDirty = true;
                return HeraldPageClickAction.JumpToBottom;
            }

            if (RectContainsUv(_sendButtonRect, uv))
                return HeraldPageClickAction.SendSeal;

            if (RectContainsUv(_composerBoxRect, uv))
                return HeraldPageClickAction.Composer;

            return HeraldPageClickAction.None;
        }

        private bool RectContainsUv(RectTransform rect, Vector2 uv)
        {
            if (rect == null || !rect.gameObject.activeInHierarchy || _pageCamera == null)
                return false;
            rect.GetWorldCorners(_tabCorners);
            Vector3 a = _pageCamera.WorldToViewportPoint(_tabCorners[0]);
            Vector3 b = _pageCamera.WorldToViewportPoint(_tabCorners[2]);
            return Rect.MinMaxRect(
                Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y),
                Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y)).Contains(uv);
        }

        private Vector2? ResolveImeCandidateAnchor()
        {
            if (_composerBoxRect == null || _pageCamera == null || ResolveCompositionAnchor == null)
                return null;
            Rect r = _composerBoxRect.rect;
            Vector3 nearComposer = _pageCamera.WorldToViewportPoint(
                _composerBoxRect.TransformPoint(new Vector3(r.xMin + 12f, r.yMin + 4f, 0f)));
            return ResolveCompositionAnchor(new Vector2(nearComposer.x, nearComposer.y));
        }

        public string CurrentDraft => _inputField != null ? (_inputField.text ?? "") : "";

        public void Show(HeraldParchmentViewState state, IReadOnlyList<ChatEntryDto> entries)
        {
            EnsureBuilt();
            if (_canvasRoot == null) return;

            bool opening = !_visible;
            _visible = true;
            if (!_canvasRoot.activeSelf)
                _canvasRoot.SetActive(true);

            if (opening)
            {
                _stickToBottom = true;
                _pendingScrollBottomFrames = 2;
                if (_newMsgPillGo != null) _newMsgPillGo.SetActive(false);
            }

            ApplyState(state, entries, forceRebuildFeed: opening);
            RenderPage();
        }

        public void Hide(bool preserveDraft = true)
        {
            if (_inputField != null)
            {
                if (preserveDraft)
                    _inputField.BlurPreservingDraft();
                else
                {
                    _inputField.SetTextSilently("");
                    _inputField.BlurPreservingDraft();
                }
            }

            _visible = false;
            if (_canvasRoot != null && _canvasRoot.activeSelf)
                _canvasRoot.SetActive(false);

            EnsureEventSystemActive(false);
        }

        public void FocusInput()
        {
            if (!_visible || _inputField == null || !_inputField.interactable)
                return;
            EnsureEventSystemActive(true);
            bool defer = Input.GetMouseButtonDown(0) || Input.GetMouseButton(0);
            _inputField.FocusAtEnd(deferToLateUpdate: defer);
            _renderDirty = true;
            UpdateComposerVisuals(focused: true);
        }

        public void BlurInput()
        {
            if (_inputField == null) return;
            _inputField.BlurPreservingDraft();
            UpdateComposerVisuals(focused: false);
        }

        public void SetDraftText(string text)
        {
            if (_inputField == null) return;
            _inputField.SetTextSilently(text ?? "");
            UpdateCharCountAndHeight();
        }

        public void TickVisuals()
        {
            if (!_visible || _canvasRoot == null) return;
            if (!IsEditing) EnsureEventSystemActive(false);
            if (_pendingScrollBottomFrames > 0 && _scrollRect != null)
            {
                Canvas.ForceUpdateCanvases();
                _scrollRect.verticalNormalizedPosition = 0f;
                _pendingScrollBottomFrames--;
                _renderDirty = true;
            }
            RenderPage();
        }

        public bool ScrollPage(float direction)
        {
            if (!_visible || !Scrollable) return false;
            float oldValue = _scrollRect.verticalNormalizedPosition;
            float travel = Mathf.Max(1f, _contentRect.rect.height - _feedViewportRect.rect.height);
            float step = Mathf.Clamp01(_feedViewportRect.rect.height * 0.85f / travel);
            _pendingScrollBottomFrames = 0;
            NudgeScroll(direction * step);
            return Mathf.Abs(_scrollRect.verticalNormalizedPosition - oldValue) > 0.001f;
        }

        private void RenderPage()
        {
            if (_pageCamera == null || _pageTexture == null || !_visible) return;
            if (!_pageTexture.IsCreated())
            {
                _pageTexture.Create();
                _renderDirty = true;
            }
            if (!_renderDirty && !IsInputFocused) return;
            _renderDirty = false;
            Canvas.ForceUpdateCanvases();
            UpdateScrollbarVisual();
            _pageCamera.Render();
        }

        public void NotifyNewMessageArrived()
        {
            if (!_visible) return;
            _renderDirty = true;
            if (_stickToBottom)
            {
                _pendingScrollBottomFrames = 2;
                if (_newMsgPillGo != null) _newMsgPillGo.SetActive(false);
            }
            else if (_newMsgPillGo != null)
            {
                _newMsgPillGo.SetActive(true);
            }
        }

        public void ApplyState(HeraldParchmentViewState state, IReadOnlyList<ChatEntryDto> entries, bool forceRebuildFeed = false)
        {
            if (_canvasRoot == null) return;
            _renderDirty = true;

            string title;
            switch (state.ActiveTab)
            {
                case HeraldUiTab.World:
                    title = "THE MARITIME HERALD";
                    break;
                case HeraldUiTab.Region:
                    title = FormatRegionTitle(state.LocalRegion);
                    break;
                case HeraldUiTab.Letters:
                    title = "CREW DISPATCHES";
                    break;
                default:
                    title = "THE MARITIME HERALD";
                    break;
            }
            SetTextIfChanged(_titleText, ref _cachedTitle, title);

            string subtitle = state.StatusSubtitle ?? "";
            if (state.CurrentGameDay > 0)
            {
                string dayPart = "Day " + state.CurrentGameDay.ToString(CultureInfo.InvariantCulture);
                if (state.LocalRegion != ChatRegionKind.Unknown && state.ActiveTab == HeraldUiTab.World)
                    subtitle = subtitle + "  ·  " + FormatRegionShort(state.LocalRegion) + "  ·  " + dayPart;
                else
                    subtitle = subtitle + "  ·  " + dayPart;
            }
            SetTextIfChanged(_subtitleText, ref _cachedSubtitle, subtitle);

            UpdateTabPositions(state.AllowCrewInLetters);
            UpdateTabVisual(0, state.ActiveTab == HeraldUiTab.World, state.WorldUnread);
            UpdateTabVisual(1, state.ActiveTab == HeraldUiTab.Region, state.RegionUnread);
            _tabs[2].Rect.gameObject.SetActive(state.AllowCrewInLetters);
            UpdateTabVisual(2, state.ActiveTab == HeraldUiTab.Letters, state.LettersUnread);

            SetTextIfChanged(_composerTargetLabel, ref _cachedTargetLabel, state.ChannelPromptLabel ?? "");
            if (_cachedTargetDotTab != state.ActiveTab && _targetDotImg != null)
            {
                _cachedTargetDotTab = state.ActiveTab;
                _targetDotImg.color = state.ActiveTab == HeraldUiTab.Region
                    ? TabRegionColor
                    : state.ActiveTab == HeraldUiTab.Letters
                        ? TabLettersColor
                        : TabWorldColor;
            }

            bool canType = state.ChatEnabled && state.CanCompose;
            int canTypeInt = canType ? 1 : 0;
            if (_inputField != null)
            {
                int charCap = Math.Max(40, state.MaxChars);
                if (_inputField.characterLimit != charCap)
                    _inputField.characterLimit = charCap;
                if (_inputField.interactable != canType)
                    _inputField.interactable = canType;
                if (!canType && _inputField.isFocused)
                    _inputField.BlurPreservingDraft();
                if (!_inputField.isFocused && !string.Equals(_inputField.text, state.DraftText ?? "", StringComparison.Ordinal))
                    _inputField.SetTextSilently(state.DraftText ?? "");
            }

            string placeholder = (!canType && !string.IsNullOrEmpty(state.ComposeBlockedReason))
                ? state.ComposeBlockedReason
                : "Press Enter to write a dispatch…";
            SetTextIfChanged(_inputPlaceholder, ref _cachedPlaceholder, placeholder);

            if (_cachedCanType != canTypeInt)
            {
                _cachedCanType = canTypeInt;
                if (_sendButton != null)
                    _sendButton.interactable = canType;
                if (_sendButtonBg != null)
                    _sendButtonBg.color = canType ? SealEnabledTint : SealDisabledTint;
            }

            string notice = state.NoticeText ?? "";
            if (_noticeText != null && !string.Equals(_cachedNotice, notice, StringComparison.Ordinal))
            {
                _cachedNotice = notice;
                bool showNotice = notice.Length > 0;
                if (_noticeText.gameObject.activeSelf != showNotice)
                    _noticeText.gameObject.SetActive(showNotice);
                if (showNotice)
                    _noticeText.text = notice;
            }

            string modeTag = string.IsNullOrEmpty(state.TransportLabel) ? "" : ("   ·   " + state.TransportLabel);
            string footer = IsEditing
                ? "Enter Send  ·  Shift+Enter New line  ·  Tab Channel  ·  Esc Keep draft"
                : "Enter Write  ·  Tab Channel  ·  Wheel History  ·  Esc Close";
            if (!string.IsNullOrEmpty(state.PointerHint)) footer += "  ·  " + state.PointerHint;
            footer += modeTag;
            SetTextIfChanged(_footerHintText, ref _cachedFooter, footer);

            UpdateComposerVisuals(IsInputFocused);
            UpdateCharCountAndHeight();

            int contentHash = ComputeEntriesHash(state.ActiveTab, state.LocalSenderNetId, entries);
            if (forceRebuildFeed ||
                _lastRenderedTab != state.ActiveTab ||
                _lastRenderedCount != (entries != null ? entries.Count : 0) ||
                _lastContentHash != contentHash)
            {
                bool tabChanged = _lastRenderedTab != state.ActiveTab;
                _lastRenderedTab = state.ActiveTab;
                _lastRenderedCount = entries != null ? entries.Count : 0;
                _lastContentHash = contentHash;
                RebuildFeed(state, entries);
                if (tabChanged || _stickToBottom)
                {
                    _stickToBottom = true;
                    _pendingScrollBottomFrames = 2;
                    if (_newMsgPillGo != null) _newMsgPillGo.SetActive(false);
                }
            }
        }

        public void Dispose()
        {
            Hide(preserveDraft: false);

            DestroyIfNotNull(ref _ownedEventSystemGo);
            if (_pageCamera != null)
            {
                _pageCamera.targetTexture = null;
                UnityEngine.Object.Destroy(_pageCamera.gameObject);
                _pageCamera = null;
            }
            if (_pageTexture != null)
            {
                _pageTexture.Release();
                UnityEngine.Object.Destroy(_pageTexture);
                _pageTexture = null;
            }
            DestroyIfNotNull(ref _canvasRoot);

            DestroyIfNotNull(ref _parchmentSprite);
            DestroyIfNotNull(ref _parchmentTex);
            DestroyIfNotNull(ref _whiteSprite);
            DestroyIfNotNull(ref _whiteTex);
            DestroyIfNotNull(ref _waxSealSprite);
            DestroyIfNotNull(ref _waxSealTex);
            DestroyIfNotNull(ref _circleSprite);
            DestroyIfNotNull(ref _circleTex);
            DestroyIfNotNull(ref _pillSprite);
            DestroyIfNotNull(ref _pillTex);
            DestroyIfNotNull(ref _tabActiveSprite);
            DestroyIfNotNull(ref _tabActiveTex);
            DestroyIfNotNull(ref _tabInactiveSprite);
            DestroyIfNotNull(ref _tabInactiveTex);
            DestroyIfNotNull(ref _composerIdleSprite);
            DestroyIfNotNull(ref _composerIdleTex);
            DestroyIfNotNull(ref _composerActiveSprite);
            DestroyIfNotNull(ref _composerActiveTex);
            DestroyIfNotNull(ref _systemBannerSprite);
            DestroyIfNotNull(ref _systemBannerTex);

            if (_displayFont != null && _displayFont != _font)
                UnityEngine.Object.Destroy(_displayFont);
            _displayFont = null;
            if (_font != null)
            {
                if (_ownsFont)
                    UnityEngine.Object.Destroy(_font);
                _font = null;
                _ownsFont = false;
            }
            _entryPool.Clear();
        }

        private static void DestroyIfNotNull<T>(ref T obj) where T : UnityEngine.Object
        {
            if (obj != null)
            {
                UnityEngine.Object.Destroy(obj);
                obj = null;
            }
        }

        private void EnsureBuilt()
        {
            if (_canvasRoot != null) return;

            EnsureFontAndSprites();

            _canvasRoot = new GameObject("SailwindHeraldChat_ParchmentCanvas");
            _canvasRoot.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(_canvasRoot);

            // No camera output to a display and no graphic raycaster. The only visible
            // consumer is ShipItemScroll.page; preview input is via the game's controls.
            var cameraGo = new GameObject("SailwindHeraldChat_PageBaker");
            cameraGo.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(cameraGo);
            cameraGo.transform.position = new Vector3(0f, -10000f, 0f);
            _pageCamera = cameraGo.AddComponent<Camera>();
            _pageCamera.enabled = false;
            _pageCamera.stereoTargetEye = StereoTargetEyeMask.None;
            _pageCamera.orthographic = true;
            _pageCamera.nearClipPlane = 0.9f;
            _pageCamera.farClipPlane = 1.1f;
            _pageCamera.cullingMask = 1 << 5; // Unity's built-in UI layer
            _pageCamera.clearFlags = CameraClearFlags.SolidColor;
            _pageCamera.backgroundColor = ParchmentDayTint;

            _pageTexture = new RenderTexture((int)ScrollWidth, (int)ScrollHeight, 24)
            {
                name = "SailwindHeraldChat_NativePageTexture",
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            _pageCamera.targetTexture = _pageTexture;
            _canvasRoot.layer = 5;
            _canvas = _canvasRoot.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceCamera;
            _canvas.worldCamera = _pageCamera;
            _canvas.planeDistance = 1f;

            var containerGo = new GameObject("ScrollSheet");
            containerGo.layer = _canvasRoot.layer;
            containerGo.transform.SetParent(_canvasRoot.transform, false);
            _scrollContainer = containerGo.AddComponent<RectTransform>();
            _scrollContainer.anchorMin = new Vector2(0.5f, 0.5f);
            _scrollContainer.anchorMax = new Vector2(0.5f, 0.5f);
            _scrollContainer.pivot = new Vector2(0.5f, 0.5f);
            _scrollContainer.sizeDelta = new Vector2(ScrollWidth, ScrollHeight);
            _scrollContainer.anchoredPosition = Vector2.zero;

            // Paint onto the native page. No fake rollers, animated HUD shadow or parallax.
            var paperGo = CreateRect("PageInkBackground", _scrollContainer, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            Image paper = paperGo.AddComponent<Image>();
            paper.sprite = _parchmentSprite;
            paper.color = Color.white;
            paper.raycastTarget = false;

            // Masthead title + dateline subtitle + classic broadsheet double rule
            var titleGo = CreateRect("Title", paperGo.transform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(56f, -68f), new Vector2(-56f, -28f));
            _titleText = CreateUiText(titleGo, "THE MARITIME HERALD", 34, FontStyle.Bold, TextAnchor.MiddleCenter, InkTitle);
            _titleText.font = _displayFont ?? _font;

            var subGo = CreateRect("Subtitle", paperGo.transform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(56f, -95f), new Vector2(-56f, -69f));
            _subtitleText = CreateUiText(subGo, "Maritime Dispatches", 15, FontStyle.Italic, TextAnchor.MiddleCenter, InkMuted);
            _subtitleText.font = _displayFont ?? _font;

            var ruleThick = CreateRect("MastheadRuleThick", paperGo.transform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(44f, -101f), new Vector2(-44f, -98.5f));
            AddFlatImage(ruleThick, InkRuleStrong, raycast: false);
            var ruleThin = CreateRect("MastheadRuleThin", paperGo.transform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(44f, -105f), new Vector2(-44f, -104f));
            AddFlatImage(ruleThin, InkDivider, raycast: false);

            // Channel tabs
            BuildSideTab(0, HeraldUiTab.World, "WORLD", TabWorldColor, -164f);
            BuildSideTab(1, HeraldUiTab.Region, "REGION", TabRegionColor, 0f);
            BuildSideTab(2, HeraldUiTab.Letters, "CREW", TabLettersColor, 164f);

            // Subtle separator below tabs
            var tabsRule = CreateRect("TabsBottomRule", paperGo.transform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(44f, -158f), new Vector2(-44f, -157f));
            AddFlatImage(tabsRule, new Color(InkDivider.r, InkDivider.g, InkDivider.b, 0.34f), raycast: false);

            // Message feed viewport (ScrollRect + RectMask2D), leaving room on right for custom sepia scrollbar
            var feedGo = CreateRect("FeedViewport", paperGo.transform, new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(42f, 192f), new Vector2(-52f, FeedTopOffset));
            _feedViewportRect = feedGo.GetComponent<RectTransform>();
            feedGo.AddComponent<RectMask2D>();
            Image feedHit = feedGo.AddComponent<Image>();
            feedHit.sprite = _whiteSprite;
            feedHit.color = new Color(0f, 0f, 0f, 0.001f);
            feedHit.raycastTarget = true;

            var contentGo = CreateRect("FeedContent", feedGo.transform, new Vector2(0f, 1f), new Vector2(1f, 1f), Vector2.zero, Vector2.zero);
            _contentRect = contentGo.GetComponent<RectTransform>();
            _contentRect.pivot = new Vector2(0.5f, 1f);

            VerticalLayoutGroup vlg = contentGo.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(6, 10, 6, 10);
            vlg.spacing = 0f;
            vlg.childAlignment = TextAnchor.UpperLeft;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            ContentSizeFitter csf = contentGo.AddComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            _scrollRect = feedGo.AddComponent<ScrollRect>();
            _scrollRect.viewport = _feedViewportRect;
            _scrollRect.content = _contentRect;
            _scrollRect.horizontal = false;
            _scrollRect.vertical = true;
            _scrollRect.movementType = ScrollRect.MovementType.Clamped;
            _scrollRect.scrollSensitivity = 38f;
            _scrollRect.inertia = true;
            _scrollRect.decelerationRate = 0.12f;
            _scrollRect.onValueChanged.AddListener(OnScrollChanged);

            // Custom minimal sepia scrollbar on right edge of feed
            _scrollbarTrackGo = CreateRect("FeedScrollbarTrack", paperGo.transform, new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(-44f, 196f), new Vector2(-40f, FeedTopOffset - 4f));
            _scrollbarTrackRect = _scrollbarTrackGo.GetComponent<RectTransform>();
            AddFlatImage(_scrollbarTrackGo, new Color(0.36f, 0.24f, 0.14f, 0.16f), raycast: false);

            var thumbGo = CreateRect("Thumb", _scrollbarTrackGo.transform, new Vector2(0f, 0f), new Vector2(1f, 0.35f), Vector2.zero, Vector2.zero);
            _scrollbarThumbRect = thumbGo.GetComponent<RectTransform>();
            AddFlatImage(thumbGo, new Color(0.34f, 0.21f, 0.11f, 0.62f), raycast: false);
            _scrollbarTrackGo.SetActive(false);

            // Empty state label centered in viewport
            _emptyStateGo = CreateRect("EmptyState", feedGo.transform, Vector2.zero, Vector2.one, new Vector2(24f, 24f), new Vector2(-24f, -24f));
            _emptyStateText = CreateUiText(_emptyStateGo, "", 20, FontStyle.Italic, TextAnchor.MiddleCenter, InkMuted);
            _emptyStateText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _emptyStateGo.SetActive(false);

            // "New dispatches ↓" rounded wax pill floating above composer
            _newMsgPillGo = CreateRect("NewMessagesPill", paperGo.transform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-118f, 198f), new Vector2(118f, 232f));
            _newMsgPillRect = _newMsgPillGo.GetComponent<RectTransform>();
            Image pillImg = _newMsgPillGo.AddComponent<Image>();
            pillImg.sprite = _pillSprite;
            pillImg.type = Image.Type.Sliced;
            pillImg.color = PillRed;
            pillImg.raycastTarget = true;
            Button pillBtn = _newMsgPillGo.AddComponent<Button>();
            pillBtn.targetGraphic = pillImg;
            pillBtn.navigation = new Navigation { mode = Navigation.Mode.None };
            pillBtn.onClick.AddListener(JumpToBottom);
            var pillLblGo = CreateRect("Label", _newMsgPillGo.transform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            CreateUiText(pillLblGo, "New dispatches ↓", 14, FontStyle.Bold, TextAnchor.MiddleCenter, CreamInk);
            _newMsgPillGo.SetActive(false);

            // Double rule above composer
            var composerRule = CreateRect("ComposerRule", paperGo.transform, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(44f, 185f), new Vector2(-44f, 187f));
            _composerRuleRect = composerRule.GetComponent<RectTransform>();
            AddFlatImage(composerRule, InkRuleStrong, raycast: false);

            var composerRuleThin = CreateRect("ComposerRuleThin", paperGo.transform, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(44f, 181f), new Vector2(-44f, 182f));
            _composerRuleThinRect = composerRuleThin.GetComponent<RectTransform>();
            AddFlatImage(composerRuleThin, InkDivider, raycast: false);

            BuildComposerArea(paperGo.transform);

            // Footer hint strip
            var footerGo = CreateRect("FooterHint", paperGo.transform, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(40f, 22f), new Vector2(-40f, 44f));
            _footerHintText = CreateUiText(footerGo, "", 13, FontStyle.Normal, TextAnchor.MiddleCenter, InkMuted);

            ApplyComposerHeight(MinComposerHeight);
            _canvasRoot.SetActive(false);
        }

        private void UpdateTabPositions(bool showCrew)
        {
            int stateInt = showCrew ? 1 : 0;
            if (_cachedCrewTabVisible == stateInt) return;
            _cachedCrewTabVisible = stateInt;

            if (showCrew)
            {
                if (_tabs[0]?.Rect != null) _tabs[0].Rect.anchoredPosition = new Vector2(-164f, TabPosY);
                if (_tabs[1]?.Rect != null) _tabs[1].Rect.anchoredPosition = new Vector2(0f, TabPosY);
                if (_tabs[2]?.Rect != null) _tabs[2].Rect.anchoredPosition = new Vector2(164f, TabPosY);
            }
            else
            {
                if (_tabs[0]?.Rect != null) _tabs[0].Rect.anchoredPosition = new Vector2(-84f, TabPosY);
                if (_tabs[1]?.Rect != null) _tabs[1].Rect.anchoredPosition = new Vector2(84f, TabPosY);
            }
        }

        private void BuildSideTab(int index, HeraldUiTab tab, string label, Color baseColor, float offsetX)
        {
            var go = new GameObject("Tab_" + tab);
            go.layer = _scrollContainer.gameObject.layer;
            go.transform.SetParent(_scrollContainer, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 1f);
            rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(TabWidth, TabHeight);
            rt.anchoredPosition = new Vector2(offsetX, TabPosY);

            Image bg = go.AddComponent<Image>();
            bg.sprite = _tabInactiveSprite;
            bg.type = Image.Type.Sliced;
            bg.color = Color.white;
            bg.raycastTarget = true;

            Button btn = go.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
            ColorBlock cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.06f, 1.06f, 1.06f, 1f);
            cb.pressedColor = new Color(0.90f, 0.90f, 0.90f, 1f);
            btn.colors = cb;
            btn.onClick.AddListener(() => TabSelected?.Invoke(tab));

            // Left channel color ribbon swatch (visible on inactive stamped tabs)
            var accentGo = CreateRect("ChannelSwatch", go.transform, new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(5f, 6f), new Vector2(10f, -6f));
            Image accentBar = AddFlatImage(accentGo, baseColor, raycast: false);

            // Bottom gold-ink indicator bar under active tab
            var underlineGo = CreateRect("ActiveUnderline", go.transform, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(14f, -6f), new Vector2(-14f, -3f));
            AddFlatImage(underlineGo, baseColor, raycast: false);
            underlineGo.SetActive(false);

            var lblGo = CreateRect("Label", go.transform, Vector2.zero, Vector2.one, new Vector2(12f, 2f), new Vector2(-12f, -2f));
            Text lbl = CreateUiText(lblGo, label, 15, FontStyle.Bold, TextAnchor.MiddleCenter, InkTitle);

            // Circular red wax unread badge on top-right corner
            var badgeGo = CreateRect("UnreadBadge", go.transform, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-17f, -15f), new Vector2(5f, 7f));
            Image badgeImg = badgeGo.AddComponent<Image>();
            badgeImg.sprite = _circleSprite;
            badgeImg.color = new Color(0.76f, 0.15f, 0.11f, 1f);
            badgeImg.raycastTarget = false;
            var badgeTextGo = CreateRect("Count", badgeGo.transform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            Text badgeText = CreateUiText(badgeTextGo, "", 11, FontStyle.Bold, TextAnchor.MiddleCenter, CreamInk);
            badgeGo.SetActive(false);

            _tabs[index] = new TabButtonRefs
            {
                Tab = tab,
                Rect = rt,
                Background = bg,
                AccentBar = accentBar,
                ActiveUnderline = underlineGo,
                Label = lbl,
                BadgeGo = badgeGo,
                BadgeText = badgeText,
                BaseColor = baseColor,
            };
        }

        private void BuildComposerArea(Transform parent)
        {
            // Active channel dot + target channel label + char counter row
            var dotGo = CreateRect("TargetDot", parent, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(46f, 160f), new Vector2(56f, 170f));
            _targetDotRect = dotGo.GetComponent<RectTransform>();
            _targetDotImg = dotGo.AddComponent<Image>();
            _targetDotImg.sprite = _circleSprite;
            _targetDotImg.color = TabWorldColor;
            _targetDotImg.raycastTarget = false;

            var targetGo = CreateRect("TargetLabel", parent, new Vector2(0f, 0f), new Vector2(0.75f, 0f), new Vector2(62f, 154f), new Vector2(-8f, 176f));
            _targetLabelRect = targetGo.GetComponent<RectTransform>();
            _composerTargetLabel = CreateUiText(targetGo, "Send to World", 15, FontStyle.Italic, TextAnchor.MiddleLeft, InkMuted);

            var countGo = CreateRect("CharCount", parent, new Vector2(0.75f, 0f), new Vector2(1f, 0f), new Vector2(0f, 154f), new Vector2(-46f, 176f));
            _charCountRect = countGo.GetComponent<RectTransform>();
            _charCountText = CreateUiText(countGo, "0 / 240", 13, FontStyle.Normal, TextAnchor.MiddleRight, InkMuted);

            // Notice line
            var noticeGo = CreateRect("NoticeLine", parent, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(46f, 44f), new Vector2(-46f, 64f));
            _noticeText = CreateUiText(noticeGo, "", 13, FontStyle.Bold, TextAnchor.MiddleLeft, InkNotice);
            noticeGo.SetActive(false);

            // Expandable framed parchment input container
            var boxGo = CreateRect("ComposerBox", parent, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(44f, ComposerBottomY), new Vector2(-128f, ComposerBottomY + MinComposerHeight));
            _composerBoxRect = boxGo.GetComponent<RectTransform>();
            _composerBg = boxGo.AddComponent<Image>();
            _composerBg.sprite = _composerIdleSprite;
            _composerBg.type = Image.Type.Sliced;
            _composerBg.color = Color.white;
            _composerBg.raycastTarget = true;

            // Input text child
            var textGo = CreateRect("Text", boxGo.transform, Vector2.zero, Vector2.one, new Vector2(14f, 10f), new Vector2(-14f, -10f));
            _inputText = CreateUiText(textGo, "", 20, FontStyle.Normal, TextAnchor.UpperLeft, InkDark);
            _inputText.supportRichText = false;
            _inputText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _inputText.verticalOverflow = VerticalWrapMode.Truncate;
            _inputText.lineSpacing = 1.10f;

            // Placeholder child
            var phGo = CreateRect("Placeholder", boxGo.transform, Vector2.zero, Vector2.one, new Vector2(14f, 10f), new Vector2(-14f, -10f));
            _inputPlaceholder = CreateUiText(phGo, "Press Enter to write a dispatch…", 17, FontStyle.Italic, TextAnchor.UpperLeft, new Color(0.24f, 0.15f, 0.08f, 0.80f));
            _inputPlaceholder.horizontalOverflow = HorizontalWrapMode.Wrap;

            _inputField = boxGo.AddComponent<HeraldInputField>();
            _inputField.textComponent = _inputText;
            _inputField.placeholder = _inputPlaceholder;
            _inputField.targetGraphic = _composerBg;
            _inputField.customCaretColor = true;
            _inputField.caretColor = InkDark;
            _inputField.caretWidth = 2;
            _inputField.selectionColor = SelectionTint;
            _inputField.characterLimit = ChatEntryDto.DefaultMaxTextChars;
            _inputField.lineType = InputField.LineType.MultiLineNewline;
            _inputField.ResolveCompositionAnchor = ResolveImeCandidateAnchor;
            _inputField.SubmitPressed += HandleInputSubmit;
            _inputField.EscapePressed += HandleInputEscape;
            _inputField.TabPressed += HandleInputTab;
            _inputField.DraftChanged += HandleInputDraftChanged;
            _inputField.FocusChanged += HandleInputFocusChanged;

            // Round hand-stamped red wax-seal Send button
            var sendGo = CreateRect("SendSeal", parent, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-118f, 74f), new Vector2(-46f, 146f));
            _sendButtonRect = sendGo.GetComponent<RectTransform>();
            _sendButtonBg = sendGo.AddComponent<Image>();
            _sendButtonBg.sprite = _waxSealSprite;
            _sendButtonBg.color = SealEnabledTint;
            _sendButtonBg.raycastTarget = true;
            _sendButton = sendGo.AddComponent<Button>();
            _sendButton.targetGraphic = _sendButtonBg;
            _sendButton.navigation = new Navigation { mode = Navigation.Mode.None };
            ColorBlock scb = _sendButton.colors;
            scb.normalColor = Color.white;
            scb.highlightedColor = new Color(1.08f, 1.04f, 1.02f, 1f);
            scb.pressedColor = new Color(0.84f, 0.80f, 0.78f, 1f);
            _sendButton.colors = scb;
            _sendButton.onClick.AddListener(HandleInputSubmit);

            var sendLblGo = CreateRect("Label", sendGo.transform, Vector2.zero, Vector2.one, new Vector2(6f, 6f), new Vector2(-6f, -6f));
            Text sendLbl = CreateUiText(sendLblGo, "Enter", 14, FontStyle.Bold, TextAnchor.MiddleCenter, CreamInk);
            sendLbl.font = _displayFont ?? _font;
            Shadow sendShadow = sendLblGo.AddComponent<Shadow>();
            sendShadow.effectColor = new Color(0.18f, 0.03f, 0.02f, 0.65f);
            sendShadow.effectDistance = new Vector2(0f, -1f);
        }

        private void RebuildFeed(HeraldParchmentViewState state, IReadOnlyList<ChatEntryDto> entries)
        {
            if (_contentRect == null) return;

            for (int i = 0; i < _entryPool.Count; i++)
            {
                if (_entryPool[i] != null)
                {
                    // Destroy is deferred, but we can bake a new channel's page in this frame.
                    _entryPool[i].SetActive(false);
                    UnityEngine.Object.Destroy(_entryPool[i]);
                }
            }
            _entryPool.Clear();

            int count = entries != null ? entries.Count : 0;
            int start = count > MaxRenderedMessages ? count - MaxRenderedMessages : 0;

            if (count == 0)
            {
                if (_emptyStateGo != null && _emptyStateText != null)
                {
                    _emptyStateGo.SetActive(true);
                    switch (state.ActiveTab)
                    {
                        case HeraldUiTab.World:
                            _emptyStateText.text = "No dispatches yet.\nPress Enter to write the first one.";
                            break;
                        case HeraldUiTab.Region:
                            _emptyStateText.text = "All quiet in " + FormatRegionShort(state.LocalRegion) + ".\nRegional dispatches reach the same archipelago, or 25 km in open waters.";
                            break;
                        case HeraldUiTab.Letters:
                            _emptyStateText.text = state.AllowCrewInLetters
                                ? "No crew dispatches yet."
                                : "Crew channel unavailable.";
                            break;
                    }
                }
                return;
            }

            if (_emptyStateGo != null)
                _emptyStateGo.SetActive(false);

            bool firstGroup = true;
            int idx = start;
            while (idx < count)
            {
                ChatEntryDto first = entries[idx];
                if (!firstGroup)
                    CreateGroupDivider(first.MessageId);
                firstGroup = false;

                if (first.Channel == (byte)ChatChannel.System)
                {
                    CreateSystemBanner(first);
                    idx++;
                    continue;
                }

                int groupEnd = idx + 1;
                while (groupEnd < count &&
                       (groupEnd - idx) < MaxMessagesPerGroup &&
                       CanGroupEntries(entries[groupEnd - 1], entries[groupEnd]))
                {
                    groupEnd++;
                }

                bool isSelf = IsLocalEntry(first, state);
                CreateMessageGroup(entries, idx, groupEnd, isSelf);
                idx = groupEnd;
            }
        }

        private static bool CanGroupEntries(ChatEntryDto prev, ChatEntryDto curr)
        {
            if (prev.Channel == (byte)ChatChannel.System || curr.Channel == (byte)ChatChannel.System)
                return false;
            if (prev.Channel != curr.Channel || prev.SenderRegion != curr.SenderRegion)
                return false;
            if (prev.GameDay != curr.GameDay)
                return false;

            float dt = Mathf.Abs(HeraldChatEngine.NormalizeTimeOfDay(curr.GameTimeOfDay) -
                                 HeraldChatEngine.NormalizeTimeOfDay(prev.GameTimeOfDay));
            if (dt > MaxGroupGapGameHours)
                return false;

            if (prev.SenderNetId != 0u && curr.SenderNetId != 0u)
                return prev.SenderNetId == curr.SenderNetId;

            return string.Equals(prev.SenderName ?? "", curr.SenderName ?? "", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsLocalEntry(ChatEntryDto entry, HeraldParchmentViewState state)
        {
            if (entry.Channel == (byte)ChatChannel.System)
                return false;
            if (state.LocalSenderNetId != 0u && entry.SenderNetId != 0u)
                return entry.SenderNetId == state.LocalSenderNetId;
            if (!string.IsNullOrEmpty(state.LocalSenderName) && !string.IsNullOrEmpty(entry.SenderName))
                return string.Equals(entry.SenderName, state.LocalSenderName, StringComparison.OrdinalIgnoreCase);
            return false;
        }

        private void CreateGroupDivider(ulong messageId)
        {
            var divGo = new GameObject("Divider_" + messageId);
            divGo.layer = _contentRect.gameObject.layer;
            divGo.transform.SetParent(_contentRect, false);
            divGo.AddComponent<RectTransform>();
            LayoutElement le = divGo.AddComponent<LayoutElement>();
            le.preferredHeight = 20f;
            le.minHeight = 20f;

            Text divText = CreateUiText(divGo, "───  ❦  ───", 12, FontStyle.Normal, TextAnchor.MiddleCenter, InkDivider);
            divText.raycastTarget = false;
            _entryPool.Add(divGo);
        }

        private void CreateSystemBanner(ChatEntryDto entry)
        {
            var bannerGo = new GameObject("System_" + entry.MessageId);
            bannerGo.layer = _contentRect.gameObject.layer;
            bannerGo.transform.SetParent(_contentRect, false);
            bannerGo.AddComponent<RectTransform>();

            Image bg = bannerGo.AddComponent<Image>();
            bg.sprite = _systemBannerSprite;
            bg.type = Image.Type.Sliced;
            bg.color = Color.white;
            bg.raycastTarget = false;

            VerticalLayoutGroup vlg = bannerGo.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(14, 14, 10, 10);
            vlg.spacing = 4f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var headerGo = new GameObject("Header");
            headerGo.layer = bannerGo.layer;
            headerGo.transform.SetParent(bannerGo.transform, false);
            headerGo.AddComponent<RectTransform>();
            HorizontalLayoutGroup hlg = headerGo.AddComponent<HorizontalLayoutGroup>();
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.spacing = 8f;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;

            var nameGo = new GameObject("SenderName");
            nameGo.layer = headerGo.layer;
            nameGo.transform.SetParent(headerGo.transform, false);
            nameGo.AddComponent<RectTransform>();
            LayoutElement nameLe = nameGo.AddComponent<LayoutElement>();
            nameLe.flexibleWidth = 1f;
            string senderLabel = "⚓ " + (string.IsNullOrEmpty(entry.SenderName) ? "Harbormaster" : entry.SenderName);
            Text nameText = CreateUiText(nameGo, senderLabel, 18, FontStyle.Bold, TextAnchor.MiddleLeft, InkSystem);
            nameText.font = _displayFont ?? _font;

            var metaGo = new GameObject("Meta");
            metaGo.layer = headerGo.layer;
            metaGo.transform.SetParent(headerGo.transform, false);
            metaGo.AddComponent<RectTransform>();
            LayoutElement metaLe = metaGo.AddComponent<LayoutElement>();
            metaLe.flexibleWidth = 0f;
            CreateUiText(metaGo, FormatEntryMeta(entry), 13, FontStyle.Italic, TextAnchor.MiddleRight, InkMuted);

            var bodyGo = new GameObject("Body");
            bodyGo.layer = bannerGo.layer;
            bodyGo.transform.SetParent(bannerGo.transform, false);
            bodyGo.AddComponent<RectTransform>();
            Text bodyText = CreateUiText(bodyGo, entry.Text ?? "", 20, FontStyle.Bold, TextAnchor.UpperLeft, InkTitle);
            bodyText.horizontalOverflow = HorizontalWrapMode.Wrap;
            bodyText.verticalOverflow = VerticalWrapMode.Overflow;
            bodyText.lineSpacing = 1.12f;

            _entryPool.Add(bannerGo);
        }

        private void CreateMessageGroup(IReadOnlyList<ChatEntryDto> entries, int startIdx, int endIdx, bool isSelf)
        {
            ChatEntryDto first = entries[startIdx];
            ChatChannel ch = (ChatChannel)first.Channel;

            var cardGo = new GameObject("Group_" + first.MessageId);
            cardGo.layer = _contentRect.gameObject.layer;
            cardGo.transform.SetParent(_contentRect, false);
            cardGo.AddComponent<RectTransform>();

            bool hasAccent = isSelf || ch == ChatChannel.Crew;
            if (hasAccent)
            {
                Image cardTint = AddFlatImage(cardGo, ch == ChatChannel.Crew ? CrewCardTint : SelfCardTint, raycast: false);
                cardTint.raycastTarget = false;
            }

            VerticalLayoutGroup cardVlg = cardGo.AddComponent<VerticalLayoutGroup>();
            cardVlg.padding = new RectOffset(hasAccent ? 14 : 6, 8, 5, 6);
            cardVlg.spacing = 4f;
            cardVlg.childControlWidth = true;
            cardVlg.childControlHeight = true;
            cardVlg.childForceExpandWidth = true;
            cardVlg.childForceExpandHeight = false;

            if (hasAccent)
            {
                var barGo = CreateRect("AccentBar", cardGo.transform, new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(2f, 4f), new Vector2(5f, -4f));
                LayoutElement barLe = barGo.AddComponent<LayoutElement>();
                barLe.ignoreLayout = true;
                AddFlatImage(barGo, ch == ChatChannel.Crew ? CrewAccentBar : SelfAccentBar, raycast: false);
            }

            // Header row: Captain Name on left, Region · Day · HH:MM on right
            var headerGo = new GameObject("Header");
            headerGo.layer = cardGo.layer;
            headerGo.transform.SetParent(cardGo.transform, false);
            headerGo.AddComponent<RectTransform>();
            HorizontalLayoutGroup hlg = headerGo.AddComponent<HorizontalLayoutGroup>();
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.spacing = 8f;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;

            string rawName = string.IsNullOrEmpty(first.SenderName) ? "Sailor" : first.SenderName;
            Color nameColor = ch == ChatChannel.Crew ? InkCrew : ResolveAuthorInkColor(rawName);

            var nameGo = new GameObject("SenderName");
            nameGo.layer = headerGo.layer;
            nameGo.transform.SetParent(headerGo.transform, false);
            nameGo.AddComponent<RectTransform>();
            LayoutElement nameLe = nameGo.AddComponent<LayoutElement>();
            nameLe.flexibleWidth = 1f;
            nameLe.minWidth = 80f;
            string senderLabel = ch == ChatChannel.Crew ? ("[Crew] " + rawName) : rawName;
            Text nameText = CreateUiText(nameGo, senderLabel, 19, FontStyle.Bold, TextAnchor.MiddleLeft, nameColor);
            nameText.horizontalOverflow = HorizontalWrapMode.Wrap;

            var metaGo = new GameObject("Meta");
            metaGo.layer = headerGo.layer;
            metaGo.transform.SetParent(headerGo.transform, false);
            metaGo.AddComponent<RectTransform>();
            LayoutElement metaLe = metaGo.AddComponent<LayoutElement>();
            metaLe.flexibleWidth = 0f;
            CreateUiText(metaGo, FormatEntryMeta(first), 14, FontStyle.Italic, TextAnchor.MiddleRight, InkMuted);

            // Stacked body messages within the group
            for (int i = startIdx; i < endIdx; i++)
            {
                ChatEntryDto item = entries[i];
                var bodyGo = new GameObject("Body_" + item.MessageId);
                bodyGo.layer = cardGo.layer;
                bodyGo.transform.SetParent(cardGo.transform, false);
                bodyGo.AddComponent<RectTransform>();
                Text bodyText = CreateUiText(bodyGo, item.Text ?? "", 21, FontStyle.Normal, TextAnchor.UpperLeft, InkDark);
                bodyText.horizontalOverflow = HorizontalWrapMode.Wrap;
                bodyText.verticalOverflow = VerticalWrapMode.Overflow;
                bodyText.lineSpacing = 1.12f;
            }

            _entryPool.Add(cardGo);
        }

        private static Color ResolveAuthorInkColor(string senderName)
        {
            if (string.IsNullOrEmpty(senderName)) return InkTitle;
            unchecked
            {
                uint hash = 2166136261u;
                for (int i = 0; i < senderName.Length; i++)
                {
                    hash ^= char.ToLowerInvariant(senderName[i]);
                    hash *= 16777619u;
                }
                return AuthorInkPalette[hash % (uint)AuthorInkPalette.Length];
            }
        }

        private void UpdateTabVisual(int idx, bool active, int unread)
        {
            TabButtonRefs t = _tabs[idx];
            if (t == null || t.Rect == null) return;

            int activeInt = active ? 1 : 0;
            if (t.LastActiveState != activeInt)
            {
                t.LastActiveState = activeInt;
                if (t.Background != null)
                {
                    t.Background.sprite = active ? _tabActiveSprite : _tabInactiveSprite;
                    t.Background.type = Image.Type.Sliced;
                    t.Background.color = active ? t.BaseColor : Color.white;
                }
                if (t.Label != null)
                    t.Label.color = active ? CreamInk : InkTitle;
                if (t.AccentBar != null)
                    t.AccentBar.gameObject.SetActive(!active);
                if (t.ActiveUnderline != null)
                    t.ActiveUnderline.SetActive(active);
            }

            int shownUnread = active ? 0 : unread;
            if (t.LastUnread != shownUnread)
            {
                t.LastUnread = shownUnread;
                if (t.BadgeGo != null)
                {
                    bool showBadge = shownUnread > 0;
                    t.BadgeGo.SetActive(showBadge);
                    if (showBadge && t.BadgeText != null)
                        t.BadgeText.text = shownUnread > 99 ? "99" : shownUnread.ToString(CultureInfo.InvariantCulture);
                }
            }
        }

        private void UpdateComposerVisuals(bool focused)
        {
            int state = focused ? 1 : 0;
            if (_cachedFocusedBg == state) return;
            _cachedFocusedBg = state;
            if (_composerBg != null)
            {
                _composerBg.sprite = focused ? _composerActiveSprite : _composerIdleSprite;
                _composerBg.type = Image.Type.Sliced;
                _composerBg.color = Color.white;
            }
        }

        private void UpdateScrollbarVisual()
        {
            if (_scrollbarTrackGo == null || _scrollbarThumbRect == null || _scrollRect == null) return;
            bool canScroll = Scrollable;
            if (_scrollbarTrackGo.activeSelf != canScroll)
                _scrollbarTrackGo.SetActive(canScroll);
            if (!canScroll) return;

            float contentH = Mathf.Max(1f, _contentRect.rect.height);
            float viewportH = Mathf.Max(1f, _feedViewportRect.rect.height);
            float ratio = Mathf.Clamp(viewportH / contentH, 0.12f, 1f);
            float norm = Mathf.Clamp01(_scrollRect.verticalNormalizedPosition);
            float yMin = norm * (1f - ratio);
            _scrollbarThumbRect.anchorMin = new Vector2(0f, yMin);
            _scrollbarThumbRect.anchorMax = new Vector2(1f, yMin + ratio);
            _scrollbarThumbRect.offsetMin = Vector2.zero;
            _scrollbarThumbRect.offsetMax = Vector2.zero;
        }

        private void UpdateCharCountAndHeight()
        {
            if (_inputField == null) return;
            string current = _inputField.text ?? "";
            int limit = Math.Max(40, _inputField.characterLimit);

            if (_charCountText != null && (_cachedCharLen != current.Length || _cachedCharLimit != limit))
            {
                _cachedCharLen = current.Length;
                _cachedCharLimit = limit;
                _charCountText.text = current.Length.ToString(CultureInfo.InvariantCulture) + " / " + limit.ToString(CultureInfo.InvariantCulture);
                _charCountText.color = current.Length >= limit ? InkNotice : InkMuted;
            }

            float targetH = MinComposerHeight;
            if (_inputText != null && current.Length > 0)
            {
                float boxInnerWidth = _composerBoxRect != null && _composerBoxRect.rect.width > 40f
                    ? _composerBoxRect.rect.width - 28f
                    : (ScrollWidth - 172f - 28f);
                TextGenerationSettings settings = _inputText.GetGenerationSettings(new Vector2(boxInnerWidth, 0f));
                float prefH = _inputText.cachedTextGeneratorForLayout.GetPreferredHeight(current + " ", settings) /
                              Mathf.Max(0.01f, _inputText.pixelsPerUnit);
                targetH = Mathf.Clamp(prefH + 24f, MinComposerHeight, MaxComposerHeight);
            }

            ApplyComposerHeight(targetH);
        }

        private void ApplyComposerHeight(float height)
        {
            if (Mathf.Abs(height - _lastComposerHeight) < 1.0f)
                return;
            _lastComposerHeight = height;

            float topY = ComposerBottomY + height;
            if (_composerBoxRect != null)
            {
                _composerBoxRect.offsetMin = new Vector2(44f, ComposerBottomY);
                _composerBoxRect.offsetMax = new Vector2(-128f, topY);
            }
            if (_targetDotRect != null)
            {
                _targetDotRect.offsetMin = new Vector2(46f, topY + 10f);
                _targetDotRect.offsetMax = new Vector2(56f, topY + 20f);
            }
            if (_targetLabelRect != null)
            {
                _targetLabelRect.offsetMin = new Vector2(62f, topY + 4f);
                _targetLabelRect.offsetMax = new Vector2(-8f, topY + 26f);
            }
            if (_charCountRect != null)
            {
                _charCountRect.offsetMin = new Vector2(0f, topY + 4f);
                _charCountRect.offsetMax = new Vector2(-46f, topY + 26f);
            }
            if (_composerRuleThinRect != null)
            {
                _composerRuleThinRect.offsetMin = new Vector2(44f, topY + 29f);
                _composerRuleThinRect.offsetMax = new Vector2(-44f, topY + 30f);
            }
            if (_composerRuleRect != null)
            {
                _composerRuleRect.offsetMin = new Vector2(44f, topY + 32.5f);
                _composerRuleRect.offsetMax = new Vector2(-44f, topY + 34.5f);
            }
            if (_feedViewportRect != null)
            {
                _feedViewportRect.offsetMin = new Vector2(42f, topY + 40f);
            }
            if (_scrollbarTrackRect != null)
            {
                _scrollbarTrackRect.offsetMin = new Vector2(-44f, topY + 44f);
            }
            if (_newMsgPillRect != null)
            {
                _newMsgPillRect.offsetMin = new Vector2(-118f, topY + 46f);
                _newMsgPillRect.offsetMax = new Vector2(118f, topY + 80f);
            }
            if (_sendButtonRect != null)
            {
                float btnCenter = ComposerBottomY + Mathf.Min(height, 100f) * 0.5f;
                _sendButtonRect.offsetMin = new Vector2(-118f, btnCenter - 36f);
                _sendButtonRect.offsetMax = new Vector2(-46f, btnCenter + 36f);
            }
            if (_stickToBottom)
                _pendingScrollBottomFrames = Math.Max(_pendingScrollBottomFrames, 1);
            _renderDirty = true;
        }

        private void OnScrollChanged(Vector2 pos)
        {
            _renderDirty = true;
            _stickToBottom = pos.y <= 0.04f;
            if (_stickToBottom && _newMsgPillGo != null && _newMsgPillGo.activeSelf)
                _newMsgPillGo.SetActive(false);
        }

        private void JumpToBottom()
        {
            _stickToBottom = true;
            _pendingScrollBottomFrames = 2;
            if (_newMsgPillGo != null)
                _newMsgPillGo.SetActive(false);
        }

        private void NudgeScroll(float deltaNormalized)
        {
            if (_scrollRect == null) return;
            float next = Mathf.Clamp01(_scrollRect.verticalNormalizedPosition + deltaNormalized);
            _scrollRect.verticalNormalizedPosition = next;
            OnScrollChanged(new Vector2(0f, next));
        }

        private void HandleInputSubmit()
        {
            string text = _inputField != null ? (_inputField.text ?? "") : "";
            SubmitRequested?.Invoke(text);
        }

        private void HandleInputEscape()
        {
            UpdateComposerVisuals(focused: false);
            InputEscapeConsumed?.Invoke();
            ComposingFocusChanged?.Invoke(false);
        }

        private void HandleInputTab(bool reverse)
        {
            TabCycleRequested?.Invoke(reverse);
        }

        private void HandleInputDraftChanged(string draft)
        {
            UpdateCharCountAndHeight();
            DraftChanged?.Invoke(draft ?? "");
        }

        private void HandleInputFocusChanged(bool focused)
        {
            UpdateComposerVisuals(focused);
            ComposingFocusChanged?.Invoke(focused);
        }

        private void EnsureEventSystemActive(bool wantActive)
        {
            if (wantActive)
            {
                if (EventSystem.current != null)
                {
                    if (_ownedEventSystemGo != null && _ownedEventSystemGo.activeSelf &&
                        EventSystem.current.gameObject != _ownedEventSystemGo)
                    {
                        _ownedEventSystemGo.SetActive(false);
                    }
                    return;
                }

                if (_ownedEventSystemGo == null)
                {
                    _ownedEventSystemGo = new GameObject("SailwindHeraldChat_EventSystem");
                    _ownedEventSystemGo.hideFlags = HideFlags.HideAndDontSave;
                    UnityEngine.Object.DontDestroyOnLoad(_ownedEventSystemGo);
                    _ownedEventSystemGo.AddComponent<EventSystem>();
                    _ownedEventSystemGo.AddComponent<StandaloneInputModule>();
                }

                if (!_ownedEventSystemGo.activeSelf)
                    _ownedEventSystemGo.SetActive(true);
            }
            else
            {
                if (_ownedEventSystemGo != null && _ownedEventSystemGo.activeSelf)
                    _ownedEventSystemGo.SetActive(false);
            }
        }

        private void EnsureFontAndSprites()
        {
            if (_font == null)
            {
                string[] family = { "Segoe UI", "Noto Sans", "DejaVu Sans", "Liberation Sans", "Arial",
                    "Yu Gothic UI", "Yu Gothic", "Meiryo", "Hiragino Sans", "Noto Sans CJK JP",
                    "Microsoft YaHei UI", "Microsoft YaHei", "SimSun", "PingFang SC", "Noto Sans CJK SC",
                    "Microsoft JhengHei UI", "Microsoft JhengHei", "PingFang TC", "Noto Sans CJK TC",
                    "Malgun Gothic", "Apple SD Gothic Neo", "Noto Sans CJK KR", "WenQuanYi Zen Hei" };
                // One dynamic Unity font holds an ordered, per-character fallback to installed fonts.
                // Font files are never downloaded, copied, bundled or required by the server.
                _font = CreateInstalledFont(family, requireCyrillic: true);
                _ownsFont = _font != null;
                if (_font == null)
                    _font = Resources.GetBuiltinResource<Font>("Arial.ttf");
                _displayFont = CreateInstalledFont(new[] { "Georgia", "Palatino Linotype", "Noto Serif",
                    "Liberation Serif", "DejaVu Serif", "Times New Roman" }, requireCyrillic: false);
            }

            if (_whiteTex == null)
            {
                _whiteTex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false);
                _whiteTex.hideFlags = HideFlags.HideAndDontSave;
                var px = new Color32[]
                {
                    new Color32(255, 255, 255, 255),
                    new Color32(255, 255, 255, 255),
                    new Color32(255, 255, 255, 255),
                    new Color32(255, 255, 255, 255),
                };
                _whiteTex.SetPixels32(px);
                _whiteTex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
                _whiteSprite = Sprite.Create(_whiteTex, new Rect(0, 0, 2, 2), new Vector2(0.5f, 0.5f));
                _whiteSprite.hideFlags = HideFlags.HideAndDontSave;
            }

            if (_parchmentTex == null)
            {
                _parchmentTex = GenerateParchmentTexture((int)ScrollWidth, (int)ScrollHeight);
                _parchmentSprite = Sprite.Create(_parchmentTex, new Rect(0, 0, _parchmentTex.width, _parchmentTex.height), new Vector2(0.5f, 0.5f));
                _parchmentSprite.hideFlags = HideFlags.HideAndDontSave;
            }

            if (_waxSealTex == null)
            {
                _waxSealTex = GenerateWaxSealTexture(96);
                _waxSealSprite = Sprite.Create(_waxSealTex, new Rect(0, 0, 96, 96), new Vector2(0.5f, 0.5f));
                _waxSealSprite.hideFlags = HideFlags.HideAndDontSave;
            }

            if (_circleTex == null)
            {
                _circleTex = GenerateCircleTexture(32);
                _circleSprite = Sprite.Create(_circleTex, new Rect(0, 0, 32, 32), new Vector2(0.5f, 0.5f));
                _circleSprite.hideFlags = HideFlags.HideAndDontSave;
            }

            if (_pillTex == null)
            {
                _pillTex = GenerateRoundedRectTexture(48, 32, 14f, Color.white, new Color(0.95f, 0.90f, 0.78f, 0.35f), 1.5f);
                _pillSprite = CreateSlicedSprite(_pillTex, 15f);
            }

            if (_tabActiveTex == null)
            {
                _tabActiveTex = GenerateTabActiveTexture(64, 40);
                _tabActiveSprite = CreateSlicedSprite(_tabActiveTex, 10f);
            }

            if (_tabInactiveTex == null)
            {
                _tabInactiveTex = GenerateTabInactiveTexture(64, 40);
                _tabInactiveSprite = CreateSlicedSprite(_tabInactiveTex, 10f);
            }

            if (_composerIdleTex == null)
            {
                _composerIdleTex = GenerateComposerTexture(64, 64, focused: false);
                _composerIdleSprite = CreateSlicedSprite(_composerIdleTex, 12f);
            }

            if (_composerActiveTex == null)
            {
                _composerActiveTex = GenerateComposerTexture(64, 64, focused: true);
                _composerActiveSprite = CreateSlicedSprite(_composerActiveTex, 12f);
            }

            if (_systemBannerTex == null)
            {
                _systemBannerTex = GenerateSystemBannerTexture(64, 64);
                _systemBannerSprite = CreateSlicedSprite(_systemBannerTex, 10f);
            }
        }

        private static Sprite CreateSlicedSprite(Texture2D tex, float border)
        {
            Sprite sp = Sprite.Create(
                tex,
                new Rect(0f, 0f, tex.width, tex.height),
                new Vector2(0.5f, 0.5f),
                100f,
                0u,
                SpriteMeshType.FullRect,
                new Vector4(border, border, border, border));
            sp.hideFlags = HideFlags.HideAndDontSave;
            return sp;
        }

        private static Font CreateInstalledFont(string[] preferred, bool requireCyrillic)
        {
            Font candidate = null;
            try
            {
                var installed = new HashSet<string>(Font.GetOSInstalledFontNames(), StringComparer.OrdinalIgnoreCase);
                var names = new List<string>(preferred.Length);
                foreach (string name in preferred)
                    if (installed.Contains(name)) names.Add(name);
                if (names.Count == 0) return null;
                candidate = Font.CreateDynamicFontFromOSFont(names.ToArray(), 25);
                if (candidate == null || !candidate.HasCharacter('A') ||
                    (requireCyrillic && !candidate.HasCharacter('\u0416')))
                {
                    if (candidate != null) UnityEngine.Object.Destroy(candidate);
                    return null;
                }
                candidate.hideFlags = HideFlags.HideAndDontSave;
                return candidate;
            }
            catch
            {
                if (candidate != null) UnityEngine.Object.Destroy(candidate);
                return null;
            }
        }

        private static Texture2D GenerateParchmentTexture(int w, int h)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            var pixels = new Color32[w * h];
            float compassCx = w * 0.5f;
            float compassCy = h * 0.515f; // Centered in message feed viewport (Unity y=0 is bottom)
            const float compassOuterR = 172f;
            const float compassInnerR = 158f;
            const float compassCardinalR = 160f;
            const float compassInterR = 112f;

            for (int y = 0; y < h; y++)
            {
                float ny = (float)y / (h - 1);
                int my = y < (h - 1 - y) ? y : (h - 1 - y);
                float dyN = (ny - 0.5f) * 2f;
                float laidLine = Mathf.Sin(y * 0.52f) * 0.0055f;

                for (int x = 0; x < w; x++)
                {
                    float nx = (float)x / (w - 1);
                    int mx = x < (w - 1 - x) ? x : (w - 1 - x);
                    float dxN = (nx - 0.5f) * 2f;

                    // Multi-octave organic parchment grain + faint laid-paper wire texture
                    float n1 = Mathf.PerlinNoise(nx * 4.4f + 1.3f, ny * 4.4f + 2.7f);
                    float n2 = Mathf.PerlinNoise(nx * 16.5f + 7.1f, ny * 16.5f + 3.4f);
                    float n3 = Mathf.PerlinNoise(nx * 54.0f + 0.5f, ny * 54.0f + 9.2f);
                    float grain = (n1 * 0.52f + n2 * 0.30f + n3 * 0.18f) - 0.5f;

                    // Subtle aged foxing spots near margins
                    float foxNoise = Mathf.PerlinNoise(nx * 29.0f + 13.7f, ny * 29.0f + 4.9f);
                    float edgeDistNorm = Mathf.Clamp01(Mathf.Min(nx, Math.Min(1f - nx, Math.Min(ny, 1f - ny))) * 5.0f);
                    float foxing = foxNoise > 0.78f ? (foxNoise - 0.78f) * 0.42f * (1.2f - edgeDistNorm * 0.65f) : 0f;

                    // Warm aged vignette (PBR-calibrated matte parchment albedo to stay below bloom threshold in sun)
                    float radial = Mathf.Clamp01(dxN * dxN * 0.62f + dyN * dyN * 0.54f);
                    float vigR = 1f - radial * 0.105f;
                    float vigG = 1f - radial * 0.135f;
                    float vigB = 1f - radial * 0.185f;

                    float r = (0.765f + grain * 0.064f + laidLine - foxing * 0.40f) * vigR;
                    float g = (0.698f + grain * 0.064f + laidLine - foxing * 0.52f) * vigG;
                    float b = (0.568f + grain * 0.066f + laidLine - foxing * 0.64f) * vigB;

                    // Subtle compass rose watermark in feed center
                    float cdx = x - compassCx;
                    float cdy = y - compassCy;
                    if (Mathf.Abs(cdx) <= compassOuterR + 4f && Mathf.Abs(cdy) <= compassOuterR + 4f)
                    {
                        float wm = SampleCompassWatermark(cdx, cdy, compassOuterR, compassInnerR, compassCardinalR, compassInterR);
                        if (wm > 0.0005f)
                        {
                            r = Mathf.Lerp(r, 0.18f, wm);
                            g = Mathf.Lerp(g, 0.10f, wm);
                            b = Mathf.Lerp(b, 0.05f, wm);
                        }
                    }

                    // Ornate double-line maritime border & corner motifs
                    float inkAlpha = SampleFrameOrnament(mx, my);
                    if (inkAlpha > 0.001f)
                    {
                        r = Mathf.Lerp(r, 0.15f, inkAlpha);
                        g = Mathf.Lerp(g, 0.09f, inkAlpha);
                        b = Mathf.Lerp(b, 0.04f, inkAlpha);
                    }

                    // Soft edge bevel darkening at very perimeter
                    int minEdge = mx < my ? mx : my;
                    if (minEdge < 7)
                    {
                        float edgeFade = 0.84f + (minEdge / 7f) * 0.16f;
                        r *= edgeFade;
                        g *= edgeFade;
                        b *= edgeFade;
                    }

                    pixels[y * w + x] = new Color32(
                        (byte)(Mathf.Clamp01(r) * 255f),
                        (byte)(Mathf.Clamp01(g) * 255f),
                        (byte)(Mathf.Clamp01(b) * 255f),
                        255);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return tex;
        }

        private static float SampleFrameOrnament(int mx, int my)
        {
            float alpha = 0f;
            int minEdge = mx < my ? mx : my;

            // Outer thick ink frame (15..17) and inner fine ink frame (23)
            if (minEdge >= 15 && minEdge <= 17)
                alpha = 0.68f;
            else if (minEdge == 23)
                alpha = 0.48f;

            // Decorative corner square + centered diamond motif at (23..40, 23..40)
            if (mx >= 23 && mx <= 40 && my >= 23 && my <= 40)
            {
                if (mx == 40 || my == 40)
                    alpha = Mathf.Max(alpha, 0.45f);

                int d = Math.Abs(mx - 31) + Math.Abs(my - 31);
                if (d <= 4)
                    alpha = Mathf.Max(alpha, d <= 2 ? 0.56f : 0.32f);
            }

            return alpha;
        }

        private static float SampleCompassWatermark(
            float dx, float dy, float outerR, float innerR, float cardinalR, float interR)
        {
            float r = Mathf.Sqrt(dx * dx + dy * dy);
            if (r > outerR + 3f) return 0f;

            float alpha = 0f;

            // Concentric degree rings
            float dOuter = Mathf.Abs(r - outerR);
            if (dOuter < 1.6f) alpha = Mathf.Max(alpha, (1f - dOuter / 1.6f) * 0.055f);

            float dInner = Mathf.Abs(r - innerR);
            if (dInner < 1.2f) alpha = Mathf.Max(alpha, (1f - dInner / 1.2f) * 0.042f);

            float dHub = Mathf.Abs(r - 36f);
            if (dHub < 1.1f) alpha = Mathf.Max(alpha, (1f - dHub / 1.1f) * 0.036f);

            // 32 degree ticks between innerR and outerR
            if (r >= innerR && r <= outerR)
            {
                float angle = Mathf.Atan2(dy, dx);
                float step = Mathf.PI / 16f;
                float mod = Mathf.Abs(Mathf.Repeat(angle + step * 0.5f, step) - step * 0.5f) * r;
                if (mod < 0.9f)
                    alpha = Mathf.Max(alpha, (1f - mod / 0.9f) * 0.038f);
            }

            // 4 intercardinal half-shaded rays (rotated 45 deg)
            const float invSqrt2 = 0.70710678f;
            float rx = (dx + dy) * invSqrt2;
            float ry = (dy - dx) * invSqrt2;
            alpha = Mathf.Max(alpha, SampleCompassCrossRays(rx, ry, interR, 17f, 0.070f, 0.026f));

            // 4 cardinal half-shaded rays (drawn on top)
            float card = SampleCompassCrossRays(dx, dy, cardinalR, 24f, 0.095f, 0.034f);
            if (card > 0f) alpha = Mathf.Max(alpha, card);

            // Center rose dot
            if (r < 8f)
            {
                float dDot = Mathf.Abs(r - 5.5f);
                if (dDot < 1.2f) alpha = Mathf.Max(alpha, (1f - dDot / 1.2f) * 0.055f);
            }

            return alpha;
        }

        private static float SampleCompassCrossRays(
            float x, float y, float length, float halfWidth, float darkAlpha, float lightAlpha)
        {
            float ax = Mathf.Abs(x);
            float ay = Mathf.Abs(y);

            // Vertical rays (N / S)
            if (ay <= length)
            {
                float maxW = halfWidth * (1f - ay / length);
                if (ax <= maxW)
                {
                    float edge = Mathf.Clamp01((maxW - ax) * 0.85f);
                    bool darkSide = (y >= 0f) ? (x < 0f) : (x >= 0f);
                    return (darkSide ? darkAlpha : lightAlpha) * edge;
                }
            }

            // Horizontal rays (E / W)
            if (ax <= length)
            {
                float maxW = halfWidth * (1f - ax / length);
                if (ay <= maxW)
                {
                    float edge = Mathf.Clamp01((maxW - ay) * 0.85f);
                    bool darkSide = (x >= 0f) ? (y >= 0f) : (y < 0f);
                    return (darkSide ? darkAlpha : lightAlpha) * edge;
                }
            }

            return 0f;
        }

        private static Texture2D GenerateWaxSealTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            var pixels = new Color32[size * size];
            float half = size * 0.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x + 0.5f - half;
                    float dy = y + 0.5f - half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float angle = Mathf.Atan2(dy, dx);

                    // Gently irregular hand-stamped wax outer edge
                    float outerR = size * 0.425f +
                                   Mathf.Sin(angle * 7f + 0.4f) * 1.45f +
                                   Mathf.Cos(angle * 11f - 0.9f) * 0.95f +
                                   Mathf.Sin(angle * 5f + 1.7f) * 0.65f;

                    // Soft drop shadow cast onto parchment
                    float sdx = dx - 2.2f;
                    float sdy = dy + 2.6f;
                    float sr = Mathf.Sqrt(sdx * sdx + sdy * sdy);
                    float shadowAlpha = Mathf.Clamp01((outerR + 3.0f - sr) / 5.5f) * 0.28f;

                    float bodyMask = Mathf.Clamp01((outerR - r) * 1.25f);
                    if (bodyMask <= 0.001f)
                    {
                        pixels[y * size + x] = new Color32(42, 24, 14, (byte)(shadowAlpha * 255f));
                        continue;
                    }

                    // Raised wax rim ridge + recessed stamped inner face
                    float rimCenter = size * 0.345f;
                    float innerRing = size * 0.315f;
                    float rimBump = Mathf.Exp(-Mathf.Pow((r - rimCenter) / 4.2f, 2f));
                    float innerGroove = Mathf.Exp(-Mathf.Pow((r - innerRing) / 1.8f, 2f));

                    // Directional lighting from upper-left (Unity y+ is up)
                    float nx = r > 0.01f ? dx / r : 0f;
                    float ny = r > 0.01f ? dy / r : 0f;
                    float light = (-nx * 0.65f + ny * 0.76f);

                    float shade = 0.88f + rimBump * (0.14f + light * 0.24f) - innerGroove * 0.22f + light * 0.08f;
                    if (r < innerRing)
                        shade -= 0.06f;

                    // Subtle waxy micro-grain
                    float grain = (Mathf.PerlinNoise(x * 0.18f + 3.1f, y * 0.18f + 6.4f) - 0.5f) * 0.05f;
                    shade += grain;

                    // Specular gloss on upper-left rim
                    float spec = Mathf.Clamp01(rimBump * Mathf.Max(0f, light - 0.35f) * 0.95f);

                    float cr = Mathf.Clamp01(0.71f * shade + spec * 0.24f);
                    float cg = Mathf.Clamp01(0.155f * shade + spec * 0.14f);
                    float cb = Mathf.Clamp01(0.115f * shade + spec * 0.11f);

                    // Darken extreme outer bevel
                    float edgeBevel = Mathf.Clamp01((outerR - r) / 3.2f);
                    float bevelFactor = 0.74f + 0.26f * edgeBevel;
                    cr *= bevelFactor;
                    cg *= bevelFactor;
                    cb *= bevelFactor;

                    // Blend body over drop shadow at antialiased silhouette edge
                    float outA = Mathf.Max(bodyMask, shadowAlpha);
                    float blend = bodyMask / Mathf.Max(0.001f, outA);
                    cr = Mathf.Lerp(0.16f, cr, blend);
                    cg = Mathf.Lerp(0.09f, cg, blend);
                    cb = Mathf.Lerp(0.05f, cb, blend);

                    pixels[y * size + x] = new Color32(
                        (byte)(Mathf.Clamp01(cr) * 255f),
                        (byte)(Mathf.Clamp01(cg) * 255f),
                        (byte)(Mathf.Clamp01(cb) * 255f),
                        (byte)(Mathf.Clamp01(outA) * 255f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return tex;
        }

        private static Texture2D GenerateCircleTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            var pixels = new Color32[size * size];
            float half = size * 0.5f;
            float radius = half - 1.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x + 0.5f - half;
                    float dy = y + 0.5f - half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = Mathf.Clamp01(radius - r + 0.5f);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(alpha * 255f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return tex;
        }

        private static Texture2D GenerateRoundedRectTexture(
            int w, int h, float radius, Color fill, Color borderColor, float borderWidth)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            var pixels = new Color32[w * h];
            float hx = w * 0.5f - 1f;
            float hy = h * 0.5f - 1f;

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float px = Mathf.Abs(x + 0.5f - w * 0.5f);
                    float py = Mathf.Abs(y + 0.5f - h * 0.5f);
                    float qx = Mathf.Max(px - (hx - radius), 0f);
                    float qy = Mathf.Max(py - (hy - radius), 0f);
                    float dist = Mathf.Sqrt(qx * qx + qy * qy) - radius;

                    float mask = Mathf.Clamp01(0.5f - dist);
                    float borderMask = Mathf.Clamp01(1f - Mathf.Abs(dist + borderWidth * 0.5f) / Math.Max(0.8f, borderWidth * 0.6f));
                    Color c = Color.Lerp(fill, borderColor, borderMask * borderColor.a);
                    c.a = fill.a * mask;

                    pixels[y * w + x] = (Color32)c;
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return tex;
        }

        private static Texture2D GenerateTabActiveTexture(int w, int h)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            var pixels = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                float ny = (float)y / (h - 1);
                for (int x = 0; x < w; x++)
                {
                    int mx = x < (w - 1 - x) ? x : (w - 1 - x);
                    int my = y < (h - 1 - y) ? y : (h - 1 - y);

                    // Subtle chamfered corner cutout (2px)
                    if (mx + my < 2)
                    {
                        pixels[y * w + x] = new Color32(0, 0, 0, 0);
                        continue;
                    }

                    // Subtle top-to-bottom illumination gradient (tinted by tab BaseColor)
                    float shade = 0.90f + ny * 0.14f;
                    // Outer dark ink rim + inner pale hairline frame
                    if (mx == 0 || my == 0 || (mx + my == 2))
                        shade = 0.42f;
                    else if (mx == 3 || my == 3)
                        shade = Mathf.Min(1f, shade + 0.16f);

                    byte v = (byte)(Mathf.Clamp01(shade) * 255f);
                    pixels[y * w + x] = new Color32(v, v, v, 255);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return tex;
        }

        private static Texture2D GenerateTabInactiveTexture(int w, int h)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            var pixels = new Color32[w * h];
            Color fill = new Color(0.68f, 0.60f, 0.46f, 0.42f);
            Color border = new Color(0.20f, 0.12f, 0.06f, 0.72f);

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int mx = x < (w - 1 - x) ? x : (w - 1 - x);
                    int my = y < (h - 1 - y) ? y : (h - 1 - y);

                    if (mx + my < 2)
                    {
                        pixels[y * w + x] = new Color32(0, 0, 0, 0);
                        continue;
                    }

                    bool isBorder = mx == 0 || my == 0 || (mx + my == 2);
                    pixels[y * w + x] = (Color32)(isBorder ? border : fill);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return tex;
        }

        private static Texture2D GenerateComposerTexture(int w, int h, bool focused)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            var pixels = new Color32[w * h];
            Color fill = focused
                ? new Color(0.82f, 0.76f, 0.64f, 0.90f)
                : new Color(0.68f, 0.61f, 0.47f, 0.46f);
            Color outerBorder = focused
                ? new Color(0.14f, 0.08f, 0.03f, 0.95f)
                : new Color(0.24f, 0.15f, 0.08f, 0.72f);
            Color innerBorder = focused
                ? new Color(0.56f, 0.38f, 0.12f, 0.82f)
                : new Color(0.28f, 0.18f, 0.10f, 0.36f);

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int mx = x < (w - 1 - x) ? x : (w - 1 - x);
                    int my = y < (h - 1 - y) ? y : (h - 1 - y);

                    if (mx == 0 || my == 0 || (focused && (mx == 1 || my == 1)))
                        pixels[y * w + x] = (Color32)outerBorder;
                    else if (mx == 3 || my == 3)
                        pixels[y * w + x] = (Color32)innerBorder;
                    else
                        pixels[y * w + x] = (Color32)fill;
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return tex;
        }

        private static Texture2D GenerateSystemBannerTexture(int w, int h)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            var pixels = new Color32[w * h];
            Color fill = new Color(0.76f, 0.38f, 0.22f, 0.11f);
            Color ruleStrong = new Color(0.56f, 0.16f, 0.10f, 0.62f);
            Color ruleSoft = new Color(0.56f, 0.16f, 0.10f, 0.26f);

            for (int y = 0; y < h; y++)
            {
                int my = y < (h - 1 - y) ? y : (h - 1 - y);
                for (int x = 0; x < w; x++)
                {
                    int mx = x < (w - 1 - x) ? x : (w - 1 - x);
                    if (my == 0 || my == 1)
                        pixels[y * w + x] = (Color32)ruleStrong;
                    else if (my == 4 || mx == 0)
                        pixels[y * w + x] = (Color32)ruleSoft;
                    else
                        pixels[y * w + x] = (Color32)fill;
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return tex;
        }

        private static void SetTextIfChanged(Text target, ref string cache, string value)
        {
            if (target == null) return;
            string next = value ?? "";
            if (string.Equals(cache, next, StringComparison.Ordinal)) return;
            cache = next;
            target.text = next;
        }

        private static GameObject CreateRect(string name, Transform parent, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax)
        {
            var go = new GameObject(name);
            go.layer = parent.gameObject.layer;
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;
            return go;
        }

        private Image AddFlatImage(GameObject go, Color color, bool raycast)
        {
            Image img = go.AddComponent<Image>();
            img.sprite = _whiteSprite;
            img.color = color;
            img.raycastTarget = raycast;
            return img;
        }

        private Text CreateUiText(GameObject go, string text, int fontSize, FontStyle style, TextAnchor align, Color color)
        {
            Text t = go.AddComponent<Text>();
            t.font = _font;
            t.text = text;
            t.fontSize = fontSize;
            t.fontStyle = style;
            t.alignment = align;
            t.color = color;
            t.supportRichText = false;
            t.raycastTarget = false;
            return t;
        }

        private static int ComputeEntriesHash(HeraldUiTab tab, uint localSenderNetId, IReadOnlyList<ChatEntryDto> entries)
        {
            unchecked
            {
                int h = (int)tab * 397;
                h = (h * 397) ^ (int)localSenderNetId;
                if (entries == null) return h;
                int count = entries.Count;
                h = (h * 397) ^ count;
                int start = count > MaxRenderedMessages ? count - MaxRenderedMessages : 0;
                for (int i = start; i < count; i++)
                {
                    ChatEntryDto e = entries[i];
                    h = (h * 397) ^ e.MessageId.GetHashCode();
                    h = (h * 397) ^ e.Channel;
                    h = (h * 397) ^ (e.Text != null ? e.Text.Length : 0);
                }
                return h;
            }
        }

        private static string FormatEntryMeta(ChatEntryDto entry)
        {
            int totalMins = Mathf.FloorToInt(HeraldChatEngine.NormalizeTimeOfDay(entry.GameTimeOfDay) * 60f);
            int hh = (totalMins / 60) % 24;
            int mm = totalMins % 60;
            string time = "Day " + entry.GameDay.ToString(CultureInfo.InvariantCulture) + " · " +
                          hh.ToString("00", CultureInfo.InvariantCulture) + ":" +
                          mm.ToString("00", CultureInfo.InvariantCulture);
            ChatRegionKind region = (ChatRegionKind)entry.SenderRegion;
            if (region != ChatRegionKind.Unknown && entry.Channel != (byte)ChatChannel.System)
                return FormatRegionShort(region) + " · " + time;
            return time;
        }

        private static string FormatRegionTitle(ChatRegionKind r)
        {
            switch (r)
            {
                case ChatRegionKind.AlAnkh: return "AL'ANKH DISPATCHES";
                case ChatRegionKind.Emerald: return "EMERALD ARCHIPELAGO";
                case ChatRegionKind.Aestrin: return "AESTRIN DISPATCHES";
                case ChatRegionKind.OpenSea: return "OPEN SEA DISPATCHES";
                default: return "REGIONAL DISPATCHES";
            }
        }

        private static string FormatRegionShort(ChatRegionKind r)
        {
            switch (r)
            {
                case ChatRegionKind.AlAnkh: return "Al'Ankh";
                case ChatRegionKind.Emerald: return "Emerald";
                case ChatRegionKind.Aestrin: return "Aestrin";
                case ChatRegionKind.OpenSea: return "Open Sea";
                default: return "At Sea";
            }
        }
    }
}
