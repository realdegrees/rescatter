# Rescatter

Rescatter takes a ground texture apart and puts it back together your way. It finds the things lying on the ground
(stones, leaves, plants), groups them by shape, lifts them out and fills their holes, then scatters them back over the
clean ground at the density, size and spread you choose. The result is baked into a tiling texture set and a terrain
layer.

![Tuning a recipe: leaf density, pebble size and plant clustering, with the preview following each change](docs/images/rescatter.gif)

| Source | Rescattered |
|---|---|
| ![A meadow with leaves, plants and pebbles](docs/images/meadow_before.png) | ![The same meadow with fewer leaves and more pebbles](docs/images/meadow_after.png) |
| ![A cracked mud with rocks, chips and straw](docs/images/mud_before.png) | ![The same mud with more and larger rocks](docs/images/mud_after.png) |

## Contents

- [Requirements](#requirements)
- [Install](#install)
- [Quick start](#quick-start)
- [The recipe](#the-recipe)
  - [Source](#source)
  - [Pieces](#pieces)
  - [Kinds](#kinds)
  - [Layers](#layers)
  - [Preview](#preview)
  - [Output and bake](#output-and-bake)
- [Demo sample](#demo-sample)
- [License](#license)

## Requirements

- Unity 6000.3 or later. Editor only, with no render pipeline dependency: the output is ordinary textures and a
  `TerrainLayer`.
- A source albedo, and optionally a normal map and a URP-style mask (metallic, occlusion, height, smoothness). Height is
  read from the mask's blue channel; without a mask, parts lie flat.

## Install

Add to `Packages/manifest.json`:

```json
"com.realdegrees.rescatter": "https://github.com/realdegrees/rescatter.git?path=Packages/com.realdegrees.rescatter#v0.2.1"
```

## Quick start

1. Import the **Demo** sample from the Package Manager and select **Meadow**. Its pieces are already sorted into
   Leaves, Plants and Pebbles.
2. Change the sliders under **Layers** and watch **Preview**.
3. Press **Bake** to write the textures and the terrain layer beside the recipe.

For a texture of your own: **Create ▸ Rescatter ▸ Recipe**, set its albedo, normal map and mask and the size one
repeat covers, then press **Find pieces**.

## The recipe

A **Rescatter Recipe** is one asset with one inspector, read top to bottom.

### Source

The albedo, normal map and mask, and the size one repeat of them covers, in metres. Any import works (compressed, not
readable, any colour space).

### Pieces

**Find pieces** cuts the source into pieces and groups them. It takes no settings.

**How it cuts.** The source's colours are sorted into a few classes, as many as separate best, and every connected
region of one class is a piece. Single-pixel bridges between touching pieces are cut, while a shape thin along its
whole length is kept whole. A piece counts from half a square centimetre, or from a centimetre and a half long when it
is slender; regions larger than a fiftieth of the source are ground.

**How it groups.** Each piece is turned onto its main axis and compared with every other piece in any pose, mirrored
and turned, and by size. One tree of groups is built per colour class, so every group spread is a cut of the same tree.

The result is kept under `Library/Rescatter` until the source changes; a banner says when it has.

![The pieces view: every piece in a kind marked in the kind's colour](docs/images/inspector_pieces.png)

| Control | |
|---|---|
| Group spread | How different the pieces in one group may be. Lower gives more, tighter groups; higher fewer, looser ones. Regroups at once. |
| View | The source lit by its normal map, every piece in a kind marked in the kind's colour. **Source** shows it as it is, **Ground** with the kinds lifted out and the holes filled. |
| Groups | The groups found, largest first, each with a few of its pieces. Point at one to light its pieces in the view; **Select** selects them; the dropdown puts the whole group into a kind or a new one. |

In the view:

| Input | Does |
|---|---|
| Click / Ctrl+click / Shift+click | Select a piece / toggle one / add one |
| Drag | Select a rectangle |
| Ctrl+A / Esc | Select every piece / none |
| 1 to 9, chips under the view | Put the selection into that kind |
| 0 / N | Take the selection out of its kind / make a new kind of it |
| Scroll / right-drag | Zoom around the pointer / pan |

### Kinds

What you put into kinds is lifted out; everything else stays in the ground. Each kind has a name and a colour.

| Setting | |
|---|---|
| Join within | Pieces of the kind closer than this, in centimetres, are one part: the leaves of a plant come out as one plant. |
| Pieces | The kind's pieces as thumbnails. Click one to find it in the view, right-click to move it. |
| Export | Writes the kind's parts as textures (colour with alpha, and height) to scatter in another recipe. |

A lifted part's hole is filled with ground from nearby stretches no piece touches, matched to the shade and height
around it.

**When the source changes,** the kinds keep their sorting. Every piece a kind still reaches keeps its kind, and every
other piece joins the kind its shape group mostly holds. Groups no kind holds most of stay unsorted for you to name.
Pieces you take out of a kind by hand stay out until the source changes again.

### Layers

Each layer scatters a kind's parts, or textures of your own (colour with alpha and an optional height map; a sheet can be
split into one decal per island of alpha), over the clean ground.

| Setting | |
|---|---|
| Per square metre | How many. The inspector shows how many that makes per tile. |
| Scale / Size | A part's scale against its size in the source / a texture's size in centimetres. |
| Rotation | From, to, in degrees. |
| Spacing | The least distance between two decals. |
| Clustering, cluster size | The share gathered into clusters, and how large they are. |
| Height | How far a decal stands above the ground. A part keeps its own height and is raised by this much; a part lying below the ground (a crack, a print) is pressed in by it. |
| Brightness | From, to. |
| Contact shadow | How dark the ground is right around a decal. |

### Preview

The result at a small size, lit from the upper left, updated a moment after every change. **Show four repeats** tiles it
to check the seams. The first update after a change to the kinds lifts the parts out again (a few seconds); layer changes
after that take a fraction of a second.

### Output and bake

| Setting | |
|---|---|
| Tile | Size of one repeat of the output, in metres. The source repeats a whole number of times inside it. |
| Pixels per metre | Resolution of the output (at most 4096 pixels across). |
| Height range | The height the mask's full range stands for, in centimetres: a terrain's parallax depth for this layer. |
| Settings from | A terrain layer whose remaps, normal scale, smoothness and metallic the output layer copies. |
| Keep parts inside the tile | On: every laid part stays whole inside the tile, clear of its edges. Off: a part laid at an edge wraps round to the opposite side. The tile repeats cleanly either way, but shader tile breakup cuts a wrapped part where its cells meet. |
| Seed | Where the layers' decals fall. |
| Terrain layer | The layer the bake writes, made beside the recipe on the first bake; point it at an existing layer to update that one. |

**Bake** writes `<recipe>_a.png`, `_n.png`, `_mask.png` and the terrain layer beside the recipe. **Export ground**
writes the clean ground as a texture set of its own.

## Demo sample

Two grounds, each with a recipe already sorted into kinds.

- **Meadow** (5 m): a mat of grass with leaves, plants of two to five leaves, and pebbles. Its recipe lays fewer leaves
  and more pebbles.
- **Mud** (2 m): cracked clay with rocks, chips and straw. Its recipe lays more rocks and chips.

## License

MIT, see [LICENSE](LICENSE).
