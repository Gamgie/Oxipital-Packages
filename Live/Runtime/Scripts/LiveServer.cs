using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using UnityEngine;

namespace Oxipital.Live
{
    /// <summary>
    /// Oxipital Live server: exposes the open scenes over HTTP + WebSocket, in the OSCQuery JSON format extended for
    /// a live console (Golden Oxipital): structure changes (PATH_ADDED / PATH_REMOVED), every value sent back as soon
    /// as it changes in Unity (bidirectional), rich values (gradients, curves) in JSON, commands (add / remove a group,
    /// presets), and a binary stream of the dancer positions for a 3D view. See PROTOCOL.md in the package.
    /// Runs in Play mode, next to the OSCQuery server used by Chataigne (both read the same public fields).
    /// </summary>
    [DefaultExecutionOrder(-1000)] // messages and preset transitions are applied before the other scripts' Update
    [DisallowMultipleComponent]
    [AddComponentMenu("Oxipital/Live Server")]
    public class LiveServer : MonoBehaviour
    {
        public static LiveServer Instance { get; private set; }

        [Header("Server")]
        [Tooltip("HTTP and WebSocket port (the OSCQuery server of Chataigne uses another one).")]
        public int port = 9020;

        [Header("Presets")]
        [Tooltip("Preset to load or save with LoadPreset() / SavePreset() (from Chataigne, a Timeline signal...).")]
        public string presetName = "";
        [Tooltip("Transition time of LoadPreset(), in seconds.")]
        [Range(0, 60)]
        public float presetTime = 2;
        [Tooltip("When the discrete values (render type, emitter shape, camera mode, toggles) switch during the transition: 0 = at the start, 1 = at the end.")]
        [Range(0, 1)]
        public float presetSwitchAt = 0.5f;

        [SerializeField, Tooltip("Folder of the preset files: relative to StreamingAssets, or absolute.")]
        string presetFolder = "presets";
        [SerializeField, Tooltip("Width in pixels of the preset thumbnails (a screenshot of the Game view).")]
        int thumbnailWidth = 192;
        [SerializeField, Tooltip("What a scene preset captures (addresses).")]
        string[] presetRoots = { "/Ballet", "/Cameras" };
        [SerializeField, Tooltip("Components never captured in presets (short class names).")]
        string[] presetExcludeComponents = { "LiveServer", "CameraSpoutManager", "SpoutFeedback", "Screenshot", "OpticalFlowManager", "OpticalFlowSource", "CameraProjection" };
        [SerializeField, Tooltip("Capture Transform position / rotation / scale in presets.")]
        bool presetCaptureTransforms = false;

        [Header("Camera preview")]
        [SerializeField, Tooltip("Flip the console's camera preview upside down (the GPU readback's row order depends on the graphics API).")]
        bool previewFlip = false;
        [SerializeField, Tooltip("JPEG quality of the camera preview (1 to 100).")]
        [Range(1, 100)]
        int previewQuality = 70;

        [Header("Tree")]
        [SerializeField, Tooltip("Object whose children are at \"/\". Empty: the rootObject of the scene's OSCQuery component, so the addresses are Chataigne's; without one, every root object of the scene.")]
        GameObject rootObject;
        [SerializeField, Tooltip("Expose each object's Transform (position, rotation, scale).")]
        bool exposeTransforms = true;
        [SerializeField, Tooltip("Objects holding one of these components are left out of the tree, with their children (short class names, subclasses included).")]
        string[] excludeComponents = { "Dancer" };
        [SerializeField, Tooltip("Among them, objects holding one of these go into the binary position stream.")]
        string[] streamComponents = { "Dancer" };
        [SerializeField, Tooltip("Seconds between two checks of the hierarchy (new or removed objects).")]
        float structureCheckInterval = 0.25f;
        [SerializeField, Tooltip("Seconds between two checks of gradients and curves (reading them allocates).")]
        float richCheckInterval = 1f;

        LiveSocketServer server;
        LiveTree tree;
        LivePresetStore presets;
        readonly LivePresetPlayer player = new LivePresetPlayer();
        readonly LiveJsonWriter writer = new LiveJsonWriter();
        readonly LiveJsonWriter richWriter = new LiveJsonWriter();
        readonly List<LiveSocketServer.Client> clients = new List<LiveSocketServer.Client>();
        readonly List<int> changed = new List<int>();
        readonly List<LiveParameter> scratchParams = new List<LiveParameter>();
        int[] setBy = new int[0];
        int signature;
        float nextStructureCheck, nextRichCheck;
        bool anyListener, anyStream, anyPreview;
        uint streamSequence, previewSequence;
        LivePreview preview;
        float nextPreview;

        sealed class ClientState
        {
            public readonly List<string> listens = new List<string>();
            public float streamInterval;   // 0 = not streaming
            public float nextStream;
            public float previewInterval;  // 0 = no camera preview
            public int previewWidth;

            public bool Listens(string path)
            {
                foreach (string l in listens) if (LiveTree.IsUnder(path, l)) return true;
                return false;
            }
        }

        public LiveTree Tree => tree;
        public LivePresetStore Presets => presets;
        public LivePresetPlayer PresetPlayer => player;

