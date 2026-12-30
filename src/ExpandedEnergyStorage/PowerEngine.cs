using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ExpandedEnergyStorage
{
    internal struct ExpandedStorageStats
    {
        public float BaseCapacityWh;
        public float BodyStoredWh;

        public int CarBatteryCount;
        public float CarBatteryCapacityWh;
        public float CarBatteryStoredWh;

        public int SmallBatteryCount;
        public int SmallBatteryUnfullCount;
        public float SmallBatteryMissingWh;

        public int SolarCount;
        public float SolarPeakWatts;
        public float SolarEnvFactor;
        public float CurrentSolarWatts;

        public float MaxPowerLimitWatts;
        public float ChargeWatts;
        public float DischargeWatts;

        public float TotalCapacityWh => BaseCapacityWh + CarBatteryCapacityWh;
        public float TotalStoredWh => BodyStoredWh + CarBatteryStoredWh;
    }

    internal static class PowerEngine
    {
        private static readonly Dictionary<IntPtr, float> _liveSolarEnvByPd = new Dictionary<IntPtr, float>();
        private static readonly HashSet<IntPtr> _expandedGridSatisfiedConsumers = new HashSet<IntPtr>();

        public static ExpandedStorageStats ComputeStats(ProductionData pd)
        {
            var cfg = ExpandedEnergyStoragePlugin.Settings;
            var stats = new ExpandedStorageStats
            {
                BaseCapacityWh = Mathf.Max(1f, cfg.BaseCapacityWh.Value),
                BodyStoredWh = 0f,
                MaxPowerLimitWatts = Mathf.Max(100f, cfg.BasePowerLimitWatts.Value)
            };

            if (pd == null) return stats;

            stats.BodyStoredWh = Mathf.Clamp(pd.storedWh, 0f, stats.BaseCapacityWh);
            stats.ChargeWatts = Mathf.Max(0f, pd.storageChargeWatt);
            stats.DischargeWatts = Mathf.Max(0f, pd.storageDischargeWatt);

            // Battery Slot scan
            var batInv = DualSlotManager.GetBatteryInventory(pd);
            if (batInv != null && batInv.itemList != null)
            {
                for (int i = 0; i < batInv.itemList.Count; i++)
                {
                    var item = batInv.itemList[i];
                    if (item == null || !BatteryPowerHelper.IsBatteryItem(item)) continue;

                    float cap = BatteryPowerHelper.GetCapacityWh(item);
                    float rem = BatteryPowerHelper.GetRemainingWh(item);

                    if (BatteryPowerHelper.IsVehicleBattery(item))
                    {
                        stats.CarBatteryCount++;
                        stats.CarBatteryCapacityWh += cap;
                        stats.CarBatteryStoredWh += rem;
                    }
                    else
                    {
                        stats.SmallBatteryCount++;
                        float missing = Mathf.Max(0f, cap - rem);
                        if (missing > 0.01f)
                        {
                            stats.SmallBatteryUnfullCount++;
                            stats.SmallBatteryMissingWh += missing;
                        }
                    }
                }
            }

            // Solar Slot scan
            var solInv = DualSlotManager.GetSolarInventory(pd);
            if (solInv != null && solInv.itemList != null)
            {
                int solarId = ModConstants.SolarModuleItemId;
                for (int i = 0; i < solInv.itemList.Count; i++)
                {
                    var item = solInv.itemList[i];
                    if (item != null && item.itemId == solarId)
                        stats.SolarCount++;
                }
            }

            stats.SolarPeakWatts = stats.SolarCount * Mathf.Max(0f, cfg.SolarModulePeakWatts.Value);
            stats.SolarEnvFactor = GetSolarEnvFactor(pd);
            stats.CurrentSolarWatts = ComputeCurrentSolarWatts(stats.SolarPeakWatts, stats.SolarEnvFactor);
            stats.MaxPowerLimitWatts = Mathf.Max(100f, cfg.BasePowerLimitWatts.Value)
                                     + stats.CarBatteryCount * Mathf.Max(0f, cfg.PerCarBatteryPowerBonusWatts.Value);

            return stats;
        }

        public static void RefreshSolarEnvironment(TerrainObject_Production_EnergyStorage storage)
        {
            if (storage == null || !ModConstants.IsExpandedStorage(storage)) return;
            var tod = storage.objectData;
            if (tod == null) return;

            float env = EvaluateLiveSolarEnvironment(storage, tod);
            var pd = tod.productionData;
            if (pd != null)
            {
                _liveSolarEnvByPd[pd.Pointer] = env;
                if (GameConfigs.electricGridSolveUnloaded)
                {
                    try { ProductionManager.MirrorSolarEnv(pd, env); }
                    catch { /* anchor may not be stamped yet */ }
                }
            }
        }

        public static float EvaluateLiveSolarEnvironment(TerrainObject obj, TerrainObjectData tod)
        {
            if (tod == null || !tod.craftFinishFlag) return 0f;
            // Underground or RV interior layer (zLayer < 0) receives zero sunlight.
            if (tod.zLayer < 0) return 0f;

            try
            {
                if (MapController.instance != null && obj != null && obj.transform != null)
                {
                    Vector3 pos = obj.transform.position;
                    if (MapController.instance.IsInBuilding(new Vector2(pos.x, pos.y)))
                        return 0f;
                }
            }
            catch
            {
                return 0f;
            }

            return 1f;
        }

        public static float GetSolarEnvFactor(ProductionData pd)
        {
            if (pd == null || !pd.craftFinishFlag) return 0f;

            // Prefer live GameObject check when loaded
            if (pd.terrainObjectTemp != null && pd.terrainObjectDataTemp != null)
            {
                float env = EvaluateLiveSolarEnvironment(pd.terrainObjectTemp, pd.terrainObjectDataTemp);
                _liveSolarEnvByPd[pd.Pointer] = env;
                return env;
            }

            // Offline chunk fallback: use ElectricGridAnchor.solarEnv if valid
            if (pd.gridAnchor != null && pd.gridAnchor.state == 1)
            {
                if (pd.gridAnchor.zLayer < 0) return 0f;
                return Mathf.Clamp01(pd.gridAnchor.solarEnv);
            }

            if (_liveSolarEnvByPd.TryGetValue(pd.Pointer, out float cached))
                return cached;

            return 0f;
        }

        public static float ComputeCurrentSolarWatts(float peakWatts, float envFactor)
        {
            if (peakWatts <= 0f || envFactor <= 0.001f) return 0f;

            float daylight = GetDaylightFactor();
            if (daylight <= 0f) return 0f;

            float weather = 1f;
            try
            {
                if (GameController.instance != null &&
                    GameController.instance.gameData != null &&
                    GameController.instance.gameData.isRaining)
                {
                    weather = ProductionManager.solarRainFactor;
                }
            }
            catch
            {
                weather = 1f;
            }

            return peakWatts * envFactor * daylight * weather;
        }

        private static float GetDaylightFactor()
        {
            try
            {
                var gc = GameController.instance;
                if (gc == null || gc.gameData == null) return 0f;
                float t = gc.gameData.inGameTime;
                float dayFrac = t - Mathf.Floor(t);

                // Match vanilla PortableApplianceTicker.GetDaylight / ProductionManager.UpdateSolarPanel curve.
                float d = PortableApplianceTicker.GetDaylight(dayFrac);
                if (!float.IsNaN(d) && !float.IsInfinity(d))
                    return Mathf.Clamp01(d);
            }
            catch
            {
                // Fallback below
            }

            try
            {
                var gc = GameController.instance;
                if (gc != null && gc.gameData != null)
                {
                    float t = gc.gameData.inGameTime;
                    float frac = t - Mathf.Floor(t);
                    float s = Mathf.Sin(frac * Mathf.PI);
                    return s > 0.08f ? Mathf.Clamp01(s) : 0f;
                }
            }
            catch { }

            return 0f;
        }

        public static bool GridContainsExpandedStorage(ProductionManager.ElectricGrid grid)
        {
            if (grid == null || grid.storages == null) return false;
            for (int i = 0; i < grid.storages.Count; i++)
            {
                if (ModConstants.IsExpandedStorage(grid.storages[i]))
                    return true;
            }
            return false;
        }

        public static bool IsConsumerSatisfiedByExpandedGrid(ProductionData consumer)
        {
            return consumer != null && _expandedGridSatisfiedConsumers.Contains(consumer.Pointer);
        }

        public static void ClearSatisfiedConsumers()
        {
            _expandedGridSatisfiedConsumers.Clear();
        }

        /// <summary>
        /// Hybrid solver for any ElectricGrid containing at least one Expanded Energy Storage (19135).
        /// Preserves vanilla behavior for vanilla generators (Stirling / SolarPanel) and vanilla EnergyStorage (135)
        /// in the same grid, while applying the full dual-slot rules to Expanded Energy Storage instances.
        /// </summary>
        public static void SolveHybridGrid(ProductionManager pm, ProductionManager.ElectricGrid grid, float hours)
        {
            if (pm == null || grid == null) return;

            float vanillaCapWh = ProductionManager.storageCapacityWh;
            float vanillaChargeW = ProductionManager.storageMaxChargeWattage;
            float vanillaDischargeW = ProductionManager.storageMaxDischargeWattage;

            // 1. Total generation = vanilla generators + all Expanded Energy Storage solar slots
            float totalGenW = 0f;
            if (grid.generators != null)
            {
                for (int i = 0; i < grid.generators.Count; i++)
                {
                    var g = grid.generators[i];
                    if (g == null || !g.craftFinishFlag) continue;
                    totalGenW += Mathf.Max(0f, g.reserveWattage);
                }
            }

            var expandedList = new List<(ProductionData pd, ExpandedStorageStats stats)>();
            var vanillaStorages = new List<ProductionData>();

            if (grid.storages != null)
            {
                for (int i = 0; i < grid.storages.Count; i++)
                {
                    var s = grid.storages[i];
                    if (s == null || !s.craftFinishFlag) continue;

                    if (ModConstants.IsExpandedStorage(s))
                    {
                        if (s.terrainObjectTemp != null)
                        {
                            var es = s.terrainObjectTemp.TryCast<TerrainObject_Production_EnergyStorage>();
                            if (es != null) DualSlotManager.EnsureDualInventories(es);
                        }
                        var st = ComputeStats(s);
                        s.solarGenerationWatt = st.CurrentSolarWatts;
                        s.storageChargeWatt = 0f;
                        s.storageDischargeWatt = 0f;
                        s.reserveWattage = 0f;
                        totalGenW += st.CurrentSolarWatts;
                        expandedList.Add((s, st));
                    }
                    else
                    {
                        s.storageChargeWatt = 0f;
                        s.storageDischargeWatt = 0f;
                        s.reserveWattage = 0f;
                        vanillaStorages.Add(s);
                    }
                }
            }

            // 2. Total consumer demand (matches vanilla SolveElectricGrids)
            float totalDemandW = 0f;
            if (grid.consumers != null)
            {
                for (int i = 0; i < grid.consumers.Count; i++)
                {
                    var c = grid.consumers[i];
                    if (c == null || !c.craftFinishFlag || c.powerSwitchOff) continue;
                    if (c.terrainObjectAttr == null) continue;

                    float ratio = 1f;
                    try { ratio = ProductionManager.GetConsumerDemandRatio(c); } catch { ratio = 1f; }
                    float dW = Mathf.Max(0f, c.terrainObjectAttr.electricWattage) * Mathf.Clamp01(ratio);
                    if (dW > 0f)
                    {
                        totalDemandW += dW;
                    }
                }
            }

            float supplyRatio = 1f;

            // 3A. Surplus power -> charge storages (and inside Expanded Storage: Small Batteries -> Car Batteries -> Body)
            if (totalGenW >= totalDemandW)
            {
                supplyRatio = 1f;
                if (hours > 0f)
                {
                    float surplusW = totalGenW - totalDemandW;
                    float surplusWh = surplusW * hours;

                    if (surplusWh > 0.0001f)
                    {
                        float totalMaxAcceptWh = 0f;
                        var vanillaAccept = new float[vanillaStorages.Count];
                        for (int i = 0; i < vanillaStorages.Count; i++)
                        {
                            var vs = vanillaStorages[i];
                            float room = Mathf.Max(0f, vanillaCapWh - vs.storedWh);
                            float capThisStep = Mathf.Min(room, vanillaChargeW * hours);
                            vanillaAccept[i] = capThisStep;
                            totalMaxAcceptWh += capThisStep;
                        }

                        var expandedAccept = new float[expandedList.Count];
                        for (int i = 0; i < expandedList.Count; i++)
                        {
                            var (_, st) = expandedList[i];
                            float bodyRoom = Mathf.Max(0f, st.BaseCapacityWh - st.BodyStoredWh);
                            float carRoom = Mathf.Max(0f, st.CarBatteryCapacityWh - st.CarBatteryStoredWh);
                            float smallRoom = Mathf.Max(0f, st.SmallBatteryMissingWh);
                            float totalRoom = bodyRoom + carRoom + smallRoom;

                            // Self solar generation is never bottlenecked by the 1000W base cap.
                            float effectiveChargeW = Mathf.Max(st.MaxPowerLimitWatts, st.CurrentSolarWatts);
                            float capThisStep = Mathf.Min(totalRoom, effectiveChargeW * hours);
                            expandedAccept[i] = capThisStep;
                            totalMaxAcceptWh += capThisStep;
                        }

                        if (totalMaxAcceptWh > 0.0001f)
                        {
                            float share = Mathf.Min(1f, surplusWh / totalMaxAcceptWh);

                            for (int i = 0; i < vanillaStorages.Count; i++)
                            {
                                float add = vanillaAccept[i] * share;
                                if (add > 0f)
                                {
                                    var vs = vanillaStorages[i];
                                    vs.storedWh = Mathf.Min(vanillaCapWh, vs.storedWh + add);
                                    vs.storageChargeWatt = add / hours;
                                    PersistStorage(vs);
                                }
                            }

                            for (int i = 0; i < expandedList.Count; i++)
                            {
                                float budget = expandedAccept[i] * share;
                                if (budget > 0f)
                                {
                                    var (epd, st) = expandedList[i];
                                    float absorbed = ChargeExpandedStorage(epd, st.BaseCapacityWh, budget);
                                    epd.storageChargeWatt = absorbed / hours;
                                    PersistStorage(epd);
                                    DualSlotManager.NotifySlotVisualsIfOpen(epd);
                                }
                            }
                        }
                    }
                }
            }
            // 3B. Deficit power -> discharge storages (NO charging of small batteries when off-grid/deficit!)
            else
            {
                float deficitW = totalDemandW - totalGenW;
                float suppliedFromStorageW = 0f;

                if (hours > 0f)
                {
                    float deficitWh = deficitW * hours;

                    float totalMaxProvideWh = 0f;
                    var vanillaProvide = new float[vanillaStorages.Count];
                    for (int i = 0; i < vanillaStorages.Count; i++)
                    {
                        var vs = vanillaStorages[i];
                        float avail = Mathf.Min(Mathf.Max(0f, vs.storedWh), vanillaDischargeW * hours);
                        vanillaProvide[i] = avail;
                        totalMaxProvideWh += avail;
                    }

                    var expandedProvide = new float[expandedList.Count];
                    for (int i = 0; i < expandedList.Count; i++)
                    {
                        var (_, st) = expandedList[i];
                        float avail = Mathf.Min(Mathf.Max(0f, st.TotalStoredWh), st.MaxPowerLimitWatts * hours);
                        expandedProvide[i] = avail;
                        totalMaxProvideWh += avail;
                    }

                    float actualDrawnWh = 0f;
                    if (totalMaxProvideWh > 0.0001f && deficitWh > 0.0001f)
                    {
                        float share = Mathf.Min(1f, deficitWh / totalMaxProvideWh);

                        for (int i = 0; i < vanillaStorages.Count; i++)
                        {
                            float draw = vanillaProvide[i] * share;
                            if (draw > 0f)
                            {
                                var vs = vanillaStorages[i];
                                vs.storedWh = Mathf.Max(0f, vs.storedWh - draw);
                                vs.storageDischargeWatt = draw / hours;
                                actualDrawnWh += draw;
                                PersistStorage(vs);
                            }
                        }

                        for (int i = 0; i < expandedList.Count; i++)
                        {
                            float request = expandedProvide[i] * share;
                            if (request > 0f)
                            {
                                var (epd, _) = expandedList[i];
                                float drawn = DischargeExpandedStorage(epd, request);
                                epd.storageDischargeWatt = drawn / hours;
                                actualDrawnWh += drawn;
                                PersistStorage(epd);
                                DualSlotManager.NotifySlotVisualsIfOpen(epd);
                            }
                        }
                    }

                    suppliedFromStorageW = actualDrawnWh / hours;
                }
                else
                {
                    // Zero-dt tick: compute instantaneous supply ratio without mutating stored energy
                    // so consumers never flicker off on zero-dt frames.
                    float maxInstantW = 0f;
                    for (int i = 0; i < vanillaStorages.Count; i++)
                    {
                        if (vanillaStorages[i].storedWh > 0.0001f)
                            maxInstantW += vanillaDischargeW;
                    }
                    for (int i = 0; i < expandedList.Count; i++)
                    {
                        var (_, st) = expandedList[i];
                        if (st.TotalStoredWh > 0.0001f)
                            maxInstantW += st.MaxPowerLimitWatts;
                    }
                    suppliedFromStorageW = Mathf.Min(deficitW, maxInstantW);
                }

                float totalSuppliedW = totalGenW + suppliedFromStorageW;
                supplyRatio = totalDemandW > 0.0001f ? Mathf.Clamp01(totalSuppliedW / totalDemandW) : 1f;
            }

            // 4. Apply supply ratio AND reserveWattage to all consumers in this grid.
            // Vanilla UpdateAllProductionData recomputes consumer.powerInputSufficientFloat from
            // consumer.reserveWattage / attr.electricWattage right after SolveElectricGrids!
            if (grid.consumers != null)
            {
                for (int i = 0; i < grid.consumers.Count; i++)
                {
                    var c = grid.consumers[i];
                    if (c == null || !c.craftFinishFlag || c.terrainObjectAttr == null) continue;

                    c.gridSupplyFactor = supplyRatio;
                    if (c.powerSwitchOff)
                    {
                        c.reserveWattage = 0f;
                        c.powerInputSufficientFloat = 0f;
                    }
                    else
                    {
                        float ratedW = Mathf.Max(0f, c.terrainObjectAttr.electricWattage);
                        c.reserveWattage = ratedW * supplyRatio;
                        c.powerInputSufficientFloat = supplyRatio;
                        if (supplyRatio >= 0.99f)
                            _expandedGridSatisfiedConsumers.Add(c.Pointer);
                    }
                }
            }

            // 5. Propagate gridSupplyFactor to generators/poles/storages and clear generator reserveWattage
            // (matches vanilla SolveElectricGrids tail).
            if (grid.generators != null)
            {
                for (int i = 0; i < grid.generators.Count; i++)
                {
                    var g = grid.generators[i];
                    if (g == null) continue;
                    g.gridSupplyFactor = supplyRatio;
                    g.reserveWattage = 0f;
                }
            }

            if (grid.poles != null)
            {
                for (int i = 0; i < grid.poles.Count; i++)
                {
                    var p = grid.poles[i];
                    if (p == null) continue;
                    p.gridSupplyFactor = supplyRatio;
                }
            }

            if (grid.storages != null)
            {
                for (int i = 0; i < grid.storages.Count; i++)
                {
                    var s = grid.storages[i];
                    if (s == null) continue;
                    s.gridSupplyFactor = supplyRatio;
                }
            }
        }

        /// <summary>
        /// Strict charge priority: 1) Small Batteries -> 2) Car Batteries (ID 85) -> 3) Core Storage (6000 Wh).
        /// </summary>
        private static float ChargeExpandedStorage(ProductionData pd, float baseCapWh, float budgetWh)
        {
            float remaining = budgetWh;
            if (remaining <= 0.0001f) return 0f;

            var batInv = DualSlotManager.GetBatteryInventory(pd);
            var smallBats = new List<ItemData>();
            var carBats = new List<ItemData>();

            if (batInv != null && batInv.itemList != null)
            {
                for (int i = 0; i < batInv.itemList.Count; i++)
                {
                    var item = batInv.itemList[i];
                    if (item == null || !BatteryPowerHelper.IsBatteryItem(item)) continue;
                    if (BatteryPowerHelper.IsVehicleBattery(item)) carBats.Add(item);
                    else smallBats.Add(item);
                }
            }

            // Step 1: Small batteries first (distributed evenly across unfull small batteries)
            remaining -= ChargeBatteryGroup(smallBats, remaining);

            // Step 2: Car batteries next (so player can pull out full car batteries anytime)
            if (remaining > 0.0001f)
                remaining -= ChargeBatteryGroup(carBats, remaining);

            // Step 3: Core storage body last
            if (remaining > 0.0001f)
            {
                float bodyRoom = Mathf.Max(0f, baseCapWh - pd.storedWh);
                float bodyAdd = Mathf.Min(bodyRoom, remaining);
                if (bodyAdd > 0f)
                {
                    pd.storedWh = Mathf.Min(baseCapWh, pd.storedWh + bodyAdd);
                    remaining -= bodyAdd;
                }
            }

            return budgetWh - remaining;
        }

        /// <summary>
        /// Strict discharge priority: 1) Core Storage (6000 Wh) -> 2) Car Batteries (ID 85).
        /// Small batteries NEVER discharge.
        /// </summary>
        private static float DischargeExpandedStorage(ProductionData pd, float requestWh)
        {
            float remaining = requestWh;
            if (remaining <= 0.0001f) return 0f;

            // Step 1: Core storage body first
            float bodyAvail = Mathf.Max(0f, pd.storedWh);
            float bodyDraw = Mathf.Min(bodyAvail, remaining);
            if (bodyDraw > 0f)
            {
                pd.storedWh = Mathf.Max(0f, pd.storedWh - bodyDraw);
                remaining -= bodyDraw;
            }

            // Step 2: Car batteries only
            if (remaining > 0.0001f)
            {
                var batInv = DualSlotManager.GetBatteryInventory(pd);
                var carBats = new List<ItemData>();
                if (batInv != null && batInv.itemList != null)
                {
                    for (int i = 0; i < batInv.itemList.Count; i++)
                    {
                        var item = batInv.itemList[i];
                        if (BatteryPowerHelper.IsVehicleBattery(item) && BatteryPowerHelper.GetRemainingWh(item) > 0.0001f)
                            carBats.Add(item);
                    }
                }

                // Drain sequentially so remaining batteries stay full for easy removal
                for (int i = 0; i < carBats.Count && remaining > 0.0001f; i++)
                {
                    float drawn = BatteryPowerHelper.Discharge(carBats[i], remaining);
                    remaining -= drawn;
                }
            }

            return requestWh - remaining;
        }

        private static float ChargeBatteryGroup(List<ItemData> group, float budgetWh)
        {
            if (group.Count == 0 || budgetWh <= 0.0001f) return 0f;

            float totalAbsorbed = 0f;
            float left = budgetWh;

            // Up to 2 passes to distribute evenly and sweep up any remainder
            for (int pass = 0; pass < 2 && left > 0.0001f; pass++)
            {
                int unfull = 0;
                for (int i = 0; i < group.Count; i++)
                {
                    float room = BatteryPowerHelper.GetCapacityWh(group[i]) - BatteryPowerHelper.GetRemainingWh(group[i]);
                    if (room > 0.001f) unfull++;
                }
                if (unfull == 0) break;

                float perItem = left / unfull;
                float passAbsorbed = 0f;
                for (int i = 0; i < group.Count && left > 0.0001f; i++)
                {
                    float add = BatteryPowerHelper.Charge(group[i], Mathf.Min(perItem, left));
                    if (add > 0f)
                    {
                        left -= add;
                        passAbsorbed += add;
                        totalAbsorbed += add;
                    }
                }
                if (passAbsorbed <= 0.0001f) break;
            }

            return totalAbsorbed;
        }

        private static void PersistStorage(ProductionData pd)
        {
            if (pd == null) return;
            try
            {
                if (GameConfigs.electricGridSolveUnloaded)
                    ProductionManager.MirrorStorageAnchor(pd, false);

                if (pd.terrainObjectTemp != null)
                {
                    var es = pd.terrainObjectTemp.TryCast<TerrainObject_Production_EnergyStorage>();
                    if (es != null)
                        es.WriteBackStoredWh();
                }
            }
            catch
            {
                // Best effort persistence.
            }
        }
    }

    [HarmonyPatch]
    internal static class PowerEnginePatches
    {
        private static readonly List<ProductionManager.ElectricGrid> _extractedHybridGrids = new List<ProductionManager.ElectricGrid>();
        private static Il2CppSystem.Collections.Generic.List<ProductionManager.ElectricGrid> _activeGridListRef;

        // ------------------------------------------------------------------
        // 1. Offline Anchor Solar Environment Sync for Expanded Storage
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(ProductionManager), nameof(ProductionManager.StampAnchor))]
        [HarmonyPostfix]
        public static void ProductionManager_StampAnchor_Postfix(
            ProductionData pd, float x, float y, int z, int mapKey, bool overwrite, TerrainObjectData tod, float solarEnv)
        {
            if (pd == null || !ModConstants.IsExpandedStorage(pd)) return;

            DualSlotManager.EnsureDualInventories(tod, pd);
            if (pd.gridAnchor != null)
            {
                float env = z < 0 ? 0f : 1f;
                try
                {
                    if (env > 0f && pd.terrainObjectTemp != null && pd.terrainObjectDataTemp != null)
                        env = PowerEngine.EvaluateLiveSolarEnvironment(pd.terrainObjectTemp, pd.terrainObjectDataTemp);
                }
                catch { }
                pd.gridAnchor.solarEnv = env;
            }
        }

        // ------------------------------------------------------------------
        // 2. Hybrid Electric Grid Solver (Cleanly isolated from vanilla grids)
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(ProductionManager), nameof(ProductionManager.SolveElectricGrids))]
        [HarmonyPrefix]
        public static void ProductionManager_SolveElectricGrids_Prefix(ProductionManager __instance, float addedTime)
        {
            _extractedHybridGrids.Clear();
            _activeGridListRef = null;
            PowerEngine.ClearSatisfiedConsumers();

            if (__instance == null) return;
            var grids = __instance.UseElectricDataGraph ? __instance.electricDataGrids : __instance.electricGrids;
            if (grids == null || grids.Count == 0) return;

            for (int i = grids.Count - 1; i >= 0; i--)
            {
                var g = grids[i];
                if (PowerEngine.GridContainsExpandedStorage(g))
                {
                    _extractedHybridGrids.Add(g);
                    grids.RemoveAt(i);
                }
            }

            if (_extractedHybridGrids.Count > 0)
                _activeGridListRef = grids;
        }

        [HarmonyPatch(typeof(ProductionManager), nameof(ProductionManager.SolveElectricGrids))]
        [HarmonyPostfix]
        public static void ProductionManager_SolveElectricGrids_Postfix(ProductionManager __instance, float addedTime)
        {
            if (_extractedHybridGrids.Count == 0) return;

            try
            {
                float hours = addedTime * ProductionManager.inGameHoursPerDay;
                for (int i = 0; i < _extractedHybridGrids.Count; i++)
                {
                    var g = _extractedHybridGrids[i];
                    if (_activeGridListRef != null)
                        _activeGridListRef.Add(g);

                    PowerEngine.SolveHybridGrid(__instance, g, hours);
                }
            }
            catch (Exception ex)
            {
                ExpandedEnergyStoragePlugin.LogSource?.LogError($"[PowerEngine] SolveHybridGrid failed: {ex}");
            }
            finally
            {
                _extractedHybridGrids.Clear();
                _activeGridListRef = null;
            }
        }

        // ------------------------------------------------------------------
        // 3. Periodic Environment Refresh while Live
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(TerrainObject_Production_EnergyStorage), nameof(TerrainObject_Production_EnergyStorage.TerrainObjectUpdate))]
        [HarmonyPostfix]
        public static void EnergyStorage_TerrainObjectUpdate_Postfix(TerrainObject_Production_EnergyStorage __instance)
        {
            if (!ModConstants.IsExpandedStorage(__instance)) return;
            if (__instance.visualRefreshTimer <= 0.05f)
            {
                PowerEngine.RefreshSolarEnvironment(__instance);
            }
        }

        // ------------------------------------------------------------------
        // 4. Prevent RV House Battery Double-Drain when Powered by Expanded Storage
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(ProductionManager), nameof(ProductionManager.CabinOf))]
        [HarmonyPostfix]
        public static void ProductionManager_CabinOf_Postfix(ProductionData pd, ref RvInteriorSlotData __result)
        {
            // When a cabin appliance is already fully powered by an Expanded Energy Storage grid inside the RV,
            // exclude it from SolveCabinLoads so the vanilla 1200Wh RV house battery is not drained unnecessarily.
            if (__result != null && pd != null && PowerEngine.IsConsumerSatisfiedByExpandedGrid(pd))
            {
                __result = null;
            }
        }
    }
}
