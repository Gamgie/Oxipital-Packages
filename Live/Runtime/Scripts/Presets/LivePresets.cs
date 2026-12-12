using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Oxipital.Live
{
    /// <summary>
    /// Presets: JSON files of values (same value format as the protocol), in a folder of the project
    /// (StreamingAssets/presets by default), so they work in builds, travel with the project and can be versioned.
    /// A preset has a scope: "/" for a whole scene (limited to the preset roots), or a container such as
    /// "/Ballet/Orb Groups/Orb Group 2" for one group; paths are stored relative to the scope, so a group preset
    /// can be loaded onto another group.
    /// </summary>
    public sealed class LivePresetStore
    {
        public sealed class Settings
        {
            /// <summary>Folder of the preset files: relative to StreamingAssets, or absolute.</summary>
            public string folder = "presets";
            /// <summary>What a scene preset ("/" scope) captures.</summary>
            public string[] roots = { "/Ballet", "/Cameras" };
            /// <summary>Components never captured (output, server and machine settings).</summary>
            public string[] excludeComponents = { "LiveServer", "CameraSpoutManager", "SpoutFeedback", "Screenshot", "OpticalFlowManager", "OpticalFlowSource", "CameraProjection" };
            /// <summary>Capture Transform position / rotation / scale (off: scripts move most of them).</summary>
            public bool captureTransforms = false;
        }

        public const string Format = "oxipital-preset";
        public readonly Settings settings;

        public LivePresetStore(Settings settings)
        {
            this.settings = settings;
        }

        public string FolderPath => Path.IsPathRooted(settings.folder) ? settings.folder : Path.Combine(Application.streamingAssetsPath, settings.folder);

        /// <summary>
        /// File of a preset, relative to the folder: "Act 1/Intro" is Intro.json in the sub-folder "Act 1" (folders
        /// organise presets). Each segment loses the characters a file name cannot hold; empty and ".." segments go.
        /// </summary>
        public static string FileNameOf(string name) => RelativePathOf(name) + ".json";

        public static string RelativePathOf(string name)
        {
            var parts = new List<string>();
            foreach (string raw in name.Replace('\\', '/').Split('/'))
            {
                string part = raw;
                foreach (char c in Path.GetInvalidFileNameChars()) part = part.Replace(c, '_');
                part = part.Trim();
                if (part.Length == 0 || part == "." || part == "..") continue;
                parts.Add(part);
            }
            return string.Join(Path.DirectorySeparatorChar.ToString(), parts);
        }

        public string PathOf(string name) => Path.Combine(FolderPath, FileNameOf(name));

        /// <summary>The preset's thumbnail (a small JPEG next to its file).</summary>
        public string ThumbnailOf(string name) => Path.Combine(FolderPath, RelativePathOf(name) + ".jpg");

        /// <summary>Stamp of the thumbnail (changes when it is replaced), or null when the preset has none.</summary>
        public string ThumbnailStamp(string name)
        {
            string path = ThumbnailOf(name);
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks.ToString() : null;
        }

        string NameOf(string file)
        {
            string relative = file.Substring(FolderPath.Length).TrimStart(Path.DirectorySeparatorChar, '/');
            if (relative.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) relative = relative.Substring(0, relative.Length - 5);
            return relative.Replace(Path.DirectorySeparatorChar, '/');
        }

        /// <summary>Sub-folders, as "Act 1" or "Act 1/Part A".</summary>
        public List<string> Folders()
        {
            var result = new List<string>();
            if (!Directory.Exists(FolderPath)) return result;
            foreach (string dir in Directory.GetDirectories(FolderPath, "*", SearchOption.AllDirectories)) result.Add(NameOf(dir));
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        public void CreateFolder(string name)
        {
            string relative = RelativePathOf(name);
            if (relative.Length == 0) throw new ArgumentException("PRESET_FOLDER needs a name");
            Directory.CreateDirectory(Path.Combine(FolderPath, relative));
        }

        /// <summary>Moves or renames a preset (and its thumbnail); "to" may be in another folder.</summary>
        public void Move(string name, string to)
        {
            string from = PathOf(name), dest = PathOf(to);
            if (!File.Exists(from)) throw new ArgumentException("no preset " + name);
            if (RelativePathOf(to).Length == 0) throw new ArgumentException("PRESET_MOVE needs a destination");
            if (File.Exists(dest)) throw new ArgumentException("a preset " + to + " already exists");
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            File.Move(from, dest);
            DeleteFile(from + ".meta"); // Unity makes new ones for the moved files
            if (File.Exists(ThumbnailOf(name)))
            {
                File.Move(ThumbnailOf(name), ThumbnailOf(to));
                DeleteFile(ThumbnailOf(name) + ".meta");
            }
        }

        static void DeleteFile(string path)
        {
            if (File.Exists(path)) File.Delete(path);
        }

        static void DeleteWithMeta(string path)
        {
            DeleteFile(path);
            DeleteFile(path + ".meta");
        }

        public bool Captures(LiveParameter p, string scope)
        {
            LiveAccessor a = p.accessor;
            if (a.kind == LiveKind.Trigger || a.readOnly || !p.IsAlive) return false;
            if (a.isTransform && !settings.captureTransforms) return false;
            if (Array.IndexOf(settings.excludeComponents, p.componentName) >= 0) return false;
            if (!LiveTree.IsUnder(p.path, scope)) return false;
            if (scope == "/" || scope.Length == 0)
            {
                bool inRoots = false;
                foreach (string r in settings.roots) if (LiveTree.IsUnder(p.path, r)) { inRoots = true; break; }
                if (!inRoots) return false;
            }
            return true;
        }

        /// <summary>Writes the preset file of the current values under scope. Returns the number of values saved.</summary>
        public int Save(LiveTree tree, string name, string scope)
        {
            scope = NormalizeScope(scope);
            var w = new LiveJsonWriter();
            w.BeginObject();
            w.Break(1); w.Key("format"); w.Value(Format);
            w.Break(1); w.Key("version"); w.Value(1);
            w.Break(1); w.Key("name"); w.Value(name);
            w.Break(1); w.Key("scope"); w.Value(scope);
            w.Break(1); w.Key("saved"); w.Value(DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"));
            w.Break(1); w.Key("values");
            w.BeginObject();
            int count = 0;
            foreach (LiveParameter p in tree.Parameters)
            {
                if (!Captures(p, scope)) continue;
                w.Break(2);
                w.Key(Relative(p.path, scope));
                tree.WriteValue(w, p, true);
                count++;
            }
            w.Raw("\n  "); // no Break here: it would write a trailing comma
            w.EndObject();
            w.Raw('\n');
            w.EndObject();
            w.Raw('\n');
            Directory.CreateDirectory(Path.GetDirectoryName(PathOf(name)));
            File.WriteAllText(PathOf(name), w.ToString());
            return count;
        }

        public sealed class PresetFile
        {
            public string name;
            public string scope;
            public string saved;
            public Dictionary<string, object> values;
        }

        public PresetFile Load(string name)
        {
            string path = PathOf(name);
            if (!File.Exists(path)) return null;
            return Parse(File.ReadAllText(path), name);
        }

        public static PresetFile Parse(string json, string fallbackName)
        {
            var o = LiveJson.Parse(json) as Dictionary<string, object>;
            if (o == null || LiveJson.GetString(o, "format") != Format) throw new FormatException("not an Oxipital preset");
            return new PresetFile
            {
                name = LiveJson.GetString(o, "name", fallbackName),
                scope = NormalizeScope(LiveJson.GetString(o, "scope", "/")),
                saved = LiveJson.GetString(o, "saved", ""),
                values = o.TryGetValue("values", out object v) ? v as Dictionary<string, object> : null,
            };
        }

        public List<PresetFile> List()
        {
            var result = new List<PresetFile>();
            if (!Directory.Exists(FolderPath)) return result;
            foreach (string file in Directory.GetFiles(FolderPath, "*.json", SearchOption.AllDirectories))
            {
                try
                {
                    PresetFile p = Parse(File.ReadAllText(file), Path.GetFileNameWithoutExtension(file));
                    p.name = NameOf(file); // the file's path is what Load takes ("Act 1/Intro")
                    p.values = null;
                    result.Add(p);
                }
                catch (Exception) { /* not a preset */ }
            }
            result.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        /// <summary>Deletes a preset and its thumbnail, or an empty folder (name ending with "/").</summary>
        public bool Delete(string name)
        {
            if (name.EndsWith("/"))
            {
                string dir = Path.Combine(FolderPath, RelativePathOf(name));
                if (RelativePathOf(name).Length == 0 || !Directory.Exists(dir)) return false;
                // Unity writes a .meta next to everything in StreamingAssets (Editor): those do not count
                foreach (string entry in Directory.GetFileSystemEntries(dir))
                    if (!entry.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("the folder " + name + " is not empty");
                Directory.Delete(dir, true);
                DeleteFile(dir.TrimEnd(Path.DirectorySeparatorChar, '/') + ".meta");
                return true;
            }
            string path = PathOf(name);
            if (!File.Exists(path)) return false;
            DeleteWithMeta(path);
            DeleteWithMeta(ThumbnailOf(name));
            return true;
        }

        public static string NormalizeScope(string scope)
        {
            if (string.IsNullOrEmpty(scope) || scope == "/") return "/";
            if (scope[0] != '/') scope = "/" + scope;
            return scope.TrimEnd('/');
        }

        /// <summary>Path relative to the scope, starting with "/" ("/" scope: the path itself).</summary>
        public static string Relative(string path, string scope) => scope == "/" ? path : path.Substring(scope.Length);

        public static string Absolute(string relative, string scope)
        {
            if (relative.Length == 0 || relative[0] != '/') relative = "/" + relative;
            return scope == "/" ? relative : scope + relative;
        }
    }

    /// <summary>
    /// Moves the scene to a preset over a time: numeric values are interpolated every frame (eased), discrete ones
    /// (bool, enum, string, gradient, curve) switch at once at switchAt (0 = at the start, 1 = at the end).
    /// Group counts are values like any other: a manager's count ramps, its new groups appear during the transition
    /// and take their preset values as soon as they exist (they fade in with the usual count fade).
    /// A value set by hand (console, MIDI) during the transition leaves the transition.
    /// </summary>
    public sealed class LivePresetPlayer
    {
        sealed class Entry
        {
            public string path;
            public LiveParameter parameter;
            public float[] start;
            public float[] target;
            public object targetObject;
            public object rawJson;
            public bool prepared;
            public bool jump;       // appeared during the transition: goes straight to the target
            public bool done;
        }

        readonly List<Entry> entries = new List<Entry>();
        readonly Dictionary<string, Entry> byPath = new Dictionary<string, Entry>();
        float[] scratch = new float[4];
        float duration, elapsed, switchAt;
        bool smooth;
        /// <summary>Addresses that do not exist yet (groups being created) are looked for this long after the end.</summary>
        const float LateGrace = 2f;

        public bool Active { get; private set; }
        public string PresetName { get; private set; }
        public float Progress => duration > 0 ? Mathf.Clamp01(elapsed / duration) : 1;
        /// <summary>True while some addresses are still missing: the server then checks the structure every frame.</summary>
        public bool WaitingForStructure { get; private set; }

        public int Start(LiveTree tree, LivePresetStore.PresetFile preset, string targetScope, float time, float switchAt, bool smooth)
        {
            Stop();
            string scope = LivePresetStore.NormalizeScope(string.IsNullOrEmpty(targetScope) ? preset.scope : targetScope);
            if (preset.values == null) return 0;

            foreach (KeyValuePair<string, object> kv in preset.values)
            {
                string path = LivePresetStore.Absolute(kv.Key, scope);
                tree.ByPath.TryGetValue(path, out LiveParameter p);
                // An address not there yet (a group still to be created) keeps its raw JSON until it appears
                var e = new Entry { path = path, rawJson = kv.Value };
                if (p != null && !Prepare(e, p, kv.Value)) continue;
                entries.Add(e);
                byPath[path] = e;
            }

            duration = Mathf.Max(0, time);
            this.switchAt = Mathf.Clamp01(switchAt);
            this.smooth = smooth;
            elapsed = 0;
            PresetName = preset.name;
            Active = entries.Count > 0;
            int count = entries.Count; // a transition of 0 s is done (and cleared) by this first step
            Step(tree, 0);
            return count;
        }

        // Fills start and target for a resolved parameter. False when the JSON value does not fit the parameter.
        bool Prepare(Entry e, LiveParameter p, object json)
        {
            LiveAccessor a = p.accessor;
            if (a.kind == LiveKind.Trigger || a.readOnly) return false;
            e.parameter = p;
            e.prepared = true;
            if (a.IsNumeric)
            {
                e.start = new float[a.dims];
                e.target = new float[a.dims];
                if (p.IsAlive) a.read(p.target, e.start, 0);
                Array.Copy(e.start, e.target, a.dims);
                if (!LiveValueCodec.ReadNumeric(json, e.target, 0, a.dims)) return false;
                e.targetObject = null;
            }
            else
            {
                e.targetObject = LiveValueCodec.ReadObject(a.kind, json);
                if (e.targetObject == null) return false;
            }
            return true;
        }

        public void Stop()
        {
            entries.Clear();
            byPath.Clear();
            Active = false;
            WaitingForStructure = false;
        }

        /// <summary>A value set by hand leaves the transition.</summary>
        public void Release(string path)
        {
            if (byPath.TryGetValue(path, out Entry e)) e.done = true;
        }

        /// <summary>After a structure rebuild: parameters are new objects, find them again by path. Addresses that
        /// appear now (new groups) jump to their target.</summary>
        public void Resolve(LiveTree tree)
        {
            foreach (Entry e in entries)
            {
                if (e.done) continue;
                tree.ByPath.TryGetValue(e.path, out LiveParameter p);
                if (p == null) { e.parameter = null; continue; }
                if (!e.prepared)
                {
                    if (!Prepare(e, p, e.rawJson)) e.done = true;
                    else e.jump = true;
                    continue;
                }
                e.parameter = p;
            }
        }

        public void Step(LiveTree tree, float deltaTime)
        {
            if (!Active) return;
            elapsed += deltaTime;
            float t = Progress;
            float k = smooth ? t * t * (3 - 2 * t) : t;
            bool switchDiscrete = t >= switchAt;
            bool missing = false;

            foreach (Entry e in entries)
            {
                if (e.done) continue;
                LiveParameter p = e.parameter;
                if (p == null || !p.IsAlive) { missing = true; continue; }
                LiveAccessor a = p.accessor;
                if (e.jump)
                {
                    if (a.IsNumeric) a.write(p.target, e.target, 0);
                    else a.writeObject(p.target, e.targetObject);
                    e.done = true;
                    continue;
                }
                if (a.IsNumeric)
                {
                    if (a.IsDiscrete)
                    {
                        if (!switchDiscrete) continue;
                        a.write(p.target, e.target, 0);
                        e.done = true;
                        continue;
                    }
                    if (scratch.Length < a.dims) scratch = new float[a.dims];
                    for (int i = 0; i < a.dims; i++) scratch[i] = e.start[i] + (e.target[i] - e.start[i]) * k;
                    a.write(p.target, scratch, 0);
                    if (t >= 1) e.done = true;
                }
                else
                {
                    if (!switchDiscrete) continue;
                    a.writeObject(p.target, e.targetObject);
                    e.done = true;
                }
            }

            WaitingForStructure = missing;
            if (t >= 1 && (!missing || elapsed > duration + LateGrace)) Stop();
        }
    }
}