        // ---------------------------------------------------------------- lifecycle

#if !OXIPITAL_LIVE_NO_AUTOSTART
        /// <summary>Started on its own at Play when no scene has one (define OXIPITAL_LIVE_NO_AUTOSTART to opt out),
        /// so the console finds Unity after every Play without a scene change. A LiveServer that a scene brings later
        /// replaces it (its own settings win).</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AutoStart()
        {
            if (Instance != null || FindFirstObjectByType<LiveServer>(FindObjectsInactive.Include) != null) return;
            var go = new GameObject("Oxipital Live Server (auto)");
            DontDestroyOnLoad(go);
            go.AddComponent<LiveServer>().autoStarted = true;
        }
#endif

        bool autoStarted;

        void OnEnable()
        {
            if (Instance != null && Instance != this && Instance.autoStarted)
            {
                // A scene brought its own server: the automatic one gives way (stopped now, so the port is free)
                LiveServer auto = Instance;
                auto.enabled = false;
                Destroy(auto.gameObject);
            }
            if (Instance != null && Instance != this)
            {
                Debug.LogWarning("Oxipital Live: a second LiveServer was disabled (" + name + ")");
                enabled = false;
                return;
            }
            Instance = this;

            tree = new LiveTree(new LiveTree.Settings
            {
                exposeTransforms = exposeTransforms,
                excludeComponents = excludeComponents,
                streamComponents = streamComponents,
                rootObject = rootObject != null ? rootObject : FindOscQueryRoot(),
            });
            presets = new LivePresetStore(new LivePresetStore.Settings
            {
                folder = presetFolder,
                roots = presetRoots,
                excludeComponents = presetExcludeComponents,
                captureTransforms = presetCaptureTransforms,
            });
            RebuildTree(false);
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoaded;
            UnityEngine.SceneManagement.SceneManager.sceneUnloaded += OnSceneUnloaded;

            server = new LiveSocketServer { log = m => Debug.LogWarning("Oxipital Live: " + m) };
            try
            {
                server.Start(port);
                Debug.Log("Oxipital Live: listening on port " + port + " (" + LocalAddresses() + "), test page at http://localhost:" + port + "/console");
            }
            catch (SocketException e)
            {
                Debug.LogError("Oxipital Live: cannot listen on port " + port + ": " + e.Message);
                server = null;
            }
        }

        // OnEnable of an object of the first scene runs while that scene is still loading (isLoaded false), so the
        // OSCQuery root is looked for again once it is loaded, and whenever a scene comes or goes.
        void Start() => ResolveOscQueryRoot();
        void OnSceneLoaded(UnityEngine.SceneManagement.Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode) => ResolveOscQueryRoot();
        void OnSceneUnloaded(UnityEngine.SceneManagement.Scene scene) => ResolveOscQueryRoot();

        void ResolveOscQueryRoot()
        {
            if (tree == null || rootObject != null) return;
            GameObject found = FindOscQueryRoot();
            if (found == tree.settings.rootObject) return;
            tree.settings.rootObject = found;
            RebuildTree(true);
        }

        void OnDisable()
        {
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded;
            UnityEngine.SceneManagement.SceneManager.sceneUnloaded -= OnSceneUnloaded;
            if (Instance == this) Instance = null;
            server?.Stop();
            server = null;
            player.Stop();
            preview?.Release();
            preview = null;
        }

        // The rootObject of Unity-OSCQuery's component, read by reflection (no dependency on its package)
        static GameObject FindOscQueryRoot()
        {
            var behaviours = new List<MonoBehaviour>();
            for (int s = 0; s < UnityEngine.SceneManagement.SceneManager.sceneCount; s++)
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                foreach (GameObject root in scene.GetRootGameObjects())
                {
                    root.GetComponentsInChildren(true, behaviours);
                    foreach (MonoBehaviour b in behaviours)
                    {
                        if (b == null || b.GetType().Name != "OSCQuery") continue;
                        var field = b.GetType().GetField("rootObject");
                        if (field != null && field.GetValue(b) is GameObject go && go != null) return go;
                    }
                }
            }
            return null;
        }

        static string LocalAddresses()
        {
            var list = new List<string>();
            try
            {
                foreach (IPAddress a in Dns.GetHostAddresses(Dns.GetHostName()))
                    if (a.AddressFamily == AddressFamily.InterNetwork) list.Add(a.ToString());
            }
            catch (Exception) { }
            return list.Count > 0 ? string.Join(", ", list) : "no network address";
        }

        // ---------------------------------------------------------------- frame

        void Update()
        {
            if (server == null) return;

            while (server.TryDequeueHttp(out LiveHttpRequest request))
            {
                try { AnswerHttp(request); }
                catch (Exception e) { request.status = 500; request.responseBody = "{\"error\":" + Quote(e.Message) + "}"; }
                request.done.Set();
            }

            while (server.TryDequeue(out LiveSocketServer.Incoming message))
            {
                if (message.text == null)
                {
                    if (message.connected) message.client.state = new ClientState();
                    UpdateClientFlags();
                    continue;
                }
                try { HandleMessage(message.client, message.text); }
                catch (Exception e) { SendError(message.client, e.Message); }
            }

            player.Step(tree, Time.deltaTime);

            if (preview != null && preview.TryTake(out byte[] jpeg, out int pw, out int ph)) SendPreview(jpeg, pw, ph);

            // NDI sources come and go on the network: looked up every 2 s while a client listens to an NDI field
            if (anyListener && hasNdiField && Time.unscaledTime >= nextNdiScan)
            {
                nextNdiScan = Time.unscaledTime + 2;
                if (UpdateNdiSources()) BroadcastLists();
            }
        }

