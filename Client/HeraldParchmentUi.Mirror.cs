using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SailwindHeraldChat.Core;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindHeraldChat.Client
{
    internal sealed partial class HeraldParchmentUi
    {
        private const string MirrorDisclosure = "Nearby players can read this page, including what you type";
        private static readonly HeraldViewRect MirrorCanvas = new HeraldViewRect(0, 0,
            HeraldViewDisplayList.CanvasSize, HeraldViewDisplayList.CanvasSize);
        private readonly List<HeraldViewCommand> _mirrorCommands = new List<HeraldViewCommand>(64);
        private readonly List<HeraldViewTextElement> _mirrorElements = new List<HeraldViewTextElement>(64);
        private readonly List<HeraldViewGlyph> _mirrorGlyphs = new List<HeraldViewGlyph>(64);
        private readonly List<HeraldViewTextRun> _mirrorRuns = new List<HeraldViewTextRun>(16);
        private readonly Vector3[] _mirrorCorners = new Vector3[4];
        private bool _mirrorDisclosure;
        private bool _mirrorCaptured;
        private byte[] _mirrorPayload;
        private string _mirrorBaseFooter;
        private Text _mirrorDisclosureText;

        // C owns the exact reader/authority lease. There is deliberately no
        // capture while that lease has not enabled the visible disclosure.
        internal void SetMirrorDisclosure(bool enabled)
        {
            if (_mirrorDisclosure == enabled) return;
            _mirrorDisclosure = enabled;
            ClearMirrorCapture();
            ApplyMirrorFooter();
            _renderDirty = true;
        }

        // Immutable by convention: C sends the bytes, never mutates them.
        // No rescan, serialization or render call on ordinary polls.
        internal bool TryCaptureVisiblePage(out byte[] payload)
        {
            payload = null;
            if (!_mirrorDisclosure || !_visible || _canvasRoot == null ||
                !_canvasRoot.activeInHierarchy || _mirrorRendering) return false;
            if (PageTexture == null)
            {
                // A lost native backing RT means no currently visible reader
                // frame. Re-render/retry, but never export cached private bytes
                // from the previous texture or postpone an already pending retry.
                if (_mirrorPayload != null || _mirrorCaptured || _mirrorCandidate != null)
                    InvalidateMirrorRender();
                return false;
            }
            payload = _mirrorPayload;
            return payload != null;
        }

        private void ClearMirrorCapture()
        {
            _mirrorPayload = null;
            _mirrorCaptured = false;
            _mirrorCandidate = null;
            _mirrorRendering = false;
            _mirrorDisclosureVisible = false;
            _mirrorWitnesses.Clear();
            _nextMirrorRetryAt = 0f;
            _mirrorCommands.Clear();
            _mirrorElements.Clear();
            _mirrorGlyphs.Clear();
            _mirrorRuns.Clear();
        }

        private void SetMirrorFooter(string footer)
        {
            _mirrorBaseFooter = footer ?? "";
            ApplyMirrorFooter();
        }

        private void ApplyMirrorFooter()
        {
            if (_footerHintText == null) return;
            SetTextIfChanged(_footerHintText, ref _cachedFooter, _mirrorBaseFooter ?? "");
            var rect = _footerHintText.rectTransform;
            rect.offsetMin = new Vector2(rect.offsetMin.x, _mirrorDisclosure ? 12f : 22f);
            rect.offsetMax = new Vector2(rect.offsetMax.x, _mirrorDisclosure ? 25f : 44f);
            _footerHintText.fontSize = _mirrorDisclosure ? 12 : 13;
            if (_mirrorDisclosureText != null)
                _mirrorDisclosureText.gameObject.SetActive(_mirrorDisclosure);
        }

        private struct MirrorWitness
        {
            public Transform Node, Parent;
            public int Children, Sibling;
            public bool Active, GraphicActive, Cull, MaskActive;
            public RectTransform Rect;
            public Rect Layout;
            public Matrix4x4 Matrix;
            public Graphic Graphic;
            public RectMask2D Mask;
            public Color Tint;
            public Text Text;
            public string Source;
            public Sprite Sprite;
            public Font Font;
            public int FontSize;
            public FontStyle Style;
            public TextAnchor Anchor;
            public bool Rich;
            public float Spacing;
            public HorizontalWrapMode Horizontal;
            public VerticalWrapMode Vertical;
            public TextGenerationSettings Settings;
        }

        // Unity's installed TextGenerator records the string/settings used
        // for its cached mesh. A same-length label mutation cannot be inferred
        // from glyph counts or bounds. On an unsupported engine fail closed.
        private static readonly FieldInfo GeneratorSource = AccessTools.Field(typeof(TextGenerator), "m_LastString");
        private static readonly FieldInfo GeneratorSettings = AccessTools.Field(typeof(TextGenerator), "m_LastSettings");
        // PopulateAlways stores the source/settings *before* native
        // Populate_Internal reports its result. LastValid must indicate success
        // too. Ref readers avoid boxing status on each stable focused frame.
        private static readonly AccessTools.FieldRef<TextGenerator, bool> GeneratorGenerated = TryGeneratorField<bool>("m_HasGenerated");
        // The installed Unity TextGenerationError is internal, int-backed;
        // Harmony supports a field ref of an enum's exact underlying type.
        private static readonly AccessTools.FieldRef<TextGenerator, int> GeneratorLastValid =
            TryGeneratorField<int>("m_LastValid");
        private readonly List<MirrorWitness> _mirrorWitnesses = new List<MirrorWitness>(128);
        private byte[] _mirrorCandidate;
        private bool _mirrorRendering, _mirrorDisclosureVisible;
        private float _nextMirrorRetryAt;

        private bool MirrorRetryDue => _mirrorDisclosure && !_mirrorCaptured && Time.unscaledTime >= _nextMirrorRetryAt;

        private void PrepareMirrorRender(bool layoutDirty)
        {
            if (!_mirrorDisclosure || !_visible || (!_mirrorCaptured && Time.unscaledTime < _nextMirrorRetryAt)) return;
            _mirrorRendering = true;
            _mirrorCandidate = null;
            // Do not republish a previous view while its page is being rendered.
            try
            {
                if (_mirrorCaptured && !layoutDirty && MirrorWitnessesMatch())
                {
                    _mirrorCandidate = _mirrorPayload; // no allocation on unchanged caret frames
                    return;
                }
                _mirrorCaptured = false;
                _mirrorCommands.Clear();
                _mirrorWitnesses.Clear();
                _mirrorDisclosureVisible = false;
                if (_scrollContainer == null || _pageCamera == null || _mirrorDisclosureText == null ||
                    !_mirrorDisclosureText.isActiveAndEnabled ||
                    !CaptureMirrorTree(_scrollContainer, MirrorCanvas, default(HeraldViewRect), false) ||
                    !_mirrorDisclosureVisible || !HeraldViewDisplayList.TryEncode(_mirrorCommands, out _mirrorCandidate))
                    return;
                // Capture and exact generator witness must agree *before*
                // Camera.Render; callbacks after this point cannot substitute
                // equally long private text under the previous glyph geometry.
                if (!MirrorWitnessesMatch()) _mirrorCandidate = null;
            }
            catch (Exception)
            {
                _mirrorCandidate = null; // optional capture never breaks local reading
            }
            finally
            {
                _mirrorCommands.Clear();
                _mirrorElements.Clear();
                _mirrorGlyphs.Clear();
                _mirrorRuns.Clear();
            }
        }

        private void CompleteMirrorRender()
        {
            if (!_mirrorRendering) return;
            try
            {
                if (!_mirrorDisclosure || !_visible || _mirrorCandidate == null || !MirrorWitnessesMatch())
                { InvalidateMirrorRender(); return; }
                if (!SameBytes(_mirrorPayload, _mirrorCandidate)) _mirrorPayload = _mirrorCandidate;
                _mirrorCaptured = true;
                _nextMirrorRetryAt = 0f;
            }
            catch (Exception) { InvalidateMirrorRender(); }
            finally { _mirrorRendering = false; _mirrorCandidate = null; }
        }

        private void InvalidateMirrorRender()
        {
            ClearMirrorCapture();
            // Failed/stale generator or live callback can recover on a later
            // actual render. Bound retries during focused caret animation.
            _nextMirrorRetryAt = Time.unscaledTime + 0.25f;
        }

        private void RememberMirrorNode(Transform node, bool active)
        {
            var witness = new MirrorWitness {
                Node = node, Parent = node.parent, Children = node.childCount,
                Sibling = node.GetSiblingIndex(), Active = active,
                Matrix = node.localToWorldMatrix, Rect = node as RectTransform
            };
            if (witness.Rect != null) witness.Layout = witness.Rect.rect;
            if (active)
            {
                witness.Mask = node.GetComponent<RectMask2D>();
                witness.MaskActive = witness.Mask != null && witness.Mask.isActiveAndEnabled;
                witness.Graphic = node.GetComponent<Graphic>();
                if (witness.Graphic != null)
                {
                    witness.GraphicActive = witness.Graphic.isActiveAndEnabled;
                    witness.Cull = witness.Graphic.canvasRenderer.cull;
                    witness.Tint = witness.Graphic.color * witness.Graphic.canvasRenderer.GetColor();
                    // Only live nonculled labels: no hidden raw history/draft.
                    if (witness.GraphicActive && !witness.Cull && witness.Tint.a > .01f)
                    {
                        if (witness.Graphic is Text text)
                        {
                            witness.Text = text; witness.Source = text.text; witness.Font = text.font;
                            witness.FontSize = text.fontSize; witness.Style = text.fontStyle; witness.Anchor = text.alignment;
                            witness.Rich = text.supportRichText; witness.Spacing = text.lineSpacing;
                            witness.Horizontal = text.horizontalOverflow; witness.Vertical = text.verticalOverflow;
                            witness.Settings = text.GetGenerationSettings(text.rectTransform.rect.size);
                        }
                        else if (witness.Graphic is Image image) witness.Sprite = image.sprite;
                    }
                }
            }
            _mirrorWitnesses.Add(witness);
        }

        private bool MirrorWitnessesMatch()
        {
            if (_mirrorWitnesses.Count == 0) return false;
            foreach (MirrorWitness w in _mirrorWitnesses)
            {
                if (w.Node == null || w.Node.parent != w.Parent || w.Node.childCount != w.Children ||
                    w.Node.GetSiblingIndex() != w.Sibling || w.Node.gameObject.activeInHierarchy != w.Active ||
                    !w.Node.localToWorldMatrix.Equals(w.Matrix) || (w.Rect != null && !w.Rect.rect.Equals(w.Layout))) return false;
                if (!w.Active) continue;
                if (!ReferenceEquals(w.Node.GetComponent<RectMask2D>(), w.Mask) ||
                    (w.Mask != null && w.Mask.isActiveAndEnabled != w.MaskActive) ||
                    !ReferenceEquals(w.Node.GetComponent<Graphic>(), w.Graphic)) return false;
                if (w.Graphic == null) continue;
                if (w.Graphic.isActiveAndEnabled != w.GraphicActive || w.Graphic.canvasRenderer.cull != w.Cull ||
                    !(w.Graphic.color * w.Graphic.canvasRenderer.GetColor()).Equals(w.Tint)) return false;
                if (w.Text != null)
                {
                    if (!HeraldViewTextFragments.SameSource(w.Source, w.Text.text) || w.Text.font != w.Font ||
                        w.Text.fontSize != w.FontSize || w.Text.fontStyle != w.Style || w.Text.alignment != w.Anchor ||
                        w.Text.supportRichText != w.Rich || !w.Text.lineSpacing.Equals(w.Spacing) ||
                        w.Text.horizontalOverflow != w.Horizontal || w.Text.verticalOverflow != w.Vertical ||
                        !w.Settings.Equals(w.Text.GetGenerationSettings(w.Text.rectTransform.rect.size))) return false;
                    // If a nonempty label's generator was invalid/ambiguous,
                    // nothing from it was sent. When it had a valid captured
                    // source, it must still be exactly that same string.
                    if (!string.IsNullOrEmpty(w.Source) &&
                        !HeraldViewTextFragments.HasGeneratedSource(w.Source, GeneratorSource?.GetValue(w.Text.cachedTextGenerator) as string,
                            GeneratorSucceeded(w.Text.cachedTextGenerator)))
                        return false;
                }
                else if (w.GraphicActive && !w.Cull && w.Tint.a > .01f && w.Graphic is Image image && image.sprite != w.Sprite)
                    return false;
            }
            return true;
        }

        private static AccessTools.FieldRef<TextGenerator, T> TryGeneratorField<T>(string name)
        {
            try { return AccessTools.FieldRefAccess<TextGenerator, T>(name); }
            catch (Exception) { return null; } // unsupported Unity/Harmony, fail closed
        }

        private static bool GeneratorSucceeded(TextGenerator generator)
            => generator != null && GeneratorGenerated != null && GeneratorLastValid != null &&
                GeneratorGenerated(generator) && GeneratorLastValid(generator) == 0; // TextGenerationError.None

        private static bool GeneratorMatchesSource(Text text, TextGenerator generator, string source)
            => GeneratorSource != null && GeneratorSettings != null &&
                HeraldViewTextFragments.HasGeneratedSource(source, GeneratorSource.GetValue(generator) as string,
                    GeneratorSucceeded(generator)) &&
                GeneratorSettings.GetValue(generator) is TextGenerationSettings settings &&
                settings.Equals(text.GetGenerationSettings(text.rectTransform.rect.size));

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private bool CaptureMirrorTree(Transform node, HeraldViewRect clip, HeraldViewRect occluder, bool feed)
        {
            if (node == null) return true;
            bool active = node.gameObject.activeInHierarchy;
            RememberMirrorNode(node, active);
            if (!active || !clip.HasArea) return true;
            if (node == _feedViewportRect)
            {
                feed = true;
                // The floating opaque new-message pill overlays part of the
                // scrolling feed. Omit glyphs underneath its bounding rect,
                // conservatively including the rounded corners.
                if (_newMsgPillGo != null && _newMsgPillGo.activeInHierarchy)
                    occluder = MirrorRect(_newMsgPillRect, false);
            }
            var mask = node.GetComponent<RectMask2D>();
            if (mask != null && mask.isActiveAndEnabled)
                clip = clip.Intersect(MirrorRect(mask.rectTransform, true));
            if (!clip.HasArea) return true;
            // Feed cards are layout-bounded. Do not visit their text/children
            // when the complete group is outside the actual viewport.
            if (node.parent == _contentRect && node is RectTransform card && !MirrorRect(card, false).Intersect(clip).HasArea)
                return true;
            // Only the two visual primitives used by this exact UI tree,
            // never Selectable/InputField/EventSystem/caret canvas renderer.
            var graphic = node.GetComponent<Graphic>();
            if (graphic != null && graphic.isActiveAndEnabled && !graphic.canvasRenderer.cull)
            {
                var tint = graphic.color * graphic.canvasRenderer.GetColor();
                if (tint.a > 0.01f)
                {
                    uint rgba = PackTint(tint);
                    if (graphic is Text text)
                    {
                        HeraldViewRect textClip = text == _inputText
                            ? clip.Intersect(MirrorRect(text.rectTransform, true)) : clip;
                        if (!CaptureMirrorText(text, textClip, feed ? occluder : default(HeraldViewRect), rgba))
                            return false;
                    }
                    else if (graphic is Image image && TryMirrorRole(image.sprite, out HeraldViewRole role))
                    {
                        HeraldViewRect rect = MirrorRect(image.rectTransform, false);
                        HeraldViewRect clipped = rect.Intersect(clip);
                        if (role == HeraldViewRole.Flat) rect = clipped; // uniform ink needs no hidden source geometry
                        if (clipped.HasArea && !AddMirrorCommand(new HeraldViewCommand(role, rect, clipped, rgba)))
                            return false;
                    }
                }
            }
            // Stable sibling order is UGUI draw order in this single canvas.
            for (int i = 0; i < node.childCount; i++)
                if (!CaptureMirrorTree(node.GetChild(i), clip, occluder, feed)) return false;
            return true;
        }

        private bool AddMirrorCommand(HeraldViewCommand command)
        {
            if (_mirrorCommands.Count >= HeraldViewDisplayList.MaxCommands) return false;
            _mirrorCommands.Add(command);
            return true;
        }

        private bool CaptureMirrorText(Text text, HeraldViewRect clip, HeraldViewRect occluder, uint tint)
        {
            // Text.text is the actual generated label, not model history or
            // InputField.text. Rich text would invalidate glyph/source mapping.
            string source = text.text;
            if (string.IsNullOrEmpty(source) || !clip.HasArea || text.supportRichText ||
                text.font == null || (text.font != _font && text.font != _displayFont) ||
                text.resizeTextForBestFit || text.fontSize < 11 || text.fontSize > 34) return true;
            var generator = text.cachedTextGenerator;
            if (!GeneratorMatchesSource(text, generator, source)) return true;
            int count = generator.characterCountVisible;
            var chars = generator.characters;
            var lines = generator.lines;
            var verts = generator.verts;
            if (count < 1 || chars.Count < count || chars.Count > count + 1 ||
                verts.Count < count * 4 || verts.Count > (count + 1) * 4 ||
                lines.Count == 0 || !HeraldViewTextFragments.TryMap(source, count, _mirrorElements))
                return true; // ambiguous source indexing cannot export any of this label
            for (int i = 0; i < lines.Count; i++)
                if (lines[i].startCharIdx < 0 || lines[i].startCharIdx > count ||
                    (i > 0 && lines[i].startCharIdx <= lines[i - 1].startCharIdx)) return true;
            if (lines[0].startCharIdx != 0) return true;
            // Match Unity Text.OnPopulateMesh: vertices / pixelsPerUnit plus
            // PixelAdjustPoint rounding, then transform to page camera viewport.
            float scale = 1f / text.pixelsPerUnit;
            if (float.IsNaN(scale) || float.IsInfinity(scale) || scale <= 0f) return true;
            Vector2 first = (Vector2)verts[0].position * scale;
            Vector2 rounding = text.PixelAdjustPoint(first) - first;
            Vector2 origin = MirrorPoint(text.rectTransform.TransformPoint(rounding));
            Vector2 xAxis = MirrorPoint(text.rectTransform.TransformPoint(rounding + Vector2.right * scale)) - origin;
            Vector2 yAxis = MirrorPoint(text.rectTransform.TransformPoint(rounding + Vector2.up * scale)) - origin;
            // The owned page has axis-aligned children. Unknown rotated
            // graphics cannot be represented by this bounded schema.
            if (Mathf.Abs(xAxis.y) > 0.001f || Mathf.Abs(yAxis.x) > 0.001f || xAxis.x <= 0f || yAxis.y >= 0f)
                return true;

            byte font = (byte)(text.font == _displayFont && _displayFont != null ? 1 : 0);
            _mirrorGlyphs.Clear();
            int line = 0;
            for (int glyph = 0; glyph < count; glyph++)
            {
                while (line + 1 < lines.Count && lines[line + 1].startCharIdx <= glyph) line++;
                _mirrorGlyphs.Add(new HeraldViewGlyph(line, MirrorGlyphRect(verts, glyph, origin, xAxis.x, yAxis.y)));
            }
            if (!HeraldViewTextFragments.TrySelectRuns(source, _mirrorElements, _mirrorGlyphs, clip, occluder, _mirrorRuns))
                return true;
            foreach (HeraldViewTextRun run in _mirrorRuns)
            {
                if (text == _mirrorDisclosureText && run.SourceStart == 0 && run.SourceLength >= MirrorDisclosure.Length &&
                    source.StartsWith(MirrorDisclosure, StringComparison.Ordinal)) _mirrorDisclosureVisible = true;
                if (!EmitMirrorRun(source, run.SourceStart, run.SourceStart + run.SourceLength,
                    run.FirstGlyph, run.LastGlyph, lines[run.Line], chars, origin, xAxis.x, yAxis.y, run.Ink, clip,
                    tint, font, (byte)text.fontSize, (byte)text.fontStyle)) return false;
            }
            return true;
        }

        private bool EmitMirrorRun(string source, int start, int end, int firstGlyph, int lastGlyph,
            UILineInfo line, IList<UICharInfo> chars, Vector2 origin, float sx, float sy,
            HeraldViewRect ink, HeraldViewRect clip, uint tint, byte font, byte size, byte style)
        {
            float x = origin.x + chars[firstGlyph].cursorPos.x * sx;
            float right = origin.x + (chars[lastGlyph].cursorPos.x + chars[lastGlyph].charWidth) * sx;
            float y = origin.y + line.topY * sy;
            float bottom = y - line.height * sy;
            // Preserve the original line origin and width from Unity's layout.
            // A glyph with bearing outside the advance still lies in its
            // proved visible ink rectangle; do not extend beyond page clip.
            HeraldViewRect rect = RectOut(Mathf.Min(x, ink.X), Mathf.Min(y, ink.Y),
                Mathf.Max(right, ink.Right), Mathf.Max(bottom, ink.Bottom));
            HeraldViewRect clipped = rect.Intersect(clip);
            if (!clipped.HasArea) return true;
            return AddMirrorCommand(new HeraldViewCommand(HeraldViewRole.Text, rect, clipped, tint,
                font, size, style, 0, source.Substring(start, end - start)));
        }

        private static HeraldViewRect MirrorGlyphRect(IList<UIVertex> verts, int glyph, Vector2 origin, float sx, float sy)
        {
            float left = float.MaxValue, top = float.MaxValue, right = float.MinValue, bottom = float.MinValue;
            for (int k = glyph * 4; k < glyph * 4 + 4; k++)
            {
                Vector3 p = verts[k].position;
                float x = origin.x + p.x * sx, y = origin.y + p.y * sy;
                left = Mathf.Min(left, x); right = Mathf.Max(right, x);
                top = Mathf.Min(top, y); bottom = Mathf.Max(bottom, y);
            }
            if (right <= left || bottom <= top) return default(HeraldViewRect);
            return RectOut(left, top, right, bottom);
        }

        private Vector2 MirrorPoint(Vector3 world)
        {
            Vector3 p = _pageCamera.WorldToViewportPoint(world);
            return new Vector2(p.x * HeraldViewDisplayList.CanvasSize, (1f - p.y) * HeraldViewDisplayList.CanvasSize);
        }

        private HeraldViewRect MirrorRect(RectTransform rect, bool inward)
        {
            if (rect == null) return default(HeraldViewRect);
            rect.GetWorldCorners(_mirrorCorners);
            Vector2 a = MirrorPoint(_mirrorCorners[0]), b = MirrorPoint(_mirrorCorners[2]);
            float left = Mathf.Min(a.x,b.x), top = Mathf.Min(a.y,b.y), right = Mathf.Max(a.x,b.x), bottom = Mathf.Max(a.y,b.y);
            return inward ? RectIn(left, top, right, bottom) : RectOut(left, top, right, bottom);
        }

        private static HeraldViewRect RectOut(float x, float y, float right, float bottom)
        {
            int left = Mathf.FloorToInt(x), top = Mathf.FloorToInt(y);
            return new HeraldViewRect(left, top, Mathf.CeilToInt(right) - left, Mathf.CeilToInt(bottom) - top);
        }

        private static HeraldViewRect RectIn(float x, float y, float right, float bottom)
        {
            int left = Mathf.CeilToInt(x), top = Mathf.CeilToInt(y);
            return new HeraldViewRect(left, top, Mathf.FloorToInt(right) - left, Mathf.FloorToInt(bottom) - top);
        }

        private static uint PackTint(Color color)
        {
            Color32 c = color;
            return (uint)c.r | ((uint)c.g << 8) | ((uint)c.b << 16) | ((uint)c.a << 24);
        }

        private bool TryMirrorRole(Sprite sprite, out HeraldViewRole role)
        {
            role = 0;
            if (sprite == null) return false;
            if (sprite == _whiteSprite) role = HeraldViewRole.Flat;
            else if (sprite == _parchmentSprite) role = HeraldViewRole.Parchment;
            else if (sprite == _waxSealSprite) role = HeraldViewRole.WaxSeal;
            else if (sprite == _circleSprite) role = HeraldViewRole.Circle;
            else if (sprite == _pillSprite) role = HeraldViewRole.Pill;
            else if (sprite == _tabActiveSprite) role = HeraldViewRole.TabActive;
            else if (sprite == _tabInactiveSprite) role = HeraldViewRole.TabInactive;
            else if (sprite == _composerIdleSprite) role = HeraldViewRole.ComposerIdle;
            else if (sprite == _composerActiveSprite) role = HeraldViewRole.ComposerActive;
            else if (sprite == _systemBannerSprite) role = HeraldViewRole.SystemBanner;
            return role != 0;
        }

        // Passive renderer borrows only assets, not any local controls or tree.
        internal void EnsureMirrorAssets() => EnsureFontAndSprites();
        internal Font MirrorFont(byte font) => font == 1 ? (_displayFont ?? _font) : _font;
        internal Sprite MirrorSprite(HeraldViewRole role)
        {
            switch (role)
            {
                case HeraldViewRole.Flat: return _whiteSprite;
                case HeraldViewRole.Parchment: return _parchmentSprite;
                case HeraldViewRole.WaxSeal: return _waxSealSprite;
                case HeraldViewRole.Circle: return _circleSprite;
                case HeraldViewRole.Pill: return _pillSprite;
                case HeraldViewRole.TabActive: return _tabActiveSprite;
                case HeraldViewRole.TabInactive: return _tabInactiveSprite;
                case HeraldViewRole.ComposerIdle: return _composerIdleSprite;
                case HeraldViewRole.ComposerActive: return _composerActiveSprite;
                case HeraldViewRole.SystemBanner: return _systemBannerSprite;
                default: return null;
            }
        }
    }
}
