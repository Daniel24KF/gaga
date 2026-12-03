// CHICKENWAR Android texture pass (M4).
//
// AssetRipper exports every texture with its *PC* import settings: uncompressed RGBA,
// often 4096 px, no mipmaps. That is why the first working APK was 2.78 GB and why the
// phone streams far more texture memory than an Adreno needs.
//
// This pass rewrites the import settings once, before the build:
//   * Android platform override -> ETC2 RGBA8 (4 bpp, GLES3 baseline, keeps alpha, no
//     alpha splitting and no crunch, so it looks close to the original DXT set)
//   * max texture size capped (default 2048) so 4K/8K monsters behave
//   * mipmaps enabled for 3D textures only (sprites and GUI stay untouched, otherwise
//     they blur)
//
// Deliberately excluded, because compressing them breaks rendering rather than helping:
// lightmaps (HDR encodings), cookies (projector/spot lookups), terrain splat/control maps
// and anything already in the Editor's own folders.
//
// The pass is bounded by a time budget: with ~20k assets a full reimport can outrun the CI
// job, and stopping early simply leaves the remaining textures as they were - the build is
// always the priority.
using System.Diagnostics;
using UnityEditor;
using UnityEngine;

public static class TextureOptimizer
{
    public static void Optimize(int maxSize, int budgetSeconds)
    {
        string[] guids = AssetDatabase.FindAssets("t:Texture2D", new[] { "Assets" });
        int scanned = 0;
        int changed = 0;
        int skipped = 0;
        Stopwatch watch = Stopwatch.StartNew();

        AssetDatabase.StartAssetEditing();
        try
        {
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path))
                {
                    continue;
                }

                if (IsExcluded(path))
                {
                    skipped++;
                    continue;
                }

                TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
                if (importer == null)
                {
                    continue;
                }

                scanned++;
                bool dirty = false;
                bool uiTexture = importer.textureType == TextureImporterType.Sprite
                                 || importer.textureType == TextureImporterType.GUI
                                 || importer.textureType == TextureImporterType.Cursor;

                if (importer.maxTextureSize > maxSize)
                {
                    importer.maxTextureSize = maxSize;
                    dirty = true;
                }

                if (!uiTexture && !importer.mipmapEnabled)
                {
                    importer.mipmapEnabled = true;
                    dirty = true;
                }

                TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings("Android");
                bool needsPlatform = !android.overridden
                                     || android.maxTextureSize > maxSize
                                     || android.format != TextureImporterFormat.ETC2_RGBA8
                                     || android.crunchedCompression
                                     || android.allowsAlphaSplitting;

                if (needsPlatform)
                {
                    android.overridden = true;
                    android.name = "Android";
                    android.maxTextureSize = maxSize;
                    android.format = TextureImporterFormat.ETC2_RGBA8;
                    android.compressionQuality = 90;
                    android.crunchedCompression = false;
                    android.allowsAlphaSplitting = false;
                    importer.SetPlatformTextureSettings(android);
                    dirty = true;
                }

                if (dirty)
                {
                    importer.SaveAndReimport();
                    changed++;
                }

                if (changed % 200 == 0 && watch.Elapsed.TotalSeconds > budgetSeconds)
                {
                    UnityEngine.Debug.LogWarning("TEXTURES: time budget reached after " + changed
                        + " reimports; the rest keep their original settings");
                    break;
                }
            }
        }
        finally
        {
            AssetDatabase.StopAssetEditing();
            AssetDatabase.Refresh();
            watch.Stop();
        }

        UnityEngine.Debug.Log("TEXTURES: scanned=" + scanned + " changed=" + changed + " excluded="
            + skipped + " maxSize=" + maxSize + " elapsed=" + watch.Elapsed.TotalSeconds.ToString("0.0") + "s");
    }

    private static bool IsExcluded(string path)
    {
        string lower = path.ToLowerInvariant();
        return lower.Contains("lightmap")
               || lower.Contains("cookie")
               || lower.Contains("terrain")
               || lower.Contains("splat")
               || lower.Contains("/editor/")
               || lower.Contains("_control");
    }
}
