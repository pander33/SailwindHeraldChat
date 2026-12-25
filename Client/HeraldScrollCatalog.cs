using System;
using System.Reflection;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using SailwindCoop.ModBridge;
using SailwindHeraldChat.Core;
using SailwindHeraldChat.ModBridge;
using UnityEngine;

namespace SailwindHeraldChat.Client
{
    // Not persisted independently: clones of the registered prefab inherit this
    // marker. The stable native save slot and marker must both match.
    internal sealed class HeraldScrollMarker : MonoBehaviour
    {
        // Never copied from the template: ConfigureNative records the exact
        // per-renderer material instance and native parchment on each live item.
        [NonSerialized] internal Renderer NativePageRenderer;
        [NonSerialized] internal Material NativePageMaterial;
        [NonSerialized] internal Texture NativePageTexture;
    }

    internal sealed class HeraldScrollCatalog
    {
        private static readonly FieldInfo Pages = AccessTools.Field(typeof(ShipItemScroll), "pages");
        private static readonly FieldInfo Count = AccessTools.Field(typeof(ShipItemScroll), "pageCount");
        private static readonly FieldInfo Current = AccessTools.Field(typeof(ShipItemScroll), "currentPage");
        private static readonly FieldInfo Tutorial = AccessTools.Field(typeof(ShipItemScroll), "tutorialScroll");
        private static readonly FieldInfo Filter = AccessTools.Field(typeof(ShipItemScroll), "filter");
        private static readonly FieldInfo Closed = AccessTools.Field(typeof(ShipItemScroll), "closedMesh");
        private const string Label = "Herald Scroll";

        private readonly CoopModBridge _chatBridge;
        private readonly CoopModBridge _contentBridge;
        private readonly bool _contentDeclared, _contentRequested;
        private GameObject _root, _template;
        private Texture2D _paper;
        private Mesh _closedMesh;
        private PrefabsDirectory _bound;
        private bool _contentBound, _networkNoticeShown, _nativeNewPending;
        private GameObject _soloPending;
        private float _soloPendingUntil, _nextSoloAttempt;
        internal static HeraldScrollCatalog Active { get; private set; }

        internal HeraldScrollCatalog(CoopModBridge chatBridge, bool enableWorldContent)
        {
            _chatBridge = chatBridge;
            _contentRequested = enableWorldContent;
            if (enableWorldContent) HeraldChatPlugin.Log?.LogWarning("Herald Scroll World Content enabled for this process. Join only a world with the matching catalog; ordinary Embedded New/From Solo without a provisioned catalog is unsupported. Switch this setting off and restart to join old worlds.");
            if (enableWorldContent && CoopModBridge.WorldContentAvailable)
            {
                _contentBridge = new CoopModBridge(HeraldScrollContent.Guid, Label, HeraldScrollContent.Version,
                    1, CoopModBridge.PolicyWorldCritical, HeraldScrollContent.ConfigFingerprint);
                _contentDeclared = _contentBridge.ModId != 0 && _contentBridge.DeclareHeraldWorldContent();
                _contentBridge.SessionEnded += Reset;
                if (!_contentDeclared)
                    HeraldChatPlugin.Log?.LogError("Herald Scroll: content registration failed. Check slot conflicts and restart.");
            }
            else if (enableWorldContent && CoopRuntimeInterop.IsCoopAssemblyLoaded)
                HeraldChatPlugin.Log?.LogWarning("Herald Scroll: this SailwindCoop build does not expose the World Content API.");
            if (_chatBridge != null) _chatBridge.SessionStarted += SessionStarted;
            Active = this;
        }

        internal static bool IsScroll(ShipItem item)
        {
            if (!(item is ShipItemScroll) || item == null) return false;
            var save = item.GetComponent<SaveablePrefab>();
            return save != null && HeraldScrollContent.IsOwnPrefab(save.prefabIndex, item.GetComponent<HeraldScrollMarker>() != null);
        }


