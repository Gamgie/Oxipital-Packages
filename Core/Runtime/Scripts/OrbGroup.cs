using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Rendering;
using UnityEngine.VFX;
using UnityEngine.VFX.SDF;

namespace Oxipital
{
    public class MeshLoader
    {
        public static bool isLoaded = false;
        
        MeshToSDFBaker m_Baker;

        public struct MeshTextured
        {
            public Texture2D texture;
            public Texture collisionSDF;
            public Mesh mesh;
        }
            

        static Dictionary<string, MeshTextured> shapeMeshMap;

        // glTFast without a defer agent creates its own, a "glTF-StableFramerate" GameObject kept across scenes
        // (DontDestroyOnLoad), that spreads loading over frames. The emitter shapes are a few small files loaded
        // once at start: load them in one go, with no object in the scene.
        static readonly GLTFast.UninterruptedDeferAgent deferAgent = new GLTFast.UninterruptedDeferAgent();
        public MeshLoader()
        {
        }

        async public static void loadMeshes()
        {
            if (shapeMeshMap != null) return;
            shapeMeshMap = new Dictionary<string, MeshTextured>();

            // Get files from StreamingAssets/emitters
            string emittersPath = Path.Combine(Application.streamingAssetsPath, "emitters");
            string[] files = Directory.GetFiles(emittersPath, "*.glb");

            foreach (string file in files)
            {
                var fileWithoutExtension = Path.GetFileNameWithoutExtension(file);

                try
                {
                    var gltfI = new GLTFast.GltfImport(deferAgent: deferAgent);
                    var success = await gltfI.Load(file);

                    if (success)
                    {
                        var meshes = gltfI.Meshes;
                        if (meshes.Count > 0)
                        {
                            Mesh m = System.Linq.Enumerable.First(meshes);
                            if (m == null)
                            {
                                Debug.LogWarning(file + " loaded but no mesh found inside");
                                continue;
                            }

                            var text = gltfI.GetTexture(0);

                            MeshTextured mt = new MeshTextured();
                            mt.mesh = m;
                            mt.texture = text;

                            string meshNameLower = fileWithoutExtension.ToLower();

                            // Generate SDF for the mesh
                            //RenderTexture sdfTexture = GenerateSDFForMesh(m, fileWithoutExtension);
                            //if (sdfTexture != null)
                            //{
                            //    mt.collisionSDF = sdfTexture;
                            //    Debug.Log($"Generated SDF for {fileWithoutExtension}");
                            //}
                            //else
                            //{
                            //    Debug.LogWarning($"Failed to generate SDF for {fileWithoutExtension}");
                            //}

                            shapeMeshMap.Add(meshNameLower, mt);

                            Debug.Log("Loaded mesh " + fileWithoutExtension);
                        }
                        else
                        {
                            Debug.LogWarning("No mesh found in glTF file: " + fileWithoutExtension);
                        }
                    }
                    else
                    {
                        Debug.LogError("Loading glTF failed: " + fileWithoutExtension);
                    }
                }
                catch (Exception e)
                {
                    // Un mesh en échec (ex: NullReferenceException dans la génération de matériau
                    // HDRP/glTFast côté build, shader manquant, etc.) ne doit pas bloquer le
                    // chargement des autres meshes ni empêcher isLoaded de passer à true.
                    Debug.LogError($"Failed to load glTF mesh '{fileWithoutExtension}': {e.Message}\n{e.StackTrace}");
                }
            }

            Debug.Log("Loaded all meshes");
            isLoaded = true;
        }

        public static MeshTextured getMesh(string name)
        {
            if(name == "")
            {
                return shapeMeshMap["sphere"];
            }
            else 
            {
                return shapeMeshMap[name];
            }
        }

