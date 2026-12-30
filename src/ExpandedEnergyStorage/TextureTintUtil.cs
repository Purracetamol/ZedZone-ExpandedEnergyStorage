using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace ExpandedEnergyStorage
{
    /// <summary>
    /// Generates silver-white / light-gray industrial tinted copies of vanilla sprites at runtime
    /// without mutating any original texture or sprite assets.
    /// </summary>
    internal static class TextureTintUtil
    {
        private static readonly Dictionary<int, Sprite> _tintedSpriteCache = new Dictionary<int, Sprite>();
        private static Il2CppReferenceArray<Sprite> _expandedStorageDirSprites;
        private static Sprite _expandedStorageIconSprite;
        private static Sprite _solarModuleIconSprite;

        public static void ClearCache()
        {
            _tintedSpriteCache.Clear();
            _expandedStorageDirSprites = null;
            _expandedStorageIconSprite = null;
            _solarModuleIconSprite = null;
        }

        public static Il2CppReferenceArray<Sprite> GetExpandedStorageDirectionSprites()
        {
            if (_expandedStorageDirSprites != null && _expandedStorageDirSprites.Length > 0)
                return _expandedStorageDirSprites;

            try
            {
                var gc = GameController.instance;
                if (gc == null) return null;

                var vanillaAttr = gc.GetTerrainObjectAttrById(ModConstants.VanillaEnergyStorageTerrainId);
                if (vanillaAttr == null) return null;

                var vanillaSprites = TerrainObject.GetDirectionSprites(vanillaAttr, null);
                if (vanillaSprites == null || vanillaSprites.Length == 0) return null;

                var result = new Il2CppReferenceArray<Sprite>(vanillaSprites.Length);
                for (int i = 0; i < vanillaSprites.Length; i++)
                {
                    result[i] = CreateIndustrialSilverSprite(vanillaSprites[i], isSolarPanel: false);
                }

                _expandedStorageDirSprites = result;
                return _expandedStorageDirSprites;
            }
            catch (Exception ex)
            {
                ExpandedEnergyStoragePlugin.LogSource?.LogWarning($"[Tint] Failed to build direction sprites: {ex.Message}");
                return null;
            }
        }

        public static Sprite GetExpandedStorageIconSprite()
        {
            if (_expandedStorageIconSprite != null)
                return _expandedStorageIconSprite;

            var dirSprites = GetExpandedStorageDirectionSprites();
            if (dirSprites != null && dirSprites.Length > 0 && dirSprites[0] != null)
            {
                _expandedStorageIconSprite = dirSprites[0];
                return _expandedStorageIconSprite;
            }

            try
            {
                var gc = GameController.instance;
                if (gc != null)
                {
                    var vanillaIcon = gc.GetTerrainObjectIconSprite(ModConstants.VanillaEnergyStorageTerrainId);
                    if (vanillaIcon != null)
                    {
                        _expandedStorageIconSprite = CreateIndustrialSilverSprite(vanillaIcon, isSolarPanel: false);
                        return _expandedStorageIconSprite;
                    }
                }
            }
            catch (Exception ex)
            {
                ExpandedEnergyStoragePlugin.LogSource?.LogWarning($"[Tint] Failed to build storage icon: {ex.Message}");
            }

            return null;
        }

        public static Sprite GetSolarModuleIconSprite()
        {
            if (_solarModuleIconSprite != null)
                return _solarModuleIconSprite;

            try
            {
                Sprite source = null;
                var gc = GameController.instance;
                if (gc != null)
                {
                    var solarAttr = gc.GetTerrainObjectAttrById(ModConstants.VanillaSolarPanelTerrainId);
                    if (solarAttr != null)
                    {
                        var dirSprites = TerrainObject.GetDirectionSprites(solarAttr, null);
                        if (dirSprites != null && dirSprites.Length > 0)
                            source = dirSprites[0];
                    }

                    if (source == null)
                        source = gc.GetTerrainObjectIconSprite(ModConstants.VanillaSolarPanelTerrainId);
                }

                // Fallback to vanilla solar charger box icon if terrain sprite is not yet loaded.
                if (source == null && ItemManager.instance != null)
                    source = ItemManager.instance.GetItemSprite(1067);

                if (source != null)
                {
                    _solarModuleIconSprite = CreateIndustrialSilverSprite(source, isSolarPanel: true);
                    return _solarModuleIconSprite;
                }
            }
            catch (Exception ex)
            {
                ExpandedEnergyStoragePlugin.LogSource?.LogWarning($"[Tint] Failed to build solar module icon: {ex.Message}");
            }

            return null;
        }

        public static Sprite CreateIndustrialSilverSprite(Sprite source, bool isSolarPanel)
        {
            if (source == null || source.texture == null)
                return source;

            int cacheKey = source.GetInstanceID() ^ (isSolarPanel ? 0x55AA33 : 0x112233);
            if (_tintedSpriteCache.TryGetValue(cacheKey, out var cached) && cached != null)
                return cached;

            try
            {
                var tex = ExtractSubTexture(source);
                if (tex == null) return source;

                var pixels = tex.GetPixels32();
                for (int i = 0; i < pixels.Length; i++)
                {
                    Color32 c = pixels[i];
                    if (c.a == 0) continue;

                    float r = c.r / 255f;
                    float g = c.g / 255f;
                    float b = c.b / 255f;
                    float lum = 0.299f * r + 0.587f * g + 0.114f * b;

                    if (isSolarPanel)
                    {
                        // Keep dark photovoltaic cells sleek cool blue-slate, turn frame into crisp silver-white.
                        bool isBlueCell = (b > r + 0.08f && b > g + 0.02f) || lum < 0.30f;
                        if (isBlueCell)
                        {
                            r = Mathf.Clamp01(lum * 0.72f + 0.05f);
                            g = Mathf.Clamp01(lum * 0.88f + 0.08f);
                            b = Mathf.Clamp01(lum * 1.12f + 0.14f);
                        }
                        else
                        {
                            float silver = Mathf.Clamp01(lum * 1.18f + 0.16f);
                            r = Mathf.Clamp01(silver * 0.96f);
                            g = Mathf.Clamp01(silver * 0.98f);
                            b = Mathf.Clamp01(silver * 1.02f);
                        }
                    }
                    else
                    {
                        // Industrial silver-white / light-gray chassis with subtle cool metallic tint.
                        // Desaturate strongly while preserving panel lines and dark accents.
                        float desatR = Mathf.Lerp(r, lum, 0.82f);
                        float desatG = Mathf.Lerp(g, lum, 0.82f);
                        float desatB = Mathf.Lerp(b, lum, 0.82f);

                        // Lift midtones and highlights into crisp light gray / silver.
                        float lift = lum > 0.18f ? (0.14f + 0.12f * lum) : 0.04f;
                        r = Mathf.Clamp01(desatR * 1.15f + lift * 0.95f);
                        g = Mathf.Clamp01(desatG * 1.17f + lift * 0.98f);
                        b = Mathf.Clamp01(desatB * 1.22f + lift * 1.04f);
                    }

                    pixels[i] = new Color32(
                        (byte)Mathf.RoundToInt(r * 255f),
                        (byte)Mathf.RoundToInt(g * 255f),
                        (byte)Mathf.RoundToInt(b * 255f),
                        c.a);
                }

                tex.SetPixels32(pixels);
                tex.Apply(false, false);

                Vector2 pivot = new Vector2(
                    source.rect.width > 0f ? source.pivot.x / source.rect.width : 0.5f,
                    source.rect.height > 0f ? source.pivot.y / source.rect.height : 0.5f);

                var tinted = Sprite.Create(
                    tex,
                    new Rect(0f, 0f, tex.width, tex.height),
                    pivot,
                    source.pixelsPerUnit,
                    0u,
                    SpriteMeshType.FullRect);

                tinted.name = source.name + "_IndustrialSilver";
                tinted.hideFlags = HideFlags.DontUnloadUnusedAsset;
                tex.hideFlags = HideFlags.DontUnloadUnusedAsset;

                _tintedSpriteCache[cacheKey] = tinted;
                return tinted;
            }
            catch (Exception ex)
            {
                ExpandedEnergyStoragePlugin.LogSource?.LogWarning($"[Tint] Failed tinting sprite '{source.name}': {ex.Message}");
                return source;
            }
        }

        private static Texture2D ExtractSubTexture(Sprite sprite)
        {
            var srcTex = sprite.texture;
            if (srcTex == null) return null;

            Rect rect = sprite.textureRect;
            int w = Mathf.Max(1, Mathf.RoundToInt(rect.width));
            int h = Mathf.Max(1, Mathf.RoundToInt(rect.height));

            var rt = RenderTexture.GetTemporary(srcTex.width, srcTex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var prev = RenderTexture.active;
            try
            {
                Graphics.Blit(srcTex, rt);
                RenderTexture.active = rt;

                var copy = new Texture2D(w, h, TextureFormat.RGBA32, false);
                copy.filterMode = srcTex.filterMode;
                copy.wrapMode = TextureWrapMode.Clamp;

                // ReadPixels uses bottom-left origin in Unity GL; Graphics.Blit preserves bottom-left orientation.
                int rx = Mathf.Clamp(Mathf.RoundToInt(rect.x), 0, Mathf.Max(0, srcTex.width - w));
                int ry = Mathf.Clamp(Mathf.RoundToInt(rect.y), 0, Mathf.Max(0, srcTex.height - h));
                copy.ReadPixels(new Rect(rx, ry, w, h), 0, 0);
                copy.Apply(false, false);
                return copy;
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
            }
        }
    }
}
