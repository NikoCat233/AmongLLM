using System.Collections;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    [HideFromIl2Cpp]
    private IEnumerator CaptureScreenshot(Action<object?> setResult)
    {
        yield return new WaitForEndOfFrame();
        Texture2D? texture = null;
        try
        {
            texture = ScreenCapture.CaptureScreenshotAsTexture();
            if (!texture) throw new InvalidOperationException("Unity did not return a screenshot texture.");
            byte[] png = ImageConversion.EncodeToPNG(texture).ToArray();
            setResult(new { mimeType = "image/png", pngBase64 = Convert.ToBase64String(png), width = texture.width, height = texture.height });
        }
        finally
        {
            if (texture) UObject.Destroy(texture);
        }
    }
}
