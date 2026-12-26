using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Unity.Collections;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.Sprites;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.U2D;
using UnityEngine.U2D.Animation;

namespace SpriteStudioExporter
{
    /// <summary>Reads a prefab and its clips into the SpriteStudio model.</summary>
    public class UnityAnimationExtractor
    {
        private class RendererPart
        {
            public SpriteRenderer renderer;
            public SpriteSkin skin;
            public SsPart part;
        }

        private readonly SpriteStudioExportSettings settings;
        private readonly SsLog log;
        private readonly SsCharacter character = new SsCharacter();
        private readonly Dictionary<Transform, SsPart> transformParts = new Dictionary<Transform, SsPart>();
        private readonly List<RendererPart> rendererParts = new List<RendererPart>();
        private readonly Dictionary<Transform, float> boneLengths = new Dictionary<Transform, float>();
        private readonly Dictionary<(Sprite, bool), SsCell> cells = new Dictionary<(Sprite, bool), SsCell>();
        private readonly Dictionary<Texture2D, SsCellMap> maps = new Dictionary<Texture2D, SsCellMap>();
        private readonly Names partNames = new Names(), cellNames = new Names(), mapNames = new Names(), clipNames = new Names();
        private CharacterPoser poser;

        private UnityAnimationExtractor(SpriteStudioExportSettings settings, SsLog log) { this.settings = settings; this.log = log; }

        public static SsCharacter Extract(SpriteStudioExportSettings settings, SsLog log) => new UnityAnimationExtractor(settings, log).Run();

        /// <summary>Every clip the prefab's Animator Controller or legacy Animation refers to.</summary>
        public static List<AnimationClip> FindClips(GameObject prefab)
        {
            var clips = new List<AnimationClip>();
            foreach (Animator a in prefab.GetComponentsInChildren<Animator>(true))
                if (a.runtimeAnimatorController != null) clips.AddRange(a.runtimeAnimatorController.animationClips);
            foreach (Animation a in prefab.GetComponentsInChildren<Animation>(true)) clips.AddRange(AnimationUtility.GetAnimationClips(a.gameObject));
            return clips.Where(c => c != null).Distinct().ToList();
        }

        /// <summary>Highest sprite resolution on the prefab, so that no sprite is scaled up in the export.</summary>
        public static float DetectPixelsPerUnit(GameObject prefab)
        {
            float[] all = prefab.GetComponentsInChildren<SpriteRenderer>(true).Where(r => r.sprite != null).Select(r => SourcePpu(r.sprite)).ToArray();
            return all.Length > 0 ? all.Max() : 100f;
        }

        private SsCharacter Run()
        {
            character.name = Names.Clean(settings.EffectiveName);
            character.packPerAnimation = settings.packPerAnimation;
            character.fps = settings.frameRate;
            character.pixelsPerUnit = settings.pixelsPerUnit > 0 ? settings.pixelsPerUnit : DetectPixelsPerUnit(settings.prefab);
            using (poser = new CharacterPoser(settings.prefab))
            {
                if (poser.renderers.Length == 0) throw new SsExportException($"{settings.prefab.name} has no SpriteRenderer.");
                ReportUnsupportedComponents();
                BuildParts();
                character.setup = new SsAnimation { name = clipNames.Unique("Setup"), frameCount = 1, frames = character.parts.Select(_ => new SsFrame[1]).ToArray() };
                Capture(character.setup, 0);
                foreach (SsAnimationSource source in settings.Sources) character.animations.Add(Sample(source));
                FitCanvas();
            }
            log.Info($"Extracted {character.parts.Count} parts ({character.Bones.Count()} bones, {character.parts.Count(p => p.type == SsPartType.Mesh)} meshes), " +
                     $"{character.cellMaps.Count} textures, {character.animations.Count} animations at {character.pixelsPerUnit:0.###} pixels per unit.");
            return character;
        }

        // ---- Parts ----

