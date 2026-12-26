#nullable disable
using System;

namespace SailwindHeraldChat.Core
{
    // Two exact reference pairs, one per local VR hand. No global collection
    // or Unity object equality: a destroyed item must not clear the other hand.
    internal sealed class HeraldHeldRollLeases<TItem, THand>
        where TItem : class where THand : class
    {
        internal const int Capacity = 2;
        private readonly TItem[] _items = new TItem[Capacity];
        private readonly THand[] _hands = new THand[Capacity];

        internal TItem ItemAt(int index) => _items[index];

        internal bool Contains(TItem item, THand hand)
        {
            if (ReferenceEquals(item, null) || ReferenceEquals(hand, null)) return false;
            for (int i = 0; i < Capacity; i++)
                if (ReferenceEquals(_items[i], item) && ReferenceEquals(_hands[i], hand)) return true;
            return false;
        }

        internal bool TrySet(TItem item, THand hand)
        {
            if (ReferenceEquals(item, null) || ReferenceEquals(hand, null)) return false;
            if (Contains(item, hand)) return true;
            // A transfer/replacement invalidates just the exact item or hand,
            // not the unrelated pair. Never evict another actual held pair.
            for (int i = 0; i < Capacity; i++)
                if (ReferenceEquals(_items[i], item) || ReferenceEquals(_hands[i], hand)) RemoveAt(i);
            for (int i = 0; i < Capacity; i++)
            {
                if (!ReferenceEquals(_items[i], null)) continue;
                _items[i] = item;
                _hands[i] = hand;
                return true;
            }
            return false;
        }

        internal void Remove(TItem item)
        {
            if (ReferenceEquals(item, null)) return;
            for (int i = 0; i < Capacity; i++)
                if (ReferenceEquals(_items[i], item)) RemoveAt(i);
        }

        internal void RemoveAt(int index)
        {
            _items[index] = null;
            _hands[index] = null;
        }

        internal void Clear()
        {
            for (int i = 0; i < Capacity; i++) RemoveAt(i);
        }
    }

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
        public const string ContentModeOffToast = "Herald Scroll unavailable.\nWorld content mode is off.";
        public const string ContentUnavailableToast = "Herald Scroll unavailable.\nCheck the catalog and restart.";
        public const string FullBeltToast = "Herald: free a belt slot, then rejoin.";
        public const string ReceivedToast = "Herald Scroll added to your belt.";

        public static bool IsOwnPrefab(int prefab, bool marker) => marker && prefab == Prefab;

        public static bool CanPreserveBeltPage(bool nativeBelt, bool otherNativeModal, bool externalModal) =>
            nativeBelt && !otherNativeModal && !externalModal;

        public static bool HoldsRollLease(bool exactItem, bool exactHand, bool currentlyHeld, bool playing, bool loading) =>
            exactItem && exactHand && currentlyHeld && playing && !loading;

        // A terminal reader release owns the old exact local hand only. Native
        // custody transitions, remote/free paper and a same-item rebind do not.
        public static bool ShouldRollTerminalHeldReader(bool ownedReader, bool exactHeld, bool vanillaTransfer, bool sameRebind)
            => ownedReader && exactHeld && !vanillaTransfer && !sameRebind;

        public static bool CanKeepSuspendedHeldVisual(bool exactHeld, bool validVisualLease)
            => exactHeld && validVisualLease;

        // A placed/dropped Herald has no native readable page. The desk chat is
        // a separate owner-local lease, not an open native page to replicate.
        // An unknown placement may be a not-yet-indexed remote hand: do not guess.
        public static bool KeepFreeNativePageClosed(bool standalone, bool localHand, bool knownPlacement, bool remoteHand) =>
            standalone && !localHand && knownPlacement && !remoteHand;

        // A shared physical page is independent of the local texture lease.
        // Old Co-op remains local-only, and a truly held local roll wins.
        public static bool ResolveScrollPresentation(bool incomingOpen, bool localRoll, bool sharedKnown,
            bool sharedOpen, bool legacyFreeClosed)
            => !localRoll && (sharedKnown ? sharedOpen : !legacyFreeClosed && incomingOpen);

        // Only a matching receipt of this local intent allows an interactive
        // reader to take input. Another sailor's open bit is just public art.
        public static bool CanCompleteSharedDeskIntent(bool exactItem, bool inReach, bool desiredOpen,
            bool acceptedOpen, bool sharedKnown, bool current, int receiptResult)
            => receiptResult == 2 && exactItem && inReach && sharedKnown && current && desiredOpen == acceptedOpen;

        public static int NextChannelTab(int current, bool allowCrew, bool reverse)
        {
            int count = allowCrew ? 3 : 2;
            current = Math.Max(0, Math.Min(current, count - 1));
            return (current + (reverse ? count - 1 : 1)) % count;
        }

        public static bool IsValidLodSize(float size) => size > 0f && !float.IsInfinity(size);

        // Native LOD uses the maximum local mesh axis. A belt-hidden transform
        // has scale zero, so world bounds cannot recover the physical mesh size.
        public static bool TryPlanLodRepair(float currentSize, float x, float y, float z,
            float cx, float cy, float cz, out float size)
        {
            size = 0f;
            if (IsValidLodSize(currentSize) || !Finite(x) || !Finite(y) || !Finite(z) ||
                x < 0f || y < 0f || z < 0f || !Finite(cx) || !Finite(cy) || !Finite(cz)) return false;
            size = Math.Max(x, Math.Max(y, z));
            return IsValidLodSize(size);
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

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


        // Solo issuance never runs in a borrowed/network world, including pending
        // admission and reconnect, and cannot mint again after the saved marker.
        public static bool CanIssueSolo(bool templateReady, bool networkWorld, bool issued, bool freeSlot) =>
            templateReady && !networkWorld && !issued && freeSlot;
    }
}
