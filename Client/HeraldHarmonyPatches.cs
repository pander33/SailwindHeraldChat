using System;
using System.Reflection;
using System.Collections.Generic;
using BepInEx.Logging;
using HarmonyLib;
using SailwindHeraldChat.ModBridge;

namespace SailwindHeraldChat.Client
{
    /// <summary>
    /// Installs Sailwind game Harmony patches for ShipItemScroll, ShipItemInkSet, GameInput,
    /// InventoryHotkeys, and ShipItem tracking. All handlers wrap exceptions defensively.
    /// </summary>
    internal static class HeraldHarmonyPatches
    {
        private static readonly FieldInfo NativeBeltInventory = AccessTools.Field(typeof(PlayerNeedsUI), "inventory");

        internal static bool IsNativeBeltOpen()
        {
            // In this native build inventoryActive is never assigned. ToggleInventory
            // sets the actual inventory Transform to one/zero synchronously.
            var needs = PlayerNeedsUI.instance;
            if (needs == null || !needs.IsActive() || !GameState.inCursorMenu || NativeBeltInventory == null) return false;
            try
            {
                var inventory = NativeBeltInventory.GetValue(needs) as UnityEngine.Transform;
                return inventory != null && inventory.localScale == UnityEngine.Vector3.one;
            }
            catch { return false; }
        }

        public static void Apply(Harmony harmony, ManualLogSource log)
        {
            if (harmony == null) return;
            int installed = 0;
            int total = 0;

            installed += TryPatch(harmony, log, ref total, typeof(SaveLoadManager), "LoadGame", new[] { typeof(int) },
                prefix: nameof(PreNativeLoad), postfix: nameof(PostNativeLoad));
            installed += TryPatch(harmony, log, ref total, typeof(StartMenu), "StartNewGame", Type.EmptyTypes,
                prefix: nameof(PreStartNewGame), postfix: nameof(PostStartNewGame));
            installed += TryPatch(harmony, log, ref total, typeof(PrefabsDirectory), "Start", Type.EmptyTypes,
                prefix: nameof(PrepareScrollDirectory), postfix: nameof(BindScrollDirectory));
            installed += TryPatch(harmony, log, ref total, typeof(ShipItemScroll), "OnLoad", Type.EmptyTypes,
                prefix: nameof(PreScrollLoad));
            installed += TryPatch(harmony, log, ref total, typeof(ShipItemScroll), "OnPickup", Type.EmptyTypes,
                postfix: nameof(PostScrollPickup));
            installed += TryPatch(harmony, log, ref total, typeof(ShipItemScroll), "OnDrop", Type.EmptyTypes,
                postfix: nameof(PostScrollDrop));
            installed += TryPatch(harmony, log, ref total, typeof(ShipItemScroll), "OnScroll", new[] { typeof(float) },
                prefix: nameof(PreScrollWheel));
            installed += TryPatch(harmony, log, ref total, typeof(ShipItem), "OnAltActivate", Type.EmptyTypes,
                prefix: nameof(PreShipItemAltActivate));
            installed += TryPatch(harmony, log, ref total, typeof(ShipItemInkSet), "AllowOnItemClick", new[] { typeof(GoPointerButton) },
                postfix: nameof(PostInkSetAllowOnItemClick));
            installed += TryPatch(harmony, log, ref total, typeof(ShipItem), "OnItemClick", new[] { typeof(PickupableItem) },
                prefix: nameof(PreShipItemOnItemClick));
            installed += TryPatch(harmony, log, ref total, typeof(PlayerNeedsUI), "Update", Type.EmptyTypes,
                prefix: nameof(PrePlayerNeedsUpdate));
            installed += TryPatch(harmony, log, ref total, typeof(GameInput), "GetKey", new[] { typeof(InputName) },
                prefix: nameof(PreGameInputBool));
            installed += TryPatch(harmony, log, ref total, typeof(GameInput), "GetKeyDown", new[] { typeof(InputName) },
                prefix: nameof(PreGameInputBool));
            installed += TryPatch(harmony, log, ref total, typeof(GameInput), "GetKeyUp", new[] { typeof(InputName) },
                prefix: nameof(PreGameInputBool));
            installed += TryPatch(harmony, log, ref total, typeof(GameInput), "GetScrollAxis", Type.EmptyTypes,
                prefix: nameof(PreGameInputScrollAxis));
            installed += TryPatch(harmony, log, ref total, typeof(MouseButtonPointer), "LateUpdate", Type.EmptyTypes,
                prefix: nameof(PreMouseButtonPointerLateUpdate));
            installed += TryPatch(harmony, log, ref total, typeof(GoPointer), "MainButtonDown", Type.EmptyTypes,
                prefix: nameof(PreGoPointerButtonDown));
            installed += TryPatch(harmony, log, ref total, typeof(GoPointer), "AltButtonDown", Type.EmptyTypes,
                prefix: nameof(PreGoPointerButtonDown), postfix: nameof(PostGoPointerAltButtonDown));
            installed += TryPatch(harmony, log, ref total, typeof(InventoryHotkeys), "Update", Type.EmptyTypes,
                prefix: nameof(PreInventoryHotkeysUpdate));
            installed += TryPatch(harmony, log, ref total, typeof(ShipItem), "AddLODGroup", Type.EmptyTypes,
                postfix: nameof(PostShipItemAddLodGroup));
            installed += TryPatch(harmony, log, ref total, typeof(ShipItem), "Awake", Type.EmptyTypes,
                postfix: nameof(PostShipItemAwake));
            installed += TryPatch(harmony, log, ref total, typeof(StartMenu), "LateUpdate", Type.EmptyTypes,
                prefix: nameof(PreStartMenuLateUpdate));

            log?.LogInfo("[HeraldChat] Game hooks installed: " + installed + "/" + total);
            CoopRuntimeInterop.InstallOptionalPatches(harmony, log);
            HeraldScrollCoopProjection.TryInstall(harmony, log);
        }