        // PrefabsDirectory.Start runs before save reconstruction. Prepare the native
        // directory before PopulateShipItems and bind the official API afterwards.
        internal void PrepareDirectory(PrefabsDirectory directory)
        {
            if (!directory || directory.directory == null) return;
            int id = HeraldScrollContent.Prefab;
            if (directory.shipItems != null && id < directory.shipItems.Length && directory.shipItems[id] != null && directory.shipItems[id].gameObject != _template)
                throw new InvalidOperationException("Herald Scroll item slot collision: " + id);
            if (id < directory.directory.Length && directory.directory[id] != null && directory.directory[id] != _template)
                throw new InvalidOperationException("Herald Scroll prefab slot collision: " + id);
            if (!_template)
            {
                int source = HeraldScrollContent.SourcePrefab;
                if (directory.directory.Length <= source || !directory.directory[source] ||
                    directory.directory[source].GetComponent<ShipItemScroll>() == null ||
                    directory.directory[source].GetComponent<SaveablePrefab>()?.prefabIndex != source)
                    throw new InvalidOperationException("Native scroll template has changed.");
                if (Pages == null || Count == null || Current == null || Tutorial == null || Filter == null || Closed == null)
                    throw new InvalidOperationException("Native scroll initialization fields changed.");

                _root = new GameObject("Herald Scroll templates");
                _root.SetActive(false);
                _root.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DontDestroyOnLoad(_root);
                try
                {
                    _template = UnityEngine.Object.Instantiate(directory.directory[source], _root.transform, false);
                    _template.name = Label;
                    _template.SetActive(true);
                    var item = _template.GetComponent<ShipItemScroll>();
                    var save = _template.GetComponent<SaveablePrefab>();
                    save.prefabIndex = id;
                    save.instanceId = 0;
                    _template.AddComponent<HeraldScrollMarker>();
                    _closedMesh = item.GetComponent<MeshFilter>()?.sharedMesh;
                    _paper = CreateFallbackPaper();
                    item.amount = HeraldScrollContent.Capacity;
                    item.health = 1f;
                    item.sold = true;
                    item.big = false;
                    item.name = Label;
                    item.description = "Messages from fellow sailors.";
                    item.value = 0;
                    ConfigureNative(item, template: true);
                }
                catch
                {
                    if (_paper) UnityEngine.Object.Destroy(_paper);
                    UnityEngine.Object.Destroy(_root);
                    _paper = null; _root = _template = null;
                    throw;
                }
            }
            if (directory.directory.Length <= id) Array.Resize(ref directory.directory, id + 1);
            directory.directory[id] = _template;
        }

        // One immutable, branded native leaf. No session/draft text, runtime
        // font dependency or hidden camera is needed when a page cannot render.
        // Its object identity is shared by every configured native Herald page,
        // exactly as before; readers and observers lease only live instances.
        private static Texture2D CreateFallbackPaper()
        {
            using var source = typeof(HeraldScrollCatalog).Assembly.GetManifestResourceStream("SailwindHeraldChat.HeraldFallback.png");
            if (source == null) throw new InvalidOperationException("Herald fallback page resource is missing.");
            using var bytes = new MemoryStream();
            source.CopyTo(bytes);
            var paper = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            paper.name = "Herald Native Parchment";
            paper.hideFlags = HideFlags.HideAndDontSave;
            paper.wrapMode = TextureWrapMode.Clamp;
            paper.filterMode = FilterMode.Bilinear;
            try
            {
                if (!ImageConversion.LoadImage(paper, bytes.ToArray(), true))
                    throw new InvalidOperationException("Herald fallback page could not be decoded.");
                return paper;
            }
            catch
            {
                UnityEngine.Object.Destroy(paper);
                throw;
            }
        }

        internal void BindDirectory(PrefabsDirectory directory)
        {
            PrepareDirectory(directory);
            if (!directory || directory.directory == null || directory.shipItems == null || !_template) return;
            int id = HeraldScrollContent.Prefab;
            if (directory.shipItems.Length <= id) Array.Resize(ref directory.shipItems, id + 1);
            if (directory.shipItems[id] != null && directory.shipItems[id].gameObject != _template)
                throw new InvalidOperationException("Herald Scroll item slot collision: " + id);
            directory.shipItems[id] = _template.GetComponent<ShipItem>();
            _bound = directory;
            _contentBound = _contentDeclared && _contentBridge.RegisterHeraldTemplates(new[] { _template });
            if (_contentDeclared && !_contentBound)
                HeraldChatPlugin.Log?.LogError("Herald Scroll: cannot bind World Content template; admission content is unavailable.");
        }

