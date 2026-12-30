using System;
using System.Globalization;

namespace ExpandedEnergyStorage
{
    internal static class ModConstants
    {
        public const int VanillaSolarPanelTerrainId = 131;
        public const int VanillaEnergyStorageTerrainId = 135;
        public const int CarBatteryItemId = 85;
        public const int HighPowerSupplyModuleItemId = 86;

        // Vanilla item IDs used in recipes
        public const int ItemIronBlock = 8;
        public const int ItemCopperWire = 13;
        public const int ItemPrecisionPart = 29;
        public const int ItemPlasticMaterial = 34;

        public const string ExpandedStorageSpriteSheet = "ExpandedEnergyStorage";
        public const string BatteryPowerPropertyKey = "RemainingBattery";

        public static int ExpandedStorageId => ExpandedEnergyStoragePlugin.Settings.ExpandedStorageTerrainId.Value;
        public static int SolarModuleItemId => ExpandedEnergyStoragePlugin.Settings.SolarModuleItemId.Value;

        public static bool IsExpandedStorage(TerrainObject obj)
        {
            if (obj == null) return false;
            if (obj.objectData != null && obj.objectData.objectAttrId == ExpandedStorageId)
                return true;
            if (obj.attr != null && obj.attr.id == ExpandedStorageId)
                return true;
            return false;
        }

        public static bool IsExpandedStorage(TerrainObjectData tod)
        {
            return tod != null && tod.objectAttrId == ExpandedStorageId;
        }

        public static bool IsExpandedStorage(ProductionData pd)
        {
            if (pd == null) return false;
            if (pd.terrainObjectId == ExpandedStorageId) return true;
            if (pd.terrainObjectAttr != null && pd.terrainObjectAttr.id == ExpandedStorageId) return true;
            if (pd.terrainObjectDataTemp != null && pd.terrainObjectDataTemp.objectAttrId == ExpandedStorageId) return true;
            return false;
        }

        public static bool IsChineseLanguage()
        {
            try
            {
                return LanguageRegistry.IsCurrentChinese();
            }
            catch
            {
                return true;
            }
        }

        public static string L(string zh, string en) => IsChineseLanguage() ? zh : en;
    }

    internal static class BatteryPowerHelper
    {
        public static bool IsBatteryItem(ItemAttr attr)
        {
            if (attr == null || attr.itemFeatures == null) return false;
            for (int i = 0; i < attr.itemFeatures.Count; i++)
            {
                if (attr.itemFeatures[i] == ItemFeatureType.Battery)
                    return true;
            }
            return false;
        }

        public static bool IsBatteryItem(ItemData item)
        {
            if (item == null || ItemManager.instance == null) return false;
            var attr = ItemManager.instance.GetItemAttrById(item.itemId);
            return IsBatteryItem(attr);
        }

        /// <summary>
        /// Matches vanilla VehiclePartConditionUI &amp; RvHousePower.Socket:
        /// any battery carrying ItemFeatureType.VehicleBattery (e.g. Car Battery 85, High Power Supply Module 86,
        /// and any future/modded vehicle batteries) can supply power to the grid.
        /// </summary>
        public static bool IsVehicleBattery(ItemAttr attr)
        {
            if (attr == null || attr.itemFeatures == null) return false;
            for (int i = 0; i < attr.itemFeatures.Count; i++)
            {
                if (attr.itemFeatures[i] == ItemFeatureType.VehicleBattery)
                    return true;
            }
            return false;
        }

        public static bool IsVehicleBattery(ItemData item)
        {
            if (item == null) return false;
            if (ItemManager.instance != null)
            {
                var attr = ItemManager.instance.GetItemAttrById(item.itemId);
                if (attr != null)
                    return IsVehicleBattery(attr);
            }
            return item.itemId == ModConstants.CarBatteryItemId ||
                   item.itemId == ModConstants.HighPowerSupplyModuleItemId;
        }

        public static bool IsCarBattery(ItemData item) => IsVehicleBattery(item);

        public static float GetCapacityWh(ItemData item)
        {
            if (item == null || ItemManager.instance == null) return 0f;
            var attr = ItemManager.instance.GetItemAttrById(item.itemId);
            if (attr == null) return 0f;

            try
            {
                var featureObj = attr.GetItemFeatureByFeatureType(ItemFeatureType.Battery);
                if (featureObj != null)
                {
                    var batteryFeature = featureObj.TryCast<ItemFeature_Battery>();
                    if (batteryFeature != null)
                    {
                        float cap = batteryFeature.batteryCapacityFloat;
                        if (cap > 0f) return cap;
                        if (!string.IsNullOrEmpty(batteryFeature.batteryCapacity) &&
                            float.TryParse(batteryFeature.batteryCapacity, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) &&
                            parsed > 0f)
                            return parsed;
                    }
                }
            }
            catch
            {
                // Fall back to known car battery capacity if needed.
            }

            if (item.itemId == ModConstants.CarBatteryItemId) return 1200f;
            if (item.itemId == ModConstants.HighPowerSupplyModuleItemId) return 5000f;
            return 0f;
        }

        public static float GetRemainingWh(ItemData item)
        {
            if (item == null) return 0f;
            try
            {
                float cap = GetCapacityWh(item);
                float rem = ItemFeature_Battery.GetBatteryRemainingPower(item);
                if (float.IsNaN(rem) || float.IsInfinity(rem)) return 0f;
                if (rem < 0f) return 0f;
                return cap > 0f && rem > cap ? cap : rem;
            }
            catch
            {
                return 0f;
            }
        }

        public static float SetRemainingWh(ItemData item, float targetWh)
        {
            if (item == null) return 0f;
            float cap = GetCapacityWh(item);
            if (cap <= 0f) return 0f;

            float clamped = targetWh;
            if (clamped < 0f) clamped = 0f;
            if (clamped > cap) clamped = cap;

            item.SetProperty(ModConstants.BatteryPowerPropertyKey, clamped.ToString("G9", CultureInfo.InvariantCulture));
            return clamped;
        }

        /// <summary>
        /// Charges a battery by up to deltaWh. Returns the actual Wh absorbed.
        /// </summary>
        public static float Charge(ItemData item, float deltaWh)
        {
            if (item == null || deltaWh <= 0f) return 0f;
            float cap = GetCapacityWh(item);
            if (cap <= 0f) return 0f;

            float cur = GetRemainingWh(item);
            float room = cap - cur;
            if (room <= 0.0001f) return 0f;

            float add = deltaWh < room ? deltaWh : room;
            // Use vanilla ChargeBattery first so any vanilla side effects stay intact.
            bool ok = false;
            try
            {
                ok = ItemFeature_Battery.ChargeBattery(item, add);
            }
            catch
            {
                ok = false;
            }

            if (!ok)
            {
                SetRemainingWh(item, cur + add);
            }

            return add;
        }

        /// <summary>
        /// Discharges a battery by up to deltaWh. Returns the actual Wh drawn.
        /// </summary>
        public static float Discharge(ItemData item, float deltaWh)
        {
            if (item == null || deltaWh <= 0f) return 0f;
            float cur = GetRemainingWh(item);
            if (cur <= 0.0001f) return 0f;

            float drawn = deltaWh < cur ? deltaWh : cur;
            SetRemainingWh(item, cur - drawn);
            return drawn;
        }
    }
}
