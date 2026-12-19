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
        private const int NoBlock = -2, RendererBlock = -1;
        private MaterialPropertyBlock _savedBlock, _workingBlock, _slotProbe;
        private int _blockSlot = NoBlock;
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

        public bool IsBoundTo(ShipItemScroll scroll) => scroll != null && _scroll == scroll && _renderer != null;

        public bool Bind(ShipItemScroll scroll, bool desk, Texture renderedTexture)
        {
            if (IsBoundTo(scroll) && _desk == desk && _renderedTexture == renderedTexture)
                return EnsureBoundVisuals();
            Restore();
            if (scroll == null || renderedTexture == null ||
                !HeraldScrollAssets.TryGetScrollParts(scroll, out Renderer page, out GameObject up,
                    out GameObject down, out MeshFilter filter, out Mesh openMesh, out _) ||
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
            _desk = desk;
            _vanillaEnabled = page.enabled;
            _vanillaUp = up != null && up.activeSelf;
            _vanillaDown = down != null && down.activeSelf;
            return EnsureBoundVisuals();
        }

        private void ReadBlock(MaterialPropertyBlock block, int slot)
        {
            if (slot == RendererBlock) _renderer.GetPropertyBlock(block);
            else _renderer.GetPropertyBlock(block, slot);
        }

        private void WriteBlock(MaterialPropertyBlock block, int slot)
        {
            if (slot == RendererBlock) _renderer.SetPropertyBlock(block);
            else _renderer.SetPropertyBlock(block, slot);
        }

        private void EnsureIsolatedTexture()
        {
            _savedBlock ??= new MaterialPropertyBlock();
            _workingBlock ??= new MaterialPropertyBlock();
            _slotProbe ??= new MaterialPropertyBlock();
            // An existing per-material block on the page slot takes precedence.
            // Use its own scope rather than hiding it with a new indexed block.
            ReadBlock(_slotProbe, 0);
            int slot = _slotProbe.isEmpty ? RendererBlock : 0;
            if (_blockSlot != slot) ReleasePropertyBlock();
            ReadBlock(_workingBlock, slot);
            if (_blockSlot == slot && _workingBlock.GetTexture(MainTexture) == _renderedTexture)
                return;

            // Preserve a pre-existing block, or the latest whole-block
            // replacement made by another owner while the page was visible.
            ReadBlock(_savedBlock, slot);
            _workingBlock.SetTexture(MainTexture, _renderedTexture);
            foreach (string property in MatteProperties)
                if (_material.HasProperty(property)) _workingBlock.SetFloat(property, 0f);
            _blockSlot = slot;
            WriteBlock(_workingBlock, slot);
        }

        private static readonly string[] MatteProperties =
        {
            "_Glossiness", "_Smoothness", "_Metallic", "_SpecularHighlights", "_GlossyReflections",
        };

        private void ReleasePropertyBlock()
        {
            int slot = _blockSlot;
            if (slot == NoBlock) return;
            _blockSlot = NoBlock;
            if (_renderer != null)
            {
                ReadBlock(_workingBlock, slot);
                if (_workingBlock.GetTexture(MainTexture) == _renderedTexture)
                    WriteBlock(_savedBlock.isEmpty ? null : _savedBlock, slot);
            }
            _savedBlock.Clear();
            _workingBlock.Clear();
            _slotProbe.Clear();
        }

        private void SelectMaterial(Material sharedMaterial)
        {
            ReleaseTexture();
            _isolatedTexture = sharedMaterial.HasProperty(MainTexture);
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

        private bool EnsureBoundVisuals()
        {
            if (_scroll == null || _renderer == null || _renderedTexture == null)
                return false;

            Material currentMat = _renderer.sharedMaterial;
            if (currentMat == null) return false;
            if (currentMat != _material) SelectMaterial(currentMat);
            if (_material == null) return false;

            if (_isolatedTexture)
            {
                try { EnsureIsolatedTexture(); }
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

        public void EnsurePresentation(bool older, bool newer)
        {
            if (!EnsureBoundVisuals())
                return;
            UpdateArrows(older, newer);
        }

        private bool TryGetPageQuad(out Transform page, out Bounds bounds)
        {
            page = null;
            bounds = default;
            if (!EnsureBoundVisuals() || !_renderer.gameObject.activeInHierarchy)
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

        public void Restore(bool vanillaTransition = false)
        {
            ReleaseTexture();

            // Do not roll back a pickup/drop or overwrite another writer's
            // latest geometry on release. The material underneath the block
            // already contains whatever manual page vanilla last accepted.
            if (!vanillaTransition && _scroll != null && (_scroll.held == null) == _desk)
            {
                if (_renderer != null && _renderer.enabled) _renderer.enabled = _vanillaEnabled;
                if (_filter != null && _openMesh != null && _filter.sharedMesh == _openMesh)
                    _filter.sharedMesh = _vanillaMesh;
                bool ownUp = _arrowsApplied && (_up == null || _up.activeSelf == _appliedUp);
                bool ownDown = _arrowsApplied && (_down == null || _down.activeSelf == _appliedDown);
                if (!_desk && _renderer != null && _renderer.enabled && ownUp && ownDown)
                    HeraldScrollAssets.InvokeUpdateArrows(_scroll);
                else
                {
                    if (ownUp && _up != null) _up.SetActive(_vanillaUp);
                    if (ownDown && _down != null) _down.SetActive(_vanillaDown);
                }
            }
            _scroll = null;
            _renderer = null;
            _material = null;
            _originalTexture = null;
            _renderedTexture = null;
            _up = null;
            _down = null;
            _filter = null;
            _openMesh = null;
            _vanillaMesh = null;
            _arrowsApplied = false;
        }
    }
}
