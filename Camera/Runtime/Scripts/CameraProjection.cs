using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace Oxipital
{
    /// <summary>
    /// Projection modes of the main camera, like MapGyver's: Standard (the camera as it is), Dome 180 / Dome 210
    /// (angular fisheye, domemaster), Equirectangular (360 x 180), Cylinder, Room (an immersive room: one image per
    /// wall), Dome Warp (fisheye from a single camera).
    ///
    /// Outside Standard, the source camera is switched off and up to six face cameras (children of it, so they follow
    /// Cinemachine) render the scene in HDR; only the faces the current mode sees are rendered (Dome 180 with no tilt:
    /// 5, the floor face is skipped). After all cameras have rendered, a shader composes them into
    /// <see cref="OutputTexture"/>, which CameraSpoutManager sends over Spout / Syphon instead of its own texture.
    /// Play mode only.
    ///
    /// Each face is a full HDRP render: up to six per frame, the biggest GPU cost of this component. Screen space
    /// effects run per face, so automatic exposure, vignette, lens distortion, depth of field or a wide bloom can show
    /// at the face borders: use a fixed exposure and keep those off in projection scenes. <see cref="seamOverlap"/>
    /// renders the faces slightly wider so filtering does not show a line.
    ///
    /// The source camera being off, one projection camera (the front one when it renders) takes the MainCamera tag
    /// while a mode is on, when the source has it: VFX Graph needs an active camera tagged MainCamera, and it sits at
    /// the same place.
    ///
    /// Dome Warp (like pfc Dome Tools' "DomeWarping (single camera)"): one ordinary perspective camera, placed
    /// <see cref="warpHeight"/> dome radii below the centre of the dome's base and looking up its axis, sees the whole
    /// hemisphere through the base (field of view 2 atan(1 / warpHeight)); the shader then warps that image into the
    /// 180 degree fisheye: each dome direction takes the pixel where the line from that camera to the point of the dome
    /// crosses the base. One render instead of five, and post-processing (bloom, exposure, motion blur...) runs once on
    /// one image, so no seams; but the view is from below the centre (an approximation of the true fisheye: at the
    /// horizon it shows what lies atan(warpHeight) above it) and the horizon is undersampled. Lower warpHeight =
    /// closer to the true fisheye, wider camera, blurrier horizon. 180 degrees only; domeTilt and rotation apply.
    ///
    /// Room (a CAVE): a box room of <see cref="roomWidth"/> x <see cref="roomHeight"/> x <see cref="roomDepth"/>
    /// metres, the source camera standing at <see cref="viewerPosition"/> (metres from the centre of the floor, its
    /// forward = the front wall). Each enabled wall has its own camera with an off-axis frustum fitted exactly to that
    /// wall, so the image is right on the physical wall seen from the viewer's place. The output holds the enabled
    /// walls side by side (left, front, right, back, floor, ceiling), bottom aligned, all at the same pixels per metre;
    /// each wall's own texture is also in <see cref="FaceTextures"/> (index: front, right, back, left, ceiling, floor).
    ///
    /// Test patterns (<see cref="testPattern"/>): Output draws a test card straight into the output, per mode
    /// (Standard: over the camera's image, at its real resolution, on screen or Spout; domes, equirectangular,
    /// cylinder: an azimuth / elevation grid of the scene's directions with FRONT / RIGHT / BACK / LEFT; Room: per
    /// wall, its name, a 1 m grid, border, diagonals and a centre circle). The cameras still render (the MainCamera
    /// tag stays on one of them). Scene puts a lat-long grid sphere around the camera (world aligned, following the
    /// camera's position), so the whole render path (faces, seams, warp) shows; created in Play mode, never saved.
    /// </summary>
    [DefaultExecutionOrder(10000)]
    public class CameraProjection : MonoBehaviour
    {
        // New modes go at the end: Unity and the Chataigne module store the index
        public enum ProjectionMode { Standard, Dome180, Dome210, Equirectangular, Cylinder, Room, DomeWarp }
        // New values go at the end
        public enum TestPattern { Off, Output, Scene }
        // Grid of the Standard and Room test cards. New values go at the end
        public enum PatternUnits { Pixels, Metric }

        public ProjectionMode mode = ProjectionMode.Standard;
        [Tooltip("Output: a test card drawn into the output (per mode). Scene: a grid sphere around the camera, seen through the whole render path.")]
        public TestPattern testPattern = TestPattern.Off;

        [Header("Output")]
        public int outputWidth = 2048;
        // Used only with autoAspect off. Dome: the circle fills the smaller side
        public int outputHeight = 2048;
        // On: the height follows the width at the mode's own ratio (dome 1:1, equirectangular 2:1, cylinder from its
        // angle and vertical field of view, room from the walls), so the image is never stretched
        public bool autoAspect = true;
        // Size of each face render. 1024 matches a 2048 dome 180 at its centre. Room: walls follow the output instead
        public int faceResolution = 1024;

        [Header("Dome")]
        // 0 = zenith straight up (planetarium, the front at the bottom of the image), 90 = looking forward
        [Range(0, 90)]
        public float domeTilt = 0;

        [Header("Dome Warp")]
        // Distance of the single camera below the dome's base, in dome radii (pfc Dome Tools' default: 0.4)
        [Range(0.05f, 2f)]
        public float warpHeight = 0.4f;
        // Size of the single camera's square render. Its centre is sharper than the output, its horizon blurrier
        public int warpResolution = 2048;

        [Header("Cylinder")]
        [Range(10, 360)]
        public float cylinderAngle = 360;
        [Range(10, 150)]
        public float cylinderVerticalFov = 60;

        [Header("Room")]
        // Size of the room in metres: width (left to right), height, depth (front to back)
        [Min(0.1f)] public float roomWidth = 5f;
        [Min(0.1f)] public float roomHeight = 3f;
        [Min(0.1f)] public float roomDepth = 5f;
        // Where the camera stands, in metres from the centre of the floor: x right, y up (eye height), z forward
        public Vector3 viewerPosition = new Vector3(0f, 1.6f, 0f);
        public bool frontWall = true;
        public bool leftWall = true;
        public bool rightWall = true;
        public bool backWall = true;
        public bool floor = false;
        public bool ceiling = false;

        [Header("Test Card (Standard, Room)")]
        [Tooltip("Grid and sizes of the Output test card in Standard and Room: in pixels, or in metres (Standard: from Screen Width; Room: from the room's size).")]
        public PatternUnits patternUnits = PatternUnits.Pixels;
        [Tooltip("Pixels: side of a grid square in pixels. 0 = automatic (Standard: 32 squares in the height; Room: 16 in the tallest wall).")]
        [Min(0)] public int gridPixels = 0;
        [Tooltip("Metric: side of a grid square in metres (the blue lines mark every metre).")]
        [Min(0.01f)] public float gridMetres = 0.25f;
        [Tooltip("Standard, Metric: physical width of the screen or projected image, in metres (the height follows the image's ratio).")]
        [Min(0.01f)] public float screenWidth = 4f;
        [OSCQuery.DoNotExpose]
        [Tooltip("Logo on the Standard and Room test cards (white on transparent or on black). Empty: the package's Gamgie logo.")]
        public Texture2D logo;

        [Header("Common")]
        // Spins the dome image around its centre; turns the equirectangular and cylinder images (where the seam is)
        [Range(-180, 180)]
        public float rotation = 0;
        // Extra field of view of each face (degrees), against seams from texture filtering
        [Range(0, 10)]
        public float seamOverlap = 2;

        [OSCQuery.DoNotExpose]
        [Tooltip("The camera to project. Empty: the camera on this GameObject.")]
        public Camera sourceCamera;
        [OSCQuery.DoNotExpose]
        public Shader shader;
        [OSCQuery.DoNotExpose]
        public RenderTextureFormat outputFormat = RenderTextureFormat.ARGB32;
        [OSCQuery.DoNotExpose]
        public RenderTextureFormat faceFormat = RenderTextureFormat.ARGBHalf;

        /// <summary>The composed image while a projection mode is on (null in Standard).</summary>
        public RenderTexture OutputTexture => m_active ? m_output : null;

        /// <summary>True while a mode other than Standard is rendering.</summary>
        public bool IsActive => m_active;

        /// <summary>The face renders (front, right, back, left, up, down); a face the mode does not see is not
        /// rendered. Room: each wall's image (front, right, back, left, ceiling, floor), at its own size.</summary>
        public IReadOnlyList<RenderTexture> FaceTextures => m_faceTextures;

        public const int FaceCount = 6;

        // Face directions in the rig frame; same table as the shader. Room walls use the same indices
        static readonly Vector3[] s_faceForward = { Vector3.forward, Vector3.right, Vector3.back, Vector3.left, Vector3.up, Vector3.down };
        static readonly Vector3[] s_faceUp = { Vector3.up, Vector3.up, Vector3.up, Vector3.up, Vector3.back, Vector3.forward };
        static readonly string[] s_faceNames = { "Front", "Right", "Back", "Left", "Up", "Down" };
        static readonly string[] s_wallNames = { "FRONT", "RIGHT", "BACK", "LEFT", "CEILING", "FLOOR" };
        // Order of the walls in the Room output, left to right
        static readonly int[] s_roomOrder = { 3, 0, 1, 2, 5, 4 };

        static readonly int s_modeId = Shader.PropertyToID("_Mode");
        static readonly int s_apertureId = Shader.PropertyToID("_Aperture");
        static readonly int s_tiltId = Shader.PropertyToID("_Tilt");
        static readonly int s_rotationId = Shader.PropertyToID("_Rotation");
        static readonly int s_cylinderAngleId = Shader.PropertyToID("_CylinderAngle");
        static readonly int s_cylinderHalfHeightId = Shader.PropertyToID("_CylinderHalfHeight");
        static readonly int s_faceUVScaleId = Shader.PropertyToID("_FaceUVScale");
        static readonly int s_outputAspectId = Shader.PropertyToID("_OutputAspect");
        static readonly int s_outputSizeId = Shader.PropertyToID("_OutputSize");
        static readonly int s_warpHeightId = Shader.PropertyToID("_WarpHeight");
        static readonly int s_warpTexId = Shader.PropertyToID("_WarpTex");
        static readonly int s_testPatternId = Shader.PropertyToID("_TestPattern");
        static readonly int s_roomCellId = Shader.PropertyToID("_RoomCell");
        static readonly int s_roomSizeId = Shader.PropertyToID("_RoomSize");
        static readonly int s_cardTexId = Shader.PropertyToID("_CardTex");
        static readonly int s_cardModeId = Shader.PropertyToID("_CardMode");
        static readonly int s_cardCellId = Shader.PropertyToID("_CardCell");
        static readonly int s_cardMajorId = Shader.PropertyToID("_CardMajor");
        static readonly int s_logoTexId = Shader.PropertyToID("_LogoTex");
        const string DefaultLogo = "OxipitalGamgieLogo"; // Camera/Runtime/Resources
        static readonly int[] s_faceIds =
        {
            Shader.PropertyToID("_Face0"), Shader.PropertyToID("_Face1"), Shader.PropertyToID("_Face2"),
            Shader.PropertyToID("_Face3"), Shader.PropertyToID("_Face4"), Shader.PropertyToID("_Face5"),
        };

        readonly Camera[] m_faceCameras = new Camera[FaceCount];
        readonly RenderTexture[] m_faceTextures = new RenderTexture[FaceCount];
        readonly bool[] m_faceNeeded = new bool[FaceCount];
        readonly Vector2Int[] m_faceSize = new Vector2Int[FaceCount];
        readonly Vector4[] m_roomCells = new Vector4[FaceCount];
        RenderTexture m_output;
        Material m_material;
        CommandBuffer m_command;
        bool m_active;
        bool m_sourceWasEnabled;
        int m_firstFace = -1;
        Camera m_mainCamera;    // the projection camera holding the MainCamera tag, if any
        bool m_sourceIsMain;
        Camera m_warpCamera;    // Dome Warp's single camera
        RenderTexture m_warpTexture;
        bool m_roomProjection;  // face cameras use the Room's off-axis matrices

        // Parameters the face selection, the room layout and the labels were computed for
        State m_state;
        bool m_stateValid;
        bool m_labelsDirty = true;
        Vector2Int m_labelSize;

        // Test patterns
        readonly PatternText m_text = new PatternText();
        GameObject m_sceneSphere;
        Material m_sceneMaterial;
        RenderTexture m_sceneTexture;
        // Standard and Room test card: drawn once into m_card when a parameter or the size changes
        readonly PatternCard m_cardText = new PatternCard();
        RenderTexture m_card;
        Material m_cardMaterial;
        CardKey m_cardKey;
        bool m_cardValid;
        int m_roomVersion;
        Texture2D m_defaultLogo;

        struct CardKey
        {
            public ProjectionMode mode;
            public PatternUnits units;
            public int w, h, gridPx, room, logo;
            public float gridM, screenW;

            public bool Same(in CardKey o) =>
                mode == o.mode && units == o.units && w == o.w && h == o.h && gridPx == o.gridPx && room == o.room
                && logo == o.logo && gridM == o.gridM && screenW == o.screenW;
        }

        struct State
        {
            public ProjectionMode mode;
            public float tilt, rot, cylAngle, cylFov, overlap, warpHeight, roomW, roomH, roomD;
            public Vector3 viewer;
            public int walls, outW, outH, faceRes;

            public bool Same(in State o) =>
                mode == o.mode && tilt == o.tilt && rot == o.rot && cylAngle == o.cylAngle && cylFov == o.cylFov
                && overlap == o.overlap && warpHeight == o.warpHeight && roomW == o.roomW && roomH == o.roomH
                && roomD == o.roomD && viewer == o.viewer && walls == o.walls && outW == o.outW && outH == o.outH
                && faceRes == o.faceRes;
        }

        void OnEnable()
        {
            if (sourceCamera == null)
                sourceCamera = GetComponent<Camera>();
            RenderPipelineManager.endContextRendering += OnEndContextRendering;
            RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
            Font.textureRebuilt += OnFontRebuilt;
        }

        void OnDisable()
        {
            RenderPipelineManager.endContextRendering -= OnEndContextRendering;
            RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;
            Font.textureRebuilt -= OnFontRebuilt;
            Deactivate();
            for (int i = 0; i < FaceCount; i++)
            {
                if (m_faceCameras[i] != null)
                    Destroy(m_faceCameras[i].gameObject);
                m_faceCameras[i] = null;
            }
            if (m_warpCamera != null)
                Destroy(m_warpCamera.gameObject);
            m_warpCamera = null;
            DestroyScenePattern();
            ReleaseCard();
            if (m_cardMaterial != null)
                Destroy(m_cardMaterial);
            m_cardMaterial = null;
            m_cardText.Dispose();
            if (m_material != null)
                Destroy(m_material);
            m_material = null;
            m_command?.Release();
            m_command = null;
        }

        void OnFontRebuilt(Font font)
        {
            if (font == PatternText.Font)
            {
                m_labelsDirty = true;
                m_cardValid = false;
                if (m_sceneTexture != null)
                    m_sceneTexture.Release(); // redrawn with the new glyph places
            }
        }

        // After Cinemachine has moved the source camera (LateUpdate); the faces are its children
        void LateUpdate()
        {
            if (!Application.isPlaying)
                return;

            UpdateScenePattern();
            if (testPattern != TestPattern.Output || (mode != ProjectionMode.Standard && mode != ProjectionMode.Room))
                ReleaseCard();

            if (mode == ProjectionMode.Standard || sourceCamera == null || !EnsureMaterial())
            {
                Deactivate();
                // Standard: the card is drawn over the source camera's image (OnEndCameraRendering), at its size
                if (mode == ProjectionMode.Standard && testPattern == TestPattern.Output && sourceCamera != null && EnsureMaterial())
                    UpdateCard(sourceCamera.pixelWidth, sourceCamera.pixelHeight);
                return;
            }

            if (!m_active)
            {
                m_sourceWasEnabled = sourceCamera.enabled;
                m_sourceIsMain = sourceCamera.CompareTag("MainCamera");
                m_active = true;
                m_stateValid = false;
            }
            sourceCamera.enabled = false;

            bool warp = mode == ProjectionMode.DomeWarp;
            bool room = mode == ProjectionMode.Room;
            EnsureFaces();
            UpdateState();
            if (!EnsureTextures())
                return;
            if (warp)
            {
                UpdateWarpCamera();
                UpdateMainCamera(m_warpCamera);
            }
            else
            {
                if (m_warpCamera != null && m_warpCamera.enabled)
                    m_warpCamera.enabled = false;
                UpdateMainCamera(m_firstFace < 0 ? null : m_faceCameras[m_faceNeeded[0] ? 0 : m_firstFace]);
            }

            if (m_roomProjection != room)
            {
                m_roomProjection = room;
                if (!room)
                {
                    for (int i = 0; i < FaceCount; i++)
                        m_faceCameras[i].ResetProjectionMatrix();
                }
            }

            float faceFov = 90f + seamOverlap;
            for (int i = 0; i < FaceCount; i++)
            {
                Camera c = m_faceCameras[i];
                bool on = m_faceNeeded[i] && !warp;
                if (c.enabled != on)
                    c.enabled = on;
                if (!on)
                    continue;
                c.nearClipPlane = sourceCamera.nearClipPlane;
                c.farClipPlane = sourceCamera.farClipPlane;
                c.cullingMask = sourceCamera.cullingMask;
                if (room)
                    SetWallProjection(c, i);
                else
                {
                    c.fieldOfView = faceFov;
                    c.aspect = 1f;
                }
            }

            int height = OutputHeight;
            float aspect = (float)outputWidth / height;
            if (m_labelsDirty || m_labelSize.x != outputWidth || m_labelSize.y != height)
            {
                BuildLabels(outputWidth, height);
                m_labelSize = new Vector2Int(outputWidth, height);
                m_labelsDirty = false;
            }
            if (room && testPattern == TestPattern.Output)
                UpdateCard(outputWidth, height);
            if (m_card != null)
                m_material.SetTexture(s_cardTexId, m_card);
            m_material.SetInt(s_modeId, (int)mode);
            m_material.SetInt(s_testPatternId, testPattern == TestPattern.Output ? 1 : 0);
            m_material.SetFloat(s_apertureId, (mode == ProjectionMode.Dome210 ? 210f : 180f) * Mathf.Deg2Rad);
            m_material.SetFloat(s_tiltId, domeTilt * Mathf.Deg2Rad);
            m_material.SetFloat(s_rotationId, rotation * Mathf.Deg2Rad);
            m_material.SetFloat(s_cylinderAngleId, cylinderAngle * Mathf.Deg2Rad);
            m_material.SetFloat(s_cylinderHalfHeightId, Mathf.Tan(cylinderVerticalFov * 0.5f * Mathf.Deg2Rad));
            m_material.SetFloat(s_faceUVScaleId, 1f / Mathf.Tan(faceFov * 0.5f * Mathf.Deg2Rad));
            m_material.SetFloat(s_outputAspectId, aspect);
            m_material.SetVector(s_outputSizeId, new Vector4(outputWidth, height, 0, 0));
            m_material.SetFloat(s_warpHeightId, warpHeight);
            m_material.SetVectorArray(s_roomCellId, m_roomCells);
            // Bound every frame: a reimport of the shader resets the material's textures (the output went flat grey)
            for (int i = 0; i < FaceCount; i++)
                if (m_faceTextures[i] != null)
                    m_material.SetTexture(s_faceIds[i], m_faceTextures[i]);
            if (m_warpTexture != null)
                m_material.SetTexture(s_warpTexId, m_warpTexture);
            PatternText.BindFont(m_material);
            m_material.SetVector(s_roomSizeId, new Vector4(roomWidth, roomHeight, roomDepth, 0));
        }

        // Dome Warp: one camera below the dome's base, looking up the dome's axis (domeTilt, same frame as the shader)
        void UpdateWarpCamera()
        {
            if (m_warpCamera == null)
                m_warpCamera = CreateCamera("Projection Warp");
            if (m_warpTexture == null || m_warpTexture.width != warpResolution || m_warpTexture.format != faceFormat)
            {
                m_warpCamera.targetTexture = null;
                Release(ref m_warpTexture);
                m_warpTexture = new RenderTexture(warpResolution, warpResolution, 0, faceFormat)
                {
                    name = "Oxipital Projection Warp",
                    hideFlags = HideFlags.DontSave,
                    wrapMode = TextureWrapMode.Clamp,
                };
                m_warpTexture.Create();
                m_warpCamera.targetTexture = m_warpTexture;
                m_material.SetTexture(s_warpTexId, m_warpTexture);
            }

            float b = (90f - domeTilt) * Mathf.Deg2Rad;
            float cb = Mathf.Cos(b), sb = Mathf.Sin(b);
            var axis = new Vector3(0f, sb, cb); // the dome's zenith in the rig frame
            var up = new Vector3(0f, cb, -sb);  // the image's up (fisheye y before rotation)
            Transform t = m_warpCamera.transform;
            t.localRotation = Quaternion.LookRotation(axis, up);
            // The camera stays where the source is: only directions count, the dome radius is arbitrary
            t.localPosition = Vector3.zero;

            m_warpCamera.fieldOfView = 2f * Mathf.Atan(1f / Mathf.Max(0.01f, warpHeight)) * Mathf.Rad2Deg;
            m_warpCamera.aspect = 1f;
            m_warpCamera.nearClipPlane = sourceCamera.nearClipPlane;
            m_warpCamera.farClipPlane = sourceCamera.farClipPlane;
            m_warpCamera.cullingMask = sourceCamera.cullingMask;
            if (!m_warpCamera.enabled)
                m_warpCamera.enabled = true;
        }

        // Room: an off-axis frustum from the viewer through the wall's rectangle
        void SetWallProjection(Camera c, int wall)
        {
            if (!WallFrustum(wall, out float xMin, out float xMax, out float yMin, out float yMax, out float dist))
                return;
            float near = c.nearClipPlane;
            float k = near / dist;
            c.aspect = (xMax - xMin) / (yMax - yMin);
            c.projectionMatrix = Matrix4x4.Frustum(xMin * k, xMax * k, yMin * k, yMax * k, near, c.farClipPlane);
        }

        // The wall's rectangle in its camera's frame (x right, y up) and its distance from the viewer, in metres.
        // False when the viewer is not inside the room in front of it.
        bool WallFrustum(int wall, out float xMin, out float xMax, out float yMin, out float yMax, out float dist)
        {
            Vector3 f = s_faceForward[wall];
            Vector3 u = s_faceUp[wall];
            Vector3 r = Vector3.Cross(u, f);
            var half = new Vector3(roomWidth * 0.5f, roomHeight * 0.5f, roomDepth * 0.5f);
            Vector3 centre = new Vector3(0f, roomHeight * 0.5f, 0f) - viewerPosition; // room centre from the viewer
            dist = Vector3.Dot(centre, f) + Mathf.Abs(Vector3.Dot(half, f));
            // The wall's extent along r and u (r and u are room axes, so the box's half size along them)
            float cx = Vector3.Dot(centre, r), cy = Vector3.Dot(centre, u);
            float hx = Mathf.Abs(Vector3.Dot(half, r)), hy = Mathf.Abs(Vector3.Dot(half, u));
            xMin = cx - hx; xMax = cx + hx; yMin = cy - hy; yMax = cy + hy;
            float near = sourceCamera != null ? sourceCamera.nearClipPlane : 0.01f;
            return dist > near * 1.01f && hx > 0f && hy > 0f;
        }

        // Size of a wall in metres, as it shows in its image (width, height)
        Vector2 WallSize(int wall)
        {
            switch (wall)
            {
                case 0: case 2: return new Vector2(roomWidth, roomHeight);
                case 1: case 3: return new Vector2(roomDepth, roomHeight);
                default: return new Vector2(roomWidth, roomDepth);
            }
        }

        bool WallEnabled(int wall)
        {
            switch (wall)
            {
                case 0: return frontWall;
                case 1: return rightWall;
                case 2: return backWall;
                case 3: return leftWall;
                case 4: return ceiling;
                default: return floor;
            }
        }

        int WallMask
        {
            get
            {
                int m = 0;
                for (int i = 0; i < FaceCount; i++)
                    if (WallEnabled(i)) m |= 1 << i;
                return m;
            }
        }

        // Room layout: the enabled walls side by side at the same density. Sum of widths and largest height (metres)
        void RoomExtent(out float sumWidth, out float maxHeight)
        {
            sumWidth = 0f;
            maxHeight = 0f;
            for (int k = 0; k < FaceCount; k++)
            {
                int w = s_roomOrder[k];
                if (!WallEnabled(w))
                    continue;
                Vector2 s = WallSize(w);
                sumWidth += s.x;
                maxHeight = Mathf.Max(maxHeight, s.y);
            }
        }

        // After every camera of the frame has rendered: compose the faces into the output
        void OnEndContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            if (!m_active || m_output == null || m_material == null)
                return;
            Camera rendered = mode == ProjectionMode.DomeWarp ? m_warpCamera : (m_firstFace < 0 ? null : m_faceCameras[m_firstFace]);
            // Only the context that rendered our cameras (the Scene view renders in another one)
            if (rendered == null || !rendered.enabled || !cameras.Contains(rendered))
                return;

            m_command ??= new CommandBuffer { name = "Oxipital Camera Projection" };
            m_command.Clear();
            m_command.SetRenderTarget(m_output);
            m_command.DrawProcedural(Matrix4x4.identity, m_material, 0, MeshTopology.Triangles, 3);
            context.ExecuteCommandBuffer(m_command);
            context.Submit();
        }

        // Standard with the Output test pattern: the card is drawn over the source camera's image, at its resolution
        void OnEndCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (mode != ProjectionMode.Standard || testPattern != TestPattern.Output || camera != sourceCamera
                || !Application.isPlaying || m_material == null || m_card == null)
                return;

            m_material.SetInt(s_modeId, 0);
            m_material.SetTexture(s_cardTexId, m_card);

            m_command ??= new CommandBuffer { name = "Oxipital Camera Projection" };
            m_command.Clear();
            if (camera.targetTexture != null)
                m_command.SetRenderTarget(camera.targetTexture);
            else
                m_command.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            m_command.SetViewport(camera.pixelRect);
            m_command.DrawProcedural(Matrix4x4.identity, m_material, 0, MeshTopology.Triangles, 3);
            context.ExecuteCommandBuffer(m_command);
            context.Submit();
        }

        void Deactivate()
        {
            if (!m_active)
                return;
            m_active = false;
            m_firstFace = -1;
            m_stateValid = false;
            m_labelsDirty = true;
            UpdateMainCamera(null);

            for (int i = 0; i < FaceCount; i++)
            {
                if (m_faceCameras[i] != null)
                {
                    m_faceCameras[i].enabled = false;
                    m_faceCameras[i].targetTexture = null;
                }
                Release(ref m_faceTextures[i]);
            }
            if (m_warpCamera != null)
            {
                m_warpCamera.enabled = false;
                m_warpCamera.targetTexture = null;
            }
            Release(ref m_warpTexture);
            Release(ref m_output);

            if (sourceCamera != null)
                sourceCamera.enabled = m_sourceWasEnabled;
        }

        // Height of the output: outputHeight, or the width at the mode's ratio with autoAspect
        int OutputHeight
        {
            get
            {
                if (!autoAspect)
                    return outputHeight;
                float ratio;
                switch (mode)
                {
                    case ProjectionMode.Equirectangular: ratio = 2f; break;
                    case ProjectionMode.Room:
                        RoomExtent(out float sumWidth, out float maxHeight);
                        ratio = maxHeight > 0f ? sumWidth / maxHeight : 1f;
                        break;
                    case ProjectionMode.Cylinder:
                        ratio = cylinderAngle * Mathf.Deg2Rad / (2f * Mathf.Tan(cylinderVerticalFov * 0.5f * Mathf.Deg2Rad));
                        break;
                    default: ratio = 1f; break;
                }
                return Mathf.Clamp(Mathf.RoundToInt(outputWidth / ratio), 1, 16384);
            }
        }

        // Gives the MainCamera tag to one projection camera (null: none), so VFX Graph still finds an active main camera
        void UpdateMainCamera(Camera camera)
        {
            if (!m_sourceIsMain)
                camera = null;
            if (camera == m_mainCamera)
                return;
            if (m_mainCamera != null)
                m_mainCamera.gameObject.tag = "Untagged";
            m_mainCamera = camera;
            if (camera != null)
                camera.gameObject.tag = "MainCamera";
        }

        bool EnsureMaterial()
        {
            if (m_material != null)
                return true;
            if (shader == null)
                shader = Shader.Find("Hidden/Oxipital/CameraProjection");
            if (shader == null || !shader.isSupported)
            {
                Debug.LogError("CameraProjection: the shader Hidden/Oxipital/CameraProjection is missing or not supported.", this);
                enabled = false;
                return false;
            }
            m_material = new Material(shader) { hideFlags = HideFlags.DontSave };
            m_labelsDirty = true;
            return true;
        }

        void EnsureFaces()
        {
            for (int i = 0; i < FaceCount; i++)
            {
                if (m_faceCameras[i] != null)
                    continue;
                Camera c = CreateCamera("Projection Face " + s_faceNames[i]);
                c.transform.localRotation = Quaternion.LookRotation(s_faceForward[i], s_faceUp[i]);
                m_faceCameras[i] = c;
            }
        }

        // A disabled square camera like the source (HDRP settings copied), child of it so it follows Cinemachine
        Camera CreateCamera(string name)
        {
            HDAdditionalCameraData sourceData = sourceCamera.GetComponent<HDAdditionalCameraData>();
            var go = new GameObject(name) { hideFlags = HideFlags.DontSave };
            go.SetActive(false);
            Camera c = go.AddComponent<Camera>();
            c.CopyFrom(sourceCamera); // also moves it onto the source and copies its layer
            go.transform.SetParent(sourceCamera.transform, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            c.targetTexture = null;
            c.orthographic = false;
            c.usePhysicalProperties = false;
            c.aspect = 1f;
            c.depth = sourceCamera.depth - 1;
            c.enabled = false;

            if (!go.TryGetComponent(out HDAdditionalCameraData data))
                data = go.AddComponent<HDAdditionalCameraData>();
            if (sourceData != null)
                sourceData.CopyTo(data);

            go.tag = "Untagged";
            go.SetActive(true);
            return c;
        }

        bool EnsureTextures()
        {
            int height = OutputHeight;
            if (outputWidth <= 0 || height <= 0 || faceResolution <= 0)
                return false;

            if (m_output == null || m_output.width != outputWidth || m_output.height != height || m_output.format != outputFormat)
            {
                Release(ref m_output);
                m_output = new RenderTexture(outputWidth, height, 0, outputFormat)
                {
                    name = "Oxipital Projection Output",
                    hideFlags = HideFlags.DontSave,
                };
                m_output.Create();
            }

            bool warp = mode == ProjectionMode.DomeWarp;
            if (!warp && m_warpTexture != null)
            {
                if (m_warpCamera != null)
                    m_warpCamera.targetTexture = null;
                Release(ref m_warpTexture);
            }
            if (warp && warpResolution <= 0)
                return false;

            for (int i = 0; i < FaceCount; i++)
            {
                RenderTexture t = m_faceTextures[i];
                bool needed = m_faceNeeded[i] && !warp;
                Vector2Int size = m_faceSize[i];
                if (t != null && (!needed || t.width != size.x || t.height != size.y || t.format != faceFormat))
                {
                    // Not rendered by this mode, or another size: free it
                    m_faceCameras[i].targetTexture = null;
                    Release(ref m_faceTextures[i]);
                    t = null;
                }
                if (t == null && needed)
                {
                    t = new RenderTexture(size.x, size.y, 0, faceFormat)
                    {
                        name = "Oxipital Projection " + (mode == ProjectionMode.Room ? s_wallNames[i] : s_faceNames[i]),
                        hideFlags = HideFlags.DontSave,
                        wrapMode = TextureWrapMode.Clamp,
                    };
                    t.Create();
                    m_faceTextures[i] = t;
                    m_faceCameras[i].targetTexture = t;
                    m_material.SetTexture(s_faceIds[i], t);
                }
            }
            return true;
        }

        // Recomputes the faces the mode sees, their sizes and the room layout, only when a parameter changed
        void UpdateState()
        {
            int height = OutputHeight;
            var s = new State
            {
                mode = mode, tilt = domeTilt, rot = rotation, cylAngle = cylinderAngle, cylFov = cylinderVerticalFov,
                overlap = seamOverlap, warpHeight = warpHeight, roomW = roomWidth, roomH = roomHeight, roomD = roomDepth,
                viewer = viewerPosition, walls = WallMask, outW = outputWidth, outH = height, faceRes = faceResolution,
            };
            if (m_stateValid && s.Same(m_state))
                return;
            m_state = s;
            m_stateValid = true;
            m_labelsDirty = true;
            m_roomVersion++;

            for (int i = 0; i < FaceCount; i++)
            {
                m_faceNeeded[i] = mode == ProjectionMode.Equirectangular;
                m_faceSize[i] = new Vector2Int(faceResolution, faceResolution);
                m_roomCells[i] = Vector4.zero;
            }

            if (mode == ProjectionMode.Room)
                LayoutRoom(outputWidth, height);
            else if (mode != ProjectionMode.Equirectangular && mode != ProjectionMode.DomeWarp)
            {
                float aspect = (float)outputWidth / height;
                // A face is kept if a sample falls within 50 degrees of its axis (5 more than its edge),
                // so the gaps between samples (about 3 degrees) never leave a hole
                float limit = Mathf.Tan(50f * Mathf.Deg2Rad);
                const int grid = 64;
                for (int y = 0; y <= grid; y++)
                {
                    for (int x = 0; x <= grid; x++)
                    {
                        if (!Direction(new Vector2((float)x / grid, (float)y / grid), aspect, out Vector3 d))
                            continue;
                        for (int f = 0; f < FaceCount; f++)
                        {
                            if (m_faceNeeded[f])
                                continue;
                            Vector3 forward = s_faceForward[f];
                            Vector3 up = s_faceUp[f];
                            float z = Vector3.Dot(d, forward);
                            if (z <= 0)
                                continue;
                            Vector3 right = Vector3.Cross(up, forward);
                            if (Mathf.Abs(Vector3.Dot(d, right)) <= limit * z && Mathf.Abs(Vector3.Dot(d, up)) <= limit * z)
                                m_faceNeeded[f] = true;
                        }
                    }
                }
            }

            m_firstFace = -1;
            for (int i = 0; i < FaceCount; i++)
            {
                if (m_faceNeeded[i] && m_firstFace < 0)
                    m_firstFace = i;
            }
        }

        // Room: places the enabled walls side by side in the output (uv rectangles) and sizes their textures
        void LayoutRoom(int width, int height)
        {
            RoomExtent(out float sumWidth, out float maxHeight);
            if (sumWidth <= 0f || maxHeight <= 0f)
                return;
            float ppm = Mathf.Min(width / sumWidth, height / maxHeight); // pixels per metre
            float x = 0f;
            for (int k = 0; k < FaceCount; k++)
            {
                int w = s_roomOrder[k];
                if (!WallEnabled(w))
                    continue;
                Vector2 size = WallSize(w);
                float x0 = x, x1 = x + size.x * ppm;
                x = x1;
                if (!WallFrustum(w, out _, out _, out _, out _, out _))
                    continue; // the viewer stands on or outside that wall: nothing to show
                m_faceNeeded[w] = true;
                m_faceSize[w] = new Vector2Int(Mathf.Clamp(Mathf.RoundToInt(size.x * ppm), 1, 8192),
                                               Mathf.Clamp(Mathf.RoundToInt(size.y * ppm), 1, 8192));
                m_roomCells[w] = new Vector4(x0 / width, 0f, x1 / width, size.y * ppm / height);
            }
        }

        // Same math as the shader: output uv (0..1) -> direction in the rig frame. False outside the dome circle.
        bool Direction(Vector2 uv, float aspect, out Vector3 d)
        {
            float rot = rotation * Mathf.Deg2Rad;
            switch (mode)
            {
                case ProjectionMode.Equirectangular:
                {
                    float lon = (uv.x - 0.5f) * 2f * Mathf.PI + rot;
                    float lat = (uv.y - 0.5f) * Mathf.PI;
                    d = new Vector3(Mathf.Cos(lat) * Mathf.Sin(lon), Mathf.Sin(lat), Mathf.Cos(lat) * Mathf.Cos(lon));
                    return true;
                }
                case ProjectionMode.Cylinder:
                {
                    float lon = (uv.x - 0.5f) * cylinderAngle * Mathf.Deg2Rad + rot;
                    float halfHeight = Mathf.Tan(cylinderVerticalFov * 0.5f * Mathf.Deg2Rad);
                    d = new Vector3(Mathf.Sin(lon), (uv.y - 0.5f) * 2f * halfHeight, Mathf.Cos(lon));
                    return true;
                }
                default:
                {
                    Vector2 p = (uv - new Vector2(0.5f, 0.5f)) * 2f;
                    if (aspect > 1f) p.x *= aspect;
                    else p.y /= aspect;
                    float r = p.magnitude;
                    if (r > 1f)
                    {
                        d = Vector3.zero;
                        return false;
                    }
                    float theta = r * Aperture * 0.5f;
                    float phi = Mathf.Atan2(p.y, p.x) + rot;
                    float s = Mathf.Sin(theta);
                    d = new Vector3(s * Mathf.Cos(phi), s * Mathf.Sin(phi), Mathf.Cos(theta));
                    float b = Mathf.PI * 0.5f - domeTilt * Mathf.Deg2Rad;
                    float cb = Mathf.Cos(b), sb = Mathf.Sin(b);
                    d = new Vector3(d.x, d.y * cb + d.z * sb, -d.y * sb + d.z * cb);
                    return true;
                }
            }
        }

        float Aperture => (mode == ProjectionMode.Dome210 ? 210f : 180f) * Mathf.Deg2Rad;

        // Inverse of Direction: where a direction of the rig frame lands in the output (uv). False if it does not.
        bool UV(Vector3 d, float aspect, out Vector2 uv)
        {
            d.Normalize();
            float rot = rotation * Mathf.Deg2Rad;
            switch (mode)
            {
                case ProjectionMode.Equirectangular:
                {
                    float lon = Mathf.Repeat(Mathf.Atan2(d.x, d.z) - rot + Mathf.PI, 2f * Mathf.PI) - Mathf.PI;
                    uv = new Vector2(lon / (2f * Mathf.PI) + 0.5f, Mathf.Asin(Mathf.Clamp(d.y, -1f, 1f)) / Mathf.PI + 0.5f);
                    return true;
                }
                case ProjectionMode.Cylinder:
                {
                    float lon = Mathf.Repeat(Mathf.Atan2(d.x, d.z) - rot + Mathf.PI, 2f * Mathf.PI) - Mathf.PI;
                    float horizontal = new Vector2(d.x, d.z).magnitude;
                    float halfHeight = Mathf.Tan(cylinderVerticalFov * 0.5f * Mathf.Deg2Rad);
                    uv = new Vector2(lon / (cylinderAngle * Mathf.Deg2Rad) + 0.5f,
                                     horizontal > 1e-4f ? d.y / horizontal / (2f * halfHeight) + 0.5f : -1f);
                    // A full circle: the back lands on the seam (uv.x 0 or 1, either side of it by rounding)
                    return (cylinderAngle >= 359.9f || (uv.x >= 0f && uv.x <= 1f)) && uv.y >= 0f && uv.y <= 1f;
                }
                default:
                {
                    float b = Mathf.PI * 0.5f - domeTilt * Mathf.Deg2Rad;
                    float cb = Mathf.Cos(b), sb = Mathf.Sin(b);
                    var l = new Vector3(d.x, d.y * cb - d.z * sb, d.y * sb + d.z * cb); // undo the tilt
                    float theta = Mathf.Acos(Mathf.Clamp(l.z, -1f, 1f));
                    float r = theta / (Aperture * 0.5f);
                    float phi = Mathf.Atan2(l.y, l.x) - rot;
                    var p = new Vector2(Mathf.Cos(phi), Mathf.Sin(phi)) * r;
                    if (aspect > 1f) p.x /= aspect;
                    else p.y *= aspect;
                    uv = p * 0.5f + new Vector2(0.5f, 0.5f);
                    return r <= 1f;
                }
            }
        }

        // ---- Test pattern labels (rebuilt only when the mode, a parameter or the output size changes) ----

        static readonly Color s_front = new Color(1f, 0.35f, 0.3f);
        static readonly Color s_right = new Color(0.4f, 1f, 0.4f);
        static readonly Color s_back = new Color(0.45f, 0.6f, 1f);
        static readonly Color s_left = new Color(1f, 0.9f, 0.3f);
        static readonly Color[] s_wallColors = { s_front, s_right, s_back, s_left, new Color(0.4f, 1f, 1f), new Color(1f, 0.5f, 1f) };

        void BuildLabels(int width, int height)
        {
            if (m_material == null || !m_text.Begin())
                return;
            float aspect = (float)width / height;
            float line = 1f / height; // one pixel in uv height

            // Standard and Room draw the test card (BuildCard), not these labels
            if (mode != ProjectionMode.Standard && mode != ProjectionMode.Room)
            {
                // Scene directions (rig frame): front, right, back, left just above the horizon (domes: 17 degrees,
                // so the label stays inside the circle), zenith
                bool dome = mode != ProjectionMode.Equirectangular && mode != ProjectionMode.Cylinder;
                float lift = dome ? 0.3f : 0.12f;
                AddDirectionLabel("FRONT", new Vector3(0f, lift, 1f), aspect, s_front);
                AddDirectionLabel("RIGHT", new Vector3(1f, lift, 0f), aspect, s_right);
                AddDirectionLabel("BACK", new Vector3(0f, lift, -1f), aspect, s_back);
                AddDirectionLabel("LEFT", new Vector3(-1f, lift, 0f), aspect, s_left);
                AddDirectionLabel("ZENITH", new Vector3(0f, 1f, 0.12f), aspect, Color.white);
                if (mode == ProjectionMode.Equirectangular)
                    AddDirectionLabel("NADIR", new Vector3(0f, -1f, 0.12f), aspect, Color.white);
                // Elevations along the front-right diagonal
                for (int e = 0; e <= 60; e += 30)
                {
                    float a = e * Mathf.Deg2Rad;
                    var d = new Vector3(Mathf.Cos(a) * 0.7071f, Mathf.Sin(a), Mathf.Cos(a) * 0.7071f);
                    float h = mode == ProjectionMode.Cylinder ? 0.06f : mode == ProjectionMode.Equirectangular ? 0.03f : 0.022f;
                    if (UV(d, aspect, out Vector2 uv))
                        m_text.Add(e + "°", uv + new Vector2(0f, h * 0.6f), h, aspect, Color.white, 0.5f, false);
                }
                string name = mode == ProjectionMode.Dome180 ? "DOME 180" : mode == ProjectionMode.Dome210 ? "DOME 210"
                    : mode == ProjectionMode.DomeWarp ? "DOME WARP" : mode == ProjectionMode.Equirectangular ? "EQUIRECTANGULAR" : "CYLINDER";
                float infoHeight = Mathf.Max(0.025f, 14f * line);
                m_text.Add(name + "   " + width + " x " + height, new Vector2(0.01f, 1f - infoHeight * 1.2f), infoHeight, aspect, Color.white, 0f, true);
            }
            m_text.Apply(m_material);
        }

        void AddDirectionLabel(string label, Vector3 d, float aspect, Color color)
        {
            if (UV(d, aspect, out Vector2 uv))
            {
                float h = mode == ProjectionMode.Equirectangular ? 0.045f : mode == ProjectionMode.Cylinder ? 0.09f : 0.035f;
                AddWrapped(label, uv, h, aspect, color);
            }
        }

        // A label on a 360 degree image: also drawn one width over when it crosses the left or right edge (the seam)
        void AddWrapped(string label, Vector2 uv, float height, float aspect, Color color)
        {
            m_text.Add(label, uv, height, aspect, color, 0.5f, true);
            bool wraps = mode == ProjectionMode.Equirectangular || (mode == ProjectionMode.Cylinder && cylinderAngle >= 359.9f);
            if (!wraps)
                return;
            if (uv.x < 0.2f) m_text.Add(label, uv + Vector2.right, height, aspect, color, 0.5f, true);
            else if (uv.x > 0.8f) m_text.Add(label, uv - Vector2.right, height, aspect, color, 0.5f, true);
        }

        // ---- Standard and Room test card (Output pattern): background pass, text and logo meshes, drawn into m_card
        // only when the mode, a parameter or the size changes; each frame only copies it ----

        Texture2D CardLogo
        {
            get
            {
                if (logo != null)
                    return logo;
                if (m_defaultLogo == null)
                    m_defaultLogo = Resources.Load<Texture2D>(DefaultLogo);
                return m_defaultLogo;
            }
        }

        bool Metric => patternUnits == PatternUnits.Metric;

        // Grid lines between blue (major) lines: every metre in metric, every 8 squares in pixels
        int CardMajor => Metric ? Mathf.Max(1, Mathf.RoundToInt(1f / gridMetres)) : 8;

        void UpdateCard(int w, int h)
        {
            if (w <= 0 || h <= 0)
                return;
            Texture2D cardLogo = CardLogo;
            var key = new CardKey
            {
                mode = mode, units = patternUnits, w = w, h = h, gridPx = gridPixels, gridM = gridMetres,
                screenW = screenWidth, room = mode == ProjectionMode.Room ? m_roomVersion : 0,
                logo = cardLogo != null ? cardLogo.GetInstanceID() : 0,
            };
            if (m_cardValid && key.Same(m_cardKey) && m_card != null && m_card.IsCreated())
                return;
            m_cardKey = key;
            m_cardValid = true;

            m_cardText.Begin();
            float cell = mode == ProjectionMode.Room ? BuildRoomCard(w, h) : BuildStandardCard(w, h);
            Mesh mesh = m_cardText.Build(new Vector2(w, h), cardLogo);

            if (m_card == null || m_card.width != w || m_card.height != h || m_card.format != outputFormat)
            {
                ReleaseCard();
                m_card = new RenderTexture(w, h, 0, outputFormat) { name = "Oxipital Projection Test Card", hideFlags = HideFlags.DontSave };
            }
            if (!m_card.IsCreated())
                m_card.Create();
            if (m_cardMaterial == null)
                m_cardMaterial = new Material(m_material.shader) { hideFlags = HideFlags.DontSave };
            m_cardMaterial.SetInt(s_cardModeId, mode == ProjectionMode.Room ? 1 : 0);
            m_cardMaterial.SetVector(s_outputSizeId, new Vector4(w, h, 0, 0));
            m_cardMaterial.SetFloat(s_cardCellId, cell);
            m_cardMaterial.SetFloat(s_cardMajorId, CardMajor);
            m_cardMaterial.SetVectorArray(s_roomCellId, m_roomCells);
            PatternText.BindFont(m_cardMaterial);
            m_cardMaterial.SetTexture(s_logoTexId, cardLogo != null ? cardLogo : Texture2D.blackTexture);

            var cmd = new CommandBuffer { name = "Oxipital Projection Test Card" };
            cmd.SetRenderTarget(m_card);
            cmd.ClearRenderTarget(false, true, Color.black);
            cmd.DrawProcedural(Matrix4x4.identity, m_cardMaterial, 1, MeshTopology.Triangles, 3);
            cmd.DrawMesh(mesh, Matrix4x4.identity, m_cardMaterial, 0, 2);
            cmd.DrawMesh(mesh, Matrix4x4.identity, m_cardMaterial, 1, 3);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
        }

        void ReleaseCard()
        {
            Release(ref m_card);
            m_cardValid = false;
        }

        // Standard: the card of Gamgie's 16:9 test card. Returns the side of a grid square in pixels
        float BuildStandardCard(int w, int h)
        {
            float ppm = w / screenWidth; // pixels per metre (metric)
            float cell = Metric ? gridMetres * ppm : (gridPixels > 0 ? gridPixels : h / 32f);
            cell = Mathf.Max(cell, 4f);
            float cx = w * 0.5f, cy = h * 0.5f;
            int halfCols = Mathf.FloorToInt(cx / cell + 1e-3f), halfRows = Mathf.FloorToInt(cy / cell + 1e-3f);

            m_cardText.Text("Oxipital", new Vector2(cx, h * 0.833f), h * 0.075f, Color.white);
            string ratio = ((float)w / h).ToString("0.00") + ":1";
            if (Metric)
            {
                m_cardText.Text(Metres(w / ppm) + " x " + Metres(h / ppm), new Vector2(cx, h * 0.715f), h * 0.04f, Color.white);
                m_cardText.Text(ratio + "    " + w + "px x " + h + "px", new Vector2(cx, h * 0.64f), h * 0.034f, Color.white);
                m_cardText.Text(halfCols * 2 + " x " + halfRows * 2 + " full squares of " + Metres(gridMetres), new Vector2(cx, h * 0.565f), h * 0.034f, Color.white);
            }
            else
            {
                m_cardText.Text(w + "px x " + h + "px", new Vector2(cx, h * 0.715f), h * 0.04f, Color.white);
                m_cardText.Text(ratio, new Vector2(cx, h * 0.64f), h * 0.04f, Color.white);
                m_cardText.Text(halfCols * 2 + " x " + halfRows * 2 + " full squares of " + cell.ToString("0.##") + "px", new Vector2(cx, h * 0.565f), h * 0.034f, Color.white);
            }
            m_cardText.Logo(new Vector2(cx, h * 0.14f), h * 0.19f, w * 0.6f);

            // Column numbers along the top and bottom, row letters along the sides (A up from the centre, a down)
            float small = Mathf.Clamp(cell * 0.2f, 7f, 16f);
            float top = h - 4f - small * 0.5f, bottom = 4f + small * 0.5f;
            for (int k = 1; k <= halfCols; k++)
            {
                string n = Metric ? Metres(k * gridMetres, true) : k.ToString();
                float dx = (k - 0.5f) * cell;
                m_cardText.Text(n, new Vector2(cx + dx, top), small, Color.white);
                m_cardText.Text(n, new Vector2(cx + dx, bottom), small, Color.white);
                m_cardText.Text("-" + n, new Vector2(cx - dx, top), small, Color.white);
                m_cardText.Text("-" + n, new Vector2(cx - dx, bottom), small, Color.white);
            }
            for (int k = 1; k <= halfRows; k++)
            {
                float dy = (k - 0.5f) * cell;
                if (cy + dy > h - small * 2.5f)
                    continue; // the row of the column numbers
                string upper = RowName(k), lower = upper.ToLowerInvariant();
                m_cardText.Text(upper, new Vector2(5f, cy + dy), small, Color.white, 0f);
                m_cardText.Text(upper, new Vector2(w - 5f, cy + dy), small, Color.white, 1f);
                m_cardText.Text(lower, new Vector2(5f, cy - dy), small, Color.white, 0f);
                m_cardText.Text(lower, new Vector2(w - 5f, cy - dy), small, Color.white, 1f);
            }
            return cell;
        }

        // Room: one card per wall in the output's layout. Returns the side of a grid square in pixels
        float BuildRoomCard(int w, int h)
        {
            float ppm = 0f, tallest = 0f;
            for (int i = 0; i < FaceCount; i++)
            {
                Vector4 c = m_roomCells[i];
                if (c.z <= c.x)
                    continue;
                ppm = (c.z - c.x) * w / WallSize(i).x;
                tallest = Mathf.Max(tallest, (c.w - c.y) * h);
            }
            float cell = Metric ? gridMetres * ppm : (gridPixels > 0 ? gridPixels : tallest / 16f);
            cell = Mathf.Max(cell, 4f);
            string grid = "grid " + (Metric ? Metres(gridMetres) : cell.ToString("0.##") + "px");

            for (int i = 0; i < FaceCount; i++)
            {
                Vector4 c = m_roomCells[i];
                if (c.z <= c.x)
                    continue;
                float x0 = c.x * w, y0 = c.y * h, ww = (c.z - c.x) * w, wh = (c.w - c.y) * h;
                float cx = x0 + ww * 0.5f;
                float cap = Mathf.Min(wh * 0.09f, ww * 0.07f);
                Vector2 m = WallSize(i);
                string metres = Metres(m.x) + " x " + Metres(m.y);
                string pixels = Mathf.RoundToInt(ww) + "px x " + Mathf.RoundToInt(wh) + "px";
                m_cardText.Text(s_wallNames[i], new Vector2(cx, y0 + wh * 0.8f), cap, s_wallColors[i], 0.5f, true);
                m_cardText.Text(Metric ? metres : pixels, new Vector2(cx, y0 + wh * 0.67f), cap * 0.5f, Color.white, 0.5f, true);
                m_cardText.Text((Metric ? pixels : metres) + "    " + grid, new Vector2(cx, y0 + wh * 0.585f), cap * 0.32f, Color.white, 0.5f, true);
                m_cardText.Logo(new Vector2(cx, y0 + wh * 0.155f), wh * 0.16f, ww * 0.7f);
            }
            return cell;
        }

        // 2.25 -> "2.25m", 0.25 -> "25cm"; short: no unit
        static string Metres(float m, bool shortForm = false)
        {
            if (m < 1f && !shortForm)
                return (m * 100f).ToString("0.#") + "cm";
            return m.ToString("0.##") + (shortForm ? "" : "m");
        }

        // 1 -> A ... 26 -> Z, 27 -> AA
        static string RowName(int k)
        {
            string s = "";
            while (k > 0)
            {
                k--;
                s = (char)('A' + k % 26) + s;
                k /= 26;
            }
            return s;
        }

        // ---- Scene test pattern: a lat-long grid sphere around the camera ----

        void UpdateScenePattern()
        {
            if (testPattern != TestPattern.Scene || sourceCamera == null)
            {
                DestroyScenePattern();
                return;
            }
            if (!EnsureMaterial())
                return;
            if (m_sceneSphere == null)
                CreateScenePattern();
            if (m_sceneTexture != null && !m_sceneTexture.IsCreated())
                DrawSceneTexture();

            Transform t = m_sceneSphere.transform;
            t.position = sourceCamera.transform.position;
            t.rotation = Quaternion.identity;
            float radius = Mathf.Clamp(sourceCamera.farClipPlane * 0.5f, sourceCamera.nearClipPlane * 4f, 500f);
            t.localScale = new Vector3(radius, radius, radius);
        }

        void CreateScenePattern()
        {
            m_sceneSphere = new GameObject("Projection Test Sphere") { hideFlags = HideFlags.DontSave };
            int mask = sourceCamera.cullingMask;
            int layer = sourceCamera.gameObject.layer;
            if ((mask & (1 << layer)) == 0)
            {
                for (layer = 0; layer < 32 && (mask & (1 << layer)) == 0; layer++) { }
                if (layer == 32) layer = 0;
            }
            m_sceneSphere.layer = layer;
            m_sceneSphere.AddComponent<MeshFilter>().sharedMesh = InsideSphere();
            var renderer = m_sceneSphere.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;

            m_sceneTexture = new RenderTexture(4096, 2048, 0, RenderTextureFormat.ARGB32)
            {
                name = "Oxipital Projection Test Sphere",
                hideFlags = HideFlags.DontSave,
                useMipMap = true,
                autoGenerateMips = true,
                wrapModeU = TextureWrapMode.Repeat,
                wrapModeV = TextureWrapMode.Clamp,
                anisoLevel = 4,
            };
            DrawSceneTexture();

            // Emissive with exposure weight 0: the same brightness whatever the scene's exposure
            m_sceneMaterial = new Material(Shader.Find("HDRP/Unlit")) { hideFlags = HideFlags.DontSave };
            m_sceneMaterial.SetColor("_UnlitColor", Color.black);
            m_sceneMaterial.SetTexture("_EmissiveColorMap", m_sceneTexture);
            m_sceneMaterial.SetColor("_EmissiveColor", Color.white);
            m_sceneMaterial.SetFloat("_EmissiveExposureWeight", 0f);
            m_sceneMaterial.EnableKeyword("_EMISSIVE_COLOR_MAP");
            HDMaterial.ValidateMaterial(m_sceneMaterial);
            renderer.sharedMaterial = m_sceneMaterial;
        }

        // The equirectangular pattern (rotation 0, scene labels) drawn once into the sphere's texture
        void DrawSceneTexture()
        {
            if (!m_sceneTexture.IsCreated())
                m_sceneTexture.Create();
            var drawer = new Material(m_material) { hideFlags = HideFlags.DontSave };
            ProjectionMode saveMode = mode;
            float saveRotation = rotation;
            mode = ProjectionMode.Equirectangular;
            rotation = 0f;
            if (m_text.Begin())
            {
                float aspect = 2f;
                string[] names = { "FRONT +Z", "RIGHT +X", "BACK -Z", "LEFT -X" };
                Vector3[] dirs = { Vector3.forward, Vector3.right, Vector3.back, Vector3.left };
                Color[] colors = { s_front, s_right, s_back, s_left };
                for (int i = 0; i < 4; i++)
                {
                    for (int e = -60; e <= 60; e += 60)
                    {
                        float a = e * Mathf.Deg2Rad;
                        Vector3 d = dirs[i] * Mathf.Cos(a) + Vector3.up * Mathf.Sin(a);
                        if (UV(d + Vector3.up * 0.06f, aspect, out Vector2 uv))
                            AddWrapped(e == 0 ? names[i] : names[i] + "  " + e + "°", uv, e == 0 ? 0.035f : 0.025f, aspect, colors[i]);
                    }
                }
                if (UV(new Vector3(0f, 1f, 0.15f), aspect, out Vector2 z)) m_text.Add("UP +Y", z, 0.04f, aspect, Color.white, 0.5f, true);
                if (UV(new Vector3(0f, -1f, 0.15f), aspect, out Vector2 n)) m_text.Add("DOWN -Y", n, 0.04f, aspect, Color.white, 0.5f, true);
                m_text.Apply(drawer);
            }
            mode = saveMode;
            rotation = saveRotation;
            m_labelsDirty = true; // the shared text arrays were used: rebuild the output's labels

            drawer.SetInt(s_modeId, (int)ProjectionMode.Equirectangular);
            drawer.SetInt(s_testPatternId, 1);
            drawer.SetFloat(s_rotationId, 0f);
            drawer.SetFloat(s_outputAspectId, 2f);
            drawer.SetVector(s_outputSizeId, new Vector4(m_sceneTexture.width, m_sceneTexture.height, 0, 0));
            var cmd = new CommandBuffer { name = "Oxipital Projection Test Sphere" };
            cmd.SetRenderTarget(m_sceneTexture);
            cmd.DrawProcedural(Matrix4x4.identity, drawer, 0, MeshTopology.Triangles, 3);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
            Destroy(drawer);
        }

        // A unit sphere seen from inside, uv = equirectangular (same convention as the shader, rotation 0)
        static Mesh InsideSphere()
        {
            const int lat = 64, lon = 128;
            var vertices = new Vector3[(lat + 1) * (lon + 1)];
            var uvs = new Vector2[vertices.Length];
            var triangles = new int[lat * lon * 6];
            for (int i = 0; i <= lat; i++)
            {
                float a = (-0.5f + (float)i / lat) * Mathf.PI;
                for (int j = 0; j <= lon; j++)
                {
                    float o = (-0.5f + (float)j / lon) * 2f * Mathf.PI;
                    int v = i * (lon + 1) + j;
                    vertices[v] = new Vector3(Mathf.Cos(a) * Mathf.Sin(o), Mathf.Sin(a), Mathf.Cos(a) * Mathf.Cos(o));
                    uvs[v] = new Vector2((float)j / lon, (float)i / lat);
                }
            }
            int k = 0;
            for (int i = 0; i < lat; i++)
            {
                for (int j = 0; j < lon; j++)
                {
                    int a = i * (lon + 1) + j, b = a + 1, c = a + lon + 1, d = c + 1;
                    // Clockwise seen from inside
                    triangles[k++] = a; triangles[k++] = c; triangles[k++] = d;
                    triangles[k++] = a; triangles[k++] = d; triangles[k++] = b;
                }
            }
            var mesh = new Mesh { name = "Projection Test Sphere", hideFlags = HideFlags.DontSave };
            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 2f);
            return mesh;
        }

        void DestroyScenePattern()
        {
            if (m_sceneSphere != null)
            {
                Destroy(m_sceneSphere.GetComponent<MeshFilter>().sharedMesh);
                Destroy(m_sceneSphere);
            }
            m_sceneSphere = null;
            if (m_sceneMaterial != null)
                Destroy(m_sceneMaterial);
            m_sceneMaterial = null;
            if (m_sceneTexture != null)
            {
                m_sceneTexture.Release();
                Destroy(m_sceneTexture);
            }
            m_sceneTexture = null;
        }

        static void Release(ref RenderTexture texture)
        {
            if (texture == null)
                return;
            texture.Release();
            Destroy(texture);
            texture = null;
        }

        /// <summary>
        /// Text for the test patterns, without a font asset: Unity's built-in font (LegacyRuntime.ttf) is rasterised
        /// into its dynamic texture, and each character becomes a quad (output uv rectangle + glyph uv corners) that
        /// the shader draws. Built only when the labels change.
        /// </summary>
        class PatternText
        {
            public const int MaxGlyphs = 192;
            public const int MaxBoxes = 24;
            const int FontSize = 64;
            const string Characters = " !\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~°";

            static Font s_font;
            public static Font Font => s_font;

            public static Font EnsureFont()
            {
                if (s_font == null)
                    s_font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                return s_font;
            }

            static readonly int s_fontTexId = Shader.PropertyToID("_FontTex");

            // _FontTex is not in the shader's Properties block (Hidden shader), so Material.GetTexture on it logs an
            // error: set it every frame instead of checking it
            public static void BindFont(Material material)
            {
                if (s_font != null && s_font.material != null && s_font.material.mainTexture != null)
                    material.SetTexture(s_fontTexId, s_font.material.mainTexture);
            }
            static readonly int s_glyphCountId = Shader.PropertyToID("_GlyphCount");
            static readonly int s_glyphRectId = Shader.PropertyToID("_GlyphRect");
            static readonly int s_glyphUV0Id = Shader.PropertyToID("_GlyphUV0");
            static readonly int s_glyphUV1Id = Shader.PropertyToID("_GlyphUV1");
            static readonly int s_glyphColorId = Shader.PropertyToID("_GlyphColor");
            static readonly int s_boxCountId = Shader.PropertyToID("_BoxCount");
            static readonly int s_boxRectId = Shader.PropertyToID("_BoxRect");

            readonly Vector4[] m_rect = new Vector4[MaxGlyphs];
            readonly Vector4[] m_uv0 = new Vector4[MaxGlyphs];
            readonly Vector4[] m_uv1 = new Vector4[MaxGlyphs];
            readonly Vector4[] m_color = new Vector4[MaxGlyphs];
            readonly Vector4[] m_box = new Vector4[MaxBoxes];
            int m_count, m_boxCount;

            public bool Begin()
            {
                if (s_font == null)
                    s_font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                if (s_font == null)
                    return false;
                s_font.RequestCharactersInTexture(Characters, FontSize);
                m_count = 0;
                m_boxCount = 0;
                return true;
            }

            /// <param name="anchor">uv of the text's anchor: its baseline middle (align 0.5) or its left end (align 0)</param>
            /// <param name="height">height of a capital letter, in output uv (fraction of the output height)</param>
            public void Add(string text, Vector2 anchor, float height, float aspect, Color color, float align, bool box)
            {
                float width = 0f;
                for (int i = 0; i < text.Length; i++)
                    if (s_font.GetCharacterInfo(text[i], out CharacterInfo ci, FontSize))
                        width += ci.advance;
                // Capital height of LegacyRuntime (Arial) is about 0.72 of the font size
                float scale = height / (FontSize * 0.72f); // uv height per font pixel
                float sx = scale / aspect;
                float x = anchor.x - width * sx * align;
                float baseline = anchor.y - height * 0.5f;

                if (box && m_boxCount < MaxBoxes)
                {
                    float pad = height * 0.35f;
                    m_box[m_boxCount++] = new Vector4(x - pad / aspect, baseline - pad, x + width * sx + pad / aspect, baseline + height + pad);
                }
                for (int i = 0; i < text.Length && m_count < MaxGlyphs; i++)
                {
                    if (!s_font.GetCharacterInfo(text[i], out CharacterInfo ci, FontSize))
                        continue;
                    if (ci.maxX > ci.minX && ci.maxY > ci.minY)
                    {
                        m_rect[m_count] = new Vector4(x + ci.minX * sx, baseline + ci.minY * scale, x + ci.maxX * sx, baseline + ci.maxY * scale);
                        m_uv0[m_count] = new Vector4(ci.uvBottomLeft.x, ci.uvBottomLeft.y, ci.uvBottomRight.x, ci.uvBottomRight.y);
                        m_uv1[m_count] = new Vector4(ci.uvTopLeft.x, ci.uvTopLeft.y, 0f, 0f);
                        m_color[m_count] = color;
                        m_count++;
                    }
                    x += ci.advance * sx;
                }
            }

            public void Apply(Material material)
            {
                material.SetTexture(s_fontTexId, s_font.material.mainTexture);
                material.SetInt(s_glyphCountId, m_count);
                material.SetVectorArray(s_glyphRectId, m_rect);
                material.SetVectorArray(s_glyphUV0Id, m_uv0);
                material.SetVectorArray(s_glyphUV1Id, m_uv1);
                material.SetVectorArray(s_glyphColorId, m_color);
                material.SetInt(s_boxCountId, m_boxCount);
                material.SetVectorArray(s_boxRectId, m_box);
            }
        }

        /// <summary>
        /// Text and logo of the Standard and Room test card, as one mesh in output pixels (submesh 0: label boxes and
        /// glyphs of the built-in font, rasterised at about the size they show, so they stay sharp; submesh 1: logo
        /// quads). Built only when the card changes (allocates then, never per frame).
        /// </summary>
        class PatternCard
        {
            struct Label
            {
                public string text;
                public Vector2 anchor;
                public float cap;
                public Color color;
                public float align;
                public bool box;
                public int size;
            }

            // Font sizes the glyphs are rasterised at: a few steps, so the font texture does not grow without end
            static readonly int[] s_sizes = { 12, 16, 20, 24, 32, 40, 48, 64, 80, 96, 128, 160 };
            static readonly Vector2 s_solid = new Vector2(-1f, -1f); // uv of a plain quad (the shader skips the font)

            readonly List<Label> m_labels = new List<Label>();
            readonly List<Vector4> m_logos = new List<Vector4>();
            readonly List<Vector3> m_positions = new List<Vector3>();
            readonly List<Color> m_colors = new List<Color>();
            readonly List<Vector2> m_uvs = new List<Vector2>();
            readonly List<int> m_glyphs = new List<int>();
            readonly List<int> m_logoTriangles = new List<int>();
            Mesh m_mesh;

            public void Begin()
            {
                m_labels.Clear();
                m_logos.Clear();
            }

            /// <param name="anchor">pixels: the middle of the capitals (align 0.5), or their left (0) or right (1) end</param>
            /// <param name="capHeight">height of a capital letter, in pixels</param>
            public void Text(string text, Vector2 anchor, float capHeight, Color color, float align = 0.5f, bool box = false)
            {
                int wanted = Mathf.CeilToInt(capHeight / 0.72f); // capital height of LegacyRuntime (Arial): 0.72 of the size
                int size = s_sizes[s_sizes.Length - 1];
                foreach (int s in s_sizes)
                {
                    if (s >= wanted)
                    {
                        size = s;
                        break;
                    }
                }
                m_labels.Add(new Label { text = text, anchor = anchor, cap = capHeight, color = color, align = align, box = box, size = size });
            }

            public void Logo(Vector2 centre, float height, float maxWidth) => m_logos.Add(new Vector4(centre.x, centre.y, height, maxWidth));

            public Mesh Build(Vector2 outputSize, Texture logo)
            {
                m_positions.Clear();
                m_colors.Clear();
                m_uvs.Clear();
                m_glyphs.Clear();
                m_logoTriangles.Clear();

                Font font = PatternText.EnsureFont();
                if (font != null)
                {
                    // Every request first: a request can rebuild the font texture and move the glyphs already placed
                    foreach (Label l in m_labels)
                        font.RequestCharactersInTexture(l.text, l.size);
                    foreach (Label l in m_labels)
                        Layout(font, l, outputSize);
                }
                if (logo != null)
                {
                    foreach (Vector4 g in m_logos)
                    {
                        float aspect = (float)logo.width / Mathf.Max(1, logo.height);
                        float hh = Mathf.Min(g.z, g.w / aspect) * 0.5f, hw = hh * aspect;
                        Quad(new Vector2(g.x - hw, g.y - hh), new Vector2(g.x + hw, g.y - hh), new Vector2(g.x - hw, g.y + hh), new Vector2(g.x + hw, g.y + hh),
                            Vector2.zero, Vector2.right, Vector2.up, Vector2.one, Color.white, m_logoTriangles, outputSize);
                    }
                }

                if (m_mesh == null)
                    m_mesh = new Mesh { name = "Projection Test Card", hideFlags = HideFlags.DontSave };
                m_mesh.Clear();
                m_mesh.indexFormat = m_positions.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
                m_mesh.SetVertices(m_positions);
                m_mesh.SetColors(m_colors);
                m_mesh.SetUVs(0, m_uvs);
                m_mesh.subMeshCount = 2;
                m_mesh.SetTriangles(m_glyphs, 0, false);
                m_mesh.SetTriangles(m_logoTriangles, 1, false);
                m_mesh.bounds = new Bounds(new Vector3(0.5f, 0.5f, 0f), new Vector3(4f, 4f, 1f));
                return m_mesh;
            }

            public void Dispose()
            {
                if (m_mesh != null)
                    Destroy(m_mesh);
                m_mesh = null;
            }

            void Layout(Font font, Label l, Vector2 outputSize)
            {
                float scale = l.cap / (l.size * 0.72f); // pixels per font pixel
                float width = 0f;
                foreach (char ch in l.text)
                    if (font.GetCharacterInfo(ch, out CharacterInfo ci, l.size))
                        width += ci.advance;
                width *= scale;
                float x = l.anchor.x - width * l.align;
                float baseline = l.anchor.y - l.cap * 0.5f;

                if (l.box)
                {
                    float pad = l.cap * 0.4f;
                    Vector2 a = new Vector2(x - pad, baseline - pad), b = new Vector2(x + width + pad, baseline + l.cap + pad);
                    Quad(a, new Vector2(b.x, a.y), new Vector2(a.x, b.y), b, s_solid, s_solid, s_solid, s_solid,
                        new Color(0f, 0f, 0f, 0.75f), m_glyphs, outputSize);
                }
                foreach (char ch in l.text)
                {
                    if (!font.GetCharacterInfo(ch, out CharacterInfo ci, l.size))
                        continue;
                    if (ci.maxX > ci.minX && ci.maxY > ci.minY)
                    {
                        float x0 = x + ci.minX * scale, x1 = x + ci.maxX * scale;
                        float y0 = baseline + ci.minY * scale, y1 = baseline + ci.maxY * scale;
                        Quad(new Vector2(x0, y0), new Vector2(x1, y0), new Vector2(x0, y1), new Vector2(x1, y1),
                            ci.uvBottomLeft, ci.uvBottomRight, ci.uvTopLeft, ci.uvTopRight, l.color, m_glyphs, outputSize);
                    }
                    x += ci.advance * scale;
                }
            }

            // Corners in pixels (bottom left, bottom right, top left, top right); stored in output uv
            void Quad(Vector2 bl, Vector2 br, Vector2 tl, Vector2 tr, Vector2 uvBL, Vector2 uvBR, Vector2 uvTL, Vector2 uvTR,
                Color color, List<int> triangles, Vector2 size)
            {
                int v = m_positions.Count;
                m_positions.Add(bl / size);
                m_positions.Add(br / size);
                m_positions.Add(tl / size);
                m_positions.Add(tr / size);
                m_uvs.Add(uvBL);
                m_uvs.Add(uvBR);
                m_uvs.Add(uvTL);
                m_uvs.Add(uvTR);
                for (int i = 0; i < 4; i++)
                    m_colors.Add(color);
                triangles.Add(v); triangles.Add(v + 2); triangles.Add(v + 3);
                triangles.Add(v); triangles.Add(v + 3); triangles.Add(v + 1);
            }
        }
    }
}
