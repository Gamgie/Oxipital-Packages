using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Oxipital.Live
{
    /// <summary>A container (GameObject or component) or a leaf (parameter) of the address tree.</summary>
    public sealed class LiveNode
    {
        public string name;
        public string path;
        public LiveParameter parameter;
        public List<LiveNode> children;
        public bool isComponent;

        public LiveNode Child(string childName)
        {
            if (children == null) return null;
            foreach (LiveNode c in children) if (c.name == childName) return c;
            return null;
        }
    }

    /// <summary>An object streamed in the binary position channel (a dancer), with its group.</summary>
    public struct LiveStreamItem
    {
        public Transform transform;
        public int group;                 // index in LiveTree.StreamGroups
        public int indexInGroup;
        public object dancer;             // component read for intensity / weight
        public Func<object, float> intensity;
    }

    /// <summary>
    /// The address tree of the open scenes, built like OSCQuery's: "/" + GameObject names + component short name +
    /// public field names (DoNotExpose excluded), plus public parameterless methods as triggers. Numeric values live
    /// in two flat float arrays (current, last sent), compared each frame without allocation.
    /// The structure is watched through a cheap signature of the hierarchy; it is rebuilt only when it changes.
    /// </summary>
    public sealed class LiveTree
    {
        public sealed class Settings
        {
            public bool exposeTransforms = true;
            /// <summary>GameObjects holding one of these component types (or a subclass) are left out with their children.</summary>
            public string[] excludeComponents = { "Dancer" };
            /// <summary>Among the excluded objects, those holding one of these types go into the position stream.</summary>
            public string[] streamComponents = { "Dancer" };
            /// <summary>Object whose children and components are at "/" (like OSCQuery.rootObject). Null: every
            /// root object of the open scenes.</summary>
            public GameObject rootObject;
        }

        public readonly Settings settings;
        public LiveNode Root { get; private set; }
        public readonly List<LiveParameter> Parameters = new List<LiveParameter>();
        public readonly Dictionary<string, LiveParameter> ByPath = new Dictionary<string, LiveParameter>();
        public readonly Dictionary<string, LiveNode> NodesByPath = new Dictionary<string, LiveNode>();
        public readonly List<LiveStreamItem> StreamItems = new List<LiveStreamItem>();
        public readonly List<string> StreamGroups = new List<string>();

        public float[] current = new float[0];
        public float[] sent = new float[0];
        public int NumericCount { get; private set; }

        // Reused lists: walking the hierarchy allocates nothing
        readonly List<GameObject> roots = new List<GameObject>();
        readonly List<GameObject> sceneRoots = new List<GameObject>();
        readonly List<Component> components = new List<Component>();
        readonly List<Transform> stack = new List<Transform>();
        readonly Dictionary<Type, bool> excludedTypes = new Dictionary<Type, bool>();
        readonly Dictionary<Type, bool> streamedTypes = new Dictionary<Type, bool>();
        static readonly Dictionary<Type, List<LiveAccessor>> membersByType = new Dictionary<Type, List<LiveAccessor>>();
        static List<LiveAccessor> transformMembers;

        public LiveTree(Settings settings)
        {
            this.settings = settings;
        }

        // ---------------------------------------------------------------- structure

        void CollectRoots()
        {
            roots.Clear();
            if (settings.rootObject != null)
            {
                roots.Add(settings.rootObject);
                return;
            }
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                Scene scene = SceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                scene.GetRootGameObjects(sceneRoots);
                foreach (GameObject go in sceneRoots)
                    if ((go.hideFlags & (HideFlags.HideInHierarchy | HideFlags.DontSave)) == 0) roots.Add(go);
            }
        }

        /// <summary>Hash of the hierarchy (objects and component counts): changes when an object or a component is added or
        /// removed. A rename alone is not seen (reading names allocates); it shows at the next structure change.</summary>
        public int ComputeSignature()
        {
            CollectRoots();
            unchecked
            {
                int hash = 17;
                stack.Clear();
                for (int i = roots.Count - 1; i >= 0; i--) stack.Add(roots[i].transform);
                while (stack.Count > 0)
                {
                    Transform t = stack[stack.Count - 1];
                    stack.RemoveAt(stack.Count - 1);
                    if (t == null) continue;
                    GameObject go = t.gameObject;
                    hash = hash * 31 + go.GetInstanceID(); // not the name: reading it allocates a string in Unity
                    go.GetComponents(components);
                    hash = hash * 31 + components.Count;
                    for (int c = t.childCount - 1; c >= 0; c--) stack.Add(t.GetChild(c));
                }
                return hash;
            }
        }

        /// <summary>Rebuilds the tree. The values of addresses that existed before keep their "sent" state, so only
        /// real changes are sent afterwards.</summary>
        public void Rebuild()
        {
            var oldSent = new Dictionary<string, float[]>();
            foreach (LiveParameter p in Parameters)
            {
                if (p.offset < 0) continue;
                var v = new float[p.Dims];
                Array.Copy(sent, p.offset, v, 0, p.Dims);
                oldSent[p.path] = v;
            }
            var oldRich = new Dictionary<string, LiveParameter>();
            foreach (LiveParameter p in Parameters) if (p.offset < 0 && p.Kind != LiveKind.Trigger) oldRich[p.path] = p;

            Parameters.Clear();
            ByPath.Clear();
            NodesByPath.Clear();
            StreamItems.Clear();
            StreamGroups.Clear();
            NumericCount = 0;

            Root = new LiveNode { name = "", path = "/", children = new List<LiveNode>() };
            NodesByPath["/"] = Root;
            CollectRoots();
            if (settings.rootObject != null) AddContents(Root, settings.rootObject);
            else foreach (GameObject go in roots) AddObject(Root, go, -1);

            current = new float[Math.Max(NumericCount, 1)];
            sent = new float[current.Length];
            foreach (LiveParameter p in Parameters)
            {
                if (p.offset >= 0)
                {
                    p.accessor.read(p.target, current, p.offset);
                    if (oldSent.TryGetValue(p.path, out float[] old)) Array.Copy(old, 0, sent, p.offset, p.Dims);
                    else Array.Copy(current, p.offset, sent, p.offset, p.Dims);
                }
                else if (p.Kind != LiveKind.Trigger)
                {
                    if (oldRich.TryGetValue(p.path, out LiveParameter old)) { p.sentObject = old.sentObject; p.sentJson = old.sentJson; }
                    else p.sentObject = p.accessor.readObject(p.target);
                }
            }
        }

        static string UniqueName(LiveNode parent, string name)
        {
            if (parent.Child(name) == null) return name;
            for (int i = 2; ; i++)
            {
                string candidate = name + "_" + i;
                if (parent.Child(candidate) == null) return candidate;
            }
        }

        /// <summary>Same rule as Unity-OSCQuery (OSCQuery.cs): spaces become "_", parentheses are dropped, so
        /// the addresses are the ones Chataigne uses.</summary>
        public static string SafeName(string name) => name.Replace(" ", "_").Replace("(", "").Replace(")", "");

        static LiveNode AddChild(LiveNode parent, string name, bool isComponent)
        {
            name = UniqueName(parent, name);
            var node = new LiveNode
            {
                name = name,
                path = parent.path == "/" ? "/" + name : parent.path + "/" + name,
                isComponent = isComponent,
            };
            if (parent.children == null) parent.children = new List<LiveNode>();
            parent.children.Add(node);
            return node;
        }

        bool Matches(Type type, string[] names, Dictionary<Type, bool> cache)
        {
            if (cache.TryGetValue(type, out bool result)) return result;
            result = false;
            for (Type t = type; t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                if (Array.IndexOf(names, t.Name) >= 0) { result = true; break; }
            cache[type] = result;
            return result;
        }

        void AddObject(LiveNode parent, GameObject go, int parentStreamGroup)
        {
            go.GetComponents(components);
            Component excludedBy = null, streamedBy = null;
            foreach (Component c in components)
            {
                if (c == null) continue; // missing script
                Type t = c.GetType();
                if (excludedBy == null && Matches(t, settings.excludeComponents, excludedTypes)) excludedBy = c;
                if (streamedBy == null && Matches(t, settings.streamComponents, streamedTypes)) streamedBy = c;
            }

            if (excludedBy != null)
            {
                if (streamedBy != null) AddStreamItem(parent, go, streamedBy);
                return;
            }

            LiveNode node = AddChild(parent, SafeName(go.name), false);
            NodesByPath[node.path] = node;
            AddContents(node, go);
        }

        /// <summary>The components and children of an object, under node.</summary>
        void AddContents(LiveNode node, GameObject go)
        {
            go.GetComponents(components);
            if (settings.exposeTransforms) AddComponent(node, "Transform", go.transform, TransformMembers());

            // components is reused by the recursion: copy them first. Scripts give their public fields (plus the
            // properties of a few listed ones); other Unity components (Light) only the properties listed for them.
            var parts = new List<Component>();
            foreach (Component c in components)
                if (c is MonoBehaviour || (c != null && builtInProperties.ContainsKey(c.GetType().Name))) parts.Add(c);
            foreach (Component c in parts)
                AddComponent(node, c.GetType().Name, c, c is MonoBehaviour ? MembersOf(c.GetType()) : PropertiesOf(c.GetType()));

            Transform tr = go.transform;
            for (int i = 0; i < tr.childCount; i++)
            {
                GameObject child = tr.GetChild(i).gameObject;
                if ((child.hideFlags & (HideFlags.HideInHierarchy | HideFlags.DontSave)) != 0) continue;
                AddObject(node, child, -1);
            }
        }

        void AddStreamItem(LiveNode parent, GameObject go, Component dancer)
        {
            int group = StreamGroups.IndexOf(parent.path);
            if (group < 0) { group = StreamGroups.Count; StreamGroups.Add(parent.path); }
            int indexInGroup = 0;
            foreach (LiveStreamItem it in StreamItems) if (it.group == group) indexInGroup++;
            StreamItems.Add(new LiveStreamItem
            {
                transform = go.transform,
                group = group,
                indexInGroup = indexInGroup,
                dancer = dancer,
                intensity = IntensityGetter(dancer.GetType()),
            });
        }

        // Dancer "weight" x "intensity" when the type has them (read without depending on Oxipital Core)
        static readonly Dictionary<Type, Func<object, float>> intensityGetters = new Dictionary<Type, Func<object, float>>();
        static readonly float[] scratch = new float[4];

        static Func<object, float> IntensityGetter(Type type)
        {
            if (intensityGetters.TryGetValue(type, out Func<object, float> getter)) return getter;
            FieldInfo weight = type.GetField("weight"), intensity = type.GetField("intensity");
            LiveAccessor w = weight != null && weight.FieldType == typeof(float) ? LiveAccessor.ForField(weight) : null;
            LiveAccessor i = intensity != null && intensity.FieldType == typeof(float) ? LiveAccessor.ForField(intensity) : null;
            getter = o =>
            {
                float result = 1;
                if (w != null) { w.read(o, scratch, 0); result *= scratch[0]; }
                if (i != null) { i.read(o, scratch, 0); result *= scratch[0]; }
                return result;
            };
            intensityGetters[type] = getter;
            return getter;
        }

        void AddComponent(LiveNode objectNode, string typeName, object target, List<LiveAccessor> members)
        {
            if (members.Count == 0) return;
            LiveNode compNode = AddChild(objectNode, typeName, true);
            NodesByPath[compNode.path] = compNode;
            compNode.children = new List<LiveNode>(members.Count);
            foreach (LiveAccessor a in members)
            {
                var p = new LiveParameter
                {
                    path = compNode.path + "/" + a.name,
                    target = target,
                    unityTarget = target as UnityEngine.Object,
                    accessor = a,
                    index = Parameters.Count,
                    componentName = typeName,
                };
                if (ByPath.ContainsKey(p.path)) continue; // a field hidden by a subclass field of the same name
                if (a.IsNumeric)
                {
                    p.offset = NumericCount;
                    NumericCount += a.dims;
                }
                Parameters.Add(p);
                ByPath[p.path] = p;
                var leaf = new LiveNode { name = a.name, path = p.path, parameter = p };
                compNode.children.Add(leaf);
                NodesByPath[p.path] = leaf;
            }
        }

        // ---------------------------------------------------------------- members

        static readonly HashSet<string> unityMessages = new HashSet<string>
        {
            "Awake", "Start", "Update", "LateUpdate", "FixedUpdate", "OnEnable", "OnDisable", "OnDestroy", "OnValidate",
            "Reset", "OnGUI", "OnDrawGizmos", "OnDrawGizmosSelected", "OnApplicationQuit", "OnApplicationPause",
            "OnApplicationFocus", "OnTransformChildrenChanged", "OnTransformParentChanged", "OnBecameVisible",
            "OnBecameInvisible", "OnRenderObject", "OnWillRenderObject", "OnPreRender", "OnPostRender", "OnPreCull",
        };

        static bool HasDoNotExpose(MemberInfo m)
        {
            foreach (object attribute in m.GetCustomAttributes(true))
            {
                string n = attribute.GetType().Name;
                if (n == "DoNotExpose" || n == "DoNotExposeAttribute" || n == "NonLiveAttribute") return true;
            }
            return false;
        }

        static bool IsUnityAssembly(Assembly a)
        {
            string n = a.GetName().Name;
            return n.StartsWith("UnityEngine") || n.StartsWith("Unity.") || n == "mscorlib" || n == "netstandard";
        }

        public static List<LiveAccessor> MembersOf(Type type)
        {
            if (membersByType.TryGetValue(type, out List<LiveAccessor> list)) return list;
            list = new List<LiveAccessor>();
            // In the Inspector's order (base class first, declaration order), each field under the last [Header] above
            // it in its class: the console shows the same sections
            var chain = new List<Type>();
            for (Type t = type; t != null && t != typeof(MonoBehaviour) && t != typeof(object); t = t.BaseType) chain.Insert(0, t);
            foreach (Type t in chain)
            {
                FieldInfo[] fields = t.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                Array.Sort(fields, (x, y) => x.MetadataToken.CompareTo(y.MetadataToken));
                string header = null;
                foreach (FieldInfo f in fields)
                {
                    HeaderAttribute h = f.GetCustomAttribute<HeaderAttribute>();
                    if (h != null) header = h.header;
                    if (HasDoNotExpose(f)) continue;
                    LiveAccessor a = LiveAccessor.ForField(f);
                    if (a == null) continue;
                    a.header = header;
                    list.Add(a);
                }
            }
            list.AddRange(PropertiesOf(type));
            foreach (MethodInfo m in type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                if (m.IsSpecialName || m.IsGenericMethod || m.ReturnType != typeof(void) || m.GetParameters().Length != 0) continue;
                if (IsUnityAssembly(m.DeclaringType.Assembly) || unityMessages.Contains(m.Name) || HasDoNotExpose(m)) continue;
                list.Add(LiveAccessor.ForMethod(m));
            }
            membersByType[type] = list;
            return list;
        }

        /// <summary>Unity and third-party components whose settings are properties, not public fields (OSCQuery exposes
        /// every property; Live only these): the ones a live show needs. (name, min, max; min == max: no range.)
        /// A property missing from the installed version is skipped.</summary>
        static readonly Dictionary<string, (string name, float min, float max)[]> builtInProperties =
            new Dictionary<string, (string, float, float)[]>
            {
                ["Light"] = new[]
                {
                    ("enabled", 0f, 0f), ("intensity", 0f, 0f), ("color", 0f, 0f), ("useColorTemperature", 0f, 0f),
                    ("colorTemperature", 1500f, 20000f), ("range", 0f, 0f), ("spotAngle", 1f, 179f),
                    ("innerSpotAngle", 0f, 179f), ("shadows", 0f, 0f), ("shadowStrength", 0f, 1f),
                    ("bounceIntensity", 0f, 0f),
                },
                ["SpoutSender"] = new[] { ("spoutName", 0f, 0f), ("keepAlpha", 0f, 0f) },
                ["SpoutReceiver"] = new[] { ("sourceName", 0f, 0f) },
                ["SyphonServer"] = new[] { ("serverName", 0f, 0f), ("keepAlpha", 0f, 0f) },
                ["SyphonClient"] = new[] { ("serverName", 0f, 0f), ("appName", 0f, 0f) },
            };

        static readonly Dictionary<Type, List<LiveAccessor>> propertiesByType = new Dictionary<Type, List<LiveAccessor>>();

        static List<LiveAccessor> PropertiesOf(Type type)
        {
            if (propertiesByType.TryGetValue(type, out List<LiveAccessor> list)) return list;
            list = new List<LiveAccessor>();
            if (builtInProperties.TryGetValue(type.Name, out var names))
            {
                foreach ((string name, float min, float max) in names)
                {
                    PropertyInfo p = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                    if (p == null || !p.CanRead || p.GetIndexParameters().Length != 0 || HasDoNotExpose(p)) continue;
                    LiveAccessor a = LiveAccessor.ForProperty(p, name, false);
                    if (a == null) continue;
                    if (min != max) { a.hasRange = true; a.min = min; a.max = max; }
                    list.Add(a);
                }
            }
            propertiesByType[type] = list;
            return list;
        }

        static List<LiveAccessor> TransformMembers()
        {
            if (transformMembers != null) return transformMembers;
            transformMembers = new List<LiveAccessor>
            {
                LiveAccessor.ForProperty(typeof(Transform).GetProperty(nameof(Transform.localPosition)), "position", true),
                LiveAccessor.ForProperty(typeof(Transform).GetProperty(nameof(Transform.localEulerAngles)), "rotation", true),
                LiveAccessor.ForProperty(typeof(Transform).GetProperty(nameof(Transform.localScale)), "scale", true),
            };
            return transformMembers;
        }

        // ---------------------------------------------------------------- description (OSCQuery JSON)

        /// <summary>Writes a node in the OSCQuery format (FULL_PATH, CONTENTS, TYPE, VALUE, RANGE, ACCESS,
        /// DESCRIPTION), plus the extension OXI_KIND (float, int, bool, enum, vector2, vector3, vector4, color, string,
        /// gradient, curve, trigger) and, for enums, OXI_ENUM ([[name, value], ...]).</summary>
        public void WriteNode(LiveJsonWriter w, LiveNode node, bool withValues = true)
        {
            w.BeginObject();
            w.Key("FULL_PATH"); w.Value(node.path);
            if (node.parameter != null)
            {
                WriteParameterDescription(w, node.parameter, withValues);
            }
            else
            {
                if (node.isComponent) { w.Key("OXI_KIND"); w.Value("component"); }
                w.Key("CONTENTS");
                w.BeginObject();
                if (node.children != null)
                    foreach (LiveNode child in node.children)
                    {
                        w.Key(child.name);
                        WriteNode(w, child, withValues);
                    }
                w.EndObject();
            }
            w.EndObject();
        }

        static string OscType(LiveAccessor a)
        {
            switch (a.kind)
            {
                case LiveKind.Float: return "f";
                case LiveKind.Int: case LiveKind.Enum: return "i";
                case LiveKind.Bool: return "T";
                case LiveKind.Vector2: return "ff";
                case LiveKind.Vector3: return "fff";
                case LiveKind.Vector4: return "ffff";
                case LiveKind.Color: return "ffff";
                case LiveKind.Trigger: return "N";
                default: return "s";
            }
        }

        void WriteParameterDescription(LiveJsonWriter w, LiveParameter p, bool withValues)
        {
            LiveAccessor a = p.accessor;
            w.Key("TYPE"); w.Value(OscType(a));
            w.Key("OXI_KIND"); w.Value(a.kind.ToString().ToLowerInvariant());
            w.Key("ACCESS"); w.Value(a.kind == LiveKind.Trigger ? 2 : a.readOnly ? 1 : 3);
            if (a.description != null) { w.Key("DESCRIPTION"); w.Value(a.description); }
            if (a.hasRange)
            {
                w.Key("RANGE");
                w.BeginArray();
                for (int k = 0; k < Math.Max(1, a.dims); k++)
                {
                    w.BeginObject(); w.Key("MIN"); w.Value(a.min); w.Key("MAX"); w.Value(a.max); w.EndObject();
                }
                w.EndArray();
            }
            if (a.optionsList != null) { w.Key("OXI_OPTIONS"); w.Value(a.optionsList); }
            if (a.header != null) { w.Key("OXI_HEADER"); w.Value(a.header); }
            if (a.enumNames != null)
            {
                w.Key("RANGE");
                w.BeginArray(); w.BeginObject(); w.Key("VALS"); w.BeginArray();
                foreach (int v in a.enumValues) w.Value(v);
                w.EndArray(); w.EndObject(); w.EndArray();
                w.Key("OXI_ENUM");
                w.BeginArray();
                for (int i = 0; i < a.enumNames.Length; i++)
                {
                    w.BeginArray(); w.Value(a.enumNames[i]); w.Value(a.enumValues[i]); w.EndArray();
                }
                w.EndArray();
            }
            if (withValues && a.kind != LiveKind.Trigger && p.IsAlive)
            {
                w.Key("VALUE");
                w.BeginArray();
                WriteValue(w, p, true);
                w.EndArray();
            }
        }

        /// <summary>Writes the current value of a parameter (re-read when fresh is true, else the last one compared).</summary>
        public void WriteValue(LiveJsonWriter w, LiveParameter p, bool fresh)
        {
            if (p.offset >= 0)
            {
                if (fresh && p.IsAlive) p.accessor.read(p.target, current, p.offset);
                LiveValueCodec.WriteNumeric(w, current, p.offset, p.Dims);
            }
            else LiveValueCodec.WriteObject(w, p.Kind, p.IsAlive ? p.accessor.readObject(p.target) : null);
        }

        /// <summary>The parameters under a path (the path itself when it is a parameter).</summary>
        public void ParametersUnder(string path, List<LiveParameter> result)
        {
            result.Clear();
            if (path == "/" || string.IsNullOrEmpty(path)) { result.AddRange(Parameters); return; }
            foreach (LiveParameter p in Parameters)
                if (IsUnder(p.path, path)) result.Add(p);
        }

        /// <summary>True when path equals prefix or lies below it (segment-wise), without allocation.</summary>
        public static bool IsUnder(string path, string prefix)
        {
            if (prefix == "/" || prefix.Length == 0) return true;
            if (!path.StartsWith(prefix, StringComparison.Ordinal)) return false;
            return path.Length == prefix.Length || path[prefix.Length] == '/';
        }
    }
}
