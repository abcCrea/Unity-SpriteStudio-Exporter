# Unity SpriteStudio Exporter

An editor-only Unity package for converting 2D character animations into editable SpriteStudio projects and `.ssbp` runtime data. It also independently previews SpriteStudio 5 and 6 SSBP animations using their exported PNG textures.

## Features

- Export Unity prefabs, sprites, SpriteSkin meshes, bones, animation clips, sorting, color and user-data events.
- Bake frames or preserve compatible animation curves as direct keys.
- Pack textures into one atlas, with adjustable resolution and character scale.
- Generate editable `.sspj`, `.ssae` and `.ssce` projects; export SS5 (format 4) and SS6 (format 11) SSBP files and JSON animation metadata.
- Preview existing SSBP files without a Unity character prefab, with play, pause, scrubbing, frame stepping, looping and zoom.
- Validate the generated project and compare rendered Unity poses against the binary export.

## Install

Requires Unity 6000.3 and 2D Animation 13.0.5. This package was developed against Unity 6000.3.17f1. Other editor versions have not been verified.

In Unity, open **Window > Package Management > Package Manager**, choose **+ > Install package from git URL**, and enter:

```text
https://github.com/abcCrea/Unity-SpriteStudio-Exporter.git
```

Alternatively, download or clone this repository and use **Install package from disk**, selecting its `package.json`. Unity resolves the 2D Animation dependency.

Open **Tools > Animation > SpriteStudio Exporter**.

## Try the SSBP preview

The [Super Patch fan character package](https://github.com/abcCrea/SuperPatch_JumputiHeroes_CustomCharacter) includes seven exported animations, SS5 and SS6 binaries, and matching texture atlases. Download it separately, keep each `.ssbp` alongside its corresponding PNG, and open a binary from the **SSBP Preview** section. Select an animation and press Play. No character source assets or Ink Heroes Blitz project are needed.

### Live Unity Editor demo

The actual SpriteStudio Exporter window playing the Super Patch SS6 binary. The demo cycles through all seven animations and shows the animation selector, playback controls, current frame, zoom, speed, and loop settings.

![Live Unity SpriteStudio Exporter SSBP preview demonstration](Documentation~/SsbpPreviewDemo.gif)

### Super Patch animation gallery

Each GIF was rendered frame by frame from the exported SS6 binary at 30 FPS. The animation files and GIFs are hosted in the [Super Patch character repository](https://github.com/abcCrea/SuperPatch_JumputiHeroes_CustomCharacter#animation-showcase).

| Idle | Normal attack | Damage |
| :---: | :---: | :---: |
| ![Idle](https://raw.githubusercontent.com/abcCrea/SuperPatch_JumputiHeroes_CustomCharacter/main/Previews/01_wait.gif) | ![Normal attack](https://raw.githubusercontent.com/abcCrea/SuperPatch_JumputiHeroes_CustomCharacter/main/Previews/02_attack.gif) | ![Damage](https://raw.githubusercontent.com/abcCrea/SuperPatch_JumputiHeroes_CustomCharacter/main/Previews/03_damage.gif) |
| `01_wait/01_wait` | `02_attack/02_attack` | `03_damage/03_damage` |

| Run | Victory | Move back |
| :---: | :---: | :---: |
| ![Run](https://raw.githubusercontent.com/abcCrea/SuperPatch_JumputiHeroes_CustomCharacter/main/Previews/04_move.gif) | ![Victory](https://raw.githubusercontent.com/abcCrea/SuperPatch_JumputiHeroes_CustomCharacter/main/Previews/05_win.gif) | ![Move back](https://raw.githubusercontent.com/abcCrea/SuperPatch_JumputiHeroes_CustomCharacter/main/Previews/07_move_back.gif) |
| `04_move/04_move` | `05_win/05_win` | `07_move_back/07_move_back` |

**Ultimate attack — Super Hajike Barrage** (`06_skill_lv1/06_skill_lv1`)

![Ultimate attack](https://raw.githubusercontent.com/abcCrea/SuperPatch_JumputiHeroes_CustomCharacter/main/Previews/06_skill_lv1.gif)

## Export a character

1. Select a Unity 2D character prefab. The exporter detects clips from its Animator; choose the desired clips.
2. Choose a name, sampling mode, frame rate, atlas settings and desired output version.
3. Use **Generate SpriteStudio Project** for editable authoring files, or **Export SSBP** for runtime data.
4. Review Diagnostics and resolve any errors. Output is written under `Exports/SpriteStudio/<name>/` by default. Re-exporting replaces generated project files; keep manual edits elsewhere.

For SS6 binary conversion, install the official [Ss6Converter 2.3.1](https://github.com/SpriteStudio/SpriteStudio6-SDK/releases/tag/2.3.1) separately. Extract it into `Tools/SpriteStudio/` under your Unity project or set its executable path in the exporter. The converter is not bundled. SS5 conversion and the SSBP preview use the package's own implementations.

A **SpriteStudio Export Preset** can rename animations, concatenate clips, override events by output frame and create one pack per animation. A single atlas supports resizing up to a 4096×4096 image; changing Pixels Per Unit adjusts the displayed character size independently of atlas resolution.

The API entry points are `SpriteStudioExportPipeline.GenerateProject` for editable files and `SpriteStudioExportPipeline.Export` for SS5, SS6 or both according to the selected format. `ExportSsbp` is the SS6-specific convenience method.

## Supported formats and limitations

| Format | Support |
|---|---|
| SpriteStudio project | `.sspj` 2.00.01, `.ssae` 2.00.04, `.ssce` 2.00.00 |
| SSBP 4 | SS5 export and preview, including tiled mesh approximation |
| SSBP 11 | SS6 export via Ss6Converter 2.3.1 and preview |

- SS5 uses tiled sprites to approximate mesh deformation. The default part budget is 398 and the player's limit is 511. Avoid motion blending between different tiled animations.
- SS5 and SS6 atlases must remain paired with their corresponding binaries.
- Preview supports mix, add, multiply and subtract modes; particle effects and placed animations in SS6 are reported as unsupported. SS5 placed animations are supported where the reference is available.
- Sprite masks, custom shaders, runtime IK, Animator blend trees/layers, tiled/sliced sprites and arbitrary 3D rotations are outside the exporter's scope. Always test the result in the intended runtime.
- The newer `ssconverter-cli` generates `.ssab`, which is a different format from `.ssbp`.

## Tests

Editor tests include conversion math, animation sampling, export validation and a generated legacy SSBP fixture. To run package tests when installed through Package Manager, add `com.abccrea.sprite-studio-exporter` to the project's manifest `testables` array and open the Unity Test Runner in Edit Mode. The SS6 conversion tests require the official converter. The initial package was installed from its Git URL and compiled successfully in an empty Unity 6000.3.17f1 project. All 35 existing exporter Edit Mode tests passed in the development project.

## Credits

Created by [abcCrea](https://github.com/abcCrea). SpriteStudio and Unity are trademarks of their respective owners. This independent package is not affiliated with either vendor. The external SpriteStudio SDK and character assets are distributed separately.
