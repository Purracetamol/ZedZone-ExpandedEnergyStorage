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
        private struct CachedTexturePixels
        {
            public int Width;
            public int Height;
            public FilterMode FilterMode;
            public Color32[] Pixels;
        }

        private static readonly Dictionary<int, Sprite> _tintedSpriteCache = new Dictionary<int, Sprite>();
        private static readonly Dictionary<int, CachedTexturePixels> _readableSheetCache = new Dictionary<int, CachedTexturePixels>();
        private static readonly Dictionary<int, Il2CppReferenceArray<Sprite>> _expandedStorageDirSpritesByIndex = new Dictionary<int, Il2CppReferenceArray<Sprite>>();
        private static Sprite _expandedStorageIconSprite;
        private static Sprite _solarModuleIconSprite;

        public static void ClearCache()
        {
            _tintedSpriteCache.Clear();
            _readableSheetCache.Clear();
            _expandedStorageDirSpritesByIndex.Clear();
            _expandedStorageIconSprite = null;
            _solarModuleIconSprite = null;
        }

        public static Il2CppReferenceArray<Sprite> GetExpandedStorageDirectionSprites(int spriteIndex = 0)
        {
            if (_expandedStorageDirSpritesByIndex.TryGetValue(spriteIndex, out var cached) &&
                cached != null && cached.Length > 0)
            {
                return cached;
            }

            try
            {
                var gc = GameController.instance;
                if (gc == null) return null;

                var vanillaAttr = gc.GetTerrainObjectAttrById(ModConstants.VanillaEnergyStorageTerrainId);
                if (vanillaAttr == null) return null;

                // TerrainObject.GetDirectionSprites returns null if m_objectData is null!
                var probeData = new TerrainObjectData { spriteIndex = spriteIndex };
                var vanillaSprites = TerrainObject.GetDirectionSprites(vanillaAttr, probeData);
                if (vanillaSprites == null || vanillaSprites.Length == 0) return null;

                var result = new Il2CppReferenceArray<Sprite>(vanillaSprites.Length);
                for (int i = 0; i < vanillaSprites.Length; i++)
                {
                    result[i] = CreateIndustrialSilverSprite(vanillaSprites[i], isSolarPanel: false);
                }

                _expandedStorageDirSpritesByIndex[spriteIndex] = result;
                ExpandedEnergyStoragePlugin.LogSource?.LogInfo(
                    $"[Tint] Built {result.Length} direction sprites for Expanded Storage (spriteIndex={spriteIndex}).");
                return result;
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

            var dirSprites = GetExpandedStorageDirectionSprites(0);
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
                        var probeData = new TerrainObjectData { spriteIndex = 0 };
                        var dirSprites = TerrainObject.GetDirectionSprites(solarAttr, probeData);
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
                var tex = ExtractSubTextureCpu(source);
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
                        float desatR = Mathf.Lerp(r, lum, 0.82f);
                        float desatG = Mathf.Lerp(g, lum, 0.82f);
                        float desatB = Mathf.Lerp(b, lum, 0.82f);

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
                    SpriteMeshType.FullRect,
                    source.border);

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

        private static bool TryGetFullSheetPixels(Texture2D srcTex, out CachedTexturePixels sheet)
        {
            sheet = default;
            if (srcTex == null) return false;

            int texId = srcTex.GetInstanceID();
            if (_readableSheetCache.TryGetValue(texId, out sheet) && sheet.Pixels != null)
                return true;

            int srcW = srcTex.width;
            int srcH = srcTex.height;
            if (srcW <= 0 || srcH <= 0) return false;

            Color32[] pixels = null;
            if (srcTex.isReadable)
            {
                var il2cppPixels = srcTex.GetPixels32();
                if (il2cppPixels != null && il2cppPixels.Length == srcW * srcH)
                    pixels = il2cppPixels;
            }

            if (pixels == null)
            {
                // Full-texture blit + full-texture ReadPixels(0, 0, srcW, srcH) avoids D3D11 sub-rect Y-inversion bugs
                // and preserves bottom-left row order in Texture2D.GetPixels32().
                var rt = RenderTexture.GetTemporary(srcW, srcH, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default);
                rt.filterMode = FilterMode.Point;
                var prev = RenderTexture.active;
                Texture2D fullCopy = null;
                try
                {
                    RenderTexture.active = rt;
                    GL.Clear(true, true, Color.clear);
                    Graphics.Blit(srcTex, rt);

                    fullCopy = new Texture2D(srcW, srcH, TextureFormat.RGBA32, false);
                    fullCopy.ReadPixels(new Rect(0, 0, srcW, srcH), 0, 0, false);
                    fullCopy.Apply(false, false);

                    var il2cppPixels = fullCopy.GetPixels32();
                    if (il2cppPixels != null && il2cppPixels.Length == srcW * srcH)
                        pixels = il2cppPixels;
                }
                finally
                {
                    RenderTexture.active = prev;
                    RenderTexture.ReleaseTemporary(rt);
                    if (fullCopy != null)
                        UnityEngine.Object.Destroy(fullCopy);
                }
            }

            if (pixels == null) return false;

            sheet = new CachedTexturePixels
            {
                Width = srcW,
                Height = srcH,
                FilterMode = srcTex.filterMode,
                Pixels = pixels
            };
            _readableSheetCache[texId] = sheet;
            return true;
        }

        private static Texture2D ExtractSubTextureCpu(Sprite sprite)
        {
            var srcTex = sprite.texture;
            if (!TryGetFullSheetPixels(srcTex, out var sheet))
                return null;

            Rect fullRect = sprite.rect;
            int outW = Mathf.Max(1, Mathf.RoundToInt(fullRect.width));
            int outH = Mathf.Max(1, Mathf.RoundToInt(fullRect.height));

            Rect texRect;
            Vector2 texOffset = Vector2.zero;

            if (sprite.packed && sprite.packingMode == SpritePackingMode.Tight)
            {
                // Tight-packed sprites throw on sprite.textureRect; derive exact UV bounding box instead.
                var uvs = sprite.uv;
                if (uvs != null && uvs.Length > 0)
                {
                    float minU = 1f, minV = 1f, maxU = 0f, maxV = 0f;
                    for (int i = 0; i < uvs.Length; i++)
                    {
                        if (uvs[i].x < minU) minU = uvs[i].x;
                        if (uvs[i].y < minV) minV = uvs[i].y;
                        if (uvs[i].x > maxU) maxU = uvs[i].x;
                        if (uvs[i].y > maxV) maxV = uvs[i].y;
                    }
                    texRect = new Rect(
                        minU * sheet.Width,
                        minV * sheet.Height,
                        (maxU - minU) * sheet.Width,
                        (maxV - minV) * sheet.Height);
                }
                else
                {
                    texRect = fullRect;
                }
            }
            else
            {
                try
                {
                    texRect = sprite.textureRect;
                    texOffset = sprite.textureRectOffset;
                }
                catch
                {
                    texRect = fullRect;
                    texOffset = Vector2.zero;
                }
            }

            int rx = Mathf.Clamp(Mathf.RoundToInt(texRect.x), 0, Mathf.Max(0, sheet.Width - 1));
            int ry = Mathf.Clamp(Mathf.RoundToInt(texRect.y), 0, Mathf.Max(0, sheet.Height - 1));
            int copyW = Mathf.Clamp(Mathf.RoundToInt(texRect.width), 1, sheet.Width - rx);
            int copyH = Mathf.Clamp(Mathf.RoundToInt(texRect.height), 1, sheet.Height - ry);

            int dstOffX = Mathf.Clamp(Mathf.RoundToInt(texOffset.x), 0, Mathf.Max(0, outW - copyW));
            int dstOffY = Mathf.Clamp(Mathf.RoundToInt(texOffset.y), 0, Mathf.Max(0, outH - copyH));

            var outPixels = new Color32[outW * outH];
            for (int y = 0; y < copyH; y++)
            {
                int srcRow = (ry + y) * sheet.Width + rx;
                int dstRow = (dstOffY + y) * outW + dstOffX;
                for (int x = 0; x < copyW; x++)
                {
                    outPixels[dstRow + x] = sheet.Pixels[srcRow + x];
                }
            }

            var copy = new Texture2D(outW, outH, TextureFormat.RGBA32, false);
            copy.filterMode = sheet.FilterMode;
            copy.wrapMode = TextureWrapMode.Clamp;
            copy.SetPixels32(outPixels);
            copy.Apply(false, false);

            ExpandedEnergyStoragePlugin.LogSource?.LogInfo(
                $"[Tint] Extracted '{sprite.name}' sheet={sheet.Width}x{sheet.Height} rect=({fullRect.x:0},{fullRect.y:0},{fullRect.width:0}x{fullRect.height:0}) " +
                $"texRect=({rx},{ry},{copyW}x{copyH}) offset=({dstOffX},{dstOffY}) packed={sprite.packed} rot={sprite.packingRotation} ppu={sprite.pixelsPerUnit:0.##}");

            return copy;
        }
    }
}
