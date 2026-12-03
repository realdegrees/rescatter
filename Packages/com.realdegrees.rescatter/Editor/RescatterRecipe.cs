#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Rescatter
{
  /// <summary>
  /// A ground texture split into the parts lying on it and baked back: the source is cut into pieces and the pieces are
  /// grouped by shape on their own. Groups put into a kind are lifted out (the holes filled with ground from nearby), and
  /// layers scatter a kind's parts, or textures of your own, over the clean ground at densities of your own. The bake
  /// writes a tiling albedo, normal map and URP mask at a tile size of the recipe's own, and a terrain layer using them.
  /// </summary>
  [CreateAssetMenu(menuName = "Rescatter/Recipe", fileName = "RescatterRecipe")]
  public sealed class RescatterRecipe : ScriptableObject
  {
    /// <summary>A kind of part, named by you: the pieces you put into it are lifted out and can be scattered back.</summary>
    [Serializable]
    public sealed class Kind
    {
      public string Name = "Kind";
      public Color Colour = new(0.95f, 0.55f, 0.2f);
      [Tooltip("Pieces of this kind closer than this, in centimetres, are one part: the leaves of a plant, say. 0 keeps " +
               "every piece a part of its own.")]
      public float JoinCm;
      [Tooltip("A pixel of every piece in this kind, which names the piece across a new split.")]
      public List<Vector2Int> Pieces = new();
    }

    [Serializable]
    public sealed class DecalLayer
    {
      public string Name = "Decals";
      public bool Enabled = true;
      [Tooltip("What this layer scatters: a kind's parts, or textures of your own (empty).")]
      public string Source = "";
      [Tooltip("The decals' textures: colour with alpha where the decal is. A height map beside each is optional; " +
               "without one a decal is domed from its outline.")]
      public List<DecalSprite> Sprites = new();
      [Tooltip("Treat each texture as a sheet: every separate island of alpha is a decal of its own.")]
      public bool SplitIslands;
      [Tooltip("Decals per square metre.")]
      public float PerSquareMetre = 1f;
      [RangeSlider(0.5f, 100f), Tooltip("Size of a decal from your own textures, its longest side, in centimetres (from, to).")]
      public Vector2 SizeCm = new(3f, 6f);
      [RangeSlider(0.25f, 2f), Tooltip("Scale of a part against the size it had in the source (from, to).")]
      public Vector2 Scale = new(1f, 1f);
      [RangeSlider(0f, 360f), Tooltip("Rotation of a decal, in degrees (from, to).")]
      public Vector2 Rotation = new(0f, 360f);
      [Tooltip("Least distance between two decals' centres, in centimetres.")]
      public float SpacingCm;
      [Range(0f, 1f), Tooltip("Share of the decals gathered into clusters.")]
      public float Clustering;
      [Tooltip("Size of a cluster, in centimetres.")]
      public float ClusterSizeCm = 30f;
      [Tooltip("How far a decal stands above the ground at its highest, in centimetres. A part keeps its own height and " +
               "is raised by this much.")]
      public float HeightCm = 1f;
      [RangeSlider(0.5f, 1.5f), Tooltip("Brightness each decal is drawn at (from, to).")]
      public Vector2 Brightness = new(0.9f, 1.1f);
      [Range(0f, 1f), Tooltip("How dark the ground is right around a decal.")]
      public float ContactShadow = 0.4f;
    }

    [Serializable]
    public struct DecalSprite
    {
      public Texture2D? Albedo;
      [Tooltip("Optional: how high the decal stands, white highest.")]
      public Texture2D? Height;
    }

    [Tooltip("The source's colour.")]
    public Texture2D? BaseAlbedo;
    public Texture2D? BaseNormal;
    [Tooltip("URP mask map: metallic, occlusion, height, smoothness.")]
    public Texture2D? BaseMask;
    [Tooltip("Size of one repeat of the source, in metres.")]
    public float BaseTile = 2f;

    [Range(0.2f, 0.8f), Tooltip("How different pieces in one group may be. Lower splits the pieces into more, tighter " +
                                "groups; higher gathers them into fewer, looser ones.")]
    public float Spread = 0.45f;
    // The cut of the source the kinds were last sorted on; a new cut sorts its pieces into the kinds again.
    [SerializeField, HideInInspector] internal string SortedFor = "";
    public List<Kind> Kinds = new();
    public List<DecalLayer> Layers = new();

    [Tooltip("Size of one repeat of the output, in metres. The source repeats a whole number of times inside it.")]
    public float Tile = 2f;
    [Tooltip("Resolution of the output, in pixels per metre (at most 4096 pixels across).")]
    public int PixelsPerMetre = 512;
    [Tooltip("The height the mask's full range stands for, in centimetres: the terrain's parallax depth for this layer.")]
    public float HeightRangeCm = 6f;
    [Tooltip("A terrain layer whose settings (remaps, normal scale, smoothness, metallic) the output layer copies.")]
    public TerrainLayer? Template;
    [Tooltip("Keep every laid part whole inside the tile, clear of its edges. Off, a part laid at an edge wraps round to " +
             "the opposite side. The tile repeats cleanly either way, but tile breakup cuts a wrapped part where its cells meet.")]
    public bool KeepInside = true;
    public int Seed = 1;
    [Tooltip("The terrain layer the bake writes; made beside the recipe on the first bake.")]
    public TerrainLayer? Layer;
  }
}
