using UnityEngine;

namespace Oxipital
{
    /// <summary>
    /// Settings of the video inputs, on the prefab Resources/OxipitalVideoInput (a prefab, not a .asset: this repo stores
    /// *.asset in Git LFS). Holds KlakNDI's NdiResources asset (typed as a plain ScriptableObject, so Core does not depend
    /// on KlakNDI): an NDI receiver created at run time needs it, and Unity only fills it by itself when the component is
    /// added in the Editor.
    /// </summary>
    [AddComponentMenu("")]
    public class VideoInputSettings : MonoBehaviour
    {
        [Tooltip("jp.keijiro.klak.ndi/Runtime/Resource/NdiResources.asset (empty when KlakNDI is not installed).")]
        public ScriptableObject ndiResources;

        static VideoInputSettings instance;

        public static ScriptableObject NdiResources
        {
            get
            {
                if (instance == null)
                {
                    var prefab = Resources.Load<GameObject>("OxipitalVideoInput");
                    if (prefab != null) instance = prefab.GetComponent<VideoInputSettings>();
                }
                return instance != null ? instance.ndiResources : null;
            }
        }
    }
}
