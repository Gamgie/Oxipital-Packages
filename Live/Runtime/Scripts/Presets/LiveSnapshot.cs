using System;
using System.Collections;
using System.Reflection;
using UnityEngine;

namespace Oxipital.Live
{
    /// <summary>
    /// Preset thumbnails: a very low resolution JPEG of the camera's image, taken at the end of the frame: the output
    /// of Oxipital Camera's CameraSpoutManager (projection output included) when there is one, else the main camera's
    /// target texture, else the screen (in the Engine scenes the camera renders into the Spout texture: the screen
    /// capture came out black). One-off, so its allocations do not matter.
    /// (Left out of the stub build of Tests~, which has its own.)
    /// </summary>
    static class LiveSnapshot
    {
        public static void Request(MonoBehaviour host, int width, Action<byte[]> done) => host.StartCoroutine(Run(width, done));

        static IEnumerator Run(int width, Action<byte[]> done)
        {
            yield return new WaitForEndOfFrame();
            byte[] jpg = null;
            try { jpg = Capture(width); }
            catch (Exception e) { Debug.LogWarning("Oxipital Live: snapshot failed: " + e.Message); }
            done(jpg);
        }

        /// <summary>The camera's image: found by class name, Live depends on no other package.</summary>
        static Texture CameraImage()
        {
            foreach (MonoBehaviour b in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
            {
                if (b == null || !b.isActiveAndEnabled || b.GetType().Name != "CameraSpoutManager") continue;
                PropertyInfo output = b.GetType().GetProperty("OutputTexture");
                if (output?.GetValue(b) is Texture t && t != null) return t;
            }
            Camera main = Camera.main;
            if (main != null && main.targetTexture != null) return main.targetTexture;
            return null;
        }

        static byte[] Capture(int width)
        {
            Texture image = CameraImage();
            Texture2D screen = image == null ? ScreenCapture.CaptureScreenshotAsTexture() : null;
            Texture full = image != null ? image : screen;
            RenderTexture previous = RenderTexture.active;
            try
            {
                width = Mathf.Clamp(width, 16, full.width);
                int height = Mathf.Max(1, Mathf.RoundToInt(width * (float)full.height / full.width));
                // Halve step by step: one bilinear blit from full size would skip most pixels (sparkling particles)
                Texture source = full;
                RenderTexture step = null;
                int w = full.width, h = full.height;
                while (w / 2 >= width)
                {
                    w /= 2; h = Mathf.Max(1, h / 2);
                    RenderTexture next = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    Graphics.Blit(source, next);
                    if (step != null) RenderTexture.ReleaseTemporary(step);
                    source = step = next;
                }
                RenderTexture final = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(source, final);
                if (step != null) RenderTexture.ReleaseTemporary(step);
                RenderTexture.active = final;
                var small = new Texture2D(width, height, TextureFormat.RGB24, false);
                small.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                small.Apply();
                RenderTexture.ReleaseTemporary(final);
                byte[] jpg = small.EncodeToJPG(80);
                UnityEngine.Object.Destroy(small);
                return jpg;
            }
            finally
            {
                RenderTexture.active = previous;
                if (screen != null) UnityEngine.Object.Destroy(screen);
            }
        }
    }
}
