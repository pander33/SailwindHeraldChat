using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SailwindHeraldChat.Core;
using SailwindHeraldChat.ModBridge;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailwindHeraldChat.Client
{
    /// <summary>
    /// Shared dynamic OS font, text material, and wax-seal badge material manager for Herald 3D scrolls.
    /// Carefully tracks font ownership so Unity's built-in Arial.ttf is never destroyed.
    /// </summary>
    internal static class HeraldScrollAssets
    {
        private static readonly FieldInfo FPage = AccessTools.Field(typeof(ShipItemScroll), "page");
        private static readonly FieldInfo FArrowUp = AccessTools.Field(typeof(ShipItemScroll), "arrowUp");
        private static readonly FieldInfo FArrowDown = AccessTools.Field(typeof(ShipItemScroll), "arrowDown");
        private static readonly FieldInfo FFilter = AccessTools.Field(typeof(ShipItemScroll), "filter");
        private static readonly FieldInfo FOpenMesh = AccessTools.Field(typeof(ShipItemScroll), "openMesh");
        private static readonly FieldInfo FClosedMesh = AccessTools.Field(typeof(ShipItemScroll), "closedMesh");
        private static readonly FieldInfo FCurrentPage = AccessTools.Field(typeof(ShipItemScroll), "currentPage");
        private static readonly FieldInfo FPageCount = AccessTools.Field(typeof(ShipItemScroll), "pageCount");
        private static readonly MethodInfo MUpdateArrows = AccessTools.Method(typeof(ShipItemScroll), "UpdateArrows");

        private static Font _font;
        private static bool _ownsFont;
        private static Material _textMaterial;
        private static Material _badgeMaterial;
        private static bool _textureHooked;

        public static bool TryGetScrollParts(
            ShipItemScroll scroll,
            out Renderer pageRenderer,
            out GameObject arrowUp,
            out GameObject arrowDown,
            out MeshFilter filter,
            out Mesh openMesh,
            out Mesh closedMesh)
        {
            pageRenderer = null;
            arrowUp = null;
            arrowDown = null;
            filter = null;
            openMesh = null;
            closedMesh = null;
            if (scroll == null) return false;

            try
            {
                if (FPage != null) pageRenderer = FPage.GetValue(scroll) as Renderer;
                if (FArrowUp != null) arrowUp = FArrowUp.GetValue(scroll) as GameObject;
                if (FArrowDown != null) arrowDown = FArrowDown.GetValue(scroll) as GameObject;
                if (FFilter != null) filter = FFilter.GetValue(scroll) as MeshFilter;
                if (filter == null) filter = scroll.GetComponent<MeshFilter>();
                if (FOpenMesh != null) openMesh = FOpenMesh.GetValue(scroll) as Mesh;
                if (FClosedMesh != null) closedMesh = FClosedMesh.GetValue(scroll) as Mesh;
            }
            catch (Exception e)
            {
                HeraldChatPlugin.Log?.LogWarning("[HeraldChat] Could not read ShipItemScroll parts: " + e.Message);
            }

            return pageRenderer != null;
        }

        internal static Renderer CurrentPageRenderer(ShipItemScroll scroll)
            => scroll == null ? null : FPage?.GetValue(scroll) as Renderer;

        internal static bool TryGetVanillaArrows(ShipItemScroll scroll, out bool up, out bool down)
        {
            up = down = false;
            if (scroll == null || FCurrentPage == null || FPageCount == null) return false;
            if (!(FCurrentPage.GetValue(scroll) is int index) || !(FPageCount.GetValue(scroll) is int count) ||
                index < 0 || count <= index) return false;
            up = index > 0;
            down = index < count - 1;
            return true;
        }

        public static void InvokeUpdateArrows(ShipItemScroll scroll)
        {
            if (scroll == null || MUpdateArrows == null) return;
            try { MUpdateArrows.Invoke(scroll, null); }
            catch { }
        }

        public static void EnsureTextResources(out Font font, out Material textMaterial)
        {
            if (_font == null)
            {
                try
                {
                    _font = Font.CreateDynamicFontFromOSFont(
                        new[] { "Georgia", "Palatino Linotype", "Times New Roman", "Arial", "Liberation Serif" },
                        32);
                }
                catch
                {
                    _font = null;
                }
                if (_font != null)
                {
                    _ownsFont = true;
                    _font.hideFlags = HideFlags.HideAndDontSave;
                }
                else
                {
                    _ownsFont = false;
                    _font = Resources.GetBuiltinResource<Font>("Arial.ttf");
                }
            }

            if (_font != null && !_textureHooked)
            {
                Font.textureRebuilt += OnFontTextureRebuilt;
                _textureHooked = true;
            }

            if (_textMaterial == null)
            {
                Material template = FindGameTextMaterial();
                if (template != null)
                {
                    _textMaterial = new Material(template)
                    {
                        name = "SailwindHeraldChat_TextMat",
                        hideFlags = HideFlags.HideAndDontSave,
                    };
                }
                else if (_font != null && _font.material != null)
                {
                    _textMaterial = new Material(_font.material)
                    {
                        name = "SailwindHeraldChat_TextMat",
                        hideFlags = HideFlags.HideAndDontSave,
                    };
                }
                if (_textMaterial != null && _font != null && _font.material != null)
                    _textMaterial.mainTexture = _font.material.mainTexture;
            }

            font = _font;
            textMaterial = _textMaterial;
        }

        public static Material EnsureBadgeMaterial()
        {
            if (_badgeMaterial == null)
            {
                Shader shader = Shader.Find("Sprites/Default");
                if (shader == null) shader = Shader.Find("Unlit/Color");
                if (shader != null)
                {
                    _badgeMaterial = new Material(shader)
                    {
                        name = "SailwindHeraldChat_BadgeMat",
                        hideFlags = HideFlags.HideAndDontSave,
                        color = new Color(0.92f, 0.28f, 0.14f, 1f),
                    };
                }
            }
            return _badgeMaterial;
        }

        public static void DisposeStatic()
        {
            if (_textureHooked)
            {
                Font.textureRebuilt -= OnFontTextureRebuilt;
                _textureHooked = false;
            }
            if (_textMaterial != null)
            {
                UnityEngine.Object.Destroy(_textMaterial);
                _textMaterial = null;
            }
            if (_badgeMaterial != null)
            {
                UnityEngine.Object.Destroy(_badgeMaterial);
                _badgeMaterial = null;
            }
            if (_font != null)
            {
                if (_ownsFont)
                    UnityEngine.Object.Destroy(_font);
                _font = null;
                _ownsFont = false;
            }
        }

        private static void OnFontTextureRebuilt(Font changedFont)
        {
            if (changedFont != null && ReferenceEquals(changedFont, _font) &&
                _textMaterial != null && _font.material != null)
            {
                _textMaterial.mainTexture = _font.material.mainTexture;
            }
        }

        private static Material FindGameTextMaterial()
        {
            try
            {
                var counts = new Dictionary<Material, int>();
                Material bestMat = null;
                int bestCount = 0;
                foreach (TextMesh tm in Resources.FindObjectsOfTypeAll<TextMesh>())
                {
                    if (tm == null || tm.font == null) continue;
                    MeshRenderer mr = tm.GetComponent<MeshRenderer>();
                    Material mat = mr != null ? mr.sharedMaterial : null;
                    if (mat == null) continue;
                    counts.TryGetValue(mat, out int c);
                    c++;
                    counts[mat] = c;
                    if (c > bestCount)
                    {
                        bestCount = c;
                        bestMat = mat;
                    }
                }
                return bestMat;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Local lease of the actual ShipItemScroll page. No clone and no extra visible geometry.
    /// </summary>
    internal sealed class HeraldNativePage
    {
        // Sailwind's Unity Material.mainTexture targets _MainTex. Keep Herald's
        // texture on the renderer, not on the material that vanilla/Co-op own.
        private static readonly int MainTexture = Shader.PropertyToID("_MainTex");
        private const int PageMaterialSlot = 0;
        private MaterialPropertyBlock _workingBlock, _slotProbe;
        private readonly List<Material> _materialSlots = new List<Material>(1);
        private bool _ownsIndexedBlock, _mirrorsRendererBlock;
        private bool _isolatedTexture;
        private ShipItemScroll _scroll;
        private Renderer _renderer;
        private Material _material;
        private Texture _originalTexture;
        private Texture _renderedTexture;
        private GameObject _up;
        private GameObject _down;
        private MeshFilter _filter;
        private Mesh _vanillaMesh;
        private Mesh _openMesh;
        private Mesh _closedMesh;
        private bool _desk;
        private bool _vanillaEnabled;
        private bool _vanillaUp;
        private bool _vanillaDown;
        private bool _arrowsApplied, _appliedUp, _appliedDown;
        private bool _hasOrigGloss;
        private float _origGloss;
        private bool _hasOrigSmooth;
        private float _origSmooth;
        private bool _hasOrigMetallic;
        private float _origMetallic;
        private bool _hasOrigSpecHighlights;
        private float _origSpecHighlights;
        private bool _wasSpecOffKeyword;
        private bool _hasOrigGlossyReflections;
        private float _origGlossyReflections;
        private bool _wasReflOffKeyword;

        public bool IsBoundTo(ShipItemScroll scroll) => scroll != null && _scroll == scroll && _renderer != null &&
            HeraldScrollAssets.CurrentPageRenderer(scroll) == _renderer;

        internal bool OwnsDeskPresentation(ShipItemScroll scroll) => _desk && IsBoundTo(scroll) && scroll.held == null;

        internal bool VanillaDeskOpen => _vanillaEnabled && _renderer != null && _renderer.enabled;

        internal void ObserveVanillaDeskOpen(ShipItemScroll scroll, bool open)
        {
            // Called just after an accepted network projection. We cannot
            // infer a native open that happens to match Herald's open mesh.
            if (!OwnsDeskPresentation(scroll)) return;
            _vanillaEnabled = open;
            Mesh intendedMesh = open ? _openMesh : _closedMesh;
            if (intendedMesh != null) _vanillaMesh = intendedMesh;
            if (!open) _vanillaUp = _vanillaDown = false;
            else if (HeraldScrollAssets.TryGetVanillaArrows(scroll, out bool up, out bool down))
            {
                _vanillaUp = up;
                _vanillaDown = down;
            }
        }

        internal void ObserveSharedDeskOpen(ShipItemScroll scroll, bool open)
        {
            if (!OwnsDeskPresentation(scroll)) return;
            _vanillaEnabled = open;
            Mesh intended = open ? _openMesh : _closedMesh;
            if (intended != null) _vanillaMesh = intended;
            // The one native Herald leaf has no page-navigation arrows.
            // Private reader history arrows are never an accepted baseline.
            _vanillaUp = _vanillaDown = false;
        }

        public bool Bind(ShipItemScroll scroll, bool desk, Texture renderedTexture, bool? authoritativeSharedOpen = null)
        {
            if (IsBoundTo(scroll) && _desk == desk && _renderedTexture == renderedTexture)
            {
                bool stillBound = EnsureBoundVisuals();
                if (authoritativeSharedOpen.HasValue) ObserveSharedDeskOpen(scroll, authoritativeSharedOpen.Value);
                return stillBound;
            }
            Restore();
            if (scroll == null || renderedTexture == null ||
                !HeraldScrollAssets.TryGetScrollParts(scroll, out Renderer page, out GameObject up,
                    out GameObject down, out MeshFilter filter, out Mesh openMesh, out Mesh closedMesh) ||
                (desk && (filter == null || openMesh == null)))
                return false;

            Material material = page.sharedMaterial;
            if (material == null || material.mainTexture == null) return false;

            _scroll = scroll;
            _renderer = page;
            _renderedTexture = renderedTexture;
            _up = up;
            _down = down;
            _filter = filter;
            _vanillaMesh = filter != null ? filter.sharedMesh : null;
            _openMesh = openMesh;
            _closedMesh = closedMesh;
            _desk = desk;
            _vanillaEnabled = page.enabled;
            _vanillaUp = up != null && up.activeSelf;
            _vanillaDown = down != null && down.activeSelf;
            bool bound = EnsureBoundVisuals();
            // The accepted bit may precede native CompleteScrollLoad. Seed
            // after our own geometry writes, even if they failed.
            if (authoritativeSharedOpen.HasValue) ObserveSharedDeskOpen(scroll, authoritativeSharedOpen.Value);
            return bound;
        }

        private bool EnsureIsolatedTexture()
        {
            _workingBlock ??= new MaterialPropertyBlock();
            _slotProbe ??= new MaterialPropertyBlock();
            _renderer.GetPropertyBlock(_slotProbe, PageMaterialSlot);
            bool slotIsOurs = _ownsIndexedBlock && _slotProbe.GetTexture(MainTexture) == _renderedTexture;
            if (!slotIsOurs && !_slotProbe.isEmpty)
            {
                // A foreign indexed block takes precedence; never overwrite it.
                _ownsIndexedBlock = false;
                return false;
            }

            // Indexed scope is ours only when it started empty. Mirror the
            // latest renderer-wide values, but never write that foreign block.
            _renderer.GetPropertyBlock(_workingBlock);
            bool inherited = !_workingBlock.isEmpty;
            if (slotIsOurs && !inherited && !_mirrorsRendererBlock)
                return true; // Normal vanilla path: no per-frame block writes.

            _workingBlock.SetTexture(MainTexture, _renderedTexture);
            foreach (string property in MatteProperties)
                if (_material.HasProperty(property)) _workingBlock.SetFloat(property, 0f);
            _ownsIndexedBlock = true;
            _mirrorsRendererBlock = inherited;
            _renderer.SetPropertyBlock(_workingBlock, PageMaterialSlot);
            return true;
        }

        private static readonly string[] MatteProperties =
        {
            "_Glossiness", "_Smoothness", "_Metallic", "_SpecularHighlights", "_GlossyReflections",
        };

        private void ReleasePropertyBlock()
        {
            bool owned = _ownsIndexedBlock;
            _ownsIndexedBlock = _mirrorsRendererBlock = false;
            if (owned && _renderer != null)
            {
                _renderer.GetPropertyBlock(_slotProbe, PageMaterialSlot);
                // The unique Herald texture identifies our reserved slot.
                // Unity cannot delete individual opaque keys: an indexed
                // writer must replace the block, not retain this lease.
                if (_slotProbe.GetTexture(MainTexture) == _renderedTexture)
                    _renderer.SetPropertyBlock(null, PageMaterialSlot);
            }
            _workingBlock?.Clear();
            _slotProbe?.Clear();
        }

        private bool LegacyTextureIsVisible()
        {
            if (!_renderer.HasPropertyBlock()) return true;
            _slotProbe ??= new MaterialPropertyBlock();
            _renderer.GetPropertyBlock(_slotProbe, PageMaterialSlot);
            if (_slotProbe.isEmpty) _renderer.GetPropertyBlock(_slotProbe);
            // Do not open an invisible, gameplay-input-owning overlay when
            // another renderer client already overrides the effective texture.
            return _slotProbe.GetTexture(MainTexture) == null;
        }

        private void SelectMaterial(Material sharedMaterial)
        {
            ReleaseTexture();
            _renderer.GetSharedMaterials(_materialSlots);
            // Only lease an unambiguous single page slot.
            _isolatedTexture = _materialSlots.Count == 1 && sharedMaterial.HasProperty(MainTexture);
            _materialSlots.Clear();
            if (_isolatedTexture) _material = sharedMaterial;
            else BindLegacyMaterial();
        }

        private void BindLegacyMaterial()
        {
            _isolatedTexture = false;
            _material = _renderer.material; // Never mutate the shared material asset.
            if (_material == null) return;
            _originalTexture = _material.mainTexture;
            ApplyMattePaperOverrides(_material);
        }

        private void ReleaseTexture()
        {
            ReleasePropertyBlock();
            if (!_isolatedTexture && _material != null)
            {
                if (_material.mainTexture == _renderedTexture)
                    _material.mainTexture = _originalTexture;
                RestoreMattePaperOverrides(_material);
            }
            _material = null;
            _originalTexture = null;
            _isolatedTexture = false;
        }

        private void ApplyMattePaperOverrides(Material material)
        {
            _hasOrigGloss = material.HasProperty("_Glossiness");
            if (_hasOrigGloss)
            {
                _origGloss = material.GetFloat("_Glossiness");
                material.SetFloat("_Glossiness", 0f);
            }

            _hasOrigSmooth = material.HasProperty("_Smoothness");
            if (_hasOrigSmooth)
            {
                _origSmooth = material.GetFloat("_Smoothness");
                material.SetFloat("_Smoothness", 0f);
            }

            _hasOrigMetallic = material.HasProperty("_Metallic");
            if (_hasOrigMetallic)
            {
                _origMetallic = material.GetFloat("_Metallic");
                material.SetFloat("_Metallic", 0f);
            }

            _hasOrigSpecHighlights = material.HasProperty("_SpecularHighlights");
            if (_hasOrigSpecHighlights)
            {
                _origSpecHighlights = material.GetFloat("_SpecularHighlights");
                _wasSpecOffKeyword = material.IsKeywordEnabled("_SPECULARHIGHLIGHTS_OFF");
                material.SetFloat("_SpecularHighlights", 0f);
                material.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
            }

            _hasOrigGlossyReflections = material.HasProperty("_GlossyReflections");
            if (_hasOrigGlossyReflections)
            {
                _origGlossyReflections = material.GetFloat("_GlossyReflections");
                _wasReflOffKeyword = material.IsKeywordEnabled("_GLOSSYREFLECTIONS_OFF");
                material.SetFloat("_GlossyReflections", 0f);
                material.EnableKeyword("_GLOSSYREFLECTIONS_OFF");
            }
        }

        private void RestoreMattePaperOverrides(Material material)
        {
            if (material == null) return;
            if (_hasOrigGloss && material.HasProperty("_Glossiness"))
                material.SetFloat("_Glossiness", _origGloss);
            if (_hasOrigSmooth && material.HasProperty("_Smoothness"))
                material.SetFloat("_Smoothness", _origSmooth);
            if (_hasOrigMetallic && material.HasProperty("_Metallic"))
                material.SetFloat("_Metallic", _origMetallic);
            if (_hasOrigSpecHighlights && material.HasProperty("_SpecularHighlights"))
            {
                material.SetFloat("_SpecularHighlights", _origSpecHighlights);
                if (_wasSpecOffKeyword) material.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
                else material.DisableKeyword("_SPECULARHIGHLIGHTS_OFF");
            }
            if (_hasOrigGlossyReflections && material.HasProperty("_GlossyReflections"))
            {
                material.SetFloat("_GlossyReflections", _origGlossyReflections);
                if (_wasReflOffKeyword) material.EnableKeyword("_GLOSSYREFLECTIONS_OFF");
                else material.DisableKeyword("_GLOSSYREFLECTIONS_OFF");
            }
            _hasOrigGloss = false;
            _hasOrigSmooth = false;
            _hasOrigMetallic = false;
            _hasOrigSpecHighlights = false;
            _hasOrigGlossyReflections = false;
        }

        internal bool HasLiveTexture(Texture texture)
            => texture != null && ReferenceEquals(texture, _renderedTexture) &&
               (!(texture is RenderTexture rt) || rt.IsCreated());

        // Read-only ownership fence for mirroring: the actual native page
        // must still sample our live RT after any other renderer callback.
        // Never repair or claim a property block merely because we want to share.
        internal bool HasEffectiveLiveTexture(ShipItemScroll scroll,Texture texture)
        {
            if (!IsBoundTo(scroll) || !HasLiveTexture(texture) || !_renderer.enabled ||
                !_renderer.gameObject.activeInHierarchy || !_renderer.isVisible || _material == null ||
                _renderer.sharedMaterial != _material) return false;
            _slotProbe ??= new MaterialPropertyBlock();
            _renderer.GetPropertyBlock(_slotProbe, PageMaterialSlot);
            if (_isolatedTexture)
                return HeraldMirrorSession.IsEffectiveTexture(true, _ownsIndexedBlock,
                    _slotProbe.GetTexture(MainTexture) == texture, false, true, false);
            if (_slotProbe.isEmpty) _renderer.GetPropertyBlock(_slotProbe);
            return HeraldMirrorSession.IsEffectiveTexture(false, false, false,
                _slotProbe.GetTexture(MainTexture) != null, true, _material.mainTexture == texture);
        }

        private bool EnsureBoundVisuals()
        {
            if (!IsBoundTo(_scroll) || !_renderer.gameObject.activeInHierarchy || _renderedTexture == null ||
                _renderedTexture is RenderTexture rt && !rt.IsCreated())
                return false;

            Material currentMat = _renderer.sharedMaterial;
            if (currentMat == null) return false;
            if (currentMat != _material) SelectMaterial(currentMat);
            if (_material == null) return false;

            if (_isolatedTexture)
            {
                try
                {
                    if (!EnsureIsolatedTexture())
                    {
                        if (!LegacyTextureIsVisible()) return false;
                        BindLegacyMaterial();
                        if (_material == null) return false;
                    }
                }
                catch (Exception error)
                {
                    ReleasePropertyBlock();
                    HeraldChatPlugin.Log?.LogWarning("[HeraldChat] Page property-block unavailable, using the local material: " + error.Message);
                    BindLegacyMaterial();
                    if (_material == null) return false;
                }
            }
            if (!_isolatedTexture)
            {
                if (!LegacyTextureIsVisible()) return false;
                // Older/unusual renderer fallback. Remember the most recent
                // native page, not just the texture when Herald first opened.
                Texture currentTex = _material.mainTexture;
                if (currentTex != _renderedTexture)
                {
                    if (currentTex != null) _originalTexture = currentTex;
                    _material.mainTexture = _renderedTexture;
                }
            }

            if (!_renderer.enabled)
            {
                _vanillaEnabled = false;
                _renderer.enabled = true;
            }
            if (_filter != null && _openMesh != null && _filter.sharedMesh != _openMesh)
            {
                _vanillaMesh = _filter.sharedMesh;
                _filter.sharedMesh = _openMesh;
            }

            return true;
        }

        public bool EnsurePresentation(bool older, bool newer)
        {
            if (!EnsureBoundVisuals()) return false;
            UpdateArrows(older, newer);
            return true;
        }

        private bool TryGetPageQuad(out Transform page, out Bounds bounds)
        {
            page = null;
            bounds = default;
            // IME anchoring also calls this outside the controller's guarded
            // render update. Hit tests must never acquire or change the lease.
            if (!IsBoundTo(_scroll) || _material == null || !_renderer.enabled ||
                !_renderer.gameObject.activeInHierarchy)
                return false;
            MeshFilter filter = _renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) return false;
            bounds = filter.sharedMesh.bounds;
            page = _renderer.transform;
            // Supported vanilla page has a planar XY mesh and UV0 corners spanning [0,1].
            return bounds.size.x > 0f && bounds.size.y > 0f && bounds.size.z < 0.01f;
        }

        public bool TryPointerUv(Camera camera, Vector2 screen, out Vector2 uv)
        {
            uv = default;
            if (camera == null || !camera.pixelRect.Contains(screen) ||
                !TryGetPageQuad(out Transform page, out Bounds bounds)) return false;

            Ray ray = camera.ScreenPointToRay(screen);
            Vector3 localRayOrigin = page.InverseTransformPoint(ray.origin);
            Vector3 localRayDirection = page.InverseTransformVector(ray.direction);
            // The installed vanilla quad faces local -Z. Never hit controls from behind.
            if (localRayDirection.z <= 0.0001f) return false;
            float distance = (bounds.center.z - localRayOrigin.z) / localRayDirection.z;
            if (distance < 0f || distance > 4f) return false;
            Vector3 point = localRayOrigin + localRayDirection * distance;
            Vector2 scale = _material.mainTextureScale;
            Vector2 offset = _material.mainTextureOffset;
            if (!HeraldPageInteraction.TryPageUv(point.x, point.y, bounds.min.x, bounds.min.y,
                bounds.size.x, bounds.size.y, scale.x, scale.y, offset.x, offset.y, out float u, out float v))
                return false;

            foreach (RaycastHit hit in Physics.RaycastAll(ray, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                Transform obstruction = hit.collider != null ? hit.collider.transform : null;
                if (obstruction != null && !obstruction.IsChildOf(_scroll.transform))
                    return false;
            }

            uv = new Vector2(u, v);
            return true;
        }

        public bool TryScreenAnchor(Camera camera, Vector2 uv, out Vector2 screen)
        {
            screen = default;
            if (camera == null || !TryGetPageQuad(out Transform page, out Bounds bounds)) return false;
            Vector2 scale = _material.mainTextureScale;
            Vector2 offset = _material.mainTextureOffset;
            if (Mathf.Abs(scale.x) < 0.0001f || Mathf.Abs(scale.y) < 0.0001f) return false;
            float x = (uv.x - offset.x) / scale.x;
            float y = (uv.y - offset.y) / scale.y;
            Vector3 point = camera.WorldToScreenPoint(page.TransformPoint(new Vector3(
                bounds.min.x + bounds.size.x * x, bounds.min.y + bounds.size.y * y, bounds.center.z)));
            if (point.z <= 0f) return false;
            Vector2 projected = new Vector2(point.x, point.y);
            if (!camera.pixelRect.Contains(projected)) return false;
            screen = new Vector2(point.x, Screen.height - point.y);
            return true;
        }

        public void UpdateArrows(bool older, bool newer)
        {
            if (_up != null)
            {
                bool was = _up.activeSelf;
                if (!_arrowsApplied || was != _appliedUp) _vanillaUp = was;
                if (was != older) _up.SetActive(older);
            }
            if (_down != null)
            {
                bool was = _down.activeSelf;
                if (!_arrowsApplied || was != _appliedDown) _vanillaDown = was;
                if (was != newer) _down.SetActive(newer);
            }
            _arrowsApplied = true;
            _appliedUp = older;
            _appliedDown = newer;
        }

        public void BounceArrow(bool older)
        {
            GameObject arrow = older ? _up : _down;
            if (arrow != null && arrow.activeInHierarchy && arrow.transform.localScale == Vector3.one &&
                Juicebox.juice != null)
                Juicebox.juice.TweenScale(arrow, Vector3.one * 1.1f, 0.22f, JuiceboxTween.quadraticOut, returnToOrigin: true);
        }

        private void RestoreOwnedGeometry(bool vanillaTransition)
        {
            // Pickup/drop can install a new native state while the old
            // projection is open; leave those transitions entirely alone.
            if (vanillaTransition || _scroll == null || (_scroll.held == null) != _desk) return;
            HeraldScrollAssets.TryGetScrollParts(_scroll, out Renderer page, out GameObject up,
                out GameObject down, out MeshFilter filter, out _, out _);

            // The native page can be replaced without replacing the filter
            // or arrows. Restore exactly the original components that remain
            // attached to the scroll and still hold values written by Herald.
            // Native OnPickup always opens this scroll. A delayed closed
            // snapshot is not the native presentation of the actual local hand.
            bool stillHeld = !_desk && _scroll.held != null && _scroll.held.GetHeldItem() == _scroll;
            bool samePage = page != null && page == _renderer;
            if (samePage && (stillHeld || page.enabled)) page.enabled = stillHeld || _vanillaEnabled;
            if (filter != null && filter == _filter && _openMesh != null &&
                (filter.sharedMesh == _openMesh || (stillHeld && filter.sharedMesh == _closedMesh)))
                filter.sharedMesh = stillHeld ? _openMesh : _vanillaMesh;

            bool ownUp = _arrowsApplied && up != null && up == _up && up.activeSelf == _appliedUp;
            bool ownDown = _arrowsApplied && down != null && down == _down && down.activeSelf == _appliedDown;
            if (!_desk && samePage && page.enabled && ((ownUp && ownDown) ||
                (stillHeld && up != null && up == _up && down != null && down == _down)))
                HeraldScrollAssets.InvokeUpdateArrows(_scroll);
            else
            {
                if (ownUp) up.SetActive(_vanillaUp);
                if (ownDown) down.SetActive(_vanillaDown);
            }
        }

        public void Restore(bool vanillaTransition = false)
        {
            try
            {
                try { ReleaseTexture(); }
                catch (Exception e)
                {
                    HeraldChatPlugin.Log?.LogWarning("[HeraldChat] Could not restore the scroll texture: " + e.Message);
                }
                try { RestoreOwnedGeometry(vanillaTransition); }
                catch (Exception e)
                {
                    HeraldChatPlugin.Log?.LogWarning("[HeraldChat] Could not restore the scroll geometry: " + e.Message);
                }
            }
            finally
            {
                // A failed renderer write cannot keep the controller bound
                // to the old page or prevent it from clearing input capture.
                _scroll = null;
                _renderer = null;
                _material = null;
                _originalTexture = null;
                _renderedTexture = null;
                _up = null;
                _down = null;
                _filter = null;
                _openMesh = null;
                _closedMesh = null;
                _vanillaMesh = null;
                _ownsIndexedBlock = _mirrorsRendererBlock = false;
                _isolatedTexture = false;
                _arrowsApplied = false;
            }
        }
    }
}
