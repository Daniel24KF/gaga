// CHICKENWAR runtime optimiser.
//
// WHY THIS EXISTS
// ---------------
// The device is CPU-bound, not fill-bound: the log shows 20-24 fps at render scale 0.45
// (about 1150x720) on a Snapdragon 8 Gen 3. Lowering resolution further does nothing, so the
// remaining cost is per-object work - draw calls, shadow casters, HDR/MSAA bandwidth and
// terrain foliage - not pixels.
//
// ChickenwarTouchControls already sets the QualitySettings presets and the terrain tree/detail
// distances. This component only fills the gaps it leaves, and it never overrides a choice the
// player made in the panel:
//
//   * HDR and MSAA off on every camera (never set anywhere; both cost bandwidth for no gain
//     on this content, and HDR also forces an extra resolve);
//   * camera far clip clamped, so culling actually removes the far half of a map;
//   * terrain detail density capped - `detailObjectDistance` controls how far grass draws,
//     `detailObjectDensity` controls how much of it there is, which is the lever for the
//     tall-grass overdraw the owner reported as the worst case;
//   * terrain basemap distance and detail patches, which are never touched.
//
// Runtime only. No asset, .meta or scene file is modified, so this cannot cause the
// "Preparing routes..." deploy stall that every content pass caused.
//
// Disable at runtime without a rebuild: PlayerPrefs cw_opt_off = 1.
// Tune: cw_far (default 400), cw_grass (detail density, default 0.45).

using UnityEngine;
using UnityEngine.SceneManagement;

public class ChickenwarOptimizer : MonoBehaviour
{
    private const string PrefOff = "cw_opt_off";
    private const string PrefFar = "cw_far";
    private const string PrefGrass = "cw_grass";

    private static bool _booted;
    private bool _disabled;
    private int _applyIn;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (_booted)
        {
            return;
        }

        _booted = true;
        try
        {
            GameObject host = new GameObject("ChickenwarOptimizer");
            Object.DontDestroyOnLoad(host);
            host.AddComponent<ChickenwarOptimizer>();
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("CHICKENWAR optimiser could not start: " + exception.Message);
        }
    }

    private void Awake()
    {
        try
        {
            _disabled = PlayerPrefs.GetInt(PrefOff, 0) == 1;
            if (_disabled)
            {
                Debug.Log("CHICKENWAR optimiser: disabled by " + PrefOff);
                return;
            }

            SceneManager.sceneLoaded += OnSceneLoaded;
            // The touch layer tunes terrains from its own AfterSceneLoad hook. Waiting a few
            // frames means this runs after it, so the two do not fight over the same values.
            _applyIn = 3;
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("CHICKENWAR optimiser disabled: " + exception.Message);
        }
    }

    private void OnDestroy()
    {
        try
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
        }
        catch
        {
        }
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        _applyIn = 3;
    }

    private void Update()
    {
        if (_disabled || _applyIn <= 0)
        {
            return;
        }

        _applyIn--;
        if (_applyIn == 0)
        {
            Apply();
        }
    }

    private void Apply()
    {
        try
        {
            float far = Mathf.Clamp(PlayerPrefs.GetFloat(PrefFar, 400f), 150f, 2000f);
            float grass = Mathf.Clamp(PlayerPrefs.GetFloat(PrefGrass, 0.45f), 0.05f, 1f);

            int cameras = 0;
            Camera[] found = Object.FindObjectsOfType<Camera>();
            for (int index = 0; index < found.Length; index++)
            {
                Camera camera = found[index];
                if (camera == null)
                {
                    continue;
                }

                cameras++;
                // HDR forces a wider render target and a resolve; MSAA is pure bandwidth on a
                // tiled GPU. Neither is set anywhere in the project.
                camera.allowHDR = false;
                camera.allowMSAA = false;

                if (camera.farClipPlane > far)
                {
                    camera.farClipPlane = far;
                }
            }

            Terrain[] terrains = Object.FindObjectsOfType<Terrain>();
            int terrainCount = 0;
            for (int index = 0; index < terrains.Length; index++)
            {
                Terrain terrain = terrains[index];
                if (terrain == null)
                {
                    continue;
                }

                terrainCount++;
                if (terrain.detailObjectDensity > grass)
                {
                    terrain.detailObjectDensity = grass;
                }

                // Detail patches are regenerated per frame around the camera; with a dense
                // grass layer that is a real serial cost, and the visual loss at 400 m is none.
                terrain.collectDetailPatches = false;

                if (terrain.basemapDistance > 150f)
                {
                    terrain.basemapDistance = 150f;
                }

                terrain.Flush();
            }

            Debug.Log("CHICKENWAR optimiser: cameras=" + cameras + " hdr=off msaa=off far=" + far.ToString("0")
                      + " terrains=" + terrainCount + " grass=" + grass.ToString("0.00") + " basemap=150");
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("CHICKENWAR optimiser failed: " + exception.Message);
        }
    }
}