        private void ConfigureNative(ShipItemScroll scroll, bool template)
        {
            if (!_paper || !_closedMesh ||
                !HeraldScrollAssets.TryGetScrollParts(scroll, out Renderer page, out GameObject up,
                    out GameObject down, out MeshFilter mesh, out Mesh open, out _) ||
                !page || !mesh || !open || !up || !down)
                throw new InvalidOperationException("Native scroll geometry is not available.");

            Pages.SetValue(scroll, new Texture[] { _paper });
            Count.SetValue(scroll, 1);
            Current.SetValue(scroll, 0);
            Tutorial.SetValue(scroll, false);
            Filter.SetValue(scroll, mesh);
            Closed.SetValue(scroll, _closedMesh);
            scroll.name = Label;
            scroll.description = "Messages from fellow sailors.";
            scroll.value = 0;
            bool held = !template && scroll.held != null;
            // Do not modify the source prefab's material. The live instance owns
            // the material when it is loaded; the template only carries references.
            if (!template)
            {
                Material material = page.material; // native per-renderer instance, never the source asset
                material.mainTexture = _paper;
                var marker = scroll.GetComponent<HeraldScrollMarker>();
                if (marker != null)
                {
                    marker.NativePageRenderer = page;
                    marker.NativePageMaterial = material;
                    marker.NativePageTexture = _paper;
                }
            }
            page.enabled = held;
            mesh.sharedMesh = held ? open : _closedMesh;
            up.SetActive(false);
            down.SetActive(false);
        }

        // Native AddLODGroup derives bounds while reconstructed belt items may
        // already be hidden at scale 0. Repair only our own invalid group from
        // the pristine, closed local mesh; do not modify native LOD levels.
        internal static bool EnsureOwnLod(ShipItem item)
        {
            if (!IsScroll(item)) return false;
            var lod = item.GetComponent<LODGroup>();
            if (!lod) return false;
            if (HeraldScrollContent.IsValidLodSize(lod.size)) return true;
            var mesh = Active?._closedMesh;
            if (!mesh) return false;
            Bounds bounds = mesh.bounds;
            Vector3 size = bounds.size, center = bounds.center;
            if (!HeraldScrollContent.TryPlanLodRepair(lod.size, size.x, size.y, size.z,
                center.x, center.y, center.z, out float localSize)) return false;
            lod.localReferencePoint = center;
            lod.size = localSize;
            return HeraldScrollContent.IsValidLodSize(lod.size);
        }

        internal static bool RollClosed(ShipItemScroll scroll)
        {
            if (!IsScroll(scroll) || !HeraldScrollAssets.TryGetScrollParts(scroll, out Renderer page,
                out GameObject up, out GameObject down, out MeshFilter filter, out _, out Mesh closedMesh) ||
                !page || !filter || !closedMesh || !up || !down) return false;
            if (page.enabled) page.enabled = false;
            if (filter.sharedMesh != closedMesh) filter.sharedMesh = closedMesh;
            if (up.activeSelf) up.SetActive(false);
            if (down.activeSelf) down.SetActive(false);
            return true;
        }

        // Repair only the native geometry of this exact, currently accepted
        // free Herald. Never publish an intent or alter custody/pose. The
        // reader's cached pre-OnLoad baseline is not authority.
        internal static bool ProjectAcceptedGroundPresentation(ShipItemScroll scroll)
        {
            if (!IsScroll(scroll) || scroll.held != null ||
                !HeraldScrollCoopProjection.TryGetSharedGround(scroll, out bool open)) return false;
            if (!open) return RollClosed(scroll);
            if (!HeraldScrollAssets.TryGetScrollParts(scroll, out Renderer page, out GameObject up,
                out GameObject down, out MeshFilter filter, out Mesh openMesh, out _) ||
                !page || !filter || !openMesh || !up || !down) return false;
            if (!page.enabled) page.enabled = true;
            if (filter.sharedMesh != openMesh) filter.sharedMesh = openMesh;
            if (up.activeSelf) up.SetActive(false);
            if (down.activeSelf) down.SetActive(false);
            return true;
        }

        internal bool Initialize(ShipItemScroll scroll)
        {
            if (!IsScroll(scroll)) return true;
            ConfigureNative(scroll, template: false);
            return false; // Never run native tutorial/name/pages initialization for this item.
        }

        internal bool NetworkWorld =>
            CoopRuntimeInterop.IsCoopAssemblyLoaded && CoopModBridge.IsHeraldNetworkWorld;

        internal bool NetworkContentReady => NetworkWorld && _contentBound && _contentBridge.HeraldContentReady;

        private bool TemplateReady => _bound && _bound == PrefabsDirectory.instance && _template &&
            _bound.directory.Length > HeraldScrollContent.Prefab &&
            _bound.directory[HeraldScrollContent.Prefab] == _template && _bound.shipItems != null &&
            _bound.shipItems.Length > HeraldScrollContent.Prefab &&
            _bound.shipItems[HeraldScrollContent.Prefab] != null &&
            _bound.shipItems[HeraldScrollContent.Prefab].gameObject == _template;

