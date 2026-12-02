using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Chapters 4 and 5, made hands-on where the game left only a trigger press. Each scene is scanned once as it
    /// loads, and every interaction found is given to the system that works it by hand:
    /// <list type="bullet">
    /// <item>desk drawers and the toilet's tank lid slide (<see cref="VRSlides"/>);</item>
    /// <item>the chute's handbrakes pull back like levers (<see cref="VRLevers"/>);</item>
    /// <item>cardboard box flaps and the abyss exit door swing on their hinges (<see cref="VRHingedLids"/>);</item>
    /// <item>the ink machine's heart answers a touch (<see cref="VRTouchables"/>);</item>
    /// <item>one-off actions with no moving part of their own run when you take hold of the thing (below): the bridge
    /// railing, the spoon, the film reel, the archive's books, the carts, the fairground games, the strongman hammer and
    /// the bacon soup launcher, the cans of soup to throw and the pipe puzzle's sockets.</item>
    /// </list>
    /// Anything the game only shows in a cutscene keeps its trigger.
    /// </summary>
    internal static class VRLaterChapters
    {
        private const float GripReachMetres = 0.12f;

        private static readonly Dictionary<IntPtr, Interactable> GripOperated = new Dictionary<IntPtr, Interactable>();
        public static bool AllowInteract { get; private set; }

        /// <summary>The hand that last took hold of something here (a carnival game's item goes in it).</summary>
        public static Hand LastHand { get; private set; } = Hand.Right;

        // Interactions replaced by handling the thing itself: neither trigger nor grip runs them.
        private static readonly HashSet<IntPtr> Blocked = new HashSet<IntPtr>();
        public static bool IsBlocked(Interactable i) => i != null && Blocked.Contains(i.Pointer);

        /// <summary>Neither trigger nor grip runs this; something else does, its own way.</summary>
        public static void Block(Interactable i) { if (i != null) Blocked.Add(i.Pointer); }

        public static void SetLastHand(Hand h) => LastHand = h;

        // Taken hold of up close, or by pointing at them and gripping (the carnival's rifle and hammer).
        private static readonly string[] FarGripNames = { "GunTrigger", "Hammer_trigger" };
        private const float ItemRadiusMetres = 0.15f; // how close to the item lying by the booth a hand must come
        private const float AimItemMetres = 0.05f;   // and how close a pointing line passes its shape
        private const float ItemAimReachMetres = 2f; // from how far: a big hammer pointed at vaguely from across the fair was taken

        // Opened by walking up to them (the trigger still works on them too).
        private static readonly List<Interactable> AutoOpen = new List<Interactable>();
        private const float AutoOpenMetres = 1.5f;

        // Taken hold of by pointing at them and gripping, from a little way off; the trigger still works on them too.
        private static readonly List<Interactable> AimGrip = new List<Interactable>();
        private const float AimReachMetres = 4f;
        private const float AimSlackMetres = 0.15f;
        public static bool IsGripOperated(Interactable i) => i != null && GripOperated.ContainsKey(i.Pointer);

        // Grip-operated by name, where nothing else tells them apart.
        private static readonly string[] GripNames =
        {
            "Interactable_BaconSoupProjectile", "GunTrigger", "Hammer_trigger",
        };

        public static void OnSceneLoaded(UnityEngine.SceneManagement.Scene scene)
        {
            if (!scene.IsValid()) return;
            int slides = 0, hinges = 0, levers = 0, grips = 0, touch = 0;
            try
            {
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var d in root.GetComponentsInChildren<InteractableDrawer>(true)) { VRSlides.AddDrawer(d); slides++; }
                    foreach (var t in root.GetComponentsInChildren<CH5Toilet>(true)) { VRSlides.AddToiletLid(t); slides++; }
                    foreach (var b in root.GetComponentsInChildren<CH5ChuteBrakes>(true))
                        if (b.m_Handbrake != null && VRLevers.AddTurning(b, b.m_Handbrake, Vector3.right, 50f, repeats: true, triggerToo: true) /* pulled once per stretch of the boat's slide; the trigger works it too */) levers++;
                    foreach (var v in root.GetComponentsInChildren<CH5Vault>(true))
                        if (v.m_Box != null) VaultBoxes.Add(v.m_Box.Pointer);
                    foreach (var box in root.GetComponentsInChildren<CH5CardboardBox>(true))
                    {
                        // The vault's glowing box: a tap opens it, as a press did, and its cutscene plays.
                        if (VaultBoxes.Contains(box.Pointer) && box.m_Interactable != null) { VRTouchables.Add(box.m_Interactable, byShape: true); touch++; }
                        else hinges += AddBox(box);
                    }
                    // The abyss exit door, once the cart ride is over: it opens as you walk up to it.
                    foreach (var a in root.GetComponentsInChildren<CH4AbyssController>(true))
                        if (a.m_ExitDoor != null && !AutoOpen.Exists(x => x.Pointer == a.m_ExitDoor.Pointer)) { AutoOpen.Add(a.m_ExitDoor); hinges++; }
                    foreach (var g in root.GetComponentsInChildren<CH5GiantInkMachine>(true))
                        foreach (var i in ((Component)g).GetComponentsInChildren<InteractableAudio>(true))
                            if (((Component)i).name == "Heart") { VRTouchables.Add(i, byShape: true); touch++; }

                    // The bridge railing you climb out by after the cart breaks down: often out of arm's reach from the
                    // cart, so pointing at it and gripping works too, and so does the trigger.
                    foreach (var m in root.GetComponentsInChildren<CH4BridgeMachine>(true))
                        if (m.m_Railing != null && !AimGrip.Exists(x => x.Pointer == m.m_Railing.Pointer)) { AimGrip.Add(m.m_Railing); grips++; }
                    foreach (var s in root.GetComponentsInChildren<CH5Safehouse>(true)) grips += Grip(s.m_Spoon);
                    // The end reel: shown in front of you by its station, as if carried, and pushed into place by hand.
                    foreach (var r in root.GetComponentsInChildren<CH5ReelStation>(true))
                        if (r.m_EmptyReel != null && r.m_Reel != null)
                        {
                            var station = r;
                            VRItemDock.AddCarried(r.m_Reel, r.m_EmptyReel, r.m_Reel, () =>
                            {
                                try { return station.m_EmptyReel != null && station.m_EmptyReel.Active && ((Component)station.m_EmptyReel).gameObject.activeInHierarchy; }
                                catch { return false; }
                            });
                            grips++;
                        }
                    foreach (var w in root.GetComponentsInChildren<BaconSoupWeapon>(true)) grips += AddCan(w); // soup cans to throw
                    foreach (var w in root.GetComponentsInChildren<ThrowWeapon>(true)) grips += ShelfCan(w); // and the ones that come back
                    // The rifle and ball games are switched off for now (testing the hammer on its own): their starts do nothing.
                    foreach (var mg in root.GetComponentsInChildren<WinnableMiniGameBaseController>(true))
                        if (!VRCarnival.Enabled(mg) && mg.m_InteractGameStart != null) Block(mg.m_InteractGameStart);
                    foreach (var i in root.GetComponentsInChildren<Interactable>(true))
                    {
                        string n = ((Component)i).name;
                        // The archive's books open the secret passage: a tap pushes one in.
                        if (n.StartsWith("Interactable_Book_")) { VRTouchables.Add(i, byShape: true); touch++; continue; }
                        foreach (var g in GripNames)
                            if (n.StartsWith(g)) { grips += Grip(i); break; }
                    }
                }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Chapter 4/5 interactions: {e.Message}"); }
            if (slides + hinges + levers + grips + touch > 0)
                ModLog.Msg($"[VR] Hands-on: {slides} sliding, {hinges} hinged, {levers} levers, {grips} taken hold of, {touch} touched ({scene.name}).");
        }

        private static readonly HashSet<IntPtr> VaultBoxes = new HashSet<IntPtr>();

        // Running is a little quicker than the game's own in every chapter: a headset makes the levels feel long on foot.
        private const float RunBoost = 1.3f;
        private static IntPtr _runPlayer;
        private static float _boosted;

        public static void KeepRunSpeed()
        {
            try
            {
                var p = GameManager.Instance != null ? GameManager.Instance.Player : null;
                // Once per player, and again if the game sets its speed afresh: the game's own times the boost.
                if (p == null || (p.Pointer == _runPlayer && Mathf.Approximately(p.m_OriginRunSpeed, _boosted))) return;
                _runPlayer = p.Pointer;
                bool atBase = Mathf.Approximately(p.m_RunSpeed, p.m_OriginRunSpeed);
                p.m_OriginRunSpeed *= RunBoost;
                _boosted = p.m_OriginRunSpeed;
                if (atBase) p.m_RunSpeed = p.m_OriginRunSpeed; // not while slowed by ink: the game puts it back from the origin value
                ModLog.Msg($"[VR] Running speed {p.m_OriginRunSpeed:F1} (the game's x{RunBoost}).");
            }
            catch { /* no player yet */ }
        }

        /// <summary>Both flaps of an openable box: either one lifted opens the box, and the game swings the other.</summary>
        private static int AddBox(CH5CardboardBox box)
        {
            var i = box.m_Interactable;
            if (i == null) return 0;
            int n = 0;
            Func<bool> usable = () => { try { return box != null && box.m_IsActive; } catch { return false; } };
            if (box.m_LidLeft != null && VRHingedLids.RegisterHinge(i, box.m_LidLeft, i.Pointer, Vector3.right, -1f, 125f, usable)) n++;
            if (box.m_LidRight != null && VRHingedLids.RegisterHinge(i, box.m_LidRight, box.m_LidRight.Pointer, Vector3.right, 1f, 125f, usable)) n++;
            return n;
        }

        /// <summary>
        /// An empty soup can to throw: picked up and thrown like any loose prop. When it lands it does what the
        /// game's thrown can does: it bursts and the noise draws the searchers.
        /// </summary>
        /// <summary>A soup can the game made or put back after the level loaded: thrown by hand like the first.</summary>
        public static void AddCanLater(BaconSoupWeapon can)
        {
            if (can == null) return;
            VRRegularInteractables.Forget(((Component)can).transform); // a respawned can starts afresh
            AddCan(can);
        }

        // A can put in a shelf can's place, and that shelf can (put back by the game once this one is thrown).
        private static readonly Dictionary<IntPtr, ThrowWeapon> ShelfOf = new Dictionary<IntPtr, ThrowWeapon>();
        private static readonly HashSet<IntPtr> Swapped = new HashSet<IntPtr>();

        /// <summary>
        /// A soup can the game puts on a shelf, and puts back after it is thrown. The game's own pick-up made it a
        /// weapon in the hand, needing the trigger to take and to throw; instead a thrown can (the same one the game
        /// throws) lies in its place, taken and thrown by hand. Once it is thrown the game puts a fresh one back.
        /// </summary>
        public static int ShelfCan(ThrowWeapon w)
        {
            try
            {
                if (w == null || Swapped.Contains(w.Pointer)) return 0;
                var go = ((Component)w).gameObject;
                if (!go.scene.IsValid() || !go.activeInHierarchy || w.m_ThrowObject == null || w.m_Interaction == null) return 0;
                if (!((Component)w.m_Interaction).gameObject.activeInHierarchy) return 0; // the one in the player's hand
                var t = ((Component)w).transform;
                var made = UnityEngine.Object.Instantiate(((Component)w.m_ThrowObject).gameObject, t.position, t.rotation);
                var can = made.GetComponent<BaconSoupWeapon>();
                if (can == null) { UnityEngine.Object.Destroy(made); return 0; }
                Swapped.Add(w.Pointer);
                // The game's own set-up of a thrown can (it does this as it throws one): what it is, and its sounds.
                try { can.Initialize(w.m_WeaponInfo, Vector3.zero, true); }
                catch (Exception e) { ModLog.Warning($"[VR] Shelf soup can set-up: {e.Message}"); }
                try { if (w.m_Respawner != null) can.SetRespawner(w.m_Respawner); } catch { }
                if (can.m_RigidBody != null) { can.m_RigidBody.isKinematic = true; can.m_RigidBody.velocity = Vector3.zero; }
                ShelfOf[((Component)can).transform.Pointer] = w;
                go.SetActive(false); // the shelf can, out of the way until this one is thrown
                AddCan(can);
                VRRegularInteractables.StillUntilGrabbed(((Component)can).transform);
                return 1;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Shelf soup can: {e.Message}"); return 0; }
        }

        /// <summary>A can from a shelf was thrown: the game puts a fresh one there (when it is not being looked at).</summary>
        private static void ShelfCanThrown(Transform can)
        {
            if (can == null || !ShelfOf.TryGetValue(can.Pointer, out var w)) return;
            ShelfOf.Remove(can.Pointer);
            try
            {
                var spawner = w.m_Respawner;
                Swapped.Remove(w.Pointer);
                try { w.Dispose(); } catch { UnityEngine.Object.Destroy(((Component)w).gameObject); }
                bool again = spawner != null && spawner.m_IsRespawner;
                if (again) spawner.Respawn();
            }
            catch (Exception e) { ModLog.Warning($"[VR] Shelf soup can back: {e.Message}"); }
        }

        private const float CanThrowBoost = 1.25f; // a little easier to throw a long way

        /// <summary>
        /// The can's own landing sound, played where it bursts. Its sound player is part of the can and is switched
        /// off with it as it bursts, so a short-lived player of its own, set up the same way, plays it instead.
        /// </summary>
        public static void CanLandSound(BaconSoupWeapon can)
        {
            try
            {
                S13Audio.S13ObjectComplex land = null;
                foreach (var o in ((Component)can).GetComponentsInChildren<S13Audio.S13ObjectComplex>(true))
                    if (((Component)o).name.Contains("land")) { land = o; break; }
                var clips = land != null ? land.audioClips : null;
                if (clips == null || clips.Length == 0) return;
                var clip = clips[UnityEngine.Random.Range(0, clips.Length)];
                if (clip == null) return;
                var go = new GameObject("BendyVR_CanLand");
                go.transform.position = ((Component)can).transform.position;
                var a = go.AddComponent<AudioSource>();
                var like = land.rolloffTemplate;
                if (like != null)
                {
                    a.outputAudioMixerGroup = like.outputAudioMixerGroup;
                    a.spatialBlend = like.spatialBlend;
                    a.rolloffMode = like.rolloffMode;
                    a.minDistance = like.minDistance;
                    a.maxDistance = like.maxDistance;
                    a.volume = like.volume;
                    a.dopplerLevel = 0f;
                    if (like.rolloffMode == AudioRolloffMode.Custom)
                        a.SetCustomCurve(AudioSourceCurveType.CustomRolloff, like.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
                }
                else { a.spatialBlend = 1f; a.maxDistance = 30f * VRRig.WorldScale; }
                if (land.enableRandomPitch) a.pitch = UnityEngine.Random.Range(0.92f, 1.08f);
                a.clip = clip;
                a.Play();
                UnityEngine.Object.Destroy(go, clip.length / Mathf.Max(0.5f, a.pitch) + 0.2f);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Can landing sound: {e.Message}"); }
        }

        private static int AddCan(BaconSoupWeapon can)
        {
            try
            {
                foreach (var i in ((Component)can).GetComponentsInChildren<Interactable>(true)) Blocked.Add(i.Pointer);
                try { can.m_CanHitPlayer = false; } catch { }
                // The game pulls its thrown cans down harder than the world does (a short arc ahead of the camera);
                // thrown by hand it is an ordinary can.
                foreach (var gm in ((Component)can).GetComponentsInChildren<Behaviour>(true))
                    if (gm.GetIl2CppType().Name == "GravityModifier") gm.enabled = false;
                var t = ((Component)can).transform;
                VRRegularInteractables.RegisterObject(t, quiet: true);
                VRRegularInteractables.OnReleased(t, () =>
                {
                    try
                    {
                        var body = can.m_RigidBody;
                        if (body != null)
                        {
                            body.isKinematic = false; // the game's own landing: burst, sound, noise
                            body.useGravity = true;
                            body.velocity *= CanThrowBoost;
                        }
                        ShelfCanThrown(((Component)can).transform);
                    }
                    catch { /* gone */ }
                });
                return 1;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Soup can: {e.Message}"); return 0; }
        }

        private static int Grip(Interactable i)
        {
            if (i == null || GripOperated.ContainsKey(i.Pointer)) return 0;
            if (BendyVR.Patches.InteractionSource.IsPhysical(i)) return 0; // already worked by hand some other way
            GripOperated[i.Pointer] = i;
            return 1;
        }

        public static void OnSceneUnloaded()
        {
            var dead = new List<IntPtr>();
            foreach (var kv in GripOperated)
            {
                bool alive;
                try { alive = kv.Value != null && ((Component)kv.Value).gameObject != null; } catch { alive = false; }
                if (!alive) dead.Add(kv.Key);
            }
            foreach (var k in dead) GripOperated.Remove(k);
            AimGrip.RemoveAll(i => { try { return i == null || ((Component)i).gameObject == null; } catch { return true; } });
            AutoOpen.RemoveAll(i => { try { return i == null || ((Component)i).gameObject == null; } catch { return true; } });
            Blocked.Clear(); // each level's cans are found again when it loads
            ShelfOf.Clear();
            Swapped.Clear();
        }

        // ------------------------------------------------------------------ taking hold of a thing works it

        public static void Update()
        {
            if (AutoOpen.Count > 0 && VRRig.Mode == RigMode.Game) CheckAutoOpen();
            if ((GripOperated.Count == 0 && AimGrip.Count == 0) || VRRig.Mode != RigMode.Game || VRUI.LaserActive) return;
            float reach = GripReachMetres * VRRig.WorldScale;
            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var s = VRInput.Get(hand);
                if (!s.GripDown || !s.PoseValid || !Free(hand)) continue;
                var palm = VRHandPhysics.Palm(hand);
                Interactable best = null; float bestD = reach * reach;
                foreach (var i in GripOperated.Values)
                {
                    try
                    {
                        if (i == null || !i.Active || !((Component)i).gameObject.activeInHierarchy) continue;
                        float d = Distance(i, palm);
                        if (d < bestD) { bestD = d; best = i; }
                    }
                    catch { /* destroyed */ }
                }
                _how = best != null ? $"reached ({Mathf.Sqrt(bestD) / VRRig.WorldScale:F2} m)" : "";
                if (best == null)
                {
                    // Lit up by this hand's pointing (the hammer): a grip takes it, as the light says it can.
                    var lit = BendyVR.Patches.InteractionSource.LitFor(hand);
                    if (lit != null && IsFarGrip(lit) && lit.Active && GripOperated.ContainsKey(lit.Pointer)) { best = lit; _how = "lit up by pointing"; }
                }
                if (best == null) { best = Aimed(hand); _how = "pointed at"; }
                if (best != null) Operate(best, hand);
            }
        }

        private static string _how = "";
        private static float _nextAutoCheck;
        private static readonly Dictionary<IntPtr, float> NextTry = new Dictionary<IntPtr, float>();

        /// <summary>A door that opens as you come to it: the game's own opening, once, when it is ready.</summary>
        private static void CheckAutoOpen()
        {
            if (Time.unscaledTime < _nextAutoCheck || VRRig.Head == null) return;
            _nextAutoCheck = Time.unscaledTime + 0.2f;
            float reach = AutoOpenMetres * VRRig.WorldScale;
            var head = VRRig.Head.position;
            for (int k = AutoOpen.Count - 1; k >= 0; k--)
            {
                var i = AutoOpen[k];
                try
                {
                    if (i == null) { AutoOpen.RemoveAt(k); continue; }
                    if (!i.Active || !((Component)i).gameObject.activeInHierarchy) continue;
                    float best = float.MaxValue;
                    foreach (var c in ((Component)i).GetComponentsInChildren<Collider>())
                        if (c.enabled) best = Mathf.Min(best, c.bounds.SqrDistance(head));
                    if (best == float.MaxValue)
                        foreach (var r in ((Component)i).GetComponentsInChildren<Renderer>())
                            if (r.enabled) best = Mathf.Min(best, r.bounds.SqrDistance(head));
                    if (best > reach * reach) continue;
                    // Tried again every couple of seconds while you stand there: before the ride it is not listening
                    // yet, and once it has opened the game switches it off.
                    if (NextTry.TryGetValue(i.Pointer, out float next) && Time.unscaledTime < next) continue;
                    NextTry[i.Pointer] = Time.unscaledTime + 2f;
                    AllowInteract = true;
                    try { i.Interact(); }
                    catch (Exception e) { ModLog.Warning($"[VR] Door: {e.Message}"); }
                    finally { AllowInteract = false; }
                }
                catch { AutoOpen.RemoveAt(k); }
            }
        }

        private static bool IsFarGrip(Interactable i)
        {
            try { var n = ((Component)i).name; foreach (var f in FarGripNames) if (n.StartsWith(f)) return true; } catch { }
            return false;
        }

        /// <summary>One of the things taken by pointing, that this hand points at.</summary>
        private static Interactable Aimed(Hand hand)
        {
            VRHands.GetPointer(hand, out var origin, out var rot);
            var dir = rot * Vector3.forward;
            float ws = VRRig.WorldScale;
            Interactable best = null; float bestOff = float.MaxValue;
            var candidates = new List<Interactable>(AimGrip);
            foreach (var g in GripOperated.Values)
            {
                try { var n = ((Component)g).name; foreach (var f in FarGripNames) if (n.StartsWith(f)) { candidates.Add(g); break; } } catch { }
            }
            foreach (var i in candidates)
            {
                try
                {
                    if (i == null || !i.Active || !((Component)i).gameObject.activeInHierarchy) continue;
                    if (IsFarGrip(i)) continue; // taken only by reaching for it where it lies, never by pointing
                    if (IsFarGrip(i))
                    {
                        // Pointed at the item itself on its counter, with nothing solid in the way.
                        // Any part of the item, head to handle.
                        if (!VRCarnival.ItemBounds(i, out var whole)) continue;
                        whole.Expand(AimItemMetres * ws);
                        if (!whole.IntersectRay(new Ray(origin, dir), out float along) || along > ItemAimReachMetres * ws || along >= bestOff) continue;
                        // Something solid well before it (a wall) is in the way; the booth's own counter and frame
                        // right by the item are not.
                        float clear = along - 1f * ws;
                        if (clear > 0f && Physics.Raycast(origin, dir, out var block, clear, VRHandPhysics.WorldMask, QueryTriggerInteraction.Ignore)) continue;
                        bestOff = along; best = i;
                        continue;
                    }
                    // Only what it shows (its trigger volume can be far bigger), and only with nothing solid in the way.
                    foreach (var r in ((Component)i).GetComponentsInChildren<Renderer>())
                    {
                        if (!r.enabled) continue;
                        var b = r.bounds;
                        b.Expand(AimSlackMetres * ws);
                        if (!b.IntersectRay(new Ray(origin, dir), out float dist) || dist > AimReachMetres * ws || dist >= bestOff) continue;
                        if (Physics.Raycast(origin, dir, out var wall, dist, VRHandPhysics.WorldMask, QueryTriggerInteraction.Ignore)
                            && !wall.collider.transform.IsChildOf(((Component)i).transform)) continue;
                        bestOff = dist; best = i;
                    }
                }
                catch { /* gone */ }
            }
            return best;
        }

        /// <summary>From the hand to the thing's own shape: its colliders, else what it draws.</summary>
        private static float Distance(Interactable i, Vector3 palm)
        {
            float best = float.MaxValue;
            var c = (Component)i;
            if (IsFarGrip(i))
            {
                // The carnival's rifle and hammer: their start is a large invisible volume and the booth around it;
                // only the item itself, where it lies on the counter, counts.
                if (!VRCarnival.ItemDistance(i, palm, out float away)) return float.MaxValue;
                float d = Mathf.Max(0f, away - ItemRadiusMetres * VRRig.WorldScale);
                return d * d;
            }
            foreach (var col in c.GetComponentsInChildren<Collider>())
                if (col.enabled) best = Mathf.Min(best, col.bounds.SqrDistance(palm));
            if (best < float.MaxValue) return best;
            foreach (var r in c.GetComponentsInChildren<Renderer>())
                if (r.enabled) best = Mathf.Min(best, r.bounds.SqrDistance(palm));
            return best;
        }

        private static bool Free(Hand hand) =>
            !VRValves.IsHolding(hand) && !VRHingedLids.IsHolding(hand) && !VRRegularInteractables.IsHolding(hand)
            && !VRItemDock.IsHolding(hand) && !VRLevers.IsHolding(hand) && !VRDoors.IsHolding(hand) && !VRDarts.IsHolding(hand)
            && !VRWeapon.BlocksHand(hand) && !VRSlides.IsHolding(hand);

        private static void Operate(Interactable i, Hand hand)
        {
            LastHand = hand;
            try { VRInput.Haptic(hand, 0.06f, 0.8f); } catch { /* no headset */ }
            AllowInteract = true;
            try { i.Interact(); }
            catch (Exception e) { ModLog.Warning($"[VR] Hands-on: {e.Message}"); }
            finally { AllowInteract = false; }
        }

        internal static int GripCount => GripOperated.Count;

        /// <summary>For tests: what a gripping hand here would take (within reach), if anything.</summary>
        internal static string DebugReach(Vector3 palm)
        {
            float reach = GripReachMetres * VRRig.WorldScale;
            Interactable best = null; float bestD = reach * reach;
            foreach (var i in GripOperated.Values)
                try { if (!i.Active) continue; float d = Distance(i, palm); if (d < bestD) { bestD = d; best = i; } } catch { }
            return best != null ? ((Component)best).name : "nothing";
        }

        /// <summary>For tests: a hand reaching for this thing and gripping.</summary>
        internal static string DebugGrip(Interactable i)
        {
            if (!IsGripOperated(i)) return "not grip-operated";
            if (!i.Active) return "not ready (waiting=False)";
            Operate(i, Hand.Right);
            return "operated";
        }
    }
}
