using Klak.Ndi;
using Klak.Spout;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Oxipital
{
    /// <summary>Marks a string field holding an NDI source name: Oxipital Live sends the sources seen on the network
    /// (LISTS "ndiSources") and the console shows a dropdown.</summary>
    public class NdiSourceNameAttribute : PropertyAttribute { }

    /// <summary>
    /// Where a video input of the scene comes from: its SpoutReceiver (same machine, e.g. MapGyver2 sending Spout
    /// "Oxipital_InputTexture" or "OxipitalFlow") or an NDI source (another machine on the network). In NDI, the
    /// SpoutReceiver is switched off and an NDI receiver writes into the same texture (the SpoutReceiver's
    /// targetTexture), so whatever reads the input (InputTexture, the optical flow) is unchanged.
    /// Added at Play to every object holding a SpoutReceiver (no scene edit); compiled only when KlakNDI is installed.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Oxipital/Video Input")]
    public class VideoInput : MonoBehaviour
    {
        public enum VideoSource { Spout, Ndi }

        [Header("Video Input")]
        [Tooltip("Spout: this object's SpoutReceiver (same machine). Ndi: the NDI source below (over the network).")]
        public VideoSource source = VideoSource.Spout;
        [Tooltip("NDI source, e.g. \"MACHINE (MapGyver)\".")]
        [NdiSourceName]
        public string ndiName = "";

        SpoutReceiver spout;
        NdiReceiver ndi;
        bool applied;
        VideoSource appliedSource;
        string appliedName;

        void OnEnable()
        {
            spout = GetComponent<SpoutReceiver>();
            applied = false;
        }

        void OnDisable()
        {
            if (spout != null) spout.enabled = true;
            if (ndi != null) ndi.gameObject.SetActive(false);
            applied = false;
        }

        void OnDestroy()
        {
            if (ndi != null) Destroy(ndi.gameObject);
        }

        void Update()
        {
            if (!applied || source != appliedSource || (source == VideoSource.Ndi && ndiName != appliedName)) Apply();
            // The optical flow sets its SpoutReceiver's target texture itself, after a resize too: follow it
            if (ndi != null && spout != null && ndi.targetTexture != spout.targetTexture) ndi.targetTexture = spout.targetTexture;
        }

        void Apply()
        {
            applied = true;
            appliedSource = source;
            appliedName = ndiName;
            bool useNdi = source == VideoSource.Ndi;
            if (spout != null) spout.enabled = !useNdi;
            if (!useNdi)
            {
                if (ndi != null) ndi.gameObject.SetActive(false);
                return;
            }
            if (ndi == null)
            {
                var resources = VideoInputSettings.NdiResources as NdiResources;
                if (resources == null)
                {
                    Debug.LogWarning("Oxipital VideoInput: KlakNDI's NdiResources not found (Resources/OxipitalVideoInput)");
                    return;
                }
                // Inactive until it has its resources: its first Update builds the converter from them
                var go = new GameObject("NDI Receiver") { hideFlags = HideFlags.DontSave };
                go.SetActive(false);
                go.transform.SetParent(transform, false);
                ndi = go.AddComponent<NdiReceiver>();
                ndi.SetResources(resources);
            }
            ndi.ndiName = ndiName ?? "";
            ndi.targetTexture = spout != null ? spout.targetTexture : null;
            ndi.gameObject.SetActive(true);
        }

        // ---------------------------------------------------------------- added to every Spout input at Play

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AttachAtStart()
        {
            Attach();
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => Attach();

        static void Attach()
        {
            foreach (SpoutReceiver receiver in FindObjectsByType<SpoutReceiver>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (receiver.GetComponent<VideoInput>() == null) receiver.gameObject.AddComponent<VideoInput>();
        }
    }
}
