#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace Rescatter
{
  /// <summary>
  /// The pieces a source was cut into: a label per source pixel, what each piece measures, and how the pieces merge into
  /// groups as the allowed difference grows (one list of merges per colour class, from average linkage over shape
  /// differences), so any spread is a cut of the same list.
  /// </summary>
  sealed class PieceMap
  {
    public struct Piece
    {
      /// <summary>Bounds in source pixels, unwrapped: a piece across an edge runs past it.</summary>
      public RectInt Bounds;
      public int Pixels;
      public int Class;
      public float Peak;
      /// <summary>A pixel of the piece, which names it in a kind.</summary>
      public Vector2Int Anchor;
    }

    public struct Merge
    {
      public int A, B;
      public float Height;
    }

    public readonly string Hash;
    public readonly int Width, Height;
    /// <summary>Per source pixel, row 0 at the bottom: 0 for no piece, else the piece's index + 1.</summary>
    public readonly int[] Label;
    public readonly Piece[] Pieces;
    public readonly Merge[] Merges;

    public PieceMap(string hash, int width, int height, int[] label, Piece[] pieces, Merge[] merges)
    {
      Hash = hash;
      Width = width;
      Height = height;
      Label = label;
      Pieces = pieces;
      Merges = merges;
    }

    public int PieceAt(int x, int y) => x < 0 || y < 0 || x >= Width || y >= Height ? -1 : Label[y * Width + x] - 1;

    public IEnumerable<int> PixelsOf(int piece)
    {
      var b = Pieces[piece].Bounds;
      for (int y = b.yMin; y < b.yMax; y++)
      for (int x = b.xMin; x < b.xMax; x++)
      {
        int i = Wrap(y, Height) * Width + Wrap(x, Width);
        if (Label[i] == piece + 1) yield return i;
      }
    }

    /// <summary>The groups at a spread: the group of every piece, and the groups largest first.</summary>
    public (int[] GroupOf, List<List<int>> Groups) GroupsAt(float spread)
    {
      var parent = new int[Pieces.Length];
      for (int i = 0; i < parent.Length; i++) parent[i] = i;
      int Find(int i)
      {
        while (parent[i] != i) i = parent[i] = parent[parent[i]];
        return i;
      }
      foreach (var m in Merges)
        if (m.Height <= spread) parent[Find(m.A)] = Find(m.B);
      var byRoot = new Dictionary<int, List<int>>();
      for (int p = 0; p < Pieces.Length; p++)
      {
        int r = Find(p);
        if (!byRoot.TryGetValue(r, out var list)) byRoot[r] = list = new List<int>();
        list.Add(p);
      }
      var groups = new List<List<int>>(byRoot.Values);
      groups.Sort((a, b) => b.Count.CompareTo(a.Count));
      var groupOf = new int[Pieces.Length];
      for (int g = 0; g < groups.Count; g++)
        foreach (int p in groups[g]) groupOf[p] = g;
      return (groupOf, groups);
    }

    public static int Wrap(int v, int n) => ((v % n) + n) % n;
  }

  /// <summary>Cuts a recipe's source into pieces and orders them by shape, kept in memory and under Library until the source changes.</summary>
  static class Pieces
  {
    // Raised whenever cutting or comparing changes, so pieces kept under Library are found again.
    const int Version = 3;
    const int Grid = 32, Words = Grid * Grid / 64;
    static readonly float[] Turns = { -12f, -6f, 0f, 6f, 12f };
    static readonly Dictionary<string, PieceMap> s_maps = new();

    public static string HashOf(RescatterRecipe recipe)
    {
      string Of(Texture2D? t) => t == null ? "-" : AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(t)).ToString();
      return Hash128.Compute($"{Version}|{Of(recipe.BaseAlbedo)}|{Of(recipe.BaseMask)}|{recipe.BaseTile}").ToString();
    }

    public static PieceMap? Cached(RescatterRecipe recipe)
    {
      string key = Key(recipe), hash = HashOf(recipe);
      if (s_maps.TryGetValue(key, out var map) && map.Hash == hash) return map;
      map = Load(key);
      if (map == null || map.Hash != hash) return null;
      s_maps[key] = map;
      return map;
    }

    public static PieceMap Get(RescatterRecipe recipe, RescatterImage? albedo = null, RescatterImage? mask = null) =>
      Cached(recipe) ?? Find(recipe, albedo, mask);

    public static PieceMap Find(RescatterRecipe recipe, RescatterImage? albedo = null, RescatterImage? mask = null, Action<string, float>? progress = null)
    {
      if (recipe.BaseAlbedo == null) throw new InvalidOperationException("The recipe has no source albedo.");
      progress?.Invoke("Reading the source", 0.05f);
      albedo ??= RescatterImage.Read(recipe.BaseAlbedo);
      int w = albedo.Width, h = albedo.Height, n = w * h;
      if (mask == null && recipe.BaseMask != null) mask = RescatterImage.Read(recipe.BaseMask, w, h);
      float pxPerCm = w / (Mathf.Max(recipe.BaseTile, 0.01f) * 100f);

      progress?.Invoke("Sorting the colours", 0.1f);
      var classOf = ColourClasses(albedo, out int classes);

      progress?.Invoke("Cutting into pieces", 0.2f);
      // A piece counts from half a square centimetre, or from a centimetre and a half long when it is thin (a straw, a
      // twig, a blade), so specks of noise stay out and slender parts do not.
      int minPixels = Mathf.Max(80, Mathf.RoundToInt(0.5f * pxPerCm * pxPerCm));
      int minLength = Mathf.RoundToInt(1.5f * pxPerCm);
      int maxPixels = n / 50;
      var label = new int[n];
      var pieces = new List<PieceMap.Piece>();
      var pixelLists = new List<int[]>();
      var stack = new Stack<int>();
      var pixels = new List<int>();
      for (int c = 0; c < classes; c++)
      {
        var m = new bool[n];
        for (int i = 0; i < n; i++) m[i] = classOf[i] == c;
        m = Open(m, w, h, stack, pixels);
        var seen = new bool[n];
        for (int start = 0; start < n; start++)
        {
          if (!m[start] || seen[start]) continue;
          pixels.Clear();
          Flood(start, m, seen, pixels, stack, w, h);
          if (pixels.Count > maxPixels || pixels.Count < 20) continue;
          var bounds = Bounds(pixels, w, h);
          if (pixels.Count < minPixels && Mathf.Max(bounds.width, bounds.height) < minLength) continue;
          float peak = 0f;
          if (mask != null) foreach (int i in pixels) peak = Mathf.Max(peak, mask[2][i]);
          pieces.Add(new PieceMap.Piece
          {
            Bounds = bounds, Pixels = pixels.Count, Class = c, Peak = peak,
            Anchor = new Vector2Int(pixels[0] % w, pixels[0] / w),
          });
          pixelLists.Add(pixels.ToArray());
          foreach (int i in pixels) label[i] = pieces.Count;
        }
      }

      progress?.Invoke("Measuring shapes", 0.35f);
      var shapes = new ulong[pieces.Count][];
      var counts = new int[pieces.Count][];
      Parallel.For(0, pieces.Count, p => (shapes[p], counts[p]) = Shapes(pixelLists[p], w, h));

      var merges = new List<PieceMap.Merge>();
      for (int c = 0; c < classes; c++)
      {
        progress?.Invoke($"Comparing shapes ({c + 1} of {classes})", 0.45f + 0.5f * c / classes);
        var members = new List<int>();
        for (int p = 0; p < pieces.Count; p++)
          if (pieces[p].Class == c) members.Add(p);
        merges.AddRange(Link(members, pieces, shapes, counts));
      }

      var map = new PieceMap(HashOf(recipe), w, h, label, pieces.ToArray(), merges.ToArray());
      if (recipe.SortedFor != map.Hash) Resort(recipe, map);
      string key = Key(recipe);
      s_maps[key] = map;
      Save(key, map);
      return map;
    }

    /// <summary>The kind of every piece (-1: none), from the pixels the kinds hold.</summary>
    public static int[] KindsOf(RescatterRecipe recipe, PieceMap map)
    {
      var kind = new int[map.Pieces.Length];
      Array.Fill(kind, -1);
      for (int k = 0; k < recipe.Kinds.Count; k++)
        foreach (var at in recipe.Kinds[k].Pieces)
        {
          int p = map.PieceAt(at.x, at.y);
          if (p >= 0) kind[p] = k;
        }
      return kind;
    }

    /// <summary>
    /// Sorts a new cut of the source into the kinds: the pieces the kinds still reach keep their kind, and every other
    /// piece joins the kind its shape group mostly holds. A group no kind holds most of stays unsorted.
    /// </summary>
    static void Resort(RescatterRecipe recipe, PieceMap map)
    {
      recipe.SortedFor = map.Hash;
      EditorUtility.SetDirty(recipe);
      if (recipe.Kinds.Count == 0) return;
      var kindOf = KindsOf(recipe, map);
      var (_, groups) = map.GroupsAt(recipe.Spread);
      foreach (var group in groups)
      {
        var votes = new int[recipe.Kinds.Count];
        int sorted = 0;
        foreach (int p in group)
          if (kindOf[p] >= 0) { votes[kindOf[p]]++; sorted++; }
        if (sorted == 0) continue;
        int best = 0;
        for (int k = 1; k < votes.Length; k++) if (votes[k] > votes[best]) best = k;
        if (votes[best] < 0.6f * sorted) continue;
        foreach (int p in group)
          if (kindOf[p] < 0) recipe.Kinds[best].Pieces.Add(map.Pieces[p].Anchor);
      }
    }

    /// <summary>Puts pieces into a kind (-1: none, so they stay in the ground).</summary>
    public static void Assign(RescatterRecipe recipe, PieceMap map, IReadOnlyCollection<int> pieces, int kind)
    {
      recipe.SortedFor = map.Hash;
      var set = new HashSet<int>(pieces);
      foreach (var k in recipe.Kinds) k.Pieces.RemoveAll(at => set.Contains(map.PieceAt(at.x, at.y)));
      if (kind < 0 || kind >= recipe.Kinds.Count) return;
      foreach (int p in pieces) recipe.Kinds[kind].Pieces.Add(map.Pieces[p].Anchor);
    }

    /// <summary>
    /// The parts the kinds make: pieces of one kind closer than its join distance are one part. Each part is its kind and
    /// its pieces.
    /// </summary>
    public static List<(int Kind, List<int> Pieces)> Parts(RescatterRecipe recipe, PieceMap map, int[] kindOf)
    {
      int w = map.Width, h = map.Height, n = w * h;
      float pxPerCm = w / (Mathf.Max(recipe.BaseTile, 0.01f) * 100f);
      var parts = new List<(int, List<int>)>();
      for (int k = 0; k < recipe.Kinds.Count; k++)
      {
        var members = new List<int>();
        for (int p = 0; p < kindOf.Length; p++)
          if (kindOf[p] == k) members.Add(p);
        if (members.Count == 0) continue;
        int reach = Mathf.RoundToInt(recipe.Kinds[k].JoinCm * pxPerCm * 0.5f);
        if (reach <= 0)
        {
          foreach (int p in members) parts.Add((k, new List<int> { p }));
          continue;
        }
        var grown = new bool[n];
        foreach (int p in members) foreach (int i in map.PixelsOf(p)) grown[i] = true;
        for (int s = 0; s < reach; s++) grown = Dilate(grown, w, h);
        var region = new int[n];
        var seen = new bool[n];
        var stack = new Stack<int>();
        var spread = new List<int>();
        int regions = 0;
        foreach (int p in members)
        {
          var a = map.Pieces[p].Anchor;
          int start = a.y * w + a.x;
          if (seen[start]) continue;
          spread.Clear();
          Flood(start, grown, seen, spread, stack, w, h);
          regions++;
          foreach (int i in spread) region[i] = regions;
        }
        var byRegion = new Dictionary<int, List<int>>();
        foreach (int p in members)
        {
          var a = map.Pieces[p].Anchor;
          int r = region[a.y * w + a.x];
          if (!byRegion.TryGetValue(r, out var list)) byRegion[r] = list = new List<int>();
          list.Add(p);
        }
        foreach (var list in byRegion.Values) parts.Add((k, list));
      }
      return parts;
    }

    // The source's own colours sorted into a few classes (k-means, the count chosen by how well the classes separate).
    static int[] ColourClasses(RescatterImage albedo, out int classes)
    {
      int n = albedo.Width * albedo.Height;
      var rng = new System.Random(1);
      int samples = Math.Min(40000, n);
      var sample = new Vector3[samples];
      for (int s = 0; s < samples; s++)
      {
        int i = rng.Next(n);
        sample[s] = new Vector3(albedo[0][i], albedo[1][i], albedo[2][i]);
      }
      Vector3[] best = Array.Empty<Vector3>();
      float bestScore = float.MinValue;
      for (int k = 3; k <= 8; k++)
      {
        var centres = KMeans(sample, k, rng);
        float score = Silhouette(sample, centres, rng);
        if (score > bestScore)
        {
          bestScore = score;
          best = centres;
        }
      }
      classes = best.Length;
      var result = new int[n];
      var centresCopy = best;
      Parallel.For(0, n, i => result[i] = Nearest(new Vector3(albedo[0][i], albedo[1][i], albedo[2][i]), centresCopy));
      return result;
    }

    static Vector3[] KMeans(Vector3[] points, int k, System.Random rng)
    {
      var centres = new Vector3[k];
      for (int c = 0; c < k; c++) centres[c] = points[rng.Next(points.Length)];
      var sum = new Vector3[k];
      var count = new int[k];
      for (int it = 0; it < 40; it++)
      {
        Array.Clear(sum, 0, k);
        Array.Clear(count, 0, k);
        foreach (var p in points)
        {
          int c = Nearest(p, centres);
          sum[c] += p;
          count[c]++;
        }
        bool moved = false;
        for (int c = 0; c < k; c++)
        {
          if (count[c] == 0) continue;
          var next = sum[c] / count[c];
          if ((next - centres[c]).sqrMagnitude > 1e-10f) moved = true;
          centres[c] = next;
        }
        if (!moved) break;
      }
      return centres;
    }

    static float Silhouette(Vector3[] points, Vector3[] centres, System.Random rng)
    {
      const int Count = 1500;
      var pick = new Vector3[Count];
      var label = new int[Count];
      for (int s = 0; s < Count; s++)
      {
        pick[s] = points[rng.Next(points.Length)];
        label[s] = Nearest(pick[s], centres);
      }
      int k = centres.Length;
      float total = 0f;
      int used = 0;
      var sum = new float[k];
      var count = new int[k];
      for (int i = 0; i < Count; i++)
      {
        Array.Clear(sum, 0, k);
        Array.Clear(count, 0, k);
        for (int j = 0; j < Count; j++)
        {
          if (j == i) continue;
          sum[label[j]] += (pick[i] - pick[j]).magnitude;
          count[label[j]]++;
        }
        if (count[label[i]] == 0) continue;
        float a = sum[label[i]] / count[label[i]], b = float.MaxValue;
        for (int c = 0; c < k; c++)
          if (c != label[i] && count[c] > 0) b = Mathf.Min(b, sum[c] / count[c]);
        if (b == float.MaxValue) continue;
        total += (b - a) / Mathf.Max(a, b);
        used++;
      }
      return used > 0 ? total / used : float.MinValue;
    }

    static int Nearest(Vector3 p, Vector3[] centres)
    {
      int best = 0;
      float bestD = float.MaxValue;
      for (int c = 0; c < centres.Length; c++)
      {
        float d = (p - centres[c]).sqrMagnitude;
        if (d < bestD)
        {
          bestD = d;
          best = c;
        }
      }
      return best;
    }

    // A piece's shape, turned onto its main axis, as a grid of bits: tried mirrored, turned round and turned a little
    // either way, so the best overlap of two pieces finds them however they lay. The first entry is the piece as it
    // stands; the bit counts go beside.
    static (ulong[] Bits, int[] Counts) Shapes(int[] pixels, int w, int h)
    {
      int ax = pixels[0] % w, ay = pixels[0] / w;
      var xs = new float[pixels.Length];
      var ys = new float[pixels.Length];
      double sx = 0, sy = 0;
      for (int k = 0; k < pixels.Length; k++)
      {
        int x = pixels[k] % w, y = pixels[k] / w;
        if (x - ax > w / 2) x -= w; else if (ax - x > w / 2) x += w;
        if (y - ay > h / 2) y -= h; else if (ay - y > h / 2) y += h;
        xs[k] = x;
        ys[k] = y;
        sx += x;
        sy += y;
      }
      float cx = (float)(sx / pixels.Length), cy = (float)(sy / pixels.Length);
      double cxx = 0, cyy = 0, cxy = 0;
      float reach = 0f;
      for (int k = 0; k < pixels.Length; k++)
      {
        xs[k] -= cx;
        ys[k] -= cy;
        cxx += xs[k] * xs[k];
        cyy += ys[k] * ys[k];
        cxy += xs[k] * ys[k];
        reach = Mathf.Max(reach, xs[k] * xs[k] + ys[k] * ys[k]);
      }
      float r = Mathf.Sqrt(reach) + 0.5f;
      float axis = 0.5f * Mathf.Atan2((float)(2 * cxy), (float)(cxx - cyy));
      int variants = 2 * 2 * Turns.Length;
      var bits = new ulong[variants * Words];
      var counts = new int[variants];
      var cell = new bool[Grid * Grid];
      int v = 0;
      foreach (int flip in new[] { 1, -1 })
      foreach (float turn in new[] { 0f, Mathf.PI })
      foreach (float jitter in Turns)
      {
        Array.Clear(cell, 0, cell.Length);
        float t = -axis + turn + jitter * Mathf.Deg2Rad, c = Mathf.Cos(t), s = Mathf.Sin(t);
        for (int k = 0; k < pixels.Length; k++)
        {
          float u = xs[k] * c - ys[k] * s, q = (xs[k] * s + ys[k] * c) * flip;
          int gx = Mathf.Clamp((int)((u / r + 1f) * 0.5f * Grid), 0, Grid - 1);
          int gy = Mathf.Clamp((int)((q / r + 1f) * 0.5f * Grid), 0, Grid - 1);
          cell[gy * Grid + gx] = true;
        }
        cell = Close(cell);
        int count = 0;
        for (int i = 0; i < cell.Length; i++)
          if (cell[i])
          {
            bits[v * Words + i / 64] |= 1UL << (i % 64);
            count++;
          }
        counts[v] = count;
        v++;
      }
      // Index of the piece as it stands: not mirrored, not turned round, no turn either way.
      int standing = Turns.Length / 2;
      if (standing != 0)
      {
        for (int i = 0; i < Words; i++) (bits[i], bits[standing * Words + i]) = (bits[standing * Words + i], bits[i]);
        (counts[0], counts[standing]) = (counts[standing], counts[0]);
      }
      return (bits, counts);
    }

    static bool[] Close(bool[] cell)
    {
      var grown = new bool[cell.Length];
      for (int y = 0; y < Grid; y++)
      for (int x = 0; x < Grid; x++)
        grown[y * Grid + x] = cell[y * Grid + x] || (x > 0 && cell[y * Grid + x - 1]) || (x < Grid - 1 && cell[y * Grid + x + 1]) ||
                              (y > 0 && cell[(y - 1) * Grid + x]) || (y < Grid - 1 && cell[(y + 1) * Grid + x]);
      var shrunk = new bool[cell.Length];
      for (int y = 0; y < Grid; y++)
      for (int x = 0; x < Grid; x++)
        shrunk[y * Grid + x] = grown[y * Grid + x] && (x == 0 || grown[y * Grid + x - 1]) && (x == Grid - 1 || grown[y * Grid + x + 1]) &&
                               (y == 0 || grown[(y - 1) * Grid + x]) && (y == Grid - 1 || grown[(y + 1) * Grid + x]);
      return shrunk;
    }

    // How alike two pieces are: the best overlap (intersection over union) of one as it stands with any pose of the other.
    static float Overlap(ulong[] a, int aCount, ulong[] b, int[] bCounts)
    {
      float best = 0f;
      for (int v = 0; v < bCounts.Length; v++)
      {
        int inter = 0;
        for (int i = 0; i < Words; i++) inter += Bits(a[i] & b[v * Words + i]);
        int union = aCount + bCounts[v] - inter;
        if (union > 0) best = Mathf.Max(best, inter / (float)union);
      }
      return best;
    }

    static int Bits(ulong x)
    {
      x -= (x >> 1) & 0x5555555555555555UL;
      x = (x & 0x3333333333333333UL) + ((x >> 2) & 0x3333333333333333UL);
      x = (x + (x >> 4)) & 0x0F0F0F0F0F0F0F0FUL;
      return (int)((x * 0x0101010101010101UL) >> 56);
    }

    // Average-linkage merges over the members (nearest-neighbour chain), by the difference in shape and in size.
    static List<PieceMap.Merge> Link(List<int> members, List<PieceMap.Piece> pieces, ulong[][] shapes, int[][] counts)
    {
      int m = members.Count;
      var merges = new List<PieceMap.Merge>();
      if (m < 2) return merges;
      var d = new float[(long)m * m];
      float logFour = Mathf.Log(4f);
      Parallel.For(0, m, i =>
      {
        int pi = members[i];
        float ai = Mathf.Log(pieces[pi].Pixels);
        for (int j = i + 1; j < m; j++)
        {
          int pj = members[j];
          float shape = Mathf.Max(Overlap(shapes[pi], counts[pi][0], shapes[pj], counts[pj]),
            Overlap(shapes[pj], counts[pj][0], shapes[pi], counts[pi]));
          float size = 0.5f * Mathf.Min(Mathf.Abs(ai - Mathf.Log(pieces[pj].Pixels)) / logFour, 1f);
          float value = 1f - shape + size;
          d[(long)i * m + j] = value;
          d[(long)j * m + i] = value;
        }
      });
      var active = new bool[m];
      Array.Fill(active, true);
      var size = new int[m];
      Array.Fill(size, 1);
      var chain = new List<int>();
      int remaining = m;
      while (remaining > 1)
      {
        if (chain.Count == 0)
          for (int i = 0; i < m; i++)
            if (active[i])
            {
              chain.Add(i);
              break;
            }
        int a = chain[^1];
        int previous = chain.Count > 1 ? chain[^2] : -1;
        int b = -1;
        float bestD = float.MaxValue;
        long row = (long)a * m;
        for (int j = 0; j < m; j++)
        {
          if (!active[j] || j == a) continue;
          float v = d[row + j];
          if (v < bestD || (v == bestD && j == previous))
          {
            bestD = v;
            b = j;
          }
        }
        if (b == previous)
        {
          chain.RemoveAt(chain.Count - 1);
          chain.RemoveAt(chain.Count - 1);
          merges.Add(new PieceMap.Merge { A = members[a], B = members[b], Height = bestD });
          int sa = size[a], sb = size[b];
          long rb = (long)b * m;
          for (int k = 0; k < m; k++)
          {
            if (!active[k] || k == a || k == b) continue;
            float v = (sa * d[row + k] + sb * d[rb + k]) / (sa + sb);
            d[row + k] = v;
            d[(long)k * m + a] = v;
          }
          size[a] = sa + sb;
          active[b] = false;
          remaining--;
        }
        else
          chain.Add(b);
      }
      return merges;
    }

    static void Flood(int start, bool[] mask, bool[] seen, List<int> pixels, Stack<int> stack, int w, int h)
    {
      stack.Push(start);
      seen[start] = true;
      while (stack.Count > 0)
      {
        int i = stack.Pop();
        pixels.Add(i);
        int x = i % w, y = i / w;
        Visit(y * w + (x + 1) % w);
        Visit(y * w + (x - 1 + w) % w);
        Visit((y + 1) % h * w + x);
        Visit((y - 1 + h) % h * w + x);
      }

      void Visit(int j)
      {
        if (!mask[j] || seen[j]) return;
        seen[j] = true;
        stack.Push(j);
      }
    }

    // Single-pixel bridges cut: shrink by a pixel and grow back within the mask. A shape thin all along its length (a
    // straw, a twig, a blade) would vanish entirely that way, so any connected shape the shrinking leaves nothing of is
    // kept whole.
    static bool[] Open(bool[] m, int w, int h, Stack<int> stack, List<int> pixels)
    {
      var shrunk = new bool[m.Length];
      for (int y = 0; y < h; y++)
      for (int x = 0; x < w; x++)
      {
        int i = y * w + x;
        shrunk[i] = m[i] && m[y * w + (x + 1) % w] && m[y * w + (x - 1 + w) % w] && m[(y + 1) % h * w + x] && m[(y - 1 + h) % h * w + x];
      }
      var grown = Dilate(shrunk, w, h);
      for (int i = 0; i < m.Length; i++) grown[i] &= m[i];
      var seen = new bool[m.Length];
      for (int start = 0; start < m.Length; start++)
      {
        if (!m[start] || seen[start]) continue;
        pixels.Clear();
        Flood(start, m, seen, pixels, stack, w, h);
        bool survives = false;
        foreach (int i in pixels)
          if (grown[i]) { survives = true; break; }
        if (!survives) foreach (int i in pixels) grown[i] = true;
      }
      return grown;
    }

    static bool[] Dilate(bool[] m, int w, int h)
    {
      var r = new bool[m.Length];
      for (int y = 0; y < h; y++)
      for (int x = 0; x < w; x++)
      {
        int i = y * w + x;
        r[i] = m[i] || m[y * w + (x + 1) % w] || m[y * w + (x - 1 + w) % w] || m[(y + 1) % h * w + x] || m[(y - 1 + h) % h * w + x];
      }
      return r;
    }

    static RectInt Bounds(List<int> pixels, int w, int h)
    {
      int ax = pixels[0] % w, ay = pixels[0] / w;
      int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
      foreach (int i in pixels)
      {
        int x = i % w, y = i / w;
        if (x - ax > w / 2) x -= w; else if (ax - x > w / 2) x += w;
        if (y - ay > h / 2) y -= h; else if (ay - y > h / 2) y += h;
        minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
      }
      return new RectInt(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    static string Key(RescatterRecipe recipe) => AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(recipe));

    static string FileOf(string key) => Path.Combine("Library", "Rescatter", key + ".bin");

    static void Save(string key, PieceMap map)
    {
      if (string.IsNullOrEmpty(key)) return;
      string path = FileOf(key);
      Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      using var file = File.Create(path);
      using var zip = new GZipStream(file, System.IO.Compression.CompressionLevel.Fastest);
      using var writer = new BinaryWriter(zip);
      writer.Write(map.Hash);
      writer.Write(map.Width);
      writer.Write(map.Height);
      writer.Write(map.Pieces.Length);
      foreach (var p in map.Pieces)
      {
        writer.Write(p.Bounds.x); writer.Write(p.Bounds.y); writer.Write(p.Bounds.width); writer.Write(p.Bounds.height);
        writer.Write(p.Pixels); writer.Write(p.Class); writer.Write(p.Peak); writer.Write(p.Anchor.x); writer.Write(p.Anchor.y);
      }
      writer.Write(map.Merges.Length);
      foreach (var m in map.Merges)
      {
        writer.Write(m.A); writer.Write(m.B); writer.Write(m.Height);
      }
      var bytes = new byte[map.Label.Length * 4];
      Buffer.BlockCopy(map.Label, 0, bytes, 0, bytes.Length);
      writer.Write(bytes);
    }

    static PieceMap? Load(string key)
    {
      if (string.IsNullOrEmpty(key)) return null;
      string path = FileOf(key);
      if (!File.Exists(path)) return null;
      try
      {
        using var file = File.OpenRead(path);
        using var zip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new BinaryReader(zip);
        string hash = reader.ReadString();
        int w = reader.ReadInt32(), h = reader.ReadInt32(), count = reader.ReadInt32();
        var pieces = new PieceMap.Piece[count];
        for (int k = 0; k < count; k++)
          pieces[k] = new PieceMap.Piece
          {
            Bounds = new RectInt(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32()),
            Pixels = reader.ReadInt32(), Class = reader.ReadInt32(), Peak = reader.ReadSingle(),
            Anchor = new Vector2Int(reader.ReadInt32(), reader.ReadInt32()),
          };
        var merges = new PieceMap.Merge[reader.ReadInt32()];
        for (int k = 0; k < merges.Length; k++)
          merges[k] = new PieceMap.Merge { A = reader.ReadInt32(), B = reader.ReadInt32(), Height = reader.ReadSingle() };
        var bytes = reader.ReadBytes(w * h * 4);
        var label = new int[w * h];
        Buffer.BlockCopy(bytes, 0, label, 0, bytes.Length);
        return new PieceMap(hash, w, h, label, pieces, merges);
      }
      catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException)
      {
        return null;
      }
    }
  }
}
