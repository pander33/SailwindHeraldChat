using System;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;

namespace SailwindHeraldChat.Client
{
    /// <summary>
    /// Optional client-only projection seam for the currently leased desk scroll.
    /// No dependency on Co-op types, wire format, or ordinary held item capture.
    /// </summary>
    internal static class HeraldScrollCoopProjection
    {
        private const BindingFlags Methods = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        private static FieldInfo _hasScroll, _scrollOpen;
        private static bool _warned;

        internal static void TryInstall(Harmony harmony, ManualLogSource log)
        {
            if (harmony == null || !Chainloader.PluginInfos.TryGetValue("com.sailwind.coop", out var coop) ||
                coop.Instance == null) return;

            try
            {
                Assembly assembly = coop.Instance.GetType().Assembly;
                Type components = assembly.GetType("SailwindCoop.Sync.ItemComponents", throwOnError: false);
                Type details = assembly.GetType("SailwindCoop.Net.ItemDetails", throwOnError: false);
                if (components == null || details == null)
                {
                    log?.LogDebug("[HeraldChat] Co-op desk scroll projection seam is not available.");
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
                    log?.LogDebug("[HeraldChat] Co-op desk scroll projection seam has an unrecognized signature.");
                    return;
                }
                // Do not supply a capture override unless we can also observe
                // new base state for that same scroll as it is accepted.
                harmony.Patch(apply, postfix: Callback(nameof(AfterApply)));
                harmony.Patch(capture, postfix: Callback(nameof(AfterCapture)));
                log?.LogDebug("[HeraldChat] Co-op desk scroll projection seam installed.");
            }
            catch (Exception e)
            {
                log?.LogWarning("[HeraldChat] Optional Co-op desk scroll projection unavailable: " + e.Message);
            }
        }

        private static HarmonyMethod Callback(string name) =>
            new HarmonyMethod(typeof(HeraldScrollCoopProjection).GetMethod(name, Methods)) { priority = Priority.Last };

        private static void AfterApply(ShipItem __0, object __1)
        {
            try
            {
                var page = HeraldChatController.Active?.NativePageForCoopProjection;
                if (__0 is ShipItemScroll scroll && page != null && page.OwnsDeskPresentation(scroll) &&
                    __1 != null && _hasScroll.GetValue(__1) is bool has && has &&
                    _scrollOpen.GetValue(__1) is bool open)
                    page.ObserveVanillaDeskOpen(scroll, open);
            }
            catch (Exception e) { WarnOnce(e); }
        }

        private static void AfterCapture(ShipItem __0, object __1)
        {
            try
            {
                var page = HeraldChatController.Active?.NativePageForCoopProjection;
                if (__0 is ShipItemScroll scroll && page != null && page.OwnsDeskPresentation(scroll) &&
                    __1 != null && _hasScroll.GetValue(__1) is bool has && has)
                    _scrollOpen.SetValue(__1, page.VanillaDeskOpen);
            }
            catch (Exception e) { WarnOnce(e); }
        }

        private static void WarnOnce(Exception e)
        {
            if (_warned) return;
            _warned = true;
            HeraldChatPlugin.Log?.LogWarning("[HeraldChat] Optional Co-op desk scroll projection failed: " + e.Message);
        }
    }
}
