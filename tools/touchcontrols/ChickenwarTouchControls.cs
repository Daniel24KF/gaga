// CHICKENWAR touch controls (M3) - on-screen overlay for a Windows-first game.
//
// WHY THIS IS NEEDED
// -----------------
// The game's own input class (BCKeyInput) reads Unity's *new* Input System directly:
//
//     Keyboard.current            -> every movement / action key, via a KeyCode -> Key table
//     Mouse.current.delta         -> look (multiplied by 0.075 inside the game)
//     Mouse.current.scroll        -> wheel
//
// and every one of those properties returns null when no such device exists - which is
// exactly the situation on an Android phone. That is why the APK installs, launches and
// renders, but nothing responds: the game is polling devices that are not there.
//
// WHAT THIS DOES
// --------------
// At startup it creates a virtual Keyboard and a virtual Mouse (only if the real ones are
// missing) and then drives them from the touchscreen:
//
//     left thumb area  -> analog stick -> W/A/S/D   (movement)
//     rest of screen   -> drag         -> mouse delta (look)
//     bottom-right     -> buttons      -> fire/aim/jump/sprint/crouch/reload/use/light/menu
//
// Input is fed back through InputSystem.QueueStateEvent / the mouse position, so the game
// sees ordinary device events and no game assembly has to be patched. Legacy Input is
// never touched, so it works even when "Active Input Handling" is set to the new Input
// System only.
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

public class ChickenwarTouchControls : MonoBehaviour
{
    private const float StickRadiusFraction = 0.11f;   // of the smaller screen dimension
    private const float StickDeadzone = 0.22f;
    private const float LookSensitivity = 0.9f;
    private const float ButtonRadiusFraction = 0.065f;
    private const float WheelStep = 0.1f;

    private static ChickenwarTouchControls _instance;

    private Keyboard _keyboard;
    private Mouse _mouse;

    private readonly HashSet<Key> _held = new HashSet<Key>();
    private readonly Dictionary<int, Vector2> _touchLastPosition = new Dictionary<int, Vector2>();
    private readonly Dictionary<int, string> _touchButton = new Dictionary<int, string>();

    private Vector2 _virtualMouse;
    private Vector2 _lookDelta;
    private float _wheel;
    private bool _fire;
    private bool _aim;

    private int _moveTouchId = -1;
    private Vector2 _moveOrigin;
    private Vector2 _moveCurrent;
    private bool _moveActive;

