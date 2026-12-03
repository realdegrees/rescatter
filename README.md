# rescatter

Takes a ground texture apart and puts it back together the way you want it: finds the things lying on it (stones,
leaves, plants), groups them by shape on its own, lifts them out, and scatters them back over the clean
ground at densities of your own. The result is baked into a tiling texture set and a terrain layer. A Unity editor tool,
for URP and built-in terrain layers alike.

| Source | Rescattered |
|---|---|
| ![A generated meadow with leaves, plants and pebbles](docs/images/meadow_before.png) | ![The same meadow with fewer leaves and more pebbles](docs/images/meadow_after.png) |
| ![A generated cracked mud with rocks, chips and straw](docs/images/mud_before.png) | ![The same mud with more and larger rocks](docs/images/mud_after.png) |

The sample's two grounds are our own, generated textures, so the package ships nothing of anyone else's.

![The recipe inspector: the source with its pieces marked by kind, and the groups found](docs/images/inspector_pieces.png)

## What it does

- **Cuts the source into pieces** by its own colours, with no settings: a leaf, a stone, a pebble each come out as one
  piece.
- **Groups the pieces by shape**: each is turned onto its main axis and compared with every other in any pose, with its
  size. One slider sets how alike pieces in a group must be.
- **You name what matters**: put groups (or pieces picked in the view) into kinds. Every piece of a kind is lifted out and
  its hole filled with ground from nearby. A join distance makes the leaves of a plant one part.
- **Layers scatter** a kind's parts, or textures of your own, at a density, size, rotation, spacing and clustering of
  their own. Parts keep their height; parts lying below the ground (crisp cracks, prints) are pressed in where they are laid.
- **A live preview** follows every change; **Bake** writes the albedo, normal map, mask and terrain layer.

Everything is in the [package README](Packages/com.realdegrees.rescatter/README.md).

## Install

Add to `Packages/manifest.json` (Unity 6000.3 or later):

```json
"com.realdegrees.rescatter": "https://github.com/realdegrees/rescatter.git?path=Packages/com.realdegrees.rescatter#v0.1.1"
```

Then import the **Demo** sample from the Package Manager and select *Meadow* or *Mud*.

## License

MIT, see [LICENSE](LICENSE).
