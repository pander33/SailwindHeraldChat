using System;
using System.Reflection;
using System.Collections;
using SailwindHeraldChat.Core;
using SailwindCoop.ModBridge;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;

namespace SailwindHeraldChat.Client
{
    /// <summary>
    /// Optional client-only projection seams for exact desk and locally rolled held Herald items.
    /// No compile-time dependency on Co-op types and no change to the wire format or ordinary item capture.
    /// </summary>
    internal static class HeraldScrollCoopProjection
    {
        private const BindingFlags Methods = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        private static FieldInfo _hasScroll, _scrollOpen;
        private static PropertyInfo _itemSyncInstance;
        private static MethodInfo _notifyItemStateChanged, _isRemoteInHand, _tryGetSharedGround, _requestSharedGround, _sharedGroundAvailability, _sharedGroundResult;
        private static FieldInfo _byItem;
        private static bool _warned;

        internal static void TryInstall(Harmony harmony, ManualLogSource log)
        {
            if (harmony == null || !Chainloader.PluginInfos.TryGetValue("com.sailwind.coop", out var coop) ||
                coop.Instance == null) return;

            try
            {
                Assembly assembly = coop.Instance.GetType().Assembly;
                Type itemSync = assembly.GetType("SailwindCoop.Sync.ItemSync", throwOnError: false);
                var instance = itemSync?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
                var notify = itemSync?.GetMethod("NotifyItemStateChanged", BindingFlags.Public | BindingFlags.Instance,
                    null, new[] { typeof(ShipItem), typeof(string) }, null);
                if (instance?.PropertyType == itemSync && notify?.ReturnType == typeof(void))
                {
                    _itemSyncInstance = instance;
                    _notifyItemStateChanged = notify;
                }
                // The native held field is null on other players' visual
                // replicas. Only the exact indexed ItemSync entry can answer
                // whether this is truly free paper or an accepted remote hand.
                var remote = itemSync?.GetMethod("IsRemoteInHand", BindingFlags.NonPublic | BindingFlags.Instance,
                    null, new[] { typeof(ShipItem) }, null);
                var byItem = itemSync?.GetField("_byItem", BindingFlags.NonPublic | BindingFlags.Instance);
                if (instance?.PropertyType == itemSync && remote?.ReturnType == typeof(bool) &&
                    byItem != null && typeof(IDictionary).IsAssignableFrom(byItem.FieldType))
                {
                    _itemSyncInstance = instance;
                    _isRemoteInHand = remote;
                    _byItem = byItem;
                }
                var getGround = itemSync?.GetMethod("TryGetWorldContentScrollPresentation", BindingFlags.Public | BindingFlags.Instance,
                    null, new[] { typeof(ShipItem), typeof(bool).MakeByRefType() }, null);
                var requestGround = itemSync?.GetMethod("RequestWorldContentScrollPresentationWithToken", BindingFlags.Public | BindingFlags.Instance,
                    null, new[] { typeof(ShipItem), typeof(bool) }, null);
                var availability = itemSync?.GetMethod("GetWorldContentScrollPresentationAvailability", BindingFlags.Public | BindingFlags.Instance,
                    null, new[] { typeof(ShipItem) }, null);
                var result = itemSync?.GetMethod("GetWorldContentScrollPresentationRequestResult", BindingFlags.Public | BindingFlags.Instance,
                    null, new[] { typeof(ShipItem), typeof(ulong) }, null);
                if (instance?.PropertyType == itemSync && getGround?.ReturnType == typeof(bool) &&
                    availability?.ReturnType == typeof(int))
                {
                    _itemSyncInstance = instance;
                    _tryGetSharedGround = getGround;
                    _sharedGroundAvailability = availability;
                    // Intermediate builds can still project accepted passive
                    // art, but never speculate a local interactive lease.
                    if (requestGround?.ReturnType == typeof(ulong) && result?.ReturnType == typeof(int))
                    {
                        _requestSharedGround = requestGround;
                        _sharedGroundResult = result;
                    }
                }
                Type components = assembly.GetType("SailwindCoop.Sync.ItemComponents", throwOnError: false);
                Type details = assembly.GetType("SailwindCoop.Net.ItemDetails", throwOnError: false);
                if (components == null || details == null)
                {
                    log?.LogDebug("[HeraldChat] Co-op Herald scroll projection seam is not available.");
                    return;
                }
                Type[] signature = { typeof(ShipItem), details };
                MethodInfo capture = components.GetMethod("CaptureInstruments", Methods, null, signature, null);
                MethodInfo apply = components.GetMethod("ApplyInstruments", Methods, null, signature, null);
                _hasScroll = details.GetField("HasScroll", BindingFlags.Public | BindingFlags.Instance);
                _scrollOpen = details.GetField("ScrollOpen", BindingFlags.Public | BindingFlags.Instance);
                if (capture?.ReturnType != typeof(void) || apply?.ReturnType != typeof(void) ||
                    _hasScroll?.FieldType != typeof(bool) || _scrollOpen?.FieldType != typeof(bool) || _scrollOpen.IsInitOnly)
                {
                    log?.LogDebug("[HeraldChat] Co-op Herald scroll projection seam has an unrecognized signature.");
                    return;
                }
                // Do not supply a capture override unless we can also observe
                // new base state for that same scroll as it is accepted.
                // CompleteScrollLoad also calls this exact method directly;
                // an ApplyInstruments postfix alone misses the delayed open.
                MethodInfo nativeScroll = components.GetMethod("ApplyNativeScroll", Methods, null,
                    new[] { typeof(ShipItemScroll), typeof(int), typeof(bool) }, null);
                if (nativeScroll?.ReturnType == typeof(void))
                    harmony.Patch(nativeScroll, prefix: _isRemoteInHand != null ? Callback(nameof(BeforeNativeScroll)) : null,
                        postfix: Callback(nameof(AfterNativeScroll)));
                harmony.Patch(apply, postfix: Callback(nameof(AfterApply)));
                harmony.Patch(capture, postfix: Callback(nameof(AfterCapture)));
                log?.LogDebug("[HeraldChat] Co-op Herald scroll projection seam installed.");
            }
            catch (Exception e)
            {
                log?.LogWarning("[HeraldChat] Optional Co-op Herald scroll projection unavailable: " + e.Message);
            }
        }