        private static int TryPatch(
            Harmony harmony,
            ManualLogSource log,
            ref int total,
            Type targetType,
            string methodName,
            Type[] paramTypes,
            string prefix = null,
            string postfix = null)
        {
            total++;
            try
            {
                MethodInfo method = AccessTools.Method(targetType, methodName, paramTypes);
                if (method == null)
                {
                    log?.LogWarning("[HeraldChat] Missing patch target: " + targetType.Name + "." + methodName);
                    return 0;
                }
                HarmonyMethod pre = prefix != null ? new HarmonyMethod(typeof(HeraldHarmonyPatches), prefix) : null;
                HarmonyMethod post = postfix != null ? new HarmonyMethod(typeof(HeraldHarmonyPatches), postfix) : null;
                harmony.Patch(method, prefix: pre, postfix: post);
                return 1;
            }
            catch (Exception e)
            {
                log?.LogWarning("[HeraldChat] Failed to patch " + targetType.Name + "." + methodName + ": " + e.Message);
                return 0;
            }
        }

        private static void PreNativeLoad(out Dictionary<string, string> __state)
        {
            __state = GameState.modData;
            try { __state = HeraldScrollCatalog.Active?.BeforeNativeLoad() ?? __state; }
            catch (Exception e) { HeraldChatPlugin.Log?.LogError("Herald Scroll load lifecycle: " + e.Message); }
        }

        private static void PostNativeLoad(Dictionary<string, string> __state, bool __runOriginal)
        {
            try { HeraldScrollCatalog.Active?.AfterNativeLoad(__state, __runOriginal); }
            catch (Exception e) { HeraldChatPlugin.Log?.LogError("Herald Scroll load lifecycle: " + e.Message); }
        }

        private static void PreStartNewGame(out bool __state) => __state = GameState.playing;

        private static void PostStartNewGame(bool __state, bool __runOriginal)
        {
            try { HeraldScrollCatalog.Active?.AfterStartNewGame(__runOriginal, __state); }
            catch (Exception e) { HeraldChatPlugin.Log?.LogError("Herald Scroll new world: " + e.Message); }
        }
        private static void PrepareScrollDirectory(PrefabsDirectory __instance)
        {
            try { HeraldScrollCatalog.Active?.PrepareDirectory(__instance); }
            catch (Exception e) { HeraldChatPlugin.Log?.LogError("Herald Scroll prefab: " + e.Message); }
        }

