using NUnit.Framework;
using UnityEngine;
using Water.Editor;

public sealed class OceanFoamDetailEditModeTests
{
    [Test]
    public void GenerateSeamlessFoamTexture_HasRichDynamicRangeAndPeriodicBorders()
    {
        const int size = 128;
        const int seed = 2026;
        Texture2D texture = null;
        Texture2D repeat = null;
        try
        {
            texture = OceanFoamTextureGenerator.GenerateSeamlessFoamTexture(size, seed);
            repeat = OceanFoamTextureGenerator.GenerateSeamlessFoamTexture(size, seed);
            Assert.That(texture.width, Is.EqualTo(size));
            Assert.That(texture.height, Is.EqualTo(size));
            Assert.That(texture.wrapMode, Is.EqualTo(TextureWrapMode.Repeat));
            Assert.That(texture.filterMode, Is.EqualTo(FilterMode.Trilinear));
            Assert.That(texture.mipmapCount, Is.GreaterThan(1));

            Color32[] pixels = texture.GetPixels32();
            CollectionAssert.AreEqual(pixels, repeat.GetPixels32());
            AssertChannel(pixels, size, 0, "R");
            AssertChannel(pixels, size, 1, "G");
            AssertChannel(pixels, size, 2, "B");
            AssertChannel(pixels, size, 3, "A");
        }
        finally
        {
            Object.DestroyImmediate(repeat);
            Object.DestroyImmediate(texture);
        }
    }

    private static void AssertChannel(Color32[] pixels, int size, int channelIndex, string channel)
    {
        float sum = 0f;
        float minimum = 1f;
        float maximum = 0f;
        float adjacentX = 0f;
        float adjacentY = 0f;
        float seamX = 0f;
        float seamY = 0f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int index = y * size + x;
                float value = ReadChannel(pixels[index], channelIndex);
                sum += value;
                minimum = Mathf.Min(minimum, value);
                maximum = Mathf.Max(maximum, value);

                // Treat the repeat boundary as one more neighboring texel step per row or column.
                if (x + 1 < size)
                {
                    adjacentX += Mathf.Abs(value - ReadChannel(pixels[index + 1], channelIndex));
                }
                else
                {
                    seamX += Mathf.Abs(value - ReadChannel(pixels[y * size], channelIndex));
                }

                if (y + 1 < size)
                {
                    adjacentY += Mathf.Abs(value - ReadChannel(pixels[index + size], channelIndex));
                }
                else
                {
                    seamY += Mathf.Abs(value - ReadChannel(pixels[x], channelIndex));
                }
            }
        }

        Assert.That(sum / pixels.Length, Is.InRange(0.15f, 0.85f), $"{channel} mean");
        Assert.That(maximum - minimum, Is.GreaterThan(0.5f), $"{channel} dynamic range");

        int interiorSteps = size * (size - 1);
        const float seamTolerance = 0.02f;
        const float relativeMargin = 1.15f;
        Assert.That(seamX / size, Is.LessThanOrEqualTo(relativeMargin * adjacentX / interiorSteps + seamTolerance),
            $"{channel} left/right continuity");
        Assert.That(seamY / size, Is.LessThanOrEqualTo(relativeMargin * adjacentY / interiorSteps + seamTolerance),
            $"{channel} bottom/top continuity");
    }

    private static float ReadChannel(Color32 texel, int channelIndex)
    {
        switch (channelIndex)
        {
            case 0: return texel.r / 255f;
            case 1: return texel.g / 255f;
            case 2: return texel.b / 255f;
            default: return texel.a / 255f;
        }
    }
}
