#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Rescatter
{
  /// <summary>Lifts a <see cref="RescatterRecipe"/>'s kinds out of its source, lays its layers over the clean ground, and bakes the result into textures and a terrain layer.</summary>
  static class RescatterBake
  {
    // One decal's pictures: colour with alpha, how far it stands above the ground or lies below it (in the mask's height
    // units), and its own normals when it has them. Parts lifted from the source carry their size in centimetres; a
    // sunken one (a crack, a footprint) is pressed into the ground where it is laid.
    public sealed class Sprite
    {
      public RescatterImage Albedo = null!;
      public float[] Height = Array.Empty<float>();
      public RescatterImage? Normal;
      public float NativeCm;
      public bool Sunken;
      public int Width => Albedo.Width;
      public int Rows => Albedo.Height;
    }

    /// <summary>The source with the kinds' parts lifted out of it: the clean ground, and each kind's parts.</summary>
    public sealed class Prepared
    {
      public string Signature = "";
      public RescatterImage Albedo = null!;
      public RescatterImage? Normal;
      public RescatterImage Mask = null!;
      public List<Sprite>[] Parts = Array.Empty<List<Sprite>>();
      public Color32[] Ground = Array.Empty<Color32>();
    }

    static readonly Dictionary<string, Prepared> s_prepared = new();
    static readonly Dictionary<string, List<Sprite>> s_ownSprites = new();

    // What the clean ground depends on: the source, its pieces, and which pieces each kind holds and joins.
    static string SignatureOf(RescatterRecipe recipe)
    {
      var text = new System.Text.StringBuilder(Pieces.HashOf(recipe));
      foreach (var k in recipe.Kinds)
      {
        text.Append('|').Append(k.JoinCm).Append(':');
        foreach (var at in k.Pieces) text.Append(at.x).Append(',').Append(at.y).Append(';');
      }
      return Hash128.Compute(text.ToString()).ToString();
    }

    /// <summary>The recipe's last preparation, if nothing it depends on has changed since.</summary>
    public static Prepared? PreparedOf(RescatterRecipe recipe) =>
      s_prepared.TryGetValue(AssetDatabase.GetAssetPath(recipe), out var p) && p.Signature == SignatureOf(recipe) ? p : null;

    public static Prepared Prepare(RescatterRecipe recipe)
    {
      if (PreparedOf(recipe) is { } cached) return cached;
      if (recipe.BaseAlbedo == null) throw new InvalidOperationException("The recipe has no source albedo.");
      var albedo = RescatterImage.Read(recipe.BaseAlbedo);
      int sw = albedo.Width, sh = albedo.Height;
      var normal = recipe.BaseNormal != null ? RescatterImage.Read(recipe.BaseNormal, sw, sh) : null;
      var mask = recipe.BaseMask != null ? RescatterImage.Read(recipe.BaseMask, sw, sh) : Flat(sw, sh);
      var map = Pieces.Get(recipe, albedo, recipe.BaseMask != null ? mask : null);
      var parts = Lift(recipe, map, albedo, normal, mask);
      var ground = Shaded(albedo, normal, recipe.BaseMask != null ? mask : null);
      var prepared = new Prepared
      {
        Signature = SignatureOf(recipe), Albedo = albedo, Normal = normal, Mask = mask, Parts = parts, Ground = ground,
      };
      s_prepared[AssetDatabase.GetAssetPath(recipe)] = prepared;
      return prepared;
    }

    /// <summary>The layers laid over the clean ground at one resolution: colour, the mask's channels and normals.</summary>
    public sealed class Assembled
    {
      public int Size;
      public float[] R = null!, G = null!, B = null!, Metal = null!, Ao = null!, Height = null!, Smooth = null!;
      public float[] Nx = null!, Ny = null!, Nz = null!;
      public int Laid;
    }

    /// <summary>The result at a small size, lit from the upper left, to watch while tuning.</summary>
    public static Color32[] Preview(RescatterRecipe recipe, int size)
    {
      var a = Assemble(recipe, Prepare(recipe), size);
      var pixels = new Color32[size * size];
      for (int i = 0; i < pixels.Length; i++)
        pixels[i] = Lit(a.R[i], a.G[i], a.B[i], new Vector3(a.Nx[i], a.Ny[i], a.Nz[i]), a.Ao[i]);
      return pixels;
    }

    static readonly Vector3 s_light = new Vector3(-0.45f, 0.45f, 0.77f).normalized;

    /// <summary>A colour lit the way every view of a recipe is: one light from the upper left, the occlusion darkening it.</summary>
    public static Color32 Lit(float r, float g, float b, Vector3 normal, float occlusion)
    {
      float l = Mathf.Clamp(0.45f + 0.75f * Vector3.Dot(normal, s_light), 0.3f, 1.3f) * Mathf.Lerp(0.7f, 1f, occlusion);
      return new Color(r * l, g * l, b * l, 1f);
    }

    /// <summary>A texture set lit like the preview; without a normal map it is lit flat, without a mask unoccluded.</summary>
    public static Color32[] Shaded(RescatterImage albedo, RescatterImage? normal, RescatterImage? mask)
    {
      var pixels = new Color32[albedo.Width * albedo.Height];
      for (int i = 0; i < pixels.Length; i++)
        pixels[i] = Lit(albedo[0][i], albedo[1][i], albedo[2][i], normal != null ? normal.Normal(i) : Vector3.forward, mask != null ? mask[1][i] : 1f);
      return pixels;
    }

    public static string Run(RescatterRecipe recipe)
    {
      var watch = System.Diagnostics.Stopwatch.StartNew();
      var prepared = Prepare(recipe);
      int size = Mathf.Clamp(Mathf.RoundToInt(recipe.Tile * recipe.PixelsPerMetre), 64, 4096);
      var a = Assemble(recipe, prepared, size);
      string stem = $"{Folder(recipe)}/{recipe.name}";
      WriteSet(stem, size, size, i => new Color(a.R[i], a.G[i], a.B[i], 1f),
        i => new Color(a.Nx[i] * 0.5f + 0.5f, a.Ny[i] * 0.5f + 0.5f, a.Nz[i] * 0.5f + 0.5f, 1f),
        i => new Color(a.Metal[i], a.Ao[i], Mathf.Clamp01(a.Height[i]), a.Smooth[i]));
      WriteLayer(recipe, stem);
      int lifted = 0;
      foreach (var list in prepared.Parts) lifted += list.Count;
      return $"Baked {size} px over {recipe.Tile} m: {lifted} parts lifted, {a.Laid} decals laid, {watch.ElapsedMilliseconds / 1000f:0.0} s";
    }

    static Assembled Assemble(RescatterRecipe recipe, Prepared prepared, int size)
    {
      var albedo = prepared.Albedo;
      var normal = prepared.Normal;
      var mask = prepared.Mask;
      int sw = albedo.Width, sh = albedo.Height;

      // The output: the source repeated a whole number of times over the tile.
      float ppm = size / recipe.Tile;
      int repeats = Mathf.Max(1, Mathf.RoundToInt(recipe.Tile / Mathf.Max(recipe.BaseTile, 0.01f)));
      int n = size * size;
      var r = new float[n]; var g = new float[n]; var b = new float[n];
      var metal = new float[n]; var ao = new float[n]; var height = new float[n]; var smooth = new float[n];
      var nx = new float[n]; var ny = new float[n]; var nz = new float[n];
      for (int y = 0; y < size; y++)
      for (int x = 0; x < size; x++)
      {
        int i = y * size + x;
        float u = (x + 0.5f) / size * repeats * sw, v = (y + 0.5f) / size * repeats * sh;
        r[i] = albedo.Sample(0, u, v); g[i] = albedo.Sample(1, u, v); b[i] = albedo.Sample(2, u, v);
        metal[i] = mask.Sample(0, u, v); ao[i] = mask.Sample(1, u, v); height[i] = mask.Sample(2, u, v); smooth[i] = mask.Sample(3, u, v);
        Vector3 nn = normal != null ? NormalAt(normal, u, v) : Vector3.forward;
        nx[i] = nn.x; ny[i] = nn.y; nz[i] = nn.z;
      }
      var ground = (float[])height.Clone();
      // Height added by decals that bring no normals of their own; their slopes are added to the normals at the end.
      var bare = new float[n];

      int laid = 0;
      for (int s = 0; s < recipe.Layers.Count; s++)
      {
        var set = recipe.Layers[s];
        if (!set.Enabled) continue;
        bool ownTextures = string.IsNullOrEmpty(set.Source);
        int kindIndex = ownTextures ? -1 : recipe.Kinds.FindIndex(k => k.Name == set.Source);
        if (!ownTextures && (kindIndex < 0 || kindIndex >= prepared.Parts.Length)) continue;
        var sprites = ownTextures ? Sprites(set) : prepared.Parts[kindIndex];
        if (sprites.Count == 0) continue;
        var rng = new System.Random(recipe.Seed * 7919 + s * 977);
        var coverage = new float[n];
        float sizeSum = 0f;
        var placed = Place(set, recipe.Tile, rng);
        foreach (var spot in placed)
        {
          var (px, py) = spot;
          var sprite = sprites[rng.Next(sprites.Count)];
          float cm = sprite.NativeCm > 0f
            ? sprite.NativeCm * Mathf.Lerp(set.Scale.x, set.Scale.y, (float)rng.NextDouble())
            : Mathf.Lerp(set.SizeCm.x, set.SizeCm.y, (float)rng.NextDouble());
          float angle = Mathf.Lerp(set.Rotation.x, set.Rotation.y, (float)rng.NextDouble()) * Mathf.Deg2Rad;
          float bright = Mathf.Lerp(set.Brightness.x, set.Brightness.y, (float)rng.NextDouble());
          // A part keeps its own height and is raised by the layer's height (a sunken one pressed in by it); a texture of
          // your own stands that high.
          float units = set.HeightCm / Mathf.Max(recipe.HeightRangeCm, 0.01f);
          float heightScale = sprite.NativeCm > 0f ? 1f : units;
          float lift = sprite.NativeCm > 0f ? (sprite.Sunken ? -units : units) : 0f;
          // Kept inside, the spot is mapped into the part of the tile its reach leaves clear of the edges, so the spread
          // stays even; the reach is the half-diagonal of a part turned to any angle.
          if (recipe.KeepInside)
          {
            float reach = cm / 100f * 0.71f;
            if (2f * reach >= recipe.Tile) continue;
            px = reach + px / recipe.Tile * (recipe.Tile - 2f * reach);
            py = reach + py / recipe.Tile * (recipe.Tile - 2f * reach);
          }
          sizeSum += cm;
          laid++;
          Stamp(sprite, px * ppm, py * ppm, cm / 100f * ppm, angle, bright, heightScale, lift, size,
            r, g, b, height, ground, bare, nx, ny, nz, coverage);
        }
        if (set.ContactShadow > 0f && placed.Count > 0)
        {
          int radius = Mathf.Max(1, Mathf.RoundToInt(sizeSum / placed.Count / 100f * ppm * 0.2f));
          var spread = RescatterImage.Blur(coverage, size, size, radius);
          for (int i = 0; i < n; i++)
          {
            float shade = Mathf.Clamp01((spread[i] - coverage[i]) * 2f) * set.ContactShadow;
            r[i] *= 1f - shade; g[i] *= 1f - shade; b[i] *= 1f - shade; ao[i] *= 1f - shade * 0.5f;
          }
        }
      }

      // Slopes of the height decals added without normals of their own.
      float metresPerUnit = recipe.HeightRangeCm / 100f, step = 1f / ppm;
      for (int y = 0; y < size; y++)
      for (int x = 0; x < size; x++)
      {
        int i = y * size + x;
        float dx = (bare[y * size + (x + 1) % size] - bare[y * size + (x - 1 + size) % size]) * metresPerUnit / (2f * step);
        float dy = (bare[((y + 1) % size) * size + x] - bare[((y - 1 + size) % size) * size + x]) * metresPerUnit / (2f * step);
        var detail = new Vector3(-dx, -dy, 1f).normalized;
        var combined = new Vector3(nx[i] + detail.x, ny[i] + detail.y, nz[i] * detail.z).normalized;
        nx[i] = combined.x; ny[i] = combined.y; nz[i] = combined.z;
      }

      return new Assembled
      {
        Size = size, R = r, G = g, B = b, Metal = metal, Ao = ao, Height = height, Smooth = smooth, Nx = nx, Ny = ny, Nz = nz,
        Laid = laid,
      };
    }

    /// <summary>Writes a kind's parts as textures (colour with alpha, and height) beside the recipe, to scatter elsewhere.</summary>
    public static string ExportParts(RescatterRecipe recipe, int kind)
    {
      var prepared = Prepare(recipe);
      string name = recipe.Kinds[kind].Name;
      string folder = Folder(recipe);
      string root = $"{folder}/{recipe.name} Parts";
      if (!AssetDatabase.IsValidFolder(root)) AssetDatabase.CreateFolder(folder, $"{recipe.name} Parts");
      string target = $"{root}/{name}";
      if (!AssetDatabase.IsValidFolder(target)) AssetDatabase.CreateFolder(root, name);
      var parts = prepared.Parts[kind];
      for (int k = 0; k < parts.Count; k++)
      {
        var sprite = parts[k];
        string stem = $"{target}/{name}_{k:000}";
        RescatterImage.WritePng(stem + ".png", sprite.Width, sprite.Rows, i =>
          new Color(sprite.Albedo[0][i], sprite.Albedo[1][i], sprite.Albedo[2][i], sprite.Albedo[3][i]));
        RescatterImage.WritePng(stem + "_h.png", sprite.Width, sprite.Rows, i => new Color(sprite.Height[i], sprite.Height[i], sprite.Height[i], 1f));
        Import(stem + ".png", TextureImporterType.Default, true, alpha: true);
        Import(stem + "_h.png", TextureImporterType.Default, false, alpha: true);
      }
      return $"Exported {parts.Count} parts to {target}";
    }

    /// <summary>Writes the source with the kinds' parts lifted out, beside the recipe.</summary>
    public static string ExportGround(RescatterRecipe recipe)
    {
      var prepared = Prepare(recipe);
      string stem = $"{Folder(recipe)}/{recipe.name} Ground";
      var a = prepared.Albedo;
      var normal = prepared.Normal;
      var mask = prepared.Mask;
      WriteSet(stem, a.Width, a.Height, i => new Color(a[0][i], a[1][i], a[2][i], 1f),
        normal == null ? null : i => new Color(normal[0][i], normal[1][i], normal[2][i], normal[3][i]),
        i => new Color(mask[0][i], mask[1][i], mask[2][i], mask[3][i]));
      return $"Exported the clean ground to {stem}_a.png";
    }

    static void WriteSet(string stem, int w, int h, Func<int, Color> albedo, Func<int, Color>? normal, Func<int, Color> mask)
    {
      RescatterImage.WritePng(stem + "_a.png", w, h, albedo);
      if (normal != null) RescatterImage.WritePng(stem + "_n.png", w, h, normal);
      RescatterImage.WritePng(stem + "_mask.png", w, h, mask);
      Import(stem + "_a.png", TextureImporterType.Default, true);
      if (normal != null) Import(stem + "_n.png", TextureImporterType.NormalMap, false);
      Import(stem + "_mask.png", TextureImporterType.Default, false);
    }

    static string Folder(RescatterRecipe recipe) => Path.GetDirectoryName(AssetDatabase.GetAssetPath(recipe))!.Replace('\\', '/');

    static RescatterImage Flat(int w, int h)
    {
      var image = new RescatterImage(w, h, 4);
      Array.Fill(image[1], 1f);
      Array.Fill(image[2], 0.5f);
      return image;
    }

    static Vector3 NormalAt(RescatterImage normal, float u, float v)
    {
      float x = normal.Sample(0, u, v) * normal.Sample(3, u, v) * 2f - 1f;
      float y = normal.Sample(1, u, v) * 2f - 1f;
      return new Vector3(x, y, Mathf.Sqrt(Mathf.Max(0f, 1f - x * x - y * y)));
    }

    // A layer's own textures as decals, split into islands on request.
    static List<Sprite> Sprites(RescatterRecipe.DecalLayer set)
    {
      var key = new System.Text.StringBuilder(set.SplitIslands ? "islands" : "whole");
      foreach (var source in set.Sprites)
        key.Append('|').Append(source.Albedo == null ? "-" : AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(source.Albedo)).ToString())
          .Append(source.Height == null ? "-" : AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(source.Height)).ToString());
      if (s_ownSprites.TryGetValue(key.ToString(), out var cached)) return cached;
      var list = new List<Sprite>();
      foreach (var source in set.Sprites)
      {
        if (source.Albedo == null) continue;
        var image = RescatterImage.Read(source.Albedo);
        var heightImage = source.Height != null ? RescatterImage.Read(source.Height, image.Width, image.Height) : null;
        foreach (var part in set.SplitIslands ? Islands(image) : new List<RectInt> { new(0, 0, image.Width, image.Height) })
          list.Add(Cut(image, heightImage, part));
      }
      s_ownSprites[key.ToString()] = list;
      return list;
    }

    // A part of a sprite texture as a decal; its height from the height map, or domed from its outline.
    static Sprite Cut(RescatterImage image, RescatterImage? heightImage, RectInt part)
    {
      var albedo = new RescatterImage(part.width, part.height, 4);
      for (int y = 0; y < part.height; y++)
      for (int x = 0; x < part.width; x++)
      for (int c = 0; c < 4; c++)
        albedo[c][y * part.width + x] = image[c][(part.y + y) * image.Width + part.x + x];
      float[] height;
      if (heightImage != null)
      {
        height = new float[part.width * part.height];
        for (int y = 0; y < part.height; y++)
        for (int x = 0; x < part.width; x++)
          height[y * part.width + x] = heightImage[0][(part.y + y) * image.Width + part.x + x];
      }
      else
      {
        int radius = Mathf.Max(1, Mathf.Min(part.width, part.height) / 6);
        var dome = RescatterImage.Blur(albedo[3], part.width, part.height, radius);
        height = new float[dome.Length];
        for (int i = 0; i < dome.Length; i++) height[i] = Mathf.Sqrt(Mathf.Clamp01(dome[i] * albedo[3][i]));
      }
      return new Sprite { Albedo = albedo, Height = height };
    }

    // The bounds of every separate island of alpha in a sheet.
    static List<RectInt> Islands(RescatterImage image)
    {
      int w = image.Width, h = image.Height;
      var seen = new bool[w * h];
      var islands = new List<RectInt>();
      var stack = new Stack<int>();
      for (int start = 0; start < w * h; start++)
      {
        if (seen[start] || image[3][start] < 0.1f) continue;
        int minX = w, minY = h, maxX = 0, maxY = 0, count = 0;
        stack.Push(start);
        seen[start] = true;
        while (stack.Count > 0)
        {
          int i = stack.Pop(), x = i % w, y = i / w;
          count++;
          minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
          foreach (int j in new[] { x > 0 ? i - 1 : -1, x < w - 1 ? i + 1 : -1, y > 0 ? i - w : -1, y < h - 1 ? i + w : -1 })
            if (j >= 0 && !seen[j] && image[3][j] >= 0.1f) { seen[j] = true; stack.Push(j); }
        }
        if (count < 16) continue;
        int pad = 2;
        minX = Math.Max(0, minX - pad); minY = Math.Max(0, minY - pad);
        maxX = Math.Min(w - 1, maxX + pad); maxY = Math.Min(h - 1, maxY + pad);
        islands.Add(new RectInt(minX, minY, maxX - minX + 1, maxY - minY + 1));
      }
      return islands;
    }

    // Where a set's decals land, in metres over the tile: scattered, partly gathered into clusters, kept apart by the
    // spacing. Positions wrap, so the tile stays seamless.
    static List<(float, float)> Place(RescatterRecipe.DecalLayer set, float tile, System.Random rng)
    {
      int count = Mathf.RoundToInt(set.PerSquareMetre * tile * tile);
      var centres = new List<(float, float)>();
      int clusters = Mathf.Max(1, Mathf.RoundToInt(count * set.Clustering / 8f));
      for (int c = 0; c < clusters; c++) centres.Add(((float)rng.NextDouble() * tile, (float)rng.NextDouble() * tile));
      var placed = new List<(float, float)>();
      float spacing = set.SpacingCm / 100f, cluster = set.ClusterSizeCm / 100f;
      for (int k = 0; k < count; k++)
      {
        for (int attempt = 0; attempt < 30; attempt++)
        {
          float x, y;
          if (rng.NextDouble() < set.Clustering)
          {
            var (cx, cy) = centres[rng.Next(centres.Count)];
            x = cx + Gauss(rng) * cluster * 0.5f;
            y = cy + Gauss(rng) * cluster * 0.5f;
          }
          else
          {
            x = (float)rng.NextDouble() * tile;
            y = (float)rng.NextDouble() * tile;
          }
          x = Mathf.Repeat(x, tile);
          y = Mathf.Repeat(y, tile);
          bool clear = true;
          if (spacing > 0f)
            foreach (var (ox, oy) in placed)
            {
              float dx = Mathf.Abs(ox - x), dy = Mathf.Abs(oy - y);
              dx = Mathf.Min(dx, tile - dx); dy = Mathf.Min(dy, tile - dy);
              if (dx * dx + dy * dy < spacing * spacing) { clear = false; break; }
            }
          if (!clear) continue;
          placed.Add((x, y));
          break;
        }
      }
      return placed;
    }

    static float Gauss(System.Random rng)
    {
      double u = 1.0 - rng.NextDouble(), v = rng.NextDouble();
      return (float)(Math.Sqrt(-2.0 * Math.Log(u)) * Math.Cos(2.0 * Math.PI * v));
    }

    // One decal into the output: at (cx, cy) pixels, its longest side sizePx, turned by angle. It lies on the ground
    // and goes over what is already there unless that stands higher.
    static void Stamp(Sprite sprite, float cx, float cy, float sizePx, float angle, float bright, float heightScale, float lift,
      int size,
      float[] r, float[] g, float[] b, float[] height, float[] ground, float[] bare, float[] nx, float[] ny, float[] nz,
      float[] coverage)
    {
      float scale = sizePx / Mathf.Max(sprite.Width, sprite.Rows);
      float reach = sizePx * 0.75f;
      float cos = Mathf.Cos(angle), sin = Mathf.Sin(angle);
      int x0 = Mathf.FloorToInt(cx - reach), x1 = Mathf.CeilToInt(cx + reach);
      int y0 = Mathf.FloorToInt(cy - reach), y1 = Mathf.CeilToInt(cy + reach);
      for (int py = y0; py <= y1; py++)
      for (int px = x0; px <= x1; px++)
      {
        float dx = px + 0.5f - cx, dy = py + 0.5f - cy;
        float sx = (dx * cos + dy * sin) / scale + sprite.Width * 0.5f;
        float sy = (-dx * sin + dy * cos) / scale + sprite.Rows * 0.5f;
        if (sx < 0f || sy < 0f || sx >= sprite.Width || sy >= sprite.Rows) continue;
        float a = sprite.Albedo.SampleClamped(3, sx, sy);
        if (a < 0.01f) continue;
        int i = ((py % size + size) % size) * size + (px % size + size) % size;
        float hs = SampleArray(sprite.Height, sprite.Width, sprite.Rows, sx, sy) * heightScale + lift * a;
        float top = ground[i] + hs;
        // A raised part goes over what is there unless that stands higher; a sunken one is pressed into the ground and
        // never through something lying on it.
        if (sprite.Sunken ? height[i] > ground[i] + 0.01f : top + 0.01f < height[i]) continue;
        r[i] = Mathf.Lerp(r[i], sprite.Albedo.SampleClamped(0, sx, sy) * bright, a);
        g[i] = Mathf.Lerp(g[i], sprite.Albedo.SampleClamped(1, sx, sy) * bright, a);
        b[i] = Mathf.Lerp(b[i], sprite.Albedo.SampleClamped(2, sx, sy) * bright, a);
        height[i] = Mathf.Lerp(height[i], top, a);
        coverage[i] = Mathf.Max(coverage[i], a);
        if (sprite.Normal != null)
        {
          int si = Mathf.Clamp((int)sy, 0, sprite.Rows - 1) * sprite.Width + Mathf.Clamp((int)sx, 0, sprite.Width - 1);
          var sn = sprite.Normal.Normal(si);
          // The sprite's normal turns with it.
          float rx = sn.x * cos - sn.y * sin, ry = sn.x * sin + sn.y * cos;
          nx[i] = Mathf.Lerp(nx[i], rx, a); ny[i] = Mathf.Lerp(ny[i], ry, a); nz[i] = Mathf.Lerp(nz[i], sn.z, a);
        }
        else
        {
          bare[i] = Mathf.Lerp(bare[i], sprite.Sunken ? Mathf.Min(bare[i], hs) : Mathf.Max(bare[i], hs), a);
        }
      }
    }

    static float SampleArray(float[] values, int w, int h, float x, float y)
    {
      x = Mathf.Clamp(x - 0.5f, 0f, w - 1.001f);
      y = Mathf.Clamp(y - 0.5f, 0f, h - 1.001f);
      int x0 = (int)x, y0 = (int)y;
      float tx = x - x0, ty = y - y0;
      float a = Mathf.Lerp(values[y0 * w + x0], values[y0 * w + x0 + 1], tx);
      float b = Mathf.Lerp(values[(y0 + 1) * w + x0], values[(y0 + 1) * w + x0 + 1], tx);
      return Mathf.Lerp(a, b, ty);
    }

    // Lifts every kind's parts out of the source, as that kind's decals, and fills the holes with ground.
    static List<Sprite>[] Lift(RescatterRecipe recipe, PieceMap map, RescatterImage albedo, RescatterImage? normal, RescatterImage mask)
    {
      int w = albedo.Width, h = albedo.Height, n = w * h;
      var kindOf = Pieces.KindsOf(recipe, map);
      var parts = Pieces.Parts(recipe, map, kindOf);
      var result = new List<Sprite>[recipe.Kinds.Count];
      for (int k = 0; k < result.Length; k++) result[k] = new List<Sprite>();
      if (parts.Count == 0) return result;
      float pxPerCm = w / (Mathf.Max(recipe.BaseTile, 0.01f) * 100f);
      var heightMap = mask[2];

      // Which part each pixel belongs to (-1: none), and the parts' bounds.
      var partOf = new int[n];
      Array.Fill(partOf, -1);
      var bounds = new RectInt[parts.Count];
      int widest = 2;
      for (int q = 0; q < parts.Count; q++)
      {
        RectInt b = default;
        bool first = true;
        foreach (int p in parts[q].Pieces)
        {
          foreach (int i in map.PixelsOf(p)) partOf[i] = q;
          var pb = map.Pieces[p].Bounds;
          if (first) b = pb;
          else
          {
            // Pieces of one part lie near each other; bring each next to the first across the edges.
            int dx = Mathf.RoundToInt((b.center.x - pb.center.x) / w) * w, dy = Mathf.RoundToInt((b.center.y - pb.center.y) / h) * h;
            pb.position += new Vector2Int(dx, dy);
            int xMin = Math.Min(b.xMin, pb.xMin), yMin = Math.Min(b.yMin, pb.yMin);
            b = new RectInt(xMin, yMin, Math.Max(b.xMax, pb.xMax) - xMin, Math.Max(b.yMax, pb.yMax) - yMin);
          }
          first = false;
        }
        bounds[q] = b;
        widest = Math.Max(widest, Math.Max(b.width, b.height));
      }
      // The ground under a part: the height around it, blurred wider than the parts are.
      var around = RescatterImage.Blur(heightMap, w, h, Mathf.Clamp(widest / 2, 2, w / 8));

      var taken = new bool[n];
      for (int i = 0; i < n; i++) taken[i] = partOf[i] >= 0;
      // What is lifted: the parts grown a little (to take their dark rims with them) and feathered.
      var lift = RescatterImage.Blur(ToFloat(taken), w, h, 4);
      for (int i = 0; i < n; i++) lift[i] = Mathf.Clamp01(lift[i] * 2.5f);
      // A part's decal is cut a little wider than the part, so its rim comes with it.
      var outline = RescatterImage.Blur(ToFloat(taken), w, h, 2);
      for (int i = 0; i < n; i++) outline[i] = Mathf.Clamp01(outline[i] * 2.5f);

      // Every part is lifted before any hole is filled, and holes fill only from ground no part or piece touches.
      var holes = new List<RectInt>();
      for (int q = 0; q < parts.Count; q++)
      {
        var b = bounds[q];
        var padded = new RectInt(b.x - 4, b.y - 4, b.width + 8, b.height + 8);
        holes.Add(padded);
        // A part is laid with its decal's longest side at this size, so this is that side, and the part keeps its size.
        float cm = Mathf.Max(padded.width, padded.height) / pxPerCm;
        result[parts[q].Kind].Add(Cut(albedo, normal, heightMap, around, outline, partOf, q, padded, cm));
      }
      var covered = new bool[n];
      for (int i = 0; i < n; i++) covered[i] = lift[i] > 0.02f || map.Label[i] > 0;
      var rng = new System.Random(recipe.Seed);
      foreach (var b in holes) Fill(albedo, normal, mask, lift, covered, b, w, h, rng);
      return result;
    }

    static float[] ToFloat(bool[] values)
    {
      var result = new float[values.Length];
      for (int i = 0; i < values.Length; i++) result[i] = values[i] ? 1f : 0f;
      return result;
    }

    static int Wrap(int v, int n) => ((v % n) + n) % n;

    // One part as a decal: its colour, normals and height above the ground around it, cut to its own outline (a part
    // next to it is not taken along).
    static Sprite Cut(RescatterImage albedo, RescatterImage? normal, float[] heightMap, float[] around, float[] outline, int[] partOf,
      int part, RectInt b, float cm)
    {
      int w = albedo.Width, h = albedo.Height;
      var image = new RescatterImage(b.width, b.height, 4);
      var height = new float[b.width * b.height];
      var normals = normal != null ? new RescatterImage(b.width, b.height, 4) : null;
      for (int y = 0; y < b.height; y++)
      for (int x = 0; x < b.width; x++)
      {
        int si = Wrap(b.y + y, h) * w + Wrap(b.x + x, w), di = y * b.width + x;
        int owner = partOf[si];
        float a = owner == part || owner < 0 ? outline[si] : 0f;
        for (int c = 0; c < 3; c++) image[c][di] = albedo[c][si];
        image[3][di] = a;
        height[di] = (heightMap[si] - around[si]) * a;
        if (normals != null) for (int c = 0; c < 4; c++) normals[c][di] = normal![c][si];
      }
      // Only a part lying below the ground overall keeps negative height: a raised part's low edge (a leaf's stem) would
      // otherwise fall under the ground where it is laid and not be drawn.
      float sum = 0f;
      foreach (float v in height) sum += v;
      bool sunken = sum < 0f;
      if (!sunken)
        for (int i = 0; i < height.Length; i++) height[i] = Mathf.Max(0f, height[i]);
      return new Sprite { Albedo = image, Height = height, Normal = normals, NativeCm = cm, Sunken = sunken };
    }

    // Fills a lifted patch with the base from nearby stretches of clear ground: stretches are tried clearest first, and
    // each pixel takes the first one that is clear ground right there, so no fill copies in a feature.
    static void Fill(RescatterImage albedo, RescatterImage? normal, RescatterImage mask, float[] lift, bool[] covered, RectInt b,
      int w, int h, System.Random rng)
    {
      int span = Math.Max(b.width, b.height);
      var offsets = new List<(int X, int Y, int Hits)>();
      for (int k = 0; k < 24; k++)
      {
        float angle = (float)(rng.NextDouble() * Math.PI * 2.0);
        float distance = span * (1.5f + (float)rng.NextDouble() * 2.5f);
        int ox = Mathf.RoundToInt(Mathf.Cos(angle) * distance), oy = Mathf.RoundToInt(Mathf.Sin(angle) * distance);
        int hits = 0;
        for (int y = 0; y < b.height; y += 2)
        for (int x = 0; x < b.width; x += 2)
          if (covered[Wrap(b.y + y + oy, h) * w + Wrap(b.x + x + ox, w)]) hits++;
        offsets.Add((ox, oy, hits));
      }
      offsets.Sort((p, q) => p.Hits.CompareTo(q.Hits));

      // Where each pixel borrows from.
      var from = new int[b.width * b.height];
      for (int y = 0; y < b.height; y++)
      for (int x = 0; x < b.width; x++)
      {
        int choice = Wrap(b.y + y + offsets[0].Y, h) * w + Wrap(b.x + x + offsets[0].X, w);
        foreach (var (ox, oy, _) in offsets)
        {
          int si = Wrap(b.y + y + oy, h) * w + Wrap(b.x + x + ox, w);
          if (!covered[si]) { choice = si; break; }
        }
        from[y * b.width + x] = choice;
      }

      // The borrowed ground takes the shade and height of the ground around the hole: the difference between the two,
      // measured over the feathered edge, is added to what is copied in.
      var delta = new float[7];
      float weight = 0f;
      for (int y = 0; y < b.height; y++)
      for (int x = 0; x < b.width; x++)
      {
        int di = Wrap(b.y + y, h) * w + Wrap(b.x + x, w), si = from[y * b.width + x];
        float t = lift[di];
        if (t <= 0.02f || t >= 0.6f) continue;
        for (int c = 0; c < 3; c++) delta[c] += albedo[c][di] - albedo[c][si];
        for (int c = 0; c < 4; c++) delta[3 + c] += mask[c][di] - mask[c][si];
        weight += 1f;
      }
      if (weight > 0f) for (int c = 0; c < delta.Length; c++) delta[c] /= weight;
      for (int y = 0; y < b.height; y++)
      for (int x = 0; x < b.width; x++)
      {
        int di = Wrap(b.y + y, h) * w + Wrap(b.x + x, w), si = from[y * b.width + x];
        float t = lift[di];
        if (t <= 0f) continue;
        for (int c = 0; c < 3; c++) albedo[c][di] = Mathf.Lerp(albedo[c][di], albedo[c][si] + delta[c], t);
        for (int c = 0; c < 4; c++) mask[c][di] = Mathf.Lerp(mask[c][di], mask[c][si] + delta[3 + c], t);
        if (normal != null) for (int c = 0; c < 4; c++) normal[c][di] = Mathf.Lerp(normal[c][di], normal[c][si], t);
      }
    }

    static void Import(string path, TextureImporterType type, bool srgb, bool alpha = false)
    {
      AssetDatabase.ImportAsset(path);
      if (AssetImporter.GetAtPath(path) is not TextureImporter importer) return;
      importer.textureType = type;
      importer.sRGBTexture = srgb;
      importer.wrapMode = alpha ? TextureWrapMode.Clamp : TextureWrapMode.Repeat;
      importer.alphaIsTransparency = alpha && srgb;
      importer.mipmapEnabled = true;
      importer.SaveAndReimport();
    }

    static void WriteLayer(RescatterRecipe recipe, string stem)
    {
      var layer = recipe.Layer;
      if (layer == null)
      {
        layer = new TerrainLayer();
        AssetDatabase.CreateAsset(layer, stem + ".terrainlayer");
        recipe.Layer = layer;
        EditorUtility.SetDirty(recipe);
      }
      if (recipe.Template != null)
      {
        var t = recipe.Template;
        layer.diffuseRemapMin = t.diffuseRemapMin; layer.diffuseRemapMax = t.diffuseRemapMax;
        layer.maskMapRemapMin = t.maskMapRemapMin; layer.maskMapRemapMax = t.maskMapRemapMax;
        layer.normalScale = t.normalScale; layer.metallic = t.metallic; layer.smoothness = t.smoothness;
        layer.specular = t.specular;
      }
      layer.diffuseTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(stem + "_a.png");
      layer.normalMapTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(stem + "_n.png");
      layer.maskMapTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(stem + "_mask.png");
      layer.tileSize = new Vector2(recipe.Tile, recipe.Tile);
      EditorUtility.SetDirty(layer);
      AssetDatabase.SaveAssetIfDirty(layer);
      AssetDatabase.SaveAssetIfDirty(recipe);
    }
  }
}
