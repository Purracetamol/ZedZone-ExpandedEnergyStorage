using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace ExpandedEnergyStorage
{
    internal enum ExpandedSlotKind
    {
        None = 0,
        Battery = 1,
        Solar = 2
    }

    internal static class DualSlotManager
    {
        private const string BatteryInvTag = "__EES_BATTERY__";
        private const string SolarInvTag = "__EES_SOLAR__";

        // Runtime tracking by inventoryId / pointer hash so PassesFeatureLimit is O(1).
        private static readonly HashSet<IntPtr> _batteryInvPtrs = new HashSet<IntPtr>();
        private static readonly HashSet<IntPtr> _solarInvPtrs = new HashSet<IntPtr>();
        private static readonly Dictionary<IntPtr, TerrainObject> _invOwnerMap = new Dictionary<IntPtr, TerrainObject>();

        private static float _lastOpenUiRefreshTime;

        public static ExpandedSlotKind GetSlotKind(InventoryData inv)
        {
            if (inv == null) return ExpandedSlotKind.None;

            IntPtr ptr = inv.Pointer;
            if (_batteryInvPtrs.Contains(ptr)) return ExpandedSlotKind.Battery;
            if (_solarInvPtrs.Contains(ptr)) return ExpandedSlotKind.Solar;

            // Fallback check by persisted inventoryId tag (survives save/load before live object init).
            string id = inv.inventoryId;
            if (!string.IsNullOrEmpty(id))
            {
                if (id.StartsWith(BatteryInvTag, StringComparison.Ordinal))
                {
                    _batteryInvPtrs.Add(ptr);
                    return ExpandedSlotKind.Battery;
                }
                if (id.StartsWith(SolarInvTag, StringComparison.Ordinal))
                {
                    _solarInvPtrs.Add(ptr);
                    return ExpandedSlotKind.Solar;
                }
            }

            return ExpandedSlotKind.None;
        }

        public static void EnsureDualInventories(TerrainObject_Production_EnergyStorage storage)
        {
            if (storage == null || !ModConstants.IsExpandedStorage(storage)) return;
            var tod = storage.objectData;
            if (tod == null) return;

            var pd = tod.productionData;
            EnsureDualInventories(tod, pd, storage);
        }

        public static void EnsureDualInventories(TerrainObjectData tod, ProductionData pd, TerrainObject ownerObj = null)
        {
            if (tod == null && pd == null) return;
            if (tod != null && !ModConstants.IsExpandedStorage(tod)) return;
            if (tod == null && pd != null && !ModConstants.IsExpandedStorage(pd)) return;

            var cfg = ExpandedEnergyStoragePlugin.Settings;
            int batW = Mathf.Clamp(cfg.BatterySlotWidth.Value, 3, 24);
            int batH = Mathf.Clamp(cfg.BatterySlotHeight.Value, 2, 24);
            int solW = Mathf.Clamp(cfg.SolarSlotWidth.Value, 3, 24);
            int solH = Mathf.Clamp(cfg.SolarSlotHeight.Value, 2, 24);

            // 1. Resolve or create Battery Slot (inventoryData / productionData.inventoryData1)
            InventoryData batInv = tod?.inventoryData ?? pd?.inventoryData1;
            if (batInv == null)
            {
                batInv = CreateInventory(batW, batH, BatteryInvTag, ModConstants.L("电池槽", "Battery Slot"), isBatterySlot: true);
            }
            else
            {
                ConfigureExistingInventory(batInv, batW, batH, BatteryInvTag, ModConstants.L("电池槽", "Battery Slot"), isBatterySlot: true);
            }

            // 2. Resolve or create Solar Slot (inventoryData2 / productionData.inventoryData2)
            InventoryData solInv = tod?.inventoryData2 ?? pd?.inventoryData2;
            if (solInv == null)
            {
                solInv = CreateInventory(solW, solH, SolarInvTag, ModConstants.L("太阳能板槽", "Solar Panel Slot"), isBatterySlot: false);
            }
            else
            {
                ConfigureExistingInventory(solInv, solW, solH, SolarInvTag, ModConstants.L("太阳能板槽", "Solar Panel Slot"), isBatterySlot: false);
            }

            // Keep TerrainObjectData and ProductionData pointing to the exact same live InventoryData instances.
            if (tod != null)
            {
                tod.inventoryData = batInv;
                tod.inventoryData2 = solInv;
            }
            if (pd != null)
            {
                pd.inventoryData1 = batInv;
                pd.inventoryData2 = solInv;
            }

            _batteryInvPtrs.Add(batInv.Pointer);
            _solarInvPtrs.Add(solInv.Pointer);
            if (ownerObj != null)
            {
                _invOwnerMap[batInv.Pointer] = ownerObj;
                _invOwnerMap[solInv.Pointer] = ownerObj;
            }
        }

        public static InventoryData GetBatteryInventory(ProductionData pd)
        {
            if (pd == null) return null;
            if (pd.inventoryData1 != null) return pd.inventoryData1;
            if (pd.terrainObjectDataTemp != null && pd.terrainObjectDataTemp.inventoryData != null)
            {
                pd.inventoryData1 = pd.terrainObjectDataTemp.inventoryData;
                return pd.inventoryData1;
            }
            return null;
        }

        public static InventoryData GetSolarInventory(ProductionData pd)
        {
            if (pd == null) return null;
            if (pd.inventoryData2 != null) return pd.inventoryData2;
            if (pd.terrainObjectDataTemp != null && pd.terrainObjectDataTemp.inventoryData2 != null)
            {
                pd.inventoryData2 = pd.terrainObjectDataTemp.inventoryData2;
                return pd.inventoryData2;
            }
            return null;
        }

        public static void OpenSlotPanel(TerrainObject_Production_EnergyStorage storage, ExpandedSlotKind kind)
        {
            if (storage == null || storage.objectData == null || !storage.objectData.craftFinishFlag) return;
            EnsureDualInventories(storage);

            var tod = storage.objectData;
            var pd = tod.productionData;
            var inv = kind == ExpandedSlotKind.Battery ? tod.inventoryData : tod.inventoryData2;
            if (inv == null) return;

            try
            {
                if (PlayerPanel.instance != null)
                    PlayerPanel.instance.OpenPanel();

                if (LootInventoryPanel.instance != null)
                {
                    string title = BuildSlotWindowTitle(pd, kind);
                    LootInventoryPanel.instance.OpenPanel(inv, title, null);
                }
            }
            catch (Exception ex)
            {
                ExpandedEnergyStoragePlugin.LogSource?.LogError($"[DualSlot] Failed to open {kind} slot: {ex}");
            }
        }

        public static string BuildSlotWindowTitle(ProductionData pd, ExpandedSlotKind kind)
        {
            var stats = PowerEngine.ComputeStats(pd);
            if (kind == ExpandedSlotKind.Battery)
            {
                string label = ModConstants.L("扩展储能 - 电池槽", "Expanded Storage - Batteries");
                return $"{label} [{Mathf.RoundToInt(stats.TotalStoredWh)}/{Mathf.RoundToInt(stats.TotalCapacityWh)}Wh]";
            }
            else
            {
                string label = ModConstants.L("扩展储能 - 太阳能板槽", "Expanded Storage - Solar Panels");
                return $"{label} [{Mathf.RoundToInt(stats.CurrentSolarWatts)}/{Mathf.RoundToInt(stats.SolarPeakWatts)}W | {stats.SolarCount}]";
            }
        }

        public static void NotifySlotVisualsIfOpen(ProductionData pd, bool force = false)
        {
            try
            {
                if (LootInventoryPanel.instance == null) return;
                var openInv = LootInventoryPanel.CurrentOpenInventoryData;
                if (openInv == null) return;

                var batInv = GetBatteryInventory(pd);
                var solInv = GetSolarInventory(pd);
                ExpandedSlotKind openKind = ExpandedSlotKind.None;
                if (batInv != null && openInv.Pointer == batInv.Pointer)
                    openKind = ExpandedSlotKind.Battery;
                else if (solInv != null && openInv.Pointer == solInv.Pointer)
                    openKind = ExpandedSlotKind.Solar;

                if (openKind == ExpandedSlotKind.None) return;

                float now = Time.realtimeSinceStartup;
                if (!force && now - _lastOpenUiRefreshTime < 0.6f)
                    return;

                _lastOpenUiRefreshTime = now;
                LootInventoryPanel.SetTitleIfShowing(openInv, BuildSlotWindowTitle(pd, openKind));
                LootInventoryPanel.instance.Refresh();
            }
            catch
            {
                // Ignore UI refresh errors during scene teardown.
            }
        }

        public static void OnSlotContentChanged(InventoryData inv)
        {
            if (inv == null) return;
            if (!_invOwnerMap.TryGetValue(inv.Pointer, out var owner) || owner == null) return;

            try
            {
                var storage = owner.TryCast<TerrainObject_Production_EnergyStorage>();
                if (storage != null)
                {
                    PowerEngine.RefreshSolarEnvironment(storage);
                    storage.RefreshChargeVisual();
                    if (storage.objectData != null && storage.objectData.productionData != null)
                    {
                        NotifySlotVisualsIfOpen(storage.objectData.productionData, force: true);
                    }
                }
                ProductionManager.MarkElectricGridDirty();
            }
            catch
            {
                // Best effort sync.
            }
        }

        private static InventoryData CreateInventory(int w, int h, string idPrefix, string title, bool isBatterySlot)
        {
            var inv = new InventoryData();
            inv.inventoryId = idPrefix + Guid.NewGuid().ToString("N");
            inv.inventorySizeX = w;
            inv.inventorySizeY = h;
            inv.itemList = new Il2CppSystem.Collections.Generic.List<ItemData>();
            inv.disableStack = true;
            inv.inspected = true;
            inv.inventoryTitleName = title;
            if (isBatterySlot)
            {
                inv.itemFeatureLimit = new Il2CppSystem.Collections.Generic.List<ItemFeatureType>();
                inv.itemFeatureLimit.Add(ItemFeatureType.Battery);
            }
            else
            {
                inv.itemFeatureLimit = new Il2CppSystem.Collections.Generic.List<ItemFeatureType>();
            }
            return inv;
        }

        private static void ConfigureExistingInventory(InventoryData inv, int targetW, int targetH, string idPrefix, string title, bool isBatterySlot)
        {
            if (string.IsNullOrEmpty(inv.inventoryId) || !inv.inventoryId.StartsWith(idPrefix, StringComparison.Ordinal))
                inv.inventoryId = idPrefix + Guid.NewGuid().ToString("N");

            // Never shrink below current size if items exist (protects save items from clipping out of bounds).
            if (inv.inventorySizeX < targetW) inv.inventorySizeX = targetW;
            if (inv.inventorySizeY < targetH) inv.inventorySizeY = targetH;
            if (inv.itemList == null || inv.itemList.Count == 0)
            {
                inv.inventorySizeX = targetW;
                inv.inventorySizeY = targetH;
            }

            inv.disableStack = true;
            inv.inspected = true;
            inv.inventoryTitleName = title;
            if (isBatterySlot)
            {
                if (inv.itemFeatureLimit == null)
                    inv.itemFeatureLimit = new Il2CppSystem.Collections.Generic.List<ItemFeatureType>();
                bool hasBat = false;
                for (int i = 0; i < inv.itemFeatureLimit.Count; i++)
                {
                    if (inv.itemFeatureLimit[i] == ItemFeatureType.Battery) { hasBat = true; break; }
                }
                if (!hasBat) inv.itemFeatureLimit.Add(ItemFeatureType.Battery);
            }
        }
    }

    [HarmonyPatch]
    internal static class DualSlotStoragePatches
    {
        // ------------------------------------------------------------------
        // 1. Initialize & Maintain Dual Inventories
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(TerrainObject_Production_EnergyStorage), nameof(TerrainObject_Production_EnergyStorage.Init))]
        [HarmonyPostfix]
        public static void EnergyStorage_Init_Postfix(TerrainObject_Production_EnergyStorage __instance)
        {
            if (!ModConstants.IsExpandedStorage(__instance)) return;
            DualSlotManager.EnsureDualInventories(__instance);
            PowerEngine.RefreshSolarEnvironment(__instance);
        }

        [HarmonyPatch(typeof(TerrainObject_Production_EnergyStorage), nameof(TerrainObject_Production_EnergyStorage.OnInit_ProductionObject))]
        [HarmonyPostfix]
        public static void EnergyStorage_OnInitProduction_Postfix(TerrainObject_Production_EnergyStorage __instance)
        {
            if (!ModConstants.IsExpandedStorage(__instance)) return;
            DualSlotManager.EnsureDualInventories(__instance);
            PowerEngine.RefreshSolarEnvironment(__instance);
        }

        [HarmonyPatch(typeof(TerrainObject_Production_EnergyStorage), nameof(TerrainObject_Production_EnergyStorage.OnBuildFinish))]
        [HarmonyPostfix]
        public static void EnergyStorage_OnBuildFinish_Postfix(TerrainObject_Production_EnergyStorage __instance)
        {
            if (!ModConstants.IsExpandedStorage(__instance)) return;
            DualSlotManager.EnsureDualInventories(__instance);
            PowerEngine.RefreshSolarEnvironment(__instance);
            __instance.RefreshChargeVisual();
        }

        // Refresh environment & grid immediately when placed down after being lifted (e.g. across RV doors).
        [HarmonyPatch(typeof(TerrainObject_Production), nameof(TerrainObject_Production.PlaceTerrainObject))]
        [HarmonyPostfix]
        public static void Production_PlaceTerrainObject_Postfix(TerrainObject_Production __instance)
        {
            if (!ModConstants.IsExpandedStorage(__instance)) return;
            var storage = __instance.TryCast<TerrainObject_Production_EnergyStorage>();
            if (storage != null)
            {
                DualSlotManager.EnsureDualInventories(storage);
                PowerEngine.RefreshSolarEnvironment(storage);
                storage.RefreshChargeVisual();
                ProductionManager.MarkElectricGridDirty();
            }
        }

        // ------------------------------------------------------------------
        // 2. Strict Slot Filtering (drag, Shift-click, DepositAll, AutoSort)
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(InventoryData), nameof(InventoryData.PassesFeatureLimit))]
        [HarmonyPrefix]
        public static bool InventoryData_PassesFeatureLimit_Prefix(InventoryData __instance, ItemAttr attr, ref bool __result)
        {
            var kind = DualSlotManager.GetSlotKind(__instance);
            if (kind == ExpandedSlotKind.None) return true;

            if (attr == null)
            {
                __result = false;
                return false;
            }

            if (kind == ExpandedSlotKind.Solar)
            {
                __result = attr.itemId == ModConstants.SolarModuleItemId;
                return false;
            }

            if (kind == ExpandedSlotKind.Battery)
            {
                __result = BatteryPowerHelper.IsBatteryItem(attr);
                return false;
            }

            return true;
        }

        [HarmonyPatch(typeof(InventoryData), nameof(InventoryData.AddItem))]
        [HarmonyPrefix]
        public static bool InventoryData_AddItem_Prefix(InventoryData __instance, ItemData m_itemData, ref int __result)
        {
            var kind = DualSlotManager.GetSlotKind(__instance);
            if (kind == ExpandedSlotKind.None || m_itemData == null) return true;

            if (kind == ExpandedSlotKind.Solar && m_itemData.itemId != ModConstants.SolarModuleItemId)
            {
                __result = 0;
                return false;
            }
            if (kind == ExpandedSlotKind.Battery && !BatteryPowerHelper.IsBatteryItem(m_itemData))
            {
                __result = 0;
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(InventoryData), nameof(InventoryData.RefreshTotalItemWeight), new Type[0])]
        [HarmonyPostfix]
        public static void InventoryData_RefreshTotalItemWeight_Postfix(InventoryData __instance)
        {
            var kind = DualSlotManager.GetSlotKind(__instance);
            if (kind != ExpandedSlotKind.None)
                DualSlotManager.OnSlotContentChanged(__instance);
        }

        // ------------------------------------------------------------------
        // 3. Interaction Menu (Battery Slot, Solar Slot, Detailed Status)
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(TerrainObject_Production_EnergyStorage), nameof(TerrainObject_Production_EnergyStorage.OnPlayerEnterRange))]
        [HarmonyPostfix]
        public static void EnergyStorage_OnPlayerEnterRange_Postfix(TerrainObject_Production_EnergyStorage __instance)
        {
            if (!ModConstants.IsExpandedStorage(__instance)) return;
            if (__instance.objectData == null || !__instance.objectData.craftFinishFlag) return;
            if (InteractManager.instance == null) return;

            try
            {
                DualSlotManager.EnsureDualInventories(__instance);
                var go = __instance.gameObject;

                // Replace the vanilla primary key (ShowDetail) so primary key opens Battery Slot directly,
                // secondary key opens Solar Panel Slot, and item key shows detailed power status.
                var existing = FindInteractObjectData(go);
                if (existing != null && existing.interactDataList != null)
                {
                    for (int i = existing.interactDataList.Count - 1; i >= 0; i--)
                    {
                        var item = existing.interactDataList[i];
                        if (item != null && item.interactButtonName == GameConfigs.terrainObjectInteractKey)
                        {
                            // Move vanilla ShowDetail to itemInteractKey so it stays accessible without key clash.
                            item.interactButtonName = GameConfigs.itemInteractKey;
                            item.interactStr = ModConstants.L("查看电力详情", "Power Details");
                        }
                    }

                    AddSlotInteract(existing, go, __instance, ExpandedSlotKind.Battery, GameConfigs.terrainObjectInteractKey,
                        ModConstants.L("打开电池槽", "Open Battery Slot"));
                    AddSlotInteract(existing, go, __instance, ExpandedSlotKind.Solar, GameConfigs.terrainObjectInteractKey2,
                        ModConstants.L("打开太阳能板槽", "Open Solar Slot"));
                }
                else
                {
                    var iod = new InteractObjectData();
                    iod.interactObject = go;
                    iod.interactType = InteractType.TerrainObject;
                    iod.interactDataList = new Il2CppSystem.Collections.Generic.List<InteractData>();

                    AddSlotInteract(iod, go, __instance, ExpandedSlotKind.Battery, GameConfigs.terrainObjectInteractKey,
                        ModConstants.L("打开电池槽", "Open Battery Slot"));
                    AddSlotInteract(iod, go, __instance, ExpandedSlotKind.Solar, GameConfigs.terrainObjectInteractKey2,
                        ModConstants.L("打开太阳能板槽", "Open Solar Slot"));

                    InteractManager.instance.AddInteractObjectData(iod);
                }
            }
            catch (Exception ex)
            {
                ExpandedEnergyStoragePlugin.LogSource?.LogError($"[DualSlot] OnPlayerEnterRange failed: {ex}");
            }
        }

        private static void AddSlotInteract(
            InteractObjectData iod,
            GameObject go,
            TerrainObject_Production_EnergyStorage storage,
            ExpandedSlotKind kind,
            string buttonName,
            string label)
        {
            var data = new InteractData();
            data.interactStr = label;
            data.interactButtonName = buttonName;
            data.interactObjectTemp = go;
            data.interactAction = DelegateSupport.ConvertDelegate<InteractManager.InteractDelegate>(
                new Action<Il2CppSystem.Object>(_ => DualSlotManager.OpenSlotPanel(storage, kind)));
            iod.interactDataList.Add(data);
        }

        private static InteractObjectData FindInteractObjectData(GameObject go)
        {
            if (InteractManager.instance == null || InteractManager.instance.interactObjectDataList == null || go == null)
                return null;

            var list = InteractManager.instance.interactObjectDataList;
            for (int i = 0; i < list.Count; i++)
            {
                var iod = list[i];
                if (iod != null && iod.interactObject != null && iod.interactObject.Pointer == go.Pointer)
                    return iod;
            }
            return null;
        }

        // ------------------------------------------------------------------
        // 4. Enhanced Detail Notification & Combined Stored Ratio Visual
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(TerrainObject_Production_EnergyStorage), nameof(TerrainObject_Production_EnergyStorage.ShowDetail))]
        [HarmonyPrefix]
        public static bool EnergyStorage_ShowDetail_Prefix(TerrainObject_Production_EnergyStorage __instance)
        {
            if (!ModConstants.IsExpandedStorage(__instance)) return true;

            try
            {
                DualSlotManager.EnsureDualInventories(__instance);
                PowerEngine.RefreshSolarEnvironment(__instance);

                var pd = __instance.objectData?.productionData;
                var stats = PowerEngine.ComputeStats(pd);

                string msg;
                if (ModConstants.IsChineseLanguage())
                {
                    string envText = stats.SolarEnvFactor > 0.01f ? "露天" : "室内/车厢(不发电)";
                    string flowText;
                    if (stats.ChargeWatts > 0.5f)
                        flowText = $"充电 +{stats.ChargeWatts:0}W";
                    else if (stats.DischargeWatts > 0.5f)
                        flowText = $"放电 -{stats.DischargeWatts:0}W";
                    else
                        flowText = "待机 0W";

                    msg = $"[扩展储能模块] 总电量 {stats.TotalStoredWh:0}/{stats.TotalCapacityWh:0}Wh " +
                          $"(本体 {stats.BodyStoredWh:0}/{stats.BaseCapacityWh:0} + 车载电池x{stats.CarBatteryCount} {stats.CarBatteryStoredWh:0}/{stats.CarBatteryCapacityWh:0}) | " +
                          $"太阳能 {stats.CurrentSolarWatts:0}/{stats.SolarPeakWatts:0}W ({stats.SolarCount}块, {envText}) | " +
                          $"{flowText} (充放上限 {stats.MaxPowerLimitWatts:0}W) | 小电池 {stats.SmallBatteryCount}节";
                }
                else
                {
                    string envText = stats.SolarEnvFactor > 0.01f ? "Outdoor" : "Indoors/Cabin";
                    string flowText = stats.ChargeWatts > 0.5f
                        ? $"Charging +{stats.ChargeWatts:0}W"
                        : (stats.DischargeWatts > 0.5f ? $"Discharging -{stats.DischargeWatts:0}W" : "Idle 0W");

                    msg = $"[Expanded Storage] Total {stats.TotalStoredWh:0}/{stats.TotalCapacityWh:0}Wh " +
                          $"(Core {stats.BodyStoredWh:0}/{stats.BaseCapacityWh:0} + VehBat x{stats.CarBatteryCount} {stats.CarBatteryStoredWh:0}/{stats.CarBatteryCapacityWh:0}) | " +
                          $"Solar {stats.CurrentSolarWatts:0}/{stats.SolarPeakWatts:0}W ({stats.SolarCount} pcs, {envText}) | " +
                          $"{flowText} (Limit {stats.MaxPowerLimitWatts:0}W) | SmallBat {stats.SmallBatteryCount}";
                }

                SystemNotificationPanel.ShowNotificationSafe(msg, true);
                return false;
            }
            catch (Exception ex)
            {
                ExpandedEnergyStoragePlugin.LogSource?.LogWarning($"[DualSlot] ShowDetail failed: {ex.Message}");
                return true;
            }
        }

        [HarmonyPatch(typeof(TerrainObject_Production_EnergyStorage), nameof(TerrainObject_Production_EnergyStorage.storedRatio), MethodType.Getter)]
        [HarmonyPrefix]
        public static bool EnergyStorage_get_storedRatio_Prefix(TerrainObject_Production_EnergyStorage __instance, ref float __result)
        {
            if (!ModConstants.IsExpandedStorage(__instance)) return true;

            var pd = __instance.objectData?.productionData;
            if (pd == null)
            {
                __result = 0f;
                return false;
            }

            var stats = PowerEngine.ComputeStats(pd);
            __result = stats.TotalCapacityWh > 0.01f ? Mathf.Clamp01(stats.TotalStoredWh / stats.TotalCapacityWh) : 0f;
            return false;
        }

        // ------------------------------------------------------------------
        // 5. Realistic Carried Weight (45 + Battery Slot + Solar Slot Weight)
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(HumanCharacterController), nameof(HumanCharacterController.totalLoadWeight), MethodType.Getter)]
        [HarmonyPostfix]
        public static void HumanCharacterController_get_totalLoadWeight_Postfix(HumanCharacterController __instance, ref float __result)
        {
            if (__instance == null || !ExpandedEnergyStoragePlugin.Settings.AddContentsWeightWhenLifted.Value) return;

            var lifted = __instance.liftingTerrainObject;
            if (lifted == null || !ModConstants.IsExpandedStorage(lifted)) return;

            var tod = lifted.objectData;
            if (tod == null) return;

            float extra = 0f;
            if (tod.inventoryData != null)
            {
                tod.inventoryData.RefreshTotalItemWeight();
                extra += Mathf.Max(0f, tod.inventoryData.totalItemWeight);
            }
            if (tod.inventoryData2 != null)
            {
                tod.inventoryData2.RefreshTotalItemWeight();
                extra += Mathf.Max(0f, tod.inventoryData2.totalItemWeight);
            }

            __result += extra;
        }

        // ------------------------------------------------------------------
        // 6. Dismantle & Destruction Safety (Drop BOTH Battery & Solar Slots)
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(TerrainObject), nameof(TerrainObject.HasDismantleContents))]
        [HarmonyPostfix]
        public static void TerrainObject_HasDismantleContents_Postfix(TerrainObject __instance, ref bool __result)
        {
            if (__result || !ModConstants.IsExpandedStorage(__instance)) return;
            var tod = __instance.objectData;
            if (tod == null) return;

            if ((tod.inventoryData != null && tod.inventoryData.itemList != null && tod.inventoryData.itemList.Count > 0) ||
                (tod.inventoryData2 != null && tod.inventoryData2.itemList != null && tod.inventoryData2.itemList.Count > 0))
            {
                __result = true;
            }
        }

        [HarmonyPatch(typeof(TerrainObject), nameof(TerrainObject.DestroyTerrainObject))]
        [HarmonyPrefix]
        public static void TerrainObject_DestroyTerrainObject_Prefix(TerrainObject __instance)
        {
            if (!ModConstants.IsExpandedStorage(__instance)) return;
            DropBothSlotsSafely(__instance);
        }

        private static void DropBothSlotsSafely(TerrainObject obj)
        {
            try
            {
                var tod = obj?.objectData;
                if (tod == null) return;

                Vector2 center = obj.transform != null ? (Vector2)obj.transform.position : Vector2.zero;
                int standVz = tod.standVz;
                sbyte zLayer = tod.zLayer;

                if (tod.inventoryData != null && tod.inventoryData.itemList != null && tod.inventoryData.itemList.Count > 0)
                {
                    obj.DropDismantleInventory(tod.inventoryData, center, standVz, zLayer);
                }
                if (tod.inventoryData2 != null && tod.inventoryData2.itemList != null && tod.inventoryData2.itemList.Count > 0)
                {
                    obj.DropDismantleInventory(tod.inventoryData2, center, standVz, zLayer);
                }
            }
            catch (Exception ex)
            {
                ExpandedEnergyStoragePlugin.LogSource?.LogWarning($"[DualSlot] DropBothSlotsSafely warning: {ex.Message}");
            }
        }
    }
}
