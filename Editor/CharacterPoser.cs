using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SpriteStudioExporter
{
    /// <summary>
    /// A throwaway copy of the prefab in a preview scene that can be put into any clip pose.
    /// The prefab and clips are only read.
    /// </summary>
    public sealed class CharacterPoser : IDisposable
    {
        private struct Rest
        {
            public Vector3 position, scale;
            public Quaternion rotation;
            public bool active;
        }

        private struct RendererRest
        {
            public Sprite sprite;
            public Color color;
            public bool enabled, flipX, flipY;
            public int layer, order;
        }

        public readonly Scene scene;
        public readonly GameObject root;
        public readonly Transform[] transforms;          // parents always come before children
        public readonly SpriteRenderer[] renderers;
        private readonly GameObject clipRoot;
        private readonly Rest[] rest;
        private readonly RendererRest[] rendererDefaults;
        private readonly Dictionary<Transform, int> order;

        public CharacterPoser(GameObject prefab)
        {
            scene = EditorSceneManager.NewPreviewScene();
            root = UnityEngine.Object.Instantiate(prefab);
            root.name = prefab.name;
            root.hideFlags = HideFlags.HideAndDontSave;
            SceneManager.MoveGameObjectToScene(root, scene);
            root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            transforms = root.GetComponentsInChildren<Transform>(true);
            renderers = root.GetComponentsInChildren<SpriteRenderer>(true);
            Animator animator = root.GetComponentInChildren<Animator>(true);
            Animation legacy = root.GetComponentInChildren<Animation>(true);
            clipRoot = animator != null ? animator.gameObject : legacy != null ? legacy.gameObject : root;
            order = transforms.Select((t, i) => (t, i)).ToDictionary(e => e.t, e => e.i);
            rest = transforms.Select(t => new Rest
            {
                position = t.localPosition, rotation = t.localRotation, scale = t.localScale, active = t.gameObject.activeSelf
            }).ToArray();
            rendererDefaults = renderers.Select(r => new RendererRest
            {
                sprite = r.sprite, color = r.color, enabled = r.enabled, flipX = r.flipX, flipY = r.flipY, layer = r.sortingLayerID, order = r.sortingOrder
            }).ToArray();
        }

        public Transform ClipRoot => clipRoot.transform;

        /// <summary>Restores prefab values so that nothing set by one clip leaks into the next.</summary>
        public void ResetPose()
        {
            for (int i = 0; i < transforms.Length; i++)
            {
                transforms[i].localPosition = rest[i].position;
                transforms[i].localRotation = rest[i].rotation;
                transforms[i].localScale = rest[i].scale;
                transforms[i].gameObject.SetActive(rest[i].active);
            }
            for (int i = 0; i < renderers.Length; i++)
            {
                SpriteRenderer r = renderers[i];
                RendererRest d = rendererDefaults[i];
                r.sprite = d.sprite; r.color = d.color; r.enabled = d.enabled; r.flipX = d.flipX; r.flipY = d.flipY;
                r.sortingLayerID = d.layer; r.sortingOrder = d.order;
            }
        }

        public void Sample(AnimationClip clip, float time) => clip.SampleAnimation(clipRoot, time);

        public string PathOf(Transform t) => AnimationUtility.CalculateTransformPath(t, root.transform);

        public static bool IsVisible(SpriteRenderer r) => r.enabled && r.gameObject.activeInHierarchy && r.sprite != null;

        /// <summary>Renderers from back to front, following sorting groups, sorting layers, order, depth and hierarchy.</summary>
        public List<SpriteRenderer> DrawOrder()
        {
            var keys = renderers.ToDictionary(r => r, SortKey);
            return renderers.OrderBy(r => keys[r], Comparer<List<float>>.Create(Compare)).ToList();
        }

        private List<float> SortKey(SpriteRenderer r)
        {
            var levels = new List<float[]> { Level(r.sortingLayerID, r.sortingOrder, r.transform) };
            for (Transform t = r.transform; t != null; t = t.parent)
                if (t.TryGetComponent(out SortingGroup group) && group.enabled) levels.Add(Level(group.sortingLayerID, group.sortingOrder, t));
            levels.Reverse();
            return levels.SelectMany(l => l).ToList();
        }

        private float[] Level(int layer, int sortingOrder, Transform t) =>
            new[] { SortingLayer.GetLayerValueFromID(layer), sortingOrder, -t.position.z, order[t] };

        private static int Compare(List<float> a, List<float> b)
        {
            for (int i = 0; i < Mathf.Min(a.Count, b.Count); i++)
                if (a[i] != b[i]) return a[i].CompareTo(b[i]);
            return a.Count.CompareTo(b.Count);
        }

        public void Dispose()
        {
            UnityEngine.Object.DestroyImmediate(root);
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }
}