        internal bool PreparingSoloGrant => _soloPending != null;

        internal void Tick()
        {
            if (HeraldScrollContent.ConfirmNewWorld(_nativeNewPending, GameState.playing, GameState.currentlyLoading, NetworkWorld))
            {
                GameState.modData?.Remove(HeraldScrollContent.SoloMarker);
                _nativeNewPending = false;
            }
            else if (_nativeNewPending && GameState.playing && !GameState.currentlyLoading && NetworkWorld) _nativeNewPending = false;
            if (!GameState.playing || GameState.currentlyLoading || NetworkWorld)
            {
                DisposePendingSolo();
                if (GameState.playing && !GameState.currentlyLoading && NetworkWorld && _contentRequested &&
                    !_networkNoticeShown && _contentBound && _contentBridge.HeraldContentReady)
                {
                    _networkNoticeShown = true;
                    // The actual grant is in the authoritative bootstrap. Never
                    // create a substitute on the client when projection is slow.
                    if (GPButtonInventorySlot.inventorySlots != null && FindFreeBeltSlot() == null && !HasHeraldOnBelt())
                        Notice(HeraldScrollContent.FullBeltToast, "Herald Scroll: if your belt was full at admission, free a slot and reconnect to receive your first scroll.");
                }
                return;
            }
            if (!TemplateReady || !SaveLoadManager.instance || !FloatingOriginManager.instance ||
                GPButtonInventorySlot.inventorySlots == null ||
                Time.realtimeSinceStartup < _nextSoloAttempt) return;

            if (GameState.modData != null && GameState.modData.ContainsKey(HeraldScrollContent.SoloMarker))
            {
                DisposePendingSolo();
                return;
            }
            // Adopt an existing saved scroll if the marker is missing (e.g. a
            // pre-release save). The marker follows the save, never the object.
            var prefabs = SaveLoadManager.instance.GetCurrentPrefabs();
            if (prefabs == null) return;
            foreach (var existing in prefabs)
                if (existing != null && existing.prefabIndex == HeraldScrollContent.Prefab &&
                    IsScroll(existing.GetComponent<ShipItem>()))
                {
                    SaveSoloMarker();
                    DisposePendingSolo();
                    return;
                }

            var slot = FindFreeBeltSlot();
            if (!HeraldScrollContent.CanIssueSolo(TemplateReady, NetworkWorld, false, slot != null))
            {
                DisposePendingSolo();
                return;
            }
            if (!_soloPending)
            {
                // Native ShipItem creates its proxy and LOD in delayed stages.
                // Wait for both, then place the fully initialized item. Until
                // then this clone is unregistered, non-interactive, and not a
                // saved entitlement. Never reserve or replace the player's slot.
                _soloPending = UnityEngine.Object.Instantiate(_template, slot.transform.position, Quaternion.identity);
                _soloPending.transform.SetParent(FloatingOriginManager.instance.transform, true);
                _soloPendingUntil = Time.realtimeSinceStartup + 5f;
                return;
            }

            var item = _soloPending.GetComponent<ShipItemScroll>();
            if (!item || !item.itemRigidbodyC || !EnsureOwnLod(item))
            {
                if (Time.realtimeSinceStartup > _soloPendingUntil) { DisposePendingSolo(); _nextSoloAttempt = Time.realtimeSinceStartup + 2f; }
                return;
            }
            var save = _soloPending.GetComponent<SaveablePrefab>();
            try
            {
                // Recheck the slot and the native world at the mutation boundary.
                if (NetworkWorld || slot.currentItem || !save || save.instanceId != 0)
                    throw new InvalidOperationException("Solo starter belt changed before grant.");
                ConfigureNative(item, template: false);
                slot.InsertItem(item);
                if (slot.currentItem != item || item.GetCurrentInventorySlot() != slot.slotIndex)
                    throw new InvalidOperationException("Native belt placement did not complete.");
                save.RegisterToSave();
                SaveSoloMarker(); // Same synchronous native save cut as the item.
                _soloPending = null;
            }
            catch (Exception e)
            {
                HeraldChatPlugin.Log?.LogWarning("Herald Scroll solo starter: " + e.Message);
                if (slot.currentItem == item)
                {
                    try { slot.WithdrawItem(); } catch { slot.currentItem = null; }
                }
                if (save && save.instanceId != 0)
                {
                    try { save.Unregister(); }
                    catch (Exception unregister) { HeraldChatPlugin.Log?.LogError("Herald Scroll unregister: " + unregister.Message); }
                }
                DisposePendingSolo();
                _nextSoloAttempt = Time.realtimeSinceStartup + 2f;
                return;
            }
            // Cosmetic notification cannot undo committed native item + marker.
            HeraldScrollContent.NotifyAfterCommit(() => Notice(HeraldScrollContent.ReceivedToast),
                e => HeraldChatPlugin.Log?.LogWarning("Herald Scroll notice: " + e.Message));
        }

