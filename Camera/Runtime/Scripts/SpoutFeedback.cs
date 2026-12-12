using UnityEngine;
using Klak.Spout;
using UnityEngine.UI;

namespace Oxipital
{
    /// <summary>
    /// Shows the Spout / Syphon output on screen: while CameraSpoutManager is on, the main camera renders into its
    /// texture and the Game view would be empty, so this full-screen RawImage (on a Screen Space Overlay canvas,
    /// "Spout Preview", child of "Unity Spout Oxipital" in the Cameras rig) displays that texture. Hidden when the output is off (an empty
    /// RawImage would draw white) and in a full dome. Runs in edit mode too, like CameraSpoutManager.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(RawImage))]
    public class SpoutFeedback : MonoBehaviour
    {
        [Tooltip("The output to show. Empty: the sender's texture (older scenes).")]
        public CameraSpoutManager spoutManager;
        public SpoutSender spout;
        [Tooltip("Play mode: fit the preview in the window at the output's own aspect (black bars), so a dome, an equirectangular or a room output is not stretched. Off: stretched to the RawImage's rect.")]
        public bool keepAspect = true;

        CameraController cameraController;
        RawImage image;
        Vector2 m_fittedFor;

        public void OnEnable()
        {
            image = GetComponent<RawImage>();
            if (!cameraController)
                cameraController = FindFirstObjectByType<CameraController>();
        }

        void LateUpdate()
        {
            if (image == null)
                return;

            Texture texture = null;
            if (cameraController == null || !cameraController.isFullDome)
            {
                if (spoutManager != null)
                    texture = spoutManager.OutputTexture;
                else if (spout != null && spout.isActiveAndEnabled)
                    texture = spout.sourceTexture;
            }

            if (image.texture != texture)
                image.texture = texture;
            bool show = texture != null;
            if (image.enabled != show)
                image.enabled = show;
            if (show && keepAspect && Application.isPlaying)
                FitAspect(texture.width, texture.height);
        }

        // Centred in the parent at the texture's aspect (Play mode only: in edit mode it would change the saved scene)
        void FitAspect(int width, int height)
        {
            RectTransform rect = image.rectTransform;
            var parent = rect.parent as RectTransform;
            if (parent == null || width <= 0 || height <= 0)
                return;
            Vector2 area = parent.rect.size;
            var key = new Vector2(area.x * 100000f + width, area.y * 100000f + height);
            if (key == m_fittedFor)
                return;
            m_fittedFor = key;
            float aspect = (float)width / height;
            Vector2 size = area.x / area.y > aspect ? new Vector2(area.y * aspect, area.y) : new Vector2(area.x, area.x / aspect);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = size;
            rect.localScale = Vector3.one;
            rect.localRotation = Quaternion.identity;
        }

        void OnDisable()
        {
            if (image != null)
            {
                image.texture = null;
                image.enabled = false;
            }
        }
    }
}