        void LateUpdate()
        {
            if (server == null) return;
            float now = Time.unscaledTime;

            if (now >= nextStructureCheck || player.WaitingForStructure)
            {
                nextStructureCheck = now + structureCheckInterval;
                if (tree.ComputeSignature() != signature) RebuildTree(true);
            }

            if (anyListener) DetectAndSendChanges(now);
            if (anyStream) SendStream(now);
            if (anyPreview) CapturePreview(now);
        }

        void UpdateClientFlags()
        {
            server.GetClients(clients);
            anyListener = anyStream = anyPreview = false;
            foreach (LiveSocketServer.Client c in clients)
            {
                if (!(c.state is ClientState s)) continue;
                if (s.listens.Count > 0) anyListener = true;
                if (s.streamInterval > 0) anyStream = true;
                if (s.previewInterval > 0) anyPreview = true;
            }
        }

        // ---------------------------------------------------------------- structure

        void RebuildTree(bool notify)
        {
            HashSet<string> before = notify || pendingAdds.Count > 0 ? new HashSet<string>(tree.NodesByPath.Keys) : null;
            tree.Rebuild();
            signature = tree.ComputeSignature();
            setBy = new int[tree.Parameters.Count];
            player.Resolve(tree);
            ApplyPendingAdds(before);
            hasNdiField = false;
            foreach (LiveParameter p in tree.Parameters) if (p.accessor.optionsList == "ndiSources") { hasNdiField = true; break; }
            bool listsChanged = UpdateBalletNames();
            if (hasNdiField && UpdateNdiSources()) listsChanged = true;
            if (!notify || server == null) return;
            if (listsChanged) BroadcastLists();

            server.GetClients(clients);
            if (clients.Count == 0) return;
            var after = new HashSet<string>(tree.NodesByPath.Keys);
            // Only the highest added or removed path of a branch is announced, as in OSCQuery
            foreach (string path in before)
                if (!after.Contains(path) && after.Contains(ParentOf(path))) Broadcast("PATH_REMOVED", path);
            foreach (string path in after)
                if (!before.Contains(path) && before.Contains(ParentOf(path))) Broadcast("PATH_ADDED", path);
            if (anyStream) foreach (LiveSocketServer.Client c in clients) if (c.state is ClientState s && s.streamInterval > 0) SendStreamLayout(c);
        }

        // ---------------------------------------------------------------- ADD with values

        sealed class PendingAdd { public string manager; public Dictionary<string, object> values; public float until; }
        readonly List<PendingAdd> pendingAdds = new List<PendingAdd>();

        // The item a manager created after an ADD appears in the next rebuild: its values are set then, before the
        // clients hear of it (PATH_ADDED), so the console gets it already typed (e.g. a Radial force)
        void ApplyPendingAdds(HashSet<string> before)
        {
            for (int i = pendingAdds.Count - 1; i >= 0; i--)
            {
                PendingAdd add = pendingAdds[i];
                string created = null;
                if (before != null)
                    foreach (string path in tree.NodesByPath.Keys)
                        if (!before.Contains(path) && ParentOf(path) == add.manager) { created = path; break; }
                if (created != null)
                {
                    foreach (KeyValuePair<string, object> kv in add.values)
                    {
                        try { SetValue(null, created + "/" + kv.Key, kv.Value); }
                        catch (Exception e) { Debug.LogWarning("Oxipital Live: ADD " + created + "/" + kv.Key + ": " + e.Message); }
                    }
                    pendingAdds.RemoveAt(i);
                }
                else if (Time.unscaledTime > add.until) pendingAdds.RemoveAt(i);
            }
        }

        // ---------------------------------------------------------------- lists (OXI_OPTIONS)

        // "balletNames": None + the dancer groups (Oxipital Core's DancerGroups.All, read by reflection), the choices
        // of a [BalletName] field such as targetMasterBallet. Read on structure changes only.
        readonly List<string> balletNames = new List<string> { "None" };
        static System.Reflection.FieldInfo dancerGroupsAll;
        static bool dancerGroupsSearched;

        bool UpdateBalletNames()
        {
            if (!dancerGroupsSearched)
            {
                dancerGroupsSearched = true;
                foreach (System.Reflection.Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type t = assembly.GetType("Oxipital.DancerGroups", false);
                    if (t != null) { dancerGroupsAll = t.GetField("All"); break; }
                }
            }
            var names = new List<string> { "None" };
            if (dancerGroupsAll?.GetValue(null) is System.Collections.IList all)
                foreach (object g in all)
                {
                    if (g is UnityEngine.Object o && o == null) continue;
                    if (g?.GetType().GetProperty("GroupName")?.GetValue(g) is string n && !string.IsNullOrEmpty(n) && !names.Contains(n)) names.Add(n);
                }
            bool same = names.Count == balletNames.Count;
            for (int i = 0; same && i < names.Count; i++) same = names[i] == balletNames[i];
            if (same) return false;
            balletNames.Clear();
            balletNames.AddRange(names);
            return true;
        }