        private void BuildParts()
        {
            var skins = new Dictionary<SpriteRenderer, SpriteSkin>();
            foreach (SpriteRenderer r in poser.renderers)
                if (r.TryGetComponent(out SpriteSkin skin) && SkinIsUsable(r, skin))
                {
                    skins[r] = skin;
                    SpriteBone[] bones = r.sprite.GetBones();
                    for (int i = 0; i < bones.Length; i++) boneLengths[skin.boneTransforms[i]] = bones[i].length;
                }

            // SpriteStudio always has a plain root. The joint below it is what links bones to meshes.
            AddPart("root", SsPartType.Null, -1, null);
            foreach (Transform t in poser.transforms)
            {
                int parent = t == poser.root.transform ? 0 : transformParts[t.parent].index;
                var renderer = t.GetComponent<SpriteRenderer>();
                bool isBone = boneLengths.ContainsKey(t), isRoot = t == poser.root.transform;
                bool needsOwnType = isBone || isRoot && skins.Count > 0;
                // A sprite's flip and resolution go into its part's scale, which children would inherit. SS6 has local
                // scale for this, but SS6PlayerForCocos2d-x ignores local scale that stays constant during a clip.
                bool separate = needsOwnType || renderer != null && !skins.ContainsKey(renderer) && t.childCount > 0 && SpriteScaleMatters(renderer);
                SsPartType type = isBone ? SsPartType.Armature : needsOwnType ? SsPartType.Joint
                    : renderer == null || separate ? SsPartType.Null : skins.ContainsKey(renderer) ? SsPartType.Mesh : SsPartType.Normal;
                if (isBone && isRoot && skins.Count > 0) throw new SsExportException("The prefab root is also a bone. Put the character below an empty root.");
                SsPart part = AddPart(t.name, type, parent, t);
                transformParts[t] = part;
                if (isBone)
                {
                    SpriteStudioCoordinateConverter.Flatten(t.localRotation, t.localScale, out part.boneRotation, out _);
                    part.bonePosition = (Vector2)t.localPosition * character.pixelsPerUnit;
                    part.boneLength = Mathf.Max(1, Mathf.RoundToInt(boneLengths[t] * character.pixelsPerUnit));
                    part.boneKey = character.Bones.Count() - 1;
                }
                if (renderer == null) continue;
                bool skinned = skins.TryGetValue(renderer, out SpriteSkin rendererSkin);
                if (separate) part = AddPart(t.name + "_Sprite", skinned ? SsPartType.Mesh : SsPartType.Normal, part.index, t);
                part.drawsRenderer = true;
                rendererParts.Add(new RendererPart { renderer = renderer, skin = rendererSkin, part = part });
            }
            foreach (RendererPart r in rendererParts.Where(r => r.skin != null)) r.part.bindings = Bind(r);
        }

        private bool SpriteScaleMatters(SpriteRenderer r)
        {
            string path = AnimationUtility.CalculateTransformPath(r.transform, poser.ClipRoot);
            return r.flipX || r.flipY || settings.EffectiveTextureScale < 1 || r.sprite != null && !Mathf.Approximately(SourcePpu(r.sprite), character.pixelsPerUnit) ||
                   settings.Sources.SelectMany(s => s.clips).SelectMany(c => AnimationUtility.GetCurveBindings(c).Concat(AnimationUtility.GetObjectReferenceCurveBindings(c)))
                       .Any(b => b.path == path && b.type == typeof(SpriteRenderer) && (b.propertyName.StartsWith("m_Flip") || b.propertyName == "m_Sprite"));
        }

        private SsPart AddPart(string name, SsPartType type, int parent, Transform source)
        {
            var part = new SsPart
            {
                name = partNames.Unique(name), type = type, parent = parent, index = character.parts.Count,
                sourcePath = source == null ? null : poser.PathOf(source), sourceIndex = Array.IndexOf(poser.transforms, source)
            };
            character.parts.Add(part);
            return part;
        }

        private bool SkinIsUsable(SpriteRenderer r, SpriteSkin skin)
        {
            string path = poser.PathOf(r.transform);
            if (r.sprite == null) return false;
            int bones = r.sprite.GetBindPoses().Length;
            if (!skin.enabled || bones == 0 || skin.boneTransforms == null || skin.boneTransforms.Length != bones || skin.boneTransforms.Any(b => b == null))
            {
                log.Warn($"{path}: SpriteSkin is disabled or incomplete, so it is exported as a rigid sprite.");
                return false;
            }
            if (skin.boneTransforms.Any(b => !b.IsChildOf(poser.root.transform)))
            {
                log.Warn($"{path}: a bone lies outside the prefab, so it is exported as a rigid sprite.");
                return false;
            }
            if (r.flipX || r.flipY) log.Warn($"{path}: flipping a SpriteSkin renderer is not supported and is ignored.");
            return true;
        }

