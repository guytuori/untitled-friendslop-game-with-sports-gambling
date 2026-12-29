using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// "This can be interacted with" (added 2026-11-03): a flat gold arrow hovering over the object, pointing
    /// down at it, spinning like the pickups (one turn every 2 s) and bobbing gently, with a soft pulsing glow
    /// behind it and a light bloom.
    ///
    /// Who gets one (each adds its own with <see cref="Add"/> when it finds its objects):
    ///   - Ninja Pirate Tower's pumps (RisingWaterManager) - only while that pump would still raise the water;
    ///   - the zoo's dinosaurs (Dinosaurs) - the arrow follows them around;
    ///   - mine carts (MineCarts) - while they stand waiting;
    ///   - the maps' doors and Ninja Pirate Tower's cannons (MapProps) - cannons only while they're ready.
    ///
    /// RANGE AND DRAWN ON TOP (2026-11-20): a marker only shows while this machine's player is within
    /// <see cref="VisibleRange"/> of the arrow (about 20 blocks), and the arrow and glow are drawn over everything
    /// (no depth test, drawn after the rest of the scene), so an arrow above an object in a low tunnel isn't cut off
    /// by the ceiling it pokes into - and one behind a wall still shows, but only that close.
    ///
    /// FADED BEHIND WALLS (2026-11-20, to try out): when neither the arrow nor the top of its object can be seen from
    /// the camera (raycasts that skip players, triggers and the object itself), the arrow and glow fade to
    /// <see cref="HiddenAlpha"/> over <see cref="FadeSeconds"/>. Checking the object's top as well as the arrow keeps
    /// an arrow poking into a low ceiling at full strength. Set HiddenAlpha to 1 to turn the fading off.
    ///
    /// KEY PROMPT (2026-11-24): an owner can also say when this machine's player is close enough to use the object
    /// (<see cref="Add"/>'s inReach); then InteractPromptHUD shows the Interact key's badge beside the arrow (for the
    /// nearest such marker only).
    ///
    /// ONE CHOICE (2026-12-26 - the user: a dinosaur by a sewer door took the Interact press while the key prompt was on the
    /// door): the marker with the key prompt is THE one Interact works on. Everything that listens for Interact asks
    /// <see cref="IsChosen"/> about its object instead of looking for the nearest by itself, so what's shown and what
    /// happens can't differ, and one press never sets off two things.
    ///
    /// The arrow is Resources/Interact/InteractArrow.png if there is one (pointing down, transparent
    /// background), otherwise one drawn in code. Purely local visuals: nothing networked, no colliders.
    ///
    /// GLOW: the arrow and glow are drawn brighter than white (HDR), and a hidden global post-processing
    /// Volume adds a Bloom that only picks up pixels that bright (threshold 1.1), so the rest of the (very
    /// white) maps don't bloom. Without HDR on the render pipeline there's no bloom - just the arrow and glow.
    /// If a scene Volume already has a Bloom, this one (priority 999) takes over its settings.
    /// </summary>
    public sealed class InteractMarker : MonoBehaviour
    {
        public const string ArrowTexturePath = "Interact/InteractArrow";

        /// <summary>A marker shows only while this machine's player (the middle of its body) is this close to the arrow (meters).</summary>
        public const float VisibleRange = 40f;

        private const int RenderQueue = 4000;         // after the scene's own transparent things ("Overlay")

        /// <summary>How see-through a marker gets when the camera can't see it or its object (1 = no fading).</summary>
        public const float HiddenAlpha = 0.3f;

        /// <summary>Seconds to fade between seen and hidden.</summary>
        public const float FadeSeconds = 0.2f;

        private static readonly RaycastHit[] s_Hits = new RaycastHit[16];

        private const float ArrowWidth = 0.9f;        // meters
        private const float GlowWidth = 2.2f;
        private const float GapAboveTop = 0.75f;      // from the top of the object to the arrow's tip
        private const float BobHeight = 0.15f;
        private const float BobSeconds = 1.6f;
        private const float SecondsPerSpin = 2f;      // same as the pickups
        private const float PulseSeconds = 1.3f;
        private const float ArrowBrightness = 1.8f;   // HDR multipliers (only when HDR is on)
        private const float GlowBrightness = 1.5f;
        private const float BloomThreshold = 1.1f;
        private const float BloomIntensity = 0.6f;

        private static readonly Color GlowColor = new Color(1f, 0.85f, 0.4f, 1f);

        private static Sprite s_ArrowSprite;
        private static Sprite s_GlowSprite;
        private static Material s_ArrowMaterial;
        private static Material s_GlowMaterial;
        private static bool s_ResourcesMade;
        private static Volume s_BloomVolume;

        private static readonly System.Collections.Generic.List<InteractMarker> s_All = new System.Collections.Generic.List<InteractMarker>();

        /// <summary>Every marker there is now.</summary>
        public static System.Collections.Generic.IReadOnlyList<InteractMarker> All => s_All;

        private Transform m_Target;
        private Func<bool> m_InReach;
        private Vector3 m_LocalTop;      // the top of the object, in the target's own space
        private Func<bool> m_IsAvailable;
        private Transform m_Arrow;
        private Transform m_Glow;
        private SpriteRenderer m_GlowRenderer;
        private SpriteRenderer m_ArrowRenderer;
        private float m_Fade = 1f;       // 1 seen .. HiddenAlpha behind something
        private float m_ArrowHalfHeight;
        private float m_Phase;           // so markers don't all bob in step

        /// <summary>
        /// Puts a marker over <paramref name="target"/>. <paramref name="worldBounds"/> is the object's size now
        /// (the arrow sits above its top, centred, and follows the target as it moves and turns).
        /// <paramref name="isAvailable"/> (optional) hides the marker while it returns false. <paramref name="inReach"/>
        /// (optional): true while this machine's player is close enough to use it - the Interact key prompt shows then.
        /// The marker removes itself when the target is destroyed.
        /// </summary>
        public static InteractMarker Add(Transform target, Bounds worldBounds, Func<bool> isAvailable = null, Func<bool> inReach = null)
        {
            if (target == null) return null;
            MakeResources();

            var go = new GameObject($"InteractMarker ({target.name})");
            var marker = go.AddComponent<InteractMarker>();
            marker.m_Target = target;
            marker.m_LocalTop = target.InverseTransformPoint(new Vector3(worldBounds.center.x, worldBounds.max.y, worldBounds.center.z));
            marker.m_IsAvailable = isAvailable;
            marker.m_InReach = inReach;
            marker.m_Phase = UnityEngine.Random.value * BobSeconds;
            marker.Build();
            marker.LateUpdate();
            return marker;
        }

        /// <summary>The combined renderer bounds of <paramref name="root"/> (false if it has none).</summary>
        public static bool TryGetRendererBounds(Transform root, out Bounds bounds)
        {
            bounds = default;
            bool found = false;
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                if (!found) { bounds = r.bounds; found = true; }
                else bounds.Encapsulate(r.bounds);
            }
            return found;
        }

        /// <summary>The arrow is showing (available, and this machine's player is within <see cref="VisibleRange"/>).</summary>
        public bool IsShown => m_Arrow != null && m_Arrow.gameObject.activeSelf;

        /// <summary>Showing, and this machine's player is close enough to use the object (see <see cref="Add"/>).</summary>
        public bool InReach
        {
            get
            {
                if (!IsShown || m_InReach == null) return false;
                try { return m_InReach(); }
                catch (Exception) { return false; }
            }
        }

        private static InteractMarker s_Chosen;
        private static int s_ChosenFrame = -10;

        /// <summary>
        /// Picks the marker Interact works on now - the one the key prompt goes beside: the nearest arrow of those in reach
        /// (none with the Esc menu open, while out, or while riding a dinosaur - Interact gets off then). InteractPromptHUD
        /// calls it every frame, after the markers have moved.
        /// </summary>
        public static InteractMarker Choose()
        {
            s_Chosen = FindNearestInReach();
            s_ChosenFrame = Time.frameCount;
            return s_Chosen;
        }

        /// <summary>
        /// Is <paramref name="target"/> (the object a marker was added to) the one Interact works on? It's the choice the player
        /// was looking at when they pressed - last frame's prompt - and it stays the same for everything that asks this frame,
        /// even if the first to act changes what's in reach.
        /// </summary>
        public static bool IsChosen(Transform target)
        {
            if (Time.frameCount - s_ChosenFrame > 1) Choose(); // no prompt on screen to go by
            return target != null && s_Chosen != null && s_Chosen.m_Target == target;
        }

        private static InteractMarker FindNearestInReach()
        {
            if (InGameMenu.IsOpen) return null;
            CorePlayerManager local = NetworkPlayers.Local;
            if (local == null) return null;
            if (local.PlayerState != null && local.PlayerState.LifeState == PlayerLifeState.Eliminated) return null;
            if (DinosaurRider.IsLocalPlayerRidingAny || MineCartRider.IsLocalPlayerRiding) return null;

            Vector3 body = local.transform.position + Vector3.up * 0.9f;
            InteractMarker best = null;
            float bestDistance = float.PositiveInfinity;
            foreach (InteractMarker marker in s_All)
            {
                if (marker == null || !marker.InReach) continue;
                float distance = (marker.ArrowPosition - body).sqrMagnitude;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = marker;
                }
            }
            return best;
        }

        /// <summary>Where the arrow is (its centre).</summary>
        public Vector3 ArrowPosition => transform.position;

        /// <summary>1 when seen, down to <see cref="HiddenAlpha"/> behind something.</summary>
        public float Fade => m_Fade;

        private void Awake() => s_All.Add(this);

        private void OnDestroy() => s_All.Remove(this);

        private void Build()
        {
            m_Glow = MakeSprite("Glow", s_GlowSprite, s_GlowMaterial, GlowWidth, 0, out m_GlowRenderer);
            m_Arrow = MakeSprite("Arrow", s_ArrowSprite, s_ArrowMaterial, ArrowWidth, 1, out SpriteRenderer arrow);
            m_ArrowRenderer = arrow;
            m_ArrowHalfHeight = arrow.sprite != null ? arrow.sprite.bounds.extents.y * m_Arrow.localScale.y : ArrowWidth * 0.5f;
        }

        private Transform MakeSprite(string objectName, Sprite sprite, Material material, float width, int order, out SpriteRenderer renderer)
        {
            var go = new GameObject(objectName);
            go.transform.SetParent(transform, false);
            renderer = go.AddComponent<SpriteRenderer>();
            renderer.sprite = sprite;
            if (material != null) renderer.sharedMaterial = material;
            renderer.sortingOrder = order;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            float spriteWidth = sprite != null ? sprite.bounds.size.x : 1f;
            go.transform.localScale = Vector3.one * (width / Mathf.Max(0.01f, spriteWidth));
            return go.transform;
        }

        private void LateUpdate()
        {
            if (m_Target == null)
            {
                Destroy(gameObject);
                return;
            }

            float t = Time.time;
            float bob = Mathf.Sin((t + m_Phase) / BobSeconds * Mathf.PI * 2f) * BobHeight;
            Vector3 top = m_Target.TransformPoint(m_LocalTop);
            Vector3 centre = top + Vector3.up * (GapAboveTop + m_ArrowHalfHeight + BobHeight + bob);

            bool show = m_Target.gameObject.activeInHierarchy && LocalPlayerNear(centre) && (m_IsAvailable == null || m_IsAvailable());
            bool appearing = show && !m_Arrow.gameObject.activeSelf;
            if (m_Arrow.gameObject.activeSelf != show)
            {
                m_Arrow.gameObject.SetActive(show);
                m_Glow.gameObject.SetActive(show);
            }
            if (!show) return;

            transform.position = centre;

            // Faded while hidden behind something (straight to the right look when it first appears).
            Camera cam = Camera.main;
            float fadeTarget = cam == null || HiddenAlpha >= 1f || CanSee(cam.transform.position, centre, top) ? 1f : HiddenAlpha;
            m_Fade = appearing ? fadeTarget : Mathf.MoveTowards(m_Fade, fadeTarget, Time.deltaTime * (1f - HiddenAlpha) / FadeSeconds);
            Color arrowColour = m_ArrowRenderer.color;
            arrowColour.a = m_Fade;
            m_ArrowRenderer.color = arrowColour;

            // Spinning about the vertical, like the pickups.
            float angle = Mathf.Repeat(t / SecondsPerSpin, 1f) * 360f;
            m_Arrow.rotation = Quaternion.Euler(0f, angle, 0f);

            // The glow always faces the camera, and breathes.
            if (cam != null) m_Glow.rotation = cam.transform.rotation;
            float pulse = 0.5f + 0.5f * Mathf.Sin((t + m_Phase) / PulseSeconds * Mathf.PI * 2f);
            Color c = m_GlowRenderer.color;
            c.a = Mathf.Lerp(0.35f, 0.7f, pulse) * m_Fade;
            m_GlowRenderer.color = c;
        }

        /// <summary>True if the camera has a clear line to the arrow or to the top of its object.</summary>
        private bool CanSee(Vector3 eye, Vector3 arrow, Vector3 objectTop)
        {
            return ClearLine(eye, arrow) || ClearLine(eye, objectTop + Vector3.up * 0.05f);
        }

        /// <summary>Nothing solid between the two points except players, triggers and the marked object itself.</summary>
        private bool ClearLine(Vector3 from, Vector3 to)
        {
            Vector3 d = to - from;
            float length = d.magnitude;
            if (length < 0.01f) return true;
            int count = Physics.RaycastNonAlloc(from, d / length, s_Hits, length, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Transform hit = s_Hits[i].collider.transform;
                if (hit.IsChildOf(m_Target)) continue; // the object itself
                if (s_Hits[i].collider.GetComponentInParent<CorePlayerManager>() != null) continue;
                return false;
            }
            return true;
        }

        private static bool LocalPlayerNear(Vector3 point)
        {
            CorePlayerManager local = NetworkPlayers.Local;
            if (local == null) return false;
            Vector3 body = local.transform.position + Vector3.up * 0.9f;
            return (point - body).sqrMagnitude <= VisibleRange * VisibleRange;
        }

        // =====================================================================================
        // Shared sprites, materials and the bloom
        // =====================================================================================

        private static void MakeResources()
        {
            if (s_ResourcesMade && s_ArrowSprite != null) return;
            s_ResourcesMade = true;

            bool hdr = IsHdr();

            var arrowTexture = Resources.Load<Texture2D>(ArrowTexturePath);
            if (arrowTexture == null) arrowTexture = DrawArrow(128);
            s_ArrowSprite = Sprite.Create(arrowTexture, new Rect(0f, 0f, arrowTexture.width, arrowTexture.height),
                new Vector2(0.5f, 0.5f), arrowTexture.width, 0, SpriteMeshType.FullRect);
            s_ArrowSprite.name = "InteractArrow";

            Texture2D glowTexture = DrawGlow(64);
            s_GlowSprite = Sprite.Create(glowTexture, new Rect(0f, 0f, glowTexture.width, glowTexture.height),
                new Vector2(0.5f, 0.5f), glowTexture.width, 0, SpriteMeshType.FullRect);
            s_GlowSprite.name = "InteractGlow";

            // UI/Default (always in builds) draws sprites like Sprites/Default - texture x vertex colour x _Color, which may
            // go above 1, and that's what the bloom picks up - but its depth test is a material setting
            // (unity_GUIZTestMode), so it can be switched off: the markers draw over walls and ceilings. Sprites/Default
            // (always tested against depth) is the fallback.
            Shader shader = Shader.Find("UI/Default");
            bool onTop = shader != null;
            if (shader == null) shader = Shader.Find("Sprites/Default");
            if (shader != null)
            {
                float a = hdr ? ArrowBrightness : 1f;
                float g = hdr ? GlowBrightness : 1f;
                s_ArrowMaterial = MakeMaterial(shader, "InteractArrow", new Color(a, a, a, 1f), RenderQueue + 1, onTop);
                s_GlowMaterial = MakeMaterial(shader, "InteractGlow", new Color(GlowColor.r * g, GlowColor.g * g, GlowColor.b * g, 1f), RenderQueue, onTop);
                if (!onTop) Debug.LogWarning("[InteractMarker] No UI/Default shader - the markers can be hidden by walls and ceilings.");
            }
            else
            {
                Debug.LogWarning("[InteractMarker] No Sprites/Default shader - the markers use the default sprite material (no glow brightness).");
            }

            if (hdr) EnsureBloom();
            else Debug.Log("[InteractMarker] HDR is off on the render pipeline - interact markers without bloom.");
        }

        private static Material MakeMaterial(Shader shader, string materialName, Color color, int queue, bool onTop)
        {
            var material = new Material(shader) { name = materialName, color = color, renderQueue = queue };
            if (onTop) material.SetInt("unity_GUIZTestMode", (int)CompareFunction.Always);
            return material;
        }

        private static bool IsHdr()
        {
            var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            return urp != null && urp.supportsHDR;
        }

        private static void EnsureBloom()
        {
            if (s_BloomVolume != null) return;

            var go = new GameObject("InteractMarkerBloom") { hideFlags = HideFlags.HideInHierarchy };
            go.layer = 0; // Default - the layer the gameplay camera's volume mask includes
            DontDestroyOnLoad(go);

            s_BloomVolume = go.AddComponent<Volume>();
            s_BloomVolume.isGlobal = true;
            s_BloomVolume.priority = 999f;
            s_BloomVolume.weight = 1f;

            VolumeProfile profile = ScriptableObject.CreateInstance<VolumeProfile>();
            profile.name = "Interact Marker Bloom";
            Bloom bloom = profile.Add<Bloom>(true);
            bloom.threshold.Override(BloomThreshold);
            bloom.intensity.Override(BloomIntensity);
            bloom.scatter.Override(0.65f);
            bloom.tint.Override(Color.white);
            s_BloomVolume.sharedProfile = profile;
        }

        /// <summary>A gold arrow pointing down, with a dark outline, on a transparent background.</summary>
        private static Texture2D DrawArrow(int size)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = "InteractArrow", wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color32[size * size];
            float s = size / 128f;
            float outline = 7f * s;

            // In pixels, y up: head = triangle with its tip at the bottom; stem = box above it.
            Vector2 tip = new Vector2(64f, 18f) * s, headLeft = new Vector2(18f, 66f) * s, headRight = new Vector2(110f, 66f) * s;
            Vector2 stemMin = new Vector2(44f, 60f) * s, stemMax = new Vector2(84f, 116f) * s;

            var top = new Color(1f, 0.95f, 0.55f);
            var bottom = new Color(1f, 0.7f, 0.08f);
            var edge = new Color(0.32f, 0.18f, 0.02f);

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    var p = new Vector2(x + 0.5f, y + 0.5f);
                    float d = Mathf.Min(TriangleDistance(p, tip, headLeft, headRight), BoxDistance(p, stemMin, stemMax));

                    float alpha = Mathf.Clamp01(outline + 0.5f - d);          // shape + outline, antialiased
                    float fill = Mathf.Clamp01(0.5f - d);                      // inside the shape
                    Color body = Color.Lerp(bottom, top, (float)y / size);
                    Color c = Color.Lerp(edge, body, fill);
                    c.a = alpha;
                    pixels[y * size + x] = c;
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        /// <summary>A soft round glow: white, fading out to the edge.</summary>
        private static Texture2D DrawGlow(int size)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = "InteractGlow", wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color32[size * size];
            float half = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float r = new Vector2(x + 0.5f - half, y + 0.5f - half).magnitude / half;
                    float a = Mathf.Clamp01(1f - r);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, a * a);
                }
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        // Signed distances (negative inside). Edge-plane maximum: corners come out mitred, which suits an arrow.
        private static float BoxDistance(Vector2 p, Vector2 min, Vector2 max) =>
            Mathf.Max(Mathf.Max(min.x - p.x, p.x - max.x), Mathf.Max(min.y - p.y, p.y - max.y));

        private static float TriangleDistance(Vector2 p, Vector2 a, Vector2 b, Vector2 c) =>
            Mathf.Max(Mathf.Max(EdgeDistance(p, a, b, c), EdgeDistance(p, b, c, a)), EdgeDistance(p, c, a, b));

        /// <summary>Distance from the line a-b, positive on the side away from <paramref name="inside"/>.</summary>
        private static float EdgeDistance(Vector2 p, Vector2 a, Vector2 b, Vector2 inside)
        {
            Vector2 n = new Vector2(b.y - a.y, a.x - b.x).normalized;
            if (Vector2.Dot(inside - a, n) > 0f) n = -n;
            return Vector2.Dot(p - a, n);
        }
    }
}