        internal static void BindScrollDirectory(PrefabsDirectory __instance)
        {
            try { HeraldScrollCatalog.Active?.BindDirectory(__instance); }
            catch (Exception e) { HeraldChatPlugin.Log?.LogError("Herald Scroll binding: " + e.Message); }
        }

        private static bool PreScrollLoad(ShipItemScroll __instance)
        {
            if (!HeraldScrollCatalog.IsScroll(__instance)) return true;
            try { HeraldScrollCatalog.Active?.Initialize(__instance); }
            catch (Exception e) { HeraldChatPlugin.Log?.LogError("Herald Scroll initialization: " + e.Message); }
            return false; // Never replace a custom page with tutorial instructions.
        }
        private static void PostShipItemAddLodGroup(ShipItem __instance)
        {
            try
            {
                if (HeraldScrollCatalog.IsScroll(__instance)) HeraldScrollCatalog.EnsureOwnLod(__instance);
            }
            catch (Exception e) { HeraldChatPlugin.Log?.LogWarning("Herald Scroll LOD: " + e.Message); }
        }

        private static void PostShipItemAwake(ShipItem __instance)
        {
            try { HeraldItemTracker.RegisterIfRelevant(__instance); }
            catch { }
        }

        private static void PostScrollPickup(ShipItemScroll __instance)
        {
            try
            {
                HeraldChatController ctrl = HeraldChatController.Active;
                if (ctrl != null) ctrl.OnScrollPickup(__instance);
            }
            catch (Exception e) { HeraldChatPlugin.Log?.LogWarning("[HeraldChat] PostScrollPickup: " + e.Message); }
        }

        private static void PostScrollDrop(ShipItemScroll __instance)
        {
            try
            {
                HeraldChatController ctrl = HeraldChatController.Active;
                if (ctrl != null) ctrl.OnScrollDrop(__instance);
            }
            catch (Exception e) { HeraldChatPlugin.Log?.LogWarning("[HeraldChat] PostScrollDrop: " + e.Message); }
        }

        private static bool PreScrollWheel(ShipItemScroll __instance, float __0)
        {
            try
            {
                HeraldChatController ctrl = HeraldChatController.Active;
                if (ctrl != null && ctrl.TryHandleScrollWheel(__instance, __0))
                    return false;
            }
            catch (Exception e) { HeraldChatPlugin.Log?.LogWarning("[HeraldChat] PreScrollWheel: " + e.Message); }
            return true;
        }

        private static bool PreShipItemAltActivate(ShipItem __instance)
        {
            bool recognized = false;
            try
            {
                if (!(__instance is ShipItemScroll scroll) || !HeraldScrollCatalog.IsScroll(scroll) || !scroll.sold)
                    return true;
                recognized = true;
                // This standalone item is never a vanilla manual. If Herald input
                // is temporarily unavailable do not fall through to native input.
                HeraldChatController.Active?.TryHandleScrollAltActivate(scroll);
                return false;
            }
            catch (Exception e) { HeraldChatPlugin.Log?.LogWarning("[HeraldChat] PreShipItemAltActivate: " + e.Message); }
            return !recognized;
        }

        private static void PostInkSetAllowOnItemClick(GoPointerButton __0, ref bool __result)
        {
            if (__result) return;
            try
            {
                if (__0 is ShipItemScroll scroll && HeraldScrollCatalog.IsScroll(scroll) && scroll.sold)
                {
                    HeraldChatController ctrl = HeraldChatController.Active;
                    if (ctrl != null && ctrl.CanAllowInkClickOnScroll())
                        __result = true;
                }
            }
            catch (Exception e) { HeraldChatPlugin.Log?.LogWarning("[HeraldChat] PostInkSetAllowOnItemClick: " + e.Message); }
        }

