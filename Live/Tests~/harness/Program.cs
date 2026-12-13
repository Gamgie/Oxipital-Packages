using System; using System.Collections.Generic; using System.Reflection; using System.Threading;
using UnityEngine; using UnityEngine.SceneManagement; using Oxipital.Live;

public class Dancer : MonoBehaviour { public float weight = 1, intensity = 0.5f, size = 1; }
namespace Oxipital {
    public class BalletNameAttribute : System.Attribute { }
    public class NdiSourceNameAttribute : System.Attribute { }
    public class WholeNumberAttribute : System.Attribute { }
    public class ChoicesAttribute : System.Attribute { public readonly string[] names; public ChoicesAttribute(params string[] names) { this.names = names; } }
    public static class DancerGroups { public static readonly List<FakeOrbGroup> All = new List<FakeOrbGroup>(); }
}
public class DancePattern : MonoBehaviour { public enum BlendMode { Add, Multiply, Replace } public BlendMode blendMode; [Range(0, 1)] public float weight = 1; [Range(0, 1)] public float speedWeight = 1; }
public class CircleDancePattern : DancePattern { }
public class LineDancePattern : DancePattern { [Range(0, 1)] public float oscilatingSize = 1; public Vector3 lineAxis = new Vector3(1, 0, 0); }
public class NoiseDancePattern : DancePattern { [Range(0, 20)] public float amplitude = 1; public int seed; }
public class FakeOrbGroup : MonoBehaviour {
    [Range(0, 16)] [Oxipital.WholeNumber] public float count = 3;
    public float countTransition = 0;
    [Header("Patterns")] [Range(0, 10)] public float patternSize = 1;
    [Header("Dancer")] [Range(0, 10)] public float dancerSize = 1; [Range(0, 1)] public float dancerIntensity = 1;
    public Vector3 dancerLookAt = new Vector3(0, 1, 0); [Range(0, 2)] [Oxipital.Choices("No LookAt", "LookAt Local", "LookAt World")] public float dancerLookAtMode = 0;
    [Header("Master")]
    [Oxipital.BalletName] public string targetMasterBallet = "None";
    public float masterBalletTransition = 2;
    public string GroupName => gameObject.name;
    public enum RenderType { UnlitOpaque, UnlitAdditive, LitCube, LitSphere, LitMesh }
    [Header("Emission")] [Range(0, 120)] public float life = 20;
    [Tooltip("tip")] public RenderType renderType = RenderType.UnlitAdditive;
    public bool infiniteLife;
    [Header("Appearance")] public Color color = Color.white;
    public Vector3 emitterScale = Vector3.one;
    public string textureName = "";
    public Gradient colorOverLife = new Gradient();
    public AnimationCurve sizeOverLife = new AnimationCurve(new Keyframe(0, 0, 0, 2), new Keyframe(0.5f, 1, 0, 0), new Keyframe(1, 0, -2, 0));
    public int maxInfiniteParticles = 100000;
    [Range(0, 1)] public float metallic; [Range(0, 1)] public float smoothness = 0.5f;
    public enum BoundsMode { Off, Wall, Soft, Wrap }
    [Header("Bounds")] public BoundsMode boundsMode; public Vector3 boundsSize = new Vector3(20, 20, 20);
    [global::OSCQuery.DoNotExpose] public float hidden;
    public float totalParticles; // moved by "Unity"
    public void ResetGroup() { life = 1; }
    [global::OSCQuery.DoNotExpose] public OrbManager owner;
    public void Remove() { var m = owner; m.items.Remove(gameObject); m.count = Mathf.Max(0, m.count - 1); Oxipital.DancerGroups.All.Remove(this); UnityEngine.Object.Destroy(gameObject); }
}
public class StandardForceGroup : MonoBehaviour {
    public enum ForceType { Standard, Radial, Axial, Linear, Orthoradial, Curl, Perlin, Orthoaxial, Spiral }
    [Header("General Parameters")] public ForceType forceType;
    [Range(0, 1)] public float forceFactorInside = 1;
    [Header("Radial")] [Range(0, 1)] public float radialIntensity;
    [Header("Axial")] [Range(0, 1)] public float axialIntensity;
    [global::OSCQuery.DoNotExpose] public StandardForceManager owner;
    public void Remove() { var m = owner; m.items.Remove(gameObject); m.count = Mathf.Max(0, m.count - 1); UnityEngine.Object.Destroy(gameObject); }
}
public class StandardForceManager : MonoBehaviour {
    [Range(0, 16)] public float count = 0;
    public List<GameObject> items = new List<GameObject>();
    public void Tick() {
        while ((int)Math.Ceiling(count) > items.Count) { var g = new GameObject("Force Group " + (items.Count + 1)); g.transform.SetParent(transform); g.AddComponent<StandardForceGroup>().owner = this; items.Add(g); }
        while ((int)Math.Ceiling(count) < items.Count) { UnityEngine.Object.Destroy(items[items.Count - 1]); items.RemoveAt(items.Count - 1); }
    }
}
public class OrbManager : MonoBehaviour {
    [Range(0, 16)] public float count = 1;
    public List<GameObject> items = new List<GameObject>();
    public void Tick() {
        while (Mathf.RoundToInt((float)Math.Ceiling(count)) > items.Count) {
            var g = new GameObject("Orb Group " + (items.Count + 1)); g.transform.SetParent(transform); var og = g.AddComponent<FakeOrbGroup>(); og.owner = this; Oxipital.DancerGroups.All.Add(og);
            g.AddComponent<CircleDancePattern>(); g.AddComponent<LineDancePattern>().weight = 0; g.AddComponent<NoiseDancePattern>().weight = 0;
            for (int i = 0; i < 3; i++) { var d = new GameObject("Dancer"); d.transform.SetParent(g.transform); d.AddComponent<Dancer>(); }
            items.Add(g);
        }
        while ((int)Math.Ceiling(count) < items.Count) { Oxipital.DancerGroups.All.RemoveAt(Oxipital.DancerGroups.All.Count - 1); UnityEngine.Object.Destroy(items[items.Count - 1]); items.RemoveAt(items.Count - 1); }
    }
}
namespace Fake { public class OSCQuery : MonoBehaviour { public GameObject rootObject; } }
public class CameraController : MonoBehaviour {
    public enum CameraMovementType { Orbital, Spaceship, Sensor, Spline, Manual }
    public bool renderMainWindow = true;
    [Header("General Parameters")] public bool orthographic; [Range(1,179)] public float fov = 60; public float followZOffset = 10;
    [Header("Camera type")] public CameraMovementType cameraType; public float cameraTransitionDuration = 1;
    [Header("Xwing")] public bool showXwing;
}
namespace Klak.Ndi { public static class NdiFinder { public static System.Collections.Generic.IEnumerable<string> sourceNames => new[] { "STUDIO (MapGyver)", "PC (OBS)" }; } }
public class Light : Behaviour { public float intensity { get; set; } = 3; public Color color { get; set; } = Color.white; public float colorTemperature { get; set; } = 6500; public LightShadowsFake shadows { get; set; } }
public enum LightShadowsFake { None, Hard, Soft }
public class SpoutSender : MonoBehaviour { public string spoutName { get; set; } = "Oxipital Spout"; public bool keepAlpha { get; set; } }
public class VideoInput : MonoBehaviour { public enum VideoSource { Spout, Ndi } [Header("Video Input")] public VideoSource source; [Oxipital.NdiSourceName] public string ndiName = ""; }
public class CameraMovement : MonoBehaviour { public CameraController.CameraMovementType type; }
public class OrbitalMovement : CameraMovement { public float rotateYSpeed; public float rotateXSpeed; public Vector3 positionTarget; }
public class SpaceshipMovement : CameraMovement { public float speed = 1; public float rotationSpeed = 1; }
public class SensorMovement : CameraMovement { public Vector3 sensorOrientation; public float yawAmount = 1; }
public class ManualMovement : CameraMovement { [Header("Manual")] public Vector3 position = new Vector3(0, 0, -10); public Vector3 rotation; public float smoothTime = 0.5f; }
public class CameraProjection : MonoBehaviour {
    public enum ProjectionMode { Standard, Dome180, Dome210, Equirectangular, Cylinder, Room, DomeWarp }
    public ProjectionMode mode;
    [Header("Output")] public int outputWidth = 2048;
    [Header("Dome")] public float domeTilt;
    [Header("Dome Warp")] public float warpHeight = 0.4f;
    [Header("Cylinder")] public float cylinderAngle = 360;
    [Header("Room")] public float roomWidth = 5;
    [Header("Test Card (Standard, Room)")] public float gridMetres = 0.25f;
    [Header("Common")] public float rotation;
}