        private static HarmonyMethod Callback(string name) =>
            new HarmonyMethod(typeof(HeraldScrollCoopProjection).GetMethod(name, Methods)) { priority = Priority.Last };

        private static bool TryRemoteInHand(ShipItemScroll scroll, out bool remote)
        {
            remote = false;
            if (!CoopModBridge.IsInSession || !HeraldScrollCatalog.IsScroll(scroll) ||
                _isRemoteInHand == null || _byItem == null || _itemSyncInstance == null) return false;
            try
            {
                var sync = _itemSyncInstance.GetValue(null, null);
                if (sync == null || !(_byItem.GetValue(sync) is IDictionary items) || !items.Contains(scroll))
                    return false;
                if (!(_isRemoteInHand.Invoke(sync, new object[] { scroll }) is bool held)) return false;
                remote = held;
                return true;
            }
            catch (Exception e) { WarnOnce(e); return false; }
        }

        internal static bool IsRemoteInHand(ShipItemScroll scroll) => TryRemoteInHand(scroll, out bool remote) && remote;

        // Optional tri-state from Co-op: 0=legacy, 1=temporarily blocked,
        // 2=ready. After negotiation, an unavailable API instance/exception
        // is not evidence that local-only opening is safe.
        internal static int SharedGroundAvailability(ShipItemScroll scroll)
        {
            if (!CoopModBridge.IsInSession || !HeraldScrollCatalog.IsScroll(scroll) ||
                _sharedGroundAvailability == null || _itemSyncInstance == null) return 0;
            try
            {
                var sync = _itemSyncInstance.GetValue(null, null);
                if (sync != null && _sharedGroundAvailability.Invoke(sync, new object[] { scroll }) is int state &&
                    state >= 0 && state <= 2)
                    return state == 2 && (_requestSharedGround == null || _sharedGroundResult == null) ? 1 : state;
            }
            catch (Exception ex) { WarnOnce(ex); }
            return 1;
        }