        // "ndiSources": the NDI sources on the network (KlakNDI's NdiFinder.sourceNames, by reflection), the choices of
        // an [NdiSourceName] field such as VideoInput.ndiName (Oxipital Core, when KlakNDI is installed).
        readonly List<string> ndiSources = new List<string>();
        bool hasNdiField;
        float nextNdiScan;
        static System.Reflection.PropertyInfo ndiSourceNames;
        static bool ndiFinderSearched;

        bool UpdateNdiSources()
        {
            if (!ndiFinderSearched)
            {
                ndiFinderSearched = true;
                foreach (System.Reflection.Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type t = assembly.GetType("Klak.Ndi.NdiFinder", false);
                    if (t != null) { ndiSourceNames = t.GetProperty("sourceNames", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static); break; }
                }
            }
            var names = new List<string>();
            try
            {
                if (ndiSourceNames?.GetValue(null) is IEnumerable<string> found)
                    foreach (string n in found) if (!string.IsNullOrEmpty(n) && !names.Contains(n)) names.Add(n);
            }
            catch (Exception e) { Debug.LogWarning("Oxipital Live: NDI sources: " + e.Message); }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            bool same = names.Count == ndiSources.Count;
            for (int i = 0; same && i < names.Count; i++) same = names[i] == ndiSources[i];
            if (same) return false;
            ndiSources.Clear();
            ndiSources.AddRange(names);
            return true;
        }

        void BroadcastLists()
        {
            if (server == null) return;
            server.GetClients(clients);
            foreach (LiveSocketServer.Client c in clients) SendLists(c);
        }

        void SendLists(LiveSocketServer.Client client)
        {
            Send(client, "LISTS", w =>
            {
                w.BeginObject();
                w.Key("balletNames");
                w.BeginArray();
                foreach (string n in balletNames) w.Value(n);
                w.EndArray();
                w.Key("ndiSources");
                w.BeginArray();
                foreach (string n in ndiSources) w.Value(n);
                w.EndArray();
                w.EndObject();
            });
        }

        static string ParentOf(string path)
        {
            int i = path.LastIndexOf('/');
            return i <= 0 ? "/" : path.Substring(0, i);
        }

        // ---------------------------------------------------------------- values

        void DetectAndSendChanges(float now)
        {
            changed.Clear();
            float[] current = tree.current, sent = tree.sent;
            bool richDue = now >= nextRichCheck;
            if (richDue) nextRichCheck = now + richCheckInterval;

            List<LiveParameter> parameters = tree.Parameters;
            for (int i = 0; i < parameters.Count; i++)
            {
                LiveParameter p = parameters[i];
                LiveAccessor a = p.accessor;
                if (a.kind == LiveKind.Trigger || !p.IsAlive) continue;
                if (p.offset >= 0)
                {
                    a.read(p.target, current, p.offset);
                    bool diff = false;
                    for (int k = p.offset, end = p.offset + a.dims; k < end; k++)
                        if (current[k] != sent[k]) { diff = true; sent[k] = current[k]; }
                    if (diff) changed.Add(i);
                }
                else if (a.kind == LiveKind.String)
                {
                    object v = a.readObject(p.target);
                    if (!ReferenceEquals(v, p.sentObject) && !string.Equals(v as string, p.sentObject as string))
                    {
                        p.sentObject = v;
                        changed.Add(i);
                    }
                    else p.sentObject = v;
                }
                else if (richDue)
                {
                    richWriter.Clear();
                    LiveValueCodec.WriteObject(richWriter, a.kind, a.readObject(p.target));
                    string json = richWriter.ToString();
                    if (p.sentJson == null) p.sentJson = json;
                    else if (json != p.sentJson) { p.sentJson = json; changed.Add(i); }
                }
            }

            if (changed.Count == 0)
            {
                // A SET that changed nothing must not hide the field's next change from its client
                Array.Clear(setBy, 0, setBy.Length);
                return;
            }
            server.GetClients(clients);
            foreach (LiveSocketServer.Client c in clients)
            {
                if (!(c.state is ClientState s) || s.listens.Count == 0) continue;
                writer.Clear();
                writer.BeginObject();
                writer.Key("COMMAND"); writer.Value("VALUES");
                writer.Key("DATA");
                writer.BeginObject();
                int n = 0;
                foreach (int i in changed)
                {
                    LiveParameter p = parameters[i];
                    if (setBy[i] == c.id || !s.Listens(p.path)) continue;
                    writer.Key(p.path);
                    tree.WriteValue(writer, p, false);
                    n++;
                }
                writer.EndObject();
                writer.EndObject();
                if (n > 0) SendWriter(c, writer);
            }
            Array.Clear(setBy, 0, setBy.Length);
        }

