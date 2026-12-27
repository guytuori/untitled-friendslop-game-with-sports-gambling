using System;
using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Every item in the game. The numbers are sent over the network and saved in the catalog asset, so never
    /// renumber or reuse one - add new items at the end.
    /// </summary>
    public enum ItemId
    {
        None = 0,
        DoubleJumpBoots = 1,
        TripleJumpBoots = 2,
        RocketShoes = 3,        // was Speed Boots
        SuperRocketShoes = 4,   // was Super Speed Boots
        SmallPoints = 5,
        MediumPoints = 6,
        BigPoints = 7,
        OneUp = 8,
        Teleporter = 9,
        Jetpack = 10,
        SpringShoes = 11,
        Glider = 12,
        MagnetBoots = 13,
        BigArms = 14,           // was Stronger Arms
        QuadrupleJumpBoots = 15,
        SlipperyBoots = 16,
        GravityBoots = 17,
        SuperSpringShoes = 18,
        HyperMode = 19,         // 2026-11-30: the last-chance comeback item - item boxes only, late in a round the team is losing (ItemManager.RollHyperMode)
    }

    /// <summary>Single use (works straight away, then it's gone) or lasts a while (a timer counts down).</summary>
    public enum ItemKind
    {
        Instant = 0,
        Timed = 1,
    }

    /// <summary>One item's settings (an entry in <see cref="ItemCatalog"/>, edited in its Inspector).</summary>
    [Serializable]
    public class ItemDefinition
    {
        public ItemId id;
        public string displayName;
        [TextArea(1, 3)] public string description;

        public ItemKind kind;
        [Tooltip("Timed items: how long the effect lasts.")]
        public float durationSeconds;

        [Header("Item boxes")]
        [Tooltip("Chance (percent) of getting this from an item box. 0 = never from a box. The chances don't have to add up to 100 - they're relative.")]
        [Min(0f)] public float boxChance;

        [Header("Between-rounds shop")]
        public bool inShop = true;
        [Min(0)] public int shopCost = 200;
        [Tooltip("1 = basic, 2 = good, 3 = best. Which tiers a player is offered depends on how they placed last round (see ItemCatalog's shop settings).")]
        [Range(1, 3)] public int shopTier = 1;
        [Tooltip("Relative chance of being offered, among the items of the tiers on offer.")]
        [Min(0f)] public float shopWeight = 1f;

        [Header("Look")]
        [Tooltip("The item's picture (HUD slot, reel, shop). ItemCatalogBuilder fills it from the png named after the item (see ItemCatalog.IconFileName) when it's empty. With none, the item is drawn as a coloured tile with its name.")]
        public Texture2D icon;
        public Color color = Color.gray;
        [Tooltip("Worn by the player while the item is on: on the back (Jetpack, Glider) or the feet (boots and rocket shoes) - see PlayerBackGear, which also has the size and position. ItemCatalogBuilder fills it from the model named after the item (see ItemCatalog.WornModelFileName) when it's empty.")]
        public GameObject wornModel;

        [Header("Effect")]
        [Tooltip("Played when the item is used. ItemCatalogBuilder fills it from Assets/Core/Audio/Clips (see ItemCatalog.UseSoundFileName) when it's empty.")]
        public AudioClip useSound;
        [Tooltip("Points items: how many points using it gives.")]
        public int points;

        public bool IsTimed => kind == ItemKind.Timed && durationSeconds > 0f;

        public ItemDefinition Clone() => (ItemDefinition)MemberwiseClone();
    }

    /// <summary>
    /// The items (names, item box odds, durations, shop prices and tiers), the item box model and the box /
    /// shop tuning, all in one asset: Resources/ItemCatalog, made (and topped up with any new items) by
    /// ItemCatalogBuilder when the editor loads. Edit the numbers in its Inspector - the builder never
    /// overwrites them. If the asset is missing, the built-in defaults below are used.
    ///
    /// Item boxes roll by <see cref="ItemDefinition.boxChance"/> (every item can come from a box since
    /// 2026-11-03). The between-rounds shop offers three different items picked by
    /// <see cref="ItemDefinition.shopWeight"/> from the items with inShop on (not the points items or the 1-Up,
    /// since 2026-11-03), all at a flat 100.
    ///
    /// Shop tiers (optional, <see cref="useShopTiers"/> - off since 2026-11-03, when the user set flat shop odds):
    /// when on, a player only sees the tiers their placing allows (<see cref="TiersFor"/>): the bottom third of the
    /// table tiers 1-2, the middle all tiers, the top third tiers 2-3.
    /// </summary>
    public class ItemCatalog : ScriptableObject
    {
        public const string ResourcePath = "ItemCatalog";
        public const string DefaultItemBoxModelPath = "Assets/Maps/present_box.glb"; // a wrapped present since 2026-12-14

        /// <summary>The old placeholder item box (a plain textured cube) - swapped for the present when the catalog is topped up.</summary>
        public const string OldItemBoxModelPath = "Assets/Maps/item_box.glb";

        [Header("Item boxes")]
        [Tooltip("The item box model (Assets/Maps/present_box.glb).")]
        [SerializeField] private GameObject itemBoxModel;
        [Tooltip("Seconds before a taken item box comes back.")]
        [SerializeField, Min(1f)] private float boxRespawnSeconds = 30f; // 60 until 2026-11-24
        [Tooltip("How big the box is drawn (meters along its longest side).")]
        [SerializeField, Min(0.1f)] private float boxSize = 1.4f;

        [Header("Between-rounds shop")]
        [Tooltip("Limit each player's offer to the tiers their placing allows (below). Off: every shop item can be offered, by its shop weight alone.")]
        [SerializeField] private bool useShopTiers;
        [Tooltip("Placing at or below this (0 = last, 1 = first) is 'doing poorly': offered tiers 1 and 2 only.")]
        [SerializeField, Range(0f, 1f)] private float lowStandingMax = 0.34f;
        [Tooltip("Placing at or above this is 'doing well': offered tiers 2 and 3 only.")]
        [SerializeField, Range(0f, 1f)] private float highStandingMin = 0.67f;
        [Tooltip("How many items the shop offers.")]
        [SerializeField, Range(1, 5)] private int shopOfferCount = 3;

        [SerializeField] private List<ItemDefinition> items = new List<ItemDefinition>();

        /// <summary>Bumped when the defaults change in a way an existing asset should pick up (see EditorTopUp).</summary>
        public const int CurrentVersion = 11;

        private const string GliderDescription = "Press Jump in the air to glide for 20 seconds. Use Item while gliding for a boost (uses stamina).";
        private const string GliderDescription20 = "Press Jump in the air to glide for 20 seconds. Use Item while gliding on full stamina for a boost.";
        private const string GliderDescription30 = "Press Jump in the air to glide for 30 seconds. Use Item while gliding on full stamina for a boost.";
        private const string HyperModeDescription = "Quadruple jump, run twice as fast and get double points from pickups for 20 seconds. Only from item boxes near the end of a round the team is losing.";
        private const string HyperModeDescription10 = "Quadruple jump and run twice as fast for 20 seconds. Only from item boxes near the end of a round the team is losing.";
        private const string BigArmsDescription = "Twice the launch off poles, twice the climbing speed and stronger wall jumps for 20 seconds.";
        [SerializeField, HideInInspector] private int version = 1;

        private static ItemCatalog s_Loaded;
        private static bool s_Tried;
        private static List<ItemDefinition> s_Defaults;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            s_Loaded = null;
            s_Tried = false;
        }

        /// <summary>The catalog asset, or null if it hasn't been built (then the defaults are used).</summary>
        public static ItemCatalog Instance
        {
            get
            {
                if (s_Loaded != null || s_Tried) return s_Loaded;
                s_Tried = true;
                s_Loaded = Resources.Load<ItemCatalog>(ResourcePath);
                if (s_Loaded == null) Debug.LogWarning($"[Items] No Resources/{ResourcePath} - using the built-in item defaults. It's made automatically when the editor loads.");
                return s_Loaded;
            }
        }

        public static IReadOnlyList<ItemDefinition> Items
        {
            get
            {
                ItemCatalog catalog = Instance;
                return catalog != null && catalog.items.Count > 0 ? catalog.items : Defaults;
            }
        }

        public static GameObject ItemBoxModel => Instance != null ? Instance.itemBoxModel : null;
        public static float BoxRespawnSeconds => Instance != null ? Instance.boxRespawnSeconds : 30f;
        public static float BoxSize => Instance != null ? Instance.boxSize : 1.4f;
        public static int ShopOfferCount => Instance != null ? Instance.shopOfferCount : 3;

        /// <summary>The item's settings, or null for <see cref="ItemId.None"/> / an unknown id.</summary>
        public static ItemDefinition Get(ItemId id)
        {
            if (id == ItemId.None) return null;
            foreach (ItemDefinition item in Items)
            {
                if (item != null && item.id == id) return item;
            }
            foreach (ItemDefinition item in Defaults)
            {
                if (item.id == id) return item;
            }
            return null;
        }

        public static string NameOf(ItemId id) => Get(id)?.displayName ?? id.ToString();

        /// <summary>
        /// The icon's file name (no extension) for an item - the pngs the user drew (Assets/Core/Scenes/Core for
        /// now; ItemCatalogBuilder finds them anywhere under Assets by name).
        /// </summary>
        public static string IconFileName(ItemId id)
        {
            switch (id)
            {
                case ItemId.DoubleJumpBoots: return "DoubleJumpBoots";
                case ItemId.TripleJumpBoots: return "TripleJumpBoots";
                case ItemId.RocketShoes: return "RocketShoes";
                case ItemId.SuperRocketShoes: return "SuperRocketShoes";
                case ItemId.SmallPoints: return "SmallPoints";
                case ItemId.MediumPoints: return "MediumPoints";
                case ItemId.BigPoints: return "BigPoints";
                case ItemId.OneUp: return "1Up";
                case ItemId.Teleporter: return "Teleporter";
                case ItemId.Jetpack: return "JetPack";
                case ItemId.SpringShoes: return "SpringBoots";
                case ItemId.Glider: return "Glider";
                case ItemId.MagnetBoots: return "MagnetBoots";
                case ItemId.BigArms: return "BigArms";
                case ItemId.QuadrupleJumpBoots: return "QuadrupleJumpBoots";
                case ItemId.SlipperyBoots: return "SlipperyBoots";
                case ItemId.GravityBoots: return "GravityBoots";
                case ItemId.SuperSpringShoes: return "SuperSpringBoots";
                case ItemId.HyperMode: return "HyperMode"; // no picture yet - drawn as a coloured tile with its name until there is one
                default: return null;
            }
        }

        /// <summary>A random item from an item box, by the box chances.</summary>
        public static ItemId RollBox(System.Random rng)
        {
            float total = 0f;
            foreach (ItemDefinition item in Items)
            {
                if (item != null && item.id != ItemId.None && item.boxChance > 0f) total += item.boxChance;
            }
            if (total <= 0f) return ItemId.None;

            double pick = rng.NextDouble() * total;
            foreach (ItemDefinition item in Items)
            {
                if (item == null || item.id == ItemId.None || item.boxChance <= 0f) continue;
                pick -= item.boxChance;
                if (pick < 0) return item.id;
            }
            return ItemId.None;
        }

        /// <summary>
        /// The item the subject of a winning prediction gets (2026-12-14, WagerManager): an item-box roll by the box
        /// chances, but never the points items (no straight farming) or Hyper Mode (item boxes only, late in a losing
        /// round). Slippery and Gravity Boots stay in on purpose.
        /// </summary>
        public static ItemId RollReward(System.Random rng)
        {
            float total = 0f;
            foreach (ItemDefinition item in Items)
            {
                if (IsRewardable(item)) total += item.boxChance;
            }
            if (total <= 0f) return ItemId.None;

            double pick = rng.NextDouble() * total;
            foreach (ItemDefinition item in Items)
            {
                if (!IsRewardable(item)) continue;
                pick -= item.boxChance;
                if (pick < 0) return item.id;
            }
            return ItemId.None;
        }

        /// <summary>
        /// An item box in a Competitive game (2026-12-20): an item-box roll by the box chances, but never the points items (an
        /// item that hands out a game-winning number of points defeats the point of Competitive) or Hyper Mode (it's for a
        /// team behind its target). The same items as a prediction's reward for now; kept separate so Competitive can leave
        /// out more later (the Jetpack is under review).
        /// </summary>
        public static ItemId RollCompetitiveBox(System.Random rng) => RollReward(rng);

        private static bool IsRewardable(ItemDefinition item) =>
            item != null && item.id != ItemId.None && item.boxChance > 0f &&
            item.id != ItemId.SmallPoints && item.id != ItemId.MediumPoints && item.id != ItemId.BigPoints &&
            item.id != ItemId.HyperMode;

        /// <summary>
        /// Which shop tiers a player is offered, from how they placed last round: <paramref name="standing"/>
        /// 1 = first, 0 = last (0.5 when they were the only player).
        /// </summary>
        public static bool[] TiersFor(float standing)
        {
            if (Instance == null || !Instance.useShopTiers) return new[] { false, true, true, true }; // tiers off: everything
            float low = Instance != null ? Instance.lowStandingMax : 0.34f;
            float high = Instance != null ? Instance.highStandingMin : 0.67f;
            var tiers = new bool[4]; // index 1..3
            if (standing <= low) { tiers[1] = true; tiers[2] = true; }
            else if (standing >= high) { tiers[2] = true; tiers[3] = true; }
            else { tiers[1] = true; tiers[2] = true; tiers[3] = true; }
            return tiers;
        }

        /// <summary>
        /// The shop's offer for a player: <see cref="ShopOfferCount"/> different items from the tiers their
        /// placing allows, picked by shop weight.
        /// </summary>
        public static List<ItemDefinition> RollShop(float standing, System.Random rng)
        {
            bool[] tiers = TiersFor(standing);
            var pool = new List<ItemDefinition>();
            foreach (ItemDefinition item in Items)
            {
                if (item == null || item.id == ItemId.None || !item.inShop || item.shopWeight <= 0f) continue;
                if (!tiers[Mathf.Clamp(item.shopTier, 1, 3)]) continue;
                pool.Add(item);
            }

            var offer = new List<ItemDefinition>();
            int count = ShopOfferCount;
            while (offer.Count < count && pool.Count > 0)
            {
                float total = 0f;
                foreach (ItemDefinition item in pool) total += item.shopWeight;
                double pick = rng.NextDouble() * total;
                int chosen = pool.Count - 1;
                for (int i = 0; i < pool.Count; i++)
                {
                    pick -= pool[i].shopWeight;
                    if (pick < 0) { chosen = i; break; }
                }
                offer.Add(pool[chosen]);
                pool.RemoveAt(chosen);
            }
            return offer;
        }

        // =====================================================================================
        // Defaults (also what ItemCatalogBuilder fills a new asset with)
        // =====================================================================================

        public static IReadOnlyList<ItemDefinition> Defaults
        {
            get
            {
                if (s_Defaults == null) s_Defaults = CreateDefaults();
                return s_Defaults;
            }
        }

        private static List<ItemDefinition> CreateDefaults()
        {
            // Tiers: 1 basic, 2 good, 3 best (only used with useShopTiers on). Box chances and shop weights: the
            // user's table of 2026-11-03 (both add up to 100). The points items and the 1-Up aren't in the shop.
            var items = new List<ItemDefinition>
            {
                Timed(ItemId.DoubleJumpBoots, "Double Jump Boots", "Double jump for 20 seconds.", 20f, 0f, 1, new Color(0.20f, 0.55f, 0.95f)),
                Timed(ItemId.TripleJumpBoots, "Triple Jump Boots", "Triple jump for 15 seconds.", 15f, 0f, 3, new Color(0.10f, 0.30f, 0.85f)),
                Timed(ItemId.RocketShoes, "Rocket Shoes", "Run faster for 20 seconds.", 20f, 0f, 1, new Color(0.95f, 0.55f, 0.10f)),
                Timed(ItemId.SuperRocketShoes, "Super Rocket Shoes", "Run a lot faster for 10 seconds.", 10f, 0f, 3, new Color(0.90f, 0.25f, 0.05f)),
                WithPoints(Instant(ItemId.SmallPoints, "Small Points", "Single use: gain 100 points straight away.", 0f, 1, new Color(0.45f, 0.75f, 0.30f)), 100),
                WithPoints(Instant(ItemId.MediumPoints, "Medium Points", "Single use: gain 300 points straight away.", 0f, 2, new Color(0.25f, 0.65f, 0.20f)), 300),
                WithPoints(Instant(ItemId.BigPoints, "Big Points", "Single use: gain 500 points straight away.", 0f, 3, new Color(0.95f, 0.78f, 0.15f)), 500),
                Instant(ItemId.OneUp, "1-Up", "Single use: gain a life if lives are limited; otherwise your next death costs no points.", 0f, 2, new Color(0.15f, 0.70f, 0.35f)),
                Instant(ItemId.Teleporter, "Teleporter", "Single use: teleports you to a random challenge you haven't completed yet, or to the end if you've done them all.", 0f, 2, new Color(0.65f, 0.25f, 0.85f)),
                Timed(ItemId.Jetpack, "Jetpack", "You get a jetpack for 15 seconds.", 15f, 0f, 3, new Color(0.55f, 0.55f, 0.60f)),
                Timed(ItemId.SpringShoes, "Spring Shoes", "You get a high jump for 20 seconds.", 20f, 0f, 1, new Color(0.30f, 0.80f, 0.75f)),
                Timed(ItemId.Glider, "Glider", GliderDescription, 20f, 0f, 2, new Color(0.45f, 0.75f, 0.95f)),
                Timed(ItemId.MagnetBoots, "Magnet Boots", "You ignore slippery floors for 20 seconds.", 20f, 0f, 1, new Color(0.75f, 0.20f, 0.25f)),
                Timed(ItemId.BigArms, "Big Arms", BigArmsDescription, 20f, 0f, 2, new Color(0.85f, 0.45f, 0.35f)),
                Timed(ItemId.QuadrupleJumpBoots, "Quadruple Jump Boots", "Quadruple jump for 10 seconds.", 10f, 0f, 3, new Color(0.05f, 0.15f, 0.60f)),
                Timed(ItemId.SlipperyBoots, "Slippery Boots", "Every floor is slippery for 20 seconds - but challenges and pickups are worth double.", 20f, 0f, 2, new Color(0.60f, 0.85f, 1.00f)),
                Timed(ItemId.GravityBoots, "Gravity Boots", "Triple gravity for 20 seconds - but challenges and pickups are worth double.", 20f, 0f, 2, new Color(0.35f, 0.25f, 0.50f)),
                Timed(ItemId.SuperSpringShoes, "Super Spring Shoes", "An even higher jump for 10 seconds.", 10f, 0f, 3, new Color(0.15f, 0.65f, 0.60f)),
                Timed(ItemId.HyperMode, "Hyper Mode", HyperModeDescription, 20f, 0f, 3, new Color(1.00f, 0.20f, 0.75f)),
            };
            foreach (ItemDefinition item in items) ApplyOdds(item);
            return items;
        }

        /// <summary>
        /// The user's odds (2026-11-03): item box chance, shop weight (0 = not in the shop) and shop price, per item.
        /// Used for the defaults and, once, to update an existing catalog asset (version 6).
        /// </summary>
        public static bool TryGetOdds(ItemId id, out float boxChance, out float shopWeight, out int shopCost)
        {
            shopCost = ShopPrice;
            switch (id)
            {
                case ItemId.SmallPoints: boxChance = 8f; shopWeight = 0f; return true;
                case ItemId.MediumPoints: boxChance = 4f; shopWeight = 0f; return true;
                case ItemId.BigPoints: boxChance = 2f; shopWeight = 0f; return true;
                case ItemId.OneUp: boxChance = 1f; shopWeight = 0f; return true;
                case ItemId.DoubleJumpBoots: boxChance = 12f; shopWeight = 14f; return true;
                case ItemId.TripleJumpBoots: boxChance = 8f; shopWeight = 9f; return true;
                case ItemId.QuadrupleJumpBoots: boxChance = 4f; shopWeight = 5f; return true;
                case ItemId.RocketShoes: boxChance = 10f; shopWeight = 12f; return true;
                case ItemId.SuperRocketShoes: boxChance = 5f; shopWeight = 6f; return true;
                case ItemId.SpringShoes: boxChance = 10f; shopWeight = 12f; return true;
                case ItemId.SuperSpringShoes: boxChance = 5f; shopWeight = 6f; return true;
                case ItemId.Jetpack: boxChance = 3f; shopWeight = 3f; return true;
                case ItemId.Glider: boxChance = 4f; shopWeight = 4f; return true;
                case ItemId.MagnetBoots: boxChance = 3f; shopWeight = 4f; return true;
                case ItemId.BigArms: boxChance = 8f; shopWeight = 9f; return true;
                case ItemId.SlipperyBoots: boxChance = 5f; shopWeight = 6f; return true;
                case ItemId.GravityBoots: boxChance = 5f; shopWeight = 6f; return true;
                case ItemId.Teleporter: boxChance = 3f; shopWeight = 4f; return true;
                // Hyper Mode (2026-11-30): never from the normal box roll, never in the shop - only ItemManager's
                // late-round comeback roll gives it.
                case ItemId.HyperMode: boxChance = 0f; shopWeight = 0f; return true;
                default: boxChance = 0f; shopWeight = 0f; return false;
            }
        }

        /// <summary>Every item in the between-rounds shop costs this (2026-11-03).</summary>
        public const int ShopPrice = 100;

        private static void ApplyOdds(ItemDefinition item)
        {
            if (item == null || !TryGetOdds(item.id, out float box, out float weight, out int cost)) return;
            item.boxChance = box;
            item.shopWeight = weight;
            item.inShop = weight > 0f;
            item.shopCost = cost;
        }

        private static ItemDefinition Timed(ItemId id, string name, string description, float seconds, float boxChance, int tier, Color color) =>
            new ItemDefinition { id = id, displayName = name, description = description, kind = ItemKind.Timed, durationSeconds = seconds, boxChance = boxChance, inShop = true, shopCost = ShopPrice, shopTier = tier, shopWeight = 1f, color = color };

        private static ItemDefinition WithPoints(ItemDefinition item, int points)
        {
            item.points = points;
            return item;
        }

        /// <summary>The model (in Assets/_models, by file name) worn while this item is on (on the back or the feet), or null.</summary>
        public static string WornModelFileName(ItemId id)
        {
            switch (id)
            {
                case ItemId.Jetpack: return "low_poly_jetpack_fixed";
                case ItemId.Glider: return "low_poly_glider";
                case ItemId.RocketShoes:
                case ItemId.SuperRocketShoes:
                case ItemId.HyperMode: return "low_poly_boot_rocket";
                case ItemId.SpringShoes:
                case ItemId.SuperSpringShoes: return "low_poly_spring_shoe";
                case ItemId.DoubleJumpBoots:
                case ItemId.TripleJumpBoots:
                case ItemId.QuadrupleJumpBoots:
                case ItemId.GravityBoots:
                case ItemId.MagnetBoots:
                case ItemId.SlipperyBoots: return "low_poly_boot_fixed";
                default: return null;
            }
        }

        /// <summary>The use sound's file name (no extension) in Assets/Core/Audio/Clips, or null.</summary>
        public static string UseSoundFileName(ItemId id)
        {
            switch (id)
            {
                case ItemId.SmallPoints:
                case ItemId.MediumPoints:
                case ItemId.BigPoints: return "points";
                case ItemId.OneUp: return "item_1up";
                case ItemId.BigArms: return "item_bigarm";
                case ItemId.DoubleJumpBoots: return "item_doublejump";
                case ItemId.TripleJumpBoots: return "item_triplejump";
                case ItemId.QuadrupleJumpBoots: return "item_quadruplejump";
                case ItemId.Glider: return "item_glider";
                case ItemId.GravityBoots: return "item_gravityboot";
                case ItemId.Jetpack: return "item_jetpack";
                case ItemId.MagnetBoots: return "item_magnetboots";
                case ItemId.RocketShoes: return "item_rocketboot";
                case ItemId.SuperRocketShoes: return "item_superrocketboot";
                case ItemId.SlipperyBoots: return "item_slippery";
                case ItemId.SpringShoes: return "item_springboot";
                case ItemId.SuperSpringShoes: return "item_superspringboot";
                case ItemId.Teleporter: return "item_teleporter";
                case ItemId.HyperMode: return "critical"; // played when it lands in the slot (LocalItemSlot), not on use (ItemEffects.Used)
                default: return null;
            }
        }

        private static ItemDefinition Instant(ItemId id, string name, string description, float boxChance, int tier, Color color) =>
            new ItemDefinition { id = id, displayName = name, description = description, kind = ItemKind.Instant, durationSeconds = 0f, boxChance = boxChance, inShop = true, shopCost = ShopPrice, shopTier = tier, shopWeight = 1f, color = color };