        private static GPButtonInventorySlot FindFreeBeltSlot()
        {
            var slots = GPButtonInventorySlot.inventorySlots;
            if (slots == null || slots.Length != 5) return null;
            for (int i = 0; i < slots.Length; i++)
                if (slots[i] == null || slots[i].slotIndex != i) return null; // native belt has not finished starting
            foreach (var slot in slots)
                if (!slot.currentItem) return slot;
            return null;
        }

        private static bool HasHeraldOnBelt()
        {
            var slots = GPButtonInventorySlot.inventorySlots;
            if (slots != null)
                foreach (var slot in slots)
                    if (slot && IsScroll(slot.currentItem)) return true;
            return false;
        }

        private static void SaveSoloMarker()
        {
            if (GameState.modData == null) GameState.modData = new Dictionary<string, string>(StringComparer.Ordinal);
            GameState.modData[HeraldScrollContent.SoloMarker] = HeraldScrollContent.Prefab.ToString(CultureInfo.InvariantCulture);
        }

        internal Dictionary<string, string> BeforeNativeLoad()
        {
            _nativeNewPending = false;
            DisposePendingSolo();
            _nextSoloAttempt = 0f;
            // Do not touch the live marker before native deserialization succeeds.
            return GameState.modData;
        }

        internal void AfterNativeLoad(Dictionary<string, string> previous, bool ranOriginal)
        {
            if (HeraldScrollContent.ClearRetainedMarkerAfterLoad(ranOriginal, ReferenceEquals(previous, GameState.modData)))
                GameState.modData?.Remove(HeraldScrollContent.SoloMarker);
        }

        internal void AfterStartNewGame(bool ranOriginal, bool wasPlaying)
        {
            // StartNewGame initiates a coroutine. The marker is cleared only
            // after it actually enters a playable native Solo world.
            if (!ranOriginal || wasPlaying) return;
            _nativeNewPending = true;
            DisposePendingSolo();
            _nextSoloAttempt = 0f;
        }
        private void DisposePendingSolo()
        {
            if (!_soloPending) { _soloPending = null; return; }
            var item = _soloPending.GetComponent<ShipItem>();
            if (item && item.itemRigidbodyC) UnityEngine.Object.Destroy(item.itemRigidbodyC.gameObject);
            UnityEngine.Object.Destroy(_soloPending);
            _soloPending = null;
        }
        private void Notice(string text, string detail = null)
        {
            if (_chatBridge != null && CoopModBridge.HasBridgeV2) _chatBridge.ShowToast(text);
            else if (NotificationUi.instance) NotificationUi.instance.ShowNotification(text);
            HeraldChatPlugin.Log?.LogInfo(detail ?? text);
        }

        private void SessionStarted(byte topology, uint local, Guid player, bool leader, bool authority)
        {
            if (topology != CoopModBridge.TopologyOffline && !_contentRequested)
                Notice(HeraldScrollContent.ContentModeOffToast, "Herald Scroll unavailable: catalog mode disabled (EnableScrollWorldContent=false). The WorldServer needs the matching world-content.v1.json catalog and all clients must enable content mode before starting. The game remains playable, but chat requires the standalone item.");
            else if (topology != CoopModBridge.TopologyOffline && !_contentBound)
                Notice(HeraldScrollContent.ContentUnavailableToast, "Herald Scroll: content mode enabled, but the local template could not bind. Check the matching catalog, template registration, and restart.");
        }

        private void Reset(string reason)
        {
            _networkNoticeShown = false;
            _nativeNewPending = false;
            DisposePendingSolo();
        }

        internal void Dispose()
        {
            if (_contentBridge != null) _contentBridge.SessionEnded -= Reset;
            if (_chatBridge != null) _chatBridge.SessionStarted -= SessionStarted;
            Reset("");
            if (Active == this) Active = null;
            // The registry holds our template for this process. Do not remove a
            // live prefab from a save directory; process restart is required to unload.
        }
    }
}
