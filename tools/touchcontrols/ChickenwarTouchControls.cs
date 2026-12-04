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
    private const string PrefInvert = "cw_invert_y";
    private const string PrefInvertX = "cw_invert_x";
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
    private readonly List<int> _released = new List<int>();
    private readonly List<Hit> _hits = new List<Hit>();
    private readonly List<RaycastResult> _raycastResults = new List<RaycastResult>();

    private Vector2 _lookDelta;
    private float _wheel;
    private bool _fire;
    private bool _aim;

    private int _moveTouch = -1;
    private Vector2 _stickOrigin;
    private Vector2 _stickCurrent;

    private int _uiTouch = -1;
    private Vector2 _uiPosition;
    private PointerEventData _pointerData;

    private float _sens = 1f;
    private float _stickScale = 1f;
    private bool _invertY;
    private bool _invertX;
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
        "SENSITIVITY", "STICK SIZE", "INVERT Y", "HIDE CONTROLS", "FPS COUNTER", "QUALITY",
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
        // Device report: swiping rotates the view the wrong way. The game adds Mouse.delta to
        // its own yaw/pitch, so the sign that feels natural is the opposite of a raw drag -
        // default to flipped on both axes and let the panel turn it off.
        _invertY = PlayerPrefs.GetInt(PrefInvert, 1) == 1;
        _invertX = PlayerPrefs.GetInt(PrefInvertX, 1) == 1;
        _stickScale = PlayerPrefs.GetFloat(PrefStick, 1f);
        _preset = PlayerPrefs.GetInt(PrefPreset, 1);
        _hidden = PlayerPrefs.GetInt(PrefHidden, 0) == 1;
        _showFps = PlayerPrefs.GetInt(PrefFps, 0) == 1;

        Application.targetFrameRate = 60;
        QualitySettings.vSyncCount = 0;
        Screen.sleepTimeout = SleepTimeout.NeverSleep;
        ForceLandscape();
        EnterImmersive();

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
            Pump();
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
        RowButton(panel.transform, font, "INVERT", 0.84f, 0f, ToggleInvert);

        Row(panel.transform, font, "GRAPHICS", 0.30f);
        RowButton(panel.transform, font, "LOW", 0.40f, -0.30f, () => ApplyPreset(0, true));
        RowButton(panel.transform, font, "MED", 0.62f, -0.30f, () => ApplyPreset(1, true));
        RowButton(panel.transform, font, "HIGH", 0.84f, -0.30f, () => ApplyPreset(2, true));

        Row(panel.transform, font, "INTERFACE", 0.66f);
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

    private void ToggleInvert()
    {
        _invertY = !_invertY;
        PlayerPrefs.SetInt(PrefInvert, _invertY ? 1 : 0);
        PlayerPrefs.Save();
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

        if (!_layoutReady)
        {
            _layoutReady = true;
        }

        float unit = Mathf.Min(Screen.width, Screen.height);
        float scale = Mathf.Clamp(_stickScale, 0.7f, 1.5f);
        float stickRadius = unit * 0.105f * scale;
        _stickCentre = new Vector2(unit * 0.19f, Screen.height - unit * 0.27f);

        // The fallback panel owns every touch while it is open.
        if (_panelOpen)
        {
            LayoutPanel();
            return;
        }

        // No chrome while the game is showing a screen of its own: that was the bug that
        // parked FIRE on top of DEPLOY.
        if (_menuActive || _hidden)
        {
            return;
        }

        AddHit("MOVE", Circle(_stickCentre.x, _stickCentre.y, stickRadius * 1.25f));

        float right = Screen.width - unit * 0.10f;
        float lowRow = Screen.height - unit * 0.10f;
        float highRow = Screen.height - unit * 0.28f;

        float big = unit * 0.062f * scale;
        float small = unit * 0.044f * scale;

        AddHit("FIRE", Circle(right - big * 0.4f, lowRow - big * 0.3f, big));
        AddHit("AIM", Circle(right - big * 2.3f, lowRow - big * 0.2f, small));
        AddHit("RELOAD", Circle(right - big * 0.35f, highRow - big * 0.7f, small));
        AddHit("JUMP", Circle(right - big * 2.1f, highRow - big * 0.4f, small));
        AddHit("SPRINT", Circle(right - big * 3.6f, highRow - big * 0.4f, small));
        AddHit("CROUCH", Circle(right - big * 3.6f, lowRow - big * 0.35f, small));
        AddHit("USE", Circle(right - big * 5.0f, highRow - big * 0.9f, small * 0.86f));
        AddHit("LIGHT", Circle(unit * 0.10f, Screen.height - unit * 0.52f, small * 0.8f));
    }

    private Rect PanelRect()
    {
        float unit = Mathf.Min(Screen.width, Screen.height);
        float width = Mathf.Min(Screen.width * 0.72f, unit * 1.05f);
        float height = unit * 0.80f;
        return new Rect((Screen.width - width) * 0.5f, (Screen.height - height) * 0.5f, width, height);
    }

    private void PanelButton(Rect panel, int row, int column, string label, float widthFactor)
    {
        float pad = panel.width * 0.045f;
        float rowHeight = panel.height * 0.095f;
        float buttonHeight = rowHeight * 0.62f;
        float buttonWidth = panel.width * widthFactor;
        float x = panel.xMax - pad - buttonWidth * (3 - column);
        float y = panel.y + panel.height * 0.085f + rowHeight * row + (rowHeight - buttonHeight) * 0.5f;
        AddHit(label, new Rect(x, y, buttonWidth, buttonHeight));
    }

    private void LayoutPanel()
    {
        Rect panel = PanelRect();
        PanelButton(panel, 0, 1, "SENS+", 0.10f);
        PanelButton(panel, 0, 2, "SENS-", 0.10f);
        PanelButton(panel, 1, 1, "STICK+", 0.10f);
        PanelButton(panel, 1, 2, "STICK-", 0.10f);
        PanelButton(panel, 2, 1, "INVERT", 0.22f);
        PanelButton(panel, 3, 1, "HIDE", 0.22f);
        PanelButton(panel, 4, 1, "FPS", 0.22f);
        PanelButton(panel, 5, 0, "QLOW", 0.12f);
        PanelButton(panel, 5, 1, "QMED", 0.12f);
        PanelButton(panel, 5, 2, "QHIGH", 0.12f);

        float height = panel.height * 0.085f;
        AddHit("CLOSE", new Rect(panel.xMax - panel.width * 0.30f, panel.yMax - height * 1.25f,
            panel.width * 0.24f, height));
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
        _aim = false;

        if (_touchscreen == null)
        {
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

        delta *= _sens * 0.6f;
        if (_invertX)
        {
            delta.x = -delta.x;
        }

        if (_invertY)
        {
            delta.y = -delta.y;
        }

        _lookDelta += delta;
    }

    private void ApplyButtons()
    {
        _aim = false;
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
                    _aim = true;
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
            case "INVERT":
                ToggleInvert();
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

        MouseState state = new MouseState
        {
            position = position,
            delta = _lookDelta,
            scroll = new Vector2(0f, _wheel),
        };

        state = state.WithButton(MouseButton.Left, _fire || _uiTouch >= 0);
        state = state.WithButton(MouseButton.Right, _aim);

        _lookDelta = Vector2.zero;
        _wheel = 0f;
        InputSystem.QueueStateEvent(_mouse, state);
    }

    private void PushKeyboard()
    {
        Key[] keys = new Key[_held.Count];
        _held.CopyTo(keys);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(keys));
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

        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = 60;
        QualitySettings.shadows = ShadowQuality.All;
        QualitySettings.shadowDistance = 80f;
        QualitySettings.skinWeights = SkinWeights.FourBones;
        QualitySettings.antiAliasing = 0;
        // Per-pixel light count and realtime probes are the two cheapest wins on a phone,
        // and neither changes the art direction.
        QualitySettings.pixelLightCount = 2;
        QualitySettings.realtimeReflectionProbes = false;
        QualitySettings.softParticles = false;

        if (_preset == 0)
        {
            QualitySettings.shadowDistance = 24f;
            QualitySettings.shadows = ShadowQuality.HardOnly;
            QualitySettings.lodBias = 0.6f;
            QualitySettings.antiAliasing = 0;
            QualitySettings.pixelLightCount = 1;
            QualitySettings.maximumLODLevel = 1;
            Application.targetFrameRate = 60;
        }
        else if (_preset == 1)
        {
            QualitySettings.shadowDistance = 60f;
            QualitySettings.shadows = ShadowQuality.All;
            QualitySettings.lodBias = 1f;
            QualitySettings.antiAliasing = 0;
        }
        else
        {
            QualitySettings.shadowDistance = 90f;
            QualitySettings.shadows = ShadowQuality.All;
            QualitySettings.lodBias = 1.2f;
            QualitySettings.antiAliasing = 2;
        }

        QualitySettings.SetQualityLevel(_preset, true);
    }

    // ---------------------------------------------------------------------------- drawing
    private void OnGUI()
    {
        if (!_layoutReady || _dormant)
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

    private static void Ring(float centreX, float centreY, float radius, float alpha)
    {
        Rect area = Circle(centreX, centreY, radius);
        GUI.color = new Color(1f, 1f, 1f, alpha);
        GUI.DrawTexture(area, Texture2D.whiteTexture);
    }

    private void DrawButton(Hit hit, bool held, GUIStyle style)
    {
        Rect area = hit.Area;

        // dark fill, thin border: the game's own HUD aesthetic rather than grey blocks
        GUI.color = held ? new Color(1f, 1f, 1f, 0.18f) : new Color(0f, 0f, 0f, 0.16f);
        GUI.DrawTexture(area, Texture2D.whiteTexture);

        GUI.color = held ? new Color(1f, 1f, 1f, 0.6f) : new Color(1f, 1f, 1f, 0.18f);
        GUI.DrawTexture(new Rect(area.x, area.y, area.width, 1f), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(area.x, area.yMax - 1f, area.width, 1f), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(area.x, area.y, 1f, area.height), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(area.xMax - 1f, area.y, 1f, area.height), Texture2D.whiteTexture);

        style.fontSize = Mathf.Clamp(Mathf.RoundToInt(area.height * 0.26f), 8, 22);
        style.normal.textColor = held ? Color.white : new Color(1f, 1f, 1f, 0.5f);
        GUI.color = Color.white;
        GUI.Label(area, ShortLabel(hit.Label), style);
    }

    private void DrawPanelBody(GUIStyle style)
    {
        Rect panel = PanelRect();

        GUI.color = new Color(0.04f, 0.045f, 0.05f, 0.95f);
        GUI.DrawTexture(panel, Texture2D.whiteTexture);
        GUI.color = new Color(1f, 1f, 1f, 0.40f);
        GUI.DrawTexture(new Rect(panel.x, panel.y, panel.width, 2f), Texture2D.whiteTexture);

        float pad = panel.width * 0.045f;
        float rowHeight = panel.height * 0.095f;
        style.alignment = TextAnchor.MiddleLeft;
        style.fontSize = Mathf.Clamp(Mathf.RoundToInt(rowHeight * 0.42f), 9, 30);
        style.normal.textColor = new Color(1f, 1f, 1f, 0.85f);
        GUI.color = Color.white;

        string[] values =
        {
            _sens.ToString("0.00"), _stickScale.ToString("0.00"),
            _invertY ? "ON" : "OFF", _hidden ? "HIDDEN" : "SHOWN",
            _showFps ? "ON" : "OFF", QualityName(),
        };

        for (int row = 0; row < PanelCaptions.Length; row++)
        {
            float y = panel.y + panel.height * 0.085f + rowHeight * row;
            GUI.Label(new Rect(panel.x + pad, y, panel.width * 0.4f, rowHeight), PanelCaptions[row], style);
            GUI.Label(new Rect(panel.x + pad + panel.width * 0.40f, y, panel.width * 0.2f, rowHeight),
                values[row], style);
        }

        style.alignment = TextAnchor.MiddleCenter;
        style.fontSize = Mathf.Clamp(Mathf.RoundToInt(rowHeight * 0.38f), 9, 26);
        for (int index = 0; index < _hits.Count; index++)
        {
            Hit hit = _hits[index];
            GUI.color = new Color(1f, 1f, 1f, 0.10f);
            GUI.DrawTexture(hit.Area, Texture2D.whiteTexture);
            GUI.color = new Color(1f, 1f, 1f, 0.30f);
            GUI.DrawTexture(new Rect(hit.Area.x, hit.Area.y, hit.Area.width, 1f), Texture2D.whiteTexture);
            GUI.color = Color.white;
            style.normal.textColor = new Color(1f, 1f, 1f, 0.88f);
            GUI.Label(hit.Area, PanelLabel(hit.Label), style);
        }
    }

    private static string PanelLabel(string label)
    {
        switch (label)
        {
            case "SENS-":
            case "STICK-":
                return "-";
            case "SENS+":
            case "STICK+":
                return "+";
            case "INVERT":
                return "TOGGLE";
            case "HIDE":
                return "TOGGLE";
            case "FPS":
                return "TOGGLE";
            case "QLOW":
                return "LOW";
            case "QMED":
                return "MED";
            case "QHIGH":
                return "HIGH";
            case "CLOSE":
                return "CLOSE";
            default:
                return label;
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
    private string _scene = string.Empty;
    private float _flushAt;
    private float _probeAt;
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
            System.Type tmp = Type.GetType("TMPro.TextMeshProUGUI, Unity.TextMeshPro");
            int tmpText = tmp != null ? Object.FindObjectsOfType(tmp).Length : -1;
            int uiDocs = Type.GetType("UnityEngine.UIElements.UIDocument, UnityEngine.UIElementsModule") != null
                ? Object.FindObjectsOfType(Type.GetType("UnityEngine.UIElements.UIDocument, UnityEngine.UIElementsModule")).Length
                : -1;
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
