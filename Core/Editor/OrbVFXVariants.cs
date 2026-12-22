using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Oxipital
{
    /// <summary>
    /// The Orb Group qualities (OrbGroup.Quality) need one VFX asset per particle capacity: VFX Graph fixes the capacity
    /// in the asset. OrbVFX.vfx (Good, 2 M) is the only one to edit: OrbVFX_Best.vfx (4 M) and OrbVFX_Ultra.vfx (6 M) are
    /// copies of it with another capacity, written again each time OrbVFX.vfx is imported (saved in the VFX Graph
    /// window), or with the menu Oxipital > Generate OrbVFX Quality Variants. Only where the package can be edited
    /// (a local or embedded package, as in Oxipital-Engine): in a project that installs it from git nothing is written.
    /// Their logic lives in the shared VFX blocks, operators and HLSL files, so those changes reach every copy as they are.
    /// </summary>
    class OrbVFXVariants : AssetPostprocessor
    {
        const string Master = "Packages/com.gamgie.oxipital.core/Runtime/VFX/OrbVFX.vfx";

        static readonly (string path, int capacity)[] Variants =
        {
            ("Packages/com.gamgie.oxipital.core/Runtime/VFX/OrbVFX_Best.vfx", 4000000),
            ("Packages/com.gamgie.oxipital.core/Runtime/VFX/OrbVFX_Ultra.vfx", 6000000),
        };

        static readonly Regex Capacity = new Regex(@"^(\s*capacity:) \d+\s*$", RegexOptions.Multiline);

        static bool scheduled;

        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (scheduled || System.Array.IndexOf(imported, Master) < 0 || !Editable()) return;
            scheduled = true;
            EditorApplication.delayCall += () => { scheduled = false; Generate(false); };
        }

        static bool Editable()
        {
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(Master);
            return info != null && (info.source == UnityEditor.PackageManager.PackageSource.Local || info.source == UnityEditor.PackageManager.PackageSource.Embedded);
        }

        [MenuItem("Oxipital/Generate OrbVFX Quality Variants")]
        static void GenerateFromMenu()
        {
            if (!Editable())
            {
                Debug.LogWarning("Oxipital Core is not a local package here: its OrbVFX variants cannot be written.");
                return;
            }
            Generate(true);
        }

        static void Generate(bool log)
        {
            string master = File.ReadAllText(Path.GetFullPath(Master));
            if (Capacity.Matches(master).Count != 1)
            {
                Debug.LogError("OrbVFX.vfx should have exactly one particle system capacity: variants not written.");
                return;
            }

            foreach (var (path, capacity) in Variants)
            {
                string text = Capacity.Replace(master, m => m.Groups[1].Value + " " + capacity);
                string full = Path.GetFullPath(path);
                if (File.Exists(full) && File.ReadAllText(full) == text) continue;
                File.WriteAllText(full, text);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                if (log) Debug.Log("Oxipital: " + path + " written (capacity " + capacity + ")");
            }
        }
    }
}
