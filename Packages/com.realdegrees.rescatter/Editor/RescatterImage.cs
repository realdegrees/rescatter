#nullable enable
using System;
using System.IO;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace Rescatter
{
  /// <summary>
  /// A texture's pixels as floats, one array per channel, read raw through the GPU so any import works (compressed, not
  /// readable, any colour space): a value is what the file stores, 0 to 1. Images tile: sampling and filtering wrap
  /// around the edges.
  /// </summary>
  sealed class RescatterImage
  {
    public readonly int Width, Height;
    public readonly float[][] Channels;

    public RescatterImage(int width, int height, int channels)
    {
      Width = width;
      Height = height;
      Channels = new float[channels][];
      for (int c = 0; c < channels; c++) Channels[c] = new float[width * height];
    }

    public float[] this[int channel] => Channels[channel];

    /// <summary>Reads a texture at its own size, or at <paramref name="width"/> × <paramref name="height"/>.</summary>
    public static RescatterImage Read(Texture texture, int width = 0, int height = 0)
    {
      width = width > 0 ? width : texture.width;
      height = height > 0 ? height : texture.height;
      bool srgb = GraphicsFormatUtility.IsSRGBFormat(texture.graphicsFormat);
      var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32,
        srgb ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
      var copy = new Texture2D(width, height, TextureFormat.RGBA32, false, !srgb);
      var active = RenderTexture.active;
      try
      {
        UnityEngine.Graphics.Blit(texture, target);
        RenderTexture.active = target;
        copy.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
        copy.Apply(false);
        var pixels = copy.GetPixels32();
        var image = new RescatterImage(width, height, 4);
        for (int i = 0; i < pixels.Length; i++)
        {
          image.Channels[0][i] = pixels[i].r / 255f;
          image.Channels[1][i] = pixels[i].g / 255f;
          image.Channels[2][i] = pixels[i].b / 255f;
          image.Channels[3][i] = pixels[i].a / 255f;
        }
        return image;
      }
      finally
      {
        RenderTexture.active = active;
        RenderTexture.ReleaseTemporary(target);
        UnityEngine.Object.DestroyImmediate(copy);
      }
    }

    static int Wrap(int v, int n) => ((v % n) + n) % n;

    public float At(int channel, int x, int y) => Channels[channel][Wrap(y, Height) * Width + Wrap(x, Width)];

    /// <summary>Bilinear sample at a point in pixels, wrapping.</summary>
    public float Sample(int channel, float x, float y)
    {
      x -= 0.5f;
      y -= 0.5f;
      int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
      float tx = x - x0, ty = y - y0;
      float a = Mathf.Lerp(At(channel, x0, y0), At(channel, x0 + 1, y0), tx);
      float b = Mathf.Lerp(At(channel, x0, y0 + 1), At(channel, x0 + 1, y0 + 1), tx);
      return Mathf.Lerp(a, b, ty);
    }

    /// <summary>Bilinear sample at a point in pixels, clamped to the image (for sprites, which do not tile).</summary>
    public float SampleClamped(int channel, float x, float y)
    {
      x = Mathf.Clamp(x - 0.5f, 0f, Width - 1.001f);
      y = Mathf.Clamp(y - 0.5f, 0f, Height - 1.001f);
      int x0 = (int)x, y0 = (int)y;
      float tx = x - x0, ty = y - y0;
      var c = Channels[channel];
      float a = Mathf.Lerp(c[y0 * Width + x0], c[y0 * Width + x0 + 1], tx);
      float b = Mathf.Lerp(c[(y0 + 1) * Width + x0], c[(y0 + 1) * Width + x0 + 1], tx);
      return Mathf.Lerp(a, b, ty);
    }

    /// <summary>A wrapped box blur of one channel, three passes for a near-gaussian falloff.</summary>
    public static float[] Blur(float[] source, int width, int height, int radius)
    {
      var a = (float[])source.Clone();
      if (radius < 1) return a;
      var b = new float[a.Length];
      for (int pass = 0; pass < 3; pass++)
      {
        BoxLine(a, b, width, height, radius, true);
        BoxLine(b, a, width, height, radius, false);
      }
      return a;
    }

    static void BoxLine(float[] from, float[] to, int width, int height, int radius, bool horizontal)
    {
      int lines = horizontal ? height : width, length = horizontal ? width : height;
      float scale = 1f / (radius * 2 + 1);
      for (int line = 0; line < lines; line++)
      {
        int Index(int i) => horizontal ? line * width + Wrap(i, width) : Wrap(i, height) * width + line;
        float sum = 0f;
        for (int i = -radius; i <= radius; i++) sum += from[Index(i)];
        for (int i = 0; i < length; i++)
        {
          to[Index(i)] = sum * scale;
          sum += from[Index(i + radius + 1)] - from[Index(i - radius)];
        }
      }
    }

    /// <summary>A tangent-space normal unpacked from a normal map's raw values (works for both packings Unity uses).</summary>
    public Vector3 Normal(int index)
    {
      float x = Channels[0][index] * Channels[3][index] * 2f - 1f;
      float y = Channels[1][index] * 2f - 1f;
      float z = Mathf.Sqrt(Mathf.Max(0f, 1f - x * x - y * y));
      return new Vector3(x, y, z);
    }

    public static void WritePng(string path, int width, int height, Func<int, Color> pixel)
    {
      var texture = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
      var pixels = new Color32[width * height];
      for (int i = 0; i < pixels.Length; i++) pixels[i] = pixel(i);
      texture.SetPixels32(pixels);
      texture.Apply(false);
      File.WriteAllBytes(path, texture.EncodeToPNG());
      UnityEngine.Object.DestroyImmediate(texture);
    }
  }
}