static class Program {
    static void Main() {
        var rootSceneHolder = new GameObject("Lights");
        var ballet = new GameObject("Ballet"); var orbs = new GameObject("Orb Groups"); orbs.transform.SetParent(ballet.transform);
        var mgr = orbs.AddComponent<OrbManager>(); mgr.Tick();
        var forces = new GameObject("Force Groups"); forces.transform.SetParent(ballet.transform); var fmgr = forces.AddComponent<StandardForceManager>();
        var cams = new GameObject("Cameras"); var cc = new GameObject("Camera Controller"); cc.transform.SetParent(cams.transform); cc.AddComponent<CameraController>();
        var spoutIn = new GameObject("Unity Spout Oxipital"); spoutIn.transform.SetParent(cams.transform); spoutIn.AddComponent<VideoInput>();
        var sun = new GameObject("Directional Light"); sun.transform.SetParent(rootSceneHolder.transform); sun.AddComponent<Light>();
        var sender = new GameObject("Spout Out"); sender.transform.SetParent(cams.transform); sender.AddComponent<SpoutSender>();
        var mainCam = new GameObject("Main Camera"); mainCam.transform.SetParent(cams.transform); mainCam.AddComponent<CameraProjection>();
        foreach (var (n, t) in new[] { ("Orbital Camera target", typeof(OrbitalMovement)), ("Spaceship Camera target", typeof(SpaceshipMovement)), ("Sensor Camera target", typeof(SensorMovement)), ("Manual Camera target", typeof(ManualMovement)) }) {
            var o = new GameObject(n); o.transform.SetParent(cams.transform); ((CameraMovement)o.AddComponent(t)).type = t == typeof(OrbitalMovement) ? CameraController.CameraMovementType.Orbital : t == typeof(SpaceshipMovement) ? CameraController.CameraMovementType.Spaceship : t == typeof(SensorMovement) ? CameraController.CameraMovementType.Sensor : CameraController.CameraMovementType.Manual;
        }
        var live = new GameObject("Oxipital Live"); var server = live.AddComponent<LiveServer>();
        var rootScene = new GameObject("Root Scene"); ballet.transform.SetParent(rootScene.transform); cams.transform.SetParent(rootScene.transform); rootSceneHolder.transform.SetParent(rootScene.transform);
        var oscq = new GameObject("OSCQuery"); var fakeOscq = oscq.AddComponent<Fake.OSCQuery>();
        SceneManager.Roots.AddRange(new[] { rootScene, oscq, live });
        // In Unity, OnEnable of the first scene runs before the scene is loaded: the OSCQuery root is found in Start
        Call(server, "OnEnable");
        fakeOscq.rootObject = rootScene;
        Call(server, "Start");
        var upd = D(server, "Update"); var late = D(server, "LateUpdate"); long invokeCost = 0;
        var start = DateTime.Now; long measured = 0; int frames = 0, mframes = 0;
        while (true) {
            float t = (float)(DateTime.Now - start).TotalSeconds; Time.time = t; Time.unscaledTime = t;
            lock (typeof(Program)) {
                long before = GC.GetAllocatedBytesForCurrentThread();
                upd(); long mid1 = GC.GetAllocatedBytesForCurrentThread(); mgr.Tick(); fmgr.Tick();
                foreach (var g in mgr.items) { var og = (FakeOrbGroup)g.GetComponent(typeof(FakeOrbGroup)); if (og != null) og.totalParticles = (float)Math.Floor(t * 10); }
                long mid2 = GC.GetAllocatedBytesForCurrentThread();
                late();
                long a = GC.GetAllocatedBytesForCurrentThread() - mid2 + (mid1 - before) - 2 * invokeCost; long unused = GC.GetAllocatedBytesForCurrentThread() - before;
                frames++; if (t > 4) { measured += a; mframes++; }
                if (mframes == 300) Console.WriteLine($"ALLOC: {measured / 300.0:F0} bytes/frame over 300 frames (incl. reflection Invoke + fake scene)");
            }
            Thread.Sleep(16);
        }
    }
    static Action D(object o, string m) => (Action)Delegate.CreateDelegate(typeof(Action), o, o.GetType().GetMethod(m, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public));
    static void Call(object o, string m) => o.GetType().GetMethod(m, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Invoke(o, null);
}
namespace UnityEngine { public static class GOExt { public static Component GetComponent(this GameObject g, Type t) { var l = new List<Component>(); g.GetComponents(l); return l.Find(c => t.IsInstanceOfType(c)); } } }
