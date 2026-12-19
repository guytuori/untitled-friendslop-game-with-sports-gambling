using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>One of the invisible trigger boxes a <see cref="PlayerEndPoint"/> builds for itself (added at runtime).</summary>
    [RequireComponent(typeof(Collider))]
    public class PlayerEndPointTrigger : MonoBehaviour
    {
        private PlayerEndPoint m_EndPoint;

        private void Awake()
        {
            m_EndPoint = GetComponentInParent<PlayerEndPoint>();
        }

        private void OnTriggerEnter(Collider other) => Check(other);

        // Also while standing in it: in case the round only just started or a report was lost, and so the end point knows
        // the player hasn't stepped away (it only asks "End Round Early?" again after they have).
        private void OnTriggerStay(Collider other) => Check(other);

        private void Check(Collider other)
        {
            if (m_EndPoint == null) return;
            if (!other.TryGetComponent(out CorePlayerManager player)) return;
            if (!player.IsOwner || !player.IsSpawned) return;
            m_EndPoint.LocalPlayerTouching();
        }
    }
}