        private static RenderTexture GenerateSDFForMesh(Mesh mesh, string meshName)
        {
            try
            {
                // Create a temporary GameObject with the mesh
                GameObject tempObject = new GameObject("TempSDFBaker_" + meshName);
                MeshFilter meshFilter = tempObject.AddComponent<MeshFilter>();
                meshFilter.mesh = mesh;

                int maxResolution = 64;
                Vector3 center = Vector3.zero;
                Vector3 sizeBox = Vector3.one * 1.8F;

                MeshToSDFBaker baker = new MeshToSDFBaker(sizeBox, center, maxResolution, mesh);

                // Bake the SDF
                baker.BakeSDF();

                // Get the resulting texture
                RenderTexture sdfTexture = baker.SdfTexture;

                // Clean up
                UnityEngine.Object.DestroyImmediate(tempObject);

                //baker.Dispose();

                return sdfTexture;
            }
            catch (System.Exception e)
            {
                Debug.LogError($"Error generating SDF for mesh {meshName}: {e.Message}");
                return null;
            }
        }

    }

    [RequireComponent(typeof(VisualEffect))]
    public class OrbGroup : DancerGroup<Dancer>
    {
        [Header("Simulation")]
        [Tooltip("Freezes the particles of this orb group (the VFX stops simulating and spawning).")]
        public bool paused = false;
        [Tooltip("Off: no new particle is born; the living ones finish their life (infinite life: they stay).")]
        public bool emitting = true;

        [Header("Emission")]
        [InBuffer(0)]
        [Range(0, 120)]
        public float life = 20;

        // Particles never die : Emitter Intensity sets the particle count (intensity * maxInfiniteParticles)
        [InBuffer(1)]
        public bool infiniteLife = false;

        [InBuffer(2)]
        [HideInInspector]
        [OSCQuery.DoNotExpose]
        public float infiniteCount = 0; // infinite particles spawned and kept (particles with infiniteRank > infiniteCount are killed)

        public enum EmitterShape { Sphere, Plane, Torus, Cube, Pipe, Egg, Line, Circle, Merkaba, Pyramid, Custom, Augmenta }
        // Lit types are drawn by the single Lit Mesh output of OrbVFX: meshIndex = renderType - LitCube (mesh0 cube, mesh1 sphere, mesh2 "Particle Mesh")
        public enum RenderType { UnlitOpaque, UnlitAdditive, LitCube, LitSphere, LitMesh }

        [InBuffer(3)]
        public EmitterShape emitterShape;
        EmitterShape lastEmitterShape;

        

        [InBuffer(4)]
        [Range(0, 1)]
        public float emitterSurfaceFactor = 0;

        [InBuffer(5)]
        [Range(0, 1)]
        public float emitterVolumeFactor = 0;
        [InBuffer(32)]
        [Tooltip("Scale of the emitter shape on each axis.")]
        public Vector3 emitterScale = Vector3.one;

        [InBuffer(6)]
        [Range(0, 1)]
        [Tooltip("Amplitude of the spawn position noise, relative to the dancer size: 0.5 = half the dancer size (OxipitalInit multiplies it by the dancer's size, hyper size included).")]
        public float emitterPositionNoise = 0;

        [InBuffer(7)]
        [Range(0, 5)]
        public float emitterPositionNoiseFrequency = 1;

        [InBuffer(8)]
        [Range(0, 1)]
        public float emitterPositionNoiseRadius = 1;

        // Grid emission (next feature, not used by the VFX yet)
        [InBuffer(9)]
        public Vector3 gridDimension = Vector3.one;

        [InBuffer(12)]
        [Range(0, 500)]
        public float gridDensity = 0; // particles per dimension unit

        [Header("Appearance")]
        [InBuffer(13)]
        [ColorUsage(true, true)]
        public Color color = Color.white;

        [Tooltip("Legacy (Chataigne): setting it rebuilds Color Over Life from Color to this colour. Edit the gradient instead.")]
        public Color colorLife = Color.black;
        [Tooltip("Colour of a particle from its birth (left) to its death (right). Sent to the VFX x the HDR multiplier.")]
        public Gradient colorOverLife;
		[InBuffer(16)]
		[Range(0, 1)]
		public float colorLifeBlend = 0;

		[Tooltip("Legacy (Chataigne): setting it (or its range) rebuilds Color Over Speed. Edit the gradient instead.")]
		public Color colorSpeed = Color.black;
		[Range(0, 1)]
		public float colorSpeedRange = 1;
		[Tooltip("Colour of a particle from still (left) to Color Max Speed (right). Sent to the VFX x the HDR multiplier.")]
		public Gradient colorOverSpeed;
		[InBuffer(17)]
		[Range(0, 1)]
		public float colorSpeedBlend = 0;