        void SendWriter(LiveSocketServer.Client client, LiveJsonWriter w)
        {
            LiveBuffer buffer = LiveBuffer.Rent(w.ByteCount());
            buffer.length = w.GetBytes(buffer.data, 0);
            buffer.binary = false;
            server.Send(client, buffer);
            buffer.Release();
        }

        void Send(LiveSocketServer.Client client, string command, Action<LiveJsonWriter> data)
        {
            writer.Clear();
            writer.BeginObject();
            writer.Key("COMMAND"); writer.Value(command);
            if (data != null) { writer.Key("DATA"); data(writer); }
            writer.EndObject();
            SendWriter(client, writer);
        }

        void Broadcast(string command, string data)
        {
            server.GetClients(clients);
            foreach (LiveSocketServer.Client c in clients) Send(c, command, w => w.Value(data));
        }

        void SendError(LiveSocketServer.Client client, string message)
        {
            Send(client, "ERROR", w => w.Value(message));
        }

        static string Quote(string s)
        {
            var w = new LiveJsonWriter();
            w.Value(s);
            return w.ToString();
        }

        // ---------------------------------------------------------------- commands

        void HandleMessage(LiveSocketServer.Client client, string text)
        {
            var message = LiveJson.Parse(text) as Dictionary<string, object>;
            if (message == null) throw new FormatException("a message is a JSON object {\"COMMAND\": ..., \"DATA\": ...}");
            string command = LiveJson.GetString(message, "COMMAND");
            message.TryGetValue("DATA", out object data);
            var state = (ClientState)client.state;
            var args = data as Dictionary<string, object>;

            switch (command)
            {
                case "LISTEN":
                    {
                        string path = data as string ?? "/";
                        if (!state.listens.Contains(path)) state.listens.Add(path);
                        UpdateClientFlags();
                        SendLists(client);
                        break;
                    }
                case "IGNORE":
                    state.listens.Remove(data as string ?? "/");
                    UpdateClientFlags();
                    break;
                case "HOST_INFO":
                    Send(client, "HOST_INFO", WriteHostInfo);
                    break;
                case "GET":
                    {
                        string path = data as string ?? "/";
                        if (!tree.NodesByPath.TryGetValue(path, out LiveNode node)) throw new ArgumentException("no address " + path);
                        Send(client, "TREE", w => tree.WriteNode(w, node));
                        break;
                    }
                case "SET":
                    if (args == null) throw new FormatException("SET takes {\"/address\": value, ...}");
                    foreach (KeyValuePair<string, object> kv in args) SetValue(client, kv.Key, kv.Value);
                    break;
                case "CALL":
                    {
                        string path = data as string;
                        if (path == null || !tree.ByPath.TryGetValue(path, out LiveParameter p) || p.Kind != LiveKind.Trigger) throw new ArgumentException("no trigger " + path);
                        if (p.IsAlive) p.accessor.invoke(p.target);
                        break;
                    }
                case "ADD":
                case "REMOVE":
                    if (args != null)
                    {
                        // {"path": manager, "set": {"Component/field": value}}: values for the item it creates
                        string manager = LiveJson.GetString(args, "path");
                        ChangeCount(manager, command == "ADD" ? 1 : -1);
                        if (command == "ADD" && args.TryGetValue("set", out object set) && set is Dictionary<string, object> values)
                            pendingAdds.Add(new PendingAdd { manager = manager, values = values, until = Time.unscaledTime + 5 });
                    }
                    else ChangeCount(data as string, command == "ADD" ? 1 : -1);
                    break;
                case "PRESET_LIST":
                    SendPresetList(client);
                    break;
                case "PRESET_SAVE":
                    {
                        string name = LiveJson.GetString(args, "name");
                        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("PRESET_SAVE needs a name");
                        int count = presets.Save(tree, name, LiveJson.GetString(args, "scope", "/"));
                        Send(client, "PRESET_SAVED", w => { w.BeginObject(); w.Key("name"); w.Value(name); w.Key("values"); w.Value(count); w.EndObject(); });
                        // A new preset gets a thumbnail; an overwritten one keeps its own unless asked
                        if (LiveJson.GetBool(args, "snapshot", presets.ThumbnailStamp(name) == null)) Snapshot(name);
                        BroadcastPresetList();
                        break;
                    }
                case "PRESET_SNAPSHOT":
                    {
                        string name = LiveJson.GetString(args, "name") ?? data as string;
                        if (name == null || !File.Exists(presets.PathOf(name))) throw new ArgumentException("no preset " + name);
                        Snapshot(name);
                        break;
                    }
                case "PRESET_THUMBNAIL":
                    {
                        string name = LiveJson.GetString(args, "name") ?? data as string;
                        string file = name == null ? null : presets.ThumbnailOf(name);
                        if (file == null || !File.Exists(file)) throw new ArgumentException("no thumbnail for " + name);
                        string jpeg = Convert.ToBase64String(File.ReadAllBytes(file)), stamp = presets.ThumbnailStamp(name);
                        Send(client, "PRESET_THUMBNAIL", w => { w.BeginObject(); w.Key("name"); w.Value(name); w.Key("stamp"); w.Value(stamp); w.Key("jpeg"); w.Value(jpeg); w.EndObject(); });
                        break;
                    }
                case "PRESET_FOLDER":
                    presets.CreateFolder(LiveJson.GetString(args, "name") ?? data as string ?? "");
                    BroadcastPresetList();
                    break;
                case "PRESET_MOVE":
                    presets.Move(LiveJson.GetString(args, "name") ?? "", LiveJson.GetString(args, "to") ?? "");
                    BroadcastPresetList();
                    break;
                case "PRESET_LOAD":
                    {
                        string name = LiveJson.GetString(args, "name");
                        int count = LoadPreset(name, LiveJson.GetFloat(args, "time", presetTime), LiveJson.GetString(args, "scope"),
                            LiveJson.GetFloat(args, "switchAt", presetSwitchAt), LiveJson.GetString(args, "ease", "smooth") != "linear");
                        if (count < 0) throw new ArgumentException("no preset " + name);
                        Send(client, "PRESET_LOADING", w => { w.BeginObject(); w.Key("name"); w.Value(name); w.Key("values"); w.Value(count); w.EndObject(); });
                        break;
                    }
                case "PRESET_DELETE":
                    {
                        string name = LiveJson.GetString(args, "name");
                        if (!presets.Delete(name)) throw new ArgumentException("no preset " + name);
                        BroadcastPresetList();
                        break;
                    }
                case "PREVIEW":
                    {
                        float rate = data is double d ? (float)d : LiveJson.GetFloat(args, "rate", 10);
                        state.previewInterval = rate > 0 ? 1f / Mathf.Min(rate, 30) : 0;
                        state.previewWidth = Mathf.Clamp((int)LiveJson.GetFloat(args, "width", 480), 64, 1920);
                        nextPreview = 0;
                        UpdateClientFlags();
                        break;
                    }
                case "STREAM":
                    {
                        float rate = data is double d ? (float)d : LiveJson.GetFloat(args, "rate", 30);
                        state.streamInterval = rate > 0 ? 1f / Mathf.Min(rate, 120) : 0;
                        state.nextStream = 0;
                        if (rate > 0) SendStreamLayout(client);
                        UpdateClientFlags();
                        break;
                    }
                default:
                    throw new ArgumentException("unknown command " + command);
            }
        }