        internal static bool TryGetSharedGround(ShipItemScroll scroll, out bool open)
        {
            open = false;
            if (!CoopModBridge.IsInSession || !HeraldScrollCatalog.IsScroll(scroll) ||
                _tryGetSharedGround == null || _itemSyncInstance == null) return false;
            try
            {
                var sync = _itemSyncInstance.GetValue(null, null);
                var args = new object[] { scroll, false };
                if (sync == null || !(_tryGetSharedGround.Invoke(sync, args) is bool known) || !known) return false;
                open = args[1] is bool value && value;
                return true;
            }
            catch (Exception ex) { WarnOnce(ex); return false; }
        }

        internal static int SharedGroundRequestResult(ShipItemScroll scroll, ulong token)
        {
            if (token == 0 || _sharedGroundResult == null || _itemSyncInstance == null) return 0;
            try
            {
                var sync = _itemSyncInstance.GetValue(null, null);
                return sync != null && _sharedGroundResult.Invoke(sync, new object[] { scroll, token }) is int result &&
                    result >= 0 && result <= 3 ? result : 0;
            }
            catch (Exception ex) { WarnOnce(ex); return 0; }
        }

        internal static ulong RequestSharedGround(ShipItemScroll scroll, bool open)
        {
            if (SharedGroundAvailability(scroll) != 2 || !TryGetSharedGround(scroll, out _)) return 0;
            try
            {
                var sync = _itemSyncInstance.GetValue(null, null);
                return sync != null && _requestSharedGround.Invoke(sync, new object[] { scroll, open }) is ulong token ? token : 0;
            }
            catch (Exception ex) { WarnOnce(ex); return 0; }
        }

        private static bool ShouldKeepFreeNativeClosed(ShipItemScroll scroll, HeraldChatController controller)
        {
            bool standalone = HeraldScrollCatalog.IsScroll(scroll);
            if (!standalone || controller == null) return false;
            bool known = TryRemoteInHand(scroll, out bool remote);
            return HeraldScrollContent.KeepFreeNativePageClosed(standalone, controller.IsExactLocalHeld(scroll), known, remote);
        }

        private static void BeforeNativeScroll(ShipItemScroll __0, ref bool __2)
        {
            try
            {
                // Filter only the bool argument of this native rendering call.
                // Never rewrite the ItemDetails or authority's accepted state.
                var controller = HeraldChatController.Active;
                // The deferred native callback never invokes AfterApply. Hand
                // takeover must retire the desk lease before writing this pose.
                if (controller != null && IsRemoteInHand(__0))
                    controller.ReleaseRemoteDesk(__0);
                bool shared = TryGetSharedGround(__0, out bool acceptedOpen);
                __2 = HeraldScrollContent.ResolveScrollPresentation(__2, controller?.OwnsRolledHeld(__0) == true,
                    shared, acceptedOpen, ShouldKeepFreeNativeClosed(__0, controller));
                if (shared && !__2) controller?.ReleaseSharedDesk(__0);
                else if (!shared) controller?.ReleaseRetiredSharedDesk(__0);
            }
            catch (Exception e) { WarnOnce(e); }
        }

        private static void AfterNativeScroll(ShipItemScroll __0, bool __2)
        {
            try
            {
                if (!HeraldScrollCatalog.IsScroll(__0)) return;
                var controller = HeraldChatController.Active;
                // CompleteScrollLoad can bypass AfterApply. Remember the
                // actual accepted shared bit, not the pre-load visual baseline.
                if (controller != null && TryGetSharedGround(__0, out bool acceptedOpen))
                    controller.NativePageForCoopProjection.ObserveSharedDeskOpen(__0, acceptedOpen);
                if (__2) controller?.ReapplyObserverPage(__0);
                else controller?.ReleaseObserverPage(__0);
            }
            catch (Exception e) { WarnOnce(e); }
        }