		[InBuffer(18)]
		[Range(0, 1)]
		public float colorMaxSpeed = 1;

		[InBuffer(19)]
        [Range(0, 1)]
        public float alpha = .5f;

        [InBuffer(20)]
        [Range(0, 1)]
        public float hdrMultiplier = 1;

        [InBuffer(21)]
        [Range(0, 1)]
        public float alphaSpeedThreshold = 0;

        [InBuffer(22)]
        [Range(0, 1)]
        public float textureOpacity = 0;

        [Range(0, 1)]
        public float particleSize = 0;
        [Tooltip("Makes the particles much bigger, like dancerHyperSize for the dancers: the size is multiplied by 1 + 100 x this.")]
        [Range(0, 1)]
        public float particleHyperSize = 0;
        // What the VFX reads (slot 23): particleSize x (1 + 100 x particleHyperSize), set each frame. The graph scales
        // linearly with it, so above 1 the particles grow past the old maximum.
        [InBuffer(23)]
        [HideInInspector]
        [OSCQuery.DoNotExpose]
        public float particleSizeOut = 0;

        [InBuffer(24)]
        public RenderType renderType = RenderType.UnlitAdditive;

        // Mesh drawn by the LitMesh render type (none : the sphere of the VFX)
        [OSCQuery.DoNotExpose]
        public Mesh particleMesh;

        [InBuffer(25)]
        [Range(0, 1)]
        public float meshOpacity = 0;
        [Range(0, 1)]
        public float meshColorIntensity = 0;
        [Range(0, 1)]
        public float lightIntensity = 0;
        [Tooltip("Lit render types: 0 = plastic, 1 = metal (reflects its surroundings tinted by the particle colour).")]
        [Range(0, 1)]
        public float metallic = 0;
        [Tooltip("Lit render types: 0 = rough, 1 = mirror (sharp highlights of the lights).")]
        [Range(0, 1)]
        public float smoothness = 0.5f;
        public string textureFolderPath = "";
        public string textureName = "";
        public bool useSpoutTexture = false;
        public RenderTexture spoutTexture;

        public Material transparentMaterial;
        public Material opaqueMaterial;


		[Header("Physics")]
        [InBuffer(26)]
        [Range(0, 1)]
        public float forceWeight = 1;

        [InBuffer(27)]
        [Range(0, 1)]
        public float drag = .5f;

        [InBuffer(28)]
        [Range(0, 1)]
        public float velocityDrag = 0;

        [InBuffer(29)]
        [Range(0, 1)]
        public float noisyDrag = 0;

        [InBuffer(30)]
        [Range(0, 5)]
        public float noisyDragFrequency = 0;

        [InBuffer(31)]
        public bool activateCollision = false;
        

        // Infinite life bookkeeping
        public int maxInfiniteParticles = 100000;

        [InBuffer(35)]
        [HideInInspector]
        [OSCQuery.DoNotExpose]
        public float infiniteRankBase = 0; // rank of the first infinite particle spawned this frame - 1

        // Bounds box: keeps every particle (infinite life or not) in a box on the world axes, centred on the group
        public enum BoundsMode { Off, Wall, Soft, Wrap }

        [Header("Bounds")]
        [Tooltip("Keeps the particles in a box (world axes, centred on the group + boundsCenter). Wall: they bounce on its faces. Soft: pulled back in, faster the further out. Wrap: they come back in through the opposite face.")]
        [InBuffer(36)]
        public BoundsMode boundsMode = BoundsMode.Off;

        [Tooltip("Size of the box (world units).")]
        [InBuffer(37)]
        public Vector3 boundsSize = new Vector3(20, 20, 20);

        [Tooltip("Wall: bounce (0 = they slide along the wall, 1 = elastic). Soft: how hard they are pulled back.")]
        [InBuffer(40)]
        [Range(0, 1)]
        public float boundsStrength = 0.5f;

        [Tooltip("Offset of the box centre from the group (world axes).")]
        public Vector3 boundsCenter = Vector3.zero;

        // What the VFX reads: the box centre in world space and the simulation step (Soft), set each frame
        [InBuffer(41)]
        [HideInInspector]
        [OSCQuery.DoNotExpose]
        public Vector3 boundsCenterOut;