    private float _buttonRadius;
    private Vector2 _stickCentre;
    private readonly List<Rect> _buttonAreas = new List<Rect>();
    private readonly List<string> _buttonLabels = new List<string>();
    private bool _layoutReady;
    private bool _disabled;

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
        Debug.Log("CHICKENWAR touch controls: overlay booted");
    }

    private void Awake()
    {
        _instance = this;
        Application.targetFrameRate = 60;
        _virtualMouse = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
    }

    private void Update()
    {
        if (_disabled)
        {
            return;
        }

        try
        {
            PumpDevices();
        }
        catch (System.Exception exception)
        {
            _disabled = true;
            Debug.LogError("CHICKENWAR touch controls disabled: " + exception);
        }
    }

    private void PumpDevices()
    {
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

        Layout();
        ReadTouches();
        PushMouse();
        PushKeyboard();
    }

    // ------------------------------------------------------------------ layout (GUI space)
    // GUI space has the origin at the top-left with y growing downwards; touch positions are
    // converted into it so drawing and hit testing share one coordinate system.
    private void Layout()
    {
        float unit = Mathf.Min(Screen.width, Screen.height);
        _buttonRadius = unit * ButtonRadiusFraction;
        _stickCentre = new Vector2(unit * 0.22f, Screen.height - unit * 0.26f);

        float r = _buttonRadius;
        float right = Screen.width - r * 1.4f;
        float bottom = Screen.height - r * 1.4f;

        _buttonAreas.Clear();
        _buttonLabels.Clear();

        AddButton("FIRE", right, bottom, r * 1.15f);
        AddButton("AIM", right - r * 2.5f, bottom - r * 0.4f, r * 0.9f);
        AddButton("JUMP", right - r * 0.2f, bottom - r * 2.6f, r * 0.85f);
        AddButton("SPRINT", right - r * 2.4f, bottom - r * 2.4f, r * 0.75f);
        AddButton("CROUCH", right - r * 4.1f, bottom - r * 0.6f, r * 0.7f);
        AddButton("RELOAD", right - r * 1.3f, bottom - r * 4.3f, r * 0.7f);
        AddButton("USE", right - r * 3.6f, bottom - r * 3.0f, r * 0.7f);
        AddButton("LIGHT", right - r * 5.2f, bottom - r * 2.4f, r * 0.65f);
        AddButton("MENU", Screen.width - r * 1.1f, r * 1.1f, r * 0.6f);
        _layoutReady = true;
    }

    private void AddButton(string label, float centreX, float centreY, float radius)
    {
        _buttonAreas.Add(new Rect(centreX - radius, centreY - radius, radius * 2f, radius * 2f));
        _buttonLabels.Add(label);
    }

    // ------------------------------------------------------------------ touch handling
    private void ReadTouches()
    {
        _fire = false;
        _aim = false;
        _held.Remove(Key.W);
        _held.Remove(Key.A);
        _held.Remove(Key.S);
        _held.Remove(Key.D);
        _held.Remove(Key.UpArrow);
        _held.Remove(Key.DownArrow);
        _held.Remove(Key.LeftArrow);
        _held.Remove(Key.RightArrow);

        Touchscreen touchscreen = Touchscreen.current;
        if (touchscreen == null)
        {
            _touchLastPosition.Clear();
            _touchButton.Clear();
            _moveTouchId = -1;
            _moveActive = false;
            return;
        }

        HashSet<int> seen = new HashSet<int>();
        float stickRadius = Mathf.Min(Screen.width, Screen.height) * StickRadiusFraction;

        for (int index = 0; index < touchscreen.touches.Count; index++)
        {
            var touch = touchscreen.touches[index];
            if (!touch.press.isPressed)
            {
                continue;
            }

            int id = touch.touchId.ReadValue();
            seen.Add(id);

            Vector2 position = touch.position.ReadValue();
            Vector2 gui = new Vector2(position.x, Screen.height - position.y);

            if (_touchButton.TryGetValue(id, out string label))
            {
                ApplyButton(label);
            }
            else if (_moveTouchId == id)
            {
                Vector2 offset = gui - _moveOrigin;
                if (offset.magnitude > stickRadius)
                {
                    offset = offset.normalized * stickRadius;
                }

                _moveCurrent = _moveOrigin + offset;
                ApplyStick(offset / stickRadius);
            }
            else
            {
                string pressed = ButtonAt(gui);
                if (pressed != null)
                {
                    _touchButton[id] = pressed;
                    ApplyButton(pressed);
                }
                else if (_moveTouchId < 0 && gui.x < Screen.width * 0.5f && gui.y > Screen.height * 0.4f)
                {
                    _moveTouchId = id;
                    _moveActive = true;
                    _moveOrigin = gui;
                    _moveCurrent = gui;
                }
                else if (_touchLastPosition.TryGetValue(id, out Vector2 previous))
                {
                    _lookDelta += (gui - previous) * LookSensitivity;
                }
            }

            _touchLastPosition[id] = gui;
        }

        // Forget fingers that have been lifted.
        List<int> stale = new List<int>();
        foreach (KeyValuePair<int, Vector2> entry in _touchLastPosition)
        {
            if (!seen.Contains(entry.Key))
            {
                stale.Add(entry.Key);
            }
        }

        foreach (int id in stale)
        {
            _touchLastPosition.Remove(id);
            _touchButton.Remove(id);
            if (_moveTouchId == id)
            {
                _moveTouchId = -1;
                _moveActive = false;
            }
        }
    }

    private string ButtonAt(Vector2 gui)
    {
        if (!_layoutReady)
        {
            return null;
        }

        for (int index = 0; index < _buttonAreas.Count; index++)
        {
            if (_buttonAreas[index].Contains(gui))
            {
                return _buttonLabels[index];
            }
        }

        return null;
    }

    private void ApplyButton(string label)
    {
        switch (label)
        {
            case "FIRE":
                _fire = true;
                _held.Add(Key.Space);   // some builds also accept the jump/space binding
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
            case "MENU":
                _held.Add(Key.Escape);
                break;
        }
    }

    private void ApplyStick(Vector2 axis)
    {
        if (axis.magnitude < StickDeadzone)
        {
            return;
        }

        if (axis.x < -StickDeadzone)
        {
            _held.Add(Key.A);
            _held.Add(Key.LeftArrow);
        }
        else if (axis.x > StickDeadzone)
        {
            _held.Add(Key.D);
            _held.Add(Key.RightArrow);
        }

        // GUI space: up is negative y.
        if (axis.y < -StickDeadzone)
        {
            _held.Add(Key.W);
            _held.Add(Key.UpArrow);
        }
        else if (axis.y > StickDeadzone)
        {
            _held.Add(Key.S);
            _held.Add(Key.DownArrow);
        }
    }

    // ------------------------------------------------------------------ device injection
    private void PushMouse()
    {
        _virtualMouse += _lookDelta;
        _lookDelta = Vector2.zero;

        _virtualMouse.x = Mathf.Clamp(_virtualMouse.x, 1f, Screen.width - 1f);
        _virtualMouse.y = Mathf.Clamp(_virtualMouse.y, 1f, Screen.height - 1f);

        // The Input System derives Mouse.delta from changes in position, which is exactly what
        // the game reads for look, so keeping a moving virtual position is all that is needed.
        MouseState state = new MouseState
        {
            position = _virtualMouse,
            scroll = new Vector2(0f, _wheel),
        };

        state = state.WithButton(MouseButton.Left, _fire);
        state = state.WithButton(MouseButton.Right, _aim);

        _wheel = 0f;
        InputSystem.QueueStateEvent(_mouse, state);
    }

    private void PushKeyboard()
    {
        Key[] keys = new Key[_held.Count];
        _held.CopyTo(keys);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(keys));
    }

    // ------------------------------------------------------------------ drawing
    private void OnGUI()
    {
        if (!_layoutReady)
        {
            return;
        }

        GUI.depth = -1000;
        Texture2D white = Texture2D.whiteTexture;
        float stickRadius = Mathf.Min(Screen.width, Screen.height) * StickRadiusFraction;

        GUI.color = new Color(1f, 1f, 1f, 0.12f);
        GUI.DrawTexture(new Rect(_stickCentre.x - stickRadius, _stickCentre.y - stickRadius,
            stickRadius * 2f, stickRadius * 2f), white);

        Vector2 knob = _moveActive ? _moveCurrent : _stickCentre;
        float knobRadius = stickRadius * 0.42f;
        GUI.color = new Color(1f, 1f, 1f, 0.28f);
        GUI.DrawTexture(new Rect(knob.x - knobRadius, knob.y - knobRadius, knobRadius * 2f, knobRadius * 2f), white);

        GUIStyle label = new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleCenter,
            fontSize = Mathf.RoundToInt(_buttonRadius * 0.55f),
            normal = { textColor = new Color(1f, 1f, 1f, 0.85f) },
        };

        for (int index = 0; index < _buttonAreas.Count; index++)
        {
            Rect area = _buttonAreas[index];
            bool pressed = IsButtonHeld(_buttonLabels[index]);
            GUI.color = pressed ? new Color(1f, 0.85f, 0.2f, 0.45f) : new Color(1f, 1f, 1f, 0.16f);
            GUI.DrawTexture(area, white);
            GUI.color = Color.white;
            GUI.Label(area, _buttonLabels[index], label);
        }

        GUI.color = new Color(1f, 1f, 1f, 0.5f);
        GUI.Label(new Rect(8f, 8f, Screen.width * 0.6f, 40f), "touch controls active", label);
        GUI.color = Color.white;
    }

    private bool IsButtonHeld(string label)
    {
        foreach (KeyValuePair<int, string> entry in _touchButton)
        {
            if (entry.Value == label)
            {
                return true;
            }
        }

        return false;
    }
}