        void SetValue(LiveSocketServer.Client client, string path, object json)
        {
            if (!tree.ByPath.TryGetValue(path, out LiveParameter p)) throw new ArgumentException("no address " + path);
            if (!p.IsAlive) return;
            LiveAccessor a = p.accessor;
            if (a.readOnly) throw new ArgumentException(path + " is read-only");
            if (a.kind == LiveKind.Trigger) { a.invoke(p.target); return; }
            player.Release(path);
            if (a.IsNumeric)
            {
                // Missing components keep their value: read first
                a.read(p.target, tree.current, p.offset);
                if (!LiveValueCodec.ReadNumeric(json, tree.current, p.offset, a.dims)) throw new FormatException("bad value for " + path);
                a.write(p.target, tree.current, p.offset);
            }
            else
            {
                object value = LiveValueCodec.ReadObject(a.kind, json);
                if (value == null) throw new FormatException("bad value for " + path);
                a.writeObject(p.target, value);
            }
            if (client != null) setBy[p.index] = client.id; // not echoed to the sender
        }

        void ChangeCount(string objectPath, int delta)
        {
            if (objectPath == null || !tree.NodesByPath.TryGetValue(objectPath, out LiveNode node) || node.children == null)
                throw new ArgumentException("no object " + objectPath);
            foreach (LiveNode comp in node.children)
            {
                LiveNode count = comp.isComponent ? comp.Child("count") : null;
                if (count?.parameter == null || !count.parameter.accessor.IsNumeric) continue;
                LiveParameter p = count.parameter;
                p.accessor.read(p.target, tree.current, p.offset);
                float value = Mathf.Max(0, Mathf.Round(tree.current[p.offset]) + delta);
                if (p.accessor.hasRange) value = Mathf.Min(value, p.accessor.max);
                tree.current[p.offset] = value;
                player.Release(p.path);
                p.accessor.write(p.target, tree.current, p.offset);
                return;
            }
            throw new ArgumentException(objectPath + " has no count (it is not a manager)");
        }

        void SendPresetList(LiveSocketServer.Client client)
        {
            List<LivePresetStore.PresetFile> list = presets.List();
            List<string> folders = presets.Folders();
            Send(client, "PRESET_LIST", w =>
            {
                w.BeginArray();
                foreach (string f in folders)
                {
                    w.BeginObject();
                    w.Key("name"); w.Value(f);
                    w.Key("folder"); w.Value(true);
                    w.EndObject();
                }
                foreach (LivePresetStore.PresetFile p in list)
                {
                    w.BeginObject();
                    w.Key("name"); w.Value(p.name);
                    w.Key("scope"); w.Value(p.scope);
                    w.Key("saved"); w.Value(p.saved);
                    string stamp = presets.ThumbnailStamp(p.name);
                    if (stamp != null) { w.Key("thumbnail"); w.Value(stamp); }
                    w.EndObject();
                }
                w.EndArray();
            });
        }