        [InBuffer(44)]
        [HideInInspector]
        [OSCQuery.DoNotExpose]
        public float boundsStep;

        VFXEventAttribute infiniteSpawnAttribute;
        static readonly int spawnInfiniteEventID = Shader.PropertyToID("SpawnInfinite");
        static readonly int spawnCountID = Shader.PropertyToID("spawnCount");
        static readonly int orbSystemID = Shader.PropertyToID("Orb VFX");
        static readonly int spawnSystemID = Shader.PropertyToID("Spawn System");
        VFXSpawnerState spawnerState;
        // Particles spawned (rate spawner + infinite events) during the last seconds : the alive count readback
        // is refreshed about once per second so it may not include them yet.
        const float SPAWN_READBACK_DELAY = 2;
        Queue<(float time, int count)> recentSpawns = new Queue<(float, int)>();
        int recentSpawnCount = 0;

        [Range(0, 1)]
        public float opticalFlowWeight = 1;


        public string customMeshName = string.Empty;

        [OSCQuery.DoNotExpose]
        public string meshName = "";
        string lastMeshName = "";

        Mesh currentMesh;
        internal VisualEffect vfx;

        Mesh sentParticleMesh;
        static readonly int particleMeshID = Shader.PropertyToID("Particle Mesh");

        //PCLToGraphicsBuffer pclGraphics;

        private bool textureLoaded = false;
        private string lastTexturePath = "";
        private Texture2D spoutTexture2D;

        // Per-frame work without allocation : property IDs instead of names, reused lists, and the
        // gradients / "Emitter Color" texture are only sent to the VFX when they change.
        static readonly int emitterIntensityID = Shader.PropertyToID("Emitter Intensity");
        static readonly int orbBufferID = Shader.PropertyToID("Orb Buffer");
        static readonly int colorOverLifeID = Shader.PropertyToID("Color Over Life");
        static readonly int colorOverSpeedID = Shader.PropertyToID("Color Over Speed");
        static readonly int sourcePositionID = Shader.PropertyToID("Source Position");
        static readonly int metallicID = Shader.PropertyToID("Metallic");
        static readonly int smoothnessID = Shader.PropertyToID("Smoothness");
        // Force buffer property IDs by force group name ("Force Group 1" and "Force Group 1B")
        static readonly Dictionary<string, (int buffer, int bufferB)> forceBufferIDs = new Dictionary<string, (int, int)>();
        readonly HashSet<string> missingForceBuffers = new HashSet<string>();

        readonly List<MeshRenderer> meshRenderers = new List<MeshRenderer>();
        readonly List<Light> lights = new List<Light>();

        readonly GradientColorKey[] gradientColorKeys = new GradientColorKey[2];
        readonly GradientAlphaKey[] gradientAlphaKeys = new GradientAlphaKey[2];
        bool gradientsSent;
        Color sentColor, sentColorLife, sentColorSpeed;
        float sentColorSpeedRange, sentHdrMultiplier;
        // Gradients as edited (console, presets) are sent x HDR through these copies; samples detect edits without allocating
        Gradient vfxColorOverLife, vfxColorOverSpeed;
        const int GRADIENT_SAMPLES = 9;
        readonly Color[] sentLifeSamples = new Color[GRADIENT_SAMPLES], sentSpeedSamples = new Color[GRADIENT_SAMPLES];
        // False while the gradient is the one built from the legacy colours: then Color still drives its start
        bool lifeAuthored, speedAuthored;
        bool sentPaused;

        Texture emitterColorTexture; // last texture sent as "Emitter Color"
        string textureFolderPathUsed, textureNameUsed, textureFullPath;

        protected override void OnEnable()
        {
            base.OnEnable();
            MeshLoader.loadMeshes();
            vfx = GetComponent<VisualEffect>();
            infiniteSpawnAttribute = vfx.CreateVFXEventAttribute();
            spawnerState = new VFXSpawnerState();
            infiniteCount = 0;
            // pclGraphics = GetComponent<PCLToGraphicsBuffer>();
            textureLoaded = false;
            gradientsSent = false;
            emitterColorTexture = null;
			spoutTexture2D = new Texture2D(spoutTexture.width, spoutTexture.height, TextureFormat.RGBAFloat, false);
		}

