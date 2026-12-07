// CHICKENWAR mobile layer (M3 + M4): touch controls, camera, graphics presets.
//
// WHY THIS EXISTS
// ---------------
// The game's own input class (BCKeyInput, decompiled) reads Unity's *new* Input System
// directly:
//
//     Keyboard.current         -> all movement/action keys (KeyCode -> Key table)
//     Mouse.current.delta      -> look, multiplied by 0.075 inside the game
//     Mouse.current.scroll     -> wheel
//
// On a phone both devices are null, so the game renders but never receives input. This
// component creates a virtual Keyboard and Mouse (only when the real ones are absent) and
// drives them from the touchscreen.
//
// THE CAMERA BUG THIS FIXES
// -------------------------
// The first version moved the virtual mouse *position* and hoped the Input System would
// derive Mouse.delta from it. It does not: delta is a field of MouseState that the native
// backend fills in, so a synthesised mouse must set it explicitly. The swipe therefore
// produced a moving cursor and zero rotation. Now MouseState is queued every frame with
// position, delta, scroll and button bits, which is exactly what the game polls.
//
// WHAT THE MENU-BLOCKING BUG WAS
// ------------------------------
// The overlay used to draw everywhere, including over the game's own screens. Because the
// buttons are drawn on top, the FIRE button sat exactly on DEPLOY and the deployment screen
// became impossible to leave. Two fixes, both structural rather than cosmetic:
//
//   1. the overlay is *gated*: it only shows when the game is not showing menu UI. Menu
//      detection looks for the game's own buttons (RaycastAll against active Selectables)
//      plus its menu words (DEPLOY / MAIN MENU / SETTINGS / LOADOUT), re-checked a few
//      times a second.
//   2. when a touch lands on the game's own UI, it is *passed through* instead of being
//      claimed: the virtual mouse is parked on that point with the left button held, so
//      DEPLOY, the loadout sliders and the language switches all work with a finger.
//
// That second rule also means the controls can never steal a menu tap, whatever the gate
// decides. A gate that is briefly wrong costs a wasted tap, not a stuck screen.
//
// SETTINGS LIVE IN THE GAME'S OWN MENU
// ------------------------------------
// There is no floating gear button. Settings are appended into the panel that opens when
// the player presses the game's SETTINGS button: rows are built from the game's own font
// so they read as part of the menu. Only if that panel cannot be identified (a TMP-only
// build, or a menu shape we do not recognise) does the hidden two-finger corner hold open
// the plain fallback panel, so the setting is never unreachable.
//
// DESIGN NOTES
// ------------
// * All UI is IMGUI for drawing plus manual hit testing against Touchscreen positions, so
//   it works without a Canvas or an EventSystem of our own, and without the GUI swallowing
//   touches.
// * Per-frame work reuses cached collections: no allocation in the hot path, because
//   IL2CPP runs Boehm GC and per-frame garbage shows up as hitches.
// * Every touch has a stable role (move / look / button / ui) decided when the finger
//   lands, so the stick and the camera never fight over the same finger, and buttons never
//   rotate the camera.
// * On PC (real keyboard AND mouse present) the overlay stays dormant and the original
//   controls are untouched.
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;

public class ChickenwarTouchControls : MonoBehaviour
{
    private const float StickDeadzone = 0.18f;
    private const float LookDeadzone = 1.5f;       // px, kills jitter on a resting finger
    private const float MaxLookStep = 160f;        // px per frame, kills swipe jumps
    private const string PrefSens = "cw_look_sens";
    // Four independent direction signs. The camera and the stick are separate systems and
    // sharing one flag between them is exactly how fixing the camera broke the stick.
    private const string PrefSignLookX = "cw_sign_look_x";
    private const string PrefSignLookY = "cw_sign_look_y";
    private const string PrefSignMoveX = "cw_sign_move_x";
    private const string PrefSignMoveY = "cw_sign_move_y";
    private const string PrefScale = "cw_render_scale";
    private const string PrefVersion = "cw_prefs_version";
    private const int PrefsVersion = 4;
    private const string PrefMipLimit = "cw_mip_limit";
    private const string PrefResTarget = "cw_res_target";
    private const string PrefShadows = "cw_shadows";
    private const string PrefSkyLight = "cw_sky_light";
    private const string PrefWarm = "cw_warm_shaders";
    private const string PrefStick = "cw_stick_scale";
    private const string PrefPreset = "cw_quality";
    private const string PrefHidden = "cw_hidden";
    private const string PrefFps = "cw_fps";

    private static ChickenwarTouchControls _instance;

    private enum Role
    {
        None,
        Move,
        Look,
        Button,
        Ui,
    }

    private struct Hit
    {
        public string Label;
        public Rect Area;
    }

    private Keyboard _keyboard;
    private Mouse _mouse;
    private Touchscreen _touchscreen;

    private readonly HashSet<Key> _held = new HashSet<Key>();
    private readonly Dictionary<int, Role> _roles = new Dictionary<int, Role>();
    private readonly Dictionary<int, string> _buttonTouch = new Dictionary<int, string>();
    private readonly Dictionary<int, Vector2> _lastPosition = new Dictionary<int, Vector2>();
    private readonly HashSet<int> _alive = new HashSet<int>();
    private readonly HashSet<Key> _pushedKeys = new HashSet<Key>();
    private Key[] _keyBuffer = new Key[8];
    private bool _pushedFire;
    private bool _pushedAim;
    private Vector2 _pushedPosition = new Vector2(-1f, -1f);
    private readonly List<int> _released = new List<int>();
    private readonly List<Hit> _hits = new List<Hit>();
    private readonly List<RaycastResult> _raycastResults = new List<RaycastResult>();

    private Vector2 _lookDelta;
    private float _wheel;
    private bool _fire;
    private bool _aim;
    private bool _aimLatched;
    private string _aimScene;

    private int _moveTouch = -1;
    private Vector2 _stickOrigin;
    private Vector2 _stickCurrent;

    private int _uiTouch = -1;
    private Vector2 _uiPosition;
    private PointerEventData _pointerData;

    private float _sens = 1f;
    private float _stickScale = 1f;
    private int _signLookX = -1;
    private int _signLookY = -1;
    private int _signMoveX = 1;
    private int _signMoveY = -1;
    private float _renderScale = 0.85f;
    private float _scaleCeiling = 0.85f;
    private int _mipLimit;
    private int _resTarget;
    private int _nativeScreenWidth;
    private int _nativeScreenHeight;
    private bool _shadows = true;
    private readonly List<Behaviour> _disabledDesktopDisplays = new List<Behaviour>();
    private System.Type _desktopDisplayType;
    private bool _desktopDisplaySearched;
    private float _desktopDisplayScanAt;
    private float _shadowCheckAt;
    private bool _skyLight = true;
    private bool _warmShaders;
    private string _lightingScene;
    private float _autoAt;
    private int _autoStrikes;
    private bool _hidden;
    private bool _panelOpen;
    private bool _showFps;
    private int _preset = 1;

    private bool _dormant;
    private bool _layoutReady;
    private float _buttonRadius;
    private Vector2 _stickCentre;
    private float _fpsAccumulator;
    private int _fpsFrames;
    private int _fps;
    private int _fpsBelow;
    private int _perfSteps;

    // menu gate
    private bool _menuActive;
    private float _menuScanAt;
    private int _menuButtons;
    private int _menuLabels;

    // settings bridge
    private Button _settingsButton;
    private bool _settingsHooked;
    private float _settingsOpenedAt = -1f;
    private GameObject _injectedPanel;
    private float _injectScanAt;
    private float _cornerHoldStart = -1f;

    private GUIStyle _style;
    private readonly Dictionary<Button, string> _labelCache = new Dictionary<Button, string>();

    private static readonly string[] PanelCaptions =
    {
        "LOOK X", "LOOK Y", "MOVE X", "MOVE Y", "RESOLUTION", "RENDER SCALE",
        "MIPMAP LIMIT", "SHADOWS", "QUALITY", "SENSITIVITY", "CONTROLS", "SKY LIGHT",
        "SHADER WARM",
    };

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (_instance != null)
        {
            return;
        }