        void BroadcastPresetList()
        {
            server.GetClients(clients);
            foreach (LiveSocketServer.Client c in clients) SendPresetList(c);
        }

        /// <summary>Takes the preset's thumbnail at the end of this frame (what the Game view shows).</summary>
        void Snapshot(string name)
        {
            LiveSnapshot.Request(this, thumbnailWidth, jpg =>
            {
                if (jpg == null || server == null) return;
                string file = presets.ThumbnailOf(name);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllBytes(file, jpg);
                BroadcastPresetList();
            });
        }

        void WriteHostInfo(LiveJsonWriter w)
        {
            w.BeginObject();
            w.Key("NAME"); w.Value("Oxipital Live");
            w.Key("OXI_PROTOCOL"); w.Value(1);
            w.Key("OXI_STREAM_STRIDE"); w.Value(StreamStride);
            w.Key("EXTENSIONS");
            w.BeginObject();
            foreach (string e in new[] { "ACCESS", "VALUE", "RANGE", "DESCRIPTION", "LISTEN", "PATH_ADDED", "PATH_REMOVED", "OXI_JSON_VALUES", "OXI_COMMANDS", "OXI_PRESETS", "OXI_STREAM" })
            {
                w.Key(e); w.Value(true);
            }
            w.EndObject();
            w.EndObject();
        }

        // ---------------------------------------------------------------- presets (also for Chataigne and scripts)

        /// <summary>Loads the preset named presetName over presetTime seconds (a trigger for Chataigne or a Timeline signal).</summary>
        public void LoadPreset()
        {
            if (LoadPreset(presetName, presetTime, null, presetSwitchAt, true) < 0) Debug.LogWarning("Oxipital Live: no preset " + presetName);
        }

        /// <summary>Saves the scene's values as the preset named presetName.</summary>
        public void SavePreset()
        {
            if (string.IsNullOrWhiteSpace(presetName)) { Debug.LogWarning("Oxipital Live: set presetName before saving"); return; }
            bool isNew = presets.ThumbnailStamp(presetName) == null;
            int count = presets.Save(tree, presetName, "/");
            if (isNew) Snapshot(presetName);
            if (server != null) BroadcastPresetList();
            Debug.Log("Oxipital Live: preset " + presetName + " saved (" + count + " values) in " + presets.FolderPath);
        }

        /// <summary>Starts a transition to a preset. scope null = the scope it was saved with; another container
        /// applies a group preset to another group. Returns the number of values, -1 when the preset does not exist.</summary>
        internal int LoadPreset(string name, float time, string scope, float switchAt, bool smooth)
        {
            if (string.IsNullOrWhiteSpace(name)) return -1;
            LivePresetStore.PresetFile file = presets.Load(name);
            if (file == null) return -1;
            return player.Start(tree, file, scope, time, switchAt, smooth);
        }

        // ---------------------------------------------------------------- binary position stream

        /// <summary>Bytes per item of the stream (see PROTOCOL.md).</summary>
        public const int StreamStride = 40;
        const int StreamHeader = 16;
        const ushort CameraGroup = 0xFFFF;

        void SendStreamLayout(LiveSocketServer.Client client)
        {
            Send(client, "STREAM_LAYOUT", w =>
            {
                w.BeginObject();
                w.Key("stride"); w.Value(StreamStride);
                w.Key("header"); w.Value(StreamHeader);
                w.Key("groups");
                w.BeginArray();
                foreach (string g in tree.StreamGroups) w.Value(g);
                w.EndArray();
                w.EndObject();
            });
        }

        // ---------------------------------------------------------------- camera preview

        // At the fastest rate and largest width a client asked for; every client that asked gets every image
        void CapturePreview(float now)
        {
            if (now < nextPreview) return;
            float interval = float.MaxValue;
            int width = 64;
            server.GetClients(clients);
            foreach (LiveSocketServer.Client c in clients)
            {
                if (!(c.state is ClientState s) || s.previewInterval <= 0) continue;
                interval = Mathf.Min(interval, s.previewInterval);
                width = Mathf.Max(width, s.previewWidth);
            }
            if (interval == float.MaxValue) return;
            nextPreview = Mathf.Max(nextPreview + interval, now);
            if (preview == null) preview = new LivePreview();
            preview.flip = previewFlip;
            preview.quality = previewQuality;
            preview.Capture(width);
        }

        /// <summary>Binary message: "OXPV", uint32 sequence, uint16 width, uint16 height, then the JPEG.</summary>
        void SendPreview(byte[] jpeg, int width, int height)
        {
            server.GetClients(clients);
            LiveBuffer buffer = null;
            foreach (LiveSocketServer.Client c in clients)
            {
                if (!(c.state is ClientState s) || s.previewInterval <= 0) continue;
                if (buffer == null)
                {
                    buffer = LiveBuffer.Rent(12 + jpeg.Length);
                    buffer.binary = true;
                    byte[] b = buffer.data;
                    int o = 0;
                    b[o++] = (byte)'O'; b[o++] = (byte)'X'; b[o++] = (byte)'P'; b[o++] = (byte)'V';
                    WriteUInt(b, ref o, ++previewSequence);
                    b[o++] = (byte)width; b[o++] = (byte)(width >> 8);
                    b[o++] = (byte)height; b[o++] = (byte)(height >> 8);
                    Buffer.BlockCopy(jpeg, 0, b, o, jpeg.Length);
                    buffer.length = o + jpeg.Length;
                }
                server.Send(c, buffer);
            }
            buffer?.Release();
        }

