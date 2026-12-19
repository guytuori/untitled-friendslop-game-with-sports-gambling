using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Graphics Settings > Show FPS (2026-12-11, off by default): the frames per second as small text in the top-right
    /// corner of the screen, on every screen. Averaged over half a second so it's readable. Drawn with IMGUI by a hidden
    /// object made at startup, so it needs no scene setup and sits over everything.
    /// </summary>
    [AddComponentMenu("")]
    public sealed class FpsCounter : MonoBehaviour
    {
        private const float Interval = 0.5f;

        private int m_Frames;
        private float m_Elapsed;
        private string m_Text = "";
        private GUIStyle m_Style, m_Shadow;
        private int m_StyleHeight;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Create()
        {
            var go = new GameObject("[FPS]") { hideFlags = HideFlags.HideInHierarchy };
            DontDestroyOnLoad(go);
            go.AddComponent<FpsCounter>();
        }

        private static bool Showing => GraphicsSettingsService.Current != null && GraphicsSettingsService.Current.ShowFps;

        private void Update()
        {
            if (!Showing)
            {
                m_Frames = 0;
                m_Elapsed = 0f;
                m_Text = "";
                return;
            }

            m_Frames++;
            m_Elapsed += Time.unscaledDeltaTime;
            if (m_Elapsed >= Interval)
            {
                m_Text = Mathf.RoundToInt(m_Frames / m_Elapsed) + " FPS";
                m_Frames = 0;
                m_Elapsed = 0f;
            }
        }

        private void OnGUI()
        {
            if (!Showing || string.IsNullOrEmpty(m_Text) || Event.current.type != EventType.Repaint) return;

            if (m_Style == null || m_StyleHeight != Screen.height)
            {
                m_StyleHeight = Screen.height;
                int size = Mathf.Max(10, Mathf.RoundToInt(Screen.height / 70f)); // about 15 px at 1080p
                m_Style = new GUIStyle(GUI.skin.label) { fontSize = size, alignment = TextAnchor.UpperRight };
                m_Style.normal.textColor = new Color(1f, 1f, 1f, 0.85f);
                m_Shadow = new GUIStyle(m_Style);
                m_Shadow.normal.textColor = new Color(0f, 0f, 0f, 0.7f);
            }

            float margin = Mathf.Max(4f, Screen.height / 180f);
            var rect = new Rect(0f, margin, Screen.width - margin, m_Style.fontSize * 2f);
            GUI.Label(new Rect(rect.x + 1f, rect.y + 1f, rect.width, rect.height), m_Text, m_Shadow);
            GUI.Label(rect, m_Text, m_Style);
        }
    }
}