        GameObject host = new GameObject("ChickenwarTouchControls");
        Object.DontDestroyOnLoad(host);
        _instance = host.AddComponent<ChickenwarTouchControls>();
        host.AddComponent<ChickenwarDiagnostics>();
        Debug.Log("CHICKENWAR mobile layer: booted");
    }

    private void Awake()
    {
        _instance = this;
        _sens = PlayerPrefs.GetFloat(PrefSens, 1f);
        // Defaults come from what two device reports said, not from theory: drag-right turns
        // the camera the wrong way on both axes, and pushing the stick forward walks backward.
        // The panel carries one switch per axis, and the values are written to the log so the
        // next report is a number instead of a sentence.
        // Third report, third answer for the horizontal axis: flipped reads wrong, so it ships
        // unflipped, and values saved by earlier builds are discarded rather than migrated.
        if (PlayerPrefs.GetInt(PrefVersion, 0) < PrefsVersion)
        {
            PlayerPrefs.SetInt(PrefVersion, PrefsVersion);
            PlayerPrefs.SetInt(PrefSignLookX, 1);
            PlayerPrefs.SetInt(PrefSignLookY, -1);
            PlayerPrefs.SetInt(PrefSignMoveX, 1);
            PlayerPrefs.SetInt(PrefSignMoveY, -1);
            PlayerPrefs.SetFloat(PrefScale, 0.85f);
            PlayerPrefs.SetInt(PrefMipLimit, 1);
            PlayerPrefs.SetInt(PrefResTarget, 0);
            PlayerPrefs.SetInt(PrefShadows, 1);
            PlayerPrefs.SetInt(PrefFps, 1);
            PlayerPrefs.Save();
        }

        _signLookX = LoadSign(PrefSignLookX, 1);
        _signLookY = LoadSign(PrefSignLookY, -1);
        _signMoveX = LoadSign(PrefSignMoveX, 1);
        _signMoveY = LoadSign(PrefSignMoveY, -1);
        _renderScale = PlayerPrefs.GetFloat(PrefScale, 0.85f);
        _scaleCeiling = _renderScale;
        _mipLimit = PlayerPrefs.GetInt(PrefMipLimit, 1);
        _resTarget = PlayerPrefs.GetInt(PrefResTarget, 0);
        _shadows = PlayerPrefs.GetInt(PrefShadows, 1) == 1;
        if (Application.platform == RuntimePlatform.Android && PlayerPrefs.GetInt("cw_battle_perf55_initialized", 0) == 0)
        {
            // One-time opt-in default for the experimental performance build. The existing
            // quality and shadow controls remain available and retain later user choices.
            PlayerPrefs.SetInt(PrefPreset, 0);
            PlayerPrefs.SetInt(PrefShadows, 0);
            PlayerPrefs.SetInt("cw_battle_perf55_initialized", 1);
            PlayerPrefs.Save();
            _shadows = false;
        }
        _skyLight = PlayerPrefs.GetInt(PrefSkyLight, 1) == 1;
        _warmShaders = PlayerPrefs.GetInt(PrefWarm, 0) == 1;
        _stickScale = PlayerPrefs.GetFloat(PrefStick, 1f);
        _preset = PlayerPrefs.GetInt(PrefPreset, 1);
        _hidden = PlayerPrefs.GetInt(PrefHidden, 0) == 1;
        _showFps = PlayerPrefs.GetInt(PrefFps, 1) == 1;

        Application.targetFrameRate = 60;
        QualitySettings.vSyncCount = 0;
        Screen.sleepTimeout = SleepTimeout.NeverSleep;
        EnableDynamicResolution();
        ApplyRenderScale();
        ApplyMipLimit();
        QualitySettings.shadows = _shadows ? ShadowQuality.All : ShadowQuality.Disable;
        ForceLandscape();
        EnterImmersive();

        if (Application.platform == RuntimePlatform.Android)
        {
            // Remember the unscaled screen dimensions before requesting a new backbuffer.
            _nativeScreenWidth = Mathf.Max(Screen.width, Screen.height);
            _nativeScreenHeight = Mathf.Min(Screen.width, Screen.height);
            // New preference, so upgrades start at 720p but the player can restore native.
            int target = PlayerPrefs.GetInt("cw_android_output_height", 720);
            _resTarget = target;
            _renderScale = 1f;
            _scaleCeiling = 1f;
            ApplyRenderScale();
            ApplyAndroidOutputResolution(target);
        }
        ApplyPreset(_preset, false);
    }

    // This is a desktop FPS composed for a wide frame. The device screenshot showed it
    // rendering as a letterboxed strip in the middle of a portrait screen, which wastes two
    // thirds of the display and shrinks every control into a few pixels. The build settings
    // ask for landscape too; this enforces it even if the manifest disagrees, and re-applies
    // it if the user rotates.
    private static void ForceLandscape()
    {
        try
        {
            Screen.autorotateToPortrait = false;
            Screen.autorotateToPortraitUpsideDown = false;
            Screen.autorotateToLandscapeLeft = true;
            Screen.autorotateToLandscapeRight = true;
            // Unity has no SensorLandscape value (that is the Android SDK's): AutoRotation
            // restricted to the two landscape flags *is* sensor landscape, and it is the only
            // spelling that compiles here - CS0117 killed run 47128752880.
            Screen.orientation = ScreenOrientation.AutoRotation;
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("CHICKENWAR orientation lock failed: " + exception.Message);
        }
    }

    private void OnApplicationFocus(bool focused)
    {
        if (!focused)
        {
            ReleaseAim();
            if (_mouse != null) PushMouse();
        }
        else if (Screen.width < Screen.height)
        {
            ForceLandscape();
        }
    }

    private void OnApplicationPause(bool paused)
    {
        if (paused)
        {
            ReleaseAim();
            if (_mouse != null) PushMouse();
        }
    }

    private void ReleaseAim()
    {
        _aimLatched = false;
        _aim = false;
    }

    // The screenshot showed Android's shade pulled down over the game: a look-swipe that
    // starts on the top edge belongs to the system, not to us. Immersive mode removes the
    // strip that accepts those swipes, so the camera keeps the whole screen.
    private static void EnterImmersive()
    {
        if (Application.platform != RuntimePlatform.Android)
        {
            return;
        }

        try
        {
            using (AndroidJavaClass player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (AndroidJavaObject activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (AndroidJavaObject window = activity.Call<AndroidJavaObject>("getWindow"))
            {
                AndroidJavaObject decor = window.Call<AndroidJavaObject>("getDecorView");
                activity.Call("runOnUiThread", new AndroidJavaRunnable(() =>
                {
                    // SYSTEM_UI_FLAG_FULLSCREEN | HIDE_NAVIGATION | LAYOUT_FULLSCREEN
                    // | LAYOUT_STABLE | IMMERSIVE_STICKY
                    decor.Call("setSystemUiVisibility", 0x00000004 | 0x00000002 | 0x00000400
                        | 0x00000100 | 0x00001000);
                }));
            }
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("CHICKENWAR immersive mode unavailable: " + exception.Message);
        }
    }

    // Experimental Android-only workaround for the desktop display Update exception.
    // Only disable already-enabled instances during gameplay, and restore those instances
    // in MainMenu: this component also manages display settings, not just the failing call.
    private void UpdateDesktopDisplayWorkaround()
    {
        if (Application.platform != RuntimePlatform.Android || Time.unscaledTime < _desktopDisplayScanAt)
            return;
        _desktopDisplayScanAt = Time.unscaledTime + 2f;
        try
        {
            string scene = SceneManager.GetActiveScene().name;
            if (string.IsNullOrEmpty(scene) || scene.IndexOf("MainMenu", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                RestoreDesktopDisplays();
                return;
            }
            if (!_desktopDisplaySearched)
            {
                _desktopDisplaySearched = true;
                foreach (System.Reflection.Assembly assembly in System.AppDomain.CurrentDomain.GetAssemblies())
                {
                    _desktopDisplayType = assembly.GetType("BodycamPrototype.BCDisplaySettings", false);
                    if (_desktopDisplayType != null) break;
                }
            }
            if (_desktopDisplayType == null) return;
            foreach (Object component in Object.FindObjectsOfType(_desktopDisplayType))
            {
                Behaviour behaviour = component as Behaviour;
                if (behaviour == null || !behaviour.enabled) continue;
                behaviour.enabled = false;
                _disabledDesktopDisplays.Add(behaviour);
                Debug.Log("CHICKENWAR: suspended desktop display updater during battle (experimental)");
            }
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("CHICKENWAR display workaround unavailable: " + exception.Message);
            _desktopDisplayScanAt = Time.unscaledTime + 30f;
        }
    }

    private void RestoreDesktopDisplays()
    {
        foreach (Behaviour behaviour in _disabledDesktopDisplays)
        {
            if (behaviour != null) behaviour.enabled = true;
        }
        _disabledDesktopDisplays.Clear();
    }

    // Low-only targeted bypass of known broken post-processing passes. The layer stays on.
    private readonly Dictionary<Object, object> _postOriginal = new Dictionary<Object, object>();
    private readonly Dictionary<Object, System.Reflection.FieldInfo> _postFields = new Dictionary<Object, System.Reflection.FieldInfo>();
    private string _postScene;
    private float _postScanAt;

    private static System.Type PostType(string name)
    {
        foreach (System.Reflection.Assembly assembly in System.AppDomain.CurrentDomain.GetAssemblies())
        {
            System.Type type = assembly.GetType(name, false);
            if (type != null) return type;
        }
        return null;
    }

    private void RestorePostSettings()
    {
        foreach (KeyValuePair<Object, object> entry in _postOriginal)
        {
            try { if (entry.Key != null) _postFields[entry.Key].SetValue(entry.Key, entry.Value); }
            catch (System.Exception exception) { Debug.LogWarning("CHICKENWAR post restore: " + exception.Message); }
        }
        _postOriginal.Clear();
        _postFields.Clear();
    }

    private void OverridePostSetting(Object target, System.Reflection.FieldInfo field, object value)
    {
        object original = field.GetValue(target);
        if (object.Equals(original, value)) return;
        if (!_postOriginal.ContainsKey(target))
        {
            _postOriginal.Add(target, original);
            _postFields.Add(target, field);
        }
        field.SetValue(target, value);
        Debug.Log("CHICKENWAR Low post: " + target.GetType().Name + "." + field.Name + "=" + value);
    }

    private void UpdatePostSettings()
    {
        if (Application.platform != RuntimePlatform.Android) return;
        string scene = SceneManager.GetActiveScene().name;
        bool battle = !string.IsNullOrEmpty(scene) && scene.IndexOf("MainMenu", System.StringComparison.OrdinalIgnoreCase) < 0;
        if (_postScene != scene || !battle || _preset != 0)
        {
            RestorePostSettings();
            _postScene = scene;
            if (!battle || _preset != 0) return;
            _postScanAt = 0f;
        }
        if (Time.unscaledTime < _postScanAt) return;
        _postScanAt = Time.unscaledTime + 5f;
        try
        {
            System.Type layerType = PostType("UnityEngine.Rendering.PostProcessing.PostProcessLayer");
            if (layerType != null)
            {
                var aa = layerType.GetField("antialiasingMode");
                if (aa != null && aa.FieldType.IsEnum)
                {
                    object none = System.Enum.Parse(aa.FieldType, "None");
                    foreach (Object layer in Object.FindObjectsOfType(layerType))
                        if (aa.GetValue(layer).ToString() == "SubpixelMorphologicalAntialiasing")
                            OverridePostSetting(layer, aa, none);
                }
            }
            System.Type volumeType = PostType("UnityEngine.Rendering.PostProcessing.PostProcessVolume");
            if (volumeType == null) return;
            var profileProperty = volumeType.GetProperty("profile");
            if (profileProperty == null) return;
            foreach (Object volume in Object.FindObjectsOfType(volumeType))
            {
                object profile = profileProperty.GetValue(volume, null); // runtime clone, not shared asset
                if (profile == null) continue;
                var field = profile.GetType().GetField("settings");
                var settings = field == null ? null : field.GetValue(profile) as System.Collections.IEnumerable;
                if (settings == null) continue;
                foreach (object setting in settings)
                {
                    Object target = setting as Object;
                    if (target == null) continue;
                    string name = target.GetType().FullName;
                    if (name != "UnityEngine.Rendering.PostProcessing.Bloom" && name != "UnityEngine.Rendering.PostProcessing.ColorGrading") continue;
                    var active = target.GetType().GetField("active");
                    if (active != null && active.FieldType == typeof(bool)) OverridePostSetting(target, active, false);
                }
            }
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("CHICKENWAR Low post workaround unavailable: " + exception.Message);
            _postScanAt = Time.unscaledTime + 30f;
        }
    }

    // BCWeapon's casing-eject method returns when casingPrefab is null. Clear only that
    // visual prefab on active weapons; bullets, hits, muzzle effects and audio are untouched.
    // Weapon instances can appear during battle, so this is reapplied periodically.
    private readonly Dictionary<Object, GameObject> _weaponCasings = new Dictionary<Object, GameObject>();
    private System.Type _weaponType;
    private System.Reflection.FieldInfo _casingField;
    private float _casingScanAt;
    private string _casingScene;
    private bool _casingTypeReported;

    private void RestoreWeaponCasings()
    {
        if (_casingField != null)
        {
            foreach (KeyValuePair<Object, GameObject> entry in _weaponCasings)
            {
                try
                {
                    if (entry.Key != null && entry.Value != null && _casingField.GetValue(entry.Key) == null)
                        _casingField.SetValue(entry.Key, entry.Value);
                }
                catch (System.Exception exception)
                {
                    Debug.LogWarning("CHICKENWAR casing restore: " + exception.Message);
                }
            }
        }
        _weaponCasings.Clear();
    }

    private void UpdateWeaponCasings()
    {
        if (Application.platform != RuntimePlatform.Android) return;
        string scene = SceneManager.GetActiveScene().name;
        bool battle = !string.IsNullOrEmpty(scene) && scene.IndexOf("MainMenu", System.StringComparison.OrdinalIgnoreCase) < 0;
        if (_casingScene != scene || !battle)
        {
            RestoreWeaponCasings();
            _casingScene = scene;
            if (!battle) return;
            _casingScanAt = 0f;
        }
        if (Time.unscaledTime < _casingScanAt) return;
        _casingScanAt = Time.unscaledTime + 1f;
        try
        {
            if (_weaponType == null) _weaponType = PostType("BodycamPrototype.BCWeapon");
            if (_weaponType == null) return;
            if (_casingField == null) _casingField = _weaponType.GetField("casingPrefab");
            if (_casingField == null || _casingField.FieldType != typeof(GameObject))
            {
                if (!_casingTypeReported)
                {
                    Debug.LogWarning("CHICKENWAR casing: BCWeapon.casingPrefab unavailable");
                    _casingTypeReported = true;
                }
                return;
            }
            int changed = 0;
            foreach (Object weapon in Object.FindObjectsOfType(_weaponType))
            {
                GameObject prefab = _casingField.GetValue(weapon) as GameObject;
                if (prefab == null) continue;
                if (!_weaponCasings.ContainsKey(weapon)) _weaponCasings.Add(weapon, prefab);
                _casingField.SetValue(weapon, null);
                changed++;
            }
            if (changed > 0) Debug.Log("CHICKENWAR casing: suppressed prefab on " + changed + " weapon(s)");
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("CHICKENWAR casing suppression unavailable: " + exception.Message);
            _casingScanAt = Time.unscaledTime + 30f;
        }
    }

    private void OnDestroy()
    {
        RestoreWeaponCasings();
        RestorePostSettings();
    }

    private void Update()
    {
        if (_dormant)
        {
            return;
        }

        try
        {
            UpdateDesktopDisplayWorkaround();
            UpdatePostSettings();
            UpdateWeaponCasings();
            // Reapply selected shadow and Low quality limits if game code overwrites them.
            // The post-processing layer itself stays enabled; the run-56 bypass was reverted.
            if (Application.platform == RuntimePlatform.Android && Time.unscaledTime >= _shadowCheckAt)
            {
                _shadowCheckAt = Time.unscaledTime + 2f;
                string scene = SceneManager.GetActiveScene().name;
                if (!string.IsNullOrEmpty(scene) && scene.IndexOf("MainMenu", System.StringComparison.OrdinalIgnoreCase) < 0)
                {
                    ShadowQuality requested = _shadows ? ShadowQuality.All : ShadowQuality.Disable;
                    if (QualitySettings.shadows != requested)
                    {
                        Debug.Log("CHICKENWAR: reapplying battle shadow preference " + requested + " (was " + QualitySettings.shadows + ")");
                        QualitySettings.shadows = requested;
                    }
                    if (_preset == 0 && (QualitySettings.lodBias > 0.55f || QualitySettings.pixelLightCount > 1))
                    {
                        Debug.Log("CHICKENWAR: reapplying Low LOD and pixel light limits (lod=" + QualitySettings.lodBias + ", lights=" + QualitySettings.pixelLightCount + ")");
                        QualitySettings.lodBias = Mathf.Min(QualitySettings.lodBias, 0.55f);
                        QualitySettings.pixelLightCount = Mathf.Min(QualitySettings.pixelLightCount, 1);
                    }
                }
            }
            Pump();
            AutoScale();
            if (_lightingScene != UnityEngine.SceneManagement.SceneManager.GetActiveScene().name)
            {
                ApplySkyLighting();
            }
        }
        catch (System.Exception exception)
        {
            _dormant = true;
            Debug.LogError("CHICKENWAR mobile layer disabled: " + exception);
        }
    }

    private void Pump()
    {
        // A real keyboard and mouse means this is not a touch device: leave the game alone.
        if (Mouse.current != null && Keyboard.current != null && Touchscreen.current == null)
        {
            _dormant = true;
            return;
        }

        _touchscreen = Touchscreen.current;
        if (_mouse == null)
        {
            _mouse = Mouse.current ?? InputSystem.AddDevice<Mouse>();
        }

        if (_keyboard == null)
        {
            _keyboard = Keyboard.current ?? InputSystem.AddDevice<Keyboard>();
        }

        if (_mouse == null || _keyboard == null)
        {
            return;
        }

        CountFps();
        ScanGameUi();
        BuildLayout();
        ReadTouches();
        PushMouse();
        PushKeyboard();
    }

    private void CountFps()
    {
        _fpsAccumulator += Time.unscaledDeltaTime;
        _fpsFrames++;
        if (_fpsAccumulator >= 0.5f)
        {
            _fps = Mathf.RoundToInt(_fpsFrames / _fpsAccumulator);
            _fpsAccumulator = 0f;
            _fpsFrames = 0;
            WatchPerformance();
        }
    }

    // The device reported lag with the medium preset. Rather than guess a different preset,
    // step the two settings that cost the most on a phone only when the frame rate is
    // genuinely short, and never more than twice per session.
    private void WatchPerformance()
    {
        if (_perfSteps >= 2 || _fps >= 48)
        {
            _fpsBelow = 0;
            return;
        }

        _fpsBelow++;
        if (_fpsBelow < 6)
        {
            return;
        }

        _fpsBelow = 0;
        _perfSteps++;
        QualitySettings.shadowDistance = Mathf.Max(18f, QualitySettings.shadowDistance * 0.7f);
        QualitySettings.lodBias = Mathf.Max(0.45f, QualitySettings.lodBias * 0.85f);
        QualitySettings.pixelLightCount = 1;
        Debug.Log($"CHICKENWAR: eased quality (fps={_fps}, step={_perfSteps}, "
                  + $"shadow={QualitySettings.shadowDistance:0}, lod={QualitySettings.lodBias:0.00})");
    }

    // ------------------------------------------------------------------- game ui awareness
    // Runs a few times a second, never per frame: FindObjectsOfType work is not free and the
    // answer only changes when the player opens or closes a screen.
    private void ScanGameUi()
    {
        if (Time.unscaledTime < _menuScanAt)
        {
            return;
        }

        _menuScanAt = Time.unscaledTime + 0.9f;
        _menuActive = false;
        _menuButtons = 0;
        _menuLabels = 0;

        // The project ships exactly five scenes and one of them is the menu. Whatever draws
        // the interface - and three searches say it is not UGUI - the scene name cannot lie:
        // MainMenu.unity holds the main menu, the loadout and the deployment screen, and the
        // four map scenes hold gameplay. This is the gate that will actually hold.
        string scene = SceneManager.GetActiveScene().name;
        if (!string.IsNullOrEmpty(scene) && scene.IndexOf("MainMenu", System.StringComparison.OrdinalIgnoreCase) >= 0)
        {
            _menuActive = true;
            return;
        }

        // UAV/UGUI Button is not what this game uses: three separate searches of its code
        // found no Button.interactable anywhere, and the run 47235593386 trace confirmed
        // label_hits=0 and interactable_sites=0. Whatever draws this UI, the *words* are the
        // reliable signal, so detection reads every visible Text and TMP label instead.
        Text[] texts = Object.FindObjectsOfType<Text>();
        for (int index = 0; index < texts.Length; index++)
        {
            Text label = texts[index];
            if (label == null || !label.isActiveAndEnabled || string.IsNullOrEmpty(label.text))
            {
                continue;
            }

            Canvas owner = label.GetComponentInParent<Canvas>();
            if (owner == null || !owner.isActiveAndEnabled)
            {
                continue;
            }

            _menuLabels++;
            string content = label.text.ToUpperInvariant();
            if (content.Contains("DEPLOY") || content.Contains("MAIN MENU") || content.Contains("SETTINGS")
                || content.Contains("LOADOUT") || content.Contains("DEPLOYMENT") || content.Contains("BACK")
                || content.Contains("SELECT") || content.Contains("EQUIPPED") || content.Contains("SECONDARY")
                || content.Contains("PREPARING") || content.Contains("TICKETS") || content.Contains("INFANTRY"))
            {
                _menuActive = true;
            }
        }

        ScanTmpLabels();

        Button[] buttons = Resources.FindObjectsOfTypeAll<Button>();
        for (int index = 0; index < buttons.Length; index++)
        {
            Button button = buttons[index];
            if (button == null || !button.isActiveAndEnabled)
            {
                continue;
            }

            Canvas canvas = button.GetComponentInParent<Canvas>();
            if (canvas == null || !canvas.isActiveAndEnabled)
            {
                continue;
            }

            _menuButtons++;

            if (!_labelCache.TryGetValue(button, out string label))
            {
                label = LabelOf(button.gameObject);
                _labelCache[button] = label;
            }

            if (label == null)
            {
                continue;
            }

            string upper = label.ToUpperInvariant();
            if (upper.Contains("DEPLOY") || upper.Contains("MAIN MENU") || upper.Contains("SETTINGS")
                || upper.Contains("LOADOUT") || upper.Contains("DEPLOYMENT") || upper.Contains("BACK")
                || upper.Contains("SELECT") || upper.Contains("EQUIPPED") || upper.Contains("SECONDARY"))
            {
                _menuActive = true;
            }

            if (upper.Contains("SETTINGS") && _settingsButton != button)
            {
                _settingsButton = button;
                _settingsHooked = false;
            }
        }

        // A grid of cards is a menu even when none of its labels is a word we know. The old
        // rule also required an unlocked cursor, which excluded every screen that drives its
        // own hover cursor - all of them, in practice.
        // A dozen labels on screen is a menu screen, whatever draws it.
        if (_menuButtons >= 3 || _menuLabels >= 4)
        {
            _menuActive = true;
        }

        HookSettings();
    }

    private static System.Type _tmpType;
    private static bool _tmpChecked;

    private static System.Type TmpType()
    {
        if (_tmpChecked)
        {
            return _tmpType;
        }

        _tmpChecked = true;
        _tmpType = System.Type.GetType("TMPro.TextMeshProUGUI, Unity.TextMeshPro")
                   ?? System.Type.GetType("TMPro.TMP_Text, Unity.TextMeshPro");
        return _tmpType;
    }

    private void ScanTmpLabels()
    {
        // TMP is reached by reflection for the same reason as before: no compile-time
        // dependency on an assembly the project may not ship.
        // A single typed query instead of walking every MonoBehaviour in a 20k-asset project
        // every scan: that walk was almost certainly the stutter the device reported.
        System.Type tmp = TmpType();
        if (tmp == null)
        {
            return;
        }

        Object[] all = Object.FindObjectsOfType(tmp);
        for (int index = 0; index < all.Length; index++)
        {
            MonoBehaviour behaviour = all[index] as MonoBehaviour;
            if (behaviour == null || !behaviour.isActiveAndEnabled)
            {
                continue;
            }

            System.Type type = behaviour.GetType();
            System.Reflection.PropertyInfo textProperty = type.GetProperty("text");
            if (textProperty == null || !(textProperty.GetValue(behaviour, null) is string value)
                || string.IsNullOrEmpty(value))
            {
                continue;
            }

            _menuLabels++;
            string content = value.ToUpperInvariant();
            if (content.Contains("DEPLOY") || content.Contains("MAIN MENU") || content.Contains("SETTINGS")
                || content.Contains("LOADOUT") || content.Contains("BACK") || content.Contains("SELECT")
                || content.Contains("EQUIPPED") || content.Contains("PREPARING"))
            {
                _menuActive = true;
            }
        }
    }

    private static string LabelOf(GameObject owner)
    {
        Text text = owner.GetComponentInChildren<Text>();
        if (text != null && !string.IsNullOrEmpty(text.text))
        {
            return text.text;
        }

        // TMP is not referenced at compile time on purpose: the project may not ship it, and
        // reflection keeps this file buildable either way.
        Component[] components = owner.GetComponentsInChildren<Component>();
        for (int index = 0; index < components.Length; index++)
        {
            Component component = components[index];
            if (component == null)
            {
                continue;
            }

            System.Type type = component.GetType();
            if (type.Name != "TextMeshProUGUI" && type.Name != "TMP_Text")
            {
                continue;
            }

            System.Reflection.PropertyInfo property = type.GetProperty("text");
            if (property != null)
            {
                object value = property.GetValue(component, null);
                if (value is string line && !string.IsNullOrEmpty(line))
                {
                    return line;
                }
            }
        }

        return null;
    }

    private void HookSettings()
    {
        if (_settingsHooked || _settingsButton == null)
        {
            return;
        }

        _settingsButton.onClick.AddListener(OnSettingsPressed);
        _settingsHooked = true;
        Debug.Log("CHICKENWAR mobile layer: settings button hooked");
    }

    private void OnSettingsPressed()
    {
        _settingsOpenedAt = Time.unscaledTime;
    }

    // ---------------------------------------------------------------- settings inside the game
    private void PumpSettingsInjection()
    {
        if (_settingsOpenedAt < 0f || Time.unscaledTime - _settingsOpenedAt > 2.5f)
        {
            if (_injectedPanel == null)
            {
                _settingsOpenedAt = -1f;
            }

            return;
        }

        if (_injectedPanel != null && _injectedPanel.activeInHierarchy)
        {
            return;
        }

        if (Time.unscaledTime < _injectScanAt)
        {
            return;
        }

        _injectScanAt = Time.unscaledTime + 0.2f;

        Slider[] sliders = Resources.FindObjectsOfTypeAll<Slider>();
        Transform host = null;
        for (int index = 0; index < sliders.Length; index++)
        {
            Slider slider = sliders[index];
            if (slider == null || !slider.isActiveAndEnabled)
            {
                continue;
            }

            Canvas canvas = slider.GetComponentInParent<Canvas>();
            if (canvas == null || !canvas.isActiveAndEnabled)
            {
                continue;
            }

            Transform candidate = slider.transform.parent;
            if (candidate != null && candidate.childCount > 2)
            {
                host = candidate.parent != null ? candidate.parent : candidate;
                break;
            }
        }

        if (host == null)
        {
            return;
        }

        BuildSettingsRows(host);
    }

    private void BuildSettingsRows(Transform host)
    {
        Font font = null;
        Text existing = host.GetComponentInChildren<Text>();
        if (existing != null)
        {
            font = existing.font;
        }

        if (font == null)
        {
            // A TMP-only menu: rows would render with a null font, i.e. invisibly. Leave the
            // panel alone and let the corner-hold fallback serve the settings instead.
            _settingsOpenedAt = -1f;
            return;
        }

        GameObject panel = new GameObject("ChickenwarMobileSettings", typeof(RectTransform));
        panel.transform.SetParent(host, false);

        RectTransform rect = panel.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(0f, 0f);
        rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(0.5f, 0f);
        rect.offsetMin = new Vector2(12f, 12f);
        rect.offsetMax = new Vector2(-12f, 150f);

        Row(panel.transform, font, "TOUCH  SENSITIVITY", -0.1f);
        RowButton(panel.transform, font, "-", 0.40f, 0f, () => ChangeSensitivity(-0.15f));
        RowButton(panel.transform, font, "+", 0.62f, 0f, () => ChangeSensitivity(0.15f));
        RowButton(panel.transform, font, "LOOK X", 0.46f, 0f, FlipLookX);
        RowButton(panel.transform, font, "LOOK Y", 0.65f, 0f, FlipLookY);
        RowButton(panel.transform, font, "MOVE X", 0.84f, 0f, FlipMoveX);

        Row(panel.transform, font, "GRAPHICS", 0.30f);
        RowButton(panel.transform, font, "LOW", 0.40f, -0.30f, () => ApplyPreset(0, true));
        RowButton(panel.transform, font, "MED", 0.62f, -0.30f, () => ApplyPreset(1, true));
        RowButton(panel.transform, font, "HIGH", 0.84f, -0.30f, () => ApplyPreset(2, true));

        Row(panel.transform, font, "INTERFACE", 0.66f);
        RowButton(panel.transform, font, "MOVE Y", 0.84f, -0.30f, FlipMoveY);
        RowButton(panel.transform, font, "STICK -", 0.40f, -0.62f, () => ChangeStick(-0.1f));
        RowButton(panel.transform, font, "STICK +", 0.62f, -0.62f, () => ChangeStick(0.1f));
        RowButton(panel.transform, font, "HIDE", 0.84f, -0.62f, ToggleHidden);

        _injectedPanel = panel;
        Debug.Log("CHICKENWAR mobile layer: settings injected into the game panel");
    }

    private void Row(Transform parent, Font font, string caption, float y)
    {
        GameObject go = new GameObject("Row", typeof(RectTransform), typeof(Text));
        go.transform.SetParent(parent, false);
        RectTransform rect = go.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(0f, -20f - (y + 0.1f) * 90f);
        rect.sizeDelta = new Vector2(0f, 26f);

        Text text = go.GetComponent<Text>();
        text.font = font;
        text.fontSize = Mathf.RoundToInt(26f);
        text.alignment = TextAnchor.MiddleLeft;
        text.color = new Color(1f, 1f, 1f, 0.92f);
        text.text = caption;
    }

    private void RowButton(Transform parent, Font font, string caption, float x, float dy, UnityEngine.Events.UnityAction action)
    {
        GameObject go = new GameObject("Button", typeof(RectTransform), typeof(Image), typeof(Button), typeof(Text));
        go.transform.SetParent(parent, false);
        RectTransform rect = go.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(x, 1f);
        rect.anchorMax = new Vector2(x, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = new Vector2(0f, -20f - dy * 90f);
        rect.sizeDelta = new Vector2(120f, 34f);

        Image image = go.GetComponent<Image>();
        image.color = new Color(1f, 1f, 1f, 0.10f);

        Text text = go.GetComponent<Text>();
        text.font = font;
        text.fontSize = Mathf.RoundToInt(22f);
        text.alignment = TextAnchor.MiddleCenter;
        text.color = new Color(1f, 1f, 1f, 0.92f);
        text.text = caption;

        Button button = go.GetComponent<Button>();
        button.targetGraphic = image;
        button.onClick.AddListener(action);
    }

    private void ChangeSensitivity(float delta)
    {
        _sens = Mathf.Clamp(_sens + delta, 0.2f, 3f);
        PlayerPrefs.SetFloat(PrefSens, _sens);
        PlayerPrefs.Save();
    }

    private static void Log(string message)
    {
        Debug.Log("CHICKENWAR " + message);
    }

    private static int LoadSign(string key, int fallback)
    {
        return PlayerPrefs.GetInt(key, fallback) < 0 ? -1 : 1;
    }

    private static int Flip(ref int sign)
    {
        sign = -sign;
        return sign;
    }

    private void FlipLookX()
    {
        PlayerPrefs.SetInt(PrefSignLookX, Flip(ref _signLookX));
        PlayerPrefs.Save();
    }

    private void FlipLookY()
    {
        PlayerPrefs.SetInt(PrefSignLookY, Flip(ref _signLookY));
        PlayerPrefs.Save();
    }

    private void FlipMoveX()
    {
        PlayerPrefs.SetInt(PrefSignMoveX, Flip(ref _signMoveX));
        PlayerPrefs.Save();
    }

    private void FlipMoveY()
    {
        PlayerPrefs.SetInt(PrefSignMoveY, Flip(ref _signMoveY));
        PlayerPrefs.Save();
    }

    private void ChangeRenderScale(float delta)
    {
        _renderScale = Mathf.Clamp(_renderScale + delta, 0.5f, 1f);
        PlayerPrefs.SetFloat(PrefScale, _renderScale);
        PlayerPrefs.Save();
        ApplyRenderScale();
    }

    private void ApplyRenderScale()
    {
        // Cheapest performance lever there is: fewer pixels, same artwork. Guarded because it
        // is a no-op when the pipeline does not support dynamic resolution, and a silent no-op
        // is better than an exception in a build loop.
        try
        {
            UnityEngine.ScalableBufferManager.ResizeBuffers(_renderScale, _renderScale);
        }
        catch (System.Exception)
        {
        }
    }

    // The Android backbuffer request is separate from Unity dynamic-resolution scaling.
    // It is an experiment; the device may reject or override it, so diagnostics must check
    // Screen.width/height and the player can restore native with the NAT button.
    private void ApplyAndroidOutputResolution(int height)
    {
        if (Application.platform != RuntimePlatform.Android || _nativeScreenHeight < 1 || _nativeScreenWidth < 1)
            return;
        try
        {
            int targetHeight = height <= 0 ? _nativeScreenHeight : Mathf.Min(height, _nativeScreenHeight);
            int targetWidth = Mathf.Max(1, Mathf.RoundToInt(_nativeScreenWidth * (targetHeight / (float)_nativeScreenHeight)));
            Screen.SetResolution(targetWidth, targetHeight, FullScreenMode.FullScreenWindow, Screen.currentResolution.refreshRateRatio);
            Log("perf: requested Android output=" + targetWidth + "x" + targetHeight + ", native=" + _nativeScreenWidth + "x" + _nativeScreenHeight);
        }
        catch (System.Exception exception)
        {
            Log("perf: Android output request failed: " + exception.Message);
        }
    }

    // 480p / 540p / 720p / native; Android also requests the actual output dimensions.
    private void SetResolution(int height)
    {
        _resTarget = Mathf.Max(0, height);
        if (Application.platform == RuntimePlatform.Android)
        {
            PlayerPrefs.SetInt("cw_android_output_height", _resTarget);
            ApplyAndroidOutputResolution(_resTarget);
            // Do not compound output resolution and the old resolution-derived scale.
            _scaleCeiling = 1f;
            _renderScale = 1f;
            PlayerPrefs.SetInt(PrefResTarget, _resTarget);
            PlayerPrefs.SetFloat(PrefScale, _renderScale);
            PlayerPrefs.Save();
            ApplyRenderScale();
            Log("controls: Android output resolution -> " + ResolutionName());
            return;
        }
        float target = _resTarget <= 0
            ? 1f
            : Mathf.Clamp01(_resTarget / (float)Mathf.Max(1, Screen.height));

        _scaleCeiling = target;
        _renderScale = target;
        PlayerPrefs.SetInt(PrefResTarget, _resTarget);
        PlayerPrefs.SetFloat(PrefScale, _renderScale);
        PlayerPrefs.Save();
        ApplyRenderScale();
        Log("controls: resolution -> " + ResolutionName());
    }

    private string ResolutionName()
    {
        return _resTarget <= 0 ? "NATIVE" : _resTarget + "p";
    }

    private void ToggleShadows()
    {
        _shadows = !_shadows;
        PlayerPrefs.SetInt(PrefShadows, _shadows ? 1 : 0);
        PlayerPrefs.Save();
        QualitySettings.shadows = _shadows ? ShadowQuality.All : ShadowQuality.Disable;
    }

    // Target frame rate kept deliberately simple: when the frame rate sits below 46 for a few
    // samples the picture gets cheaper, because a smooth low-resolution image reads better than
    // a crisp slideshow. It never goes below half scale, or above the user's own choice.
    private void AutoScale()
    {
        if (Time.unscaledTime < _autoAt)
        {
            return;
        }

        _autoAt = Time.unscaledTime + 3f;

        if (_fps <= 0)
        {
            return;
        }

        if (_fps < 46)
        {
            _autoStrikes++;
            if (_autoStrikes >= 2 && _renderScale > 0.45f)
            {
                _renderScale = Mathf.Max(0.45f, _renderScale - 0.10f);
                ApplyRenderScale();
                Log("perf: auto-scale down to " + _renderScale.ToString("0.00") + " at " + _fps + " fps");
                _autoStrikes = 0;
            }
        }
        else if (_fps > 57 && _renderScale < _scaleCeiling - 0.001f)
        {
            _autoStrikes = 0;
            _renderScale = Mathf.Min(_scaleCeiling, _renderScale + 0.05f);
            ApplyRenderScale();
            Log("perf: auto-scale up to " + _renderScale.ToString("0.00") + " at " + _fps + " fps");
        }
        else
        {
            _autoStrikes = 0;
        }
    }

    // The lighting audit on run 44 says the reconstruction has no lightmaps at all
    // (lightmaps=0, lightingData=0). Surfaces therefore receive only a flat ambient term, which
    // is exactly what "ugly lighting on trees" looks like in practice. Skybox ambient plus
    // skybox reflections restore the depth the bake used to carry, at no per-frame cost - unlike
    // the ambient occlusion being suggested, which would add milliseconds and darken everything.
    private void EnableDynamicResolution()
    {
        // ScalableBufferManager.ResizeBuffers is a polite no-op on a camera whose
        // allowDynamicResolution is false. That flag defaults to false, so both the resolution
        // menu and the auto-scaler would have reported success while changing nothing - the
        // single most important line in this file, and it was missing.
        try
        {
            Camera[] cameras = Camera.allCameras;
            for (int index = 0; index < cameras.Length; index++)
            {
                if (cameras[index] != null)
                {
                    cameras[index].allowDynamicResolution = true;
                }
            }
        }
        catch (System.Exception)
        {
        }
    }

    // Terrain is where the frame time goes in a map full of trees: tree distance, billboard
    // distance and detail-object distance decide how much foliage is submitted at all. These are
    // runtime-only, reversible, and they touch nothing the game baked.
    private void TuneTerrains()
    {
        Terrain[] terrains = Object.FindObjectsOfType<Terrain>();
        Log("perf: terrain tuning count=" + terrains.Length + " preset=" + _preset);
        for (int index = 0; index < terrains.Length; index++)
        {
            Terrain terrain = terrains[index];
            if (terrain == null)
            {
                continue;
            }

            if (_preset == 0)
            {
                // Low: trade distant foliage density for fewer submitted objects.
                // This affects Unity Terrain only, not arbitrary tree meshes or colliders.
                terrain.treeDistance = 80f;
                terrain.treeBillboardDistance = 45f;
                terrain.detailObjectDistance = 18f;
                terrain.heightmapPixelError = 30f;
            }
            else if (_preset == 1)
            {
                terrain.treeDistance = 200f;
                terrain.treeBillboardDistance = 90f;
                terrain.detailObjectDistance = 70f;
                terrain.heightmapPixelError = 12f;
            }
            else
            {
                terrain.treeDistance = 320f;
                terrain.treeBillboardDistance = 140f;
                terrain.detailObjectDistance = 120f;
                terrain.heightmapPixelError = 5f;
            }

            terrain.Flush();
        }
    }

    private void TuneCameras()
    {
        Camera[] cameras = Camera.allCameras;
        for (int index = 0; index < cameras.Length; index++)
        {
            Camera camera = cameras[index];
            if (camera == null)
            {
                continue;
            }

            camera.allowMSAA = false;   // the game resolves through the quality setting anyway
            if (_preset == 0)
            {
                // HDR costs a float render target and a resolve - the first thing to drop on Low.
                camera.allowHDR = false;
            }

            // Draw distance is the honest version of the "occlusion" that was suggested: with no
            // occlusion bake in the reconstruction, every object in front of the camera is
            // submitted, so the only cheap control left is how far in front.
            float limit = _preset == 0 ? 180f : (_preset == 1 ? 260f : 400f);
            camera.farClipPlane = Mathf.Min(camera.farClipPlane, limit);
        }
    }

    // Foliage is almost always alpha-tested cards. Each one becomes a shadow caster in every
    // cascade, which is the single most expensive way to draw a tree. They keep receiving shadows
    // and keep drawing; they just stop casting.
    private void CullFoliageShadowCasters()
    {
        try
        {
            Renderer[] renderers = Object.FindObjectsOfType<Renderer>();
            int culled = 0;
            for (int index = 0; index < renderers.Length; index++)
            {
                Renderer renderer = renderers[index];
                if (renderer == null || renderer.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.Off)
                {
                    continue;
                }

                string name = renderer.gameObject.name.ToLowerInvariant();
                if (name.Contains("tree") || name.Contains("leaf") || name.Contains("bush")
                    || name.Contains("grass") || name.Contains("foliage") || name.Contains("plant")
                    || name.Contains("fern") || name.Contains("branch"))
                {
                    renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    culled++;
                }
            }

            if (culled > 0)
            {
                Log("perf: foliage shadow casters off (" + culled + ")");
            }
        }
        catch (System.Exception)
        {
        }
    }

    private void WarmShaders()
    {
        // Compiles every shader variant up front. It removes the stutter the first time a
        // material is seen, at the price of a freeze now - which is why it is a switch, and why
        // it ships off.
        try
        {
            float started = Time.realtimeSinceStartup;
            Shader.WarmupAllShaders();
            Log("perf: shader warmup took " + (Time.realtimeSinceStartup - started).ToString("0.0") + "s");
        }
        catch (System.Exception exception)
        {
            Log("perf: shader warmup failed - " + exception.Message);
        }
    }

    private void ApplySkyLighting()
    {
        _lightingScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
        EnableDynamicResolution();
        TuneCameras();
        TuneTerrains();
        CullFoliageShadowCasters();
        if (!_skyLight)
        {
            return;
        }

        try
        {
            if (LightmapSettings.lightmaps != null && LightmapSettings.lightmaps.Length > 0)
            {
                return; // real baked data is present: leave the scene exactly as authored
            }

            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Skybox;
            RenderSettings.ambientIntensity = 1f;
            RenderSettings.defaultReflectionMode = UnityEngine.Rendering.DefaultReflectionMode.Skybox;
            RenderSettings.reflectionIntensity = 1f;
            Log("lighting: no lightmaps in " + _lightingScene + ", sky ambient + sky reflections");
        }
        catch (System.Exception exception)
        {
            Log("lighting: sky pass skipped - " + exception.Message);
        }
    }

    private void ToggleSkyLight()
    {
        _skyLight = !_skyLight;
        PlayerPrefs.SetInt(PrefSkyLight, _skyLight ? 1 : 0);
        PlayerPrefs.Save();
        if (_skyLight)
        {
            ApplySkyLighting();
        }
    }

    private void ChangeMipLimit(int delta)
    {
        _mipLimit = Mathf.Clamp(_mipLimit + delta, 0, 3);
        PlayerPrefs.SetInt(PrefMipLimit, _mipLimit);
        PlayerPrefs.Save();
        ApplyMipLimit();
    }

    private void ApplyMipLimit()
    {
        try
        {
            QualitySettings.globalTextureMipmapLimit = _mipLimit;
        }
        catch (System.Exception)
        {
        }
    }

    private void ChangeStick(float delta)
    {
        _stickScale = Mathf.Clamp(_stickScale + delta, 0.7f, 1.5f);
        PlayerPrefs.SetFloat(PrefStick, _stickScale);
        PlayerPrefs.Save();
    }

    private void ToggleHidden()
    {
        _hidden = !_hidden;
        PlayerPrefs.SetInt(PrefHidden, _hidden ? 1 : 0);
        PlayerPrefs.Save();
    }

    // ---------------------------------------------------------------------------- layout
    private void BuildLayout()
    {
        _hits.Clear();
        _layoutReady = true;

        float unit = Mathf.Min(Screen.width, Screen.height);
        float scale = Mathf.Clamp(_stickScale, 0.7f, 1.5f);
        float stickRadius = unit * 0.100f * scale;
        Rect safe = Screen.safeArea;

        // Two coordinate systems meet here, and mixing them is what parked every control near the
        // top of the screen: Screen.safeArea and touch positions are measured from the BOTTOM,
        // OnGUI rects are measured from the TOP. Arithmetic happens in screen space, rects are
        // built in GUI space, and the conversion happens once, in ToGui.
        _stickCentre = ToGui(new Vector2(
            Mathf.Max(safe.xMin + stickRadius * 1.35f, unit * 0.180f),
            safe.yMin + Mathf.Max(stickRadius * 1.35f, unit * 0.190f)));

        if (_panelOpen)
        {
            LayoutPanel();
            return;
        }

        // No chrome over the game's own screens: that bug put FIRE on top of DEPLOY.
        if (_menuActive || _hidden)
        {
            return;
        }

        AddHit("MOVE", Circle(_stickCentre.x, _stickCentre.y, stickRadius * 1.25f));

        // Bottom-right thumb pivot, then two arcs around it - the shape a thumb actually sweeps.
        float inset = Screen.width - safe.xMax;
        Vector2 pivot = new Vector2(Screen.width - inset - unit * 0.185f,
                                    safe.yMin + unit * 0.185f);

        float big = unit * 0.058f * scale;
        float small = unit * 0.041f * scale;

        Vector2 fire = ToGui(pivot);
        AddHit("FIRE", Circle(fire.x, fire.y, big));

        AddHitAt("AIM", pivot, unit * 0.150f, 148f, small);
        AddHitAt("JUMP", pivot, unit * 0.150f, 104f, small);
        AddHitAt("RELOAD", pivot, unit * 0.165f, 58f, small);
        AddHitAt("SPRINT", pivot, unit * 0.262f, 150f, small * 0.92f);
        AddHitAt("CROUCH", pivot, unit * 0.268f, 194f, small * 0.92f);
        AddHitAt("USE", pivot, unit * 0.276f, 100f, small * 0.82f);

        AddHit("LIGHT", Circle(_stickCentre.x + stickRadius * 1.95f,
            _stickCentre.y - stickRadius * 1.15f, small * 0.82f));

        // The settings panel used to be reachable only by holding two fingers in a corner for
        // 1.2 seconds, which is not an interface, it is a rumour. One visible chip opens it.
        Vector2 menu = ToGui(new Vector2(safe.xMin + unit * 0.075f, safe.yMax - unit * 0.075f));
        AddHit("OPEN", Circle(menu.x, menu.y, small * 0.95f));
    }

    private static Vector2 ToGui(Vector2 screenPoint)
    {
        return new Vector2(screenPoint.x, Screen.height - screenPoint.y);
    }

    private void AddHitAt(string label, Vector2 pivot, float radius, float degrees, float size)
    {
        Vector2 point = ToGui(Polar(pivot.x, pivot.y, radius, degrees));
        AddHit(label, Circle(point.x, point.y, size));
    }

    private static Vector2 Polar(float centreX, float centreY, float radius, float degrees)
    {
        float radians = degrees * Mathf.Deg2Rad;
        return new Vector2(centreX + Mathf.Cos(radians) * radius, centreY + Mathf.Sin(radians) * radius);
    }

    private Rect PanelRect()
    {
        float unit = Mathf.Min(Screen.width, Screen.height);
        float width = Mathf.Min(Screen.width * 0.70f, unit * 1.00f);
        float height = Mathf.Min(Screen.height * 0.86f, unit * 0.92f);
        return new Rect((Screen.width - width) * 0.5f, (Screen.height - height) * 0.5f, width, height);
    }

    private const int PanelRows = 13;
    private const float PanelRowHeight = 0.068f;

    private void PanelButton(Rect panel, int row, int column, int count, string label, float widthFactor)
    {
        float pad = panel.width * 0.025f;
        float rowHeight = panel.height * PanelRowHeight;
        float buttonHeight = rowHeight * 0.70f;
        float buttonWidth = panel.width * widthFactor;
        float x = panel.xMax - pad - buttonWidth * (count - column);
        float y = RowTop(panel, row) + (rowHeight - buttonHeight) * 0.5f;
        AddHit(label, new Rect(x, y, buttonWidth, buttonHeight));
    }

    // Row 0 is the top row. One definition used by both the hit boxes and the drawing, so a
    // label can never end up beside the wrong button.
    private static float RowTop(Rect panel, int row)
    {
        float rowHeight = panel.height * PanelRowHeight;
        return panel.yMax - panel.height * 0.075f - rowHeight * (row + 1);
    }

    private void LayoutPanel()
    {
        Rect panel = PanelRect();

        PanelButton(panel, 0, 0, 1, "LKX", 0.085f);
        PanelButton(panel, 1, 0, 1, "LKY", 0.085f);
        PanelButton(panel, 2, 0, 1, "MVX", 0.085f);
        PanelButton(panel, 3, 0, 1, "MVY", 0.085f);
        // The four the device asked for, side by side, biggest sacrifice on the left.
        PanelButton(panel, 4, 0, 4, "R480", 0.075f);
        PanelButton(panel, 4, 1, 4, "R540", 0.075f);
        PanelButton(panel, 4, 2, 4, "R720", 0.075f);
        PanelButton(panel, 4, 3, 4, "RNAT", 0.075f);
        PanelButton(panel, 5, 0, 2, "SCALE-", 0.085f);
        PanelButton(panel, 5, 1, 2, "SCALE+", 0.085f);
        PanelButton(panel, 6, 0, 2, "MIP-", 0.085f);
        PanelButton(panel, 6, 1, 2, "MIP+", 0.085f);
        PanelButton(panel, 7, 0, 2, "SHOFF", 0.085f);
        PanelButton(panel, 7, 1, 2, "SHON", 0.085f);
        PanelButton(panel, 8, 0, 3, "QLOW", 0.075f);
        PanelButton(panel, 8, 1, 3, "QMED", 0.075f);
        PanelButton(panel, 8, 2, 3, "QHIGH", 0.075f);
        PanelButton(panel, 9, 0, 3, "SENS-", 0.075f);
        PanelButton(panel, 9, 1, 3, "SENS+", 0.075f);
        PanelButton(panel, 9, 2, 3, "STICK-", 0.075f);
        PanelButton(panel, 10, 0, 3, "HIDE", 0.075f);
        PanelButton(panel, 10, 1, 3, "FPS", 0.075f);
        PanelButton(panel, 10, 2, 3, "STICK+", 0.075f);
        PanelButton(panel, 11, 0, 2, "SKYOFF", 0.085f);
        PanelButton(panel, 11, 1, 2, "SKYON", 0.085f);
        PanelButton(panel, 12, 0, 2, "WARMOFF", 0.085f);
        PanelButton(panel, 12, 1, 2, "WARMON", 0.085f);

        float height = panel.height * PanelRowHeight * 0.7f;
        AddHit("CLOSE", new Rect(panel.xMax - panel.width * 0.18f, panel.yMax - panel.height * 0.064f,
            panel.width * 0.15f, height));
    }

    private static Rect Circle(float centreX, float centreY, float radius)
    {
        return new Rect(centreX - radius, centreY - radius, radius * 2f, radius * 2f);
    }

    private void AddHit(string label, Rect area)
    {
        Hit hit = new Hit { Label = label, Area = area };
        _hits.Add(hit);
    }

    private string HitAt(Vector2 point)
    {
        for (int index = 0; index < _hits.Count; index++)
        {
            if (_hits[index].Area.Contains(point))
            {
                return _hits[index].Label;
            }
        }

        return null;
    }

    // Selectable covers UGUI Buttons and sliders. This game's screens are built from
    // something else - the run 47235593386 trace found no Button.interactable anywhere in its
    // code - so the question is asked of the event interfaces instead, which is what a click
    // actually needs.
    private bool ClickableUiUnder(Vector2 screen)
    {
        if (EventSystem.current == null)
        {
            return false;
        }

        if (_pointerData == null)
        {
            _pointerData = new PointerEventData(EventSystem.current);
        }

        _pointerData.position = screen;
        _raycastResults.Clear();
        EventSystem.current.RaycastAll(_pointerData, _raycastResults);
        for (int index = 0; index < _raycastResults.Count; index++)
        {
            GameObject owner = _raycastResults[index].gameObject;
            if (owner == null)
            {
                continue;
            }

            if (owner.GetComponentInParent<Selectable>() != null)
            {
                return true;
            }

            MonoBehaviour[] behaviours = owner.GetComponentsInParent<MonoBehaviour>();
            for (int behaviour = 0; behaviour < behaviours.Length; behaviour++)
            {
                MonoBehaviour candidate = behaviours[behaviour];
                if (candidate == null)
                {
                    continue;
                }

                if (candidate is IPointerClickHandler || candidate is IPointerDownHandler
                    || candidate is IPointerUpHandler || candidate is ISubmitHandler
                    || candidate.name.ToLowerInvariant().Contains("button"))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private Selectable UiUnder(Vector2 screen)
    {
        if (EventSystem.current == null)
        {
            return null;
        }

        if (_pointerData == null)
        {
            _pointerData = new PointerEventData(EventSystem.current);
        }

        _pointerData.position = screen;
        _raycastResults.Clear();
        EventSystem.current.RaycastAll(_pointerData, _raycastResults);
        for (int index = 0; index < _raycastResults.Count; index++)
        {
            GameObject owner = _raycastResults[index].gameObject;
            if (owner == null)
            {
                continue;
            }

            Selectable selectable = owner.GetComponentInParent<Selectable>();
            if (selectable != null)
            {
                return selectable;
            }
        }

        return null;
    }

    private static bool IsMenuWord(string label)
    {
        if (string.IsNullOrEmpty(label))
        {
            return false;
        }

        string upper = label.ToUpperInvariant();
        return upper.Contains("DEPLOY") || upper.Contains("MAIN MENU") || upper.Contains("SETTINGS")
               || upper.Contains("LOADOUT") || upper.Contains("BACK") || upper.Contains("RESUME")
               || upper.Contains("SELECT") || upper.Contains("EQUIPPED") || upper.Contains("OPTIONS")
               || upper.Contains("QUIT") || upper.Contains("CHANGE");
    }

    // ---------------------------------------------------------------------------- touches
    private void ReadTouches()
    {
        _held.Clear();
        _fire = false;
        string scene = SceneManager.GetActiveScene().name;
        if (_aimScene != scene || _menuActive || _panelOpen || _hidden)
        {
            ReleaseAim();
            _aimScene = scene;
        }
        _aim = _aimLatched;

        if (_touchscreen == null)
        {
            ReleaseAim();
            _roles.Clear();
            _buttonTouch.Clear();
            _lastPosition.Clear();
            _moveTouch = -1;
            _uiTouch = -1;
            return;
        }

        float unit = Mathf.Min(Screen.width, Screen.height);
        float stickRadius = unit * 0.105f * Mathf.Clamp(_stickScale, 0.7f, 1.5f);
        bool stickPressed = false;

        _alive.Clear();

        for (int index = 0; index < _touchscreen.touches.Count; index++)
        {
            var touch = _touchscreen.touches[index];
            if (!touch.press.isPressed)
            {
                continue;
            }

            int id = touch.touchId.ReadValue();
            _alive.Add(id);

            Vector2 screen = touch.position.ReadValue();
            Vector2 gui = new Vector2(screen.x, Screen.height - screen.y);

            if (!_roles.TryGetValue(id, out Role role))
            {
                role = AssignRole(id, gui, screen, stickRadius);
                _roles[id] = role;
            }

            switch (role)
            {
                case Role.Move:
                    stickPressed = true;
                    UpdateStick(id, gui, stickRadius);
                    break;

                case Role.Look:
                    AddLook(id, gui);
                    break;

                case Role.Button:
                    _lastPosition[id] = gui;
                    break;

                case Role.Ui:
                    _uiPosition = screen;
                    break;
            }

            _lastPosition[id] = gui;
        }

        // release pass
        _released.Clear();
        foreach (int id in _roles.Keys)
        {
            if (!_alive.Contains(id))
            {
                _released.Add(id);
            }
        }

        foreach (int id in _released)
        {
            Role role = _roles[id];
            if (role == Role.Ui && _uiTouch == id)
            {
                _uiTouch = -1;
            }

            if (role == Role.Move)
            {
                _moveTouch = -1;
            }

            _roles.Remove(id);
            _buttonTouch.Remove(id);
            _lastPosition.Remove(id);
        }

        if (!stickPressed)
        {
            _moveTouch = -1;
        }

        ApplyButtons();
        PumpSettingsInjection();
        DetectCornerHold();
        DetectControlsToggle();
    }

    private Role AssignRole(int id, Vector2 gui, Vector2 screen, float stickRadius)
    {
        if (_panelOpen)
        {
            string panelLabel = HitAt(gui);
            if (panelLabel != null)
            {
                ApplyLabel(panelLabel);
            }

            return Role.Button;
        }

        // A finger on the game's own UI is never ours. This is what keeps DEPLOY tappable
        // even if menu detection is briefly wrong: the question asked here is "is there a
        // button under this finger", not "do we think a menu is open".
        // Unconditional on purpose. Asking "is there a control under this finger" is always
        // safe - if the answer is yes the game wants that tap - whereas asking "do I think a
        // menu is open" was wrong on the weapon screen, where the labels are SELECT / BACK /
        // Equipped and nothing the gate recognised, so every card tap was stolen.
        Selectable under = UiUnder(screen);
        if (under != null || ClickableUiUnder(screen))
        {
            _uiTouch = id;
            _uiPosition = screen;
            return Role.Ui;
        }

        if (!_menuActive && !_hidden)
        {
            string label = HitAt(gui);
            if (label == "MOVE")
            {
                _moveTouch = id;
                _stickOrigin = gui;
                _stickCurrent = gui;
                return Role.Move;
            }

            if (label != null)
            {
                // AssignRole runs once for a new finger, not once per held frame.
                if (label == "AIM")
                    _aimLatched = !_aimLatched;
                _buttonTouch[id] = label;
                return Role.Button;
            }
        }

        // Nothing claimed it: the right two thirds are the look area.
        if (gui.x > stickRadius * 1.6f)
        {
            return Role.Look;
        }

        return Role.None;
    }

    private void UpdateStick(int id, Vector2 gui, float stickRadius)
    {
        Vector2 offset = gui - _stickOrigin;
        if (offset.magnitude > stickRadius)
        {
            offset = offset.normalized * stickRadius;
        }

        _stickCurrent = _stickOrigin + offset;

        Vector2 normalised = offset / stickRadius;
        if (normalised.magnitude < StickDeadzone)
        {
            return;
        }

        // Same treatment as the camera: one place, one sign per axis, independent of it.
        normalised.x *= _signMoveX;
        normalised.y *= _signMoveY;

        if (normalised.y > 0.35f)
        {
            _held.Add(Key.W);
        }

        if (normalised.y < -0.35f)
        {
            _held.Add(Key.S);
        }

        if (normalised.x < -0.35f)
        {
            _held.Add(Key.A);
        }

        if (normalised.x > 0.35f)
        {
            _held.Add(Key.D);
        }

        if (normalised.magnitude > 0.86f)
        {
            _held.Add(Key.LeftShift);
        }

        if (normalised.x > 0.8f && normalised.y > 0.4f)
        {
            _held.Add(Key.LeftShift);
        }
    }

    private void AddLook(int id, Vector2 gui)
    {
        if (!_lastPosition.TryGetValue(id, out Vector2 previous))
        {
            _lastPosition[id] = gui;
            return;
        }

        Vector2 delta = gui - previous;
        _lastPosition[id] = gui;

        if (delta.magnitude < LookDeadzone)
        {
            return;
        }

        if (delta.magnitude > MaxLookStep)
        {
            delta = delta.normalized * MaxLookStep;
        }

        // One place, one sign per axis. Nothing else in this file may touch the look sign.
        delta.x *= _signLookX;
        delta.y *= _signLookY;
        delta *= _sens * 0.6f;

        _lookDelta += delta;
    }

    private void ApplyButtons()
    {
        _aim = _aimLatched && !_menuActive && !_panelOpen && !_hidden;
        foreach (KeyValuePair<int, string> entry in _buttonTouch)
        {
            if (!_alive.Contains(entry.Key))
            {
                continue;
            }

            switch (entry.Value)
            {
                case "FIRE":
                    _fire = true;
                    break;
                case "AIM":
                    // Latched on touch begin; holding the same finger never retriggers it.
                    break;
                case "JUMP":
                    _held.Add(Key.Space);
                    break;
                case "SPRINT":
                    _held.Add(Key.LeftShift);
                    break;
                case "CROUCH":
                    _held.Add(Key.C);
                    break;
                case "RELOAD":
                    _held.Add(Key.R);
                    break;
                case "USE":
                    _held.Add(Key.E);
                    break;
                case "LIGHT":
                    _held.Add(Key.F);
                    break;
            }
        }
    }

    private float _fourFingerAt = -1f;

    private void DetectControlsToggle()
    {
        if (_touchscreen == null)
        {
            return;
        }

        int pressed = 0;
        for (int index = 0; index < _touchscreen.touches.Count; index++)
        {
            if (_touchscreen.touches[index].press.isPressed)
            {
                pressed++;
            }
        }

        if (pressed < 4)
        {
            _fourFingerAt = -1f;
            return;
        }

        if (_fourFingerAt < 0f)
        {
            _fourFingerAt = Time.unscaledTime;
        }
        else if (Time.unscaledTime - _fourFingerAt > 0.4f)
        {
            ToggleHidden();
            _fourFingerAt = -1f;
        }
    }

    private void DetectCornerHold()
    {
        // Escape hatch: the game's settings panel could not be identified, so a two-finger
        // hold in the top-left corner opens the plain panel. Undocumented on purpose - it is
        // a fallback, not the interface.
        int inCorner = 0;
        foreach (KeyValuePair<int, Vector2> entry in _lastPosition)
        {
            if (entry.Value.x < Screen.width * 0.12f && entry.Value.y < Screen.height * 0.12f)
            {
                inCorner++;
            }
        }

        if (inCorner >= 2)
        {
            if (_cornerHoldStart < 0f)
            {
                _cornerHoldStart = Time.unscaledTime;
            }
            else if (Time.unscaledTime - _cornerHoldStart > 1.2f && !_panelOpen)
            {
                _panelOpen = true;
                _cornerHoldStart = -1f;
            }
        }
        else
        {
            _cornerHoldStart = -1f;
        }
    }

    private void ApplyLabel(string label)
    {
        switch (label)
        {
            case "SENS-":
                ChangeSensitivity(-0.15f);
                break;
            case "SENS+":
                ChangeSensitivity(0.15f);
                break;
            case "STICK-":
                ChangeStick(-0.1f);
                break;
            case "STICK+":
                ChangeStick(0.1f);
                break;
            case "LKX":
                FlipLookX();
                break;
            case "LKY":
                FlipLookY();
                break;
            case "MVX":
                FlipMoveX();
                break;
            case "MVY":
                FlipMoveY();
                break;
            case "R480":
                SetResolution(480);
                break;
            case "R540":
                SetResolution(540);
                break;
            case "R720":
                SetResolution(720);
                break;
            case "RNAT":
                SetResolution(0);
                break;
            case "WARMOFF":
                _warmShaders = false;
                PlayerPrefs.SetInt(PrefWarm, 0);
                PlayerPrefs.Save();
                break;
            case "WARMON":
                _warmShaders = true;
                PlayerPrefs.SetInt(PrefWarm, 1);
                PlayerPrefs.Save();
                WarmShaders();
                break;
            case "SKYOFF":
                if (_skyLight)
                {
                    ToggleSkyLight();
                }
                break;
            case "SKYON":
                if (!_skyLight)
                {
                    ToggleSkyLight();
                }
                break;
            case "SHOFF":
                if (_shadows)
                {
                    ToggleShadows();
                }
                break;
            case "SHON":
                if (!_shadows)
                {
                    ToggleShadows();
                }
                break;
            case "SCALE-":
                ChangeRenderScale(-0.05f);
                break;
            case "SCALE+":
                ChangeRenderScale(0.05f);
                break;
            case "MIP-":
                ChangeMipLimit(-1);
                break;
            case "MIP+":
                ChangeMipLimit(1);
                break;
            case "HIDE":
                ToggleHidden();
                break;
            case "FPS":
                _showFps = !_showFps;
                PlayerPrefs.SetInt(PrefFps, _showFps ? 1 : 0);
                PlayerPrefs.Save();
                break;
            case "QLOW":
                ApplyPreset(0, true);
                break;
            case "QMED":
                ApplyPreset(1, true);
                break;
            case "QHIGH":
                ApplyPreset(2, true);
                break;
            case "OPEN":
                _panelOpen = true;
                break;
            case "CLOSE":
                _panelOpen = false;
                break;
        }
    }

    // ------------------------------------------------------------------------- injection
    private void PushMouse()
    {
        // Mouse.delta is a MouseState field filled by the native backend; a synthesised mouse
        // has to set it explicitly or the game reads zero and the camera never turns.
        Vector2 position = _uiTouch >= 0
            ? new Vector2(_uiPosition.x, _uiPosition.y)
            : new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);

        bool fire = _fire || _uiTouch >= 0;

        // A finger that is not moving produces no new information, and queueing an identical
        // event every frame costs the input system a queue entry and a wake-up for nothing.
        if (_lookDelta.sqrMagnitude < 0.000001f
            && Mathf.Abs(_wheel) < 0.000001f
            && fire == _pushedFire
            && _aim == _pushedAim
            && (position - _pushedPosition).sqrMagnitude < 0.01f)
        {
            return;
        }

        _pushedFire = fire;
        _pushedAim = _aim;
        _pushedPosition = position;

        MouseState state = new MouseState
        {
            position = position,
            delta = _lookDelta,
            scroll = new Vector2(0f, _wheel),
        };

        state = state.WithButton(MouseButton.Left, fire);
        state = state.WithButton(MouseButton.Right, _aim);

        _lookDelta = Vector2.zero;
        _wheel = 0f;
        InputSystem.QueueStateEvent(_mouse, state);
    }

    private void PushKeyboard()
    {
        // The previous version allocated a Key[] every frame - at 120 fps that is pure garbage
        // for no reason. One reusable buffer, and an event only when the held set changed.
        bool changed = _held.Count != _pushedKeys.Count;
        if (!changed)
        {
            foreach (Key key in _held)
            {
                if (!_pushedKeys.Contains(key))
                {
                    changed = true;
                    break;
                }
            }
        }

        if (!changed)
        {
            return;
        }

        if (_keyBuffer.Length < _held.Count)
        {
            _keyBuffer = new Key[Mathf.NextPowerOfTwo(_held.Count + 4)];
        }

        _pushedKeys.Clear();
        int index = 0;
        foreach (Key key in _held)
        {
            _keyBuffer[index++] = key;
            _pushedKeys.Add(key);
        }

        Key[] pressed = new Key[index];
        System.Array.Copy(_keyBuffer, pressed, index);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(pressed));
    }

    // ------------------------------------------------------------------------- presets
    private void ApplyPreset(int level, bool persist)
    {
        _preset = Mathf.Clamp(level, 0, 2);
        if (persist)
        {
            PlayerPrefs.SetInt(PrefPreset, _preset);
            PlayerPrefs.Save();
        }

        // Level first, then the overrides. The old order applied every value and then called
        // SetQualityLevel, which replaces all of them with the project's own stored levels -
        // which is why the presets changed nothing on the device.
        try
        {
            QualitySettings.SetQualityLevel(Mathf.Clamp(_preset, 0, QualitySettings.names.Length - 1), true);
        }
        catch (System.Exception)
        {
        }

        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = 60;
        Application.backgroundLoadingPriority = ThreadPriority.Low;
        QualitySettings.skinWeights = SkinWeights.FourBones;
        QualitySettings.antiAliasing = 0;           // 4x MSAA is pure bandwidth on a tile GPU
        QualitySettings.realtimeReflectionProbes = false;
        QualitySettings.softParticles = false;
        QualitySettings.softVegetation = false;
        QualitySettings.billboardsFaceCameraPosition = false;
        QualitySettings.shadowProjection = ShadowProjection.CloseFit;
        QualitySettings.shadows = _shadows ? ShadowQuality.All : ShadowQuality.Disable;

        // Async upload of textures in small slices instead of one long stall per texture.
        QualitySettings.asyncUploadTimeSlice = 2;
        QualitySettings.asyncUploadBufferSize = 4;
        QualitySettings.particleRaycastBudget = 8;

        if (_preset == 0)
        {
            QualitySettings.shadowDistance = 20f;
            QualitySettings.shadowCascades = 1;
            QualitySettings.shadowResolution = ShadowResolution.Low;
            QualitySettings.lodBias = 0.55f;
            QualitySettings.maximumLODLevel = 1;
            QualitySettings.pixelLightCount = 1;
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.Disable;
        }
        else if (_preset == 1)
        {
            QualitySettings.shadowDistance = 45f;
            QualitySettings.shadowCascades = 2;
            QualitySettings.shadowResolution = ShadowResolution.Medium;
            QualitySettings.lodBias = 1f;
            QualitySettings.maximumLODLevel = 0;
            QualitySettings.pixelLightCount = 2;
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.Enable;
        }
        else
        {
            QualitySettings.shadowDistance = 70f;
            QualitySettings.shadowCascades = 4;
            QualitySettings.shadowResolution = ShadowResolution.High;
            QualitySettings.lodBias = 1.2f;
            QualitySettings.maximumLODLevel = 0;
            QualitySettings.pixelLightCount = 4;
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.Enable;
        }

        // Keep physics at 50 Hz across presets; the performance default must not slow
        // simulation ticks merely because it reduces rendering quality.
        Time.fixedDeltaTime = 0.02f;

        QualitySettings.globalTextureMipmapLimit = _mipLimit;
        ApplyRenderScale();
        TuneCameras();
        TuneTerrains();
        CullFoliageShadowCasters();
    }

    // ---------------------------------------------------------------------------- drawing
    private void OnGUI()
    {
        if (!_layoutReady || _dormant)
        {
            return;
        }

        // IMGUI runs Layout, Repaint (and input) events every frame. Everything below is drawing,
        // so it belongs to Repaint alone; doing it for every event is pure waste on a phone.
        if (Event.current != null && Event.current.type != EventType.Repaint)
        {
            return;
        }

        GUI.depth = -1000;
        Texture2D white = Texture2D.whiteTexture;

        if (_style == null)
        {
            _style = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                wordWrap = false,
                clipping = TextClipping.Clip,
                richText = false,
            };
            _style.normal.textColor = Color.white;
        }

        GUIStyle style = _style;

        if (!_menuActive && !_hidden)
        {
            // stick
            float stickRadius = Mathf.Min(Screen.width, Screen.height) * 0.105f * Mathf.Clamp(_stickScale, 0.7f, 1.5f);
            Ring(_stickCentre.x, _stickCentre.y, stickRadius, 0.06f);
            Vector2 knob = _moveTouch >= 0 ? _stickCurrent : _stickCentre;
            Ring(knob.x, knob.y, stickRadius * 0.34f, 0.13f);

            for (int index = 0; index < _hits.Count; index++)
            {
                Hit hit = _hits[index];
                if (hit.Label == "MOVE")
                {
                    continue;
                }

                bool held = IsHeld(hit.Label);
                DrawButton(hit, held, style);

                if (hit.Label == "OPEN")
                {
                    // Three bars rather than a glyph: no font dependency, and it reads as a menu.
                    float width = hit.Area.width * 0.42f;
                    float thickness = Mathf.Max(2f, hit.Area.width * 0.075f);
                    for (int bar = 0; bar < 3; bar++)
                    {
                        GUI.color = new Color(1f, 1f, 1f, 0.75f);
                        GUI.DrawTexture(new Rect(hit.Area.center.x - width * 0.5f,
                            hit.Area.center.y - thickness * 2f + bar * thickness * 2f,
                            width, thickness), Texture2D.whiteTexture);
                    }

                    GUI.color = Color.white;
                }
            }

            if (_showFps)
            {
                style.fontSize = Mathf.Max(9, Mathf.RoundToInt(Screen.height * 0.016f));
                style.alignment = TextAnchor.LowerLeft;
                GUI.color = new Color(1f, 1f, 1f, 0.45f);
                GUI.Label(new Rect(14f, Screen.height - 34f, 120f, 24f), _fps + " fps", style);
                style.alignment = TextAnchor.MiddleCenter;
            }
        }

        if (_panelOpen)
        {
            DrawPanelBody(style);
        }

        GUI.color = Color.white;
    }

    private static Texture2D _discTexture;
    private static Texture2D _ringTexture;

    // Generated once, not shipped: a white disc and a white annulus, both anti-aliased by the
    // alpha ramp. Drawing these tinted replaces the flat grey rectangles with round, soft-edged
    // controls without adding a single byte to the APK.
    private static Texture2D SoftDisc()
    {
        if (_discTexture == null)
        {
            _discTexture = BuildCircle(false);
        }

        return _discTexture;
    }

    private static Texture2D SoftRing()
    {
        if (_ringTexture == null)
        {
            _ringTexture = BuildCircle(true);
        }

        return _ringTexture;
    }

    private static Texture2D BuildCircle(bool ring)
    {
        const int size = 64;
        Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.filterMode = FilterMode.Bilinear;
        Color32[] pixels = new Color32[size * size];
        float centre = (size - 1) * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = x - centre;
                float dy = y - centre;
                float distance = Mathf.Sqrt(dx * dx + dy * dy) / centre;
                float alpha = Mathf.Clamp01((1f - distance) * centre * 0.75f);
                if (ring)
                {
                    alpha *= Mathf.Clamp01((distance - 0.84f) * centre * 0.75f);
                }

                pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
            }
        }

        texture.SetPixels32(pixels);
        texture.Apply(false, false);
        return texture;
    }

    private static void Ring(float centreX, float centreY, float radius, float alpha)
    {
        GUI.color = new Color(1f, 1f, 1f, alpha);
        GUI.DrawTexture(Circle(centreX, centreY, radius), SoftRing());
    }

    private void DrawButton(Hit hit, bool held, GUIStyle style)
    {
        Rect area = hit.Area;
        float radius = area.width * 0.5f;
        float centreX = area.x + radius;
        float centreY = area.y + radius;

        GUI.color = new Color(1f, 1f, 1f, held ? 0.22f : 0.05f);
        GUI.DrawTexture(Circle(centreX, centreY, radius), SoftDisc());
        GUI.color = new Color(1f, 1f, 1f, held ? 0.95f : 0.22f);
        GUI.DrawTexture(Circle(centreX, centreY, radius * 0.93f), SoftRing());

        string caption = ShortLabel(hit.Label);
        if (!string.IsNullOrEmpty(caption))
        {
            // Text is clipped, never wrapped: a wrapped "RELOAD" is what produced the smudges.
            style.wordWrap = false;
            style.clipping = TextClipping.Clip;
            style.fontSize = Mathf.Clamp(Mathf.RoundToInt(radius * 0.60f), 9, 26);
            style.normal.textColor = held ? Color.white : new Color(1f, 1f, 1f, 0.40f);
            GUI.color = Color.white;
            GUI.Label(Circle(centreX, centreY, radius * 0.86f), caption, style);
        }
    }

    private void DrawPanelBody(GUIStyle style)
    {
        Rect panel = PanelRect();

        GUI.color = new Color(0.03f, 0.035f, 0.04f, 0.96f);
        GUI.DrawTexture(panel, Texture2D.whiteTexture);
        GUI.color = new Color(1f, 1f, 1f, 0.16f);
        GUI.DrawTexture(new Rect(panel.x, panel.yMax - 2f, panel.width, 2f), Texture2D.whiteTexture);

        float pad = panel.width * 0.030f;
        float rowHeight = panel.height * PanelRowHeight;

        style.alignment = TextAnchor.MiddleLeft;
        style.fontSize = Mathf.Clamp(Mathf.RoundToInt(rowHeight * 0.46f), 9, 30);
        style.normal.textColor = new Color(1f, 1f, 1f, 0.72f);
        GUI.color = Color.white;
        GUI.Label(new Rect(panel.x + pad, panel.yMax - panel.height * 0.070f, panel.width * 0.52f, rowHeight),
            "MOBILE CONTROLS", style);

        string[] values =
        {
            SignName(_signLookX), SignName(_signLookY), SignName(_signMoveX), SignName(_signMoveY),
            ResolutionName(), _renderScale.ToString("0.00"),
            _mipLimit.ToString(), _shadows ? "ON" : "OFF", QualityName(),
            _sens.ToString("0.00"), _hidden ? "HIDDEN" : "SHOWN", _skyLight ? "ON" : "OFF",
            _warmShaders ? "ON" : "OFF",
        };

        style.normal.textColor = new Color(1f, 1f, 1f, 0.52f);
        for (int row = 0; row < PanelCaptions.Length; row++)
        {
            float y = RowTop(panel, row);
            GUI.Label(new Rect(panel.x + pad, y, panel.width * 0.34f, rowHeight), PanelCaptions[row], style);
            GUI.Label(new Rect(panel.x + pad + panel.width * 0.34f, y, panel.width * 0.22f, rowHeight),
                values[row], style);
        }

        style.alignment = TextAnchor.MiddleCenter;
        style.fontSize = Mathf.Clamp(Mathf.RoundToInt(rowHeight * 0.40f), 9, 26);
        for (int index = 0; index < _hits.Count; index++)
        {
            Hit hit = _hits[index];
            GUI.color = new Color(1f, 1f, 1f, 0.09f);
            GUI.DrawTexture(hit.Area, Texture2D.whiteTexture);
            GUI.color = new Color(1f, 1f, 1f, 0.28f);
            GUI.DrawTexture(new Rect(hit.Area.x, hit.Area.y, hit.Area.width, 1f), Texture2D.whiteTexture);
            GUI.color = Color.white;
            style.normal.textColor = new Color(1f, 1f, 1f, 0.90f);
            style.wordWrap = false;
            style.clipping = TextClipping.Clip;
            GUI.Label(hit.Area, PanelLabel(hit.Label), style);
        }
    }

    private static string SignName(int sign)
    {
        return sign < 0 ? "FLIPPED" : "NORMAL";
    }

    private static string PanelLabel(string label)
    {
        switch (label)
        {
            case "LKX":
            case "LKY":
            case "MVX":
            case "MVY":
                return "FLIP";
            case "SENS-":
            case "SCALE-":
            case "MIP-":
                return "-";
            case "SENS+":
            case "SCALE+":
            case "MIP+":
                return "+";
            case "STICK-":
                return "-";
            case "STICK+":
                return "+";
            case "WARMOFF":
                return "OFF";
            case "WARMON":
                return "ON";
            case "SKYOFF":
                return "OFF";
            case "SKYON":
                return "ON";
            case "SHOFF":
                return "OFF";
            case "SHON":
                return "ON";
            case "R480":
                return "480";
            case "R540":
                return "540";
            case "R720":
                return "720";
            case "RNAT":
                return "NATIVE";
            case "HIDE":
            case "FPS":
                return "TOGGLE";
            case "QLOW":
                return "LOW";
            case "QMED":
                return "MED";
            case "QHIGH":
                return "HIGH";
            case "CLOSE":
                return "X";
            default:
                return label;
        }
    }

    // Read by the diagnostics class, so a Drive log says which signs and which settings were
    // live when the numbers were taken. Without that, two runs cannot be compared.
    internal static string StateLine()
    {
        if (_instance == null)
        {
            return "preset=- scale=- mips=- signs=-";
        }

        return "preset=" + _instance._preset
            + " scale=" + _instance._renderScale.ToString("0.00")
            + " mips=" + _instance._mipLimit
            + " lookX=" + _instance._signLookX + " lookY=" + _instance._signLookY
            + " moveX=" + _instance._signMoveX + " moveY=" + _instance._signMoveY
            + " sens=" + _instance._sens.ToString("0.00")
            + " buffer=" + BufferScale().ToString("0.00")
            + " screen=" + Screen.width + "x" + Screen.height
            + " controls=" + (_instance._hidden ? "hidden" : "shown");
    }

    private static float BufferScale()
    {
        // Readback of the dynamic-resolution factor: if this stays 1.00 the lever is a no-op in
        // this pipeline, and the log says so instead of the panel pretending otherwise.
        try
        {
            return UnityEngine.ScalableBufferManager.widthScaleFactor;
        }
        catch (System.Exception)
        {
            return -1f;
        }
    }

    private string QualityName()
    {
        switch (_preset)
        {
            case 0:
                return "LOW";
            case 2:
                return "HIGH";
            default:
                return "MED";
        }
    }

    private static string ShortLabel(string label)
    {
        switch (label)
        {
            case "RELOAD":
                return "RLD";
            case "CROUCH":
                return "CRC";
            case "SPRINT":
                return "SPR";
            case "LIGHT":
                return "LGT";
            case "USE":
                return "USE";
            default:
                return label;
        }
    }

    private bool IsHeld(string label)
    {
        foreach (KeyValuePair<int, string> entry in _buttonTouch)
        {
            if (entry.Value == label)
            {
                return true;
            }
        }

        return false;
    }
}

// ---------------------------------------------------------------------------------------
// CHICKENWAR diagnostics
// ---------------------------------------------------------------------------------------
// Written because the deployment screen stays greyed with "Preparing routes..." on screen.
// A greyed button is the game refusing the interaction, not the touch layer losing it, so
// the answer has to come from inside the running game. There is no adb here, so the game
// reports on itself:
//
//   * every Unity log message and exception is kept in a ring buffer;
//   * the buffer is flushed to persistentDataPath/chickenwar-diag.txt (a file the phone's
//     file manager can reach) so nothing has to be reproduced;
//   * a three-finger tap anywhere shows the last messages on screen, which is enough to
//     photograph;
//   * while that overlay is up, objects whose type name mentions Deploy/Route/Generat are
//     probed once a second: their Button.interactable state and boolean fields are printed,
//     which is what tells us whether a flag never flips or a coroutine died.
//
// It is dormant with the rest of the layer on a real keyboard/mouse, and every path is
// wrapped so a diagnostic failure can never break the game.
public class ChickenwarDiagnostics : MonoBehaviour
{
    private const int Capacity = 400;
    private const float FlushInterval = 5f;

    private readonly Queue<string> _lines = new Queue<string>(Capacity);
    private readonly List<string> _probes = new List<string>();

    private int _exceptions;
    private string _lastException = string.Empty;
    private int _invalidBlitCount;
    private float _invalidBlitNextReport;
    private bool _invalidBlitStackRecorded;
    private string _scene = string.Empty;
    private float _flushAt;
    private float _probeAt;
    private float _perfAt;

    // Frame budget, in the game's own numbers. ProfilerRecorder is the only runtime source for
    // draw calls, but it lives in Unity.Profiling.CoreModule while Profiler lives in
    // UnityEngine.Profiling - and guessing which namespace a type is in has cost this project
    // three hour-long builds. So it is reached by reflection: a type that is not there degrades
    // to -1 in the log instead of failing the compile, and the build cannot break over it.
    private object _batches;
    private object _setPass;
    private object _triangles;
    private object _textureMemory;
    private object _gcAlloc;
    private System.Type _recorderType;
    private bool _perfStarted;
    private bool _perfUnavailable;
    private float _tripleTapAt = -1f;
    private bool _visible;
    private bool _dormant;
    private int _fps;
    private int _fpsBelow;
    private int _perfSteps;
    private int _frames;
    private float _fpsAt;

    private void Awake()
    {
        try
        {
            Application.logMessageReceived += OnLog;
            _scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            Append("DIAG: booted, scene=" + _scene + ", device=" + SystemInfo.deviceModel
                   + ", gfx=" + SystemInfo.graphicsDeviceType + ", api=" + SystemInfo.graphicsDeviceVersion);
            Flush();
        }
        catch (System.Exception exception)
        {
            _dormant = true;
            Debug.LogError("CHICKENWAR diagnostics disabled: " + exception);
        }
    }

    private void OnDestroy()
    {
        try
        {
            Application.logMessageReceived -= OnLog;
        }
        catch
        {
            // shutting down
        }
    }

    private void OnLog(string message, string stack, LogType type)
    {
        if (_dormant)
        {
            return;
        }

        if (type == LogType.Exception || type == LogType.Error)
        {
            _exceptions++;
            _lastException = message;
        }

        // A bad blit can log every frame and evict the useful loading history from the
        // bounded diagnostic buffer. Keep a count and sample it; this only affects our
        // copy of the log, not the engine error or its underlying cause.
        if (type == LogType.Error && message.StartsWith("Invalid pass number") && message.Contains("Graphics.Blit"))
        {
            _invalidBlitCount++;
            if (!_invalidBlitStackRecorded && !string.IsNullOrEmpty(stack))
            {
                Append("DIAG: first invalid blit stack: " + (stack.Length > 1200 ? stack.Substring(0, 1200) : stack));
                _invalidBlitStackRecorded = true;
            }
            if (_invalidBlitCount == 1 || Time.realtimeSinceStartup >= _invalidBlitNextReport)
            {
                _invalidBlitNextReport = Time.realtimeSinceStartup + 5f;
                Append("[" + type + "] " + message + " (total invalid blits=" + _invalidBlitCount + ")");
            }
            return;
        }

        Append("[" + type + "] " + message);
        if (type == LogType.Exception && !string.IsNullOrEmpty(stack))
        {
            Append(stack.Length > 600 ? stack.Substring(0, 600) : stack);
        }
    }

    private void Append(string line)
    {
        if (_lines.Count >= Capacity)
        {
            _lines.Dequeue();
        }

        _lines.Enqueue(System.DateTime.UtcNow.ToString("HH:mm:ss") + " " + line);
    }

    // This is a desktop FPS composed for a wide frame. The device screenshot showed it
    // rendering as a letterboxed strip in the middle of a portrait screen, which wastes two
    // thirds of the display and shrinks every control into a few pixels. The build settings
    // ask for landscape too; this enforces it even if the manifest disagrees, and re-applies
    // it if the user rotates.
    private static void ForceLandscape()
    {
        try
        {
            Screen.autorotateToPortrait = false;
            Screen.autorotateToPortraitUpsideDown = false;
            Screen.autorotateToLandscapeLeft = true;
            Screen.autorotateToLandscapeRight = true;
            // Unity has no SensorLandscape value (that is the Android SDK's): AutoRotation
            // restricted to the two landscape flags *is* sensor landscape, and it is the only
            // spelling that compiles here - CS0117 killed run 47128752880.
            Screen.orientation = ScreenOrientation.AutoRotation;
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("CHICKENWAR orientation lock failed: " + exception.Message);
        }
    }

    private void OnApplicationFocus(bool focused)
    {
        if (focused && Screen.width < Screen.height)
        {
            ForceLandscape();
        }
    }

    // The screenshot showed Android's shade pulled down over the game: a look-swipe that
    // starts on the top edge belongs to the system, not to us. Immersive mode removes the
    // strip that accepts those swipes, so the camera keeps the whole screen.
    private static void EnterImmersive()
    {
        if (Application.platform != RuntimePlatform.Android)
        {
            return;
        }

        try
        {
            using (AndroidJavaClass player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (AndroidJavaObject activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (AndroidJavaObject window = activity.Call<AndroidJavaObject>("getWindow"))
            {
                AndroidJavaObject decor = window.Call<AndroidJavaObject>("getDecorView");
                activity.Call("runOnUiThread", new AndroidJavaRunnable(() =>
                {
                    // SYSTEM_UI_FLAG_FULLSCREEN | HIDE_NAVIGATION | LAYOUT_FULLSCREEN
                    // | LAYOUT_STABLE | IMMERSIVE_STICKY
                    decor.Call("setSystemUiVisibility", 0x00000004 | 0x00000002 | 0x00000400
                        | 0x00000100 | 0x00001000);
                }));
            }
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("CHICKENWAR immersive mode unavailable: " + exception.Message);
        }
    }

    private void Update()
    {
        if (_dormant)
        {
            return;
        }

        try
        {
            _frames++;
            if (Time.unscaledTime > _fpsAt)
            {
                _fps = Mathf.RoundToInt(_frames / Mathf.Max(0.001f, Time.unscaledTime - _fpsAt));
                _frames = 0;
                _fpsAt = Time.unscaledTime;
            }

            string scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            if (scene != _scene)
            {
                _scene = scene;
                Append("DIAG: scene -> " + scene);
            }

            if (Time.unscaledTime > _perfAt)
            {
                _perfAt = Time.unscaledTime + 2f;
                SamplePerf();
            }

            DetectThreeFingers();

            if (Time.unscaledTime > _flushAt)
            {
                _flushAt = Time.unscaledTime + FlushInterval;
                Flush();
            }

            if (_visible && Time.unscaledTime > _probeAt)
            {
                _probeAt = Time.unscaledTime + 1f;
                Probe();
            }
        }
        catch (System.Exception exception)
        {
            _dormant = true;
            Debug.LogError("CHICKENWAR diagnostics disabled: " + exception);
        }
    }

    private void StartPerf()
    {
        if (_perfStarted || _perfUnavailable)
        {
            return;
        }

        _perfStarted = true;
        try
        {
            _recorderType = System.Type.GetType("Unity.Profiling.ProfilerRecorder, Unity.Profiling.CoreModule")
                ?? System.Type.GetType("Unity.Profiling.ProfilerRecorder");
            System.Type categoryType = System.Type.GetType("Unity.Profiling.ProfilerCategory, Unity.Profiling.CoreModule")
                ?? System.Type.GetType("Unity.Profiling.ProfilerCategory");

            if (_recorderType == null || categoryType == null)
            {
                _perfUnavailable = true;
                Append("perf: ProfilerRecorder type not present");
                return;
            }

            System.Reflection.MethodInfo start = null;
            System.Reflection.MethodInfo[] methods = _recorderType.GetMethods(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            for (int index = 0; index < methods.Length; index++)
            {
                System.Reflection.MethodInfo method = methods[index];
                if (method.Name != "StartNew")
                {
                    continue;
                }

                System.Reflection.ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length >= 2
                    && parameters[0].ParameterType == categoryType
                    && parameters[1].ParameterType == typeof(string))
                {
                    start = method;
                    break;
                }
            }

            if (start == null)
            {
                _perfUnavailable = true;
                Append("perf: StartNew(category, name) not present");
                return;
            }

            object render = Category(categoryType, "Render");
            object memory = Category(categoryType, "Memory");

            _batches = Start(start, render, "Batches");
            _setPass = Start(start, render, "SetPass Calls");
            _triangles = Start(start, render, "Triangles");
            _textureMemory = Start(start, memory, "Texture Memory");
            _gcAlloc = Start(start, memory, "GC Allocated In Frame");
        }
        catch (System.Exception exception)
        {
            _perfUnavailable = true;
            Append("perf: recorders unavailable - " + exception.Message);
        }
    }

    private static object Category(System.Type categoryType, string name)
    {
        System.Reflection.PropertyInfo property = categoryType.GetProperty(name,
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        return property != null ? property.GetValue(null) : null;
    }

    private static object Start(System.Reflection.MethodInfo start, object category, string name)
    {
        if (category == null)
        {
            return null;
        }

        System.Reflection.ParameterInfo[] parameters = start.GetParameters();
        object[] arguments = new object[parameters.Length];
        arguments[0] = category;
        arguments[1] = name;
        for (int index = 2; index < arguments.Length; index++)
        {
            arguments[index] = parameters[index].HasDefaultValue
                ? parameters[index].DefaultValue
                : System.Type.Missing;
        }

        return start.Invoke(null, arguments);
    }

    private long Read(object recorder)
    {
        if (recorder == null || _recorderType == null)
        {
            return -1L;
        }

        try
        {
            System.Reflection.PropertyInfo valid = _recorderType.GetProperty("Valid");
            if (valid != null && !System.Convert.ToBoolean(valid.GetValue(recorder)))
            {
                return -1L;
            }

            System.Reflection.PropertyInfo last = _recorderType.GetProperty("LastValue");
            return last != null ? System.Convert.ToInt64(last.GetValue(recorder)) : -1L;
        }
        catch (System.Exception)
        {
            return -1L;
        }
    }

    private void SamplePerf()
    {
        StartPerf();

        long mono = -1L;
        long total = -1L;
        try
        {
            mono = UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong();
            total = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong();
        }
        catch (System.Exception)
        {
        }

        long textureBytes = Read(_textureMemory);
        Append("perf: scene=" + _scene
            + " fps=" + _fps
            + " batches=" + Read(_batches)
            + " setpass=" + Read(_setPass)
            + " tris=" + Read(_triangles)
            + " texMB=" + (textureBytes < 0 ? -1 : textureBytes / 1048576L)
            + " gcKB=" + (Read(_gcAlloc) / 1024L)
            + " monoMB=" + (mono < 0 ? -1 : mono / 1048576L)
            + " totalMB=" + (total < 0 ? -1 : total / 1048576L)
            + " " + ChickenwarTouchControls.StateLine());
    }

    private void DetectThreeFingers()
    {
        var touchscreen = UnityEngine.InputSystem.Touchscreen.current;
        if (touchscreen == null)
        {
            return;
        }

        int pressed = 0;
        for (int index = 0; index < touchscreen.touches.Count; index++)
        {
            if (touchscreen.touches[index].press.isPressed)
            {
                pressed++;
            }
        }

        if (pressed < 3)
        {
            _tripleTapAt = -1f;
            return;
        }

        if (_tripleTapAt < 0f)
        {
            _tripleTapAt = Time.unscaledTime;
        }
        else if (Time.unscaledTime - _tripleTapAt > 0.6f)
        {
            _visible = !_visible;
            _tripleTapAt = -1f;
            Append("DIAG: overlay " + (_visible ? "shown" : "hidden"));
        }
    }

    private void Probe()
    {
        _probes.Clear();
        _probes.Add("scene=" + _scene + "  fps=" + _fps + "  exceptions=" + _exceptions);
        // What this interface is actually made of. Three pipeline searches failed to find
        // UGUI Buttons, UGUI Text or the stall label in the project, so the inventory is
        // taken on the device, where the truth is.
        try
        {
            int canvases = Object.FindObjectsOfType<Canvas>().Length;
            int uguiText = Object.FindObjectsOfType<UnityEngine.UI.Text>().Length;
            int graphics = Object.FindObjectsOfType<UnityEngine.UI.Graphic>().Length;
            System.Type tmp = System.Type.GetType("TMPro.TextMeshProUGUI, Unity.TextMeshPro");
            int tmpText = tmp != null ? Object.FindObjectsOfType(tmp).Length : -1;
            System.Type docType = System.Type.GetType("UnityEngine.UIElements.UIDocument, UnityEngine.UIElementsModule");
            int uiDocs = docType != null ? Object.FindObjectsOfType(docType).Length : -1;
            int raycasters = Object.FindObjectsOfType<UnityEngine.EventSystems.BaseRaycaster>().Length;
            _probes.Add($"ui: canvas={canvases} text={uguiText} graphic={graphics} tmp={tmpText} "
                        + $"uidoc={uiDocs} raycaster={raycasters} cursor={Cursor.lockState}");
        }
        catch (System.Exception exception)
        {
            _probes.Add("ui inventory failed: " + exception.GetType().Name);
        }

        _probes.Add("target=" + Application.targetFrameRate + "  shadows=" + QualitySettings.shadows
                    + "  lod=" + QualitySettings.lodBias.ToString("0.0")
                    + "  vsync=" + QualitySettings.vSyncCount);

        if (!string.IsNullOrEmpty(_lastException))
        {
            _probes.Add("last: " + (_lastException.Length > 160 ? _lastException.Substring(0, 160) : _lastException));
        }

        // Which object actually owns the stall text, and what is attached to it. This is the
        // question the pipeline could not answer: label_hits=0 in scenes and prefabs, no
        // Button.interactable anywhere in the code, so the label has to be found at runtime.
        try
        {
            UnityEngine.UI.Text[] labels = Resources.FindObjectsOfTypeAll<UnityEngine.UI.Text>();
            for (int index = 0; index < labels.Length; index++)
            {
                UnityEngine.UI.Text label = labels[index];
                if (label == null || !label.isActiveAndEnabled || string.IsNullOrEmpty(label.text)
                    || label.text.Length > 64)
                {
                    continue;
                }

                string lowered = label.text.ToLowerInvariant();
                if (!lowered.Contains("repar") && !lowered.Contains("oute") && !lowered.Contains("deploy"))
                {
                    continue;
                }

                System.Text.StringBuilder who = new System.Text.StringBuilder("label '");
                who.Append(label.text).Append("' on ").Append(Path(label.transform));
                Component[] components = label.GetComponents<Component>();
                who.Append(" +[");
                for (int component = 0; component < components.Length; component++)
                {
                    if (components[component] != null)
                    {
                        who.Append(components[component].GetType().Name).Append(' ');
                    }
                }

                who.Append(']');
                _probes.Add(who.ToString());
                if (_probes.Count > 16)
                {
                    break;
                }
            }
        }
        catch (System.Exception exception)
        {
            _probes.Add("label probe failed: " + exception.GetType().Name);
        }

        try
        {
            UnityEngine.UI.Button[] buttons = Resources.FindObjectsOfTypeAll<UnityEngine.UI.Button>();
            for (int index = 0; index < buttons.Length; index++)
            {
                UnityEngine.UI.Button button = buttons[index];
                if (button == null || !button.isActiveAndEnabled)
                {
                    continue;
                }

                if (!button.interactable)
                {
                    string label = Label(button.gameObject);
                    _probes.Add("disabled button: " + (string.IsNullOrEmpty(label) ? button.name : label));
                }
            }

            MonoBehaviour[] behaviours = Resources.FindObjectsOfTypeAll<MonoBehaviour>();
            for (int index = 0; index < behaviours.Length; index++)
            {
                MonoBehaviour behaviour = behaviours[index];
                if (behaviour == null || !behaviour.isActiveAndEnabled)
                {
                    continue;
                }

                string type = behaviour.GetType().Name;
                bool interesting = type.IndexOf("Deploy", System.StringComparison.OrdinalIgnoreCase) >= 0
                                   || type.IndexOf("Route", System.StringComparison.OrdinalIgnoreCase) >= 0
                                   || type.IndexOf("Generat", System.StringComparison.OrdinalIgnoreCase) >= 0
                                   || type.IndexOf("Loadout", System.StringComparison.OrdinalIgnoreCase) >= 0;
                if (!interesting)
                {
                    continue;
                }

                System.Text.StringBuilder line = new System.Text.StringBuilder(type).Append(':');
                System.Reflection.FieldInfo[] fields = behaviour.GetType().GetFields(
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
                    | System.Reflection.BindingFlags.NonPublic);
                for (int field = 0; field < fields.Length && line.Length < 220; field++)
                {
                    System.Reflection.FieldInfo info = fields[field];
                    if (info.FieldType != typeof(bool) && info.FieldType != typeof(int)
                        && info.FieldType != typeof(float) && info.FieldType != typeof(string))
                    {
                        continue;
                    }

                    object value = null;
                    try
                    {
                        value = info.GetValue(behaviour);
                    }
                    catch
                    {
                        continue;
                    }

                    line.Append(' ').Append(info.Name).Append('=').Append(value ?? "null");
                }

                _probes.Add(line.ToString());
                if (_probes.Count > 14)
                {
                    break;
                }
            }
        }
        catch (System.Exception exception)
        {
            _probes.Add("probe failed: " + exception.GetType().Name);
        }

        Append("DIAG probe: " + string.Join(" | ", _probes.ToArray()));
    }

    private static string Path(Transform transform)
    {
        System.Text.StringBuilder builder = new System.Text.StringBuilder(transform.name);
        Transform parent = transform.parent;
        int depth = 0;
        while (parent != null && depth < 6)
        {
            builder.Insert(0, parent.name + "/");
            parent = parent.parent;
            depth++;
        }

        return builder.ToString();
    }

    private static string Label(GameObject owner)
    {
        UnityEngine.UI.Text text = owner.GetComponentInChildren<UnityEngine.UI.Text>();
        return text != null ? text.text : null;
    }

    private void Flush()
    {
        try
        {
            System.Text.StringBuilder builder = new System.Text.StringBuilder(_lines.Count * 64 + 256);
            builder.AppendLine("CHICKENWAR diagnostics");
            builder.AppendLine("scene=" + _scene + " exceptions=" + _exceptions);
            builder.AppendLine("--- log ---");
            foreach (string line in _lines)
            {
                builder.AppendLine(line);
            }

            System.IO.File.WriteAllText(System.IO.Path.Combine(Application.persistentDataPath,
                "chickenwar-diag.txt"), builder.ToString());
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("CHICKENWAR diagnostics flush failed: " + exception.Message);
        }
    }

    private void OnGUI()
    {
        if (!_visible || _dormant)
        {
            return;
        }

        float width = Screen.width * 0.62f;
        float height = Screen.height * 0.42f;
        GUI.color = new Color(0f, 0f, 0f, 0.82f);
        GUI.DrawTexture(new Rect(8f, 8f, width, height), Texture2D.whiteTexture);
        GUI.color = Color.white;

        GUIStyle style = new GUIStyle(GUI.skin.label)
        {
            fontSize = Mathf.Max(9, Mathf.RoundToInt(Screen.height * 0.011f)),
            wordWrap = true,
            alignment = TextAnchor.UpperLeft,
        };
        style.normal.textColor = new Color(0.85f, 1f, 0.85f);

        System.Text.StringBuilder text = new System.Text.StringBuilder();
        for (int index = 0; index < _probes.Count; index++)
        {
            text.AppendLine(_probes[index]);
        }

        text.AppendLine("--- file: " + System.IO.Path.Combine(Application.persistentDataPath, "chickenwar-diag.txt"));
        GUI.Label(new Rect(16f, 12f, width - 16f, height - 16f), text.ToString(), style);
        GUI.color = Color.white;
    }
}