        private List<SsBinding[]> Bind(RendererPart r)
        {
            Sprite sprite = r.renderer.sprite;
            NativeSlice<Vector3> positions = sprite.GetVertexAttribute<Vector3>(VertexAttribute.Position);
            NativeSlice<BoneWeight> weights = sprite.GetVertexAttribute<BoneWeight>(VertexAttribute.BlendWeight);
            NativeArray<Matrix4x4> bindPoses = sprite.GetBindPoses();
            int[] boneKeys = r.skin.boneTransforms.Select(b => transformParts[b].boneKey).ToArray();
            var result = new List<SsBinding[]>();
            for (int v = 0; v < positions.Length; v++)
            {
                BoneWeight w = weights[v];
                var used = new[] { (w.boneIndex0, w.weight0), (w.boneIndex1, w.weight1), (w.boneIndex2, w.weight2), (w.boneIndex3, w.weight3) }
                    .Where(e => e.Item2 > 0).ToArray();
                if (used.Length == 0) throw new SsExportException($"{r.part.sourcePath}: vertex {v} has no bone weight.");
                int[] whole = SpriteStudioCoordinateConverter.IntegerWeights(used.Select(e => e.Item2).ToArray());
                var bindings = new List<SsBinding>();
                for (int i = 0; i < used.Length; i++)
                    if (whole[i] > 0)
                        bindings.Add(new SsBinding
                        {
                            boneKey = boneKeys[used[i].Item1], weight = whole[i],
                            offset = (Vector2)bindPoses[used[i].Item1].MultiplyPoint3x4(positions[v]) * character.pixelsPerUnit
                        });
                result.Add(bindings.ToArray());
            }
            return result;
        }

        // ---- Cells ----

        private static float SourceScale(Sprite sprite, out int width, out int height)
        {
            Texture2D texture = SpriteUtility.GetSpriteTexture(sprite, false);
            width = texture.width; height = texture.height;
            if (AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(texture)) is TextureImporter importer && IsPng(texture))
                importer.GetSourceTextureWidthAndHeight(out width, out height);
            return width / (float)texture.width;
        }

        private static bool IsPng(Texture2D t) => AssetDatabase.GetAssetPath(t).EndsWith(".png", StringComparison.OrdinalIgnoreCase);

        private static float SourcePpu(Sprite sprite) => sprite.pixelsPerUnit * SourceScale(sprite, out _, out _);

        private SsCell Cell(Sprite sprite, bool mesh)
        {
            if (cells.TryGetValue((sprite, mesh), out SsCell cell)) return cell;
            Texture2D texture = SpriteUtility.GetSpriteTexture(sprite, false);
            float scale = SourceScale(sprite, out int width, out int height);
            if (!maps.TryGetValue(texture, out SsCellMap map))
            {
                string name = mapNames.Unique(texture.name);
                map = new SsCellMap
                {
                    name = name, imageFile = name + ".png", texture = texture, index = character.cellMaps.Count, width = width, height = height,
                    sourcePath = IsPng(texture) ? AssetDatabase.GetAssetPath(texture) : null
                };
                character.cellMaps.Add(map);
                maps[texture] = map;
            }
            // Cells use whole pixels, so grow a fractional rectangle outwards and shift its pivot to match.
            Rect rect = sprite.rect;
            int left = Mathf.FloorToInt(rect.xMin * scale + .001f), right = Mathf.CeilToInt(rect.xMax * scale - .001f);
            int bottom = Mathf.FloorToInt(rect.yMin * scale + .001f), top = Mathf.CeilToInt(rect.yMax * scale - .001f);
            Vector2 pivot = (sprite.pivot + rect.position) * scale - new Vector2(left, bottom);
            cell = new SsCell
            {
                name = cellNames.Unique(sprite.name + (mesh ? "_mesh" : "")), map = map,
                x = left, y = height - top, source = new RectInt(left, height - top, right - left, top - bottom)
            };
            float shrink = settings.EffectiveTextureScale;
            cell.width = Mathf.CeilToInt(cell.source.width * shrink - .001f);
            cell.height = Mathf.CeilToInt(cell.source.height * shrink - .001f);
            cell.pivot = SpriteStudioCoordinateConverter.CellPivot(pivot, cell.source.size);
            if (mesh)
            {
                float ppu = sprite.pixelsPerUnit * scale;
                NativeSlice<Vector3> positions = sprite.GetVertexAttribute<Vector3>(VertexAttribute.Position);
                cell.meshPoints = positions.ToArray().Select(p => SpriteStudioCoordinateConverter.CellPoint(p, ppu, pivot, cell.source.height))
                    .Select(p => new Vector2(p.x * cell.width / cell.source.width, p.y * cell.height / cell.source.height)).ToArray();
                cell.triangles = sprite.GetIndices().ToArray();
            }
            map.cells.Add(cell);
            cells[(sprite, mesh)] = cell;
            return cell;
        }