        // The bounds box in the Scene view
        void OnDrawGizmosSelected()
        {
            if (boundsMode == BoundsMode.Off) return;
            Gizmos.color = new Color(0.3f, 0.8f, 1f, 0.8f);
            Gizmos.DrawWireCube(transform.position + boundsCenter, boundsSize);
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            spawnerState.Dispose();
            infiniteSpawnAttribute.Dispose();
        }

        protected override void Update()
        {
            // Before base.Update() so the buffer sent this frame carries the new count / rank base
            updateInfiniteLife();
            particleSizeOut = particleSize * (1 + 100 * particleHyperSize);
            boundsCenterOut = transform.position + boundsCenter;
            boundsStep = VFXManager.fixedTimeStep; // OrbVFX updates with a fixed delta time

            base.Update();

			bool isDying = killProgress > 0;
            // In infinite life mode, particles are only spawned by the SpawnInfinite event
            vfx.SetFloat(emitterIntensityID, isDying || infiniteLife || !emitting ? 0 : dancerIntensity);
            if (paused != sentPaused) { vfx.pause = paused; sentPaused = paused; }
            vfx.SetGraphicsBuffer(orbBufferID, buffer);
            updateGradients();
            updateParticleMesh();
            vfx.SetVector3(sourcePositionID, transform.position);
            vfx.SetFloat(metallicID, metallic);
            vfx.SetFloat(smoothnessID, smoothness);

			foreach (var item in items) item.debugColor = color;

            if (emitterShape != lastEmitterShape)
            {
                if (emitterShape != EmitterShape.Line && emitterShape != EmitterShape.Circle && emitterShape != EmitterShape.Custom && emitterShape != EmitterShape.Augmenta)
                {
                    string shape = emitterShape.ToString().ToLower();
                    meshName = shape;
                }

                lastEmitterShape = emitterShape;
            }

            // Load Augmenta Point Clouds
            if (emitterShape == EmitterShape.Augmenta)
            {
                // if (augmentaObject != null)
                // {
                //     pclGraphics.pObject = augmentaObject;
                // }
            }

            // Load custom mesh
            if (emitterShape == EmitterShape.Custom)
            {
                meshName = customMeshName;
            }

            if (MeshLoader.isLoaded)
            {
                // Update mesh in case we change it
                if (meshName != lastMeshName)
                {
                    currentMesh = MeshLoader.getMesh(meshName.ToLower()).mesh;
                    Texture2D texture = MeshLoader.getMesh(meshName.ToLower()).texture;
                    Texture sdfTexture = MeshLoader.getMesh(meshName.ToLower()).collisionSDF;

                    if (currentMesh == null) Debug.LogWarning("Could not find mesh for " + meshName);
                    else
                    {
                        setMesh(currentMesh);
                        SetSDFtexture(sdfTexture);
                    }

                    if (texture == null)
                    {
                        Debug.LogWarning("Could not find texture for " + meshName);
                        setColor(Texture2D.whiteTexture, "Emitter Mesh Color");
                    }
                    else
                    {
                        setColor(texture, "Emitter Mesh Color");
                    }

                    lastMeshName = meshName;
                }
            }

			// Load 2D Texture
			if (textureFullPath == null || textureFolderPath != textureFolderPathUsed || textureName != textureNameUsed)
			{
				textureFullPath = Path.Combine(textureFolderPath, textureName);
				textureFolderPathUsed = textureFolderPath;
				textureNameUsed = textureName;
			}
			string fullPath = textureFullPath;
            if (fullPath != lastTexturePath) textureLoaded = false;

			if (textureFolderPath != "" && textureName != "" && textureLoaded == false)
            {
                Texture2D tex = LoadTextureFromPath(fullPath);
                if (tex != null)
                {
                    setEmitterColor(tex);
                    textureLoaded = true;
                    lastTexturePath = fullPath;

				}
			}

            if(useSpoutTexture)
            {
				Graphics.ConvertTexture(spoutTexture, spoutTexture2D);
				//Texture2D newTexture = toTexture2D(spoutTexture);
				setEmitterColor(spoutTexture2D);
			}
            else
            {
                setEmitterColor(Texture2D.whiteTexture);
            }


            Color meshColor = Color.Lerp(Color.black, color, meshColorIntensity);
            meshColor.a = meshOpacity;
            GetComponentsInChildren(meshRenderers);
            foreach (MeshRenderer r in meshRenderers)
            {
                Material material = r.material;
                if (meshOpacity == 1)
                {
                    if (material.renderQueue > (int)RenderQueue.GeometryLast)
                    {
                        r.material = opaqueMaterial;
                        material = r.material;
                    }
                }
                else
                {
                    if (material.renderQueue < (int)RenderQueue.GeometryLast)
                    {
                        r.material = transparentMaterial;
                        material = r.material;
                    }
                }

                material.color = meshColor;
                material.mainTexture = useSpoutTexture ? spoutTexture : null;
            }

            float lightValue = Unity.Mathematics.math.remap(0, 1, 0, 1000, lightIntensity);
            GetComponentsInChildren(lights);
            foreach (Light l in lights)
            {
                l.intensity = lightValue;
                l.shadowStrength = 1;
                l.color = color;
            }

        }