        private static bool PreShipItemOnItemClick(ShipItem __instance, PickupableItem __0, ref bool __result)
        {
            if (!(__instance is ShipItemScroll scroll) || !(__0 is ShipItemInkSet ink))
                return true;
            try
            {
                HeraldChatController ctrl = HeraldChatController.Active;
                if (ctrl != null && ctrl.TryHandleInkClickOnScroll(scroll, ink))
                {
                    __result = false;
                    return false;
                }
            }
            catch (Exception e) { HeraldChatPlugin.Log?.LogWarning("[HeraldChat] PreShipItemOnItemClick: " + e.Message); }
            return true;
        }

        private static void PrePlayerNeedsUpdate()
        {
            // Leave vanilla Inventory/Tab in control. If Herald owns typing or
            // cursor input, hand it back before PlayerNeedsUI queries GameInput.
            try
            {
                if (!UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Tab)) return;
                if (GameInput.GetKeyCode(InputName.Inventory, input2: false, controller: false) != UnityEngine.KeyCode.Tab &&
                    GameInput.GetKeyCode(InputName.Inventory, input2: true, controller: false) != UnityEngine.KeyCode.Tab) return;
                HeraldChatController.Active?.PrepareNativeBeltInput();
            }
            catch (Exception e) { HeraldChatPlugin.Log?.LogWarning("[HeraldChat] Belt input handoff: " + e.Message); }
        }

        private static bool PreGameInputBool(InputName __0, ref bool __result)
        {
            // Only the confirmed native inventory Tab query may pass through
            // the remaining pointer-release drain. All other gameplay inputs
            // (including mouse clicks) keep their existing capture policy.
            if (__0 == InputName.Inventory && HeraldChatController.Active?.AllowsNativeBeltInputThisFrame == true)
                return true;
            if (HeraldChatController.SuppressGameplayFast)
            {
                __result = false;
                return false;
            }
            if (HeraldChatController.IsRmbConsumedThisFrame())
            {
                switch (__0)
                {
                    case InputName.PickUp:
                    case InputName.Activate:
                    case InputName.Throw:
                    case InputName.RotateH:
                    case InputName.RotateV:
                    case InputName.ScrollUp:
                    case InputName.ScrollDown:
                    case InputName.Inventory:
                    case InputName.CameraMode:
                    case InputName.Hint:
                        __result = false;
                        return false;
                }
            }

            return true;
        }

        private static bool PreGameInputScrollAxis(ref float __result)
        {
            if (HeraldChatController.SuppressGameplayFast)
            {
                __result = 0f;
                return false;
            }
            return true;
        }

        private static bool PreMouseButtonPointerLateUpdate()
        {
            if (HeraldChatController.SuppressGameplayFast)
                return false;
            return true;
        }

        private static bool PreGoPointerButtonDown(ref bool __result)
        {
            if (HeraldChatController.SuppressGameplayFast || HeraldChatController.IsRmbConsumedThisFrame() || HeraldScrollCatalog.Active?.PreparingSoloGrant == true)
            {
                __result = false;
                return false;
            }
            return true;
        }

        private static bool PreInventoryHotkeysUpdate()
        {
            if (HeraldChatController.SuppressGameplayFast || HeraldScrollCatalog.Active?.PreparingSoloGrant == true) return false;
            return true;
        }

        private static void PostGoPointerAltButtonDown(GoPointer __instance, ref bool __result)
        {
            if (!__result) return;
            try
            {
                if (HeraldChatController.Active?.TryHandleDeskAltActivate(__instance) == true)
                    __result = false;
            }
            catch (Exception e) { HeraldChatPlugin.Log?.LogWarning("[HeraldChat] Desk scroll close: " + e.Message); }
        }

        private static bool PreStartMenuLateUpdate()
        {
            try
            {
                if ((UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Escape) ||
                     UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.F10) ||
                     UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.JoystickButton6)) &&
                    (HeraldChatController.IsComposingFast ||
                     HeraldChatController.IsEscapeConsumedThisFrame()))
                {
                    return false;
                }
            }
            catch (Exception e) { HeraldChatPlugin.Log?.LogWarning("[HeraldChat] PreStartMenuLateUpdate: " + e.Message); }
            return true;
        }
    }
}