        // ---- Animation ----

        private SsAnimation Sample(SsAnimationSource source)
        {
            float fps = character.fps;
            // Joined clips play once. The end pose of a clip is the first of the next, so only the last one keeps it, unless it loops.
            var animation = new SsAnimation { name = clipNames.Unique(source.name), loop = source.clips.Count == 1 && source.clips[0].isLooping };
            foreach (AnimationClip clip in source.clips)
            {
                animation.clips.Add((clip, animation.frameCount));
                animation.frameCount += AnimationSamplingUtility.FrameCount(clip.length, fps, clip.isLooping || clip != source.clips.Last());
                if (!AnimationSamplingUtility.OnGrid(clip.length, fps))
                    log.Warn($"{clip.name}: its length of {clip.length:0.####} s is not a whole number of frames at {fps} FPS, so its speed changes slightly.");
                CheckBindings(clip);
            }
            animation.frames = character.parts.Select(_ => new SsFrame[animation.frameCount]).ToArray();
            for (int f = 0; f < animation.frameCount; f++)
            {
                animation.Sample(poser, f, fps);
                Capture(animation, f);
            }
            foreach (SsPart part in character.parts)
                for (int f = 1; f < animation.frameCount; f++)
                    animation.frames[part.index][f].rotation =
                        SpriteStudioCoordinateConverter.Unwrap(animation.frames[part.index][f - 1].rotation, animation.frames[part.index][f].rotation);

            void AddEvent(int frame, string text)
            {
                if (frame < 0 || frame >= animation.frameCount) { log.Warn($"{animation.name}: event {text} on frame {frame} was moved inside the animation."); frame = Mathf.Clamp(frame, 0, animation.frameCount - 1); }
                SsEvent existing = animation.events.FirstOrDefault(x => x.frame == frame);
                if (existing != null) existing.text += ";" + text; else animation.events.Add(new SsEvent { frame = frame, text = text });
            }
            if (source.events != null) foreach (SsEvent e in source.events) AddEvent(e.frame, e.text);
            else foreach (AnimationEvent e in AnimationUtility.GetAnimationEvents(source.clips[0]))
            {
                string text = e.functionName + (string.IsNullOrEmpty(e.stringParameter) ? "" : ":" + e.stringParameter);
                if (e.intParameter != 0 || e.floatParameter != 0 || e.objectReferenceParameter != null)
                    log.Warn($"{animation.name}: event {e.functionName} keeps only its name and string parameter.");
                AddEvent(Mathf.Clamp(Mathf.RoundToInt(e.time * fps), 0, animation.frameCount - 1), text);
            }
            if (settings.samplingMode == SsSamplingMode.DirectKeys)
            {
                if (source.clips.Count == 1) AddDirectKeys(source.clips[0], animation);
                else log.Info($"{animation.name}: joined clips are always baked.");
            }
            log.Info($"{animation.name}: {animation.frameCount} frames at {fps} FPS, {(animation.loop ? "loops" : "plays once")}.");
            return animation;
        }