        // Color Over Life / Over Speed are the gradients themselves (edited from the console or a preset), sent to the
        // VFX x the HDR multiplier when they change. The legacy colours (colorLife, colorSpeed + range, used by Chataigne
        // sessions) rebuild them when they change; Color also does, as long as the life gradient was not edited by hand.
        void updateGradients()
        {
            if (colorOverLife == null) { colorOverLife = new Gradient(); gradientsSent = false; }
            if (colorOverSpeed == null) { colorOverSpeed = new Gradient(); gradientsSent = false; }

            bool lifeLegacy = !gradientsSent || colorLife != sentColorLife || (!lifeAuthored && color != sentColor);
            bool speedLegacy = !gradientsSent || colorSpeed != sentColorSpeed || colorSpeedRange != sentColorSpeedRange;
            if (lifeLegacy)
            {
                setGradientKeys(colorOverLife, color, colorLife, 0, 1, 0, 1);
                lifeAuthored = false;
            }
            if (speedLegacy)
            {
                setGradientKeys(colorOverSpeed, Color.black, colorSpeed, 1, 1, 1 - colorSpeedRange, 1);
                speedAuthored = false;
            }
            bool hdrChanged = !gradientsSent || hdrMultiplier != sentHdrMultiplier;
            bool lifeEdited = !lifeLegacy && !SameSamples(colorOverLife, sentLifeSamples);
            bool speedEdited = !speedLegacy && !SameSamples(colorOverSpeed, sentSpeedSamples);
            if (lifeEdited) lifeAuthored = true;
            if (speedEdited) speedAuthored = true;

            if (lifeLegacy || lifeEdited || hdrChanged)
            {
                SendScaled(colorOverLife, ref vfxColorOverLife, colorOverLifeID);
                Sample(colorOverLife, sentLifeSamples);
            }
            if (speedLegacy || speedEdited || hdrChanged)
            {
                SendScaled(colorOverSpeed, ref vfxColorOverSpeed, colorOverSpeedID);
                Sample(colorOverSpeed, sentSpeedSamples);
            }

            gradientsSent = true;
            sentColor = color;
            sentColorLife = colorLife;
            sentColorSpeed = colorSpeed;
            sentColorSpeedRange = colorSpeedRange;
            sentHdrMultiplier = hdrMultiplier;
        }

        static bool SameSamples(Gradient gradient, Color[] samples)
        {
            for (int i = 0; i < GRADIENT_SAMPLES; i++)
                if (gradient.Evaluate(i / (GRADIENT_SAMPLES - 1f)) != samples[i]) return false;
            return true;
        }

        static void Sample(Gradient gradient, Color[] samples)
        {
            for (int i = 0; i < GRADIENT_SAMPLES; i++) samples[i] = gradient.Evaluate(i / (GRADIENT_SAMPLES - 1f));
        }

