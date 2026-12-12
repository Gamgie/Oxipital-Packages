using System;
using System.Collections;
using UnityEngine;

namespace Oxipital.Live
{
    /// <summary>
    /// Preset thumbnails: a very low resolution JPEG of what the screen shows (the Game view in the Editor, the output
    /// preview when Spout is on), taken at the end of the frame. One-off, so its allocations do not matter.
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

        static byte[] Capture(int width)
        {
            Texture2D screen = ScreenCapture.CaptureScreenshotAsTexture();
            RenderTexture previous = RenderTexture.active;
            try
            {
                width = Mathf.Clamp(width, 16, screen.width);
                int height = Mathf.Max(1, Mathf.RoundToInt(width * (float)screen.height / screen.width));
                // Halve step by step: one bilinear blit from full size would skip most pixels (sparkling particles)
                Texture source = screen;
                RenderTexture step = null;
                int w = screen.width, h = screen.height;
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
                UnityEngine.Object.Destroy(screen);
            }
        }
    }
}