        void SendStream(float now)
        {
            server.GetClients(clients);
            LiveBuffer buffer = null;
            foreach (LiveSocketServer.Client c in clients)
            {
                if (!(c.state is ClientState s) || s.streamInterval <= 0 || now < s.nextStream) continue;
                s.nextStream = Mathf.Max(s.nextStream + s.streamInterval, now);
                if (buffer == null) buffer = BuildStream();
                server.Send(c, buffer);
            }
            buffer?.Release();
        }

        LiveBuffer BuildStream()
        {
            Camera cam = Camera.main;
            List<LiveStreamItem> items = tree.StreamItems;
            int count = items.Count + (cam != null ? 1 : 0);
            LiveBuffer buffer = LiveBuffer.Rent(StreamHeader + count * StreamStride);
            buffer.binary = true;
            byte[] b = buffer.data;
            int o = 0;
            b[o++] = (byte)'O'; b[o++] = (byte)'X'; b[o++] = (byte)'P'; b[o++] = (byte)'S';
            WriteUInt(b, ref o, ++streamSequence);
            WriteUInt(b, ref o, (uint)count);
            WriteFloat(b, ref o, Time.time);
            foreach (LiveStreamItem it in items)
            {
                Transform t = it.transform;
                if (t == null) { WriteItem(b, ref o, (ushort)it.group, (ushort)it.indexInGroup, Vector3.zero, Quaternion.identity, 0, 0); continue; }
                float intensity = it.dancer is UnityEngine.Object uo && uo != null ? it.intensity(it.dancer) : 0;
                WriteItem(b, ref o, (ushort)it.group, (ushort)it.indexInGroup, t.position, t.rotation, t.lossyScale.x, intensity);
            }
            if (cam != null)
            {
                Transform t = cam.transform;
                WriteItem(b, ref o, CameraGroup, 0, t.position, t.rotation, cam.fieldOfView, 1);
            }
            buffer.length = o;
            return buffer;
        }

        static void WriteItem(byte[] b, ref int o, ushort group, ushort index, Vector3 p, Quaternion q, float scale, float intensity)
        {
            b[o++] = (byte)group; b[o++] = (byte)(group >> 8);
            b[o++] = (byte)index; b[o++] = (byte)(index >> 8);
            WriteFloat(b, ref o, p.x); WriteFloat(b, ref o, p.y); WriteFloat(b, ref o, p.z);
            WriteFloat(b, ref o, q.x); WriteFloat(b, ref o, q.y); WriteFloat(b, ref o, q.z); WriteFloat(b, ref o, q.w);
            WriteFloat(b, ref o, scale);
            WriteFloat(b, ref o, intensity);
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
        struct FloatBits
        {
            [System.Runtime.InteropServices.FieldOffset(0)] public float f;
            [System.Runtime.InteropServices.FieldOffset(0)] public uint u;
        }

        static void WriteFloat(byte[] b, ref int o, float f) => WriteUInt(b, ref o, new FloatBits { f = f }.u);

        static void WriteUInt(byte[] b, ref int o, uint u)
        {
            b[o++] = (byte)u; b[o++] = (byte)(u >> 8); b[o++] = (byte)(u >> 16); b[o++] = (byte)(u >> 24);
        }

        // ---------------------------------------------------------------- HTTP

        void AnswerHttp(LiveHttpRequest request)
        {
            if (request.status == 204) return;
            string path = request.path;
            if (path == "/console" || path == "/console.html")
            {
                string page = FindConsolePage();
                if (page == null) { request.status = 404; request.responseBody = "{\"error\":\"test page not found\"}"; return; }
                request.contentType = "text/html";
                request.responseBody = File.ReadAllText(page);
                return;
            }
            if (request.query != null && request.query.StartsWith("HOST_INFO"))
            {
                writer.Clear();
                WriteHostInfo(writer);
                request.responseBody = writer.ToString();
                return;
            }
            if (path.Length > 1) path = path.TrimEnd('/');
            if (!tree.NodesByPath.TryGetValue(path, out LiveNode node))
            {
                request.status = 404;
                request.responseBody = "{\"error\":" + Quote("no address " + path) + "}";
                return;
            }
            writer.Clear();
            tree.WriteNode(writer, node);
            request.responseBody = writer.ToString();
        }

        // In the Editor, Unity resolves "Packages/<name>/..." to the package folder; in a build the page can be put in StreamingAssets
        static string FindConsolePage()
        {
            string[] candidates =
            {
                Path.GetFullPath("Packages/com.gamgie.oxipital.live/Tools~/test-console.html"),
                Path.Combine(Application.streamingAssetsPath, "oxipital-live-console.html"),
            };
            foreach (string c in candidates) if (File.Exists(c)) return c;
            return null;
        }
    }
}
