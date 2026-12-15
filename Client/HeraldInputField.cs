using System;
using SailwindHeraldChat.Core;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SailwindHeraldChat.Client
{
    /// <summary>
    /// Unity 2019.1 InputField subclass tailored for Herald parchment composing:
    /// - Enter submits without inserting a newline.
    /// - Shift+Enter inserts a newline (bounded to prevent vertical flooding).
    /// - Tab / Shift+Tab cycles Herald parchment tabs without inserting '\t' or moving UI focus.
    /// - Escape exits composing WITHOUT reverting the typed draft back to m_OriginalText.
    /// - FocusAtEnd defers activation until EventSystem.currentInputModule is ready (avoiding
    ///   1st-frame NRE) and moves the caret to the end AFTER Unity's OnFocus()->SelectAll().
    /// - Enforces newline limit on Ctrl+V pastes as well as Shift+Enter.
    /// </summary>
    internal sealed class HeraldInputField : InputField
    {
        public const int MaxNewlines = 4;

        private readonly Event _evt = new Event();
        private readonly Event _newlineSynthEvt = new Event { type = EventType.KeyDown, keyCode = KeyCode.None, character = '\n' };
        private int _activatedFrame = -1;
        private int _newlineConsumedFrame = -1;
        private int _tabConsumedFrame = -1;
        private bool _suppressNotify;
        private bool _pendingFocusAtEnd;
        private bool _moveCaretToEndOnFocus;
        private bool _wasFocused;
        private readonly HeraldImeGuard _ime = new HeraldImeGuard();

        public Func<Vector2?> ResolveCompositionAnchor;
        public bool IsEditing => isFocused || _pendingFocusAtEnd;
        public bool CompositionOwnsControls
        {
            get
            {
                SampleIme();
                return _ime.IsCompositionBoundary(Time.frameCount);
            }
        }

        private void SampleIme()
        {
            if (isFocused)
                _ime.Observe(Time.frameCount, !string.IsNullOrEmpty(Input.compositionString),
                    Input.GetKey(KeyCode.Return) || Input.GetKey(KeyCode.KeypadEnter));
        }

        public event Action SubmitPressed;
        public event Action EscapePressed;
        public event Action<bool> TabPressed;
        public event Action<string> DraftChanged;
        public event Action<bool> FocusChanged;

        protected override void Awake()
        {
            base.Awake();
            lineType = LineType.MultiLineNewline;
            navigation = new Navigation { mode = Navigation.Mode.None };
            onValidateInput = ValidateTypedOrPastedChar;
            onValueChanged.AddListener(HandleValueChanged);
        }

        protected override void OnDestroy()
        {
            onValueChanged.RemoveListener(HandleValueChanged);
            if (onValidateInput == ValidateTypedOrPastedChar)
                onValidateInput = null;
            base.OnDestroy();
        }

        protected override void LateUpdate()
        {
            if (_pendingFocusAtEnd && IsEventSystemReadyForActivation())
            {
                _pendingFocusAtEnd = false;
                _activatedFrame = Time.frameCount;
                _newlineConsumedFrame = Time.frameCount;
                EventSystem.current.SetSelectedGameObject(gameObject);
                ActivateInputField();
            }

            base.LateUpdate();

            SampleIme();
            if (isFocused && ResolveCompositionAnchor?.Invoke() is Vector2 candidateAnchor)
                Input.compositionCursorPos = candidateAnchor;

            bool nowFocused = isFocused;
            if (nowFocused && _moveCaretToEndOnFocus)
            {
                _moveCaretToEndOnFocus = false;
                MoveTextEnd(shift: false);
                ForceLabelUpdate();
            }

            if (nowFocused != _wasFocused)
            {
                _wasFocused = nowFocused;
                if (nowFocused)
                    _activatedFrame = Time.frameCount;
                FocusChanged?.Invoke(nowFocused);
            }
        }

        public void FocusAtEnd(bool deferToLateUpdate = false)
        {
            _activatedFrame = Time.frameCount;
            _newlineConsumedFrame = Time.frameCount;
            _moveCaretToEndOnFocus = true;

            if (deferToLateUpdate || !IsEventSystemReadyForActivation())
            {
                _pendingFocusAtEnd = true;
                return;
            }

            _pendingFocusAtEnd = false;
            EventSystem.current.SetSelectedGameObject(gameObject);
            ActivateInputField();

            if (isFocused)
            {
                _moveCaretToEndOnFocus = false;
                MoveTextEnd(shift: false);
                ForceLabelUpdate();
            }
        }

        public void BlurPreservingDraft()
        {
            _pendingFocusAtEnd = false;
            _moveCaretToEndOnFocus = false;
            _ime.Reset();
            string preserved = text ?? "";
            if (isFocused)
                DeactivateInputField();
            if (text != preserved)
                SetTextWithoutNotify(preserved);
            if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject == gameObject)
                EventSystem.current.SetSelectedGameObject(null);
            if (_wasFocused)
            {
                _wasFocused = false;
                FocusChanged?.Invoke(false);
            }
        }

        public void SetTextSilently(string value)
        {
            string safe = value ?? "";
            if (string.Equals(text, safe, StringComparison.Ordinal))
                return;
            _suppressNotify = true;
            try
            {
                text = safe;
                int end = safe.Length;
                caretPosition = end;
                selectionAnchorPosition = end;
                selectionFocusPosition = end;
                ForceLabelUpdate();
            }
            finally
            {
                _suppressNotify = false;
            }
        }

        public override void OnUpdateSelected(BaseEventData eventData)
        {
            if (!isFocused)
                return;

            SampleIme();
            bool changed = false;
            while (Event.PopEvent(_evt))
            {
                if (_evt.rawType == EventType.KeyDown)
                {
                    KeyCode kc = _evt.keyCode;
                    char ch = _evt.character;
                    bool shift = (_evt.modifiers & EventModifiers.Shift) != 0 ||
                                 Input.GetKey(KeyCode.LeftShift) ||
                                 Input.GetKey(KeyCode.RightShift);

                    if (kc == KeyCode.Escape)
                    {
                        if (CompositionOwnsControls) continue;
                        BlurPreservingDraft();
                        EscapePressed?.Invoke();
                        eventData.Use();
                        return;
                    }

                    if (kc == KeyCode.Tab || ch == '\t')
                    {
                        if (CompositionOwnsControls) continue;
                        if (kc == KeyCode.Tab && _tabConsumedFrame != Time.frameCount)
                        {
                            _tabConsumedFrame = Time.frameCount;
                            TabPressed?.Invoke(shift);
                        }
                        continue;
                    }

                    if (kc == KeyCode.Return || kc == KeyCode.KeypadEnter)
                    {
                        if (_ime.BlocksSubmit(Time.frameCount))
                        {
                            // A backend may attach the committed Unicode character to the
                            // candidate's Enter event. Insert it without forwarding Enter.
                            if (ch != '\0' && !char.IsControl(ch))
                            {
                                _evt.keyCode = KeyCode.None;
                                KeyPressed(_evt);
                                changed = true;
                            }
                            continue;
                        }
                        if (_activatedFrame == Time.frameCount)
                        {
                            _newlineConsumedFrame = Time.frameCount;
                            continue;
                        }
                        if (shift)
                        {
                            if (_newlineConsumedFrame != Time.frameCount && CountNewlines(text) < MaxNewlines)
                            {
                                _newlineConsumedFrame = Time.frameCount;
                                KeyPressed(_newlineSynthEvt);
                                changed = true;
                            }
                            continue;
                        }

                        _newlineConsumedFrame = Time.frameCount;
                        SubmitPressed?.Invoke();
                        eventData.Use();
                        return;
                    }

                    if (kc == KeyCode.None && (ch == '\r' || ch == '\n'))
                    {
                        if (_ime.BlocksSubmit(Time.frameCount)) continue;
                        if (_newlineConsumedFrame == Time.frameCount || _activatedFrame == Time.frameCount)
                            continue;

                        if (shift)
                        {
                            if (CountNewlines(text) < MaxNewlines)
                            {
                                _newlineConsumedFrame = Time.frameCount;
                                KeyPressed(_newlineSynthEvt);
                                changed = true;
                            }
                            continue;
                        }

                        _newlineConsumedFrame = Time.frameCount;
                        SubmitPressed?.Invoke();
                        eventData.Use();
                        return;
                    }

                    if (CompositionOwnsControls && ch == '\0' &&
                        (kc == KeyCode.Backspace || kc == KeyCode.Delete || kc == KeyCode.LeftArrow ||
                        kc == KeyCode.RightArrow || kc == KeyCode.UpArrow || kc == KeyCode.DownArrow ||
                        kc == KeyCode.Home || kc == KeyCode.End))
                        continue;

                    if ((kc == KeyCode.Backspace || kc == KeyCode.Delete) &&
                        !CompositionOwnsControls &&
                        (_evt.modifiers & (EventModifiers.Control | EventModifiers.Command | EventModifiers.Alt | EventModifiers.Shift)) == 0)
                    {
                        text = HeraldPageInteraction.DeleteTextElement(text, selectionAnchorPosition,
                            selectionFocusPosition, kc == KeyCode.Delete, out int caret);
                        selectionAnchorPosition = selectionFocusPosition = caret;
                        changed = true;
                        continue;
                    }

                    // Forward native Unicode Event.character and cursor/editing keys to Unity.
                    changed = true;
                    EditState state = KeyPressed(_evt);
                    if (state == EditState.Finish)
                    {
                        BlurPreservingDraft();
                        break;
                    }
                }
                else if (_evt.type == EventType.ValidateCommand || _evt.type == EventType.ExecuteCommand)
                {
                    if (string.Equals(_evt.commandName, "SelectAll", StringComparison.Ordinal))
                    {
                        SelectAll();
                        changed = true;
                    }
                }
            }

            if (changed)
                UpdateLabel();

            eventData.Use();
        }

        private static bool IsEventSystemReadyForActivation()
            => EventSystem.current != null &&
               EventSystem.current.currentInputModule != null &&
               EventSystem.current.currentInputModule.input != null;

        private static char ValidateTypedOrPastedChar(string currentText, int charIndex, char addedChar)
        {
            _ = charIndex;
            if (addedChar == '\t')
                return ' ';
            if (addedChar == '\r')
                return '\0';
            if (addedChar == '\n')
                return CountNewlines(currentText) < MaxNewlines ? '\n' : ' ';
            if (char.IsControl(addedChar))
                return '\0';
            return addedChar;
        }

        private void HandleValueChanged(string value)
        {
            if (_suppressNotify)
                return;
            DraftChanged?.Invoke(value ?? "");
        }

        private static int CountNewlines(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            int count = 0;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\n') count++;
            }
            return count;
        }
    }
}
