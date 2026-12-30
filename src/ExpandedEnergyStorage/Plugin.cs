using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace ExpandedEnergyStorage
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class ExpandedEnergyStoragePlugin : BasePlugin
    {
        public const string PluginGuid = "custom.zedzone.expandedenergystorage";
        public const string PluginName = "Expanded Energy Storage";
        public const string PluginVersion = "0.1.0";

        internal static ManualLogSource LogSource { get; private set; }
        internal static ModConfig Settings { get; private set; }

        private Harmony _harmony;

        public override void Load()
        {
            LogSource = Log;
            Settings = new ModConfig(Config);

            _harmony = new Harmony(PluginGuid);

            ApplyPatchModule("AssetRegistry", typeof(AssetRegistryPatches));
            ApplyPatchModule("DualSlotStorage", typeof(DualSlotStoragePatches));
            ApplyPatchModule("PowerEngine", typeof(PowerEnginePatches));

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded. FacilityId={Settings.ExpandedStorageTerrainId.Value}, SolarItemId={Settings.SolarModuleItemId.Value}");
        }

        private void ApplyPatchModule(string moduleName, Type patchType)
        {
            try
            {
                _harmony.PatchAll(patchType);
                Log.LogInfo($"[Patch] {moduleName} applied successfully.");
            }
            catch (Exception ex)
            {
                Log.LogError($"[Patch] Failed to apply {moduleName}: {ex}");
            }
        }
    }

    public sealed class ModConfig
    {
        public ConfigEntry<int> ExpandedStorageTerrainId { get; }
        public ConfigEntry<int> SolarModuleItemId { get; }

        public ConfigEntry<float> SolarModulePeakWatts { get; }
        public ConfigEntry<float> SolarModuleWeight { get; }

        public ConfigEntry<int> SolarSlotWidth { get; }
        public ConfigEntry<int> SolarSlotHeight { get; }
        public ConfigEntry<int> BatterySlotWidth { get; }
        public ConfigEntry<int> BatterySlotHeight { get; }

        public ConfigEntry<float> BaseCapacityWh { get; }
        public ConfigEntry<float> BasePowerLimitWatts { get; }
        public ConfigEntry<float> PerCarBatteryPowerBonusWatts { get; }
        public ConfigEntry<bool> AddContentsWeightWhenLifted { get; }

        public ModConfig(ConfigFile config)
        {
            ExpandedStorageTerrainId = config.Bind(
                "IDs", "ExpandedStorageTerrainId", 19135,
                "扩展储能模块的自定义建筑 ID（建档后请勿随意修改，避免存档设施丢失）。");

            SolarModuleItemId = config.Bind(
                "IDs", "SolarModuleItemId", 19131,
                "太阳能模块的自定义物品 ID（建档后请勿随意修改，避免背包/容器内物品丢失）。");

            SolarModulePeakWatts = config.Bind(
                "SolarModule", "PeakWatts", 500f,
                "单块「太阳能模块」在晴天正午露天环境下的峰值发电功率（W）。");

            SolarModuleWeight = config.Bind(
                "SolarModule", "Weight", 1.5f,
                "单块「太阳能模块」物品的重量。");

            SolarSlotWidth = config.Bind(
                "Slots", "SolarSlotWidth", 6,
                "太阳能板槽宽度（格）。单块太阳能模块为 3x2 格，默认 6x6 可装 6 块。");

            SolarSlotHeight = config.Bind(
                "Slots", "SolarSlotHeight", 6,
                "太阳能板槽高度（格）。单块太阳能模块为 3x2 格，默认 6x6 可装 6 块。");

            BatterySlotWidth = config.Bind(
                "Slots", "BatterySlotWidth", 6,
                "电池槽宽度（格）。车载电瓶为 3x2 格，默认 6x8 最多可装 8 块电瓶。");

            BatterySlotHeight = config.Bind(
                "Slots", "BatterySlotHeight", 8,
                "电池槽高度（格）。车载电瓶为 3x2 格，默认 6x8 最多可装 8 块电瓶。");

            BaseCapacityWh = config.Bind(
                "Power", "BaseCapacityWh", 6000f,
                "扩展储能模块本体储电容量（Wh），默认与原版储能模块一致（6000 Wh）。");

            BasePowerLimitWatts = config.Bind(
                "Power", "BasePowerLimitWatts", 1000f,
                "扩展储能模块的基础充/放电功率上限（W）。");

            PerCarBatteryPowerBonusWatts = config.Bind(
                "Power", "PerCarBatteryPowerBonusWatts", 250f,
                "电池槽内每装入 1 块车载电池（带 VehicleBattery 特性，如电瓶 / 高功率供电模块），额外提升的充/放电功率上限（W）。");

            AddContentsWeightWhenLifted = config.Bind(
                "Carry", "AddContentsWeightWhenLifted", true,
                "抱起扩展储能模块搬运时，是否将电池槽与太阳能板槽内的物品重量实时累加到角色负重中。");
        }
    }
}
