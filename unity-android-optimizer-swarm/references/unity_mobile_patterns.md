# Unity Mobile Optimization Patterns & Drop-in Helpers

Reference sheet for Bots 1–5. Copy the helpers that apply; remove what you don't use.

---

## 1. `ObjectPool<T>` — stop `Instantiate`/`Destroy` churn (Bot 1 / Bot 2)

```csharp
using System;
using System.Collections.Generic;
using UnityEngine;

public class ObjectPool<T> where T : Component
{
    private readonly T _prefab;
    private readonly Transform _root;
    private readonly Stack<T> _free = new Stack<T>();
    private readonly List<T> _active = new List<T>();

    public ObjectPool(T prefab, Transform root, int prewarm = 0)
    {
        _prefab = prefab; _root = root;
        for (int i = 0; i < prewarm; i++) Release(Create());
    }

    private T Create()
    {
        var go = UnityEngine.Object.Instantiate(_prefab, _root);
        go.gameObject.SetActive(false);
        return go;
    }

    public T Get()
    {
        T item = _free.Count > 0 ? _free.Pop() : Create();
        item.gameObject.SetActive(true);
        _active.Add(item);
        return item;
    }

    public void Release(T item)
    {
        if (item == null) return;
        _active.Remove(item);
        item.gameObject.SetActive(false);
        _free.Push(item);
    }

    public IReadOnlyList<T> Active => _active;       // iterate active only
    public void ReleaseAll() { for (int i = _active.Count - 1; i >= 0; i--) Release(_active[i]); }
}
```

Usage in a hot loop / bullet-hell fire-rate:
```csharp
private ObjectPool<Bullet> _bullets;
void Awake() => _bullets = new ObjectPool<Bullet>(bulletPrefab, transform, 128);
void Fire()  => _bullets.Get().Launch(transform.forward);   // pooled, zero GC
```

---

## 2. `YieldCache` — never `new WaitForSeconds` again (Bot 2)

```csharp
using System.Collections;
using UnityEngine;

public static class YieldCache
{
    private static readonly Dictionary<float, WaitForSeconds> _wfs = new();
    public static WaitForSeconds WaitForSeconds(float seconds)
    {
        if (!_wfs.TryGetValue(seconds, out var w)) _wfs[seconds] = w = new WaitForSeconds(seconds);
        return w;
    }
    public static readonly WaitForEndOfFrame EndOfFrame = new();
    public static readonly WaitForFixedUpdate FixedUpdate = new();
}
// usage: yield return YieldCache.WaitForSeconds(0.25f);
```

Also prefer **NonAlloc** physics everywhere:
```csharp
private readonly Collider[] _hits = new Collider[16];
int n = Physics.OverlapSphereNonAlloc(transform.position, radius, _hits);
for (int i = 0; i < n; i++) { /* process _hits[i] */ }
```

---

## 3. `CachedMonoBehaviour` — banish repeated `GetComponent` (Bot 1)

```csharp
using UnityEngine;

public abstract class CachedMonoBehaviour : MonoBehaviour
{
    private Transform _t;
    public new Transform transform => _t ??= base.transform;
    private Camera _cam;
    protected Camera MainCamera => _cam ??= Camera.main;

    // helper to cache any component once
    private readonly System.Collections.Generic.Dictionary<System.Type, object> _cache = new();
    protected T Cache<T>() where T : class
    {
        var t = typeof(T);
        if (!_cache.TryGetValue(t, out var c) || c == null)
            _cache[t] = c = GetComponent<T>() as object;
        return c as T;
    }
}
```

---

## 4. `MobileBootstrap.cs` — frame pacing + thermal stability (Bot 5)

```csharp
using UnityEngine;

public class MobileBootstrap : MonoBehaviour
{
    [SerializeField] private int targetFps = 60;
    private void Awake()
    {
        Application.targetFrameRate = targetFps;          // 60 or 120 on capable devices
        Screen.sleepTimeout = SleepTimeout.NeverSleep;
        QualitySettings.vSyncCount = 0;                   // let targetFrameRate drive
        QualitySettings.realtimeGICallback += () => { };  // no-op keep-alive guard
        DontDestroyOnLoad(gameObject);
    }
}
```

Frame pacing tips:
- 30 / 60 / 120 only when the device sustains it; drop to 30 if thermals throttle.
- Use `UnityEngine.Device.Application.isMobile` to branch quality only on device.

---

## 5. `OnDestroy` event hygiene (Bot 2 / Bot 5)

```csharp
void OnEnable()  => SomeManager.OnTick += HandleTick;
void OnDisable() => SomeManager.OnTick -= HandleTick;   // symmetric, no leak
```

---

## 6. UI Canvas hygiene (Bot 3)

- **Split canvases**: one static HUD canvas (never changes), one dynamic canvas for
  per-frame elements. Rebuilding the dynamic canvas will not dirty the static one.
- Disable **Raycast Target** on every non-interactive Image/Text (cuts raycast cost).
- Use `TextMeshPro` and avoid `GetComponent<Canvas>().ForceUpdateCanvases()` in code.
- Shared materials + SRP Batcher / GPU Instancing for batched draws.

---

## 7. ProjectSettings / Quality presets (Bot 3 / Bot 4)

URP asset (`UniversalRenderPipelineAsset`):
- `m_SRPBatcher: 1`
- `m_UseDynamicBatching: 0` (rely on SRP Batcher), `m_MixedLightingSupported: 0` on mobile
- Shadow distance `120` (not `300+`); cascades `2`; shadowmap `1024`.
- Disable `Additional Lights` beyond `1 Per-Object` for mid/low tier.

`TimeManager.asset`:
- `m_FixedTimestep: 0.02` (50 Hz) — tune down for weak devices.

`PhysicsManager.asset`:
- Disable impossible layer pairs in the Layer Collision Matrix to cut broadphase work.

---

## 8. Main-thread offload (Bot 4)

- Move pathfinding / heavy AI math to `Unity.Jobs` / `IJob`, or `UniTask` async.
- Throttle `NavMeshAgent` path requests; cache paths and re-plan on a timer.
- Keep `Rigidbody.interpolation` only where visual smoothing matters; let bodies sleep.
