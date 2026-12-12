using UnityEngine;
using Klak.Syphon;
using Klak.Spout;

namespace Oxipital
{
    /// <summary>
    /// Sends the main camera's image to other apps (TouchDesigner, Resolume...): Spout on Windows, Syphon on macOS.
    /// The camera renders into a RenderTexture of width x height (remembered in PlayerPrefs) that the sender shares;
    /// while it is on, the Game view shows nothing (the camera no longer renders to the screen). Off in a full dome
    /// setup (CameraController.isFullDome: the dome rig renders, not the main camera). Disabled, it gives the camera
    /// back to the screen and frees the texture. The texture is never saved in the scene.
    /// While a CameraProjection mode is on (dome, equirectangular...), it sends the projection's output instead
    /// (its own size), and frees its own texture.
    /// </summary>
    [ExecuteInEditMode]
    public class CameraSpoutManager : MonoBehaviour
    {

        #region Public members
        public Klak.Spout.SpoutSender spoutSender;
        public Klak.Syphon.SyphonServer syphonServer;
        public Camera mainCamera;
        public int width;
        public int height;
        public RenderTextureFormat rtFormat;
        // Optional: found in the scene when empty
        public CameraProjection projection;
        #endregion

        #region Private members
        RenderTexture m_renderTexture;
        CameraController m_cameraController;
        bool m_warnedSize;
        Texture m_sentTexture;
        #endregion

        /// <summary>The texture sent while the output is on (null when off): the projection's output while a
        /// projection mode is on, otherwise the texture the camera renders into.</summary>
        public RenderTexture OutputTexture => isActiveAndEnabled ? (ProjectionTexture != null ? ProjectionTexture : m_renderTexture) : null;

        RenderTexture ProjectionTexture => projection != null ? projection.OutputTexture : null;

        static bool IsMac => Application.platform == RuntimePlatform.OSXPlayer || Application.platform == RuntimePlatform.OSXEditor;
        static bool IsWindows => Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor;

        private void OnEnable()
        {
            width = PlayerPrefs.GetInt("SpoutWidth", 1920);
            height = PlayerPrefs.GetInt("SpoutHeight", 1080);

            if (m_cameraController == null)
            {
                m_cameraController = FindFirstObjectByType<CameraController>();
            }
            if (projection == null)
            {
                projection = FindFirstObjectByType<CameraProjection>();
            }

            if (m_cameraController != null && m_cameraController.isFullDome)
            {
                this.enabled = false;
                return;
            }

            // Handle multi platform
            if (syphonServer != null) syphonServer.enabled = IsMac;
            if (spoutSender != null) spoutSender.enabled = IsWindows;
        }

        private void OnDisable()
        {
            if (spoutSender != null) spoutSender.enabled = false;
            if (syphonServer != null) syphonServer.enabled = false;
            m_sentTexture = null;

            // Give the camera back to the screen
            if (mainCamera != null && mainCamera.targetTexture == m_renderTexture)
                mainCamera.targetTexture = null;
            ReleaseTexture();
        }

    	// Update is called once per frame
    	void Update()
        {
            UpdateTexture();
        }

        void UpdateTexture()
        {
            // A projection mode is on: send its output, the main camera is off
            RenderTexture projected = ProjectionTexture;
            if (projected != null)
            {
                if (m_renderTexture != null)
                {
                    if (mainCamera != null && mainCamera.targetTexture == m_renderTexture)
                        mainCamera.targetTexture = null;
                    ReleaseTexture();
                }
                SetSource(projected);
                return;
            }

            if(width <= 0 || height <= 0)
    		{
                if (!m_warnedSize)
                {
                    Debug.LogError("CameraSpoutManager: can't create a render texture of " + width + " x " + height + ".", this);
                    m_warnedSize = true;
                }
                return;
    		}
            m_warnedSize = false;

            // No texture or not a valid one
            if(m_renderTexture == null || width != m_renderTexture.width || height != m_renderTexture.height)
    		{
                if (mainCamera != null && mainCamera.targetTexture == m_renderTexture)
                    mainCamera.targetTexture = null;
                ReleaseTexture();

                m_renderTexture = new RenderTexture(width, height, 16, rtFormat);
                m_renderTexture.name = "Oxipital Spout Output";
                m_renderTexture.hideFlags = HideFlags.DontSave;
                m_renderTexture.Create();

                if (mainCamera != null)
                    mainCamera.targetTexture = m_renderTexture;
            }
            SetSource(m_renderTexture);
        }

        void SetSource(RenderTexture texture)
        {
            if (m_sentTexture == texture)
                return;
            m_sentTexture = texture;

            if (IsMac && syphonServer != null)
                syphonServer.SourceTexture = texture;
            else if (IsWindows && spoutSender != null)
            {
                spoutSender.sourceTexture = texture;
                // Disable and enable again to re-init the plugin
                spoutSender.enabled = false;
                spoutSender.enabled = true;
            }
        }

        void ReleaseTexture()
        {
            if (m_renderTexture == null)
                return;
            m_renderTexture.Release();
            if (Application.isPlaying) Destroy(m_renderTexture);
            else DestroyImmediate(m_renderTexture);
            m_renderTexture = null;
        }

    	private void OnDestroy()
    	{
            PlayerPrefs.SetInt("SpoutWidth", width);
            PlayerPrefs.SetInt("SpoutHeight", height);
        }
    }
}
