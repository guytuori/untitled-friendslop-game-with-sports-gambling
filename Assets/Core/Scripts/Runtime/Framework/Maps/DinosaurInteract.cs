using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Listens for the Interact button for the zoo dinosaurs (added to the map by <see cref="Dinosaurs"/>): next to a
    /// dinosaur it climbs on for a ride and the dinosaur roars (<see cref="DinosaurRider"/>, 2026-11-08 - it used to
    /// just roar); while riding, it lets go. Only the dinosaur with the key prompt (InteractMarker.IsChosen, 2026-12-26) - not
    /// one that happens to stand by the door the player is opening.
    /// </summary>
    public class DinosaurInteract : MonoBehaviour
    {
        private InputBindingsData m_Bindings;

        private void Awake()
        {
            m_Bindings = InputBindingsStore.Load();
            InputBindingsStore.Saved += ReloadBindings; // rebound mid-game
        }

        private void OnDestroy()
        {
            InputBindingsStore.Saved -= ReloadBindings;
        }

        private void ReloadBindings() => m_Bindings = InputBindingsStore.Load();

        private void Update()
        {
            if (InGameMenu.IsOpen || CoreInputHandler.GameplayInputBlocked || m_Bindings == null) return;
            if (!BoundControls.WasPressed(m_Bindings.Keyboard.Interact, m_Bindings.Gamepad.Interact)) return;

            CorePlayerManager local = NetworkPlayers.Local;
            if (local == null) return;
            DinosaurRider rider = DinosaurRider.For(local);
            if (rider == null) return;

            if (rider.IsRiding)
            {
                rider.Dismount();
                return;
            }

            int index = Dinosaurs.FindChosen();
            if (index >= 0) rider.Mount(index);
        }
    }
}
