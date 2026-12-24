using System;
using System.Reflection;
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
        private static MethodInfo _notifyItemStateChanged;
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

        private static void AfterApply(ShipItem __0, object __1)
        {
            try
            {
                var controller = HeraldChatController.Active;
                if (!(__0 is ShipItemScroll scroll) || controller == null || __1 == null ||
                    !(_hasScroll.GetValue(__1) is bool has) || !has || !(_scrollOpen.GetValue(__1) is bool open)) return;
                var page = controller.NativePageForCoopProjection;
                if (page.OwnsDeskPresentation(scroll)) page.ObserveVanillaDeskOpen(scroll, open);
                // Accepted state may still be from before the local held RMB.
                // Repair geometry only, never transmit in response to an apply.
                if (open) controller.ReassertRolledHeld(scroll);
            }
            catch (Exception e) { WarnOnce(e); }
        }

        private static void AfterCapture(ShipItem __0, object __1)
        {
            try
            {
                var controller = HeraldChatController.Active;
                if (!(__0 is ShipItemScroll scroll) || controller == null || __1 == null ||
                    !(_hasScroll.GetValue(__1) is bool has) || !has) return;
                var page = controller.NativePageForCoopProjection;
                if (page.OwnsDeskPresentation(scroll)) _scrollOpen.SetValue(__1, page.VanillaDeskOpen);
                else if (controller.OwnsRolledHeld(scroll)) _scrollOpen.SetValue(__1, false);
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