        private void Capture(SsAnimation animation, int f)
        {
            float ppu = character.pixelsPerUnit;
            foreach (SsPart part in character.parts)
                animation.frames[part.index][f] = new SsFrame { scaleX = 1, scaleY = 1, spriteScaleX = 1, spriteScaleY = 1, visible = true, color = Color.white };
            foreach (var pair in transformParts)
            {
                ref SsFrame frame = ref animation.frames[pair.Value.index][f];
                Transform t = pair.Key;
                if (!SpriteStudioCoordinateConverter.Flatten(t.localRotation, t.localScale, out frame.rotation, out Vector2 scale))
                    log.Warn($"{animation.name}: {pair.Value.sourcePath} is tilted around X or Y, which a 2D export cannot show exactly.");
                frame.x = t.localPosition.x * ppu; frame.y = t.localPosition.y * ppu;
                frame.scaleX = scale.x; frame.scaleY = scale.y;
            }
            Dictionary<SpriteRenderer, int> priorities = poser.DrawOrder().Select((r, i) => (r, i)).ToDictionary(e => e.r, e => e.i);
            foreach (RendererPart rp in rendererParts)
            {
                SpriteRenderer r = rp.renderer;
                ref SsFrame frame = ref animation.frames[rp.part.index][f];
                frame.visible = CharacterPoser.IsVisible(r);
                frame.color = r.color;
                frame.priority = priorities[r];
                if (r.sprite == null) continue;
                frame.cell = Cell(r.sprite, rp.skin != null);
                if (rp.skin != null)
                {
                    if (frame.cell.meshPoints.Length != rp.part.bindings.Count) throw new SsExportException($"{animation.name}: {rp.part.sourcePath} swaps a skinned sprite, which is not supported.");
                    if (animation.frames[rp.part.index][0].cell != frame.cell || character.setup.frames[rp.part.index][0].cell != frame.cell) throw new SsExportException($"{animation.name}: {rp.part.sourcePath} swaps a skinned sprite, which is not supported.");
                    continue;
                }
                float scale = ppu / SourcePpu(r.sprite);
                float scaleX = scale * frame.cell.source.width / frame.cell.width, scaleY = scale * frame.cell.source.height / frame.cell.height;
                frame.spriteScaleX = r.flipX ? -scaleX : scaleX;
                frame.spriteScaleY = r.flipY ? -scaleY : scaleY;
                frame.scaleX *= frame.spriteScaleX;
                frame.scaleY *= frame.spriteScaleY;
            }
        }

        private static readonly Dictionary<string, (string tag, Func<SsFrame, float> get)> CurveTags = new Dictionary<string, (string, Func<SsFrame, float>)>
        {
            ["m_LocalPosition.x"] = ("POSX", f => f.x), ["m_LocalPosition.y"] = ("POSY", f => f.y),
            ["localEulerAnglesRaw.z"] = ("ROTZ", f => f.rotation),
            ["m_LocalScale.x"] = ("SCLX", f => f.scaleX), ["m_LocalScale.y"] = ("SCLY", f => f.scaleY)
        };

        private void AddDirectKeys(AnimationClip clip, SsAnimation animation)
        {
            int direct = 0, baked = 0;
            foreach (EditorCurveBinding b in AnimationUtility.GetCurveBindings(clip))
            {
                if (b.type != typeof(Transform) || !CurveTags.TryGetValue(b.propertyName, out var target)) continue;
                Transform t = poser.ClipRoot.Find(b.path);
                if (t == null) continue;
                SsPart part = transformParts[t];
                bool isPosition = target.tag.StartsWith("POS");
                List<SsKey> keys = AnimationSamplingUtility.DirectKeys(AnimationUtility.GetEditorCurve(clip, b), character.fps, animation.frameCount,
                    isPosition ? character.pixelsPerUnit : target.tag == "SCLX" ? animation.frames[part.index][0].spriteScaleX
                    : target.tag == "SCLY" ? animation.frames[part.index][0].spriteScaleY : 1);
                float tolerance = isPosition ? .1f : target.tag == "ROTZ" ? .05f : .0005f;
                SsFrame[] frames = animation.frames[part.index];
                // The SDK's bezier search is approximate, so accept source keys only where its result matches the sampled pose.
                if (keys != null && Enumerable.Range(0, frames.Length).All(f => Mathf.Abs(AnimationSamplingUtility.Evaluate(keys, f) - target.get(frames[f])) <= tolerance))
                {
                    animation.directKeys[(part.index, target.tag)] = keys;
                    direct++;
                }
                else { baked++; log.Info($"  {clip.name}: {b.path} {b.propertyName} was baked because source keys do not reproduce it closely enough."); }
            }
            log.Info($"{clip.name}: kept source keys for {direct} curves and baked {baked}.");
        }

        private void FitCanvas()
        {
            // Union of all visible parts over all frames, evaluated from the model itself.
            var min = new Vector2(float.MaxValue, float.MaxValue); var max = -min;
            foreach (SsAnimation a in character.animations)
                for (int f = 0; f < a.frameCount; f++)
                    foreach (Vector2 p in SsPoseEvaluator.VisiblePoints(character, a, f)) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
            if (min.x > max.x) { min = -Vector2.one * 100; max = Vector2.one * 100; }
            const int margin = 32;
            var size = new Vector2Int(Mathf.CeilToInt(max.x - min.x) + margin * 2, Mathf.CeilToInt(max.y - min.y) + margin * 2);
            Vector2 centre = (min + max) / 2;
            character.canvasSize = size;
            character.canvasPivot = new Vector2(Mathf.Clamp(-centre.x / size.x, -.5f, .5f), Mathf.Clamp(-centre.y / size.y, -.5f, .5f));
        }

