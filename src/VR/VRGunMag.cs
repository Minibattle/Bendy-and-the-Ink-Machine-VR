using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// The gun's magazine. The top button on the hand holding the gun drops it out; reaching over your shoulder with the
    /// other hand draws a fresh one, and pushing it into the gun where the old one was refills the gun. The game's own
    /// reload never runs for a gun handled here: an empty gun just clicks. A gun the game never reloads, or one whose
    /// magazine can't be told apart on its model, keeps the game's way.
    /// </summary>
    internal static class VRGunMag
    {
        private const float InsertMetres = 0.12f;      // the magazine this close to where it goes clicks in
        private const float DropSeconds = 25f;         // a dropped magazine lies about this long
        private const int MaxLoose = 4;                // and no more than this many lie about at once
        private const float PickUpMetres = 0.13f;      // a loose magazine this close to a gripping hand is picked up
        private const float ThrowBoost = 1.2f;
        private const int Samples = 6;

        /// <summary>A magazine out of the gun and off the hand: it falls, bounces, can be picked up again.</summary>
        private sealed class Loose
        {
            public GameObject Go;
            public Rigidbody Body;
            public int Rounds;
            public float Until;
        }
        private static readonly List<Loose> LooseMags = new List<Loose>();
        private static int _heldRounds;
        private static readonly Vector3[] HeldPos = new Vector3[Samples];
        private static readonly float[] HeldTime = new float[Samples];
        private static int _heldCount, _heldNext;
        private static Quaternion _heldRot, _heldPrevRot;
        private static float _heldDt;
        private static bool _nearWell;
        private static Vector3 _wellLast;
        private static bool _wellKnown;

        /// <summary>The tommy gun's drum, in the gun's own space: a disc under the receiver.</summary>
        internal static readonly Vector3 TommyDrumCentre = new Vector3(-0.30f, 0.305f, 0.35f);

        private static GunWeapon _gun;
        private static Transform _gunT, _meshT;
        private static MeshFilter _filter;
        private static Mesh _full, _empty, _drum;
        private static Material[] _materials;
        private static Vector3 _wellGun, _drumMesh, _barrelMesh, _upMesh;

        private static GameObject _held;
        private static int _heldHand = -1;

        public static bool MagIn { get; private set; } = true;
        public static bool Active => _gun != null && _drum != null;
        public static bool Manages(GunWeapon gun) => Active && gun != null && gun.Pointer == _gun.Pointer;
        public static bool IsHolding(Hand hand) => _held != null && _heldHand == (int)hand;

        // ------------------------------------------------------------------ the gun coming out and going away

        public static void Begin(GunWeapon gun, Transform meshT)
        {
            if (_gun != null && _gun.Pointer == gun.Pointer && _meshT == meshT) return;
            End();
            _gun = gun;
            _gunT = ((Component)gun).transform;
            _meshT = meshT;
            try { Split(gun); }
            catch (Exception e) { ModLog.Warning($"[VR] Gun magazine: {e.Message}"); _drum = null; }
            if (!Active) return;
            MagIn = true;
            if (gun.m_ClipCount <= 0) Fill(gun.m_ClipMax); // it comes loaded
        }

        public static void End()
        {
            DropHeld(false);
            ClearLoose();
            try { if (_filter != null && _full != null) _filter.sharedMesh = _full; } catch { /* gone */ }
            _gun = null;
            _gunT = _meshT = null;
            _filter = null;
            _full = _empty = _drum = null;
        }

        /// <summary>
        /// Splits the gun's model into the gun without its magazine and the magazine alone. Only a gun whose magazine
        /// is known is split: the tommy gun's drum is the triangles of its disc.
        /// </summary>
        private static void Split(GunWeapon gun)
        {
            _drum = null;
            if (gun.m_ClipMax <= 0 || !gun.name.Contains("TommyGun")) return;
            _filter = _meshT.GetComponent<MeshFilter>();
            var renderer = _meshT.GetComponent<MeshRenderer>();
            if (_filter == null || renderer == null || _filter.sharedMesh == null || !_filter.sharedMesh.isReadable) return;
            _full = _filter.sharedMesh;
            _materials = renderer.sharedMaterials;
            _wellGun = TommyDrumCentre;

            var verts = _full.vertices;
            var inDrum = new bool[verts.Length];
            for (int i = 0; i < verts.Length; i++)
            {
                var g = _gunT.InverseTransformPoint(_meshT.TransformPoint(verts[i]));
                // The disc's two faces; the receiver above it has a ring of its own at 0.40, which is not the drum.
                inDrum[i] = g.z > 0.24f && g.z < 0.46f && Mathf.Abs(g.z - 0.40f) > 0.02f
                            && g.x > -0.70f && g.x < 0.10f && g.y > -0.10f && g.y < 0.70f;
            }

            int subs = _full.subMeshCount;
            var keep = new List<int>[subs];
            var drum = new List<int>[subs];
            int drumCount = 0;
            for (int s = 0; s < subs; s++)
            {
                keep[s] = new List<int>(); drum[s] = new List<int>();
                var tris = _full.GetTriangles(s);
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    bool d = inDrum[tris[t]] && inDrum[tris[t + 1]] && inDrum[tris[t + 2]];
                    var list = d ? drum[s] : keep[s];
                    list.Add(tris[t]); list.Add(tris[t + 1]); list.Add(tris[t + 2]);
                    if (d) drumCount++;
                }
            }
            if (drumCount == 0) return;

            _empty = Copy(_full, keep, "BendyVR_GunNoMagazine", false);
            _drum = Copy(_full, drum, "BendyVR_GunMagazine", true);
            _drumMesh = _meshT.InverseTransformPoint(_gunT.TransformPoint(_wellGun));
            var forward = Vector3.forward;
            try { if (gun.m_Bullets != null) forward = _gunT.InverseTransformDirection(((Component)gun.m_Bullets).transform.forward); } catch { }
            _barrelMesh = _meshT.InverseTransformDirection(_gunT.TransformDirection(forward)).normalized;
            _upMesh = Vector3.ProjectOnPlane(_meshT.InverseTransformDirection(_gunT.up), _barrelMesh).normalized;
            ModLog.Msg($"[VR] Gun magazine ready: {drumCount} triangles of drum.");
        }

        /// <summary>A copy of the mesh with only these triangles; packed down to the vertices they use when asked.</summary>
        private static Mesh Copy(Mesh source, List<int>[] tris, string name, bool pack)
        {
            var verts = source.vertices;
            var normals = source.normals;
            var uv = source.uv;
            var tangents = source.tangents;
            var colors = source.colors;
            var map = new int[verts.Length];
            for (int i = 0; i < map.Length; i++) map[i] = pack ? -1 : i;
            var used = new List<int>();
            if (pack)
                foreach (var list in tris)
                    foreach (var i in list)
                        if (map[i] < 0) { map[i] = used.Count; used.Add(i); }
            int n = pack ? used.Count : verts.Length;
            Vector3[] v = new Vector3[n], no = normals.Length == verts.Length ? new Vector3[n] : null;
            Vector2[] u = uv.Length == verts.Length ? new Vector2[n] : null;
            Vector4[] ta = tangents.Length == verts.Length ? new Vector4[n] : null;
            Color[] co = colors.Length == verts.Length ? new Color[n] : null;
            for (int k = 0; k < n; k++)
            {
                int i = pack ? used[k] : k;
                v[k] = verts[i];
                if (no != null) no[k] = normals[i];
                if (u != null) u[k] = uv[i];
                if (ta != null) ta[k] = tangents[i];
                if (co != null) co[k] = colors[i];
            }
            var m = new Mesh { name = name, hideFlags = HideFlags.DontUnloadUnusedAsset };
            m.vertices = v;
            if (no != null) m.normals = no;
            if (u != null) m.uv = u;
            if (ta != null) m.tangents = ta;
            if (co != null) m.colors = co;
            m.subMeshCount = tris.Length;
            for (int s = 0; s < tris.Length; s++)
            {
                var arr = new int[tris[s].Count];
                for (int i = 0; i < arr.Length; i++) arr[i] = map[tris[s][i]];
                m.SetTriangles(arr, s);
            }
            m.RecalculateBounds();
            return m;
        }

        private static void Fill(int rounds)
        {
            try
            {
                _gun.m_ClipCount = Mathf.Clamp(rounds, 0, _gun.m_ClipMax);
                _gun.m_ReloadCount = 0;
                _gun.m_IsReloading = false;
            }
            catch { /* gone */ }
        }

        // ------------------------------------------------------------------ out, and back in

        /// <summary>The top button: the magazine drops out of the gun, which is then empty.</summary>
        public static void Eject(Hand hand)
        {
            if (!Active || !MagIn) return;
            MagIn = false;
            int left = 0;
            try { left = Mathf.Max(0, _gun.m_ClipCount); _gun.m_ClipCount = 0; } catch { }
            _filter.sharedMesh = _empty;
            var push = -(_meshT.rotation * _upMesh) * (0.8f * VRRig.WorldScale); // out of the bottom of the gun
            Drop(MakeMagazine("BendyVR_DroppedMagazine"), _gunT.TransformPoint(_wellGun), _meshT.rotation, WellVelocity() + push, Vector3.zero, left);
            Sound("Audio/SFX/Gun/SFX_Ink_Gun_Empty");
            VRInput.Haptic(hand, 0.05f, 0.7f);
        }

        /// <summary>The other hand reaching over the shoulder while the gun is held: a fresh magazine.</summary>
        public static bool TakeMag(Hand hand)
        {
            if (!Active || _held != null) return false;
            Hold(MakeMagazine("BendyVR_HeldMagazine"), hand, _gun.m_ClipMax);
            return true;
        }

        private static void Hold(GameObject mag, Hand hand, int rounds)
        {
            _held = mag;
            _heldHand = (int)hand;
            _heldRounds = rounds;
            _heldCount = _heldNext = 0;
            _heldDt = 0f;
            _nearWell = false;
            VRHands.SetHidden(hand, true);
            VRInput.Haptic(hand, 0.04f, 0.6f);
            HoldAt(hand);
            _heldRot = _heldPrevRot = _held.transform.rotation;
        }

        private static GameObject MakeMagazine(string name)
        {
            var go = new GameObject(name);
            var visual = new GameObject("Visual");
            visual.transform.SetParent(go.transform, false);
            visual.transform.localPosition = -_drumMesh;
            visual.AddComponent<MeshFilter>().sharedMesh = _drum;
            var r = visual.AddComponent<MeshRenderer>();
            r.sharedMaterials = _materials;
            go.transform.localScale = _meshT.lossyScale;
            return go;
        }

        /// <summary>In the hand as it would sit in a gun held by that hand, so it slots straight in.</summary>
        private static void HoldAt(Hand hand)
        {
            VRHands.GetPointer(hand, out _, out var rot);
            var meshRot = Quaternion.LookRotation(rot * Vector3.forward, rot * Vector3.up) * Quaternion.Inverse(Quaternion.LookRotation(_barrelMesh, _upMesh));
            _held.transform.SetPositionAndRotation(VRHandPhysics.Palm(hand), meshRot);
        }

        private static void Insert(Hand hand)
        {
            UnityEngine.Object.Destroy(_held);
            _held = null;
            VRHands.SetHidden(hand, false);
            _heldHand = -1;
            MagIn = true;
            _filter.sharedMesh = _full;
            Fill(_heldRounds);
            Sound("Audio/SFX/Gun/SFX_Ink_Gun_Reload");
            VRInput.Haptic(hand, 0.08f, 0.9f);
            if (VRWeapon.GunHeld) VRInput.Haptic(VRWeapon.GunHand, 0.08f, 0.9f);
        }

        private static void DropHeld(bool fall)
        {
            if (_held == null) return;
            if (_heldHand >= 0) VRHands.SetHidden((Hand)_heldHand, false);
            if (fall)
            {
                var velocity = Vector3.zero;
                if (_heldCount >= 2)
                {
                    int newest = (_heldNext + Samples - 1) % Samples;
                    int oldest = _heldCount < Samples ? 0 : _heldNext;
                    float span = HeldTime[newest] - HeldTime[oldest];
                    if (span > 1e-3f) velocity = (HeldPos[newest] - HeldPos[oldest]) / span;
                }
                var spin = Vector3.zero;
                if (_heldDt > 1e-4f)
                {
                    (_heldRot * Quaternion.Inverse(_heldPrevRot)).ToAngleAxis(out float deg, out var axis);
                    if (deg > 180f) deg -= 360f;
                    if (!float.IsNaN(axis.x) && !float.IsInfinity(axis.x)) spin = Vector3.ClampMagnitude(axis * (deg * Mathf.Deg2Rad / _heldDt), 20f);
                }
                velocity = Vector3.ClampMagnitude(velocity * ThrowBoost, 15f * VRRig.WorldScale);
                Drop(_held, _held.transform.position, _held.transform.rotation, velocity, spin, _heldRounds);
                if (_heldHand >= 0) VRInput.Haptic((Hand)_heldHand, 0.02f, 0.3f);
            }
            else UnityEngine.Object.Destroy(_held);
            _held = null;
            _heldHand = -1;
        }

        /// <summary>
        /// A loose magazine falls with the world's full gravity (it is built about three times life size, so Unity's
        /// own would make it float down), bounces off things, lies a while and can be picked up again.
        /// </summary>
        private static void Drop(GameObject go, Vector3 at, Quaternion rot, Vector3 velocity, Vector3 spin, int rounds)
        {
            go.transform.SetPositionAndRotation(at, rot);
            Rigidbody body = null;
            try
            {
                var visual = go.transform.GetChild(0).gameObject;
                var col = visual.GetComponent<BoxCollider>();
                if (col == null) col = visual.AddComponent<BoxCollider>(); // fits the magazine's own mesh
                col.enabled = true;
                body = go.GetComponent<Rigidbody>();
                if (body == null) body = go.AddComponent<Rigidbody>();
                body.isKinematic = false;
                body.useGravity = true;
                body.mass = 0.6f;
                body.drag = 0.05f;
                body.angularDrag = 0.3f;
                body.interpolation = RigidbodyInterpolation.Interpolate;
                body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic; // thrown hard, it never passes through a wall
                body.velocity = velocity;
                body.angularVelocity = spin.sqrMagnitude > 1e-4f ? spin : UnityEngine.Random.insideUnitSphere * 3f;
                foreach (var pc in GameManager.Instance.Player.GetComponentsInChildren<Collider>(true))
                    Physics.IgnoreCollision(pc, col, true);
            }
            catch { /* it simply stays where it is */ }
            LooseMags.Add(new Loose { Go = go, Body = body, Rounds = rounds, Until = Time.unscaledTime + DropSeconds });
            while (LooseMags.Count > MaxLoose) { Destroy(LooseMags[0]); LooseMags.RemoveAt(0); }
        }

        private static void Destroy(Loose l)
        {
            try { if (l.Go != null) UnityEngine.Object.Destroy(l.Go); } catch { /* gone */ }
        }

        private static void ClearLoose()
        {
            foreach (var l in LooseMags) Destroy(l);
            LooseMags.Clear();
        }

        private static bool Alive(Loose l)
        {
            try { return l.Go != null && l.Go.transform != null; } catch { return false; }
        }

        /// <summary>Loose magazines: full gravity while moving, gone after a while, back in a hand that grips one.</summary>
        private static void UpdateLoose()
        {
            if (LooseMags.Count == 0) return;
            var extra = Physics.gravity * ((VRRig.WorldScale - 1f) * Time.deltaTime);
            for (int i = LooseMags.Count - 1; i >= 0; i--)
            {
                var l = LooseMags[i];
                if (!Alive(l) || Time.unscaledTime > l.Until) { Destroy(l); LooseMags.RemoveAt(i); continue; }
                try { if (l.Body != null && !l.Body.isKinematic && l.Body.velocity.sqrMagnitude >= 0.01f) l.Body.velocity += extra; }
                catch { /* gone */ }
            }
            if (_held != null || VRRig.Mode != RigMode.Game || VRUI.LaserActive) return;
            float reach = PickUpMetres * VRRig.WorldScale;
            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var s = VRInput.Get(hand);
                // Only a grip pressed while one is in reach takes it: a hand closed beforehand and moved onto it does not.
                if (!s.GripDown || !s.PoseValid || VRWeapon.BlocksHand(hand) || VRRegularInteractables.IsHolding(hand)) continue;
                var palm = VRHandPhysics.Palm(hand);
                for (int i = 0; i < LooseMags.Count; i++)
                {
                    var l = LooseMags[i];
                    if ((l.Go.transform.position - palm).sqrMagnitude > reach * reach) continue;
                    LooseMags.RemoveAt(i);
                    try { if (l.Body != null) UnityEngine.Object.Destroy(l.Body); } catch { }
                    try { var c = l.Go.GetComponentInChildren<Collider>(); if (c != null) c.enabled = false; } catch { }
                    Hold(l.Go, hand, l.Rounds);
                    return;
                }
            }
        }

        /// <summary>How fast the gun's magazine well is moving: an ejected magazine leaves with the gun's swing.</summary>
        private static Vector3 WellVelocity()
        {
            var v = Vector3.zero;
            try
            {
                var now = _gunT.TransformPoint(_wellGun);
                if (_wellKnown && Time.unscaledDeltaTime > 1e-4f) v = Vector3.ClampMagnitude((now - _wellLast) / Time.unscaledDeltaTime, 8f * VRRig.WorldScale);
            }
            catch { }
            return v;
        }

        private static void Sound(string key)
        {
            try { GameManager.Instance.AudioManager.Play(key); } catch { /* silent */ }
        }

        // ------------------------------------------------------------------ per frame

        public static void Update()
        {
            if (!Active) return;
            try { if (_gun.m_ClipCount < 0) _gun.m_ClipCount = 0; } catch { } // the game counts empty clicks below zero
            UpdateLoose();
            if (VRRig.Mode != RigMode.Game) return;
            if (_held != null)
            {
                var hand = (Hand)_heldHand;
                var s = VRInput.Get(hand);
                if (!s.Grip || !s.PoseValid) DropHeld(true);
                else
                {
                    HoldAt(hand);
                    HeldPos[_heldNext] = _held.transform.position;
                    HeldTime[_heldNext] = Time.unscaledTime;
                    _heldNext = (_heldNext + 1) % Samples;
                    _heldCount = Mathf.Min(_heldCount + 1, Samples);
                    _heldPrevRot = _heldRot;
                    _heldRot = _held.transform.rotation;
                    _heldDt = Time.unscaledDeltaTime;

                    float reach = InsertMetres * VRRig.WorldScale;
                    float d = (_held.transform.position - _gunT.TransformPoint(_wellGun)).sqrMagnitude;
                    bool ready = VRWeapon.GunHeld && !MagIn;
                    // Close to the well: a light tick in both hands, so you can feel it lining up without looking.
                    bool near = ready && d <= 4f * reach * reach;
                    if (near && !_nearWell)
                    {
                        VRInput.Haptic(hand, 0.015f, 0.35f);
                        VRInput.Haptic(VRWeapon.GunHand, 0.015f, 0.35f);
                    }
                    _nearWell = near;
                    if (ready && d <= reach * reach) Insert(hand);
                }
            }
            // An empty gun: the trigger clicks in the hand.
            if (VRWeapon.GunHeld && VRInput.Get(VRWeapon.GunHand).TriggerDown)
                try { if (_gun.m_ClipCount <= 0) VRInput.Haptic(VRWeapon.GunHand, 0.012f, 0.25f); } catch { }
            try { _wellLast = _gunT.TransformPoint(_wellGun); _wellKnown = true; } catch { _wellKnown = false; }
        }

        // ------------------------------------------------------------------ tests

        internal static string DebugState() =>
            !Active ? "not handled" : $"magazine in={MagIn} clip {_gun.m_ClipCount}/{_gun.m_ClipMax} held={(_held != null)} mesh now {_filter.sharedMesh.name} drum tris {_drum.triangles.Length / 3}";

        /// <summary>For tests: a magazine drawn into this hand and pushed into the gun.</summary>
        internal static string DebugReload(Hand hand)
        {
            if (!TakeMag(hand)) return "no magazine";
            _held.transform.position = _gunT.TransformPoint(_wellGun);
            float d = (_held.transform.position - _gunT.TransformPoint(_wellGun)).magnitude;
            Insert(hand);
            return $"inserted from {d:F2}";
        }

        /// <summary>For tests: a magazine drawn into this hand and thrown from here at this speed.</summary>
        internal static string DebugThrowMag(Hand hand, Vector3 from, Vector3 velocity)
        {
            if (!TakeMag(hand)) return "no magazine";
            _held.transform.position = from;
            _heldCount = 2; _heldNext = 0;
            HeldPos[0] = from - velocity * 0.05f; HeldTime[0] = Time.unscaledTime - 0.05f;
            HeldPos[1] = from; HeldTime[1] = Time.unscaledTime;
            _heldNext = 2;
            DropHeld(true);
            var l = LooseMags[LooseMags.Count - 1];
            return $"thrown at {l.Body.velocity.magnitude / VRRig.WorldScale:F2} m/s (asked {velocity.magnitude / VRRig.WorldScale * ThrowBoost:F2}); loose {LooseMags.Count}";
        }

        internal static Vector3 DebugLastLoose => LooseMags.Count > 0 && Alive(LooseMags[LooseMags.Count - 1]) ? LooseMags[LooseMags.Count - 1].Go.transform.position : Vector3.zero;
        internal static int DebugLooseCount => LooseMags.Count;
        internal static int DebugLastRounds => LooseMags.Count > 0 ? LooseMags[LooseMags.Count - 1].Rounds : -1;

        /// <summary>For tests: a hand picks the last loose magazine back up and pushes it into the gun.</summary>
        internal static string DebugPickUpAndInsert(Hand hand)
        {
            if (LooseMags.Count == 0) return "none loose";
            var l = LooseMags[LooseMags.Count - 1];
            LooseMags.RemoveAt(LooseMags.Count - 1);
            try { if (l.Body != null) UnityEngine.Object.Destroy(l.Body); } catch { }
            Hold(l.Go, hand, l.Rounds);
            Insert(hand);
            return $"clip now {_gun.m_ClipCount}";
        }
    }
}
