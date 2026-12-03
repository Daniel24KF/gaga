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
// DESIGN NOTES
// ------------
// * All UI is IMGUI for drawing plus manual hit testing against Touchscreen positions, so
//   it works without a Canvas, an EventSystem or the Input System's UI module, and without
//   letting the GUI swallow touches.
// * Per-frame work reuses cached collections: no allocation in the hot path, because
//   IL2CPP runs Boehm GC and per-frame garbage shows up as hitches.
// * Every touch has a stable role (move / look / button) decided when the finger lands, so
//   the stick and the camera never fight over the same finger, and buttons never rotate
//   the camera.
// * On PC (real keyboard AND mouse present) the overlay stays dormant and the original
//   controls are untouched.
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

public class ChickenwarTouchControls : MonoBehaviour
{
    private const float StickDeadzone = 0.18f;
    private const float LookDeadzone = 1.5f;       // px, kills jitter on a resting finger
    private const float MaxLookStep = 160f;        // px per frame, kills swipe jumps
    private const string PrefSens = "cw_look_sens";
    private const string PrefInvert = "cw_invert_y";
    private const string PrefStick = "cw_stick_scale";
    private const string PrefPreset = "cw_quality";
    private const string PrefHidden = "cw_hidden";

    private static ChickenwarTouchControls _instance;

    private enum Role
    {
        None,
        Move,
        Look,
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

    private Vector2 _lookDelta;
    private float _wheel;
    private bool _fire;
    private bool _aim;

    private int _moveTouch = -1;
    private Vector2 _stickOrigin;
    private Vector2 _stickCurrent;

    private float _sens = 1f;
    private float _stickScale = 1f;
    private bool _invertY;
    private bool _hidden;
    private bool _panelOpen;
    private int _preset = 1;

    private bool _dormant;
    private bool _layoutReady;
    private float _buttonRadius;
    private Vector2 _stickCentre;
    private float _fpsAccumulator;
    private int _fpsFrames;
    private int _fps;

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
        Debug.Log("CHICKENWAR mobile layer: booted");
    }

