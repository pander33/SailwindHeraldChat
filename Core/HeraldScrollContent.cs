using System;

namespace SailwindHeraldChat.Core
{
    // Stable saved content identity. The optional chat API and its message schema
    // are intentionally independent of the opt-in world content registration.
    public static class HeraldScrollContent
    {
        public const string Guid = "com.pander33.sailwind.heraldchat.content";
        public const string Version = "1.0.0";
        public const int Prefab = 24640;
        public const int SourcePrefab = 91;
        public const int Capacity = 1;
        public const string Key = "herald-scroll";
        public const string SoloMarker = "sailwind.world-content.starter-belt.com.pander33.sailwind.heraldchat.content.herald-scroll";
        public const uint PrefabFingerprint = 0x418c2b69u;
        public const uint ConfigFingerprint = 0x418e40f0u;

        // The Co-op toast is only 380 pixels wide and shares a bounded 120-pixel
        // stack. Keep each message at two short lines; log setup detail separately.
        public const string LegacyToast = "Herald Scroll: catalog mode off.\nRight-click a manual for chat.";
        public const string ContentUnavailableToast = "Herald Scroll unavailable.\nCheck the catalog and restart.";
        public const string FullBeltToast = "Herald: free a belt slot, then rejoin.";
        public const string ReceivedToast = "Herald Scroll added to your belt.";

        public static bool IsOwnPrefab(int prefab, bool marker) => marker && prefab == Prefab;

        // Native LoadGame only replaces modData when the save actually has a
        // dictionary. A successful old-format load can retain the prior one.
        public static bool ClearRetainedMarkerAfterLoad(bool ranOriginal, bool sameDictionary) => ranOriginal && sameDictionary;
        public static bool ConfirmNewWorld(bool pending, bool playing, bool loading, bool network) =>
            pending && playing && !loading && !network;
        public static void NotifyAfterCommit(Action notify, Action<Exception> report)
        {
            try { notify?.Invoke(); }
            catch (Exception e) { try { report?.Invoke(e); } catch { } }
        }
        public static bool UseLegacyManual(bool contentRequested, bool inMultiplayer) => !contentRequested && inMultiplayer;

        // Solo issuance never runs in a borrowed/network world, including pending
        // admission and reconnect, and cannot mint again after the saved marker.
        public static bool CanIssueSolo(bool templateReady, bool networkWorld, bool issued, bool freeSlot) =>
            templateReady && !networkWorld && !issued && freeSlot;
    }
}
