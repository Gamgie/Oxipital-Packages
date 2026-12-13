using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Oxipital.Live
{
    /// <summary>
    /// Camera preview for the console: the camera's image (Oxipital Camera's CameraSpoutManager output when there is
    /// one, else the main camera's target texture), a few hundred pixels wide, as JPEG. GPU: halving blits into kept
    /// render textures, then an asynchronous readback (no stall). CPU: JPEG encoding on a worker thread. Nothing is
    /// allocated per frame on the main thread once the textures exist (the encoder's output array is allocated on the
    /// worker). (Left out of the stub build of Tests~, which has its own.)
    /// </summary>
    sealed class LivePreview
    {
        readonly List<RenderTexture> chain = new List<RenderTexture>();
        int chainSourceW, chainSourceH, chainWidth;
        byte[] pixels;
        int pixelsW, pixelsH;
        volatile bool busy;
        readonly object gate = new object();
        byte[] ready;
        int readyW, readyH;
        string error;
        readonly Action<AsyncGPUReadbackRequest> onReadback;
        readonly WaitCallback encode;
        Behaviour cameraOutput;
        PropertyInfo outputProperty;
        float nextLookup;

        /// <summary>Flip the rows before encoding (the readback's row order depends on the graphics API).</summary>
        public bool flip;
        public int quality = 70;

        public LivePreview()
        {
            onReadback = OnReadback;
            encode = Encode;
        }

        /// <summary>Starts a capture of at most width pixels unless one is still running (the previous frame's image:
        /// call it after rendering or in LateUpdate).</summary>
        public void Capture(int width)
        {
            if (busy || !SystemInfo.supportsAsyncGPUReadback) return;
            Texture source = Source();
            if (source == null) return;
            width = Mathf.Clamp(width, 16, source.width);
            if (chainSourceW != source.width || chainSourceH != source.height || chainWidth != width) BuildChain(source.width, source.height, width);
            Texture current = source;
            foreach (RenderTexture rt in chain)
            {
                Graphics.Blit(current, rt);
                current = rt;
            }
            busy = true;
            AsyncGPUReadback.Request(chain[chain.Count - 1], 0, TextureFormat.RGBA32, onReadback);
        }

        /// <summary>The last encoded image, once.</summary>
        public bool TryTake(out byte[] jpeg, out int width, out int height)
        {
            lock (gate)
            {
                jpeg = ready; width = readyW; height = readyH;
                ready = null;
                if (error != null) { Debug.LogWarning("Oxipital Live: camera preview: " + error); error = null; }
            }
            return jpeg != null;
        }

        public void Release()
        {
            foreach (RenderTexture rt in chain) if (rt != null) { rt.Release(); UnityEngine.Object.Destroy(rt); }
            chain.Clear();
            chainSourceW = chainSourceH = chainWidth = 0;
        }

        // Halve step by step down to the width: one bilinear blit from full size skips most pixels (sparkling
        // particles flicker in and out)
        void BuildChain(int sourceW, int sourceH, int width)
        {
            Release();
            int w = sourceW, h = sourceH;
            while (w / 2 >= width)
            {
                w /= 2; h = Mathf.Max(1, h / 2);
                chain.Add(NewTexture(w, h));
            }
            int height = Mathf.Max(1, Mathf.RoundToInt(width * (float)sourceH / sourceW));
            if (chain.Count == 0 || w != width) chain.Add(NewTexture(width, height));
            chainSourceW = sourceW; chainSourceH = sourceH; chainWidth = width;
        }

        static RenderTexture NewTexture(int w, int h)
        {
            var rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                name = "Oxipital Live preview " + w + "x" + h,
                hideFlags = HideFlags.DontSave,
                filterMode = FilterMode.Bilinear,
            };
            rt.Create();
            return rt;
        }

        /// <summary>The camera's image, found by class name (Live depends on no other package), looked up again
        /// every 2 s at most when missing (FindObjectsByType allocates).</summary>
        Texture Source()
        {
            if (cameraOutput != null && cameraOutput.isActiveAndEnabled && outputProperty != null &&
                outputProperty.GetValue(cameraOutput) is Texture t && t != null)
                return t;
            Camera main = Camera.main;
            if (Time.unscaledTime >= nextLookup)
            {
                nextLookup = Time.unscaledTime + 2;
                cameraOutput = null;
                foreach (MonoBehaviour b in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
                {
                    if (b == null || !b.isActiveAndEnabled || b.GetType().Name != "CameraSpoutManager") continue;
                    cameraOutput = b;
                    outputProperty = b.GetType().GetProperty("OutputTexture");
                    if (outputProperty?.GetValue(b) is Texture found && found != null) return found;
                }
            }
            return main != null ? main.targetTexture : null;
        }

        void OnReadback(AsyncGPUReadbackRequest request)
        {
            if (request.hasError) { busy = false; return; }
            NativeArray<byte> data = request.GetData<byte>();
            if (pixels == null || pixels.Length != data.Length) pixels = new byte[data.Length];
            data.CopyTo(pixels);
            pixelsW = request.width; pixelsH = request.height;
            ThreadPool.QueueUserWorkItem(encode);
        }

        void Encode(object _)
        {
            try
            {
                if (flip) FlipRows(pixels, pixelsW * 4, pixelsH);
                byte[] jpeg = ImageConversion.EncodeArrayToJPG(pixels, GraphicsFormat.R8G8B8A8_SRGB, (uint)pixelsW, (uint)pixelsH, 0, quality);
                lock (gate) { ready = jpeg; readyW = pixelsW; readyH = pixelsH; }
            }
            catch (Exception e)
            {
                lock (gate) error = e.Message;
            }
            finally
            {
                busy = false;
            }
        }

        static byte[] rowScratch;

        static void FlipRows(byte[] p, int stride, int rows)
        {
            if (rowScratch == null || rowScratch.Length < stride) rowScratch = new byte[stride];
            for (int top = 0, bottom = rows - 1; top < bottom; top++, bottom--)
            {
                Buffer.BlockCopy(p, top * stride, rowScratch, 0, stride);
                Buffer.BlockCopy(p, bottom * stride, p, top * stride, stride);
                Buffer.BlockCopy(rowScratch, 0, p, bottom * stride, stride);
            }
        }
    }
}