        // Only when the gradient or the HDR multiplier changes (colorKeys / alphaKeys allocate)
        void SendScaled(Gradient source, ref Gradient copy, int propertyID)
        {
            if (copy == null) copy = new Gradient();
            float hdr = (float)Math.Pow(2, hdrMultiplier * 5);
            GradientColorKey[] colors = source.colorKeys;
            for (int i = 0; i < colors.Length; i++) colors[i].color *= hdr;
            copy.mode = source.mode;
            copy.SetKeys(colors, source.alphaKeys);
            vfx.SetGradient(propertyID, copy);
        }

        /// <summary>Restarts the particles of this group (also while paused).</summary>
        public void ResetParticles()
        {
            if (vfx == null) return;
            vfx.Reinit();
            infiniteCount = 0;
            infiniteRankBase = 0;
            recentSpawns.Clear();
            recentSpawnCount = 0;
        }

        // Sent to the VFX only when it changes ; without mesh the VFX keeps its default one (the sphere)
        void updateParticleMesh()
        {
            if (particleMesh == sentParticleMesh) return;
            if (particleMesh != null) vfx.SetMesh(particleMeshID, particleMesh);
            else vfx.ResetOverride(particleMeshID);
            sentParticleMesh = particleMesh;
        }

        void setEmitterColor(Texture2D texture)
        {
            if (texture == emitterColorTexture) return;
            setColor(texture, "Emitter Color");
            emitterColorTexture = texture;
        }

        // Infinite particles are ranked 1..infiniteCount in the VFX (InfiniteLifeInit/Update.hlsl).
        // Growing the count spawns the missing ranks, shrinking it kills the ranks above the count.
        void updateInfiniteLife()
        {
            // Not emitting: the alive infinite particles stay, none is added
            int target = !infiniteLife ? 0 : emitting ? Mathf.RoundToInt(dancerIntensity * maxInfiniteParticles) : Mathf.RoundToInt(infiniteCount);

            infiniteCount = Mathf.Min(infiniteCount, target);
            infiniteRankBase = infiniteCount;

            // Only spawn what fits in the free capacity : the VFX silently drops particles spawned when it is full
            // (e.g. finite particles still fading out after switching to infinite life). The rest comes on the next frames.
            while (recentSpawns.Count > 0 && Time.time - recentSpawns.Peek().time > SPAWN_READBACK_DELAY) recentSpawnCount -= recentSpawns.Dequeue().count;
            // Reading the spawner of an effect without asset, or whose systems are not there (asset being reimported,
            // e.g. right after the package moved), crashed the Editor in native code (VFXSpawnerState.spawnCount)
            if (vfx.visualEffectAsset == null || !vfx.HasSystem(spawnSystemID) || !vfx.HasSystem(orbSystemID)) return;
            vfx.GetSpawnSystemInfo(spawnSystemID, spawnerState);
            addRecentSpawn((int)spawnerState.spawnCount);

            VFXParticleSystemInfo info = vfx.GetParticleSystemInfo(orbSystemID);
            int free = (int)info.capacity - (int)info.aliveCount - recentSpawnCount;
            int toSpawn = Mathf.Min(target - (int)infiniteCount, free);

            if (toSpawn > 0)
            {
                infiniteSpawnAttribute.SetFloat(spawnCountID, toSpawn);
                vfx.SendEvent(spawnInfiniteEventID, infiniteSpawnAttribute);
                infiniteCount += toSpawn;
                addRecentSpawn(toSpawn);
            }
        }

        void addRecentSpawn(int count)
        {
            if (count <= 0) return;
            recentSpawns.Enqueue((Time.time, count));
            recentSpawnCount += count;
        }

        internal void setForceBuffers(Dictionary<string, GraphicsBuffer> forceBuffers)
        {
            if (vfx == null) return;

            foreach (var b in forceBuffers)
            {
                if (!forceBufferIDs.TryGetValue(b.Key, out var ids))
                {
                    ids = (Shader.PropertyToID(b.Key), Shader.PropertyToID(b.Key + "B"));
                    forceBufferIDs[b.Key] = ids;
                }

                // Missing slots are reported once per orb group instead of every frame
                if (!vfx.HasGraphicsBuffer(ids.buffer))
                {
                    if (missingForceBuffers.Add(b.Key))
                        Debug.LogWarning(b.Key + " not found in VFX: " + vfx.visualEffectAsset?.name + " has no slot for it (OrbVFX has 4), so this force group has no effect on " + name);
                    continue;
                }

                vfx.SetGraphicsBuffer(ids.buffer, b.Value);

                if (!vfx.HasGraphicsBuffer(ids.bufferB))
                {
                    if (missingForceBuffers.Add(b.Key + "B")) Debug.LogWarning("B Buffer " + b.Key + " not found in VFX");
                    continue;
                }

                vfx.SetGraphicsBuffer(ids.bufferB, b.Value);
            }

            //Update intensity here as we need to pass it outside the GraphicsBuffer
            //Discussion : https://discussions.unity.com/t/spawn-a-variable-amount-of-particles-from-graphics-buffer/899049/2
        }