    private void Awake()
    {
        _instance = this;
        _sens = PlayerPrefs.GetFloat(PrefSens, 1f);
        _invertY = PlayerPrefs.GetInt(PrefInvert, 0) == 1;
        _stickScale = PlayerPrefs.GetFloat(PrefStick, 1f);
        _preset = PlayerPrefs.GetInt(PrefPreset, 1);
        _hidden = PlayerPrefs.GetInt(PrefHidden, 0) == 1;

        Application.targetFrameRate = 60;
        QualitySettings.vSyncCount = 0;
        Screen.sleepTimeout = SleepTimeout.NeverSleep;

        ApplyPreset(_preset, false);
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
        }
    }

    // ---------------------------------------------------------------------------- layout
    private void BuildLayout()
    {
        float unit = Mathf.Min(Screen.width, Screen.height);
        _buttonRadius = unit * 0.062f * Mathf.Clamp(_stickScale, 0.7f, 1.5f);
        _stickCentre = new Vector2(unit * 0.22f, Screen.height - unit * 0.28f);

        _hits.Clear();

        float r = _buttonRadius;
        float right = Screen.width - r * 1.5f;
        float bottom = Screen.height - r * 1.5f;

        AddHit("GEAR", new Rect(r * 0.4f, r * 0.4f, r * 1.3f, r * 1.3f));

        // While the settings panel is open the gameplay buttons are inert, so a stray finger
        // can neither fire the weapon nor be mistaken for a camera swipe.
        if (!_hidden && !_panelOpen)
        {
            AddHit("FIRE", Circle(right, bottom, r * 1.2f));
            AddHit("AIM", Circle(right - r * 2.6f, bottom - r * 0.5f, r * 0.92f));
            AddHit("JUMP", Circle(right - r * 0.1f, bottom - r * 2.7f, r * 0.88f));
            AddHit("SPRINT", Circle(right - r * 2.5f, bottom - r * 2.5f, r * 0.8f));
            AddHit("CROUCH", Circle(right - r * 4.3f, bottom - r * 0.6f, r * 0.76f));
            AddHit("RELOAD", Circle(right - r * 1.4f, bottom - r * 4.5f, r * 0.76f));
            AddHit("USE", Circle(right - r * 3.7f, bottom - r * 3.1f, r * 0.76f));
            AddHit("LIGHT", Circle(right - r * 5.4f, bottom - r * 2.5f, r * 0.7f));
        }

        if (_panelOpen)
        {
            float panelWidth = Mathf.Min(Screen.width * 0.86f, unit * 1.15f);
            float panelHeight = unit * 0.82f;
            Rect panel = new Rect((Screen.width - panelWidth) * 0.5f,
                (Screen.height - panelHeight) * 0.5f, panelWidth, panelHeight);

            float row = panelHeight / 9f;
            float buttonWidth = panelWidth * 0.26f;
            float buttonHeight = row * 0.62f;
            float leftX = panel.x + panelWidth * 0.52f;
            float y = panel.y + row * 0.75f;

            AddHit("SENS-", new Rect(leftX, y, buttonWidth * 0.42f, buttonHeight));
            AddHit("SENS+", new Rect(leftX + buttonWidth * 0.46f, y, buttonWidth * 0.42f, buttonHeight));
            y += row;
            AddHit("STICK-", new Rect(leftX, y, buttonWidth * 0.42f, buttonHeight));
            AddHit("STICK+", new Rect(leftX + buttonWidth * 0.46f, y, buttonWidth * 0.42f, buttonHeight));
            y += row;
            AddHit("INVERT", new Rect(leftX, y, buttonWidth * 0.9f, buttonHeight));
            y += row;
            AddHit("QLOW", new Rect(leftX - buttonWidth * 0.15f, y, buttonWidth * 0.36f, buttonHeight));
            AddHit("QMED", new Rect(leftX + buttonWidth * 0.25f, y, buttonWidth * 0.36f, buttonHeight));
            AddHit("QHIGH", new Rect(leftX + buttonWidth * 0.65f, y, buttonWidth * 0.36f, buttonHeight));
            y += row;
            AddHit("HIDE", new Rect(leftX, y, buttonWidth * 0.9f, buttonHeight));
            y += row * 1.1f;
            AddHit("CLOSE", new Rect(leftX, y, buttonWidth * 0.9f, buttonHeight));
        }

        _layoutReady = true;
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

    private Rect PanelRect()
    {
        float unit = Mathf.Min(Screen.width, Screen.height);
        float panelWidth = Mathf.Min(Screen.width * 0.86f, unit * 1.15f);
        float panelHeight = unit * 0.82f;
        return new Rect((Screen.width - panelWidth) * 0.5f, (Screen.height - panelHeight) * 0.5f,
            panelWidth, panelHeight);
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
            return;
        }

        float stickRadius = Mathf.Min(Screen.width, Screen.height) * 0.11f * Mathf.Clamp(_stickScale, 0.7f, 1.5f);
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

            Vector2 position = touch.position.ReadValue();
            Vector2 gui = new Vector2(position.x, Screen.height - position.y);

            if (!_roles.TryGetValue(id, out Role role))
            {
                role = DecideRole(id, gui);
                _roles[id] = role;
            }

            switch (role)
            {
                case Role.Move:
                    UpdateStick(id, gui, stickRadius);
                    stickPressed = true;
                    break;

                case Role.Look:
                    AddLook(id, gui);
                    break;

                case Role.None:
                    if (_buttonTouch.TryGetValue(id, out string label) && IsGameplay(label))
                    {
                        ApplyLabel(label);   // holds: re-applied every frame
                    }

                    break;
            }

            _lastPosition[id] = gui;
        }

        // Release everything whose finger is gone.
        _released.Clear();
        foreach (KeyValuePair<int, Role> entry in _roles)
        {
            if (!_alive.Contains(entry.Key))
            {
                _released.Add(entry.Key);
            }
        }

        for (int index = 0; index < _released.Count; index++)
        {
            int id = _released[index];
            _roles.Remove(id);
            _buttonTouch.Remove(id);
            _lastPosition.Remove(id);
            if (_moveTouch == id)
            {
                _moveTouch = -1;
            }
        }

        if (!stickPressed && _moveTouch >= 0)
        {
            // Finger lifted without a frame in between: clear the stick.
            _moveTouch = -1;
        }
    }

    private Role DecideRole(int id, Vector2 gui)
    {
        string label = HitAt(gui);
        if (label != null)
        {
            _buttonTouch[id] = label;
            if (!IsGameplay(label))
            {
                ApplyLabel(label);   // taps: exactly once, not once per frame
            }

            return Role.None;
        }

        if (_panelOpen)
        {
            // While the panel is up, ignoring it must not rotate the camera.
            return Role.None;
        }

        float unit = Mathf.Min(Screen.width, Screen.height);
        float stickRadius = unit * 0.11f * Mathf.Clamp(_stickScale, 0.7f, 1.5f);
        bool insideStickZone = (gui - _stickCentre).magnitude <= stickRadius * 1.9f;

        if (_moveTouch < 0 && (insideStickZone || (gui.x < Screen.width * 0.45f && gui.y > Screen.height * 0.45f)))
        {
            _moveTouch = id;
            _stickOrigin = gui;
            _stickCurrent = gui;
            return Role.Move;
        }

        return Role.Look;
    }

    private void UpdateStick(int id, Vector2 gui, float stickRadius)
    {
        if (id != _moveTouch)
        {
            _moveTouch = id;
            _stickOrigin = gui;
            _stickCurrent = gui;
            return;
        }

        Vector2 offset = gui - _stickOrigin;
        if (offset.magnitude > stickRadius)
        {
            offset = offset.normalized * stickRadius;
        }

        _stickCurrent = _stickOrigin + offset;

        Vector2 axis = offset / stickRadius;
        if (axis.magnitude < StickDeadzone)
        {
            return;
        }

        if (axis.x <= -StickDeadzone)
        {
            _held.Add(Key.A);
            _held.Add(Key.LeftArrow);
        }
        else if (axis.x >= StickDeadzone)
        {
            _held.Add(Key.D);
            _held.Add(Key.RightArrow);
        }

        // GUI space: negative y is up.
        if (axis.y <= -StickDeadzone)
        {
            _held.Add(Key.W);
            _held.Add(Key.UpArrow);
        }
        else if (axis.y >= StickDeadzone)
        {
            _held.Add(Key.S);
            _held.Add(Key.DownArrow);
        }
    }

    private void AddLook(int id, Vector2 gui)
    {
        if (!_lastPosition.TryGetValue(id, out Vector2 previous))
        {
            return;
        }

        Vector2 step = gui - previous;
        if (step.sqrMagnitude < LookDeadzone * LookDeadzone)
        {
            return;
        }

        if (step.magnitude > MaxLookStep)
        {
            step = step.normalized * MaxLookStep;
        }

        if (_invertY)
        {
            step.y = -step.y;
        }

        _lookDelta += step * _sens;
    }

    private void ApplyLabel(string label)
    {
        switch (label)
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
            case "GEAR":
                _panelOpen = !_panelOpen;
                break;
            case "CLOSE":
                _panelOpen = false;
                break;
            case "SENS-":
                _sens = Mathf.Clamp(_sens - 0.1f, 0.2f, 3f);
                PlayerPrefs.SetFloat(PrefSens, _sens);
                break;
            case "SENS+":
                _sens = Mathf.Clamp(_sens + 0.1f, 0.2f, 3f);
                PlayerPrefs.SetFloat(PrefSens, _sens);
                break;
            case "STICK-":
                _stickScale = Mathf.Clamp(_stickScale - 0.1f, 0.7f, 1.5f);
                PlayerPrefs.SetFloat(PrefStick, _stickScale);
                break;
            case "STICK+":
                _stickScale = Mathf.Clamp(_stickScale + 0.1f, 0.7f, 1.5f);
                PlayerPrefs.SetFloat(PrefStick, _stickScale);
                break;
            case "INVERT":
                _invertY = !_invertY;
                PlayerPrefs.SetInt(PrefInvert, _invertY ? 1 : 0);
                break;
            case "HIDE":
                _hidden = !_hidden;
                PlayerPrefs.SetInt(PrefHidden, _hidden ? 1 : 0);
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
        }
    }

    // ------------------------------------------------------------------------- injection
    private void PushMouse()
    {
        // Mouse.delta is a MouseState field filled by the native backend; a synthesised mouse
        // has to set it explicitly or the game reads zero and the camera never turns.
        MouseState state = new MouseState
        {
            position = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f),
            delta = _lookDelta,
            scroll = new Vector2(0f, _wheel),
        };

        state = state.WithButton(MouseButton.Left, _fire);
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
        QualitySettings.antiAliasing = 0;
        QualitySettings.realtimeReflectionProbes = false;
        QualitySettings.softParticles = false;
        QualitySettings.billboardsFaceCameraPosition = true;
        QualitySettings.lodBias = 1f;
        QualitySettings.maximumLODLevel = 0;

        switch (_preset)
        {
            case 0: // Low: 70% render scale, no shadows, half-resolution textures.
                QualitySettings.shadows = ShadowQuality.Disable;
                QualitySettings.shadowDistance = 0f;
                QualitySettings.globalTextureMipmapLimit = 1;
                Screen.SetResolution(Mathf.RoundToInt(Screen.width * 0.7f), Mathf.RoundToInt(Screen.height * 0.7f), true);
                break;

            case 1: // Medium: 85% render scale, hard shadows, full textures.
                QualitySettings.shadows = ShadowQuality.HardOnly;
                QualitySettings.shadowDistance = 30f;
                QualitySettings.shadowResolution = ShadowResolution.Medium;
                QualitySettings.globalTextureMipmapLimit = 0;
                Screen.SetResolution(Mathf.RoundToInt(Screen.width * 0.85f), Mathf.RoundToInt(Screen.height * 0.85f), true);
                break;

            default: // High: native resolution, soft shadows.
                QualitySettings.shadows = ShadowQuality.All;
                QualitySettings.shadowDistance = 45f;
                QualitySettings.shadowResolution = ShadowResolution.High;
                QualitySettings.globalTextureMipmapLimit = 0;
                Screen.SetResolution(Screen.width, Screen.height, true);
                break;
        }
    }

    // -------------------------------------------------------------------------- drawing
    private void OnGUI()
    {
        if (!_layoutReady || _dormant)
        {
            return;
        }

        GUI.depth = -1000;
        Texture2D white = Texture2D.whiteTexture;
        int fontSize = Mathf.Max(10, Mathf.RoundToInt(_buttonRadius * 0.5f));
        GUIStyle style = new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleCenter,
            fontSize = fontSize,
            normal = { textColor = Color.white },
        };

        // stick
        if (!_hidden)
        {
            float stickRadius = Mathf.Min(Screen.width, Screen.height) * 0.11f * Mathf.Clamp(_stickScale, 0.7f, 1.5f);
            GUI.color = new Color(1f, 1f, 1f, 0.10f);
            GUI.DrawTexture(Circle(_stickCentre.x, _stickCentre.y, stickRadius), white);
            GUI.color = new Color(1f, 1f, 1f, 0.22f);
            Vector2 knob = _moveTouch >= 0 ? _stickCurrent : _stickCentre;
            GUI.DrawTexture(Circle(knob.x, knob.y, stickRadius * 0.4f), white);
        }

        for (int index = 0; index < _hits.Count; index++)
        {
            Hit hit = _hits[index];
            if (hit.Label == "GEAR" && !_panelOpen && _hidden)
            {
                // always available
            }

            bool held = IsHeld(hit.Label);
            GUI.color = held ? new Color(1f, 0.85f, 0.2f, 0.5f) : new Color(1f, 1f, 1f, 0.16f);
            GUI.DrawTexture(hit.Area, white);
            GUI.color = Color.white;
            GUI.Label(hit.Area, ShortLabel(hit.Label), style);
        }

        GUI.color = new Color(1f, 1f, 1f, 0.55f);
        GUI.Label(new Rect(Screen.width * 0.5f - 90f, 6f, 180f, 40f), _fps + " fps", style);

        if (_panelOpen)
        {
            DrawPanelBody(style);
        }

        GUI.color = Color.white;
    }

    private void DrawPanelBody(GUIStyle style)
    {
        Rect panel = PanelRect();
        GUI.color = new Color(0f, 0f, 0f, 0.72f);
        GUI.DrawTexture(panel, Texture2D.whiteTexture);
        GUI.color = Color.white;

        float row = panel.height / 9f;
        float y = panel.y + row * 0.55f;
        string[] names =
        {
            "LOOK SENS  x" + _sens.ToString("0.0"),
            "STICK SIZE x" + _stickScale.ToString("0.0"),
            "INVERT Y   " + (_invertY ? "ON" : "OFF"),
            "GRAPHICS   " + (_preset == 0 ? "LOW" : _preset == 1 ? "MEDIUM" : "HIGH"),
            "CONTROLS   " + (_hidden ? "HIDDEN" : "SHOWN"),
            _fps + " fps / " + Screen.width + "x" + Screen.height,
        };

        for (int index = 0; index < names.Length; index++)
        {
            GUI.Label(new Rect(panel.x + panel.width * 0.06f, y, panel.width * 0.42f, row * 0.62f), names[index], style);
            y += row;
        }
    }

    private static string ShortLabel(string label)
    {
        switch (label)
        {
            case "SENS-":
                return "-";
            case "SENS+":
            case "STICK+":
                return "+";
            case "STICK-":
                return "-";
            case "INVERT":
                return "INV";
            case "QLOW":
                return "LOW";
            case "QMED":
                return "MED";
            case "QHIGH":
                return "HIGH";
            case "HIDE":
                return "HIDE";
            case "CLOSE":
                return "CLOSE";
            case "GEAR":
                return "*";
            default:
                return label;
        }
    }

    private static bool IsGameplay(string label)
    {
        switch (label)
        {
            case "FIRE":
            case "AIM":
            case "JUMP":
            case "SPRINT":
            case "CROUCH":
            case "RELOAD":
            case "USE":
            case "LIGHT":
                return true;
            default:
                return false;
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