        private static void AfterApply(ShipItem __0, object __1)
        {
            try
            {
                var controller = HeraldChatController.Active;
                if (!(__0 is ShipItemScroll scroll) || !HeraldScrollCatalog.IsScroll(scroll) ||
                    controller == null || __1 == null || !(_hasScroll.GetValue(__1) is bool has) ||
                    !has || !(_scrollOpen.GetValue(__1) is bool open)) return;
                var page = controller.NativePageForCoopProjection;
                bool shared = TryGetSharedGround(scroll, out bool acceptedOpen);
                bool freeClosed = ShouldKeepFreeNativeClosed(scroll, controller);
                bool physicalOpen = HeraldScrollContent.ResolveScrollPresentation(open, controller.OwnsRolledHeld(scroll),
                    shared, acceptedOpen, freeClosed);
                if (IsRemoteInHand(scroll))
                    controller.ReleaseRemoteDesk(scroll);
                else if (shared && !physicalOpen)
                {
                    controller.ReleaseSharedDesk(scroll);
                    HeraldScrollCatalog.RollClosed(scroll);
                }
                else if (!shared && controller.ReleaseRetiredSharedDesk(scroll))
                    HeraldScrollCatalog.RollClosed(scroll);
                else if (page.OwnsDeskPresentation(scroll))
                {
                    if (shared) page.ObserveSharedDeskOpen(scroll, acceptedOpen);
                    else page.ObserveVanillaDeskOpen(scroll, physicalOpen);
                }
                else if (freeClosed && !shared)
                    HeraldScrollCatalog.RollClosed(scroll);
                if (!physicalOpen) controller.ReleaseObserverPage(scroll);
                // Accepted state may be from before the local held RMB or
                // native drop. Repair geometry without transmitting any state.
                if (open) controller.ReassertRolledHeld(scroll);
            }
            catch (Exception e) { WarnOnce(e); }
        }

        private static void AfterCapture(ShipItem __0, object __1)
        {
            try
            {
                var controller = HeraldChatController.Active;
                if (!(__0 is ShipItemScroll scroll) || !HeraldScrollCatalog.IsScroll(scroll) ||
                    controller == null || __1 == null || !(_hasScroll.GetValue(__1) is bool has) || !has) return;
                var page = controller.NativePageForCoopProjection;
                if (controller.OwnsRolledHeld(scroll))
                    _scrollOpen.SetValue(__1, false);
                else if (TryGetSharedGround(scroll, out bool sharedOpen))
                    _scrollOpen.SetValue(__1, sharedOpen);
                else if (ShouldKeepFreeNativeClosed(scroll, controller))
                    _scrollOpen.SetValue(__1, false);
                else if (page.OwnsDeskPresentation(scroll) && !IsRemoteInHand(scroll))
                    _scrollOpen.SetValue(__1, page.VanillaDeskOpen);
            }
            catch (Exception e) { WarnOnce(e); }
        }

        internal static void NotifyHeldChange(ShipItemScroll scroll, string reason)
        {
            // Exactly once on explicit local roll/unroll. The existing ItemSync
            // sender performs session/authority/suppression checks and uses the
            // ordinary reliable State request, not a new RPC.
            if (!HeraldScrollCatalog.IsScroll(scroll) || scroll.held == null || scroll.held.GetHeldItem() != scroll ||
                _itemSyncInstance == null || _notifyItemStateChanged == null) return;
            try
            {
                object instance = _itemSyncInstance.GetValue(null, null);
                if (instance != null) _notifyItemStateChanged.Invoke(instance, new object[] { scroll, reason });
            }
            catch (Exception e) { WarnOnce(e); }
        }
        private static void WarnOnce(Exception e)
        {
            if (_warned) return;
            _warned = true;
            HeraldChatPlugin.Log?.LogWarning("[HeraldChat] Optional Co-op Herald scroll projection failed: " + e.Message);
        }
    }
}
