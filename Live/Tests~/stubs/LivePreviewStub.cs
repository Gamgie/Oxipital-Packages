// Stand-in for Runtime/Scripts/LivePreview.cs (render textures and GPU readback need Unity): the fixed JPEG of the
// LiveSnapshot stand-in, 192 x 108, at every capture.
namespace Oxipital.Live
{
    sealed class LivePreview
    {
        byte[] ready;
        public bool flip;
        public int quality = 70;
        public void Capture(int width) => LiveSnapshot.Request(null, width, jpg => ready = jpg);
        public bool TryTake(out byte[] jpeg, out int width, out int height)
        {
            jpeg = ready; width = 192; height = 108; ready = null;
            return jpeg != null;
        }
        public void Release() { }
    }
}
