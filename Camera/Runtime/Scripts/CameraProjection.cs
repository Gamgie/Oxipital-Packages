using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace Oxipital
{
    /// <summary>
    /// Projection modes of the main camera, like MapGyver's: Standard (the camera as it is), Dome 180 / Dome 210
    /// (angular fisheye, domemaster), Equirectangular (360 x 180), Cylinder, Room (the six faces side by side).
    ///
    /// Outside Standard, the source camera is switched off and up to six face cameras (90 degree, square, children of
    /// it, so they follow Cinemachine) render the scene in HDR; only the faces the current mode sees are rendered
    /// (Dome 180 with no tilt: 5, the floor face is skipped). After all cameras have rendered, a shader composes them
    /// into <see cref="OutputTexture"/>, which CameraSpoutManager sends over Spout / Syphon instead of its own
    /// texture. Play mode only.
    ///
    /// Each face is a full HDRP render: up to six per frame, the biggest GPU cost of this component. Screen space
    /// effects run per face, so automatic exposure, vignette, lens distortion, depth of field or a wide bloom can show
    /// at the face borders: use a fixed exposure and keep those off in projection scenes. <see cref="seamOverlap"/>
    /// renders the faces slightly wider so filtering does not show a line.
    ///
    /// The source camera being off, one face camera (the front one when it renders) takes the MainCamera tag while a
    /// mode is on, when the source has it: VFX Graph needs an active camera tagged MainCamera, and it sits at the
    /// same place.
    /// </summary>
    [DefaultExecutionOrder(10000)]
    public class CameraProjection : MonoBehaviour
    {
        // New modes go at the end: Unity and the Chataigne module store the index
        public enum ProjectionMode { Standard, Dome180, Dome210, Equirectangular, Cylinder, Room }

        public ProjectionMode mode = ProjectionMode.Standard;

        [Header("Output")]
        public int outputWidth = 2048;
        // Used only with autoAspect off. Dome: the circle fills the smaller side
        public int outputHeight = 2048;
        // On: the height follows the width at the mode's own ratio (dome 1:1, equirectangular 2:1, room 3:2,
        // cylinder from its angle and vertical field of view), so the image is never stretched
        public bool autoAspect = true;
        // Size of each face render. 1024 matches a 2048 dome 180 at its centre
        public int faceResolution = 1024;

        [Header("Dome")]
        // 0 = zenith straight up (planetarium, the front at the bottom of the image), 90 = looking forward
        [Range(0, 90)]
        public float domeTilt = 0;

        [Header("Cylinder")]
        [Range(10, 360)]
        public float cylinderAngle = 360;
        [Range(10, 150)]
        public float cylinderVerticalFov = 60;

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

        /// <summary>The face renders (front, right, back, left, up, down); a face the mode does not see is not rendered.</summary>
        public IReadOnlyList<RenderTexture> FaceTextures => m_faceTextures;

        public const int FaceCount = 6;

        // Face directions in the rig frame; same table as the shader
        static readonly Vector3[] s_faceForward = { Vector3.forward, Vector3.right, Vector3.back, Vector3.left, Vector3.up, Vector3.down };
        static readonly Vector3[] s_faceUp = { Vector3.up, Vector3.up, Vector3.up, Vector3.up, Vector3.back, Vector3.forward };
        static readonly string[] s_faceNames = { "Front", "Right", "Back", "Left", "Up", "Down" };

        static readonly int s_modeId = Shader.PropertyToID("_Mode");
        static readonly int s_apertureId = Shader.PropertyToID("_Aperture");
        static readonly int s_tiltId = Shader.PropertyToID("_Tilt");
        static readonly int s_rotationId = Shader.PropertyToID("_Rotation");
        static readonly int s_cylinderAngleId = Shader.PropertyToID("_CylinderAngle");
        static readonly int s_cylinderHalfHeightId = Shader.PropertyToID("_CylinderHalfHeight");
        static readonly int s_faceUVScaleId = Shader.PropertyToID("_FaceUVScale");
        static readonly int s_outputAspectId = Shader.PropertyToID("_OutputAspect");
        static readonly int[] s_faceIds =
        {
            Shader.PropertyToID("_Face0"), Shader.PropertyToID("_Face1"), Shader.PropertyToID("_Face2"),
            Shader.PropertyToID("_Face3"), Shader.PropertyToID("_Face4"), Shader.PropertyToID("_Face5"),
        };

        readonly Camera[] m_faceCameras = new Camera[FaceCount];
        readonly RenderTexture[] m_faceTextures = new RenderTexture[FaceCount];
        readonly bool[] m_faceNeeded = new bool[FaceCount];
        RenderTexture m_output;
        Material m_material;
        CommandBuffer m_command;
        bool m_active;
        bool m_sourceWasEnabled;
        int m_firstFace = -1;
        int m_mainFace = -1;
        bool m_sourceIsMain;

        // Parameters the face selection was computed for
        ProjectionMode m_neededMode = (ProjectionMode)(-1);
        float m_neededTilt, m_neededRotation, m_neededCylinderAngle, m_neededCylinderFov, m_neededAspect, m_neededOverlap;

        void OnEnable()
        {
            if (sourceCamera == null)
                sourceCamera = GetComponent<Camera>();
            RenderPipelineManager.endContextRendering += OnEndContextRendering;
        }

        void OnDisable()
        {
            RenderPipelineManager.endContextRendering -= OnEndContextRendering;
            Deactivate();
            for (int i = 0; i < FaceCount; i++)
            {
                if (m_faceCameras[i] != null)
                    Destroy(m_faceCameras[i].gameObject);
                m_faceCameras[i] = null;
            }
            if (m_material != null)
                Destroy(m_material);
            m_material = null;
            m_command?.Release();
            m_command = null;
        }

        // After Cinemachine has moved the source camera (LateUpdate); the faces are its children
        void LateUpdate()
        {
            if (!Application.isPlaying)
                return;

            if (mode == ProjectionMode.Standard || sourceCamera == null || !EnsureMaterial())
            {
                Deactivate();
                return;
            }

            if (!m_active)
            {
                m_sourceWasEnabled = sourceCamera.enabled;
                m_sourceIsMain = sourceCamera.CompareTag("MainCamera");
                m_active = true;
                m_neededMode = (ProjectionMode)(-1);
            }
            sourceCamera.enabled = false;

            EnsureFaces();
            if (!EnsureTextures())
                return;
            UpdateNeededFaces();
            UpdateMainFace(m_faceNeeded[0] ? 0 : m_firstFace);

            float faceFov = 90f + seamOverlap;
            for (int i = 0; i < FaceCount; i++)
            {
                Camera c = m_faceCameras[i];
                bool on = m_faceNeeded[i];
                if (c.enabled != on)
                    c.enabled = on;
                if (!on)
                    continue;
                c.fieldOfView = faceFov;
                c.nearClipPlane = sourceCamera.nearClipPlane;
                c.farClipPlane = sourceCamera.farClipPlane;
                c.cullingMask = sourceCamera.cullingMask;
            }

            float aspect = (float)outputWidth / OutputHeight;
            m_material.SetInt(s_modeId, (int)mode);
            m_material.SetFloat(s_apertureId, (mode == ProjectionMode.Dome210 ? 210f : 180f) * Mathf.Deg2Rad);
            m_material.SetFloat(s_tiltId, domeTilt * Mathf.Deg2Rad);
            m_material.SetFloat(s_rotationId, rotation * Mathf.Deg2Rad);
            m_material.SetFloat(s_cylinderAngleId, cylinderAngle * Mathf.Deg2Rad);
            m_material.SetFloat(s_cylinderHalfHeightId, Mathf.Tan(cylinderVerticalFov * 0.5f * Mathf.Deg2Rad));
            m_material.SetFloat(s_faceUVScaleId, 1f / Mathf.Tan(faceFov * 0.5f * Mathf.Deg2Rad));
            m_material.SetFloat(s_outputAspectId, aspect);
        }

        // After every camera of the frame has rendered: compose the faces into the output
        void OnEndContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            if (!m_active || m_output == null || m_firstFace < 0 || m_material == null)
                return;
            // Only the context that rendered our faces (the Scene view renders in another one)
            if (!cameras.Contains(m_faceCameras[m_firstFace]))
                return;

            m_command ??= new CommandBuffer { name = "Oxipital Camera Projection" };
            m_command.Clear();
            m_command.SetRenderTarget(m_output);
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
            UpdateMainFace(-1);

            for (int i = 0; i < FaceCount; i++)
            {
                if (m_faceCameras[i] != null)
                {
                    m_faceCameras[i].enabled = false;
                    m_faceCameras[i].targetTexture = null;
                }
                Release(ref m_faceTextures[i]);
            }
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
                    case ProjectionMode.Room: ratio = 1.5f; break;
                    case ProjectionMode.Cylinder:
                        ratio = cylinderAngle * Mathf.Deg2Rad / (2f * Mathf.Tan(cylinderVerticalFov * 0.5f * Mathf.Deg2Rad));
                        break;
                    default: ratio = 1f; break;
                }
                return Mathf.Max(1, Mathf.RoundToInt(outputWidth / ratio));
            }
        }

        // Gives the MainCamera tag to one face camera (-1: none), so VFX Graph still finds an active main camera
        void UpdateMainFace(int face)
        {
            if (!m_sourceIsMain)
                face = -1;
            if (face == m_mainFace)
                return;
            if (m_mainFace >= 0 && m_faceCameras[m_mainFace] != null)
                m_faceCameras[m_mainFace].gameObject.tag = "Untagged";
            m_mainFace = face;
            if (face >= 0 && m_faceCameras[face] != null)
                m_faceCameras[face].gameObject.tag = "MainCamera";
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
            return true;
        }

        void EnsureFaces()
        {
            HDAdditionalCameraData sourceData = sourceCamera.GetComponent<HDAdditionalCameraData>();
            for (int i = 0; i < FaceCount; i++)
            {
                if (m_faceCameras[i] != null)
                    continue;

                var go = new GameObject("Projection Face " + s_faceNames[i]) { hideFlags = HideFlags.DontSave };
                go.SetActive(false);
                Camera c = go.AddComponent<Camera>();
                c.CopyFrom(sourceCamera); // also moves it onto the source and copies its layer
                go.transform.SetParent(sourceCamera.transform, false);
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.LookRotation(s_faceForward[i], s_faceUp[i]);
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
                m_faceCameras[i] = c;
            }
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
                m_neededMode = (ProjectionMode)(-1); // aspect may have changed
            }

            for (int i = 0; i < FaceCount; i++)
            {
                RenderTexture t = m_faceTextures[i];
                if (t != null && (t.width != faceResolution || t.format != faceFormat))
                {
                    m_faceCameras[i].targetTexture = null;
                    Release(ref m_faceTextures[i]);
                    t = null;
                }
                if (t == null)
                {
                    t = new RenderTexture(faceResolution, faceResolution, 0, faceFormat)
                    {
                        name = "Oxipital Projection " + s_faceNames[i],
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

        // Finds the faces the current mode sees, by sampling the output image. Only when a parameter changed.
        void UpdateNeededFaces()
        {
            float aspect = (float)outputWidth / OutputHeight;
            if (m_neededMode == mode && m_neededTilt == domeTilt && m_neededRotation == rotation
                && m_neededCylinderAngle == cylinderAngle && m_neededCylinderFov == cylinderVerticalFov
                && m_neededAspect == aspect && m_neededOverlap == seamOverlap)
                return;
            m_neededMode = mode;
            m_neededTilt = domeTilt;
            m_neededRotation = rotation;
            m_neededCylinderAngle = cylinderAngle;
            m_neededCylinderFov = cylinderVerticalFov;
            m_neededAspect = aspect;
            m_neededOverlap = seamOverlap;

            for (int i = 0; i < FaceCount; i++)
                m_faceNeeded[i] = mode == ProjectionMode.Room || mode == ProjectionMode.Equirectangular;

            if (mode != ProjectionMode.Room && mode != ProjectionMode.Equirectangular)
            {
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
                    float aperture = (mode == ProjectionMode.Dome210 ? 210f : 180f) * Mathf.Deg2Rad;
                    float theta = r * aperture * 0.5f;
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

        static void Release(ref RenderTexture texture)
        {
            if (texture == null)
                return;
            texture.Release();
            Destroy(texture);
            texture = null;
        }
    }
}
