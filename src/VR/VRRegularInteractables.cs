using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>What happens to a Regular Interactable beyond being grabbed, carried, dropped and thrown.</summary>
    internal enum RegularKind
    {
        /// <summary>Only physical.</summary>
        Physical,
        /// <summary>Holding it to your mouth performs the game's interaction (soup).</summary>
        Edible,
        /// <summary>Letting go shrinks it away and performs the game's interaction (batteries).</summary>
        Collectible,
        /// <summary>
        /// Grabbing it performs the game's interaction, which takes it away, and leaves a loose copy in the hand
        /// (the plushies jamming the toy machine's wheels).
        /// </summary>
        Taken,
    }

    /// <summary>
    /// "Regular Interactables": objects you handle physically instead of pressing trigger on them. Aim at one from the
    /// distance the game normally allows, or reach for it: it glows, and grip brings it to your hand (hiding that hand).
    /// While held it collides with the world like the hands do. Letting go drops or throws it with real physics.
    /// </summary>
    internal static class VRRegularInteractables
    {
        /// <summary>Unused by the game. The interaction ray ignores it and so does the player's capsule.</summary>
        // Things you can pick up, and open doors, lids and the held seeing tool: the player walks through them. They
        // hit each other and the world, never the game's invisible walls or its enemy-guidance boxes. Enemies walk
        // through them (an enemy is never stopped by something thrown), but they still hit enemies: each enemy has an
        // invisible body only these collide with (VREnemyBodies).
        public const int Layer = 14;
        public const int DoorLayer = Layer;
        public const int EnemyMask = (1 << 21) | (1 << 26); // the game's "Ai" and "Bendy" layers
        private const int InvisibleWallLayer = 18, AiGuideLayer = 19;
        private const int PlayerLayer = 8;

        private const float ReachMetres = 0.12f;
        private const float MouthMetres = 0.22f;
        private const float ThrowBoost = 1.2f;
        private const float MaxThrowMetres = 15f;
        private const float ItemMass = 1.5f;
        private const float ItemDrag = 0.1f;
        private const float ShrinkSeconds = 0.25f;
        private const int VelocitySamples = 6;

        private sealed class Item
        {
            public Interactable Interactable;
            public RegularKind Kind;
            public Transform T;
            public Collider Collider;
            public Rigidbody Body;
            public bool Physical;
            public Vector3 Home;      // where a scenery prop rests until it first moves, so far-off ones cost nothing
            public bool HomeKnown;
            public bool Glowing;
            public bool Collecting; // shrinking away: can no longer be picked up
            public Action OnCollected;
            public float Radius;
            public Vector3 LocalCentre; // the middle of its shape, in its own space: a reel's pivot sits off at its edge
            public float NextBump;
            public Vector3 LastVelocity;   // last frame's, for telling when a thrown prop has just struck something
            public bool HasInteractable; // plain props such as a dropped hat have none
            public bool UseOnTrigger;    // trigger performs the game's interaction while held (a squeak toy squeaks)
            public List<Material> Highlightable;  // the game's own highlight, for props whose shader has it
            public List<GameObject> Outline;      // a yellow outline, for props whose shader has not
            public bool HighlightPrepared;
            public Action Released;     // let go of (dropped or thrown)
            public Action Grabbed;      // taken into a hand
            public bool StillUntilGrabbed; // never knocked or nudged off its spot: it only moves once a hand takes it
            public bool NoMoreGrabs;       // once let go, never taken again (a thrown carnival ball)
            public bool CollectOnGrab;  // ink blobs: held like any collectible, into the inventory when let go
        }

        private sealed class Grip
        {
            public Item Item;
            public Quaternion RotOffset;
            public bool Flying = true; // travelling from where it was to the hand
            public float HeldTime;
            public bool Armed; // has been away from the face since it was picked up
            public readonly Vector3[] Pos = new Vector3[VelocitySamples];
            public readonly float[] Time = new float[VelocitySamples];
            public int Count, Next;
            public Quaternion LastRot, PrevRot;
            public float LastDt;
            public float Lagging;      // seconds it has trailed behind the hand
        }

        private const float LagMetres = 0.2f;   // trailing further than this...
        private const float LagSeconds = 0.25f; // ...for this long brings it back into the hand, if there is room

        /// <summary>Would the prop fit at this pose without sinking into anything solid?</summary>
        private static bool FitsAt(Item it, Vector3 pivot, Quaternion rot) =>
            Blocker(it, pivot, rot, VRHandPhysics.WorldMask | (1 << DoorLayer) | EnemyMask) == null;

        /// <summary>What the prop would sink into if it were put here, on these layers.</summary>
        private static Collider Blocker(Item it, Vector3 pivot, Quaternion rot, int mask)
        {
            var col = it.Collider;
            if (col == null || !col.enabled) return null;
            var inv = Quaternion.Inverse(it.T.rotation);
            var colPos = pivot + rot * (inv * (col.transform.position - it.T.position));
            var colRot = rot * (inv * col.transform.rotation);
            var b = col.bounds;
            var centre = pivot + rot * (inv * (b.center - it.T.position));
            float r = b.extents.magnitude;
            int n = Physics.OverlapBoxNonAlloc(centre, new Vector3(r, r, r), Overlaps, Quaternion.identity, mask, QueryTriggerInteraction.Ignore);
            float allowed = 0.01f * VRRig.WorldScale;
            for (int i = 0; i < n; i++)
            {
                var o = Overlaps[i];
                if (o == null || o == col || o.transform.IsChildOf(it.T)) continue;
                if (Physics.ComputePenetration(col, colPos, colRot, o, o.transform.position, o.transform.rotation, out _, out float depth) && depth > allowed)
                    return o;
            }
            return null;
        }

        /// <summary>A collected item, kept invisible until the game has finished putting it away.</summary>
        private sealed class Vanished
        {
            public Transform T;
            public readonly List<Renderer> Hidden = new List<Renderer>();
            public float Until;
        }

        private sealed class Shrink
        {
            public Item Item;
            public Vector3 Scale;
            public float Elapsed;
            public Transform Player;     // it goes with you (the play space) while it shrinks: walking on does not leave it behind
            public Vector3 LocalPos;
            public Quaternion LocalRot;
        }

        private static Shrink StartShrink(Item it)
        {
            var s = new Shrink { Item = it, Scale = it.T.localScale };
            try
            {
                // The play space your head and hands are in, not the body: standing still, the body stays behind while you
                // move about, and catches up when you walk (which made the item jump). The play space never jumps.
                var player = GameManager.Instance?.Player;
                var follow = VRRig.Origin != null ? VRRig.Origin : player != null ? ((Component)player).transform : null;
                if (follow != null)
                {
                    s.Player = follow;
                    s.LocalPos = s.Player.InverseTransformPoint(it.T.position);
                    s.LocalRot = Quaternion.Inverse(s.Player.rotation) * it.T.rotation;
                }
            }
            catch { s.Player = null; }
            return s;
        }

        private static readonly Dictionary<IntPtr, Item> Items = new Dictionary<IntPtr, Item>();
        private static readonly List<Vector4> PushPoints = new List<Vector4>(24);
        private static readonly Vector3[] LastPalm = new Vector3[2];
        private static readonly bool[] PalmKnown = new bool[2];
        private static readonly List<Shrink> Shrinking = new List<Shrink>();
        private static readonly List<Vanished> Vanishing = new List<Vanished>();
        private const float VanishSeconds = 6f;
        private static readonly Grip[] Held = new Grip[2];
        private static readonly Item[] Glow = new Item[2];
        private static float _nextScan;
        private static bool _layerReady;
        private static Material _filler;
        private static float _lookDistance = 8f, _rayThickness = 0.1f;

        public static bool AllowInteract { get; private set; }

        /// <summary>How far the game lets you interact from.</summary>
        public static float LookDistance => _lookDistance;

        public static bool IsRegular(Interactable i) => i != null && Items.ContainsKey(i.Pointer);

        public static bool IsHolding(Hand hand) => Held[(int)hand] != null;

        /// <summary>The prop this hand holds, as a ball: where it is and how big, for swinging doors with it.</summary>
        public static bool HeldShape(Hand hand, out Vector3 centre, out float radius)
        {
            centre = Vector3.zero; radius = 0f;
            var g = Held[(int)hand];
            try
            {
                if (g == null || g.Flying || !Alive(g.Item) || g.Item.Collider == null) return false;
                centre = g.Item.Collider.bounds.center;
                radius = g.Item.Radius;
                return radius > 0f;
            }
            catch { return false; }
        }

        // ------------------------------------------------------------------ registration

        public static void Consider(Interactable i)
        {
            if (i == null) return;
            if (i.TryCast<CannedSoupEdible>() != null) { Register(i, RegularKind.Edible); return; }
            if (i.TryCast<SqueakToy>() != null) // the Bendy plushies
            {
                Register(i, RegularKind.Physical);
                if (Items.TryGetValue(i.Pointer, out var toy)) toy.UseOnTrigger = true;
                return;
            }
            var holdable = i.TryCast<Holdable>();
            if (holdable != null) { VRItemDock.AddHoldable(holdable); return; }
            string name = ((Component)i).name;
            if (name.Contains("Generator_Battery") && !name.Contains("Invis")) Register(i, RegularKind.Collectible);
            else if (name.Contains("ThickInk")) VRItemDock.AddDelivery("ink", i);
        }

        public static void Register(Interactable i, RegularKind kind, Action onCollected = null)
        {
            try
            {
                if (Items.TryGetValue(i.Pointer, out var existing))
                {
                    if (Alive(existing) && existing.T != null && existing.T.Pointer == ((Component)i).transform.Pointer)
                    {
                        if (onCollected != null) existing.OnCollected = onCollected;
                        return;
                    }
                    Items.Remove(i.Pointer); // a new thing made where a destroyed one was: it is taken on afresh
                }
                EnsureLayer();
                var t = ((Component)i).transform;
                var col = ((Component)i).GetComponentInChildren<Collider>(true);
                var item = new Item { Interactable = i, Kind = kind, T = t, Collider = col, OnCollected = onCollected, HasInteractable = true };
                if (col != null)
                {
                    var s = col.bounds.size;
                    item.Radius = Mathf.Max(s.x, Mathf.Max(s.y, s.z)) * 0.5f;
                }
                SetLayer(t, Layer);
                if (kind == RegularKind.Edible && col != null) col.isTrigger = false; // solid to other cans
                Items[i.Pointer] = item;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Could not register {i?.name}: {e.Message}"); }
        }

        /// <summary>
        /// A plush jamming one of the toy machine's wheels. Grabbing it does what trigger did (the wheel is freed and
        /// it counts) and leaves a copy of it in the hand to carry, drop or throw.
        /// </summary>
        public static void RegisterTaken(Interactable i)
        {
            if (i == null) return;
            Register(i, RegularKind.Taken);
        }

        public static int DebugTakenCount()
        {
            int n = 0;
            foreach (var it in Items.Values) if (it.Kind == RegularKind.Taken) n++;
            return n;
        }

        /// <summary>For tests: grabs a plush with the left hand, as reaching for it would.</summary>
        public static string DebugTake(Interactable i)
        {
            if (i == null || !Items.TryGetValue(i.Pointer, out var it)) return "not registered";
            try { Grab(Hand.Left, it); } catch (Exception e) { return "grab failed " + e.Message; }
            var g = Held[0];
            return g == null ? "nothing in the hand" : $"holding '{g.Item.T.name}' with {g.Item.T.GetComponentsInChildren<MeshRenderer>(true).Length} parts, radius {g.Item.Radius:F2}";
        }

        /// <summary>A loose copy of what the prop draws, standing where it stands, ready to be held.</summary>
        private static Item TakeCopy(Item it)
        {
            Transform root = null;
            try
            {
                var src = it.T;
                root = new GameObject(src.name + " (taken)").transform;
                root.SetPositionAndRotation(src.position, src.rotation);
                if (!CopyDrawnParts(src, root, out var bounds)) { UnityEngine.Object.Destroy(root.gameObject); return null; }
                FitBox(root, bounds);

                // The game takes the original away and counts it.
                Items.Remove(it.Interactable.Pointer);
                Perform(it);
                foreach (var r in src.GetComponentsInChildren<Renderer>(true)) { try { r.enabled = false; } catch { /* gone */ } }
                foreach (var c in src.GetComponentsInChildren<Collider>(true)) { try { c.enabled = false; } catch { /* gone */ } }

                RegisterObject(root, quiet: true);
                if (!Items.TryGetValue(root.Pointer, out var copy)) return null;
                copy.Physical = true; // nothing static-batched about the copy
                copy.Body = root.gameObject.AddComponent<Rigidbody>();
                copy.Body.mass = ItemMass;
                copy.Body.drag = ItemDrag;
                copy.Body.angularDrag = 0.25f;
                copy.Body.maxAngularVelocity = 30f;
                copy.Body.maxDepenetrationVelocity = 0.5f * VRRig.WorldScale;
                return copy;
            }
            catch (Exception e)
            {
                ModLog.Warning($"[VR] Taking {it.T?.name}: {e.Message}");
                try { if (root != null) UnityEngine.Object.Destroy(root.gameObject); } catch { /* gone */ }
                return null;
            }
        }

        /// <summary>
        /// Copies every visible mesh of the prop under root, where it stands. False when it draws nothing that can be
        /// copied. bounds is the world box around what was copied.
        /// </summary>
        private static bool CopyDrawnParts(Transform src, Transform root, out Bounds bounds)
        {
            bool any = false;
            bounds = new Bounds();
            foreach (var r in src.GetComponentsInChildren<Renderer>(true))
            {
                if (!r.enabled || !r.gameObject.activeInHierarchy || r.name.StartsWith("BendyVR_Outline")) continue;
                var mr = r.TryCast<MeshRenderer>();
                var sk = mr == null ? r.TryCast<SkinnedMeshRenderer>() : null;
                Mesh mesh = null;
                if (sk != null) mesh = sk.sharedMesh;
                else if (mr != null) { var f = r.GetComponent<MeshFilter>(); if (f != null) mesh = f.sharedMesh; }
                if (mesh == null) continue;
                var go = new GameObject("BendyVR_TakenPart");
                go.layer = Layer;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var nr = go.AddComponent<MeshRenderer>();
                nr.shadowCastingMode = r.shadowCastingMode;
                nr.receiveShadows = r.receiveShadows;
                if (mr != null && mr.isPartOfStaticBatch)
                {
                    int slice = FindSlice(mr, mesh);
                    if (slice < 0) { UnityEngine.Object.Destroy(go); continue; }
                    var one = new Il2CppReferenceArray<Material>(1);
                    one[0] = r.sharedMaterial;
                    nr.sharedMaterials = one;
                    if (!DrawOnlyPieces(nr, slice, 1, go.transform)) nr.sharedMaterials = SliceMaterials(slice, r.sharedMaterial);
                    go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity); // batch vertices are in world space
                }
                else
                {
                    nr.sharedMaterials = r.sharedMaterials;
                    go.transform.SetPositionAndRotation(r.transform.position, r.transform.rotation);
                    go.transform.localScale = r.transform.lossyScale;
                }
                go.transform.SetParent(root, true);
                var rb = r.bounds;
                if (!any) { bounds = rb; any = true; } else bounds.Encapsulate(rb);
            }
            return any;
        }

        /// <summary>Its shape: the box around what it draws, in its own axes.</summary>
        private static void FitBox(Transform root, Bounds bounds)
        {
            var local = new Bounds(root.InverseTransformPoint(bounds.center), Vector3.zero);
            for (int c = 0; c < 8; c++)
                local.Encapsulate(root.InverseTransformPoint(bounds.center + Vector3.Scale(bounds.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1))));
            var box = root.gameObject.AddComponent<BoxCollider>();
            box.center = local.center;
            box.size = local.size * 0.85f; // the corners of a turned box overshoot the plush
        }

        /// <summary>A pool ball: rolls when your hand hits it, and can be picked up and thrown like anything else.</summary>
        public static void RegisterBall(PoolBall ball)
        {
            try
            {
                var i = ball.m_Interactable;
                if (i == null || Items.ContainsKey(i.Pointer)) return;
                Register(i, RegularKind.Physical);
                if (Items.TryGetValue(i.Pointer, out var item)) MakePhysical(item);

            }
            catch (Exception e) { ModLog.Warning($"[VR] Pool ball: {e.Message}"); }
        }

        /// <summary>A plain prop with no interaction of its own, such as the hat a searcher drops: grab it, carry it, throw it.</summary>
        internal static int IsRegisteredCount(string namePart)
        {
            int n = 0;
            foreach (var it in Items.Values) try { if (it.T != null && it.T.name.Contains(namePart)) n++; } catch { }
            return n;
        }

        internal static string DebugKind(Interactable i) =>
            i != null && Items.TryGetValue(i.Pointer, out var it) ? $"{it.Kind} collect on grab={it.CollectOnGrab}" : "not handled";

        /// <summary>Taken straight into the inventory by a grip, never carried in the hand.</summary>
        public static void CollectOnGrab(Interactable i)
        {
            if (i != null && Items.TryGetValue(i.Pointer, out var it)) it.CollectOnGrab = true;
        }

        /// <summary>No longer handled here (it is about to be set up again).</summary>
        public static void Forget(Transform t)
        {
            if (t == null || !Items.TryGetValue(t.Pointer, out var it)) return;
            for (int h = 0; h < 2; h++) if (Held[h] != null && Held[h].Item == it) { Held[h] = null; VRHands.SetHidden((Hand)h, false); }
            Flying.Remove(it);
            Items.Remove(t.Pointer);
        }

        /// <summary>This prop can no longer be picked up or caught.</summary>
        public static void NoMoreGrabs(Transform t)
        {
            if (t != null && Items.TryGetValue(t.Pointer, out var it)) it.NoMoreGrabs = true;
        }

        /// <summary>This prop stays exactly where it lies until a hand takes it: bumps and knocks leave it be.</summary>
        public static void StillUntilGrabbed(Transform t)
        {
            if (t != null && Items.TryGetValue(t.Pointer, out var it)) it.StillUntilGrabbed = true;
        }

        /// <summary>Something to do each time this prop is taken into a hand.</summary>
        public static void OnGrabbed(Transform t, Action a)
        {
            if (t != null && Items.TryGetValue(t.Pointer, out var it)) it.Grabbed = a;
        }

        /// <summary>Something to do each time this prop leaves the hand.</summary>
        public static void OnReleased(Transform t, Action a)
        {
            if (t != null && Items.TryGetValue(t.Pointer, out var it)) it.Released = a;
        }

        public static void RegisterObject(Transform t, bool quiet = false)
        {
            try
            {
                if (t == null) return;
                if (Items.TryGetValue(t.Pointer, out var known))
                {
                    if (Alive(known)) return;
                    Items.Remove(t.Pointer); // a new thing made where a destroyed one was: taken on afresh
                }
                EnsureLayer();
                var col = t.GetComponentInChildren<Collider>(true);
                var meshCol = col != null ? col.TryCast<MeshCollider>() : null;
                if (meshCol != null && !meshCol.convex)
                {
                    // A level's mesh collider cannot move with physics; without this a paint can fell through the floor.
                    meshCol.convex = true;
                }
                if (col == null && TryLocalBounds(t, out var local))
                {
                    // No collider of its own: a box around everything it draws, in its own axes so a tilted reel
                    // gets a thin disc-shaped box and not one lying across it.
                    var fitted = t.gameObject.AddComponent<BoxCollider>();
                    fitted.center = local.center;
                    fitted.size = local.size;
                    col = fitted;
                }
                if (col == null)
                {
                    // No collider of its own: a box around everything it draws (a toolbox is a base and a lid).
                    bool any = false;
                    var bounds = new Bounds();
                    foreach (var r in t.GetComponentsInChildren<Renderer>(true))
                    {
                        if (!any) { bounds = r.bounds; any = true; }
                        else bounds.Encapsulate(r.bounds);
                    }
                    var box = t.gameObject.AddComponent<BoxCollider>();
                    if (any)
                    {
                        var scale = t.lossyScale;
                        box.center = t.InverseTransformPoint(bounds.center);
                        box.size = new Vector3(bounds.size.x / Mathf.Max(1e-4f, Mathf.Abs(scale.x)),
                                               bounds.size.y / Mathf.Max(1e-4f, Mathf.Abs(scale.y)),
                                               bounds.size.z / Mathf.Max(1e-4f, Mathf.Abs(scale.z)));
                    }
                    col = box;
                }
                var item = new Item { T = t, Kind = RegularKind.Physical, Collider = col, Home = col.bounds.center, HomeKnown = true };
                var cb = col.bounds;
                if (cb.extents.sqrMagnitude > 1e-8f) item.LocalCentre = t.InverseTransformPoint(cb.center);
                var s = col.bounds.size;
                item.Radius = Mathf.Max(s.x, Mathf.Max(s.y, s.z)) * 0.5f;
                // Measured along its own axes: a tilted reel's world box is far bigger than the reel.
                var own = OwnSize(col);
                if (own.sqrMagnitude > 1e-8f) item.Radius = Mathf.Min(item.Radius, Mathf.Max(own.x, Mathf.Max(own.y, own.z)) * 0.5f);
                SetLayer(t, Layer);
                if (IsPlush(t.name)) item.UseOnTrigger = true; // squeezed with trigger while held
                Items[t.Pointer] = item;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Could not register {t?.name}: {e.Message}"); }
        }

        // Small props placed around the levels with no interaction of their own.
        private static readonly string[] BasicProps = { "Prop_Toolbox_Static", "Prop_TinCup_Static", "Prop_PaintCan",
                                                               "Prop_Projector_Reel", "Projector_Reel",
                                                               "Prop_Spoon", "Prop_EmptySoupPot", "Prop_Boris_Doll" };

        // Round 42: books, folded laundry, the plunger by the toilet, bowls, toy trains and bones. Only loose scenery:
        // never one that belongs to a story controller or sits inside something interactive (the archive puzzle books,
        // the bone for Boris, the bowls the soup quest fills). The hanging washing (CH3_ClothLine) is left alone.
        private static readonly string[] SceneryProps = { "Prop_Book_0", "CH3_Book_0", "Prop_FoldedCloth", "CH3_FoldedCloth",
                                                          "Prop_Plunger_Static", "Prop_SoupBowl", "CH3_SoupBowl", "Prop_FullSoupBowl",
                                                          "Prop_ToyTrain", "Prop_Bone", "CH3_Bone", "CH3_PaintCan",
                                                          "Prop_Gear_Basic" };

        // The real-world apartment at the very end: the small things lying about it, and those on the shelf. Plates and
        // the cutlery on them are each their own.
        private static readonly System.Text.RegularExpressions.Regex ApartmentProps = new System.Text.RegularExpressions.Regex(
            @"^(Vase|Coffee Cup|CupNoPlate|Tacky_Clock|JeweleryBox|PlateWithHalfEatenFood|CeramicPlate|Fork|Knife|Spoon|Bendy_Plush_Toy|Model_Vinyl_Record|Ink Bottle|Illusion_of_Living|Gear|Wrench|Hat|Fedora)( \(\d+\))?$");

                // Chapter 3's toy room: its little toy planes, and the Alice, Boris and Bendy plushies about them. The same
        // plushies are used elsewhere too (some as big heaps), so only small ones near a toy plane count.
        private static readonly System.Text.RegularExpressions.Regex ToyPlanes = new System.Text.RegularExpressions.Regex(@"^(CH3_ToyPlane|Prop_ToyPlane)( \(\d+\))?$");
        private static readonly System.Text.RegularExpressions.Regex Plushies = new System.Text.RegularExpressions.Regex(@"^(CH3_Alice_Doll|CH3_Boris_Doll|Prop_BendyDoll_Basic)( \(\d+\))?$");
        private const float ToyRoomUnits = 22f;   // how far from a toy plane a plush still counts as in the room
        private const float SmallToyUnits = 2.5f; // bigger than this is a heap or a giant one
        private const float BigBendyUnits = 4.5f;

        private static int RegisterToyRoom(UnityEngine.SceneManagement.Scene scene)
        {
            var planes = new List<Transform>();
            var plushies = new List<Transform>();
            foreach (var root in scene.GetRootGameObjects())
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                {
                    if (t.parent == null || t.parent.name != "Props") continue; // loose scenery, not a machine's or a story's
                    if (ToyPlanes.IsMatch(t.name)) planes.Add(t);
                    else if (Plushies.IsMatch(t.name)) plushies.Add(t);
                }
            int n = 0;
            bool Small(Transform t)
            {
                var r = t.GetComponentInChildren<Renderer>(true);
                if (r == null) return false;
                var b = r.bounds.size;
                // The room's Bendy plushies are made larger than the others (up to 4.4 across).
                return Mathf.Max(b.x, Mathf.Max(b.y, b.z)) <= (t.name.StartsWith("Prop_BendyDoll") ? BigBendyUnits : SmallToyUnits);
            }
            void Take(Transform t)
            {
                if (InsideItem(t) || Items.ContainsKey(t.Pointer) || t.GetComponentInChildren<Interactable>(true) != null) return;
                RegisterObject(t, quiet: true);
                n++;
            }
            foreach (var p in planes) if (Small(p)) Take(p);
            foreach (var d in plushies)
            {
                if (!Small(d)) continue;
                foreach (var p in planes)
                    if ((p.position - d.position).sqrMagnitude < ToyRoomUnits * ToyRoomUnits) { Take(d); break; }
            }
            if (n > 0) ModLog.Msg($"[VR] Toy room: {n} plushies and toy planes can be picked up.");
            return n;
        }

                private static bool IsLooseScenery(Transform t)
        {
            for (var u = t; u != null; u = u.parent)
            {
                if (u.name == "Section_Controllers" || u.name == "Section_Controller") return false;
                if (u.GetComponent<Interactable>() != null) return false;
            }
            return true;
        }

        // The ink bottles; in chapter 1 one of them is a collectible, so only from chapter 3 on.
        private static readonly string[] LaterProps = { "Prop_Inkwell_Basic", "Inkwell_Basic" };

        private static int ChapterOf(string scene)
        {
            var m = System.Text.RegularExpressions.Regex.Match(scene ?? "", @"CH(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? int.Parse(m.Groups[1].Value) : 0;
        }

        public static bool IsRegistered(Transform t) => t != null && Items.ContainsKey(t.Pointer);

        /// <summary>For tests: what a game interaction is registered as here.</summary>
        public static string DebugKindOf(Interactable i) => i != null && Items.TryGetValue(i.Pointer, out var it) ? it.Kind.ToString() : "-";

        /// <summary>For tests: would a held prop be stopped moving this way, by the old sphere check and by its own shape.</summary>
        public static string DebugPath(Transform t, Vector3 delta)
        {
            if (t == null || !Items.TryGetValue(t.Pointer, out var it)) return "not registered";
            MakePhysical(it);
            it.Body.isKinematic = true;
            float distance = delta.magnitude;
            float radius = Mathf.Max(0.02f, it.Radius * 0.6f);
            bool sphere = Physics.SphereCast(Centre(it), radius, delta / distance, out var sh, distance + radius * 0.25f,
                VRHandPhysics.WorldMask | (1 << DoorLayer) | EnemyMask, QueryTriggerInteraction.Ignore);
            bool clear = PathIsClear(it, delta, out var hit);
            return $"sphere blocked={sphere}{(sphere ? " by " + sh.collider.name : "")}, own shape blocked={!clear}{(!clear && hit.collider != null ? " by " + hit.collider.name : "")}";
        }

        /// <summary>For tests: where a static-batched prop is drawn before and after it is given a movable copy.</summary>
        public static string DebugVisual(Transform t)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var r in t.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.name.StartsWith("BendyVR_")) continue;
                Transform rootT = null;
                try { rootT = r.staticBatchRootTransform; } catch { /* not exposed */ }
                var f = r.GetComponent<MeshFilter>();
                int start = f != null && f.sharedMesh != null ? FindSlice(r, f.sharedMesh) : -1;
                string slice = "-";
                if (start >= 0 && SliceBounds(f.sharedMesh, start, out var sub)) slice = $"{sub.center:F2}";
                sb.Append($"[{r.name} static={r.isPartOfStaticBatch} drawn at {r.bounds.center:F2} slice {start} at {slice} batch root {(rootT != null ? rootT.name + " " + rootT.position.ToString("F2") + " " + rootT.eulerAngles.ToString("F0") : "none")}] ");
            }
            return sb.ToString();
        }

        /// <summary>For tests: the pivot, the drawn copy's middle and the collision shape's middle, right now.</summary>
        public static string DebugWhere(Transform t)
        {
            if (t == null || !Items.TryGetValue(t.Pointer, out var it)) return "not registered";
            string drawn = "-";
            foreach (var r in t.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.name != "BendyVR_MovableVisual") continue;
                var f = r.GetComponent<MeshFilter>();
                if (f != null && f.sharedMesh != null && SliceBounds(f.sharedMesh, r.sharedMaterials.Length - 1, out var sub))
                    drawn = $"{r.transform.TransformPoint(sub.center):F2} (copy local pos {r.transform.localPosition:F2} scale {r.transform.localScale:F2} parent {(r.transform.parent != null ? r.transform.parent.name : "none")})";
            }
            return $"pivot {t.position:F2} scale {t.lossyScale:F2} parent {(t.parent != null ? t.parent.name : "none")} | drawn {drawn} | shape {(it.Collider != null ? it.Collider.bounds.center.ToString("F2") : "-")} on {(it.Collider != null ? it.Collider.name : "-")} body at {(it.Body != null ? it.Body.position.ToString("F2") : "-")}";
        }

        /// <summary>For tests: takes hold of a game interactable (a plush) with the left hand.</summary>
        public static bool DebugGrab(Interactable i)
        {
            if (i == null || !Items.TryGetValue(i.Pointer, out var it)) return false;
            try { Grab(Hand.Left, it); } catch { /* haptics without a headset */ }
            return Held[0] != null && Held[0].Item == it;
        }

        /// <summary>For tests: is what is held drawn, and where.</summary>
        public static string DebugHeldLook()
        {
            var g = Held[0];
            if (g == null) return "not held";
            var it = g.Item;
            var sb = new System.Text.StringBuilder();
            foreach (var r in it.T.GetComponentsInChildren<Renderer>(true))
                sb.Append($"[{r.name} on={r.enabled} active={r.gameObject.activeInHierarchy} visible={r.isVisible}] ");
            return $"{sb}scale {it.T.lossyScale:F2} at {it.T.position:F1} palm {Vector3.Distance(Centre(it), VRHandPhysics.Palm(Hand.Left)):F2} parent {(it.T.parent != null ? it.T.parent.name : "none")} active={it.T.gameObject.activeInHierarchy}";
        }

        /// <summary>For tests: takes hold of a prop with the left hand.</summary>
        public static bool DebugGrab(Transform t)
        {
            if (t == null || !Items.TryGetValue(t.Pointer, out var it)) return false;
            try { Grab(Hand.Left, it); } catch { /* haptics without a headset */ }
            return Held[0] != null && Held[0].Item == it;
        }

        /// <summary>For tests: one frame of carrying, and where the prop and what is drawn of it sit against the palm.</summary>
        public static string DebugFollow()
        {
            var g = Held[0];
            if (g == null) return "not held";
            Follow(Hand.Left, g);
            var it = g.Item;
            var palm = VRHandPhysics.Palm(Hand.Left);
            Bounds seen = default; bool any = false;
            foreach (var r in it.T.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (!r.enabled || !r.gameObject.activeInHierarchy || r.name.StartsWith("BendyVR_Outline")) continue;
                var rb = r.bounds;
                var f = r.GetComponent<MeshFilter>();
                if (r.name == "BendyVR_MovableVisual" && f != null && f.sharedMesh != null)
                {
                    // Only the last slice of the combined mesh is drawn.
                    if (!SliceBounds(f.sharedMesh, r.sharedMaterials.Length - 1, out var sub)) continue;
                    rb = new Bounds(r.transform.TransformPoint(sub.center), Vector3.zero);
                    for (int i = 0; i < 8; i++)
                        rb.Encapsulate(r.transform.TransformPoint(sub.center + Vector3.Scale(sub.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))));
                }
                if (!any) { seen = rb; any = true; } else seen.Encapsulate(rb);
            }
            var shape = it.Collider != null ? it.Collider.bounds.center : it.T.position;
            var parts = new System.Text.StringBuilder();
            foreach (var r in it.T.GetComponentsInChildren<MeshRenderer>(true))
                if (r.enabled && r.gameObject.activeInHierarchy) parts.Append($"[{r.name} static={r.isPartOfStaticBatch} at {r.bounds.center:F1}] ");
            var handT = VRHands.GetHandTransform(Hand.Left);
            var rot = handT.rotation * g.RotOffset;
            var target = palm - rot * Vector3.Scale(it.LocalCentre, it.T.lossyScale);
            string blocker = "nothing";
            var b0 = it.Collider != null ? it.Collider.bounds : new Bounds(target, Vector3.one);
            var inv = Quaternion.Inverse(it.T.rotation);
            var cpos = target + rot * (inv * (it.Collider.transform.position - it.T.position));
            var crot = rot * (inv * it.Collider.transform.rotation);
            float rr = b0.extents.magnitude;
            int n = Physics.OverlapBoxNonAlloc(target + rot * (inv * (b0.center - it.T.position)), new Vector3(rr, rr, rr), Overlaps, Quaternion.identity, VRHandPhysics.WorldMask | (1 << DoorLayer) | EnemyMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var o = Overlaps[i];
                if (o == null || o == it.Collider || o.transform.IsChildOf(it.T)) continue;
                if (Physics.ComputePenetration(it.Collider, cpos, crot, o, o.transform.position, o.transform.rotation, out _, out float dp) && dp > 0.01f * VRRig.WorldScale) { blocker = o.name + " by " + dp.ToString("F2"); break; }
            }
            return $"in the hand's spot: {blocker} | flying={g.Flying} middle-to-palm {Vector3.Distance(Centre(it), palm):F2} drawn-to-shape {(any ? Vector3.Distance(seen.center, shape).ToString("F2") : "nothing drawn")} drawn size {(any ? seen.size.ToString("F2") : "-")} shape size {(it.Collider != null ? it.Collider.bounds.size.ToString("F2") : "-")}";
        }

        public static void DebugRelease()
        {
            var g = Held[0];
            if (g == null) return;
            try { Release(Hand.Left, g); } catch { /* haptics without a headset */ }
            Held[0] = null;
        }

        /// <summary>For tests: makes a prop physical as a touch would, and says how far that moved it.</summary>
        public static string DebugMakePhysical(Transform t)
        {
            if (t == null || !Items.TryGetValue(t.Pointer, out var it)) return "not registered";
            var before = it.T.position;
            MakePhysical(it);
            it.Body.isKinematic = false;
            it.Body.useGravity = true;
            return $"eased out by {Vector3.Distance(before, it.T.position):F2}";
        }

        private static Item _testThrown, _testTarget, _lastKnocked;

        /// <summary>For tests: throws one loose prop at another still asleep nearby.</summary>
        public static string DebugThrowAtNeighbour()
        {
            float ws = VRRig.WorldScale;
            foreach (var a in Items.Values)
            {
                if (a.Kind != RegularKind.Physical || a.Physical || a.HasInteractable || !Alive(a) || !a.T.gameObject.activeInHierarchy || a.Collider == null) continue;
                foreach (var b in Items.Values)
                {
                    if (b == a || b.Kind != RegularKind.Physical || b.Physical || !Alive(b) || !b.T.gameObject.activeInHierarchy || b.Collider == null) continue;
                    if ((a.T.position - b.T.position).sqrMagnitude > 4f * ws * ws) continue;
                    if (a.T.IsChildOf(b.T) || b.T.IsChildOf(a.T)) continue;
                    _testThrown = a; _testTarget = b;
                    var target = b.Collider.bounds.center;
                    var start = target + Vector3.up * (b.Radius + a.Radius + 0.25f * ws);
                    MakePhysical(a);
                    a.T.position = start;
                    a.Body.position = start;
                    a.Body.isKinematic = false;
                    a.Body.velocity = (target - start).normalized * (3f * ws);
                    return $"threw {a.T.name} down onto {b.T.name}";
                }
            }
            return "no pair of sleeping props";
        }

        public static string DebugKnockStep()
        {
            KnockWithThrown();
            if (_testThrown == null || _testThrown.Body == null) return "-";
            var v = _testThrown.Body.velocity;
            string sweep = "";
            if (v.sqrMagnitude > 1e-4f && _testThrown.Body.SweepTest(v.normalized, out var hit, v.magnitude * Time.deltaTime + 0.03f * VRRig.WorldScale, QueryTriggerInteraction.Ignore))
                sweep = $" sweep hits {hit.collider.name} layer {hit.collider.gameObject.layer}";
            return $"speed {v.magnitude:F2} kinematic={_testThrown.Body.isKinematic} dt {Time.deltaTime:F3}{sweep}";
        }

        public static string DebugThrowResult() =>
            _testTarget == null ? "-" : $"knocked: {(_lastKnocked != null ? _lastKnocked.T.name + " now moving " + (_lastKnocked.Body != null && !_lastKnocked.Body.isKinematic) : "nothing")}; {_testTarget.T.name} awake={_testTarget.Physical && _testTarget.Body != null && !_testTarget.Body.isKinematic} speed {(_testTarget.Body != null ? _testTarget.Body.velocity.magnitude : 0f):F2}; thrown one speed {(_testThrown.Body != null ? _testThrown.Body.velocity.magnitude : 0f):F2}";

        public static float DebugSpeed(Transform t) =>
            t != null && Items.TryGetValue(t.Pointer, out var it) && it.Body != null ? it.Body.velocity.magnitude : -1f;

        /// <summary>Where the last collected item was let go.</summary>
        public static Vector3 LastCollectedAt { get; private set; }

        /// <summary>For tests: lets go of a collectible right where it is, as a hand would.</summary>
        public static bool DebugCollect(Interactable i)
        {
            if (i == null || !Items.TryGetValue(i.Pointer, out var it)) return false;
            MakePhysical(it);
            it.Collecting = true;
            it.Body.isKinematic = true;
            Shrinking.Add(new Shrink { Item = it, Scale = it.T.localScale, Elapsed = ShrinkSeconds });
            UpdateShrinking(); // finishes at once, as it would after the shrink
            return true;
        }

        // The level's props are drawn from one combined mesh; their own meshes are still loaded under their names.
        private static Dictionary<string, Mesh> _meshByName;

        private static Mesh OriginalMesh(MeshRenderer r)
        {
            if (!r.isPartOfStaticBatch)
            {
                var f = r.GetComponent<MeshFilter>();
                return f != null ? f.sharedMesh : null;
            }
            if (_meshByName == null)
            {
                _meshByName = new Dictionary<string, Mesh>();
                foreach (var m in Resources.FindObjectsOfTypeAll<Mesh>())
                    if (m != null && !m.name.StartsWith("Combined Mesh") && !_meshByName.ContainsKey(m.name)) _meshByName[m.name] = m;
            }
            if (!_meshByName.TryGetValue(r.name, out var mesh)) return null;
            if (mesh == null) { _meshByName = null; return OriginalMesh(r); } // its level was unloaded: look again
            return mesh;
        }

        /// <summary>
        /// The prop's own mesh, in its renderer's space, when it really is what the level's combined mesh draws there:
        /// the same size and in the same place.
        /// </summary>
        private static Mesh OwnMesh(MeshRenderer r)
        {
            try
            {
                var mesh = OriginalMesh(r);
                if (mesh == null || !r.isPartOfStaticBatch) return mesh;
                var b = mesh.bounds;
                var m = r.transform.localToWorldMatrix;
                var world = new Bounds(m.MultiplyPoint3x4(b.center), Vector3.zero);
                for (int i = 0; i < 8; i++)
                    world.Encapsulate(m.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))));
                var drawn = r.bounds;
                float tolerance = Mathf.Max(0.05f, drawn.extents.magnitude * 0.15f);
                if (Vector3.Distance(world.center, drawn.center) > tolerance || Vector3.Distance(world.size, drawn.size) > tolerance * 2f) return null;
                return mesh;
            }
            catch { return null; }
        }

        /// <summary>For tests: whether moved props are drawn with their own mesh, and how their baked lighting comes across.</summary>
        public static string DebugOwnMesh(Transform t)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var r in t.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.name.StartsWith("BendyVR_")) continue;
                var own = OwnMesh(r);
                sb.Append($"[{r.name} batched={r.isPartOfStaticBatch} own mesh={(own != null ? own.name : "none")} lightmap {r.lightmapIndex} {r.lightmapScaleOffset}] ");
                var f = r.GetComponent<MeshFilter>();
                var combined = f != null ? f.sharedMesh : null;
                sb.Append($"combined {(combined != null ? combined.name + " pieces " + combined.subMeshCount : "-")}; ");
            }
            return sb.ToString();
        }

        private static Vector3 OwnSize(Collider col)
        {
            Vector3 size;
            var box = col.TryCast<BoxCollider>();
            var mc = box == null ? col.TryCast<MeshCollider>() : null;
            if (box != null) size = box.size;
            else if (mc != null && mc.sharedMesh != null) size = mc.sharedMesh.bounds.size;
            else return Vector3.zero;
            var sc = col.transform.lossyScale;
            return new Vector3(size.x * Mathf.Abs(sc.x), size.y * Mathf.Abs(sc.y), size.z * Mathf.Abs(sc.z));
        }

        /// <summary>The prop's shape in its own space, from the meshes it draws.</summary>
        private static bool TryLocalBounds(Transform t, out Bounds local)
        {
            local = new Bounds();
            bool any = false;
            foreach (var r in t.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.name.StartsWith("BendyVR_")) continue;
                var mesh = OriginalMesh(r);
                if (mesh == null) return false;
                var b = mesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var corner = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    var p = t.InverseTransformPoint(r.transform.TransformPoint(corner));
                    if (!any) { local = new Bounds(p, Vector3.zero); any = true; }
                    else local.Encapsulate(p);
                }
            }
            return any && local.size.sqrMagnitude > 1e-8f;
        }

        private static Vector3 Centre(Item it) => it.T.TransformPoint(it.LocalCentre);

        /// <summary>For tests: the size used for reaching and collision checks, and what the prop collides with.</summary>
        public static string Shape(Transform t)
        {
            if (t == null || !Items.TryGetValue(t.Pointer, out var it)) return "not registered";
            var c = it.Collider;
            string what = c == null ? "none" : c.GetIl2CppType().Name + " on " + c.name + " bounds " + c.bounds.size.ToString("F2");
            var box = c != null ? c.TryCast<BoxCollider>() : null;
            if (box != null) what += $" box centre {box.center:F2} size {box.size:F2}";
            var mc = c != null ? c.TryCast<MeshCollider>() : null;
            if (mc != null) what += $" mesh {(mc.sharedMesh != null ? mc.sharedMesh.name + " " + mc.sharedMesh.bounds.size.ToString("F2") : "none")} convex={mc.convex}";
            return $"radius {it.Radius:F2} rotation {t.eulerAngles:F0} collider {what}";
        }

        /// <summary>For tests: how far a prop's middle sits from its pivot.</summary>
        public static float CentreOffset(Transform t) =>
            t != null && Items.TryGetValue(t.Pointer, out var it) ? Vector3.Distance(Centre(it), t.position) : -1f;

        private static bool InsideItem(Transform t)
        {
            for (var p = t.parent; p != null; p = p.parent) if (Items.ContainsKey(p.Pointer)) return true;
            return false;
        }

        /// <summary>Once per level load: the little toolboxes and tin cups become basic grabbables.</summary>
        public static void RegisterSceneProps(UnityEngine.SceneManagement.Scene scene)
        {
            int count = 0;
            _meshByName = null; // a new level brings its own meshes
            bool later = ChapterOf(scene.name) >= 3;
            var scenery = new List<Transform>();
            try
            {
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    {
                        string name = t.name;
                        foreach (var prefix in BasicProps)
                        {
                            if (!name.StartsWith(prefix)) continue;
                            if (InsideItem(t)) break; // a part of a prop already registered
                            if (t.GetComponent<Interactable>() == null && !Items.ContainsKey(t.Pointer)) { RegisterObject(t, quiet: true); count++; }
                            break;
                        }
                        foreach (var prefix in SceneryProps)
                        {
                            if (!name.StartsWith(prefix)) continue;
                            // The big train with its carriages attached is part of the scenery; its single engines and
                            // wagons are not.
                            if (System.Text.RegularExpressions.Regex.IsMatch(name, @"^Prop_ToyTrain(\s*\(\d+\))?$")) break;
                            if (InsideItem(t) || Items.ContainsKey(t.Pointer) || !IsLooseScenery(t)) break;
                            if (t.GetComponentInChildren<Renderer>(true) == null) break;
                            scenery.Add(t);
                            break;
                        }
                        // Loose gears lying in a level's props, not the ones built into machines or the story's.
                        if (name.StartsWith("Collectible_Gear") && t.parent != null && t.parent.name == "Props"
                            && !InsideItem(t) && !Items.ContainsKey(t.Pointer) && IsLooseScenery(t) && t.GetComponentInChildren<Renderer>(true) != null)
                            scenery.Add(t);
                        if (scene.name == "Apartment" && ApartmentProps.IsMatch(name) && !InsideItem(t) && !Items.ContainsKey(t.Pointer)
                            && t.GetComponentInChildren<Renderer>(true) != null) { RegisterObject(t, quiet: true); count++; }
                        if (later)
                            foreach (var prefix in LaterProps)
                            {
                                if (!name.StartsWith(prefix)) continue;
                                if (InsideItem(t)) break;
                                if (t.GetComponentInChildren<Interactable>(true) == null && !Items.ContainsKey(t.Pointer)) { RegisterObject(t, quiet: true); count++; }
                                break;
                            }
                    }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Scene props: {e.Message}"); }
            if (ChapterOf(scene.name) == 3)
                try { count += RegisterToyRoom(scene); } catch (Exception e) { ModLog.Warning($"[VR] Toy room: {e.Message}"); }
            try
            {
                var bearing = Bearing(scene, scenery);
                foreach (var t in scenery)
                {
                    if (bearing.Contains(t.Pointer) || Items.ContainsKey(t.Pointer) || InsideItem(t)) continue;
                    RegisterObject(t, quiet: true); count++;
                }
                if (bearing.Count > 0)
                {
                    var names = new List<string>();
                    foreach (var t in scenery) if (bearing.Contains(t.Pointer)) names.Add(t.parent != null ? t.parent.parent?.name + "/" + t.name : t.name);
                    ModLog.Msg($"[VR] Left in place, something stands on them: {string.Join(", ", names)}.");
                }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Scenery props: {e.Message}"); }
            if (count > 0) ModLog.Msg($"[VR] {count} small props can be picked up in {scene.name}.");
        }

        /// <summary>
        /// Loose props with something else standing on them, such as the bowl under the Bendy doll by the toy machine:
        /// they are part of a display, and lifting one would leave what is on it hanging in the air. Another grabbable
        /// prop on top (a book on a book) does not count.
        /// </summary>
        private static HashSet<IntPtr> Bearing(UnityEngine.SceneManagement.Scene scene, List<Transform> props)
        {
            var result = new HashSet<IntPtr>();
            if (props.Count == 0) return result;
            var boxes = new Bounds[props.Count];
            var mine = new HashSet<IntPtr>();
            for (int i = 0; i < props.Count; i++)
            {
                mine.Add(props[i].Pointer);
                bool any = false;
                foreach (var r in props[i].GetComponentsInChildren<Renderer>(true))
                {
                    if (!any) { boxes[i] = r.bounds; any = true; } else boxes[i].Encapsulate(r.bounds);
                }
            }
            foreach (var root in scene.GetRootGameObjects())
                foreach (var r in root.GetComponentsInChildren<Renderer>(false))
                {
                    if (!r.enabled || (r.TryCast<MeshRenderer>() == null && r.TryCast<SkinnedMeshRenderer>() == null)) continue;
                    var rb = r.bounds;
                    for (int i = 0; i < props.Count; i++)
                    {
                        var b = boxes[i];
                        // Resting on it or sitting down in it, and standing up out of it.
                        if (rb.min.y < b.min.y + b.size.y * 0.1f || rb.min.y > b.max.y + 0.15f || rb.max.y < b.max.y + 0.1f) continue;
                        float dx = rb.center.x - b.center.x, dz = rb.center.z - b.center.z;
                        float reach = Mathf.Max(b.extents.x, b.extents.z);
                        if (dx * dx + dz * dz > reach * reach || result.Contains(props[i].Pointer)) continue;
                        if (rb.size.x > b.size.x * 4f && rb.size.z > b.size.z * 4f) continue; // a shelf or a floor above, not something on it
                        bool loose = false;
                        for (var u = r.transform; u != null; u = u.parent)
                            if (mine.Contains(u.Pointer) || Items.ContainsKey(u.Pointer)) { loose = true; break; }
                        if (!loose) result.Add(props[i].Pointer);
                    }
                }
            return result;
        }

        /// <summary>Switches a collider's layer so the player, the hands and the view all pass through it.</summary>
        public static int PassThroughLayer { get { EnsureLayer(); return DoorLayer; } }

        /// <summary>
        /// For tests: whether a moving body on layer a would hit something on layer b, found by trying it (a body swept at
        /// a sphere far below the level). Reading the collision table back did not give the truth in this game.
        /// </summary>
        internal static bool Collides(int a, int b)
        {
            EnsureLayer();
            var at = new Vector3(5000f, -9000f, 5000f);
            var mover = new GameObject("BendyVR_ProbeA") { layer = a };
            var target = new GameObject("BendyVR_ProbeB") { layer = b };
            try
            {
                mover.transform.position = at;
                target.transform.position = at + Vector3.forward * 3f;
                mover.AddComponent<SphereCollider>().radius = 0.5f;
                target.AddComponent<SphereCollider>().radius = 0.5f;
                var body = mover.AddComponent<Rigidbody>();
                body.isKinematic = true;
                Physics.SyncTransforms();
                return body.SweepTest(Vector3.forward, out var hit, 5f, QueryTriggerInteraction.Ignore) && hit.collider != null && hit.collider.gameObject == target;
            }
            finally { UnityEngine.Object.DestroyImmediate(mover); UnityEngine.Object.DestroyImmediate(target); Physics.SyncTransforms(); }
        }

        /// <summary>For tests: what things you can pick up hit, by layer.</summary>
        internal static string DebugApart()
        {
            EnsureLayer();
            string Hits(int l) => Collides(Layer, l) ? "yes" : "no";
            int onLayer = 0;
            foreach (var kv in Items) try { if (kv.Value.T != null && kv.Value.T.gameObject.layer == Layer) onLayer++; } catch { }
            return $"{Items.Count} registered, {onLayer} on layer {Layer}; hit the world={Hits(0)}, each other={Hits(Layer)}, player={Hits(PlayerLayer)}, invisible walls={Hits(InvisibleWallLayer)}, enemy guides={Hits(AiGuideLayer)}, enemies' own bodies={Hits(21)}/{Hits(26)}, enemies' stand-in bodies={Hits(VREnemyBodies.BodyLayer)}";
        }

        internal static void EnsureLayerReady() => EnsureLayer();

        /// <summary>For tests: the things you can pick up within this distance of a point, with their size.</summary>
        internal static string DebugNear(Vector3 at, float distance)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var kv in Items)
            {
                try
                {
                    var it = kv.Value;
                    if (it.T == null) continue;
                    var c = it.Collider != null ? it.Collider.bounds.center : it.T.position;
                    if ((c - at).magnitude > distance) continue;
                    var size = it.Collider != null ? it.Collider.bounds.size / VRRig.WorldScale : Vector3.zero;
                    sb.Append($" [{it.T.name} ({it.Kind}) under {(it.T.parent != null ? it.T.parent.name : "-")}, {(c - at).magnitude / VRRig.WorldScale:F2} m away, size {size.x:F2}x{size.y:F2}x{size.z:F2} m]");
                }
                catch { }
            }
            return sb.Length == 0 ? " nothing" : sb.ToString();
        }

        private static void EnsureLayer()
        {
            if (_layerReady) return;
            _layerReady = true;
            Physics.IgnoreLayerCollision(Layer, PlayerLayer, true);
            Physics.IgnoreLayerCollision(Layer, Layer, false);           // they hit each other
            Physics.IgnoreLayerCollision(Layer, InvisibleWallLayer, true);
            Physics.IgnoreLayerCollision(Layer, AiGuideLayer, true);
            Physics.IgnoreLayerCollision(Layer, 21, true);               // enemies walk through them...
            Physics.IgnoreLayerCollision(Layer, 26, true);
            VREnemyBodies.SetUpLayer(Layer);                             // ...but they hit the enemies' stand-in bodies
        }

        /// <summary>Keeps the player's interaction ray off these objects, and learns how far that ray reaches.</summary>
        public static void ExcludeFromRay(PlayerController player)
        {
            try
            {
                var c = player.m_Interaction;
                if (c == null) return;
                var mask = c.m_IgnoreLayers;
                mask.value |= (1 << Layer) | (1 << DoorLayer);
                c.m_IgnoreLayers = mask;
                if (c.m_LookDistance > 0.1f) _lookDistance = c.m_LookDistance;
                _rayThickness = Mathf.Max(0.02f, c.m_SphereCastThickness);
                ModLog.Msg($"[VR] Interaction reach {_lookDistance:F1} units.");
            }
            catch (Exception e) { ModLog.Warning($"[VR] Interaction mask: {e.Message}"); }
        }

        private static void SetLayer(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++) SetLayer(t.GetChild(i), layer);
        }

        public static void OnSceneUnloaded()
        {
            for (int h = 0; h < 2; h++)
                if (Held[h] != null && !Alive(Held[h].Item)) { Held[h] = null; VRHands.SetHidden((Hand)h, false); }
            var dead = new List<IntPtr>();
            foreach (var kv in Items) if (!Alive(kv.Value)) dead.Add(kv.Key);
            foreach (var k in dead) Items.Remove(k);
            for (int h = 0; h < 2; h++) if (Glow[h] != null && !Alive(Glow[h])) Glow[h] = null;
            Shrinking.RemoveAll(s => !Alive(s.Item));
        }

        private static bool Alive(Item it)
        {
            try { return it != null && it.T != null && (!it.HasInteractable || it.Interactable != null); } catch { return false; }
        }

        // ------------------------------------------------------------------ per frame

        public static void Update()
        {
            UpdateShrinking();
            UpdateSquish();
            if (Items.Count == 0 || VRRig.Mode != RigMode.Game) return;
            bool input = !VRUI.LaserActive;

            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var state = VRInput.Get(hand);
                var g = Held[h];
                if (g != null)
                {
                    if (!Alive(g.Item)) { Held[h] = null; VRHands.SetHidden(hand, false); continue; }
                    Follow(hand, g);
                    if (!state.Grip || !state.PoseValid) Release(hand, g);
                    else if (g.Item.UseOnTrigger && state.TriggerDown) Squeak(g.Item);
                    else if (g.Item.Kind == RegularKind.Edible) TryEat(hand, g);
                }
                else if (input && state.GripDown && state.PoseValid && CanGrab(hand))
                {
                    var it = Pick(hand, true);
                    if (it != null) Grab(hand, it);
                }
                else if (input && state.GripDown && state.PoseValid && Flying.Count > 0 && CanGrab(hand)) // caught: pressed as it reaches the hand
                {
                    var it = Catch(hand);
                    if (it != null) Grab(hand, it);
                }
            }

            WakeBumpedItems();
            ApplyFullGravity();
            PushItems();

            // The glow only needs refreshing a few times a second.
            if (Time.unscaledTime < _nextScan) return;
            _nextScan = Time.unscaledTime + 0.066f;
            for (int h = 0; h < 2; h++) UpdateGlow((Hand)h);
        }

        /// <summary>
        /// The world is built about three times life size, so Unity's gravity alone makes things drift like on the moon.
        /// Moving items get the rest of it. Resting items are left alone so they can settle.
        /// </summary>
        private static void ApplyFullGravity()
        {
            var extra = Physics.gravity * ((VRRig.WorldScale - 1f) * Time.deltaTime);
            foreach (var it in Items.Values)
            {
                if (!it.Physical || it.Body == null || it.Collecting || !Alive(it) || it.Body.isKinematic || !it.Body.useGravity) continue;
                if (it.Body.velocity.sqrMagnitude >= RestingSpeedSqr) it.Body.velocity += extra;
            }
        }

        private const float RestingSpeedSqr = 0.01f;

        /// <summary>
        /// A moving hand sends any loose prop it meets off in the direction it was struck: soup cans, plushies, pool
        /// balls. A prop that has never been touched joins the physics at that moment.
        /// </summary>
        private static void PushItems()
        {
            if (Items.Count == 0) return;
            float dt = Time.unscaledDeltaTime, ws = VRRig.WorldScale;
            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var palm = VRHandPhysics.Palm(hand);
                bool valid = VRInput.Get(hand).PoseValid;
                var velocity = PalmKnown[h] && valid && dt > 1e-4f ? (palm - LastPalm[h]) / dt : Vector3.zero;
                LastPalm[h] = palm;
                PalmKnown[h] = valid;
                if (!valid || Held[h] != null || VRUI.LaserActive) continue;

                bool pointsReady = false;
                foreach (var ball in Items.Values)
                {
                    if (!ball.Physical && ball.HomeKnown)
                    {
                        float near = 0.3f * ws + ball.Radius;
                        if ((ball.Home - palm).sqrMagnitude > near * near) continue; // still where it was put, and far away
                    }
                    if (ball.Kind == RegularKind.Collectible || ball.Kind == RegularKind.Taken || ball.Collecting || !Alive(ball) || IsHeld(ball)) continue;
                    if (ball.StillUntilGrabbed) continue;
                    if (ball.Body != null && ball.Body.isKinematic) continue;
                    var pos = ball.T.position;
                    float range = 0.3f * ws + ball.Radius;
                    if ((pos - palm).sqrMagnitude > range * range || !ball.T.gameObject.activeInHierarchy) continue;

                    if (!pointsReady) { VRHands.GetContactPoints(hand, PushPoints); pointsReady = true; }
                    foreach (var p in PushPoints)
                    {
                        var away = pos - (Vector3)p;
                        float reach = ball.Radius + p.w;
                        if (away.sqrMagnitude > reach * reach) continue;
                        var direction = away.sqrMagnitude > 1e-6f ? away.normalized : velocity.normalized;
                        float strike = Mathf.Min(Vector3.Dot(velocity, direction) * BallStrike, MaxBallSpeed * ws);
                        if (strike < MinPushMetres * ws) break; // a hand resting against it leaves it be
                        if (!ball.Physical)
                        {
                            MakePhysical(ball);
                            FreeStackBelow(ball);
                            ball.Body.isKinematic = false;
                        }
                        float current = Vector3.Dot(ball.Body.velocity, direction);
                        if (strike > current)
                        {
                            ball.Body.velocity += direction * (strike - current);
                            if (Time.unscaledTime >= ball.NextBump)
                            {
                                ball.NextBump = Time.unscaledTime + 0.15f;
                                VRInput.Haptic(hand, 0.02f, 0.5f);
                            }
                        }
                        break;
                    }
                }
            }
        }

        private const float BallStrike = 1.15f;
        private const float MinPushMetres = 0.15f;
        private const float MaxBallSpeed = 8f;

        /// <summary>Something solid swept into this prop: it joins the physics and flies off.</summary>
        public static void Knock(Collider collider, Vector3 velocity)
        {
            foreach (var it in Items.Values)
            {
                // Story items (the gear in a chapter 3 gear box) stay where they are until a hand takes them: a swung
                // wrench knocked the gear out of its box.
                if (it.Collider == null || it.Collider.Pointer != collider.Pointer || !Alive(it) || IsHeld(it) || it.Collecting || it.Kind == RegularKind.Taken || it.Kind == RegularKind.Collectible) continue;
                if (it.StillUntilGrabbed) continue;
                MakePhysical(it);
                FreeStackBelow(it);
                it.Body.isKinematic = false;
                it.Body.velocity = velocity;
                return;
            }
        }

        private static readonly List<KeyValuePair<Collider, Vector3>> Struck = new List<KeyValuePair<Collider, Vector3>>(4);
        private const float ThrownMetres = 0.6f; // flying faster than this (per second), a prop knocks others it meets

        /// <summary>
        /// A thrown prop that is about to hit one still asleep where it was put wakes it, the way a hand striking it
        /// would, instead of bouncing off it as if it were part of the wall.
        /// </summary>
        private static void KnockWithThrown()
        {
            float ws = VRRig.WorldScale, dt = Time.deltaTime;
            if (dt <= 0f) return;
            float fast = ThrownMetres * ws;
            Struck.Clear();
            float step = Mathf.Max(dt, Time.fixedDeltaTime) * 1.5f; // physics may run a step longer than the frame
            foreach (var mover in Items.Values)
            {
                try
                {
                    if (!mover.Physical || mover.Body == null) continue;
                    if (mover.Body.isKinematic || mover.Collecting || IsHeld(mover) || !Alive(mover)) { mover.LastVelocity = Vector3.zero; continue; }
                    var v = mover.Body.velocity;
                    var before = mover.LastVelocity;
                    mover.LastVelocity = v;
                    float speed = v.magnitude, was = before.magnitude;
                    if (speed >= fast)
                    {
                        // About to hit something.
                        if (!mover.Body.SweepTest(v / speed, out var hit, speed * step + 0.03f * ws, QueryTriggerInteraction.Ignore)) continue;
                        if (hit.collider != null && hit.collider.gameObject.layer != DoorLayer) { VRHingedLids.Strike(hit.collider, hit.point, v); continue; } // a hiding spot's door swings
                        if (hit.collider == null) continue;
                        Struck.Add(new KeyValuePair<Collider, Vector3>(hit.collider, v * 0.6f));
                    }
                    else if (was >= fast && speed < was * 0.5f && mover.Collider != null)
                    {
                        // Already hit it within the last physics step, before it could be seen coming: whatever
                        // sleeping prop it is now touching takes the blow.
                        var at = mover.Collider.bounds.center;
                        var near = Physics.OverlapSphere(at, mover.Radius + 0.05f * ws, 1 << DoorLayer, QueryTriggerInteraction.Ignore); // pool balls
                        Collider nearest = null; float best = float.MaxValue;
                        foreach (var c in near)
                        {
                            if (c == null || c.transform.IsChildOf(mover.T)) continue;
                            float d = (c.ClosestPoint(at) - at).sqrMagnitude;
                            if (d < best) { best = d; nearest = c; }
                        }
                        if (nearest != null) Struck.Add(new KeyValuePair<Collider, Vector3>(nearest, before * 0.6f));
                    }
                }
                catch { /* destroyed mid-flight */ }
            }
            foreach (var s in Struck) KnockIfAsleep(s.Key, s.Value);
        }

        /// <summary>Like <see cref="Knock"/>, but a prop already moving is left to the physics.</summary>
        private static void KnockIfAsleep(Collider collider, Vector3 velocity)
        {
            foreach (var it in Items.Values)
            {
                if (it.Collider == null || it.Collider.Pointer != collider.Pointer) continue;
                if (it.Physical && it.Body != null && !it.Body.isKinematic) return;
                if (it.Kind == RegularKind.Collectible) return; // story items stay put for the hand
                Knock(collider, velocity);
                _lastKnocked = it;
                return;
            }
        }

        /// <summary>Props sit asleep until something moving reaches them, then join in the physics.</summary>
        private static void WakeBumpedItems()
        {
            KnockWithThrown();
            foreach (var mover in Items.Values)
            {
                if (!mover.Physical || mover.Body == null || !Alive(mover) || mover.Collecting) continue;
                bool held = IsHeld(mover);
                var velocity = held ? Vector3.zero : mover.Body.isKinematic ? Vector3.zero : mover.Body.velocity;
                if (!held && velocity.sqrMagnitude < 0.04f) continue;

                foreach (var other in Items.Values)
                {
                    if (other == mover || other.Physical || other.Kind != RegularKind.Edible || !Alive(other) || other.StillUntilGrabbed) continue;
                    if (!other.T.gameObject.activeInHierarchy) continue;
                    float reach = mover.Radius + other.Radius;
                    if ((other.T.position - mover.T.position).sqrMagnitude > reach * reach * 0.6f) continue;

                    MakePhysical(other);
                    FreeStackBelow(other);
                    var away = (other.T.position - mover.T.position).normalized;
                    other.Body.velocity = held ? away * VRRig.WorldScale * 0.5f : velocity * 0.6f;
                    return; // the collection changed shape; carry on next frame
                }
            }
        }

        private static bool CanGrab(Hand hand)
        {
            if (VRValves.IsHolding(hand) || VRHingedLids.IsHolding(hand) || VRItemDock.IsHolding(hand) || VRLevers.IsHolding(hand) || VRDoors.IsHolding(hand) || VRDarts.IsHolding(hand) || VRSlides.IsHolding(hand)) return false;
            return !VRWeapon.BlocksHand(hand);
        }

        /// <summary>The item in reach of the hand, or else the one it points at within the game's interaction distance.</summary>
        private static Item Pick(Hand hand, bool forGrip)
        {
            var palm = VRHandPhysics.Palm(hand);
            VRHands.GetPointer(hand, out var origin, out var rot);
            var dir = rot * Vector3.forward;
            float ws = VRRig.WorldScale;
            float reach = ReachMetres * ws;

            Item best = null; float bestScore = float.MaxValue;
            foreach (var it in Items.Values)
            {
                try
                {
                    // Physical props can always be picked up; anything with a game interaction waits for the game to allow it.
                    if (!Alive(it) || it.Collecting || it.NoMoreGrabs || !it.T.gameObject.activeInHierarchy) continue;
                    if (it.HasInteractable && it.Kind != RegularKind.Physical && !it.Interactable.Active) continue;
                    // An item in the other hand can be taken from it, but only by actually reaching for it.
                    bool inOtherHand = IsHeld(it);
                    if (inOtherHand && !forGrip) continue;
                    var pos = Centre(it);
                    var to = pos - origin;
                    if (to.magnitude - it.Radius > _lookDistance) continue;

                    float near = Vector3.Distance(palm, pos) - it.Radius;
                    bool inHand = near < reach;
                    float score;
                    if (inHand) score = near - 1000f; // within arm's reach always wins
                    else if (inOtherHand) continue;
                    else
                    {
                        float along = Vector3.Dot(to, dir);
                        if (along <= 0) continue;
                        float off = (to - dir * along).magnitude;
                        if (off > it.Radius + _rayThickness + 0.08f * ws) continue;
                        score = off;
                    }
                    if (score >= bestScore) continue;
                    if (VRHingedLids.InsideShutTrunk(pos)) continue; // in a toolbox with its lid down
                    // Behind a wall or a closed lid. Something already in reach counts even if it sits on a table edge.
                    if (!inOtherHand && !inHand && Physics.Linecast(origin, pos, out var block, VRHandPhysics.WorldMask, QueryTriggerInteraction.Ignore)
                        && Vector3.Distance(block.point, pos) > it.Radius * 2f + 0.15f * ws) continue;
                    best = it; bestScore = score;
                }
                catch { /* destroyed */ }
            }
            return best;
        }

        // Props thrown (or knocked) fast, for a few seconds: a hand held closed where one passes catches it.
        private static readonly Dictionary<Item, float> Flying = new Dictionary<Item, float>();
        private const float CatchMetres = 0.14f;
        private const float FlyingMetres = 1.2f;    // faster than this (per second) counts as in flight
        private const float FlyingSeconds = 3f;
        private static readonly List<Item> Landed = new List<Item>();

        private static void MarkFlying(Item it)
        {
            try { if (it.Body != null && it.Body.velocity.sqrMagnitude >= FlyingMetres * FlyingMetres * VRRig.WorldScale * VRRig.WorldScale) Flying[it] = Time.unscaledTime + FlyingSeconds; }
            catch { /* gone */ }
        }

        /// <summary>A flying prop passing the closed hand, between where it was last frame and where it is now.</summary>
        private static Item Catch(Hand hand) => Catch(VRHandPhysics.Palm(hand));

        private static Item Catch(Vector3 palm)
        {
            float ws = VRRig.WorldScale, dt = Mathf.Max(Time.deltaTime, 1e-3f);
            Item best = null; float bestD = float.MaxValue;
            Landed.Clear();
            foreach (var kv in Flying)
            {
                var it = kv.Key;
                try
                {
                    if (Time.unscaledTime > kv.Value || !Alive(it) || it.Body == null || it.Body.isKinematic || IsHeld(it) || it.Collecting || it.NoMoreGrabs) { Landed.Add(it); continue; }
                    var v = it.Body.velocity;
                    if (v.sqrMagnitude < FlyingMetres * FlyingMetres * ws * ws * 0.25f) { Landed.Add(it); continue; }
                    var now = Centre(it);
                    var before = now - v * dt;
                    // Closest point of this frame's path to the palm.
                    var seg = now - before;
                    float t = seg.sqrMagnitude > 1e-8f ? Mathf.Clamp01(Vector3.Dot(palm - before, seg) / seg.sqrMagnitude) : 1f;
                    float d = Vector3.Distance(palm, before + seg * t) - it.Radius;
                    if (d <= CatchMetres * ws && d < bestD) { bestD = d; best = it; }
                }
                catch { Landed.Add(it); }
            }
            foreach (var it in Landed) Flying.Remove(it);
            if (best != null) { Flying.Remove(best);  }
            return best;
        }

        /// <summary>For tests: a prop flying past a closed hand here; is it caught?</summary>
        internal static string DebugCatch(Vector3 palm)
        {
            var it = Catch(palm);
            if (it != null) return "caught " + it.T.name;
            string where = "";
            foreach (var f in Flying.Keys) try { where += $" {f.T.name} at {Vector3.Distance(Centre(f), palm) / VRRig.WorldScale:F2} m moving {(f.Body != null ? f.Body.velocity.magnitude / VRRig.WorldScale : -1f):F1} m/s kinematic={(f.Body != null && f.Body.isKinematic)}"; } catch { }
            return $"nothing caught ({Flying.Count} in flight:{where})";
        }

        /// <summary>For tests: a loose prop thrown sideways; gives the spot it will reach a tenth of a second on.</summary>
        internal static string DebugThrowPast(Vector3 from, Vector3 dir, out Vector3 spot)
        {
            spot = Vector3.zero;
            foreach (var it in Items.Values)
            {
                if (it.Kind != RegularKind.Physical && it.Kind != RegularKind.Edible) continue;
                try
                {
                    if (!Alive(it) || !it.T.gameObject.activeInHierarchy) continue;
                    if (!it.Physical) MakePhysical(it);
                    if (it.Body == null) continue;
                    it.Body.isKinematic = false;
                    it.Body.useGravity = false;
                    it.Body.position = from;
                    it.T.position = from;
                    it.Body.velocity = dir * 6f * VRRig.WorldScale;
                    MarkFlying(it);
                    spot = from + dir * 6f * VRRig.WorldScale * 0.15f;
                    return it.T.name;
                }
                catch { }
            }
            return null;
        }

        internal static void DebugLand()
        {
            foreach (var it in Flying.Keys) try { if (it.Body != null) { it.Body.useGravity = true; it.Body.velocity = Vector3.zero; } } catch { }
        }

        private static bool IsHeld(Item it) => (Held[0] != null && Held[0].Item == it) || (Held[1] != null && Held[1].Item == it);

        private static void UpdateGlow(Hand hand)
        {
            int h = (int)hand;
            Item target = null;
            if (!VRUI.LaserActive && Held[h] == null && VRInput.Get(hand).PoseValid && CanGrab(hand)) target = Pick(hand, false);
            if (target == Glow[h]) return;

            var old = Glow[h];
            Glow[h] = target;
            if (old != null && old != Glow[1 - h] && Alive(old)) SetGlow(old, false);
            if (target != null && !target.Glowing) SetGlow(target, true);
            if (target != null) VRInput.Haptic(hand, 0.01f, 0.2f);
        }

        /// <summary>Developer check: registers a prop as the game would and lights it up or not.</summary>
        internal static bool TestGlow(Interactable i, bool on)
        {
            Consider(i);
            if (!Items.TryGetValue(i.Pointer, out var it)) return false;
            SetGlow(it, on);
            return true;
        }

        private static void SetGlow(Item it, bool on)
        {
            it.Glowing = on;
            if (GameHighlights(it))
            {
                try
                {
                    if (on) it.Interactable.InteractEnter();
                    else it.Interactable.InteractExit();
                }
                catch (Exception e) { ModLog.Warning($"[VR] Glow: {e.Message}"); }
                return;
            }
            OwnHighlight(it, on);
        }

        /// <summary>True when the game lights this prop up itself.</summary>
        private static bool GameHighlights(Item it)
        {
            if (!it.HasInteractable) return false;
            try
            {
                var list = it.Interactable.m_HighlightMeshRenderers;
                return it.Interactable.m_EnableHighlight && list != null && list.Count > 0;
            }
            catch { return false; }
        }

        // The game's highlight: properties of its own prop shader, at the values it uses itself.
        private const string HighlightOn = "_Highlight", HighlightStrength = "_HighlightStrength", HighlightPower = "_HighlightPower";
        private const float GameStrength = 0.05f, GamePower = 1f;
        private static readonly Color OutlineColour = new Color(1f, 0.78f, 0.25f, 0.85f);
        private static Material _outlineMaterial;

        /// <summary>
        /// Props the game never lights. If their shader has the game's highlight, it is switched on exactly as the
        /// game does. Otherwise they get a thin yellow outline in the same tone.
        /// </summary>
        private static void OwnHighlight(Item it, bool on)
        {
            try
            {
                if (!it.HighlightPrepared) PrepareHighlight(it);
                if (it.Highlightable != null)
                    foreach (var m in it.Highlightable)
                    {
                        if (m == null) continue;
                        m.SetFloat(HighlightOn, on ? 1f : 0f);
                        m.SetFloat(HighlightStrength, on ? GameStrength : 0f);
                        m.SetFloat(HighlightPower, GamePower);
                    }
                if (it.Outline != null)
                    foreach (var shell in it.Outline) if (shell != null) shell.SetActive(on);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Highlight: {e.Message}"); }
        }

        private static void PrepareHighlight(Item it)
        {
            it.HighlightPrepared = true;
            foreach (var r in it.T.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.name.StartsWith("BendyVR_Outline")) continue;
                bool own = false;
                foreach (var m in r.sharedMaterials)
                    if (m != null && m.HasProperty(HighlightOn)) { own = true; break; }
                if (own)
                {
                    it.Highlightable ??= new List<Material>();
                    foreach (var m in r.materials) if (m != null && m.HasProperty(HighlightOn)) it.Highlightable.Add(m);
                    continue;
                }
                if (r.name.StartsWith("BendyVR_")) continue;
                var filter = r.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null) continue;
                // A batched prop drawn by a copy of its own mesh is outlined from that mesh. Its own mesh is only
                // looked up while it is still where the level put it: the check compares it with that spot.
                var ownMesh = !r.isPartOfStaticBatch ? filter.sharedMesh : OwnMeshCopy(r) ?? (it.Physical ? null : OwnMesh(r));
                var shell = ownMesh != null ? BuildOutline(r.transform, ownMesh) : BuildBatchedOutline(it, r, filter.sharedMesh);
                if (shell == null) continue;
                it.Outline ??= new List<GameObject>();
                it.Outline.Add(shell);
            }
        }

        /// <summary>An inside-out copy of the mesh, a touch larger, showing only its back faces: a thin rim around it.</summary>
        private static GameObject BuildOutline(Transform owner, Mesh mesh)
        {
            if (mesh == null) { EnsureOutlineMaterial(); return null; }
            if (!EnsureOutlineMaterial()) return null;
            var go = new GameObject("BendyVR_Outline");
            go.layer = owner.gameObject.layer;
            var t = go.transform;
            t.SetParent(owner, false);
            const float grow = 1.08f;
            var centre = mesh.bounds.center;
            t.localPosition = centre - centre * grow; // grows about the middle of the mesh, not its pivot
            t.localScale = Vector3.one * grow;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = _outlineMaterial;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            go.SetActive(false);
            return go;
        }

        private static bool EnsureOutlineMaterial()
        {
            if (_outlineMaterial == null)
            {
                var shader = Shader.Find("Hidden/Internal-Colored");
                if (shader == null) return false;
                _outlineMaterial = new Material(shader) { name = "BendyVR_Outline", hideFlags = HideFlags.DontUnloadUnusedAsset };
                _outlineMaterial.SetColor("_Color", OutlineColour);
                _outlineMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                _outlineMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                _outlineMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Front);
                _outlineMaterial.SetInt("_ZWrite", 0);
                _outlineMaterial.renderQueue = 3000;
            }
            return true;
        }

        /// <summary>
        /// The outline for a prop baked into the level's combined geometry: the combined mesh is drawn with only this
        /// prop's slice visible, grown about the prop's own middle. It follows the prop once the prop starts moving.
        /// </summary>
        private static GameObject BuildBatchedOutline(Item it, MeshRenderer r, Mesh combined)
        {
            int slice = FindSlice(r, combined);
            if (slice < 0 || !EnsureOutlineMaterial()) return null;
            // The slice's own middle, in the level's space where the combined mesh was built. The renderer's bounds
            // stay there too once the prop has been carried off.
            var centre = SliceBounds(combined, slice, out var sub) ? sub.center : r.bounds.center;
            var go = new GameObject("BendyVR_Outline");
            go.layer = r.gameObject.layer;
            go.AddComponent<MeshFilter>().sharedMesh = combined;
            var mr = go.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            const float grow = 1.08f;
            var copy = MovableCopyOf(it, combined, slice);
            if (copy != null)
            {
                // Moved before it was first lit: the outline shares the space of the copy that draws it. Placed in the
                // world instead, it went back to where the prop had started.
                go.transform.SetParent(copy, false);
                go.transform.localPosition = centre - centre * grow;
                go.transform.localRotation = Quaternion.identity;
                go.transform.localScale = Vector3.one * grow;
            }
            else
            {
                // Still where the level put it: placed in the world, then carried by the prop itself. It used to hang
                // on whatever the prop stood on when the prop's own object draws it, and stayed behind there.
                go.transform.SetPositionAndRotation(centre - centre * grow, Quaternion.identity); // batch vertices are in world space
                go.transform.localScale = Vector3.one * grow;
                go.transform.SetParent(RigidAnchor(it.T), true);
            }
            var one = new Il2CppReferenceArray<Material>(1);
            one[0] = _outlineMaterial;
            mr.sharedMaterials = one;
            if (!DrawOnlyPieces(mr, slice, 1, go.transform)) mr.sharedMaterials = SliceMaterials(slice, _outlineMaterial);
            go.SetActive(false);
            return go;
        }

        /// <summary>The prop's own mesh, when its moved copy draws with it.</summary>
        private static Mesh OwnMeshCopy(MeshRenderer r)
        {
            for (int i = 0; i < r.transform.childCount; i++)
            {
                var c = r.transform.GetChild(i);
                if (c.name != "BendyVR_MovableVisual") continue;
                var cr = c.GetComponent<MeshRenderer>();
                var f = c.GetComponent<MeshFilter>();
                if (cr != null && f != null && f.sharedMesh != null && !cr.isPartOfStaticBatch) return f.sharedMesh;
            }
            return null;
        }

        /// <summary>The movable copy drawing this slice of the combined mesh, once the prop has been moved.</summary>
        private static Transform MovableCopyOf(Item it, Mesh combined, int slice)
        {
            foreach (var r in it.T.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.name != "BendyVR_MovableVisual") continue;
                var f = r.GetComponent<MeshFilter>();
                if (f == null || f.sharedMesh == null || f.sharedMesh.Pointer != combined.Pointer) continue;
                if (r.sharedMaterials.Length - 1 == slice || (r.isPartOfStaticBatch && SubMeshStart(r) == slice)) return r.transform;
            }
            return null;
        }

        /// <summary>For tests: how far each piece of the prop's outline sits from the prop's middle.</summary>
        public static string DebugOutline(Transform t)
        {
            if (t == null || !Items.TryGetValue(t.Pointer, out var it)) return "not registered";
            OwnHighlight(it, true);
            var sb = new System.Text.StringBuilder();
            if (it.Outline != null)
                foreach (var shell in it.Outline)
                {
                    if (shell == null) continue;
                    var mr = shell.GetComponent<MeshRenderer>();
                    var f = shell.GetComponent<MeshFilter>();
                    Vector3 c;
                    int piece = mr.isPartOfStaticBatch ? SubMeshStart(mr) : mr.sharedMaterials.Length - 1;
                    if (mr.sharedMaterials.Length > 1 || mr.isPartOfStaticBatch) { SliceBounds(f.sharedMesh, piece, out var sub); c = shell.transform.TransformPoint(sub.center); }
                    else c = shell.transform.TransformPoint(f.sharedMesh.bounds.center);
                    sb.Append($"outline {Vector3.Distance(c, Centre(it)):F2} from the middle; ");
                }
            OwnHighlight(it, false);
            return sb.Length > 0 ? sb.ToString() : "no outline (lit by its own shader)";
        }

        /// <summary>Developer check: lights a prop with the mod's own highlight.</summary>
        internal static bool TestOwnHighlight(Transform t, bool on)
        {
            if (!Items.TryGetValue(t.Pointer, out var it))
                foreach (var candidate in Items.Values) if (candidate.T == t) { it = candidate; break; }
            if (it == null) return false;
            OwnHighlight(it, on);
            return true;
        }

        /// <summary>
        /// True when this point is right at a pickup the game has made available, so the hand may pass into whatever
        /// it sits in (the wrench inside Boris) instead of stopping at its surface.
        /// </summary>
        public static bool IsNearPickup(Vector3 point)
        {
            if (Items.Count == 0) return false;
            float extra = 0.25f * VRRig.WorldScale;
            foreach (var it in Items.Values)
            {
                if (it.Kind != RegularKind.Collectible || it.Collecting) continue;
                try
                {
                    if (!it.Interactable.Active || !it.T.gameObject.activeInHierarchy) continue;
                    float reach = it.Radius + extra;
                    if ((Centre(it) - point).sqrMagnitude < reach * reach) return true;
                }
                catch { /* destroyed */ }
            }
            return false;
        }

        // ------------------------------------------------------------------ grab, carry, release

        private static void Grab(Hand hand, Item it)
        {
            int h = (int)hand;
            if (it.Glowing) SetGlow(it, false);
            if (Glow[h] == it) Glow[h] = null;
            if (Glow[1 - h] == it) Glow[1 - h] = null;
            if (it.Kind == RegularKind.Taken)
            {
                it = TakeCopy(it);
                if (it == null) return;
            }

            // Passing it from one hand to the other.
            if (Held[1 - h] != null && Held[1 - h].Item == it)
            {
                Held[1 - h] = null;
                VRHands.SetHidden((Hand)(1 - h), false);
            }

            MakePhysical(it);
            FreeStackBelow(it);
            it.Body.isKinematic = true;
            it.Body.interpolation = RigidbodyInterpolation.None; // interpolation would trail behind the hand
            if (it.Collider != null) it.Collider.enabled = false;

            it.StillUntilGrabbed = false; // taken: from now on it is a prop like any other
            try { it.Grabbed?.Invoke(); } catch (Exception e) { ModLog.Warning($"[VR] Taken: {e.Message}"); }
            var handT = VRHands.GetHandTransform(hand);
            var g = new Grip { Item = it, RotOffset = Quaternion.Inverse(handT.rotation) * it.T.rotation };
            g.LastRot = g.PrevRot = it.T.rotation;
            Held[h] = g;
            VRHands.SetHidden(hand, true);
            VRInput.Haptic(hand, 0.03f, 0.6f);
        }

        /// <summary>A can stacked on top of another keeps the lower one locked until it is gone.</summary>
        private static void FreeStackBelow(Item top)
        {
            if (!top.HasInteractable) return;
            foreach (var it in Items.Values)
            {
                try
                {
                    var stack = it.Interactable.TryCast<CannedSoupEdibleStack>();
                    if (stack == null) continue;
                    var above = stack.m_StackedCan;
                    if (above != null && above.Pointer == top.Interactable.Pointer) stack.SetActive(true);
                }
                catch { /* destroyed */ }
            }
        }

        /// <summary>
        /// Carried items stay exactly in the hand while nothing is in the way, so walking never makes them drift. When
        /// something is in the way physics takes over: they stop at walls and knock against each other.
        /// </summary>
        private static void Follow(Hand hand, Grip g)
        {
            var it = g.Item;
            var handT = VRHands.GetHandTransform(hand);
            var rot = handT.rotation * g.RotOffset;
            var palm = VRHandPhysics.Palm(hand);
            // Where the pivot goes so that the prop's middle sits in the palm.
            var target = palm - rot * Vector3.Scale(it.LocalCentre, it.T.lossyScale);
            float ws = VRRig.WorldScale;
            float dt = Time.unscaledDeltaTime;
            Collider touching = null;

            if (g.Flying)
            {
                var pos = Vector3.MoveTowards(it.T.position, target, 14f * ws * dt);
                it.T.SetPositionAndRotation(pos, rot);
                if ((pos - target).sqrMagnitude < 0.0025f * ws * ws)
                {
                    g.Flying = false;
                    it.Body.isKinematic = false;
                    it.Body.useGravity = false;
                    if (it.Collider != null) it.Collider.enabled = true;
                }
            }
            else
            {
                var delta = target - it.T.position;
                // Caught on a shelf or a wall while the hand has moved on: once the hand is somewhere it fits, it
                // comes back into it rather than hanging off to one side.
                float lag = LagMetres * ws;
                g.Lagging = delta.sqrMagnitude > lag * lag ? g.Lagging + dt : 0f;
                if (g.Lagging > LagSeconds && FitsAt(it, target, rot))
                {
                    g.Lagging = 0f;
                    it.T.SetPositionAndRotation(target, rot);
                    it.Body.velocity = Vector3.zero;
                    it.Body.angularVelocity = Vector3.zero;
                }
                else if (delta.sqrMagnitude > 0.5f * ws * ws)
                {
                    // The real hand is far past a wall: bring the item back to it.
                    it.T.SetPositionAndRotation(target, rot);
                    it.Body.velocity = Vector3.zero;
                    it.Body.angularVelocity = Vector3.zero;
                }
                else if (PathIsClear(it, delta, out var blocked) && (touching = Blocker(it, target, rot, 1 << DoorLayer)) == null)
                {
                    // The sweep never reports a prop it already touches, so the spot itself is checked too: without it
                    // a held prop pressed against another slid straight through it.
                    it.T.SetPositionAndRotation(target, rot);
                    it.Body.velocity = Vector3.zero;
                    it.Body.angularVelocity = Vector3.zero;
                }
                else
                {
                    float step = Mathf.Max(Time.fixedDeltaTime, 1e-3f);
                    // Another prop in the way joins the physics, so what you hold pushes it instead of stopping dead.
                    var against = blocked.collider != null ? blocked.collider : touching;
                    if (against != null && against.gameObject.layer == DoorLayer)
                        Knock(against, Vector3.ClampMagnitude(delta / step, 4f * ws) * 0.5f);
                    it.Body.velocity = Vector3.ClampMagnitude(delta / step, 25f * ws);
                    (rot * Quaternion.Inverse(it.T.rotation)).ToAngleAxis(out float deg, out Vector3 axis);
                    if (deg > 180f) deg -= 360f;
                    it.Body.angularVelocity = float.IsNaN(axis.x) || float.IsInfinity(axis.x)
                        ? Vector3.zero : Vector3.ClampMagnitude(axis * (deg * Mathf.Deg2Rad / step), 30f);
                }
            }

            float now = Time.unscaledTime;
            g.Pos[g.Next] = palm; g.Time[g.Next] = now;
            g.Next = (g.Next + 1) % VelocitySamples;
            g.Count = Mathf.Min(g.Count + 1, VelocitySamples);
            g.PrevRot = g.LastRot; g.LastRot = rot;
            g.LastDt = dt;
            g.HeldTime += dt;
        }

        private static bool PathIsClear(Item it, Vector3 delta, out RaycastHit hit)
        {
            hit = default;
            float distance = delta.magnitude;
            if (distance < 1e-5f) return true;
            float radius = Mathf.Max(0.02f, it.Radius * 0.6f);
            // Swept with its real shape where it has one: a sphere is far fatter than a thin reel and kept catching
            // the floor and the reels beside it.
            if (it.Body != null && it.Collider != null && it.Collider.enabled)
                return !it.Body.SweepTest(delta / distance, out hit, distance + 0.01f * VRRig.WorldScale, QueryTriggerInteraction.Ignore);
            return !Physics.SphereCast(Centre(it), radius, delta / distance, out hit, distance + radius * 0.25f,
                VRHandPhysics.WorldMask | (1 << DoorLayer) | EnemyMask, QueryTriggerInteraction.Ignore);
        }

        private static void Release(Hand hand, Grip g)
        {
            int h = (int)hand;
            Held[h] = null;
            VRHands.SetHidden(hand, false);
            VRInput.Haptic(hand, 0.02f, 0.3f);

            var it = g.Item;
            if (it.Kind == RegularKind.Collectible)
            {
                it.Collecting = true;
                it.Body.isKinematic = true; // stays where it was let go while it shrinks
                Shrinking.Add(StartShrink(it));
                return;
            }

            if (it.Collider != null) it.Collider.enabled = true;
            it.Body.interpolation = RigidbodyInterpolation.Interpolate;
            it.Body.isKinematic = false;
            it.Body.useGravity = true;

            // Average over the last few frames: a single sample is too noisy for a throw.
            var velocity = Vector3.zero;
            if (g.Count >= 2)
            {
                int newest = (g.Next + VelocitySamples - 1) % VelocitySamples;
                int oldest = g.Count < VelocitySamples ? 0 : g.Next;
                float dt = g.Time[newest] - g.Time[oldest];
                if (dt > 1e-3f) velocity = (g.Pos[newest] - g.Pos[oldest]) / dt;
            }
            it.Body.velocity = Vector3.ClampMagnitude(velocity * ThrowBoost, MaxThrowMetres * VRRig.WorldScale); // a tracking glitch never launches it
            MarkFlying(it);
            try { it.Released?.Invoke(); } catch (Exception e) { ModLog.Warning($"[VR] Let go: {e.Message}"); }

            if (g.LastDt > 1e-4f)
            {
                (g.LastRot * Quaternion.Inverse(g.PrevRot)).ToAngleAxis(out float deg, out Vector3 axis);
                if (deg > 180f) deg -= 360f;
                if (!float.IsNaN(axis.x) && !float.IsInfinity(axis.x))
                    it.Body.angularVelocity = axis * (deg * Mathf.Deg2Rad / g.LastDt);
            }
        }

        private static void HideUntilPutAway(Item it)
        {
            var v = new Vanished { T = it.T, Until = Time.unscaledTime + VanishSeconds };
            foreach (var r in it.T.GetComponentsInChildren<Renderer>(true))
            {
                if (!r.enabled) continue;
                r.enabled = false;
                v.Hidden.Add(r);
            }
            Vanishing.Add(v);
        }

        /// <summary>A collected item the game has just put to use (a battery into the generator): drawn again at once.</summary>
        public static void ShowAgain(Transform t)
        {
            for (int i = Vanishing.Count - 1; i >= 0; i--)
            {
                var v = Vanishing[i];
                try
                {
                    if (v.T == null || t == null || v.T.Pointer != t.Pointer) continue;
                    foreach (var r in v.Hidden) if (r != null) r.enabled = true;
                }
                catch { /* destroyed by the game */ }
                Vanishing.RemoveAt(i);
            }
        }

        /// <summary>The game reuses some collected items later, so they get their visuals back once it has hidden them.</summary>
        private static void UpdateVanishing()
        {
            for (int i = Vanishing.Count - 1; i >= 0; i--)
            {
                var v = Vanishing[i];
                try
                {
                    if (v.T != null && v.T.gameObject.activeInHierarchy && Time.unscaledTime < v.Until) continue;
                    if (v.T != null) foreach (var r in v.Hidden) if (r != null) r.enabled = true;
                }
                catch { /* destroyed by the game */ }
                Vanishing.RemoveAt(i);
            }
        }

        private static void UpdateShrinking()
        {
            UpdateVanishing();
            for (int i = Shrinking.Count - 1; i >= 0; i--)
            {
                var s = Shrinking[i];
                if (!Alive(s.Item)) { Shrinking.RemoveAt(i); continue; }
                s.Elapsed += Time.unscaledDeltaTime;
                float k = Mathf.Clamp01(s.Elapsed / ShrinkSeconds);
                s.Item.T.localScale = s.Scale * Mathf.Lerp(1f, 0.02f, k * k);
                if (s.Player != null)
                {
                    try { s.Item.T.SetPositionAndRotation(s.Player.TransformPoint(s.LocalPos), s.Player.rotation * s.LocalRot); }
                    catch { s.Player = null; }
                }
                if (k < 1f) continue;

                Shrinking.RemoveAt(i);
                LastCollectedAt = s.Item.T.position; // the game's pickup moves it off to its own holding place
                Items.Remove(s.Item.Interactable.Pointer);
                StripPhysics(s.Item);
                HideUntilPutAway(s.Item);
                s.Item.T.localScale = s.Scale;
                Perform(s.Item);
                s.Item.OnCollected?.Invoke();
                try { s.Item.T.localScale = s.Scale; } catch { /* the game disposed it */ }
            }
        }

        /// <summary>The game places collected items itself later on; a leftover physics body would fight that.</summary>
        private static void StripPhysics(Item it)
        {
            try
            {
                if (it.Collider != null) it.Collider.enabled = true;
                if (it.Body == null) return;
                it.Body.interpolation = RigidbodyInterpolation.None;
                it.Body.isKinematic = true;
                UnityEngine.Object.Destroy(it.Body);
                it.Body = null;
            }
            catch { /* already gone */ }
        }

        private static void TryEat(Hand hand, Grip g)
        {
            var head = VRRig.Head;
            float ws = VRRig.WorldScale;
            var mouth = head.position - head.up * (0.08f * ws) + head.forward * (0.06f * ws);
            float d = Vector3.Distance(g.Item.T.position, mouth);
            float range = MouthMetres * ws;
            if (d > range * 1.5f) g.Armed = true;
            if (!g.Armed || g.HeldTime < 0.3f || d > range) return;

            int h = (int)hand;
            Held[h] = null;
            VRHands.SetHidden(hand, false);
            VRInput.Haptic(hand, 0.1f, 0.9f);
            Items.Remove(g.Item.Interactable.Pointer);
            Perform(g.Item);
        }

        /// <summary>
        /// Plays the toy's squeak straight away on every press. The game's interaction waits for the previous squeak
        /// to finish, which ate quick presses.
        /// </summary>
        private static void Squeak(Item it)
        {
            try
            {
                var toy = it.Interactable != null ? it.Interactable.TryCast<SqueakToy>() : null;
                if (toy != null)
                {
                    if (_squeakClip == null) _squeakClip = toy.m_SqueakClip;
                    toy.PlaySound();
                    Squish(it.T);
                    return;
                }
                if (IsPlush(it.T.name))
                {
                    var clip = SqueakClip();
                    if (clip != null) GameManager.Instance.AudioManager.PlayAtPosition(clip, it.T.position);
                    Squish(it.T);
                    return;
                }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Squeak: {e.Message}"); }
            Perform(it);
        }

        /// <summary>For tests: trigger pressed on this prop while held; whether it squeaks and with what sound.</summary>
        internal static string DebugSqueak(Transform t)
        {
            Item it = null;
            foreach (var v in Items.Values) if (v.T != null && v.T.Pointer == t.Pointer) { it = v; break; }
            if (it == null) return "not registered";
            if (!it.UseOnTrigger) return "trigger does nothing on it";
            Squeak(it);
            return $"squeaked (sound {(_squeakClip != null ? _squeakClip.name : "none")})";
        }

        // ------------------------------------------------------------------ plushies

        /// <summary>Bendy, Boris and Alice plushies (not ragdolls, not the chapter collectibles' hidden models).</summary>
        private static bool IsPlush(string name) =>
            name != null && (name.IndexOf("Plush", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Doll", StringComparison.OrdinalIgnoreCase) >= 0)
            && name.IndexOf("Ragdoll", StringComparison.OrdinalIgnoreCase) < 0 && !name.StartsWith("Collectable_Doll");

        private static AudioClip _squeakClip;

        /// <summary>The game's squeak toy sound, borrowed from any squeak toy loaded (or the clip itself, if loaded).</summary>
        private static AudioClip SqueakClip()
        {
            if (_squeakClip != null) return _squeakClip;
            try
            {
                foreach (var toy in Resources.FindObjectsOfTypeAll<SqueakToy>())
                    if (toy != null && toy.m_SqueakClip != null) { _squeakClip = toy.m_SqueakClip; break; }
                if (_squeakClip == null)
                    foreach (var c in Resources.FindObjectsOfTypeAll<AudioClip>())
                        if (c != null && c.name == "SFX_Toy_01") { _squeakClip = c; break; }
                if (_squeakClip != null) _squeakClip.hideFlags |= HideFlags.DontUnloadUnusedAsset; // kept for later chapters
            }
            catch { }
            return _squeakClip;
        }

        private sealed class Squishing { public Transform T; public Vector3 Scale; public float Start; }
        private static readonly List<Squishing> Squishes = new List<Squishing>();
        private const float SquishSeconds = 0.2f, SquishDepth = 0.07f; // as the game squeezes its Bendy plushies

        /// <summary>The little squeeze the game's Bendy plush gives when squeaked, for every plush: it shrinks a touch and springs back.</summary>
        private static void Squish(Transform t)
        {
            if (t == null) return;
            var s = Squishes.Find(q => q.T != null && q.T.Pointer == t.Pointer);
            if (s == null) Squishes.Add(s = new Squishing { T = t, Scale = t.localScale });
            s.Start = Time.unscaledTime;
        }

        private static void UpdateSquish()
        {
            for (int i = Squishes.Count - 1; i >= 0; i--)
            {
                var s = Squishes[i];
                try
                {
                    float k = (Time.unscaledTime - s.Start) / SquishSeconds;
                    if (k >= 1f) { s.T.localScale = s.Scale; Squishes.RemoveAt(i); continue; }
                    s.T.localScale = s.Scale * (1f - SquishDepth * Mathf.Sin(k * Mathf.PI));
                }
                catch { Squishes.RemoveAt(i); /* gone */ }
            }
        }

        /// <summary>For tests: runs any interaction as if trigger had been pressed on it.</summary>
        public static void DebugForceInteract(Interactable i)
        {
            AllowInteract = true;
            try { i.Interact(); } finally { AllowInteract = false; }
        }

        /// <summary>Runs the game's own interaction, as if trigger had been pressed on it.</summary>
        private static void Perform(Item it)
        {
            AllowInteract = true;
            try { it.Interactable.Interact(); }
            catch (Exception e) { ModLog.Warning($"[VR] Interaction failed: {e.Message}"); }
            finally { AllowInteract = false; }
        }

        // ------------------------------------------------------------------ making a static-batched prop movable

        private static void MakePhysical(Item it)
        {
            if (it.Physical) return;
            it.Physical = true;
            if (!it.HasInteractable && it.T.parent != null)
            {
                it.T.SetParent(null, true); // a dropped prop leaves whatever carried it
                for (int i = 0; i < it.T.childCount; i++)
                    if (it.T.GetChild(i).name == "BendyVR_Anchor") { RigidAnchor(it.T); break; }
            }
            CreateMovableVisual(it.T, carried: true);

            it.Body = ((Component)it.T).GetComponent<Rigidbody>();
            if (it.Body == null)
            {
                it.Body = it.T.gameObject.AddComponent<Rigidbody>();
                it.Body.mass = ItemMass;
                it.Body.drag = ItemDrag;
                it.Body.angularDrag = 0.25f;
            }
            it.Body.interpolation = RigidbodyInterpolation.Interpolate;
            it.Body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            it.Body.maxAngularVelocity = 30f;
            // Props placed sunk into a shelf or a wall: lift them clear first and let physics part them only gently,
            // so touching one does not fire it across the room.
            it.Body.maxDepenetrationVelocity = 0.5f * VRRig.WorldScale;
            if (it.Collider != null) it.Collider.isTrigger = false;
            ResolveOverlaps(it);
        }

        // The game's own array type: a plain C# array would be copied on the way in and come back empty.
        private static readonly Il2CppReferenceArray<Collider> Overlaps = new Il2CppReferenceArray<Collider>(16);

        private static void ResolveOverlaps(Item it)
        {
            var col = it.Collider;
            if (col == null || !col.enabled) return;
            try
            {
                for (int pass = 0; pass < 3; pass++)
                {
                    var b = col.bounds;
                    int n = Physics.OverlapBoxNonAlloc(b.center, b.extents, Overlaps, Quaternion.identity, VRHandPhysics.WorldMask, QueryTriggerInteraction.Ignore);
                    bool moved = false;
                    for (int i = 0; i < n; i++)
                    {
                        var o = Overlaps[i];
                        if (o == null || o == col || o.transform.IsChildOf(it.T)) continue;
                        if (!Physics.ComputePenetration(col, col.transform.position, col.transform.rotation,
                                o, o.transform.position, o.transform.rotation, out var dir, out float depth) || depth < 1e-4f) continue;
                        it.T.position += dir * (depth + 0.002f * VRRig.WorldScale);
                        moved = true;
                    }
                    if (!moved) break;
                    Physics.SyncTransforms();
                }
            }
            catch { /* best effort */ }
        }

        [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private delegate int GetIntDelegate(IntPtr self);
        private static GetIntDelegate _subMeshStart;
        private static bool _subMeshResolved;

        private static int SubMeshStart(MeshRenderer r)
        {
            if (!_subMeshResolved)
            {
                _subMeshResolved = true;
                try { _subMeshStart = IL2CPP.ResolveICall<GetIntDelegate>("UnityEngine.MeshRenderer::get_subMeshStartIndex"); }
                catch (Exception e) { ModLog.Warning($"[VR] subMeshStartIndex unavailable: {e.Message}"); }
            }
            return _subMeshStart != null ? _subMeshStart(r.Pointer) : -1;
        }

        // Mirrors UnityEngine.Rendering.SubMeshDescriptor, which this game's build strips from the managed API.
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct SubMeshInfo
        {
            public Bounds Bounds;
            public int Topology, IndexStart, IndexCount, BaseVertex, FirstVertex, VertexCount;
        }

        [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private delegate void GetSubMeshDelegate(IntPtr self, int index, out SubMeshInfo info);
        private static GetSubMeshDelegate _getSubMesh;
        private static bool _subMeshInfoResolved;

        /// <summary>True when that slice of the combined mesh really is this renderer's geometry.</summary>
        /// <summary>One slice's bounds in the combined mesh's own space.</summary>
        internal static bool SliceBounds(Mesh mesh, int index, out Bounds bounds)
        {
            bounds = default;
            if (index < 0 || index >= mesh.subMeshCount) return false;
            SliceMatches(mesh, index, new Bounds()); // resolves the call
            if (_getSubMesh == null) return false;
            _getSubMesh(mesh.Pointer, index, out var info);
            bounds = info.Bounds;
            return true;
        }

        internal static bool SliceMatches(Mesh mesh, int index, Bounds world)
        {
            if (index < 0 || index >= mesh.subMeshCount) return false;
            if (!_subMeshInfoResolved)
            {
                _subMeshInfoResolved = true;
                try { _getSubMesh = IL2CPP.ResolveICall<GetSubMeshDelegate>("UnityEngine.Mesh::GetSubMesh_Injected"); }
                catch (Exception e) { ModLog.Warning($"[VR] GetSubMesh unavailable: {e.Message}"); }
            }
            if (_getSubMesh == null) return false;
            _getSubMesh(mesh.Pointer, index, out var info);
            var b = info.Bounds;
            float tolerance = Mathf.Max(0.05f, world.extents.magnitude * 0.25f);
            return Vector3.Distance(b.center, world.center) < tolerance
                && Vector3.Distance(b.size, world.size) < tolerance * 2f;
        }

        /// <summary>The renderer's slice of its static batch, verified against its bounds; -1 if it cannot be found.</summary>
        internal static int FindSlice(MeshRenderer r, Mesh mesh)
        {
            var world = r.bounds;
            int start = SubMeshStart(r);
            if (SliceMatches(mesh, start, world)) return start;
            for (int i = 0; i < mesh.subMeshCount; i++)
                if (SliceMatches(mesh, i, world)) return i;
            return -1;
        }

        /// <summary>
        /// The game's props are static-batched: their pixels live in one combined world-space mesh and ignore their
        /// transform. This draws the prop's own slice of that mesh from a new renderer parented to the prop, so it
        /// looks identical and follows the transform. Earlier slices get an invisible material.
        /// </summary>
        public static bool CreateMovableVisual(Transform prop, bool carried = false)
        {
            bool ok = false;
            foreach (var r in prop.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.name.StartsWith("BendyVR_")) continue;
                if (!r.isPartOfStaticBatch)
                {
                    // A prop the level marks as never moving keeps its saved place for the camera's visibility
                    // checks: carried off, it vanished whenever you turned away from where it came from. A fresh
                    // renderer is always judged where it really is.
                    if (carried) CopyRenderer(r);
                    ok = true;
                    continue;
                }
                try
                {
                    // Its own mesh where it can be found. The level's combined mesh holds hundreds of pieces, and a
                    // copy of it drew every one of them (all but this prop's invisibly) wherever you looked: with a
                    // few dozen props handled that was thousands of extra draws, each eye, each frame.
                    var own = OwnMesh(r);
                    if (own != null)
                    {
                        var ogo = new GameObject("BendyVR_MovableVisual");
                        ogo.layer = 0;
                        ogo.transform.SetParent(r.transform, false);
                        ogo.AddComponent<MeshFilter>().sharedMesh = own;
                        var onr = ogo.AddComponent<MeshRenderer>();
                        onr.sharedMaterials = r.sharedMaterials;
                        onr.shadowCastingMode = r.shadowCastingMode;
                        onr.receiveShadows = r.receiveShadows;
                        onr.lightmapIndex = r.lightmapIndex;
                        onr.lightmapScaleOffset = r.lightmapScaleOffset;
                        r.enabled = false;
                        ok = true;
                        continue;
                    }
                    var mesh = r.GetComponent<MeshFilter>().sharedMesh;
                    int start = mesh != null ? FindSlice(r, mesh) : -1;
                    if (start < 0)
                    {
                        ModLog.Warning($"[VR] No batch slice for {prop.name}; using a simple shape.");
                        StandIn(r);
                        r.enabled = false;
                        continue;
                    }
                    var go = new GameObject("BendyVR_MovableVisual");
                    go.layer = 0;
                    go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity); // batch vertices are in world space
                    go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var nr = go.AddComponent<MeshRenderer>();
                    // Only its own pieces of the level's combined mesh, as the level drew it. The copy used to draw
                    // every piece before its own as well (invisibly), hundreds per prop, wherever you looked: with a
                    // few dozen props handled that was thousands of extra draws each eye, each frame.
                    var ownMats = r.materials;
                    nr.sharedMaterials = ownMats;
                    if (!DrawOnlyPieces(nr, start, ownMats.Length, go.transform))
                        nr.sharedMaterials = SliceMaterials(start, r.material);
                    nr.lightmapIndex = r.lightmapIndex;
                    nr.lightmapScaleOffset = new Vector4(1, 1, 0, 0);
                    go.transform.SetParent(RigidAnchor(prop), true);
                    r.enabled = false;
                    ok = true;
                }
                catch (Exception e) { ModLog.Warning($"[VR] Movable visual: {e.Message}"); }
            }
            return ok;
        }

        /// <summary>
        /// A child of the prop that only moves and turns with it, never stretches. Copies of a combined mesh hang far
        /// from their own origin (it is the world's), so under a prop scaled unevenly, such as a reel at 1.2 x 1.2 x 0.8,
        /// the slightest skew threw what you saw metres away from what you held.
        /// </summary>
        private static Transform RigidAnchor(Transform prop)
        {
            Transform anchor = null;
            for (int i = 0; i < prop.childCount; i++)
                if (prop.GetChild(i).name == "BendyVR_Anchor") { anchor = prop.GetChild(i); break; }
            if (anchor == null)
            {
                anchor = new GameObject("BendyVR_Anchor").transform;
                anchor.SetParent(prop, false);
            }
            var s = prop.parent == null ? prop.localScale : prop.lossyScale;
            anchor.localPosition = Vector3.zero;
            anchor.localRotation = Quaternion.identity;
            anchor.localScale = new Vector3(1f / NonZero(s.x), 1f / NonZero(s.y), 1f / NonZero(s.z));
            return anchor;
        }

        private static float NonZero(float v) => Mathf.Abs(v) < 1e-4f ? (v < 0 ? -1e-4f : 1e-4f) : v;

        private static void CopyRenderer(MeshRenderer r)
        {
            try
            {
                var f = r.GetComponent<MeshFilter>();
                if (f == null || f.sharedMesh == null || !r.enabled) return;
                var go = new GameObject("BendyVR_MovableVisual");
                go.layer = r.gameObject.layer;
                go.transform.SetParent(r.transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = f.sharedMesh;
                var nr = go.AddComponent<MeshRenderer>();
                nr.sharedMaterials = r.sharedMaterials; // the same material instances, so the highlight still shows
                nr.shadowCastingMode = r.shadowCastingMode;
                nr.receiveShadows = r.receiveShadows;
                nr.lightmapIndex = -1;
                r.enabled = false;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Movable copy: {e.Message}"); }
        }

        [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private delegate void SetBatchInfoDelegate(IntPtr self, int firstSubMesh, int subMeshCount);
        [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private delegate void SetBatchRootDelegate(IntPtr self, IntPtr root);
        private static SetBatchInfoDelegate _setBatchInfo;
        private static SetBatchRootDelegate _setBatchRoot;
        private static bool _batchCallsResolved;

        /// <summary>
        /// Makes a renderer of a combined mesh draw only these pieces of it, placed by this transform, the way the
        /// level's own renderers draw their part of it.
        /// </summary>
        internal static bool DrawOnlyPieces(MeshRenderer r, int first, int count, Transform root)
        {
            if (!_batchCallsResolved)
            {
                _batchCallsResolved = true;
                try
                {
                    _setBatchInfo = IL2CPP.ResolveICall<SetBatchInfoDelegate>("UnityEngine.Renderer::SetStaticBatchInfo");
                    _setBatchRoot = IL2CPP.ResolveICall<SetBatchRootDelegate>("UnityEngine.Renderer::set_staticBatchRootTransform");
                }
                catch (Exception e) { ModLog.Warning($"[VR] Static batch calls unavailable: {e.Message}"); }
            }
            if (_setBatchInfo == null || _setBatchRoot == null || first < 0 || count < 1) return false;
            try
            {
                _setBatchInfo(r.Pointer, first, count);
                _setBatchRoot(r.Pointer, root.Pointer);
                return r.isPartOfStaticBatch;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Static batch info: {e.Message}"); return false; }
        }

        /// <summary>A material list that draws only one slice of a combined mesh.</summary>
        internal static Il2CppReferenceArray<Material> SliceMaterials(int slice, Material material)
        {
            if (_filler == null)
                _filler = new Material(Shader.Find("UI/Default")) { color = new Color(0, 0, 0, 0), name = "BendyVR_Invisible" };
            var mats = new Il2CppReferenceArray<Material>(slice + 1);
            for (int i = 0; i < slice; i++) mats[i] = _filler;
            mats[slice] = material;
            return mats;
        }

        private static void StandIn(MeshRenderer r)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = "BendyVR_MovableVisual";
            UnityEngine.Object.Destroy(go.GetComponent<Collider>());
            var b = r.bounds;
            float d = Mathf.Min(b.size.x, Mathf.Min(b.size.y, b.size.z));
            float h = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
            go.transform.position = b.center;
            go.transform.localScale = new Vector3(d, h * 0.5f, d);
            go.GetComponent<MeshRenderer>().material.color = new Color(0.72f, 0.6f, 0.36f);
            go.transform.SetParent(r.transform.parent, true);
        }
    }
}
