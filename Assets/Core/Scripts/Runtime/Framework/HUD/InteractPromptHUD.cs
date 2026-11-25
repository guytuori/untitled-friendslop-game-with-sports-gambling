using UnityEngine;
using UnityEngine.UIElements;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// The Interact key prompt (2026-11-24): once this machine's player is close enough to use something with an
    /// <see cref="InteractMarker"/> (a door, cannon, pump or dinosaur - each owner says what "close enough" is), the
    /// Interact key's badge (<see cref="KeyBadge"/>, the same white badge as the item slot's and the phone's) pops up just
    /// right of its arrow. Only the nearest one gets it. It fades with the arrow behind walls and hides while the
    /// Esc menu is open or the player is out. CoreHUD adds it at runtime.
    /// </summary>
    [DefaultExecutionOrder(100)] // after the markers have moved this frame
    public class InteractPromptHUD : MonoBehaviour
    {
        private const float BadgeSize = 40f;
        private const float SideOffset = 0.75f;   // meters right of the arrow's centre (the arrow is 0.9 m wide)
        private const float PopSeconds = 0.25f;

        private VisualElement m_Root;
        private VisualElement m_Badge;
        private Label m_Key;
        private InputBindingsData m_Bindings;
        private InteractMarker m_Shown;
        private float m_PopStart = -10f;

        public void Initialize(VisualElement parent)
        {
            m_Bindings = InputBindingsStore.Load();
            InputBindingsStore.Saved += ReloadBindings;

            m_Root = parent;
            m_Badge = KeyBadge.Make(BadgeSize, out m_Key);
            m_Badge.name = "interact-prompt";
            m_Badge.style.position = Position.Absolute;
            m_Badge.style.transformOrigin = new TransformOrigin(0, Length.Percent(50));
            m_Badge.style.display = DisplayStyle.None;
            parent.Add(m_Badge);
            GameFont.Apply(m_Badge);
        }

        private void ReloadBindings() => m_Bindings = InputBindingsStore.Load();

        private void OnDestroy()
        {
            InputBindingsStore.Saved -= ReloadBindings;
            m_Badge?.RemoveFromHierarchy();
        }

        private void LateUpdate()
        {
            if (m_Badge == null) return;

            InteractMarker marker = FindMarker(out Camera cam);
            if (marker == null)
            {
                m_Shown = null;
                m_Badge.style.display = DisplayStyle.None;
                return;
            }

            Vector3 world = marker.ArrowPosition + cam.transform.right * SideOffset;
            if (cam.WorldToViewportPoint(world).z <= 0f || m_Badge.panel == null)
            {
                m_Badge.style.display = DisplayStyle.None;
                return;
            }

            if (marker != m_Shown)
            {
                m_Shown = marker;
                m_PopStart = Time.unscaledTime;
            }

            if (m_Bindings != null) KeyBadge.SetKey(m_Key, BadgeSize, m_Bindings.Keyboard.Interact, m_Bindings.Gamepad.Interact);

            Vector2 point = RuntimePanelUtils.CameraTransformWorldToPanel(m_Badge.panel, world, cam);
            m_Badge.style.display = DisplayStyle.Flex;
            m_Badge.style.left = point.x;
            m_Badge.style.top = point.y - BadgeSize * 0.5f;
            m_Badge.style.opacity = marker.Fade;

            float pop = (Time.unscaledTime - m_PopStart) / PopSeconds;
            float scale = pop >= 0f && pop < 1f ? Mathf.Lerp(0.5f, 1f, 1f - (1f - pop) * (1f - pop)) + 0.15f * Mathf.Sin(pop * Mathf.PI) : 1f;
            m_Badge.style.scale = new Scale(new Vector2(scale, scale));
        }

        /// <summary>The nearest marker this machine's player can use now, or null.</summary>
        private static InteractMarker FindMarker(out Camera cam)
        {
            cam = Camera.main;
            if (cam == null || InGameMenu.IsOpen) return null;

            CorePlayerManager local = NetworkPlayers.Local;
            if (local == null) return null;
            if (local.PlayerState != null && local.PlayerState.LifeState == PlayerLifeState.Eliminated) return null;

            Vector3 body = local.transform.position + Vector3.up * 0.9f;
            InteractMarker best = null;
            float bestDistance = float.PositiveInfinity;
            foreach (InteractMarker marker in InteractMarker.All)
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
    }
}
