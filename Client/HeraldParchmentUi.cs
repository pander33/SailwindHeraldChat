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

    internal struct HeraldParchmentViewState
    {
        public HeraldUiTab ActiveTab;
        public ChatRegionKind LocalRegion;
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
        private const float TabWidth = 132f;
        private const float TabHeight = 38f;
        private const float ComposerBottomY = 70f;
        private const float MinComposerHeight = 86f;
        private const float MaxComposerHeight = 188f;
        private const int MaxRenderedMessages = 80;

        // Warm maritime parchment & sepia ink palette
        private static readonly Color ParchmentDayTint = new Color(0.96f, 0.92f, 0.82f, 0.99f);
        private static readonly Color InkDark = new Color(0.029f, 0.020f, 0.013f, 1f);
        private static readonly Color InkTitle = new Color(0.12f, 0.067f, 0.035f, 1f);
        private static readonly Color InkMuted = new Color(0.26f, 0.17f, 0.10f, 1f);
        private static readonly Color InkDivider = new Color(0.45f, 0.33f, 0.21f, 0.48f);
        private static readonly Color InkNotice = new Color(0.62f, 0.14f, 0.09f, 1f);
        private static readonly Color InkSystem = new Color(0.55f, 0.16f, 0.08f, 1f);
        private static readonly Color InkCrew = new Color(0.12f, 0.27f, 0.48f, 1f);
        private static readonly Color ComposerBgIdle = new Color(0.84f, 0.77f, 0.62f, 0.45f);
        private static readonly Color ComposerBgActive = new Color(0.98f, 0.95f, 0.87f, 0.75f);
        private static readonly Color SelectionTint = new Color(0.62f, 0.44f, 0.22f, 0.35f);
        private static readonly Color SealRed = new Color(0.68f, 0.15f, 0.11f, 1f);
        private static readonly Color SealRedHover = new Color(0.79f, 0.20f, 0.14f, 1f);
        private static readonly Color SealDisabled = new Color(0.46f, 0.38f, 0.31f, 0.65f);

        private static readonly Color TabWorldColor = new Color(0.74f, 0.56f, 0.22f, 1f);
        private static readonly Color TabRegionColor = new Color(0.26f, 0.48f, 0.30f, 1f);
        private static readonly Color TabLettersColor = new Color(0.64f, 0.19f, 0.16f, 1f);

        private sealed class TabButtonRefs
        {
            public HeraldUiTab Tab;
            public RectTransform Rect;
            public Image Background;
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
        private RectTransform _newMsgPillRect;
        private GameObject _newMsgPillGo;
        private RectTransform _composerRuleRect;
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

        public bool TryClickTab(Vector2 uv)
        {
            if (!_visible || _pageCamera == null || ImeOwnsControls) return false;
            foreach (TabButtonRefs tab in _tabs)
            {
                if (tab == null || tab.Rect == null || !tab.Rect.gameObject.activeInHierarchy) continue;
                tab.Rect.GetWorldCorners(_tabCorners);
                Vector3 a = _pageCamera.WorldToViewportPoint(_tabCorners[0]);
                Vector3 b = _pageCamera.WorldToViewportPoint(_tabCorners[2]);
                if (Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y),
                    Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y)).Contains(uv))
                {
                    TabSelected?.Invoke(tab.Tab);
                    return true;
                }
            }
            return false;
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
            _inputField.FocusAtEnd();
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
            SetTextIfChanged(_subtitleText, ref _cachedSubtitle, state.StatusSubtitle ?? "");

            UpdateTabVisual(0, state.ActiveTab == HeraldUiTab.World, state.WorldUnread);
            UpdateTabVisual(1, state.ActiveTab == HeraldUiTab.Region, state.RegionUnread);
            _tabs[2].Rect.gameObject.SetActive(state.AllowCrewInLetters);
            UpdateTabVisual(2, state.ActiveTab == HeraldUiTab.Letters, state.LettersUnread);

            SetTextIfChanged(_composerTargetLabel, ref _cachedTargetLabel, state.ChannelPromptLabel ?? "");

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
                    _sendButtonBg.color = canType ? SealRed : SealDisabled;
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

            string modeTag = string.IsNullOrEmpty(state.TransportLabel) ? "" : ("  ·  " + state.TransportLabel);
            string footer = IsEditing
                ? "Enter Send · Shift+Enter New line · Tab Channel · Esc Keep draft"
                : "Enter Write · Tab Channel · Wheel History · Esc Close";
            if (!string.IsNullOrEmpty(state.PointerHint)) footer += " · " + state.PointerHint;
            footer += modeTag;
            SetTextIfChanged(_footerHintText, ref _cachedFooter, footer);

            UpdateComposerVisuals(IsInputFocused);
            UpdateCharCountAndHeight();

            int contentHash = ComputeEntriesHash(state.ActiveTab, entries);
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

            if (_ownedEventSystemGo != null)
            {
                UnityEngine.Object.Destroy(_ownedEventSystemGo);
                _ownedEventSystemGo = null;
            }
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
            if (_canvasRoot != null)
            {
                UnityEngine.Object.Destroy(_canvasRoot);
                _canvasRoot = null;
            }
            if (_parchmentSprite != null)
            {
                UnityEngine.Object.Destroy(_parchmentSprite);
                _parchmentSprite = null;
            }
            if (_parchmentTex != null)
            {
                UnityEngine.Object.Destroy(_parchmentTex);
                _parchmentTex = null;
            }
            if (_whiteSprite != null)
            {
                UnityEngine.Object.Destroy(_whiteSprite);
                _whiteSprite = null;
            }
            if (_whiteTex != null)
            {
                UnityEngine.Object.Destroy(_whiteTex);
                _whiteTex = null;
            }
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
            BuildSideTab(0, HeraldUiTab.World, "WORLD", TabWorldColor, -150f);
            BuildSideTab(1, HeraldUiTab.Region, "REGION", TabRegionColor, 0f);
            BuildSideTab(2, HeraldUiTab.Letters, "CREW", TabLettersColor, 150f);

            // Top inner divider
            var borderTop = CreateRect("InnerRuleTop", paperGo.transform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(44f, -108f), new Vector2(-44f, -106f));
            AddFlatImage(borderTop, InkDivider, raycast: false);

            // Header title + subtitle + close seal
            var titleGo = CreateRect("Title", paperGo.transform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(56f, -66f), new Vector2(-56f, -24f));
            _titleText = CreateUiText(titleGo, "THE MARITIME HERALD", 34, FontStyle.Bold, TextAnchor.MiddleCenter, InkTitle);
            _titleText.font = _displayFont ?? _font;

            var subGo = CreateRect("Subtitle", paperGo.transform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(56f, -98f), new Vector2(-56f, -68f));
            _subtitleText = CreateUiText(subGo, "Maritime Dispatches", 16, FontStyle.Italic, TextAnchor.MiddleCenter, InkMuted);


            // Message feed viewport (ScrollRect + RectMask2D)
            var feedGo = CreateRect("FeedViewport", paperGo.transform, new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(42f, 196f), new Vector2(-42f, -169f));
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
            vlg.padding = new RectOffset(8, 12, 8, 12);
            vlg.spacing = 10f;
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

            // Empty state label centered in viewport
            _emptyStateGo = CreateRect("EmptyState", feedGo.transform, Vector2.zero, Vector2.one, new Vector2(24f, 24f), new Vector2(-24f, -24f));
            _emptyStateText = CreateUiText(_emptyStateGo, "", 20, FontStyle.Italic, TextAnchor.MiddleCenter, InkMuted);
            _emptyStateText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _emptyStateGo.SetActive(false);

            // "New messages ↓" pill floating above composer
            _newMsgPillGo = CreateRect("NewMessagesPill", paperGo.transform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-125f, 202f), new Vector2(125f, 236f));
            _newMsgPillRect = _newMsgPillGo.GetComponent<RectTransform>();
            Image pillImg = AddFlatImage(_newMsgPillGo, SealRed, raycast: true);
            Button pillBtn = _newMsgPillGo.AddComponent<Button>();
            pillBtn.targetGraphic = pillImg;
            pillBtn.navigation = new Navigation { mode = Navigation.Mode.None };
            pillBtn.onClick.AddListener(JumpToBottom);
            var pillLblGo = CreateRect("Label", _newMsgPillGo.transform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            CreateUiText(pillLblGo, "New dispatches ↓", 15, FontStyle.Bold, TextAnchor.MiddleCenter, new Color(0.98f, 0.94f, 0.86f, 1f));
            _newMsgPillGo.SetActive(false);

            // Divider above composer
            var composerRule = CreateRect("ComposerRule", paperGo.transform, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(44f, 188f), new Vector2(-44f, 190f));
            _composerRuleRect = composerRule.GetComponent<RectTransform>();
            AddFlatImage(composerRule, InkDivider, raycast: false);

            BuildComposerArea(paperGo.transform);

            // Footer hint strip
            var footerGo = CreateRect("FooterHint", paperGo.transform, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(44f, 22f), new Vector2(-44f, 44f));
            _footerHintText = CreateUiText(footerGo, "", 13, FontStyle.Normal, TextAnchor.MiddleCenter, InkMuted);

            ApplyComposerHeight(MinComposerHeight);
            _canvasRoot.SetActive(false);
        }

        private void BuildSideTab(int index, HeraldUiTab tab, string label, Color baseColor, float offsetY)
        {
            var go = new GameObject("Tab_" + tab);
            go.layer = _scrollContainer.gameObject.layer;
            go.transform.SetParent(_scrollContainer, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 1f);
            rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(TabWidth, TabHeight);
            rt.anchoredPosition = new Vector2(offsetY, -131f);

            Image bg = go.AddComponent<Image>();
            bg.sprite = _whiteSprite;
            bg.color = baseColor;
            bg.raycastTarget = true;

            Button btn = go.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
            ColorBlock cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.08f, 1.08f, 1.08f, 1f);
            cb.pressedColor = new Color(0.88f, 0.88f, 0.88f, 1f);
            btn.colors = cb;
            btn.onClick.AddListener(() => TabSelected?.Invoke(tab));

            var lblGo = CreateRect("Label", go.transform, Vector2.zero, Vector2.one, new Vector2(28f, 4f), new Vector2(-12f, -4f));
            Text lbl = CreateUiText(lblGo, label, 16, FontStyle.Bold, TextAnchor.MiddleCenter, new Color(0.98f, 0.94f, 0.86f, 1f));

            var badgeGo = CreateRect("UnreadBadge", go.transform, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-24f, -24f), new Vector2(-2f, -2f));
            AddFlatImage(badgeGo, new Color(0.86f, 0.22f, 0.14f, 1f), raycast: false);
            var badgeTextGo = CreateRect("Count", badgeGo.transform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            Text badgeText = CreateUiText(badgeTextGo, "", 12, FontStyle.Bold, TextAnchor.MiddleCenter, Color.white);
            badgeGo.SetActive(false);

            _tabs[index] = new TabButtonRefs
            {
                Tab = tab,
                Rect = rt,
                Background = bg,
                Label = lbl,
                BadgeGo = badgeGo,
                BadgeText = badgeText,
                BaseColor = baseColor,
            };
        }

        private void BuildComposerArea(Transform parent)
        {
            // Target channel label + char counter row
            var targetGo = CreateRect("TargetLabel", parent, new Vector2(0f, 0f), new Vector2(0.75f, 0f), new Vector2(46f, 160f), new Vector2(-8f, 182f));
            _targetLabelRect = targetGo.GetComponent<RectTransform>();
            _composerTargetLabel = CreateUiText(targetGo, "World dispatch", 15, FontStyle.Italic, TextAnchor.MiddleLeft, InkMuted);

            var countGo = CreateRect("CharCount", parent, new Vector2(0.75f, 0f), new Vector2(1f, 0f), new Vector2(0f, 160f), new Vector2(-46f, 182f));
            _charCountRect = countGo.GetComponent<RectTransform>();
            _charCountText = CreateUiText(countGo, "0 / 240", 14, FontStyle.Normal, TextAnchor.MiddleRight, InkMuted);

            // Notice line
            var noticeGo = CreateRect("NoticeLine", parent, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(46f, 46f), new Vector2(-46f, 68f));
            _noticeText = CreateUiText(noticeGo, "", 14, FontStyle.Bold, TextAnchor.MiddleLeft, InkNotice);
            noticeGo.SetActive(false);

            // Expandable input container box
            var boxGo = CreateRect("ComposerBox", parent, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(44f, ComposerBottomY), new Vector2(-124f, ComposerBottomY + MinComposerHeight));
            _composerBoxRect = boxGo.GetComponent<RectTransform>();
            _composerBg = AddFlatImage(boxGo, ComposerBgIdle, raycast: true);

            // Input text child
            var textGo = CreateRect("Text", boxGo.transform, Vector2.zero, Vector2.one, new Vector2(12f, 8f), new Vector2(-12f, -8f));
            _inputText = CreateUiText(textGo, "", 21, FontStyle.Normal, TextAnchor.UpperLeft, InkDark);
            _inputText.supportRichText = false;
            _inputText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _inputText.verticalOverflow = VerticalWrapMode.Truncate;
            _inputText.lineSpacing = 1.08f;

            // Placeholder child
            var phGo = CreateRect("Placeholder", boxGo.transform, Vector2.zero, Vector2.one, new Vector2(12f, 8f), new Vector2(-12f, -8f));
            _inputPlaceholder = CreateUiText(phGo, "Press Enter to write a dispatch…", 18, FontStyle.Italic, TextAnchor.UpperLeft, new Color(0.42f, 0.30f, 0.19f, 0.72f));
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

            // Red wax-seal Send button
            var sendGo = CreateRect("SendSeal", parent, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-112f, 84f), new Vector2(-44f, 140f));
            _sendButtonRect = sendGo.GetComponent<RectTransform>();
            _sendButtonBg = AddFlatImage(sendGo, SealRed, raycast: true);
            _sendButton = sendGo.AddComponent<Button>();
            _sendButton.targetGraphic = _sendButtonBg;
            _sendButton.navigation = new Navigation { mode = Navigation.Mode.None };
            ColorBlock scb = _sendButton.colors;
            scb.normalColor = Color.white;
            scb.highlightedColor = SealRedHover;
            scb.pressedColor = new Color(0.55f, 0.10f, 0.08f, 1f);
            _sendButton.colors = scb;
            _sendButton.onClick.AddListener(HandleInputSubmit);

            var sendLblGo = CreateRect("Label", sendGo.transform, Vector2.zero, Vector2.one, new Vector2(4f, 4f), new Vector2(-4f, -4f));
            CreateUiText(sendLblGo, "Enter", 15, FontStyle.Bold, TextAnchor.MiddleCenter, new Color(0.98f, 0.94f, 0.86f, 1f));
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

            for (int i = start; i < count; i++)
                CreateEntryCard(entries[i], isLast: i == count - 1);
        }

        private void CreateEntryCard(ChatEntryDto entry, bool isLast)
        {
            var cardGo = new GameObject("Entry_" + entry.MessageId);
            cardGo.layer = _contentRect.gameObject.layer;
            cardGo.transform.SetParent(_contentRect, false);
            cardGo.AddComponent<RectTransform>();

            VerticalLayoutGroup cardVlg = cardGo.AddComponent<VerticalLayoutGroup>();
            cardVlg.padding = new RectOffset(6, 6, 2, 4);
            cardVlg.spacing = 4f;
            cardVlg.childControlWidth = true;
            cardVlg.childControlHeight = true;
            cardVlg.childForceExpandWidth = true;
            cardVlg.childForceExpandHeight = false;

            // Header row: Captain Name (clickable) on left, Day · HH:MM · Region on right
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

            ChatChannel ch = (ChatChannel)entry.Channel;
            Color nameColor = ch == ChatChannel.System ? InkSystem : ch == ChatChannel.Crew ? InkCrew : InkTitle;

            var nameGo = new GameObject("SenderName");
            nameGo.layer = headerGo.layer;
            nameGo.transform.SetParent(headerGo.transform, false);
            nameGo.AddComponent<RectTransform>();
            LayoutElement nameLe = nameGo.AddComponent<LayoutElement>();
            nameLe.flexibleWidth = 1f;
            nameLe.minWidth = 80f;
            string senderLabel = string.IsNullOrEmpty(entry.SenderName) ? "Sailor" : entry.SenderName;
            if (ch == ChatChannel.Crew) senderLabel = "[Crew] " + senderLabel;
            else if (ch == ChatChannel.System) senderLabel = "⚓ " + senderLabel;
            Text nameText = CreateUiText(nameGo, senderLabel, 19, FontStyle.Bold, TextAnchor.MiddleLeft, nameColor);
            nameText.horizontalOverflow = HorizontalWrapMode.Wrap;
            nameText.raycastTarget = false;



            var metaGo = new GameObject("Meta");
            metaGo.layer = headerGo.layer;
            metaGo.transform.SetParent(headerGo.transform, false);
            metaGo.AddComponent<RectTransform>();
            LayoutElement metaLe = metaGo.AddComponent<LayoutElement>();
            metaLe.flexibleWidth = 0f;
            string metaStr = FormatEntryMeta(entry);
            CreateUiText(metaGo, metaStr, 14, FontStyle.Italic, TextAnchor.MiddleRight, InkMuted);

            // Body text
            var bodyGo = new GameObject("Body");
            bodyGo.layer = cardGo.layer;
            bodyGo.transform.SetParent(cardGo.transform, false);
            bodyGo.AddComponent<RectTransform>();
            Text bodyText = CreateUiText(bodyGo, entry.Text ?? "", 22, FontStyle.Normal, TextAnchor.UpperLeft, InkDark);
            bodyText.supportRichText = false;
            bodyText.horizontalOverflow = HorizontalWrapMode.Wrap;
            bodyText.verticalOverflow = VerticalWrapMode.Overflow;
            bodyText.lineSpacing = 1.12f;

            // Ornamental maritime divider between entries
            if (!isLast)
            {
                var divGo = new GameObject("Divider");
                divGo.layer = cardGo.layer;
                divGo.transform.SetParent(cardGo.transform, false);
                divGo.AddComponent<RectTransform>();
                Text divText = CreateUiText(divGo, "───  ❦  ───", 13, FontStyle.Normal, TextAnchor.MiddleCenter, InkDivider);
                divText.raycastTarget = false;
            }

            _entryPool.Add(cardGo);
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
                    Color c = active ? t.BaseColor : Color.Lerp(t.BaseColor, new Color(0.28f, 0.22f, 0.16f, 1f), 0.35f);
                    t.Background.color = c;
                }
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
                _composerBg.color = focused ? ComposerBgActive : ComposerBgIdle;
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
                    ? _composerBoxRect.rect.width - 24f
                    : (ScrollWidth - 168f - 24f);
                TextGenerationSettings settings = _inputText.GetGenerationSettings(new Vector2(boxInnerWidth, 0f));
                float prefH = _inputText.cachedTextGeneratorForLayout.GetPreferredHeight(current + " ", settings) /
                              Mathf.Max(0.01f, _inputText.pixelsPerUnit);
                targetH = Mathf.Clamp(prefH + 22f, MinComposerHeight, MaxComposerHeight);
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
                _composerBoxRect.offsetMax = new Vector2(-124f, topY);
            }
            if (_targetLabelRect != null)
            {
                _targetLabelRect.offsetMin = new Vector2(46f, topY + 4f);
                _targetLabelRect.offsetMax = new Vector2(-8f, topY + 26f);
            }
            if (_charCountRect != null)
            {
                _charCountRect.offsetMin = new Vector2(0f, topY + 4f);
                _charCountRect.offsetMax = new Vector2(-46f, topY + 26f);
            }
            if (_composerRuleRect != null)
            {
                _composerRuleRect.offsetMin = new Vector2(44f, topY + 30f);
                _composerRuleRect.offsetMax = new Vector2(-44f, topY + 32f);
            }
            if (_feedViewportRect != null)
            {
                _feedViewportRect.offsetMin = new Vector2(42f, topY + 38f);
            }
            if (_newMsgPillRect != null)
            {
                _newMsgPillRect.offsetMin = new Vector2(-125f, topY + 44f);
                _newMsgPillRect.offsetMax = new Vector2(125f, topY + 78f);
            }
            if (_sendButtonRect != null)
            {
                float btnCenter = ComposerBottomY + Mathf.Min(height, 100f) * 0.5f;
                _sendButtonRect.offsetMin = new Vector2(-112f, btnCenter - 28f);
                _sendButtonRect.offsetMax = new Vector2(-44f, btnCenter + 28f);
            }
            if (_stickToBottom)
                _pendingScrollBottomFrames = Math.Max(_pendingScrollBottomFrames, 1);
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
                _parchmentTex = GenerateParchmentTexture(512, 512);
                _parchmentSprite = Sprite.Create(_parchmentTex, new Rect(0, 0, _parchmentTex.width, _parchmentTex.height), new Vector2(0.5f, 0.5f));
                _parchmentSprite.hideFlags = HideFlags.HideAndDontSave;
            }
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
            for (int y = 0; y < h; y++)
            {
                float ny = (float)y / (h - 1);
                float edgeY = Mathf.Min(ny, 1f - ny);
                for (int x = 0; x < w; x++)
                {
                    float nx = (float)x / (w - 1);
                    float edgeX = Mathf.Min(nx, 1f - nx);

                    float n1 = Mathf.PerlinNoise(nx * 5.2f + 1.3f, ny * 5.2f + 2.7f);
                    float n2 = Mathf.PerlinNoise(nx * 19.0f + 7.1f, ny * 19.0f + 3.4f);
                    float n3 = Mathf.PerlinNoise(nx * 58.0f + 0.5f, ny * 58.0f + 9.2f);
                    float grain = (n1 * 0.55f + n2 * 0.30f + n3 * 0.15f) - 0.5f;

                    float dx = (nx - 0.5f) * 2f;
                    float dy = (ny - 0.5f) * 2f;
                    float radial = Mathf.Clamp01(dx * dx * 0.65f + dy * dy * 0.55f);
                    float edgeDarken = 1f - radial * 0.075f;

                    float minEdge = Mathf.Min(edgeX, edgeY);
                    if (minEdge < 0.008f)
                        edgeDarken *= 0.82f;
                    else if (minEdge > 0.022f && minEdge < 0.0255f)
                        edgeDarken *= 0.88f;

                    float r = Mathf.Clamp01((0.96f + grain * 0.046f) * edgeDarken);
                    float g = Mathf.Clamp01((0.91f + grain * 0.048f) * edgeDarken);
                    float b = Mathf.Clamp01((0.80f + grain * 0.052f) * edgeDarken);

                    pixels[y * w + x] = new Color32(
                        (byte)(r * 255f),
                        (byte)(g * 255f),
                        (byte)(b * 255f),
                        255);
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

        private static int ComputeEntriesHash(HeraldUiTab tab, IReadOnlyList<ChatEntryDto> entries)
        {
            unchecked
            {
                int h = (int)tab * 397;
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
