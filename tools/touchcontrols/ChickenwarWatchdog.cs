// CHICKENWAR stuck-map watchdog.
//
// WHY THIS EXISTS
// ---------------
// Three of the five maps never finish loading: the deployment screen stays on
// "Preparing routes...". That string is not in the extracted project, so the answer has to
// come from the running game, and the decisive question is narrow:
//
//   * is the main thread still running frames (the game is looping or waiting), or
//   * has the main thread stopped (a hard freeze)?
//
// ChickenwarDiagnostics can answer it only from Update(), which makes a stopped `perf:` line
// ambiguous: either no main thread, or that component stopped running. It also only probes
// after a three-finger tap, and a frozen main thread cannot be tapped.
//
// So this file keeps the two facts apart with no help from the phone:
//
//   * Update() publishes frame count / realtime / timeScale / scene / fps into volatile
//     fields;
//   * a BACKGROUND thread writes chickenwar-heartbeat.txt every 2 s from those fields only.
//     It calls no Unity API, because those are main-thread only; it keeps writing when
//     Update() cannot, which is exactly the freeze case;
//   * repeated identical frame numbers while the wall clock advances produce
//     "VERDICT: hard freeze"; advancing frames in an unchanged scene produce
//     "VERDICT: main thread alive", which is the looping/waiting case;
//   * after 25 s in one scene it scans the object graph on its own and writes what the
//     deployment screen is made of, at most four times, so a stall is documented even if
//     nobody is holding the phone.
//
// Runtime only: no asset, .meta or scene file is modified. That matters, because every
// content pass is what caused the "Preparing routes..." deploy stall; this cannot.
//
// Everything is wrapped so a diagnostic failure can never take the game down.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public class ChickenwarWatchdog : MonoBehaviour
{
    private static bool _booted;

    // Read by the heartbeat thread. Unity values are only ever written here, on the main
    // thread; the thread reads these copies and nothing else.
    private volatile int _frame;
    private volatile int _milliseconds;
    private volatile float _timeScale = 1f;
    private volatile int _fps;
    private volatile string _scene = string.Empty;
    private volatile bool _stop;

    private string _path;
    private System.Threading.Thread _thread;
    private float _sceneSince;
    private float _fpsAt;
    private int _fpsFrames;
    private int _probes;
    private float _probeAt;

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
            GameObject host = new GameObject("ChickenwarWatchdog");
            Object.DontDestroyOnLoad(host);
            host.AddComponent<ChickenwarWatchdog>();
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("CHICKENWAR watchdog could not start: " + exception.Message);
        }
    }

    private void Awake()
    {
        try
        {
            _path = System.IO.Path.Combine(Application.persistentDataPath, "chickenwar-heartbeat.txt");
            _scene = SceneManager.GetActiveScene().name;
            _sceneSince = Time.unscaledTime;

            try
            {
                System.IO.File.WriteAllText(_path,
                    "CHICKENWAR heartbeat, one line per 2 s.\n"
                    + "frame advancing + scene unchanged = the game is looping/waiting.\n"
                    + "frame frozen + wall clock advancing = the main thread is blocked.\n");
            }
            catch
            {
                // the append below reports the same problem if the folder is unwritable
            }

            _thread = new System.Threading.Thread(Beat);
            _thread.IsBackground = true;
            _thread.Name = "chickenwar-heartbeat";
            _thread.Start();
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("CHICKENWAR watchdog disabled: " + exception.Message);
        }
    }

    private void OnDestroy()
    {
        _stop = true;
    }

    private void Update()
    {
        try
        {
            _frame = Time.frameCount;
            _milliseconds = Mathf.RoundToInt(Time.realtimeSinceStartup * 1000f);
            _timeScale = Time.timeScale;

            _fpsFrames++;
            if (Time.unscaledTime >= _fpsAt)
            {
                _fps = Mathf.RoundToInt(_fpsFrames / Mathf.Max(0.001f, Time.unscaledTime - _fpsAt + 1f));
                _fpsFrames = 0;
                _fpsAt = Time.unscaledTime;
            }

            string active = SceneManager.GetActiveScene().name;
            if (active != _scene)
            {
                _scene = active;
                _sceneSince = Time.unscaledTime;
                _probes = 0;
                Note("SCENE -> " + active);
            }

            // The deployment screen is the thing that never finishes, so a scene that has been
            // up for a while is exactly where a probe is worth its cost. Capped, because
            // FindObjectsOfTypeAll on a populated map is not free.
            if (_probes < 4 && Time.unscaledTime - _sceneSince > 25f && Time.unscaledTime >= _probeAt)
            {
                _probes++;
                _probeAt = Time.unscaledTime + 15f;
                Probe(Time.unscaledTime - _sceneSince);
            }
        }
        catch
        {
            // a diagnostic may never take the game down
        }
    }

    // OFF the main thread. No Unity API here at all: every value printed was copied into a
    // field by Update(). This is the only thing still running when the main thread is blocked,
    // which is why it is the file that answers the question.
    private void Beat()
    {
        int lastFrame = int.MinValue;
        int frozen = 0;
        int alive = 0;
        int written = 0;
        while (!_stop)
        {
            try
            {
                int frame = _frame;
                frozen = frame == lastFrame ? frozen + 1 : 0;
                lastFrame = frame;
                alive = frozen == 0 ? alive + 1 : 0;

                string line = System.DateTime.UtcNow.ToString("HH:mm:ss.fff")
                    + " frame=" + frame
                    + " rt=" + (_milliseconds / 1000f).ToString("0.0")
                    + " fps=" + _fps
                    + " timeScale=" + _timeScale.ToString("0.00")
                    + " scene=" + _scene;

                if (frozen == 3)
                {
                    line += "  VERDICT: hard freeze - no frame for " + (frozen * 2) + "s";
                }
                else if (alive > 0 && alive % 15 == 0)
                {
                    line += "  VERDICT: main thread alive in " + _scene + " for " + (alive * 2) + "s";
                }

                // Keep the file bounded: it is read by a person, not a parser, and a stuck
                // session can run for a long time.
                if (written > 400000)
                {
                    System.IO.File.WriteAllText(_path, "CHICKENWAR heartbeat (continued)\n");
                    written = 0;
                }

                System.IO.File.AppendAllText(_path, line + "\n");
                written += line.Length + 1;
            }
            catch
            {
                // a diagnostic may never take the game down
            }

            System.Threading.Thread.Sleep(2000);
        }
    }

    private void Note(string line)
    {
        try
        {
            System.IO.File.AppendAllText(_path,
                System.DateTime.UtcNow.ToString("HH:mm:ss.fff") + " " + line + "\n");
        }
        catch
        {
        }
    }

    // What the screen is actually made of, written at the moment it is stuck. This is the
    // inventory three pipeline searches could not produce: there is no UGUI Button or stall
    // label where the export says there should be, so it is taken at runtime.
    private void Probe(float age)
    {
        System.Text.StringBuilder text = new System.Text.StringBuilder();
        text.AppendLine("PROBE scene=" + _scene + " sceneAge=" + age.ToString("0") + "s fps=" + _fps
                        + " timeScale=" + Time.timeScale.ToString("0.00")
                        + " target=" + Application.targetFrameRate
                        + " loadedScenes=" + SceneManager.sceneCount);

        try
        {
            UnityEngine.UI.Button[] buttons = Resources.FindObjectsOfTypeAll<UnityEngine.UI.Button>();
            int active = 0;
            int disabled = 0;
            for (int index = 0; index < buttons.Length; index++)
            {
                UnityEngine.UI.Button button = buttons[index];
                if (button == null || !button.isActiveAndEnabled)
                {
                    continue;
                }

                active++;
                if (!button.interactable)
                {
                    disabled++;
                    if (disabled <= 8)
                    {
                        text.AppendLine("  disabled button: " + Describe(button.gameObject));
                    }
                }
            }

            text.AppendLine("  buttons active=" + active + " disabled=" + disabled);
        }
        catch (System.Exception exception)
        {
            text.AppendLine("  button scan failed: " + exception.GetType().Name);
        }

        try
        {
            UnityEngine.UI.Text[] labels = Resources.FindObjectsOfTypeAll<UnityEngine.UI.Text>();
            int shown = 0;
            int stall = 0;
            for (int index = 0; index < labels.Length; index++)
            {
                UnityEngine.UI.Text label = labels[index];
                if (label == null || !label.isActiveAndEnabled || string.IsNullOrEmpty(label.text)
                    || label.text.Length > 64)
                {
                    continue;
                }

                shown++;
                string lowered = label.text.ToLowerInvariant();
                if (!lowered.Contains("repar") && !lowered.Contains("oute") && !lowered.Contains("deploy"))
                {
                    continue;
                }

                stall++;
                if (stall <= 6)
                {
                    text.AppendLine("  label '" + label.text + "' on " + Path(label.transform));
                }
            }

            text.AppendLine("  labels active=" + shown + " stall-like=" + stall);
        }
        catch (System.Exception exception)
        {
            text.AppendLine("  label scan failed: " + exception.GetType().Name);
        }

        try
        {
            MonoBehaviour[] behaviours = Resources.FindObjectsOfTypeAll<MonoBehaviour>();
            int hits = 0;
            for (int index = 0; index < behaviours.Length && hits < 10; index++)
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

                hits++;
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

                    object value;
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

                text.AppendLine("  " + line);
            }

            text.AppendLine("  behaviours scanned=" + behaviours.Length + " deploy-like=" + hits);
        }
        catch (System.Exception exception)
        {
            text.AppendLine("  behaviour scan failed: " + exception.GetType().Name);
        }

        Note(text.ToString());
    }

    private static string Describe(GameObject owner)
    {
        try
        {
            UnityEngine.UI.Text label = owner.GetComponentInChildren<UnityEngine.UI.Text>();
            if (label != null && !string.IsNullOrEmpty(label.text))
            {
                return "'" + label.text + "' on " + Path(owner.transform);
            }
        }
        catch
        {
        }

        return owner.name;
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
}