#if UNITY_EDITOR
        /// <summary>
        /// Editor only (ItemCatalogBuilder): adds any item the asset doesn't have yet, fills a missing box model
        /// and missing icons (<paramref name="findIcon"/> looks a file name up), and applies the renames of
        /// version 2 (Speed Boots -> Rocket Shoes, Super Speed Boots -> Super Rocket Shoes, Stronger Arms -> Big
        /// Arms, Teleport -> Teleporter) to names still at their old default. True if anything changed.
        /// </summary>
        public bool EditorTopUp(GameObject boxModel, Func<string, Texture2D> findIcon, Func<string, AudioClip> findSound = null, Func<string, GameObject> findModel = null)
        {
            bool changed = false;

            if (version < 11)
            {
                // Version 11 (2026-12-25): Hyper Mode doubles pickup points too - say so.
                ItemDefinition hyper = items.Find(i => i != null && i.id == ItemId.HyperMode);
                if (hyper != null && hyper.description == HyperModeDescription10) hyper.description = HyperModeDescription;
            }

            if (version < 10)
            {
                // Version 10 (2026-11-08): a glide boost costs 30% stamina, not a full bar.
                ItemDefinition glider = items.Find(i => i != null && i.id == ItemId.Glider);
                if (glider != null && glider.description == GliderDescription20) glider.description = GliderDescription;
            }

            if (version < 9)
            {
                // Version 9 (2026-11-08): the Glider lasts 20 s (was 30) - only if it's still at the old default.
                ItemDefinition glider = items.Find(i => i != null && i.id == ItemId.Glider);
                if (glider != null && Mathf.Approximately(glider.durationSeconds, 30f)) glider.durationSeconds = 20f;
                if (glider != null && (glider.description == GliderDescription30 || glider.description == "You can glide after jumping for 30 seconds."))
                    glider.description = GliderDescription;
            }

            if (version < 8)
            {
                // Version 8 (2026-11-08): the Glider works now - say how.
                ItemDefinition glider = items.Find(i => i != null && i.id == ItemId.Glider);
                if (glider != null && glider.description == "You can glide after jumping for 30 seconds.") glider.description = GliderDescription;
            }

            if (version < 7)
            {
                // Version 7 (2026-11-04): Big Arms also climb walls twice as fast and jump off them harder.
                ItemDefinition arms = items.Find(i => i != null && i.id == ItemId.BigArms);
                if (arms != null && arms.description == "More launching power from poles for 30 seconds.") arms.description = BigArmsDescription;
            }

            if (version < 6)
            {
                // Version 6 (2026-11-03): the user's new item box chances, shop weights and a flat shop price of 100;
                // the points items and the 1-Up leave the shop. Applied to every item (the user asked for these exact
                // numbers); edit them in the Inspector afterwards as usual.
                foreach (ItemDefinition item in items) ApplyOdds(item);
                useShopTiers = false;
            }

            if (version < 5)
            {
                // Version 5: the Jetpack lasts 20 s (was 30, and 15 before that) - only if it's still at an old default.
                ItemDefinition jetpack = items.Find(i => i != null && i.id == ItemId.Jetpack);
                if (jetpack != null && (Mathf.Approximately(jetpack.durationSeconds, 30f) || Mathf.Approximately(jetpack.durationSeconds, 15f)))
                    jetpack.durationSeconds = 20f;
                if (jetpack != null && (jetpack.description == "You get a jetpack for 30 seconds." || jetpack.description == "You get a jetpack for 15 seconds."))
                    jetpack.description = "You get a jetpack for 20 seconds.";
            }

            if (version < 4)
            {
                // Version 4: the Jetpack lasts 30 s (was 15) - only if it's still at the old default.
                ItemDefinition jetpack = items.Find(i => i != null && i.id == ItemId.Jetpack);
                if (jetpack != null && Mathf.Approximately(jetpack.durationSeconds, 15f)) jetpack.durationSeconds = 30f;
                if (jetpack != null && jetpack.description == "You get a jetpack for 15 seconds.") jetpack.description = "You get a jetpack for 30 seconds.";
            }

            if (version < 3)
            {
                // Version 3 added the points field: give the points items their default amounts.
                foreach (ItemDefinition def in Defaults)
                {
                    ItemDefinition item = items.Find(i => i != null && i.id == def.id);
                    if (item != null && item.points == 0 && def.points != 0) item.points = def.points;
                }
            }

            if (version < 2)
            {
                Rename(ItemId.RocketShoes, "Speed Boots", "Rocket Shoes");
                Rename(ItemId.SuperRocketShoes, "Super Speed Boots", "Super Rocket Shoes");
                Rename(ItemId.BigArms, "Stronger Arms", "Big Arms");
                Rename(ItemId.Teleporter, "Teleport", "Teleporter");
            }
            if (version != CurrentVersion)
            {
                version = CurrentVersion;
                changed = true;
            }

            void Rename(ItemId id, string oldName, string newName)
            {
                ItemDefinition item = items.Find(i => i != null && i.id == id);
                if (item != null && item.displayName == oldName) item.displayName = newName;
            }

            foreach (ItemDefinition def in Defaults)
            {
                if (items.Exists(i => i != null && i.id == def.id)) continue;
                items.Add(def.Clone());
                changed = true;
            }
            if (boxModel != null && itemBoxModel != boxModel
                && (itemBoxModel == null || UnityEditor.AssetDatabase.GetAssetPath(itemBoxModel) == OldItemBoxModelPath))
            {
                itemBoxModel = boxModel; // empty, or still the old placeholder cube: the present (a model picked by hand stays)
                changed = true;
            }
            if (findIcon != null)
            {
                foreach (ItemDefinition item in items)
                {
                    if (item == null || item.icon != null) continue;
                    string file = IconFileName(item.id);
                    Texture2D icon = string.IsNullOrEmpty(file) ? null : findIcon(file);
                    if (icon == null) continue;
                    item.icon = icon;
                    changed = true;
                }
            }
            if (findSound != null)
            {
                foreach (ItemDefinition item in items)
                {
                    if (item == null || item.useSound != null) continue;
                    string file = UseSoundFileName(item.id);
                    AudioClip clip = string.IsNullOrEmpty(file) ? null : findSound(file);
                    if (clip == null) continue;
                    item.useSound = clip;
                    changed = true;
                }
            }
            if (findModel != null)
            {
                foreach (ItemDefinition item in items)
                {
                    if (item == null || item.wornModel != null) continue;
                    string file = WornModelFileName(item.id);
                    GameObject model = string.IsNullOrEmpty(file) ? null : findModel(file);
                    if (model == null) continue;
                    item.wornModel = model;
                    changed = true;
                }
            }
            return changed;
        }
#endif
    }
}
