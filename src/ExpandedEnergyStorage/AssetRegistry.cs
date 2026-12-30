using System;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppSystem.Collections.Generic;
using UnityEngine;

namespace ExpandedEnergyStorage
{
    [HarmonyPatch]
    internal static class AssetRegistryPatches
    {
        private static bool _solarRecipeCraftPlatformSynced;

        // ------------------------------------------------------------------
        // 1. Register Custom Facility: Expanded Energy Storage (default ID 19135)
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(GameController), nameof(GameController.InitTerrainObjectAttrs))]
        [HarmonyPostfix]
        public static void GameController_InitTerrainObjectAttrs_Postfix(GameController __instance)
        {
            try
            {
                RegisterExpandedStorageFacility(__instance);
                SyncSolarModuleRecipeWithVanillaSolarPanel(__instance);
            }
            catch (Exception ex)
            {
                ExpandedEnergyStoragePlugin.LogSource?.LogError($"[AssetRegistry] InitTerrainObjectAttrs failed: {ex}");
            }
        }

        private static void RegisterExpandedStorageFacility(GameController gc)
        {
            if (gc == null || gc.terrainObjectAttrDic == null) return;

            int newId = ModConstants.ExpandedStorageId;
            if (gc.terrainObjectAttrDic.ContainsKey(newId))
                return;

            if (!gc.terrainObjectAttrDic.TryGetValue(ModConstants.VanillaEnergyStorageTerrainId, out var vanillaAttr) || vanillaAttr == null)
            {
                ExpandedEnergyStoragePlugin.LogSource?.LogWarning("[AssetRegistry] Vanilla EnergyStorage (135) not found; skipping facility registration.");
                return;
            }

            var cloned = UnityEngine.Object.Instantiate(vanillaAttr);
            cloned.hideFlags = HideFlags.DontUnloadUnusedAsset;
            ((UnityEngine.Object)cloned).name = "ExpandedEnergyStorageAttr";
            cloned.id = newId;
            cloned.chineseName = "扩展储能模块";
            cloned.englishName = "Expanded Energy Storage";
            cloned.chineseDescription = BuildFacilityDescription(true);
            // Keep vanilla spriteName as a safe fallback for build ghosts / damage overlays;
            // live direction sprites and build icons are overridden by ID hooks below.
            cloned.spriteName = vanillaAttr.spriteName;
            cloned.weight = 45f;
            cloned.canMove = true;
            cloned.isProductionObject = true;
            cloned.productionObjectType = ProductionObjectType.EnergyStorage;
            cloned.techGenre = vanillaAttr.techGenre;
            cloned.unlockByDefault = vanillaAttr.unlockByDefault;

            // Recipe: Vanilla EnergyStorage (Battery x2, CopperWire x10, IronBlock x6)
            // + 4 CopperWire + 2 IronBlock => Battery x2, CopperWire x14, IronBlock x8
            var recipe = vanillaAttr.recipeData != null ? vanillaAttr.recipeData.CopyRecipeData() : new RecipeData();
            recipe.itemId = newId;
            recipe.outputItemNumber = 1;
            recipe.recipeItems = new List<RecipeItemData>();
            AddRecipeIngredient(recipe.recipeItems, ModConstants.CarBatteryItemId, 2f);
            AddRecipeIngredient(recipe.recipeItems, ModConstants.ItemCopperWire, 14f);
            AddRecipeIngredient(recipe.recipeItems, ModConstants.ItemIronBlock, 8f);
            cloned.recipeData = recipe;

            gc.terrainObjectAttrDic[newId] = cloned;

            if (gc.terrainObjectPrefabDic != null &&
                gc.terrainObjectPrefabDic.TryGetValue(ModConstants.VanillaEnergyStorageTerrainId, out var vanillaPrefab) &&
                vanillaPrefab != null)
            {
                gc.terrainObjectPrefabDic[newId] = vanillaPrefab;
            }

            if (gc.terrainObjectAttrTechGenreDic != null)
            {
                if (!gc.terrainObjectAttrTechGenreDic.TryGetValue(cloned.techGenre, out var genreList) || genreList == null)
                {
                    genreList = new List<TerrainObjectAttr>();
                    gc.terrainObjectAttrTechGenreDic[cloned.techGenre] = genreList;
                }
                if (!ContainsTerrainAttr(genreList, newId))
                    genreList.Add(cloned);
            }

            if (gc.allTerrainObjectRecipeList != null && !ContainsRecipeForId(gc.allTerrainObjectRecipeList, newId))
                gc.allTerrainObjectRecipeList.Add(recipe);

            ExpandedEnergyStoragePlugin.LogSource?.LogInfo($"[AssetRegistry] Registered Expanded Energy Storage (TerrainObject ID {newId}).");
        }

        private static string BuildFacilityDescription(bool zh)
        {
            var cfg = ExpandedEnergyStoragePlugin.Settings;
            if (zh)
            {
                return $"内置电池槽({cfg.BatterySlotWidth.Value}x{cfg.BatterySlotHeight.Value})与太阳能板槽({cfg.SolarSlotWidth.Value}x{cfg.SolarSlotHeight.Value})的扩展储能模块。" +
                       $"本体储电{cfg.BaseCapacityWh.Value:0}Wh；放入电瓶可扩展总电量与充放功率并参与供电，其他小电池仅在有富余电力或露天太阳能发电时充电。";
            }
            return $"Expanded energy storage with a Battery Slot ({cfg.BatterySlotWidth.Value}x{cfg.BatterySlotHeight.Value}) and Solar Slot ({cfg.SolarSlotWidth.Value}x{cfg.SolarSlotHeight.Value}). " +
                   $"Base capacity {cfg.BaseCapacityWh.Value:0}Wh. Car batteries expand total capacity and power output; other batteries charge only when surplus power or outdoor sunlight is available.";
        }

        // ------------------------------------------------------------------
        // 2. Register Custom Item: Solar Panel Module (default ID 19131)
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(ItemManager), nameof(ItemManager.Init))]
        [HarmonyPostfix]
        public static void ItemManager_Init_Postfix(ItemManager __instance)
        {
            try
            {
                RegisterSolarModuleItem(__instance);
            }
            catch (Exception ex)
            {
                ExpandedEnergyStoragePlugin.LogSource?.LogError($"[AssetRegistry] ItemManager.Init registration failed: {ex}");
            }
        }

        private static void RegisterSolarModuleItem(ItemManager im)
        {
            if (im == null || im.itemAttrDic == null) return;

            int itemId = ModConstants.SolarModuleItemId;
            if (im.itemAttrDic.ContainsKey(itemId))
                return;

            var cfg = ExpandedEnergyStoragePlugin.Settings;

            // Create clean Material ItemAttr (explicitly NOT attaching ItemFeature_SolarCharger
            // so it won't interfere with PortableApplianceTicker or backpack solar mods).
            var attr = ScriptableObject.CreateInstance<ItemAttr>();
            attr.hideFlags = HideFlags.DontUnloadUnusedAsset;
            attr.name = "SolarPanelModuleAttr";
            attr.itemId = itemId;
            attr.itemName = "太阳能模块";
            attr.itemDescription = BuildSolarModuleDescription(true);
            attr.itemName_Runtime = "太阳能模块";
            attr.itemDescription_WithLanguage = BuildSolarModuleDescription(true);
            attr.modLocaleName = "太阳能模块";
            attr.modLocaleDescription = BuildSolarModuleDescription(true);
            attr.itemSize = new Vector2Int(3, 2);
            attr.stackNumber = 1;
            attr.maxGenerationNumber = 1;
            attr.weight = cfg.SolarModuleWeight.Value;
            attr.itemPrice = 160f;
            attr.itemRarity = 0.95f;
            attr.hiddenItem = false;
            attr.itemType = ItemType.Material;
            attr.toolType = ToolType.None;
            attr.itemFeatures = new List<ItemFeatureType>();
            attr.itemFeatureConfigDatas = new List<ItemFeatureConfigData>();
            attr.generateItemInRoom = false;
            attr.generateItemInField = false;
            attr.generateItemInCoastFloat = 0f;
            attr.unlockByDefault = false;

            // Recipe: Vanilla SolarPanel (PrecisionPart x4, CopperWire x10, IronBlock x6, Plastic x6)
            // - 2 IronBlock - 2 Plastic - 2 CopperWire => PrecisionPart x4, CopperWire x8, IronBlock x4, Plastic x4
            var recipe = new RecipeData();
            recipe.itemId = itemId;
            recipe.outputItemNumber = 1;
            recipe.craftPlatform = CraftPlatform.byhand;
            recipe.toolType = ToolType.None;
            recipe.craftTime = 10f;
            recipe.fatigueCost = 2f;
            recipe.iqReqiared = 4f;
            recipe.craftReqiared = 0f;
            recipe.recipeItems = new List<RecipeItemData>();
            AddRecipeIngredient(recipe.recipeItems, ModConstants.ItemPrecisionPart, 4f);
            AddRecipeIngredient(recipe.recipeItems, ModConstants.ItemCopperWire, 8f);
            AddRecipeIngredient(recipe.recipeItems, ModConstants.ItemIronBlock, 4f);
            AddRecipeIngredient(recipe.recipeItems, ModConstants.ItemPlasticMaterial, 4f);

            var recipeAry = new Il2CppReferenceArray<RecipeData>(1);
            recipeAry[0] = recipe;
            attr.recipeDataAry = recipeAry;

            try { attr.InitItemAttr(); } catch { /* safe fallback */ }

            im.itemAttrDic[itemId] = attr;
            if (im.itemList != null && !ContainsItemAttr(im.itemList, itemId))
                im.itemList.Add(attr);
            if (im.materialList != null && !ContainsItemAttr(im.materialList, itemId))
                im.materialList.Add(attr);
            if (im.itemTypeAttrDic != null)
            {
                if (!im.itemTypeAttrDic.TryGetValue(ItemType.Material, out var matList) || matList == null)
                {
                    matList = new List<ItemAttr>();
                    im.itemTypeAttrDic[ItemType.Material] = matList;
                }
                if (!ContainsItemAttr(matList, itemId))
                    matList.Add(attr);
            }
            if (im.allRecipeList != null && !ContainsRecipeForId(im.allRecipeList, itemId))
                im.allRecipeList.Add(recipe);

            if (GameController.instance != null)
                SyncSolarModuleRecipeWithVanillaSolarPanel(GameController.instance);

            ExpandedEnergyStoragePlugin.LogSource?.LogInfo($"[AssetRegistry] Registered Solar Panel Module (Item ID {itemId}).");
        }

        private static void SyncSolarModuleRecipeWithVanillaSolarPanel(GameController gc)
        {
            if (_solarRecipeCraftPlatformSynced || gc == null || ItemManager.instance == null) return;

            var vanillaSolar = gc.GetTerrainObjectAttrById(ModConstants.VanillaSolarPanelTerrainId);
            var itemAttr = ItemManager.instance.GetItemAttrById(ModConstants.SolarModuleItemId);
            if (vanillaSolar == null || itemAttr == null) return;

            itemAttr.unlockByDefault = vanillaSolar.unlockByDefault;
            if (vanillaSolar.recipeData != null && itemAttr.recipeDataAry != null && itemAttr.recipeDataAry.Length > 0)
            {
                var r = itemAttr.recipeDataAry[0];
                r.craftPlatform = vanillaSolar.recipeData.craftPlatform;
                r.toolType = vanillaSolar.recipeData.toolType;
                r.craftTime = vanillaSolar.recipeData.craftTime;
                r.fatigueCost = vanillaSolar.recipeData.fatigueCost;
                r.iqReqiared = vanillaSolar.recipeData.iqReqiared;
                r.craftReqiared = vanillaSolar.recipeData.craftReqiared;
                r.craftDifficultyLevel = vanillaSolar.recipeData.craftDifficultyLevel;
            }
            _solarRecipeCraftPlatformSynced = true;
        }

        private static string BuildSolarModuleDescription(bool zh)
        {
            float watts = ExpandedEnergyStoragePlugin.Settings.SolarModulePeakWatts.Value;
            if (zh)
                return $"专为扩展储能模块设计的模块化太阳能发电板。放入太阳能板槽后，在露天晴天正午可提供最高 {watts:0}W 发电功率；雨天效率降低，室内、地下及车厢内无效。";
            return $"Modular solar panel built for Expanded Energy Storage. Provides up to {watts:0}W peak power outdoors when installed in a Solar Slot. Reduced output in rain; inactive indoors, underground, or inside vehicles.";
        }

        // ------------------------------------------------------------------
        // 3. Localization Fallbacks for Custom Names & Descriptions
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(TerrainObjectAttr), nameof(TerrainObjectAttr.name), MethodType.Getter)]
        [HarmonyPrefix]
        public static bool TerrainObjectAttr_get_name_Prefix(TerrainObjectAttr __instance, ref string __result)
        {
            if (__instance != null && __instance.id == ModConstants.ExpandedStorageId)
            {
                __result = ModConstants.L("扩展储能模块", "Expanded Energy Storage");
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(TerrainObjectAttr), nameof(TerrainObjectAttr.description), MethodType.Getter)]
        [HarmonyPrefix]
        public static bool TerrainObjectAttr_get_description_Prefix(TerrainObjectAttr __instance, ref string __result)
        {
            if (__instance != null && __instance.id == ModConstants.ExpandedStorageId)
            {
                __result = BuildFacilityDescription(ModConstants.IsChineseLanguage());
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(ItemAttr), nameof(ItemAttr.ItemName), MethodType.Getter)]
        [HarmonyPrefix]
        public static bool ItemAttr_get_ItemName_Prefix(ItemAttr __instance, ref string __result)
        {
            if (__instance != null && __instance.itemId == ModConstants.SolarModuleItemId)
            {
                __result = ModConstants.L("太阳能模块", "Solar Panel Module");
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(ItemAttr), nameof(ItemAttr.ItemDescription), MethodType.Getter)]
        [HarmonyPrefix]
        public static bool ItemAttr_get_ItemDescription_Prefix(ItemAttr __instance, ref string __result)
        {
            if (__instance != null && __instance.itemId == ModConstants.SolarModuleItemId)
            {
                __result = BuildSolarModuleDescription(ModConstants.IsChineseLanguage());
                return false;
            }
            return true;
        }

        // ------------------------------------------------------------------
        // 4. Tech Unlock Synchronization (follow vanilla 135 & 131 exactly)
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(TechNodeManager), nameof(TechNodeManager.IsTerrainObjectUnlocked))]
        [HarmonyPrefix]
        public static bool TechNodeManager_IsTerrainObjectUnlocked_Prefix(TechNodeManager __instance, int terrainObjectID, ref bool __result)
        {
            if (terrainObjectID == ModConstants.ExpandedStorageId)
            {
                __result = __instance.IsTerrainObjectUnlocked(ModConstants.VanillaEnergyStorageTerrainId);
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(TechNodeManager), nameof(TechNodeManager.IsItemUnlocked))]
        [HarmonyPrefix]
        public static bool TechNodeManager_IsItemUnlocked_Prefix(TechNodeManager __instance, int itemID, ref bool __result)
        {
            if (itemID == ModConstants.SolarModuleItemId)
            {
                __result = __instance.IsTerrainObjectUnlocked(ModConstants.VanillaSolarPanelTerrainId);
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(TechNodeManager), nameof(TechNodeManager.RefreshNodeUnlockInfo))]
        [HarmonyPostfix]
        public static void TechNodeManager_RefreshNodeUnlockInfo_Postfix(TechNodeManager __instance)
        {
            if (__instance == null) return;
            try
            {
                var unlockedObjs = __instance.unlockTerrainObjectIDList;
                var unlockedItems = __instance.unlockItemIDList;

                if (unlockedObjs != null)
                {
                    if (unlockedObjs.Contains(ModConstants.VanillaEnergyStorageTerrainId) &&
                        !unlockedObjs.Contains(ModConstants.ExpandedStorageId))
                    {
                        unlockedObjs.Add(ModConstants.ExpandedStorageId);
                    }

                    if (unlockedItems != null &&
                        unlockedObjs.Contains(ModConstants.VanillaSolarPanelTerrainId) &&
                        !unlockedItems.Contains(ModConstants.SolarModuleItemId))
                    {
                        unlockedItems.Add(ModConstants.SolarModuleItemId);
                    }
                }
            }
            catch (Exception ex)
            {
                ExpandedEnergyStoragePlugin.LogSource?.LogWarning($"[AssetRegistry] RefreshNodeUnlockInfo sync error: {ex.Message}");
            }
        }

        // ------------------------------------------------------------------
        // 5. Industrial Silver Sprite Overrides (Facility & Solar Item)
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(TerrainObject), nameof(TerrainObject.GetDirectionSprites))]
        [HarmonyPrefix]
        public static bool TerrainObject_GetDirectionSprites_Prefix(TerrainObjectAttr m_attr, TerrainObjectData m_objectData, ref Il2CppReferenceArray<Sprite> __result)
        {
            if (m_attr != null && m_attr.id == ModConstants.ExpandedStorageId)
            {
                int spriteIndex = m_objectData != null ? m_objectData.spriteIndex : 0;
                var sprites = TextureTintUtil.GetExpandedStorageDirectionSprites(spriteIndex);
                if (sprites != null && sprites.Length > 0)
                {
                    __result = sprites;
                    return false;
                }
            }
            return true;
        }

        [HarmonyPatch(typeof(GameController), nameof(GameController.GetTerrainObjectIconSprite))]
        [HarmonyPrefix]
        public static bool GameController_GetTerrainObjectIconSprite_Prefix(int m_terrainObjectId, ref Sprite __result)
        {
            if (m_terrainObjectId == ModConstants.ExpandedStorageId)
            {
                var icon = TextureTintUtil.GetExpandedStorageIconSprite();
                if (icon != null)
                {
                    __result = icon;
                    return false;
                }
            }
            return true;
        }

        [HarmonyPatch(typeof(ItemManager), nameof(ItemManager.GetItemSprite), new[] { typeof(int) })]
        [HarmonyPrefix]
        public static bool ItemManager_GetItemSprite_Int_Prefix(int itemId, ref Sprite __result)
        {
            if (itemId == ModConstants.SolarModuleItemId)
            {
                var icon = TextureTintUtil.GetSolarModuleIconSprite();
                if (icon != null)
                {
                    __result = icon;
                    return false;
                }
            }
            return true;
        }

        [HarmonyPatch(typeof(ItemManager), nameof(ItemManager.GetItemSprite), new[] { typeof(ItemData) })]
        [HarmonyPrefix]
        public static bool ItemManager_GetItemSprite_Data_Prefix(ItemData itemData, ref Sprite __result)
        {
            if (itemData != null && itemData.itemId == ModConstants.SolarModuleItemId)
            {
                var icon = TextureTintUtil.GetSolarModuleIconSprite();
                if (icon != null)
                {
                    __result = icon;
                    return false;
                }
            }
            return true;
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        private static void AddRecipeIngredient(List<RecipeItemData> list, int itemId, float count)
        {
            var entry = new RecipeItemData();
            entry.itemId = itemId;
            entry.itemNumber = count;
            list.Add(entry);
        }

        private static bool ContainsTerrainAttr(List<TerrainObjectAttr> list, int id)
        {
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null && list[i].id == id) return true;
            return false;
        }

        private static bool ContainsItemAttr(List<ItemAttr> list, int id)
        {
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null && list[i].itemId == id) return true;
            return false;
        }

        private static bool ContainsRecipeForId(List<RecipeData> list, int id)
        {
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null && list[i].itemId == id) return true;
            return false;
        }
    }
}