        // ---- Diagnostics ----

        private void ReportUnsupportedComponents()
        {
            foreach (Component c in poser.root.GetComponentsInChildren<Component>(true))
            {
                if (c == null) { log.Warn("The prefab has a missing script."); continue; }
                string path = poser.PathOf(c.transform);
                if (path == "") path = poser.root.name;
                if (c is SpriteRenderer r)
                {
                    if (r.drawMode != SpriteDrawMode.Simple) log.Warn($"{path}: {r.drawMode} draw mode is exported as a simple sprite.");
                    if (r.maskInteraction != SpriteMaskInteraction.None) log.Warn($"{path}: sprite mask interaction is not exported.");
                    string shader = r.sharedMaterial != null ? r.sharedMaterial.shader.name : "";
                    if (!shader.StartsWith("Sprites/") && !shader.StartsWith("Universal Render Pipeline/2D/Sprite"))
                        log.Warn($"{path}: custom shader '{shader}' is not exported.");
                }
                else if (!(c is Transform || c is Animator || c is Animation || c is SortingGroup || c is SpriteSkin))
                    log.Warn($"{path}: {c.GetType().Name} is not exported. Anything it changes at runtime will be missing.");
            }
            foreach (Animator a in poser.root.GetComponentsInChildren<Animator>(true))
            {
                RuntimeAnimatorController runtime = a.runtimeAnimatorController;
                if (runtime is AnimatorOverrideController o) runtime = o.runtimeAnimatorController;
                if (!(runtime is AnimatorController controller)) continue;
                if (controller.layers.Length > 1) log.Warn("Only single clips are exported. Blended Animator layers are not.");
                if (controller.layers.SelectMany(l => l.stateMachine.states).Any(s => s.state.motion is BlendTree)) log.Warn("Blend trees are not exported. Their clips are exported separately.");
            }
        }

        private void CheckBindings(AnimationClip clip)
        {
            foreach (EditorCurveBinding b in AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip)))
            {
                if (poser.ClipRoot.Find(b.path) == null) { log.Warn($"{clip.name}: animated object '{b.path}' does not exist in the prefab."); continue; }
                bool sprite = b.type == typeof(SpriteRenderer) && (b.propertyName.StartsWith("m_Enabled") || b.propertyName.StartsWith("m_Color") ||
                    b.propertyName.StartsWith("m_Flip") || b.propertyName.StartsWith("m_Sorting") || b.propertyName == "m_Sprite");
                if (!(b.type == typeof(Transform) || sprite || b.type == typeof(GameObject) && b.propertyName == "m_IsActive"))
                {
                    log.Warn($"{clip.name}: {b.path} {b.type.Name}.{b.propertyName} is not exported.");
                    continue;
                }
                IEnumerable<float> times = b.isPPtrCurve ? AnimationUtility.GetObjectReferenceCurve(clip, b).Select(k => k.time)
                    : b.isDiscreteCurve || b.propertyName == "m_Enabled" || b.propertyName == "m_IsActive" ? AnimationUtility.GetEditorCurve(clip, b).keys.Select(k => k.time)
                    : Enumerable.Empty<float>();
                if (times.Any(t => !AnimationSamplingUtility.OnGrid(t, character.fps)))
                    log.Warn($"{clip.name}: some visibility or sprite changes fall between frames at {character.fps} FPS and move by up to one frame. The clip was authored at {clip.frameRate} FPS.");
            }
        }

        /// <summary>The converter only accepts printable ASCII, and SpriteStudio finds parts and cells by unique name.</summary>
        public class Names
        {
            private readonly HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public static string Clean(string name)
            {
                var b = new StringBuilder();
                foreach (char c in name.Trim()) b.Append(c < 128 && (char.IsLetterOrDigit(c) || c == '_' || c == '-') ? c : '_');
                return b.Length == 0 ? "unnamed" : b.ToString();
            }

            public string Unique(string name)
            {
                string clean = Clean(name), result = clean;
                for (int i = 2; !used.Add(result); i++) result = clean + "_" + i;
                return result;
            }
        }
    }
}
