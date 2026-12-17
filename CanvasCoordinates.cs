namespace ThirdPersonHUDPlusStandalone
{
    // Screen pixels -> canvas-local coordinates. Pure arithmetic so translation,
    // scale and viewport edge cases can be checked without starting a flight.
    internal static class CanvasCoordinates
    {
        internal static float ToCanvasAxis(float pixel, float pixelMin, float pixelSize,
            float canvasMin, float canvasSize)
        {
            return canvasMin + (pixel - pixelMin) / pixelSize * canvasSize;
        }

        internal static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }
}
