using System;
using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// What a player is wearing because of the item they're using (2026-12-27): the jetpack or glider on their back, or boots on
    /// their feet. It appears the moment they press Use Item and stays until the item runs out - on the ground, in the air,
    /// whatever they're doing - so everyone can see who has what.
    ///   - Back: the Jetpack (its flames only while it's burning) and the Glider.
    ///   - Feet: rocket boots for the Rocket Shoes, Super Rocket Shoes and Hyper Mode (their flames only while moving); plain
    ///     boots for the jump boots and the Gravity, Magnet and Slippery Boots; shoes on springs for the Spring Shoes and Super
    ///     Spring Shoes, which hold the player up off the ground by the springs' height (the model only, not their collision).
    ///
    /// Everyone sees it on everyone: the owner reads their own item slot and puts the item in PlayerScore's networked
    /// WornItem; every client builds the model from that. It hides while the player is out, like the rest of them.
    ///
    /// The models are the items' Worn Model in Resources/ItemCatalog (ItemCatalogBuilder fills them in from
    /// Assets/_models/Other). FITTING: the gear is put on every frame, after the animation, by the character's joints, so it
    /// moves with them. The back gear goes by the middle of the shoulders, up the spine (hips to neck) and square to the
    /// shoulders: flat along the back while gliding, for one. The boots go by each foot joint, compared with how that foot
    /// stands in the character's own model (flat, toes forward). The sizes and offsets below were fitted against all 22
    /// characters; the few that differ get their own (<see cref="ExtraFor"/>, <see cref="BlockyBoots"/>).
    ///
    /// Added to every avatar when it spawns (NetworkPlayers) - no prefab setup.
    /// </summary>
    [DefaultExecutionOrder(200)] // LateUpdate after the poses done in code (ice jump crouch, glide tilt, riding a dinosaur)
    [DisallowMultipleComponent]
    public class PlayerBackGear : MonoBehaviour
    {
        /// <summary>The object everything worn is in, under the character model.</summary>
        public const string ObjectName = "Worn Gear";

        /// <summary>How a back model goes on: its size, and where its origin goes from the middle of the shoulders (meters).</summary>
        private struct Fit
        {
            public float Scale;
            public float Up;    // up the spine
            public float Back;  // away from the back
            public float Tilt;  // degrees: the top leans away from the head
        }

        // The jetpack: about 0.77 m across the thrusters and 0.5 m tall. (The model is 3.1 across, standing up along its Z,
        // with the side that goes against the back at +Y.)
        private static readonly Fit JetpackFit = new Fit { Scale = 0.25f, Up = -0.36f, Back = 0.225f };

        // The glider: about 2.1 m across the wings, the nose just over the head. (The model is 5.1 across, nose along +Y, the
        // top of the wing at +Z.)
        private static readonly Fit GliderFit = new Fit { Scale = 0.42f, Up = -0.03f, Back = 0.11f, Tilt = 4f };

        /// <summary>How the boots go on: their size (width, height, length) and how far forward of the ankle (meters).</summary>
        private struct BootFit
        {
            public Vector3 Scale; // the model's own axes: X across, Y along the foot (toes at +Y), Z up
            public float Forward;
            public float Sole;    // the bottom of the shoe in the model (Z)
            public float Springs; // how far springs hang below the sole in the model (0: none)
        }

        // The city characters (all on the same skeleton): 0.17 m wide, 0.30 m long, 0.28 m high.
        private static readonly BootFit NormalBoots = new BootFit { Scale = new Vector3(0.17f, 0.165f, 0.15f), Forward = 0.05f, Sole = 0.06f };

        // Our own blocky characters (Pirate, Girl), with much bigger feet: 0.25 m wide, 0.40 m long, 0.34 m high. Told apart by
        // how high the ankle is.
        private static readonly BootFit BlockyBoots = new BootFit { Scale = new Vector3(0.26f, 0.215f, 0.18f), Forward = 0.035f, Sole = 0.06f };
        private const float BlockyAnkleHeight = 0.1f;

        // The spring shoes: low shoes, so taller for their size than the boots to come up over the foot. The springs hold the
        // city characters up 0.10 m and the blocky ones 0.18 m.
        private static readonly BootFit NormalSprings = new BootFit { Scale = new Vector3(0.23f, 0.165f, 0.16f), Forward = 0.045f, Sole = 0.01f, Springs = 0.57f };
        private static readonly BootFit BlockySprings = new BootFit { Scale = new Vector3(0.35f, 0.215f, 0.29f), Forward = 0.035f, Sole = 0.01f, Springs = 0.57f };

        /// <summary>Up on the springs with ground this close under the feet (m) - not in the air, on a rail, wall or pole.</summary>
        private const float SpringGroundRange = 0.35f;
        private const float SpringLiftSeconds = 0.1f;
        private static readonly RaycastHit[] s_GroundHits = new RaycastHit[8];

        private const float SoleBelowFoot = 0.012f; // the boot's sole goes this far under the foot's own, so it covers it

        /// <summary>The rocket boots' flames are lit while moving faster than this across the ground (m/s) - and for a moment after.</summary>
        private const float FlameSpeed = 2f;
        private const float FlameLingerSeconds = 0.15f;

        // PlayerScore.WornItem: the item, plus this while the jetpack's flames are lit.
        private const int BurningFlag = 1 << 8;
        private const int ItemMask = BurningFlag - 1;

        private static readonly int CullId = Shader.PropertyToID("_Cull");
        private static readonly Dictionary<Material, Material> s_TwoSided = new Dictionary<Material, Material>();
        private static readonly HashSet<ItemId> s_Warned = new HashSet<ItemId>();

        /// <summary>One foot: its joint, how that joint is turned when the foot stands flat, and the boot.</summary>
        private class Foot
        {
            public Transform Joint;
            public Quaternion Flat;     // the joint's rotation in the character's model, standing (toes +Z, up +Y)
            public float AnkleHeight;   // the joint above the sole
            public Transform Boot;
        }

        private CorePlayerManager m_Player;
        private PlayerScore m_Score;
        private PlayerCharacterModel m_Character;
        private LocalItemSlot m_Slot;
        private Animator m_Animator;

        private ItemId m_Shown = ItemId.None;
        private Transform m_Gear;
        private Transform m_BackModel;
        private readonly Foot[] m_Feet = { new Foot(), new Foot() };
        private Renderer[] m_Renderers;
        private readonly List<Renderer> m_Flames = new List<Renderer>();
        private readonly List<Renderer> m_OwnShoes = new List<Renderer>(); // the character's own, hidden under the boots
        private Transform m_Left, m_Right, m_Hips, m_Neck;
        private bool m_Visible, m_FlamesLit;
        private Vector3 m_LastPosition;
        private float m_MovingUntil;

        // Up on the springs: how far (0-1), and what was done to the hips joint last frame.
        private float m_Lift;
        private Transform m_LiftedHips;
        private Vector3 m_HipsBefore, m_HipsAfter;

        private static bool IsBackItem(ItemId item) => item == ItemId.Jetpack || item == ItemId.Glider;

        private static bool IsFootItem(ItemId item) => IsRocketBoots(item) || IsSpringShoes(item)
            || item == ItemId.DoubleJumpBoots || item == ItemId.TripleJumpBoots || item == ItemId.QuadrupleJumpBoots
            || item == ItemId.GravityBoots || item == ItemId.MagnetBoots || item == ItemId.SlipperyBoots;

        private static bool IsRocketBoots(ItemId item) =>
            item == ItemId.RocketShoes || item == ItemId.SuperRocketShoes || item == ItemId.HyperMode;

        private static bool IsSpringShoes(ItemId item) => item == ItemId.SpringShoes || item == ItemId.SuperSpringShoes;

        /// <summary>Adds this to a freshly spawned avatar (once).</summary>
        public static void Attach(CorePlayerManager player)
        {
            if (player == null) return;
            var gear = player.GetComponent<PlayerBackGear>();
            if (gear == null) gear = player.gameObject.AddComponent<PlayerBackGear>();
            gear.m_Player = player;
            gear.m_Score = player.GetComponent<PlayerScore>();
        }

        private void OnDisable() => TakeOff();

        private void LateUpdate()
        {
            UndoLift();
            if (m_Player == null || !m_Player.IsSpawned) return;
            TrackMovement();

            int worn;
            if (m_Player.IsOwner)
            {
                worn = OwnItem();
                if (m_Score != null) m_Score.SetWornItem(worn);
            }
            else
            {
                worn = m_Score != null ? m_Score.WornItem : 0;
            }

            // (m_Gear also goes when PlayerCharacterModel swaps the character - then it's built again on the new one.)
            var item = (ItemId)(worn & ItemMask);
            if (item != m_Shown || (item != ItemId.None && m_Gear == null)) PutOn(item);
            if (m_Gear == null) return;

            // Finished: PlayerFinishFade is fading out everything on the player, this too - leave how it looks to that.
            if (!IsFinishing)
            {
                bool alive = IsAlive;
                bool flames = IsRocketBoots(item) ? Time.time < m_MovingUntil : (worn & BurningFlag) != 0;
                ShowParts(alive, alive && flames);
                HideOwnShoes();
            }
            if (m_BackModel != null) PlaceOnBack();
            else
            {
                if (IsSpringShoes(item)) StandOnSprings();
                PlaceOnFeet();
            }
        }

        private bool IsAlive => m_Player.PlayerState == null || m_Player.PlayerState.LifeState != PlayerLifeState.Eliminated;

        private bool IsFinishing => TryGetComponent(out PlayerFinishFade _);

        /// <summary>What this machine's own player is wearing now: the item running in their slot, if it's one that shows.</summary>
        private int OwnItem()
        {
            if (m_Slot == null) TryGetComponent(out m_Slot);
            if (m_Slot == null || m_Slot.State != LocalItemSlot.SlotState.Active) return 0;
            ItemId item = m_Slot.Item;
            if (!IsBackItem(item) && !IsFootItem(item)) return 0;

            bool burning = item == ItemId.Jetpack && m_Player.CoreMovement != null
                           && m_Player.CoreMovement.TryGetComponent(out JetpackAbility jetpack) && jetpack.IsBurning;
            return (int)item | (burning ? BurningFlag : 0);
        }

        /// <summary>Notes whether the player is moving across the ground (from where they are, so it works for everyone's avatar).</summary>
        private void TrackMovement()
        {
            Vector3 moved = transform.position - m_LastPosition;
            m_LastPosition = transform.position;
            moved.y = 0f;
            if (Time.deltaTime > 0f && moved.magnitude > FlameSpeed * Time.deltaTime) m_MovingUntil = Time.time + FlameLingerSeconds;
        }

        // =====================================================================================
        // Putting it on and taking it off
        // =====================================================================================

        private void PutOn(ItemId item)
        {
            TakeOff();
            if (item == ItemId.None) return;
            if (IsFinishing) return; // already fading out: nothing new

            bool onFeet = IsFootItem(item);
            if (onFeet && ShownCharacter == "Arachne") return; // spider legs: no feet to put them on

            GameObject model = ItemCatalog.Get(item)?.wornModel;
            if (model == null)
            {
                if (s_Warned.Add(item)) Debug.LogWarning($"[Items] {item} has no Worn Model in Resources/ItemCatalog - nothing to show on the player.", this);
                return;
            }

            var coreAnimator = GetComponentInChildren<CoreAnimator>(true);
            m_Animator = coreAnimator != null ? coreAnimator.Animator : null;
            if (m_Animator == null || !m_Animator.isHuman || m_Animator.avatar == null) return; // not ready yet: next frame
            if (!(onFeet ? FindFeet() : FindBack())) return;

            m_Shown = item;
            m_Gear = new GameObject(ObjectName).transform;
            m_Gear.SetParent(m_Animator.transform, false);

            if (onFeet)
            {
                BootFit fit = BootsFor(m_Feet[0]);
                foreach (Foot foot in m_Feet)
                {
                    foot.Boot = MakePart(model, fit.Scale);
                    foreach (Renderer r in foot.Joint.GetComponentsInChildren<Renderer>(true)) m_OwnShoes.Add(r); // (blocky characters only: the others are one mesh)
                }
            }
            else
            {
                m_BackModel = MakePart(model, Vector3.one * BackFitFor(item).Scale);
            }

            m_Renderers = m_Gear.GetComponentsInChildren<Renderer>(true);
            foreach (Renderer r in m_Renderers)
            {
                r.gameObject.layer = m_Animator.gameObject.layer;
                if (r.name.IndexOf("flame", StringComparison.OrdinalIgnoreCase) >= 0) m_Flames.Add(r); // flame_L, rocket_flame...
                if (item == ItemId.Glider) MakeTwoSided(r); // the wing is a single sheet: from below it would be see-through
            }
            m_Visible = true;
            m_FlamesLit = true;
        }

        /// <summary>A copy of <paramref name="model"/> in the gear object, <paramref name="scale"/> big in the world.</summary>
        private Transform MakePart(GameObject model, Vector3 scale)
        {
            GameObject part = Instantiate(model, m_Gear);
            foreach (Animator animator in part.GetComponentsInChildren<Animator>(true)) Destroy(animator); // the importer adds one
            foreach (Collider collider in part.GetComponentsInChildren<Collider>(true)) Destroy(collider);
            float parentScale = Mathf.Abs(m_Animator.transform.lossyScale.x); // some characters are imported at another scale
            part.transform.localScale = scale / Mathf.Max(0.0001f, parentScale);
            return part.transform;
        }

        private void TakeOff()
        {
            UndoLift();
            m_Lift = 0f;
            if (m_Gear != null) Destroy(m_Gear.gameObject);
            m_Gear = null;
            m_BackModel = null;
            m_Feet[0].Boot = m_Feet[1].Boot = null;
            m_Renderers = null;
            m_Flames.Clear();
            m_Shown = ItemId.None;

            // Their own shoes back (unless everything is hidden anyway: while out, VisualsAddon shows them again on respawn).
            if (m_OwnShoes.Count > 0 && m_Player != null && m_Player.IsSpawned && IsAlive && !IsFinishing)
            {
                foreach (Renderer r in m_OwnShoes)
                {
                    if (r != null) r.enabled = true;
                }
            }
            m_OwnShoes.Clear();
        }

        /// <summary>Shows or hides the gear, and its flames, when that changes.</summary>
        private void ShowParts(bool visible, bool flames)
        {
            if (visible == m_Visible && flames == m_FlamesLit) return;
            m_Visible = visible;
            m_FlamesLit = flames;
            foreach (Renderer r in m_Renderers)
            {
                if (r != null) r.enabled = m_Flames.Contains(r) ? flames : visible;
            }
        }

        /// <summary>The character's own shoes stay hidden under the boots (every frame: a respawn switches the whole model back on).</summary>
        private void HideOwnShoes()
        {
            foreach (Renderer r in m_OwnShoes)
            {
                if (r != null && r.enabled) r.enabled = false;
            }
        }

        private string ShownCharacter
        {
            get
            {
                if (m_Character == null) TryGetComponent(out m_Character);
                return m_Character != null ? m_Character.ShownId : null;
            }
        }

        // =====================================================================================
        // On the back
        // =====================================================================================

        private bool FindBack()
        {
            m_Left = m_Animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            m_Right = m_Animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
            m_Hips = m_Animator.GetBoneTransform(HumanBodyBones.Hips);
            m_Neck = m_Animator.GetBoneTransform(HumanBodyBones.Neck);
            if (m_Neck == null) m_Neck = m_Animator.GetBoneTransform(HumanBodyBones.Head);
            return m_Left != null && m_Right != null && m_Hips != null && m_Neck != null;
        }

        /// <summary>Puts the gear on the back as it is this frame.</summary>
        private void PlaceOnBack()
        {
            if (m_Left == null || m_Right == null || m_Hips == null || m_Neck == null) return;

            Vector3 across = m_Right.position - m_Left.position;
            Vector3 spine = m_Neck.position - m_Hips.position;
            Vector3 forward = Vector3.Cross(across, spine);
            if (forward.sqrMagnitude < 1e-8f) return;
            forward.Normalize();
            Vector3 right = across.normalized;
            Vector3 up = Vector3.Cross(forward, right);

            Fit fit = BackFitFor(m_Shown);
            Vector3 middle = (m_Left.position + m_Right.position) * 0.5f;
            Quaternion rotation;
            if (m_Shown == ItemId.Jetpack)
            {
                rotation = Quaternion.LookRotation(up, forward); // its Z up the spine, its +Y side against the back
            }
            else
            {
                Quaternion tilt = Quaternion.AngleAxis(-fit.Tilt, right);
                rotation = Quaternion.LookRotation(tilt * -forward, tilt * up); // nose up the spine, top of the wing outwards
            }
            m_BackModel.SetPositionAndRotation(middle + up * fit.Up - forward * fit.Back, rotation);
        }

        private Fit BackFitFor(ItemId item)
        {
            Fit fit = item == ItemId.Jetpack ? JetpackFit : GliderFit;
            ExtraFor(ShownCharacter, item, out float up, out float back);
            fit.Up += up;
            fit.Back += back;
            return fit;
        }

        /// <summary>Characters with something behind their back (the rest are all within a few centimeters of each other).</summary>
        private static void ExtraFor(string characterId, ItemId item, out float up, out float back)
        {
            up = back = 0f;
            switch (characterId)
            {
                case "Hotdog": back = 0.12f; break; // the bun
                case "Girl": if (item == ItemId.Glider) back = 0.05f; break; // her hair
                case "Arachne": // long hair, and the spider's body below
                    back = 0.225f;
                    if (item == ItemId.Glider) up = 0.25f;
                    break;
            }
        }

        // =====================================================================================
        // On the feet
        // =====================================================================================

        private bool FindFeet()
        {
            GameObject standing = StandingModel();
            return FindFoot(m_Feet[0], HumanBodyBones.LeftFoot, standing) && FindFoot(m_Feet[1], HumanBodyBones.RightFoot, standing);
        }

        /// <summary>
        /// Finds a foot's joint, and from the character's model file - which stands in a T-pose, feet flat, facing +Z - how that
        /// joint is turned and how high it is then. Foot joints point every which way from one skeleton to the next, so this is
        /// what tells where its toes and sole are.
        /// </summary>
        private bool FindFoot(Foot foot, HumanBodyBones bone, GameObject standing)
        {
            foot.Joint = m_Animator.GetBoneTransform(bone);
            if (foot.Joint == null || standing == null) return false;

            foreach (Transform t in standing.GetComponentsInChildren<Transform>(true))
            {
                if (t.name != foot.Joint.name) continue;
                Transform root = standing.transform;
                foot.Flat = Quaternion.Inverse(root.rotation) * t.rotation;
                foot.AnkleHeight = root.InverseTransformPoint(t.position).y * Mathf.Abs(m_Animator.transform.lossyScale.y);
                return true;
            }
            return false;
        }

        /// <summary>The model file of the character showing here (the default one, the pirate, when none was picked).</summary>
        private GameObject StandingModel()
        {
            CharacterCatalog catalog = CharacterCatalog.Load();
            if (catalog == null) return null;
            string id = ShownCharacter;
            CharacterCatalog.Entry entry = string.IsNullOrEmpty(id) ? null : catalog.Find(id);
            if (entry == null || entry.model == null) entry = catalog.Find("Pirate");
            return entry != null ? entry.model : null;
        }

        private BootFit BootsFor(Foot foot)
        {
            bool blocky = foot.AnkleHeight > BlockyAnkleHeight;
            if (IsSpringShoes(m_Shown)) return blocky ? BlockySprings : NormalSprings;
            return blocky ? BlockyBoots : NormalBoots;
        }

        /// <summary>
        /// Raises the character by the springs' height while there's ground under them, so the springs stand on the floor instead
        /// of in it. The hips joint carries the whole body, and the animation writes it again every frame. Looks only: the
        /// player's own position and collision don't change, and every client does it for itself.
        /// </summary>
        private void StandOnSprings()
        {
            m_Lift = Mathf.MoveTowards(m_Lift, IsNearGround() ? 1f : 0f, Time.deltaTime / SpringLiftSeconds);
            Transform hips = m_Animator != null ? m_Animator.GetBoneTransform(HumanBodyBones.Hips) : null;
            if (hips == null || m_Lift <= 0f) return;

            BootFit fit = BootsFor(m_Feet[0]);
            m_LiftedHips = hips;
            m_HipsBefore = hips.localPosition;
            hips.position += Vector3.up * (m_Lift * (fit.Springs * fit.Scale.z + SoleBelowFoot));
            m_HipsAfter = hips.localPosition;
        }

        /// <summary>Takes last frame's lift off again if the animation didn't (it skips characters that are out of view), so it can't add up.</summary>
        private void UndoLift()
        {
            if (m_LiftedHips != null && m_LiftedHips.localPosition == m_HipsAfter) m_LiftedHips.localPosition = m_HipsBefore;
            m_LiftedHips = null;
        }

        private bool IsNearGround()
        {
            const float above = 0.5f;
            int count = Physics.RaycastNonAlloc(transform.position + Vector3.up * above, Vector3.down, s_GroundHits, above + SpringGroundRange,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                if (s_GroundHits[i].normal.y > 0.3f && s_GroundHits[i].collider.GetComponentInParent<CorePlayerManager>() == null) return true;
            }
            return false;
        }

        /// <summary>Puts the boots on the feet as they are this frame.</summary>
        private void PlaceOnFeet()
        {
            foreach (Foot foot in m_Feet)
            {
                if (foot.Joint == null || foot.Boot == null) continue;
                BootFit fit = BootsFor(foot);
                Quaternion turned = foot.Joint.rotation * Quaternion.Inverse(foot.Flat); // from standing flat to now
                Vector3 toes = turned * Vector3.forward;
                Vector3 up = turned * Vector3.up;
                float down = foot.AnkleHeight + SoleBelowFoot + fit.Sole * fit.Scale.z;
                foot.Boot.SetPositionAndRotation(foot.Joint.position + toes * fit.Forward - up * down, Quaternion.LookRotation(up, toes)); // its Z up, its toes at +Y
            }
        }

        private static void MakeTwoSided(Renderer r)
        {
            Material[] materials = r.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                Material m = materials[i];
                if (m == null || !m.HasProperty(CullId)) continue;
                if (!s_TwoSided.TryGetValue(m, out Material copy) || copy == null)
                {
                    copy = new Material(m) { name = m.name + " (two-sided)" };
                    copy.SetFloat(CullId, (float)UnityEngine.Rendering.CullMode.Off);
                    copy.doubleSidedGI = true;
                    s_TwoSided[m] = copy;
                }
                materials[i] = copy;
            }
            r.sharedMaterials = materials;
        }
    }
}
