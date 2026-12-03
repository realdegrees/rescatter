# Rescatter

Takes a ground texture apart and puts it back together: the things lying on it are found, grouped by shape, lifted out
and scattered back over the clean ground at densities of your own, and the result is baked into a tiling texture set and
a terrain layer. Editor only.

> **Status: in development (0.1).**

## Quick start

1. Import the **Demo** sample and select **Meadow**. Its pieces are already sorted into Leaves, Plants and Pebbles.
2. Move the sliders under **Layers** and watch **Preview**. Press **Bake** to write the textures and the terrain layer
   beside the recipe.
3. For your own texture: **Create ▸ Rescatter ▸ Recipe**, set its albedo, normal map and mask and the size one repeat
   covers, and press **Find pieces**.

## Requirements

- Unity 6000.3 or later. No render pipeline dependency: the output is ordinary textures and a `TerrainLayer`.
- The source as an albedo, optionally a normal map and a URP-style mask (metallic, occlusion, height, smoothness). Height
  comes from the mask's blue channel; without a mask, parts are flat.

## Install

Add to `Packages/manifest.json`:

```json
"com.realdegrees.rescatter": "https://github.com/realdegrees/rescatter.git?path=Packages/com.realdegrees.rescatter#v0.1.0"
```

## The recipe

A **Rescatter Recipe** is one asset with one inspector, top to bottom.

### Source

The albedo, normal map and mask, and the size one repeat of them covers in metres. The tool reads any import (compressed,
not readable, any colour space).

### Pieces

**Find pieces** cuts the source into pieces and groups them. It takes no settings:

- **Cutting**: the source's own colours are sorted into a few classes (as many as separate best), and every connected
  region of one class is a piece. Single-pixel bridges are cut, and regions too small to compare by shape, or larger than
  a fiftieth of the source, are not pieces.
- **Grouping**: each piece is turned onto its main axis and drawn into a small grid, tried mirrored, turned round and
  turned a little either way. Two pieces are alike by the best overlap of one with any pose of the other, and by their
  size. Pieces of one colour class are grouped by average linkage, so every spread is a cut of the same tree.

The result is kept under `Library/Rescatter` until the source changes; a banner says when it has.

- **Group spread** sets how different pieces in one group may be. Lower gives more, tighter groups; higher fewer, looser
  ones. It regroups at once.
- **The view** shows the source with every piece in a kind marked in the kind's colour. **Source** shows it as it is,
  **Ground** with the kinds lifted out and the holes filled.
  - Click a piece to select it, Ctrl+click to toggle one, Shift+click to add one, drag to select a rectangle. Ctrl+A
    selects every piece, Esc nothing.
  - The chips under the view put the selection into a kind, keys 1 to 9 likewise; 0 takes it out of its kind, N makes a
    new kind of it.
  - Scroll to zoom around the pointer, drag with the right mouse button to pan. Hovering a piece names its group and kind.
- **Groups** lists the groups found, largest first, each with a few of its pieces. Point at one to light its pieces in
  the view; **Select** selects them; the dropdown puts the whole group into a kind (or a new one).

### Kinds

What you put into kinds is lifted out; everything else stays in the ground. Each kind has a name and a colour, and:

- **Join within**: pieces of the kind closer than this, in centimetres, are one part. The leaves of a plant, whose
  centre is another colour, come out as one plant.
- **Pieces**: its pieces as thumbnails. Click one to find and select it in the view, right-click to move it.
- **Export** writes the kind's parts as textures (colour with alpha, and height), to scatter in another recipe.

A kind remembers its pieces by a pixel of each, so it survives a new **Find pieces** as long as the source is the same.

A part's hole is filled with ground from nearby stretches that no piece touches, shifted to the shade and height around
the hole.

### Layers

Each layer scatters a kind's parts, or textures of your own (colour with alpha, an optional height map; a sheet can be
split into one decal per island of alpha), over the clean ground:

| Setting | |
|---|---|
| Per square metre | How many; the inspector says how many that makes per tile |
| Scale / Size | A part's scale against its size in the source; a texture's size in centimetres |
| Rotation | From, to, in degrees |
| Spacing | The least distance between two decals |
| Clustering, cluster size | The share gathered into clusters, and how large they are |
| Height | How far a decal stands above the ground. A part keeps its own height and is raised by this much; a part lying below the ground (a crisp crack, a print) is pressed in by it |
| Brightness | From, to |
| Contact shadow | How dark the ground is right around a decal |

### Preview

The result at a small size, lit from the upper left, updated a moment after every change. **Show four repeats** tiles it
to check the seams. The first update after a change to the kinds lifts the parts out again (a few seconds); after that,
layer changes take a fraction of a second.

### Output and Bake

The output's tile size (the source repeats a whole number of times inside it), its resolution, the height range the mask
stands for (a terrain's parallax depth for this layer), a terrain layer to copy settings from, and a seed. **Bake**
writes `<recipe>_a.png`, `_n.png`, `_mask.png` and the terrain layer beside the recipe. **Export ground** writes the
clean ground as a texture set of its own.

## Samples

**Demo**: two generated grounds of our own, each with a recipe already sorted into kinds.

- **Meadow** (5 m): a mat of grass with leaves, plants of two to five leaves and pebbles. Its recipe lays fewer leaves
  and more pebbles.
- **Mud** (2 m): cracked terracotta clay with rocks, chips and straw. Its recipe lays more rocks and chips. The cracks
  are soft and fade into the clay, so they stay in the ground.

## License

MIT, see `LICENSE.md`.
