using System;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindHeraldChat.Client
{
    /// <summary>
    /// Tracks active Herald-relevant ShipItems (scrolls, ink sets, totems) via ShipItem.Awake
    /// postfixes with lazy scene seeding, avoiding per-tick FindObjectsOfType scans.
    /// </summary>
    internal static class HeraldItemTracker
    {
        private static readonly HashSet<ShipItem> RelevantItems = new HashSet<ShipItem>();
        private static readonly Predicate<ShipItem> IsDestroyed = item => item == null;
        private static bool _seeded;

        public static void RegisterIfRelevant(ShipItem item)
        {
            if (item == null) return;
            if (HeraldScrollCatalog.IsChatSurface(item) || item is ShipItemInkSet || item is ShipItemTotem)
                RelevantItems.Add(item);
        }

        public static void InvalidateSeed()
        {
            _seeded = false;
            RelevantItems.RemoveWhere(IsDestroyed);
        }

        public static void Clear()
        {
            RelevantItems.Clear();
            _seeded = false;
        }

        public static void SnapshotRelevant(List<ShipItem> dest)
        {
            dest.Clear();
            EnsureSeeded();
            RelevantItems.RemoveWhere(IsDestroyed);
            foreach (ShipItem item in RelevantItems)
            {
                if (item != null && item.gameObject.activeInHierarchy)
                    dest.Add(item);
            }
        }

        private static void EnsureSeeded()
        {
            if (_seeded) return;
            _seeded = true;
            try
            {
                ShipItemScroll[] scrolls = UnityEngine.Object.FindObjectsOfType<ShipItemScroll>();
                for (int i = 0; i < scrolls.Length; i++) RegisterIfRelevant(scrolls[i]);
                ShipItemInkSet[] inks = UnityEngine.Object.FindObjectsOfType<ShipItemInkSet>();
                for (int i = 0; i < inks.Length; i++) RegisterIfRelevant(inks[i]);
                ShipItemTotem[] totems = UnityEngine.Object.FindObjectsOfType<ShipItemTotem>();
                for (int i = 0; i < totems.Length; i++) RegisterIfRelevant(totems[i]);
            }
            catch { }
        }
    }
}