        internal void setOpticalFlow(OpticalFlowManager opticalFlow)
        {
            if (vfx == null) return;
            opticalFlow.ApplyTo(vfx, opticalFlowWeight);
        }

        override protected Dancer addItem()
        {
            Dancer d = base.addItem();
            d.GetComponent<MeshFilter>().sharedMesh = currentMesh;
            return d;
        }

        internal void setMesh(Mesh m)
        {
            if (vfx == null) return;
            if (m == null) return;

            if (!vfx.HasMesh("Emitter Mesh"))
            {
                Debug.LogWarning("Emitter Mesh not found in VFX");
                return;
            }

            vfx.SetMesh("Emitter Mesh", m);
            foreach (var item in items) item.GetComponent<MeshFilter>().sharedMesh = m;
        }

        internal void SetSDFtexture(Texture texture)
        {
            if (vfx == null) return;
            if (texture == null) return;
            if (!vfx.HasTexture("Collision SDF"))
            {
                Debug.LogWarning("Collision SDF not found in VFX");
                return;
            }
            vfx.SetTexture("Collision SDF", texture);
        }

        internal void setColor(Texture2D texture, string name)
        {
            if (vfx == null) return;
            if (texture == null) return;

            if (!vfx.HasTexture(name))
            {
                Debug.LogWarning(name + " not found in VFX");
                return;
            }
            vfx.SetTexture(name, texture);
        }


        public override void kill(float time)
        {
            base.kill(time);
            infiniteLife = false; // infinite particles go back to a normal life and fade out
            if (vfx == null) return;
            vfx.SetFloat(emitterIntensityID, 0);
            count = 0;
        }

        override protected Type getGroupType()
        {
            return GetType();
        }

        protected override float getKillTime()
        {
            return life;
        }

        /// <summary>Same as ResetParticles (kept for Chataigne's "Kill All Particle"; Golden Oxipital shows Reset only).</summary>
        public void killAllParticle()
        {
            ResetParticles();
        }

        public new void ResetPattern()
        {
            base.ResetPattern();
        }

        public Gradient CreateGradient(Color colorA, Color colorB, float alphaKeyA, float alphaKeyB, float timeA, float timeB)
        {
			Gradient result = new Gradient();
            setGradientKeys(result, colorA, colorB, alphaKeyA, alphaKeyB, timeA, timeB);
            return result;
        }

        // Fills an existing gradient (the key arrays are reused, SetKeys copies them)
        void setGradientKeys(Gradient gradient, Color colorA, Color colorB, float alphaKeyA, float alphaKeyB, float timeA, float timeB)
        {
            if (timeA == 0)
                timeA = 0.001f;

            gradientColorKeys[0].color = colorA;
            gradientColorKeys[0].time = timeA;
            gradientColorKeys[1].color = colorB;
            gradientColorKeys[1].time = timeB;
            gradientAlphaKeys[0].alpha = alphaKeyA;
            gradientAlphaKeys[0].time = timeA;
            gradientAlphaKeys[1].alpha = alphaKeyB;
            gradientAlphaKeys[1].time = timeB;
            gradient.SetKeys(gradientColorKeys, gradientAlphaKeys);
        }

        public Texture2D LoadTextureFromPath(string path)
        {
            if (File.Exists(path))
            {
                byte[] fileData = File.ReadAllBytes(path);
                Texture2D tex = new Texture2D(2, 2);
                if (tex.LoadImage(fileData))
                {
                    return tex;
                }
            }
            return null;
		}
	}

}


