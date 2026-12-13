// Minimal functional stand-ins for the UnityEngine API used by Oxipital Live, to compile and run it outside Unity.
using System;
using System.Collections.Generic;
namespace UnityEngine
{
    public class Object {
        static int next = 1; int id = next++; public string name { get; set; } = ""; public HideFlags hideFlags { get; set; } internal bool destroyed;
        public int GetInstanceID() => id;
        public static bool operator ==(Object a, Object b) { bool an = a is null || a.destroyed, bn = b is null || b.destroyed; if (an || bn) return an && bn; return ReferenceEquals(a, b); }
        public static bool operator !=(Object a, Object b) => !(a == b);
        public override bool Equals(object o) => ReferenceEquals(this, o); public override int GetHashCode() => id;
        public static implicit operator bool(Object o) => o != null;
        public static T FindFirstObjectByType<T>(FindObjectsInactive inactive) where T : Object => null;
        public static void DontDestroyOnLoad(Object o) { }
        public static void Destroy(Object o) { o.destroyed = true; if (o is GameObject g) { g.transform.SetParent(null); foreach (var c in g.comps) c.destroyed = true; } }
    }
    [Flags] public enum HideFlags { None = 0, HideInHierarchy = 1, DontSave = 52 }
    public class Component : Object { public GameObject gameObject; public Transform transform => gameObject.transform; }
    public class Behaviour : Component { public bool enabled { get; set; } = true; }
    public class MonoBehaviour : Behaviour { }
    public class Transform : Component {
        internal Transform parent; internal List<Transform> children = new List<Transform>();
        public Vector3 localPosition { get; set; } public Vector3 localEulerAngles { get; set; } public Vector3 localScale { get; set; } = Vector3.one;
        public Vector3 position => localPosition; public Quaternion rotation => Quaternion.identity; public Vector3 lossyScale => localScale;
        public int childCount => children.Count; public Transform GetChild(int i) => children[i];
        public void SetParent(Transform p) { parent?.children.Remove(this); parent = p; p?.children.Add(this); }
    }
    public class GameObject : Object {
        internal List<Component> comps = new List<Component>(); public Transform transform;
        public GameObject(string n) { name = n; transform = new Transform { gameObject = this }; comps.Add(transform); }
        public T AddComponent<T>() where T : Component, new() { var c = new T { gameObject = this }; comps.Add(c); return c; }
        public Component AddComponent(Type t) { var c = (Component)Activator.CreateInstance(t); c.gameObject = this; comps.Add(c); return c; }
        public void GetComponents(List<Component> l) { l.Clear(); foreach (var c in comps) if (!c.destroyed) l.Add(c); }
        public void GetComponentsInChildren<T>(bool inactive, List<T> l) { l.Clear(); Walk(this, l); }
        static void Walk<T>(GameObject g, List<T> l) { foreach (var c in g.comps) if (c is T t && !c.destroyed) l.Add(t); foreach (var ch in g.transform.children) Walk(ch.gameObject, l); }
    }
    public class Camera : Behaviour { public static Camera main => null; public float fieldOfView; }
    public struct Vector2 { public float x, y; public Vector2(float x, float y) { this.x = x; this.y = y; } }
    public struct Vector3 { public float x, y, z; public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; } public static Vector3 zero => new Vector3(); public static Vector3 one => new Vector3(1,1,1); }
    public struct Vector4 { public float x, y, z, w; public Vector4(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; } }
    public struct Quaternion { public float x, y, z, w; public static Quaternion identity => new Quaternion { w = 1 }; }
    public struct Color { public float r, g, b, a; public Color(float r, float g, float b, float a = 1) { this.r = r; this.g = g; this.b = b; this.a = a; } public static Color white => new Color(1,1,1); }
    public enum GradientMode { Blend, Fixed }
    public struct GradientColorKey { public Color color; public float time; public GradientColorKey(Color c, float t) { color = c; time = t; } }
    public struct GradientAlphaKey { public float alpha, time; public GradientAlphaKey(float a, float t) { alpha = a; time = t; } }
    public class Gradient { public GradientMode mode; public GradientColorKey[] colorKeys = { new GradientColorKey(Color.white, 0) }; public GradientAlphaKey[] alphaKeys = { new GradientAlphaKey(1, 0) };
        public void SetKeys(GradientColorKey[] c, GradientAlphaKey[] a) { colorKeys = c; alphaKeys = a; } }
    public enum WrapMode { Once = 1, Loop = 2, PingPong = 4, Default = 0, ClampForever = 8 }
    public enum WeightedMode { None = 0, In = 1, Out = 2, Both = 3 }
    public struct Keyframe { public float time, value, inTangent, outTangent, inWeight, outWeight; public WeightedMode weightedMode; public Keyframe(float t, float v, float i, float o) { time = t; value = v; inTangent = i; outTangent = o; inWeight = outWeight = 1 / 3f; weightedMode = WeightedMode.None; } }
    public class AnimationCurve { public Keyframe[] keys; public WrapMode preWrapMode, postWrapMode; public AnimationCurve(params Keyframe[] k) { keys = k; } }
    public static class Mathf {
        public static int RoundToInt(float f) => (int)Math.Round(f, MidpointRounding.ToEven); public static float Round(float f) => (float)Math.Round(f);
        public static float Max(float a, float b) => Math.Max(a, b); public static float Min(float a, float b) => Math.Min(a, b); public static float Clamp01(float f) => Math.Clamp(f, 0, 1);
        public static int Max(int a, int b) => Math.Max(a, b); public static int Min(int a, int b) => Math.Min(a, b); public static int Clamp(int v, int a, int b) => Math.Clamp(v, a, b); public static float Clamp(float v, float a, float b) => Math.Clamp(v, a, b);
    }
    public static class Debug { public static void Log(object o) => Console.WriteLine("[Log] " + o); public static void LogWarning(object o) => Console.WriteLine("[Warn] " + o); public static void LogError(object o) => Console.WriteLine("[Error] " + o); }
    public static class Time { public static float time, deltaTime = 1/60f, unscaledTime; }
    public static class Application { public static string streamingAssetsPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "oxipital-live-test"); }
    public class PropertyAttribute : Attribute { }
    public class RangeAttribute : PropertyAttribute { public float min, max; public RangeAttribute(float a, float b) { min = a; max = b; } }
    public class TooltipAttribute : PropertyAttribute { public string tooltip; public TooltipAttribute(string t) { tooltip = t; } }
    public class HeaderAttribute : PropertyAttribute { public string header; public HeaderAttribute(string h) { header = h; } }
    public class SerializeField : Attribute { }
    public class HideInInspector : Attribute { }
    public class DisallowMultipleComponent : Attribute { }
    public class AddComponentMenu : Attribute { public AddComponentMenu(string m) { } }
    public enum FindObjectsInactive { Exclude, Include }
    public enum RuntimeInitializeLoadType { AfterSceneLoad, BeforeSceneLoad }
    public class RuntimeInitializeOnLoadMethodAttribute : Attribute { public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType t) { } }
    public class DefaultExecutionOrder : Attribute { public DefaultExecutionOrder(int o) { } }
}
namespace UnityEngine.SceneManagement
{
    public struct Scene { internal List<GameObject> roots; public bool isLoaded => true; public GameObject[] GetRootGameObjects() { var l = new List<GameObject>(); GetRootGameObjects(l); return l.ToArray(); }
        public void GetRootGameObjects(List<GameObject> l) { l.Clear(); foreach (var g in roots) if (!g.destroyed) l.Add(g); } }
    public static class SceneManager { public static List<GameObject> Roots = new List<GameObject>(); public static int sceneCount => 1; public static Scene GetSceneAt(int i) => new Scene { roots = Roots };
        public static event System.Action<Scene, LoadSceneMode> sceneLoaded; public static event System.Action<Scene> sceneUnloaded;
        public static void RaiseLoaded() { sceneLoaded?.Invoke(GetSceneAt(0), LoadSceneMode.Single); sceneUnloaded?.Invoke(GetSceneAt(0)); } }
    public enum LoadSceneMode { Single, Additive }
}
namespace OSCQuery { public class DoNotExpose : Attribute { } }
