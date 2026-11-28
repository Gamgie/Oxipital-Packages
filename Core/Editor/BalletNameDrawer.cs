using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Oxipital
{
    /// <summary>The master ballet field: a dropdown of the dancer groups in the open scenes, None first.</summary>
    /// <remarks>The groups are searched in the scenes once, then again only when the hierarchy changes or a second
    /// has passed (a manager's count can change without a hierarchy change in Edit mode): searching on every repaint
    /// cost about 8 ms per frame in Play mode with a group selected (the Inspector repaints every frame then).</remarks>
    [CustomPropertyDrawer(typeof(BalletNameAttribute))]
    public class BalletNameDrawer : PropertyDrawer
    {
        const double RefreshInterval = 1.0;

        static readonly List<string> Groups = new List<string>();   // every group name of the open scenes, in order
        static readonly List<string> Names = new List<string>();
        static double nextRefresh = -1;
        static bool hooked;

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            if (property.propertyType != SerializedPropertyType.String)
            {
                EditorGUI.PropertyField(position, property, label);
                return;
            }
            if (!hooked)
            {
                hooked = true;
                EditorApplication.hierarchyChanged += () => nextRefresh = -1;
            }
            if (EditorApplication.timeSinceStartup >= nextRefresh) RefreshGroups();

            Names.Clear();
            Names.Add("None");
            string self = (property.serializedObject.targetObject as Component)?.gameObject.name;
            foreach (var n in Groups)
                if (n != self) Names.Add(n);
            string current = string.IsNullOrEmpty(property.stringValue) ? "None" : property.stringValue;
            if (!Names.Contains(current)) Names.Add(current);    // a group of a scene that is not open
            int index = Names.IndexOf(current);
            EditorGUI.BeginProperty(position, label, property);
            int chosen = EditorGUI.Popup(position, label.text, index, Names.ToArray());
            if (chosen != index) property.stringValue = Names[chosen];
            EditorGUI.EndProperty();
        }

        static void RefreshGroups()
        {
            nextRefresh = EditorApplication.timeSinceStartup + RefreshInterval;
            Groups.Clear();
            foreach (var behaviour in Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID))
            {
                if (!(behaviour is IDancerGroup)) continue;
                string n = behaviour.gameObject.name;
                if (!Groups.Contains(n)) Groups.Add(n);
            }
            // The groups a manager will create in Play mode ("Force Group 1"...), from its count
            AddManaged<OrbManager>("Orb Group");
            AddManaged<StandardForceManager>("Force Group");
            AddManaged<LightManager>("Light Group");
        }

        static void AddManaged<TManager>(string itemName) where TManager : MonoBehaviour
        {
            foreach (var manager in Object.FindObjectsByType<TManager>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var count = new SerializedObject(manager).FindProperty("count");
                int n = Mathf.Max(1, Mathf.CeilToInt(count != null ? count.floatValue : 1f));
                for (int i = 1; i <= n; i++)
                {
                    string name = itemName + " " + i;
                    if (!Groups.Contains(name)) Groups.Add(name);
                }
            }
        }
    }
}
