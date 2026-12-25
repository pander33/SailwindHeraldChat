using System;
using System.Collections.Generic;
using SailwindCoop.ModBridge;
using SailwindHeraldChat.Core;
using SailwindHeraldChat.ModBridge;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindHeraldChat.Client
{
    /// <summary>Passive observer view. No native page geometry, held state, input,
    /// reader or transport is owned here; the accepted native page must already be open.</summary>
    internal sealed class HeraldPublicPageProjection
    {
        private const float NearDistanceSq = 12f * 12f;
        private const float PollSeconds = 0.25f;
        private const int PageSlot = 0;
        private static readonly int MainTexture = Shader.PropertyToID("_MainTex");
        private struct Lease
        {
            public ShipItemScroll Scroll;
            public Renderer Renderer;
            public Material Material;
            public Texture Texture;
            public Texture OriginalTexture;
            public bool Mirror; // private display lease; never retained while hidden
        }

        private readonly HeraldPublicPageTexture _baker = new HeraldPublicPageTexture();
        private readonly Dictionary<int, Lease> _leases = new Dictionary<int, Lease>();
        private readonly List<ShipItem> _items = new List<ShipItem>(32);
        private readonly HashSet<int> _seen = new HashSet<int>();
        private readonly List<int> _stale = new List<int>(8);
        private readonly List<Material> _materialSlots = new List<Material>(1);
        private MaterialPropertyBlock _slotProbe;
        private Transform _observer;
        private float _nextPollAt;
        private bool _warned;

        public void Tick(float now, HeraldChatModel model, CoopModBridge bridge,
            HeraldChatController controller, HeraldNativePage nativePage)
        {
            if (now < _nextPollAt) return;
            _nextPollAt = now + PollSeconds;
            controller.BeginMirrorWatchScan();
            try
            {
                _observer = CoopRuntimeInterop.ResolveLocalObserverTransform(bridge);
                if (_observer == null) { ReleaseAll(); return; }
                _seen.Clear();
                HeraldItemTracker.SnapshotRelevant(_items);
                Texture texture = null;
                Vector3 observerPos = _observer.position;
                for (int i = 0; i < _items.Count; i++)
                {
                    if (!(_items[i] is ShipItemScroll scroll) ||
                        !TryGetEligiblePage(scroll, observerPos, controller, nativePage, out Renderer renderer)) continue;
                    int id = scroll.GetInstanceID();
                    // Retain an exact already-borrowed hidden material while
                    // nearby, but do not bake, allocate or repaint out of view.
                    if (!HeraldPublicPagePolicy.MayBake(renderer.isVisible))
                    {
                        if (_leases.TryGetValue(id, out Lease hidden) && hidden.Mirror)
                        {
                            controller.RemoveMirrorWatch(scroll);
                            ReleaseId(id);
                        }
                        else if (KeepInvisibleLease(id, scroll, renderer)) _seen.Add(id);
                        continue;
                    }
                    if (!TryGetBorrowableMaterial(id, scroll, renderer, out _)) continue;
                    controller.ObserveMirrorWatch(scroll);
                    bool mirrored = controller.TryGetMirrorTexture(scroll, out Texture desired);
                    if (!mirrored)
                    {
                        if (texture == null) texture = _baker.EnsureRendered(model);
                        if (texture == null) { ReleaseAll(); return; }
                        desired = texture;
                    }
                    if (TryBind(id, scroll, renderer, desired, mirror: mirrored)) _seen.Add(id);
                }
                _stale.Clear();
                foreach (var existing in _leases)
                    if (!_seen.Contains(existing.Key)) _stale.Add(existing.Key);
                for (int i = 0; i < _stale.Count; i++) ReleaseId(_stale[i]);
            }
            catch (Exception error)
            {
                // A failed history replacement or render must never leave the old
                // world/feed visible. Retry further apart, and never capture controls.
                Clear();
                _nextPollAt = now + 5f;
                WarnOnce(error);
            }
            finally { controller.EndMirrorWatchScan(); }
        }

        internal bool IsVisibleMirrorCandidate(ShipItemScroll scroll, Vector3 observerPos,
            HeraldChatController controller, HeraldNativePage nativePage)
        {
            if (!TryGetEligiblePage(scroll, observerPos, controller, nativePage, out Renderer renderer) || !renderer.isVisible ||
                !(HeraldScrollCoopProjection.IsRemoteInHand(scroll) || IsAcceptedOpenGround(scroll))) return false;
            return TryGetBorrowableMaterial(scroll.GetInstanceID(), scroll, renderer, out _);
        }

        // New authenticated snapshot: paint only this exact already-visible
        // page, never wait on a global scan or mutate its physical geometry.
        internal void ApplyMirrorFrame(ShipItemScroll scroll, CoopModBridge bridge,
            HeraldChatController controller, HeraldNativePage nativePage)
        {
            if (scroll == null) return;
            try
            {
                Transform observer = CoopRuntimeInterop.ResolveLocalObserverTransform(bridge);
                if (observer == null || !IsVisibleMirrorCandidate(scroll, observer.position, controller, nativePage) ||
                    !controller.TryGetMirrorTexture(scroll, out Texture texture) ||
                    !TryGetEligiblePage(scroll, observer.position, controller, nativePage, out Renderer renderer) ||
                    !TryBind(scroll.GetInstanceID(), scroll, renderer, texture, mirror: true))
                {
                    controller.RemoveMirrorWatch(scroll);
                    Release(scroll);
                }
            }
            catch { controller.RemoveMirrorWatch(scroll); Release(scroll); }
        }

        private static bool TryGetEligiblePage(ShipItemScroll scroll, Vector3 observerPos,
            HeraldChatController controller, HeraldNativePage nativePage, out Renderer renderer)
        {
            renderer = null;
            if (!HeraldScrollCatalog.IsScroll(scroll) || !scroll.sold || !scroll.gameObject.activeInHierarchy ||
                (scroll.transform.position - observerPos).sqrMagnitude > NearDistanceSq ||
                nativePage.IsBoundTo(scroll) || controller.IsExactLocalHeld(scroll)) return false;
            var rigidbody = scroll.itemRigidbodyC;
            if (rigidbody == null || scroll.GetCurrentInventorySlot() >= 0 ||
                rigidbody.GetCurrentBox() != null || rigidbody.inStove) return false;
            renderer = HeraldScrollAssets.CurrentPageRenderer(scroll);
            return renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy;
        }

        // A shared desk reader releases a private page. Transfer the exact
        // physical leaf to public observer content immediately, rather than
        // waiting for the ordinary 250 ms poll. Never open geometry or expose
        // a private texture; hidden/ineligible pages simply use native fallback.
        internal void RestoreAfterReader(ShipItemScroll scroll, HeraldChatModel model, CoopModBridge bridge,
            HeraldChatController controller, HeraldNativePage nativePage)
        {
            if (scroll == null) return;
            try
            {
                _observer = CoopRuntimeInterop.ResolveLocalObserverTransform(bridge);
                int id = scroll.GetInstanceID();
                if (_observer == null || !IsAcceptedOpenGround(scroll) ||
                    !TryGetEligiblePage(scroll, _observer.position, controller, nativePage, out Renderer renderer) ||
                    !HeraldPublicPagePolicy.MayBake(renderer.isVisible) ||
                    !TryGetBorrowableMaterial(id, scroll, renderer, out _))
                {
                    ReleaseId(id);
                    return;
                }
                ulong revision = model.PublicFeedRevision;
                Texture texture = _baker.EnsureRendered(model);
                if (texture == null) { Clear(); return; }

                // Rendering can run callbacks. Revalidate custody, local lease,
                // renderer, visibility, current public history and proximity.
                if (revision != model.PublicFeedRevision || _observer == null ||
                    !IsAcceptedOpenGround(scroll) ||
                    !TryGetEligiblePage(scroll, _observer.position, controller, nativePage, out Renderer current) ||
                    current != renderer || !HeraldPublicPagePolicy.MayBake(current.isVisible) ||
                    !TryBind(id, scroll, current, texture))
                    ReleaseId(id);
            }
            catch (Exception error)
            {
                // In the event of a failed bake release stale public leases too.
                // The native texture is static, never a departed reader's view.
                Clear();
                WarnOnce(error);
            }
        }

        private static bool IsAcceptedOpenGround(ShipItemScroll scroll) =>
            scroll != null && scroll.held == null && !HeraldScrollCoopProjection.IsRemoteInHand(scroll) &&
            HeraldScrollCoopProjection.TryGetSharedGround(scroll, out bool sharedOpen) && sharedOpen;

        // The native scroll method can reset mainTexture to its own page on
        // every accepted state sample. A synchronous postfix may repair only
        // an existing exact observer lease; never bake, create, or scan here.
        internal void ReapplyExisting(ShipItemScroll scroll, HeraldChatController controller, HeraldNativePage nativePage)
        {
            if (scroll == null || !_leases.TryGetValue(scroll.GetInstanceID(), out Lease lease)) return;
            int id = scroll.GetInstanceID();
            try
            {
                if (_observer == null || !TryGetEligiblePage(scroll, _observer.position, controller, nativePage, out Renderer renderer))
                { ReleaseId(id); return; }
                if (!renderer.isVisible)
                {
                    if (lease.Mirror) { controller.RemoveMirrorWatch(scroll); ReleaseId(id); }
                    else if (!KeepInvisibleLease(id, scroll, renderer)) ReleaseId(id);
                    return;
                }
                if (lease.Mirror)
                {
                    // A native repaint must not resurrect a revoked/private
                    // frame while a current route or visibility has changed.
                    if (!controller.TryGetExistingMirrorTexture(scroll, out Texture mirror) ||
                        !TryBind(id, scroll, renderer, mirror, mirror: true)) ReleaseId(id);
                }
                else if (!(lease.Texture is RenderTexture texture) || !texture.IsCreated() ||
                    !TryBind(id, scroll, renderer, texture)) ReleaseId(id);
            }
            catch (Exception error) { ReleaseId(id); WarnOnce(error); }
        }

        private bool HasForeignTextureOverride(Renderer renderer)
        {
            _slotProbe ??= new MaterialPropertyBlock();
            // Read only: Unity's MPB does not expose a way to delete a single key,
            // so a passive observer must not claim or clear anyone's opaque block.
            renderer.GetPropertyBlock(_slotProbe, PageSlot);
            if (_slotProbe.GetTexture(MainTexture) != null) return true;
            renderer.GetPropertyBlock(_slotProbe);
            return _slotProbe.GetTexture(MainTexture) != null;
        }

        private bool TryGetBorrowableMaterial(int id, ShipItemScroll scroll, Renderer renderer, out Material material)
        {
            material = renderer.sharedMaterial;
            var marker = scroll.GetComponent<HeraldScrollMarker>();
            _materialSlots.Clear();
            renderer.GetSharedMaterials(_materialSlots);
            bool supported = material != null && material.HasProperty(MainTexture) && _materialSlots.Count == 1;
            _materialSlots.Clear();
            if (!supported || marker == null || marker.NativePageTexture == null ||
                !HeraldPublicPagePolicy.CanBorrowMaterial(marker.NativePageRenderer, renderer,
                    marker.NativePageMaterial, material, HasForeignTextureOverride(renderer))) return false;
            // The marker proves this is the native instance, and a reader or
            // another mod changing its texture still has priority over us.
            Texture current = material.mainTexture;
            return ReferenceEquals(current, marker.NativePageTexture) ||
                (_leases.TryGetValue(id, out Lease lease) && ReferenceEquals(lease.Scroll, scroll) &&
                 lease.Renderer == renderer && lease.Material == material &&
                 HeraldPublicPagePolicy.OwnsObserverTexture(lease.Texture, current));
        }

        private bool KeepInvisibleLease(int id, ShipItemScroll scroll, Renderer renderer)
            => _leases.TryGetValue(id, out Lease lease) && ReferenceEquals(lease.Scroll, scroll) &&
               lease.Renderer == renderer && lease.Material != null && lease.Material == renderer.sharedMaterial &&
               HeraldPublicPagePolicy.OwnsObserverTexture(lease.Texture, lease.Material.mainTexture) &&
               TryGetBorrowableMaterial(id, scroll, renderer, out _);

        private bool TryBind(int id, ShipItemScroll scroll, Renderer renderer, Texture texture, bool mirror = false)
        {
            // Revalidate after the offscreen camera render, which can run callbacks.
            if (!TryGetBorrowableMaterial(id, scroll, renderer, out Material material)) return false;
            if (_leases.TryGetValue(id, out Lease old))
            {
                if (ReferenceEquals(old.Scroll, scroll) && old.Renderer == renderer && old.Material == material &&
                    old.Texture == texture && old.Mirror == mirror)
                {
                    if (HeraldPublicPagePolicy.OwnsObserverTexture(texture, material.mainTexture)) return true;
                    // A known native repaint of the exact parchment, not a
                    // foreign texture replacement. Keep the original lease.
                    if (ReferenceEquals(old.OriginalTexture, material.mainTexture))
                    {
                        material.mainTexture = texture;
                        return true;
                    }
                }
                ReleaseId(id);
                if (!TryGetBorrowableMaterial(id, scroll, renderer, out material)) return false;
            }
            // Only the catalog's explicitly recorded already-instanced native
            // material may be borrowed. Never call renderer.material here; never
            // allocate a clone, assign a material, modify MPBs, mesh or page visibility.
            _leases[id] = new Lease { Scroll = scroll, Renderer = renderer, Material = material,
                Texture = texture, OriginalTexture = material.mainTexture, Mirror = mirror };
            material.mainTexture = texture;
            return true;
        }

        // Captured exact item/texture identity is required here, even when
        // Unity now treats the item component as null but its material lives.
        internal void ReleaseMirroredLease(int id, ShipItemScroll scroll, Texture texture)
        {
            if (_leases.TryGetValue(id, out Lease lease) &&
                HeraldMirrorSession.MatchesRetiringMaterialLease(id,id,scroll,lease.Scroll,texture,lease.Texture,lease.Mirror))
                ReleaseId(id);
        }

        internal void Release(ShipItemScroll scroll)
        {
            if (scroll != null) ReleaseId(scroll.GetInstanceID());
        }

        private void ReleaseId(int id)
        {
            if (!_leases.TryGetValue(id, out Lease lease)) return;
            _leases.Remove(id);
            ReleaseLease(lease);
        }

        private void ReleaseLease(Lease lease)
        {
            if (lease.Material == null) return;
            try
            {
                // Restore only the exact borrowed property, even if the native
                // renderer was subsequently replaced. A foreign texture or any
                // other material/MPB property is entirely untouched.
                if (HeraldPublicPagePolicy.OwnsObserverTexture(lease.Texture, lease.Material.mainTexture))
                    lease.Material.mainTexture = lease.OriginalTexture;
            }
            catch (Exception error) { WarnOnce(error); }
        }

        private void ReleaseAll()
        {
            foreach (Lease lease in _leases.Values) ReleaseLease(lease);
            _leases.Clear();
        }

        public void Clear()
        {
            ReleaseAll();
            _items.Clear();
            _seen.Clear();
            _stale.Clear();
            _materialSlots.Clear();
            _slotProbe?.Clear();
            _baker.Dispose();
            _observer = null;
            _nextPollAt = 0f;
        }

        private void WarnOnce(Exception error)
        {
            if (_warned) return;
            _warned = true;
            HeraldChatPlugin.Log?.LogWarning("[HeraldChat] Public page projection unavailable: " + error.Message);
        }
    }

    /// <summary>One local, noninteractive public dispatch sheet shared by all
    /// visible observer replicas. Its private offscreen camera is spatially
    /// isolated from the reader camera so drafts cannot appear in this texture.</summary>
    internal sealed class HeraldPublicPageTexture
    {
        private const int Resolution = 640;
        private GameObject _canvasRoot;
        private Camera _camera;
        private RenderTexture _texture;
        private Text _body;
        private bool _rendered;
        private ulong _revision;
        private string _lastBody;

        public Texture EnsureRendered(HeraldChatModel model)
        {
            EnsureBuilt();
            bool recreated = !_texture.IsCreated();
            if (recreated && !_texture.Create())
                throw new InvalidOperationException("Could not allocate public Herald texture.");
            ulong revision = model.PublicFeedRevision;
            if (!recreated && _rendered && _revision == revision) return _texture;
            string body = model.BuildPublicFeedText(48, 18);
            if (string.IsNullOrEmpty(body)) body = "No public dispatches yet.";
            if (recreated || !_rendered || !string.Equals(body, _lastBody, StringComparison.Ordinal))
            {
                _body.text = body;
                Canvas.ForceUpdateCanvases();
                _camera.Render();
                _lastBody = body;
                _rendered = true;
            }
            // If rendering itself dispatched callbacks which changed the feed,
            // keep the rendered generation, not a newer unrendered generation.
            _revision = revision;
            return _texture;
        }

        private void EnsureBuilt()
        {
            if (_canvasRoot != null && _camera != null && _texture != null) return;
            HeraldScrollAssets.EnsureTextResources(out Font font, out _);
            if (font == null) throw new InvalidOperationException("No Herald font is available.");
            var cameraObject = new GameObject("SailwindHeraldChat_PublicPageBaker");
            cameraObject.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(cameraObject);
            cameraObject.transform.position = new Vector3(0f, -11000f, 0f);
            _camera = cameraObject.AddComponent<Camera>();
            _camera.enabled = false;
            _camera.stereoTargetEye = StereoTargetEyeMask.None;
            _camera.orthographic = true;
            _camera.nearClipPlane = 0.9f;
            _camera.farClipPlane = 1.1f;
            _camera.cullingMask = 1 << 5;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = new Color(.14f, .08f, .04f, 0f);
            _texture = new RenderTexture(Resolution, Resolution, 16, RenderTextureFormat.ARGB32) {
                name = "SailwindHeraldChat_PublicObserverTexture", hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear
            };
            _camera.targetTexture = _texture;

            _canvasRoot = new GameObject("SailwindHeraldChat_PublicPageCanvas", typeof(RectTransform));
            _canvasRoot.hideFlags = HideFlags.HideAndDontSave;
            _canvasRoot.layer = 5;
            UnityEngine.Object.DontDestroyOnLoad(_canvasRoot);
            var canvas = _canvasRoot.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = _camera;
            canvas.planeDistance = 1f;
            var ink = new Color(.06f, .035f, .015f, 1f);
            CreateText("Masthead", "THE MARITIME HERALD", font, 30, FontStyle.Bold, TextAnchor.MiddleCenter,
                ink, new Vector2(.06f, .85f), new Vector2(.94f, .96f));
            CreateText("PublicCaption", "PUBLIC DISPATCHES  /  WORLD & REGION", font, 16, FontStyle.Bold,
                TextAnchor.MiddleCenter, ink, new Vector2(.06f, .79f), new Vector2(.94f, .85f));
            _body = CreateText("PublicFeed", "", font, 18, FontStyle.Normal, TextAnchor.UpperLeft,
                ink, new Vector2(.08f, .06f), new Vector2(.92f, .77f));
            _body.resizeTextForBestFit = true;
            _body.resizeTextMinSize = 12;
            _body.resizeTextMaxSize = 18;
        }

        private Text CreateText(string name, string text, Font font, int size, FontStyle style,
            TextAnchor alignment, Color color, Vector2 min, Vector2 max)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = 5;
            RectTransform rect = go.GetComponent<RectTransform>();
            rect.SetParent(_canvasRoot.transform, false);
            rect.anchorMin = min; rect.anchorMax = max;
            rect.offsetMin = Vector2.zero; rect.offsetMax = Vector2.zero;
            var label = go.AddComponent<Text>();
            label.font = font;
            label.fontSize = size;
            label.fontStyle = style;
            label.alignment = alignment;
            label.color = color;
            label.supportRichText = false;
            label.raycastTarget = false;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Truncate;
            label.text = text;
            return label;
        }

        public void Dispose()
        {
            if (_camera != null)
            {
                _camera.targetTexture = null;
                UnityEngine.Object.Destroy(_camera.gameObject);
                _camera = null;
            }
            if (_texture != null)
            {
                _texture.Release();
                UnityEngine.Object.Destroy(_texture);
                _texture = null;
            }
            if (_canvasRoot != null)
            {
                UnityEngine.Object.Destroy(_canvasRoot);
                _canvasRoot = null;
            }
            _body = null;
            _lastBody = null;
            _rendered = false;
            _revision = 0;
        }
    }
}
