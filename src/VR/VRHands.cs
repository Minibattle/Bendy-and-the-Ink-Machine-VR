using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace BendyVR.VR
{
    /// <summary>
    /// Builds VR hands from the game's own skinned hand prop (BN_PRP_Hand_R001: a cartoon glove with
    /// thumb/index/pinky bone chains) and drives its finger bones from SteamVR skeletal curl values.
    /// The template is searched for once per scene load until found; a primitive hand is used meanwhile.
    /// </summary>
    internal static class VRHands
    {
        private static readonly string[] FingerKeys = { "thumb", "index", "middle", "ring", "pinky" };
        private static readonly float[] FingerAngles = { 70f, 90f, 70f };
        private static readonly float[] ThumbAngles = { 25f, 40f, 45f };

        private static GameObject _template;     // inactive, persistent clone source
        private static GameObject _customRight, _customLeft; // the supplied hand model, one template per side
        private static bool _custom;
        private static bool _templateIsLeft;
        private static bool _templateSearchDone;

        private static HandModel _left, _right;

        private sealed class FingerChain
        {
            public int CurlIndex;
            public Transform[] Bones;
            public Quaternion[] Bind;
            public Vector3[] Axis;   // bone-local curl axis
            public float[] MaxAngle;
            public float Last = -1;
        }

        private sealed class HandModel
        {
            public Hand Hand;
            public Transform Pivot;
            public GameObject Model;
            public bool IsGameModel;
            public bool Aligned;
            public bool Hidden;
            public Vector3 ModelFinger, ModelThumb, ModelWrist; // in pivot space at identity
            public readonly List<FingerChain> Chains = new List<FingerChain>();
        }

        // ------------------------------------------------------------------ lifecycle

        public static void Create()
        {
            _template = _customLeft = _customRight = null;
            _custom = false;
            _templateSearchDone = false;
            _left = BuildFallback(Hand.Left);
            _right = BuildFallback(Hand.Right);
        }

        /// <summary>Called on scene load. Looks for the game's hand prop until one is found.</summary>
        public static void OnSceneLoaded()
        {
            if (_template != null || _templateSearchDone) return;
            try
            {
                if (LoadCustomHands()) { /* the supplied model is used */ }
                else if (!FindTemplate()) return;
                _templateSearchDone = true;
                Replace(ref _left, Hand.Left);
                Replace(ref _right, Hand.Right);
                ModLog.Msg(_custom ? "[VR] Using the supplied hand model."
                    : $"[VR] Using game hand model '{_template.name}' (source is {(_templateIsLeft ? "left" : "right")} hand).");
            }
            catch (Exception e)
            {
                ModLog.Warning($"[VR] Hand model setup failed, keeping fallback hands: {e}");
                _templateSearchDone = true;
            }
        }

        private static bool LoadCustomHands()
        {
            if (_custom) return true;
            if (!VRCustomHand.TryBuild(out _customRight, out _customLeft)) return false;
            _custom = true;
            _template = _customRight;
            _templateSide = '?';
            _templateIsLeft = false;
            return true;
        }

        /// <summary>Developer check: builds a posed hand under any transform, without a headset.</summary>
        internal static GameObject DebugPose(Hand hand, Transform parent, float curl)
        {
            if (!LoadCustomHands()) return null;
            var m = BuildFromTemplate(hand, parent);
            if (m == null) return null;
            foreach (var c in m.Chains)
                for (int b = 0; b < c.Bones.Length; b++)
                    c.Bones[b].localRotation = c.Bind[b] * Quaternion.AngleAxis(curl * c.MaxAngle[b], c.Axis[b]);
            return m.Pivot.gameObject;
        }

        private static void Replace(ref HandModel model, Hand hand)
        {
            var built = BuildFromTemplate(hand);
            if (built == null) return;
            if (model != null && model.Pivot != null) UnityEngine.Object.Destroy(model.Pivot.gameObject);
            model = built;
        }

        // Prefabs that ship with the game in Resources, best first: Henry's own first-person rigs and weapons,
        // then other characters' gloved hands. Loading a prefab does not instantiate it.
        private static readonly string[] PlayerSources =
        {
            "gameplay/characters/player/endingplayercontroller",
            "gameplay/characters/player/playercontroller",
            "gameplay/characters/player/finalecamera",
            "gameplay/weapons/weapon_tommygun",
            "gameplay/weapons/weapon_tommygunmelt",
            "gameplay/weapons/weapon_inktool",
            "gameplay/weapons/weapon_gent",
            "gameplay/weapons/weapon_plunger",
            "gameplay/weapons/weapon_axe_new",
            "gameplay/weapons/weapon_axe",
            "gameplay/weapons/weapon_wrench",
        };

        private static readonly string[] CharacterSources =
        {
            "gameplay/characters/ai_sammylawrence",
            "gameplay/characters/ai_projectionist",
            "gameplay/characters/ai_alicea",
            "gameplay/characters/ai_lostonefighter",
            "gameplay/characters/ai_piper",
            "gameplay/characters/ai_fisher",
        };

        private sealed class Candidate
        {
            public GameObject Root;
            public SkinnedMeshRenderer Smr;
            public char Side;      // 'l', 'r' or '?'
            public float Score;
            public string Source;
        }

        private static char _templateSide = '?';
        private const string CollapsedName = "BendyVR_Collapsed";

        private static bool FindTemplate()
        {
            Candidate best = null;
            void Consider(Candidate c) { if (c != null && (best == null || c.Score > best.Score)) best = c; }

            for (int i = 0; i < PlayerSources.Length; i++) Consider(ScanPrefab(PlayerSources[i], 40f - i));
            if (best == null) Consider(ScanLoaded());
            if (best == null) for (int i = 0; i < CharacterSources.Length; i++) Consider(ScanPrefab(CharacterSources[i], -i));
            if (best == null) { ModLog.Warning("[VR] No usable hand model found in the game; using simple hands."); return false; }

            ModLog.Msg($"[VR] Hand model: '{best.Smr.name}' from {best.Source} ({SideName(best.Side)} hand).");

            var holder = new GameObject("BendyVR_HandTemplateHolder");
            holder.SetActive(false); // nothing in the clone ever wakes up
            UnityEngine.Object.DontDestroyOnLoad(holder);

            var clone = UnityEngine.Object.Instantiate(best.Root, holder.transform);
            clone.name = best.Smr.name;
            StripToMesh(clone, best.Smr.name);
            IsolateHand(clone, best.Smr.name, best.Side);
            _template = clone;
            _templateSide = best.Side;
            _templateIsLeft = best.Side == 'l';
            return true;
        }

        private static string SideName(char side) => side == 'l' ? "left" : side == 'r' ? "right" : "single";

        private static Candidate ScanPrefab(string path, float bonus)
        {
            GameObject go;
            try { go = Resources.Load<GameObject>(path); } catch { go = null; }
            if (go == null) return null;
            Candidate best = null;
            foreach (var smr in go.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var c = Evaluate(smr, go, path, bonus);
                if (c != null && (best == null || c.Score > best.Score)) best = c;
            }
            return best;
        }

        /// <summary>Hand props that are already loaded in the current scenes (e.g. BN_PRP_Hand_R001).</summary>
        private static Candidate ScanLoaded()
        {
            Candidate best = null;
            var all = Resources.FindObjectsOfTypeAll<SkinnedMeshRenderer>();
            for (int i = 0; i < all.Length; i++)
            {
                var smr = all[i];
                if (smr == null) continue;
                var c = Evaluate(smr, smr.transform.root.gameObject, "scene", 0f);
                if (c != null && (best == null || c.Score > best.Score)) best = c;
            }
            return best;
        }

        private static char SideOf(string lower)
        {
            if (lower.Contains("_l_") || lower.StartsWith("l_") || lower.Contains("left")) return 'l';
            if (lower.Contains("_r_") || lower.StartsWith("r_") || lower.Contains("right")) return 'r';
            return '?';
        }

        private static Candidate Evaluate(SkinnedMeshRenderer smr, GameObject root, string source, float bonus)
        {
            var bones = smr.bones;
            if (bones == null || bones.Length == 0) return null;
            int[] fingers = new int[3]; bool[] thumb = new bool[3]; // l, r, ?
            for (int b = 0; b < bones.Length; b++)
            {
                var bt = bones[b];
                if (bt == null) continue;
                var n = bt.name.ToLowerInvariant();
                int k = FingerKey(n);
                if (k < 0) continue;
                char side = SideOf(n);
                int si = side == 'l' ? 0 : side == 'r' ? 1 : 2;
                fingers[si]++;
                if (k == 0) thumb[si] = true;
            }
            // Prefer a right hand (it is mirrored for the left); otherwise whatever side is complete.
            int pick = -1;
            foreach (int si in new[] { 1, 0, 2 })
                if (thumb[si] && fingers[si] >= 4) { pick = si; break; }
            if (pick < 0) return null;

            string name = (smr.name + " " + root.name).ToLowerInvariant();
            float score = bonus + fingers[pick] * 2f - bones.Length * 0.05f;
            if (name.Contains("hand") || name.Contains("arm")) score += 10;
            if (name.Contains("prp_hand") || name.Contains("prop_hand")) score += 15;
            var c = new Candidate { Root = root, Smr = smr, Side = pick == 0 ? 'l' : pick == 1 ? 'r' : '?', Score = score, Source = source };
            return c;
        }

        /// <summary>
        /// Keeps one hand of a larger rig: the hand bone is detached and every other skinned bone (arm, body, the
        /// other hand) is collapsed to a point inside the wrist, so only the glove is drawn.
        /// </summary>
        private static void IsolateHand(GameObject clone, string smrName, char side)
        {
            SkinnedMeshRenderer smr = null;
            foreach (var r in clone.GetComponentsInChildren<SkinnedMeshRenderer>(true)) if (r.name == smrName) { smr = r; break; }
            if (smr == null) return;

            var bones = smr.bones;
            Transform thumb = null, finger = null;
            int thumbDepth = int.MaxValue, fingerDepth = int.MaxValue;
            foreach (var b in bones)
            {
                if (b == null) continue;
                var n = b.name.ToLowerInvariant();
                if (side != '?' && SideOf(n) != side) continue;
                int k = FingerKey(n);
                if (k < 0) continue;
                int d = Depth(b);
                if (k == 0 && d < thumbDepth) { thumb = b; thumbDepth = d; }
                if (k > 0 && d < fingerDepth) { finger = b; fingerDepth = d; }
            }
            if (thumb == null || finger == null) return;
            var hand = CommonAncestor(thumb, finger);
            if (hand == null) return;

            hand.SetParent(clone.transform, true);
            int collapsed = 0;
            foreach (var b in bones)
            {
                if (b == null || b == hand || IsUnder(b, hand)) continue;
                b.SetParent(hand, false);
                b.localPosition = Vector3.zero;
                b.localRotation = Quaternion.identity;
                b.localScale = Vector3.one * 1e-4f;
                b.name = CollapsedName;
                collapsed++;
            }
            if (collapsed > 0) ModLog.Msg($"[VR] Hand model: collapsed {collapsed} non-hand bones.");
        }

        private static bool IsUnder(Transform t, Transform ancestor)
        {
            for (var p = t.parent; p != null; p = p.parent) if (p == ancestor) return true;
            return false;
        }

        private static void StripToMesh(GameObject root, string keepRenderer)
        {
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true)) UnityEngine.Object.DestroyImmediate(mb);
            foreach (var a in root.GetComponentsInChildren<Animator>(true)) UnityEngine.Object.DestroyImmediate(a);
            foreach (var c in root.GetComponentsInChildren<Collider>(true)) UnityEngine.Object.DestroyImmediate(c);
            foreach (var r in root.GetComponentsInChildren<Rigidbody>(true)) UnityEngine.Object.DestroyImmediate(r);
            foreach (var s in root.GetComponentsInChildren<AudioSource>(true)) UnityEngine.Object.DestroyImmediate(s);
            foreach (var l in root.GetComponentsInChildren<Light>(true)) UnityEngine.Object.DestroyImmediate(l);
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                bool keep = r.name == keepRenderer && r.TryCast<SkinnedMeshRenderer>() != null;
                r.enabled = keep;
                if (!keep) continue;
                var smr = r.Cast<SkinnedMeshRenderer>();
                smr.updateWhenOffscreen = true;
                smr.shadowCastingMode = ShadowCastingMode.Off;
            }
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;
            SetLayer(root.transform, 0);
        }

        private static void SetLayer(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++) SetLayer(t.GetChild(i), layer);
        }

        private static int FingerKey(string lowerName)
        {
            for (int k = 0; k < FingerKeys.Length; k++)
                if (lowerName.Contains(FingerKeys[k])) return k;
            return -1;
        }

        // ------------------------------------------------------------------ building

        private static HandModel BuildFromTemplate(Hand hand, Transform parentOverride = null)
        {
            var parent = parentOverride != null ? parentOverride : hand == Hand.Left ? VRRig.LeftHand : VRRig.RightHand;
            var m = new HandModel { Hand = hand, IsGameModel = true };
            var pivot = new GameObject($"BendyVR_{hand}HandPivot").transform;
            pivot.SetParent(parent, false);
            m.Pivot = pivot;

            m.Model = UnityEngine.Object.Instantiate(_custom ? (hand == Hand.Left ? _customLeft : _customRight) : _template, pivot);
            m.Model.SetActive(true);
            var mt = m.Model.transform;
            mt.localPosition = Vector3.zero; mt.localRotation = Quaternion.identity;

            var smr = m.Model.GetComponentInChildren<SkinnedMeshRenderer>(true);
            if (smr == null) { UnityEngine.Object.Destroy(pivot.gameObject); return null; }

            // Group finger bones into chains ordered by depth.
            var chains = new List<Transform>[5];
            foreach (var b in smr.bones)
            {
                if (b == null || b.name == CollapsedName) continue;
                var n = b.name.ToLowerInvariant();
                if (_templateSide != '?' && SideOf(n) != _templateSide) continue;
                int k = FingerKey(n);
                if (k < 0) continue;
                (chains[k] ??= new List<Transform>()).Add(b);
            }
            for (int k = 0; k < 5; k++) chains[k]?.Sort((a, b) => Depth(a).CompareTo(Depth(b)));

            var thumb = chains[0];
            var mainFinger = chains[2] ?? chains[1] ?? chains[4] ?? chains[3];
            if (thumb == null || mainFinger == null) { UnityEngine.Object.Destroy(pivot.gameObject); return null; }

            var wrist = CommonAncestor(thumb[0], mainFinger[0]) ?? smr.rootBone ?? mt;

            bool mirror = !_custom && (hand == Hand.Left) != _templateIsLeft; // the supplied model has a real left hand

            // Scale to a human-ish hand size.
            mt.localScale = Vector3.one;
            // Measure in pivot space: the rig (and so the pivot) is scaled by the world scale.
            float len = Vector3.Distance(pivot.InverseTransformPoint(wrist.position),
                                         pivot.InverseTransformPoint(mainFinger[mainFinger.Count - 1].position));
            float scale = len > 1e-4f ? Mathf.Clamp(VRConfig.HandLength.Value / len, 0.01f, 100f) : 1f;
            mt.localScale = new Vector3(mirror ? -scale : scale, scale, scale);

            m.ModelWrist = pivot.InverseTransformPoint(wrist.position);
            m.ModelFinger = pivot.InverseTransformVector(mainFinger[0].position - wrist.position).normalized;
            m.ModelThumb = pivot.InverseTransformVector(thumb[0].position - wrist.position).normalized;

            var palmNormal = PalmNormal(hand, pivot.TransformDirection(m.ModelFinger), pivot.TransformDirection(m.ModelThumb));
            for (int k = 0; k < 5; k++)
                if (chains[k] != null && chains[k].Count > 0)
                    m.Chains.Add(MakeChain(chains[k], k, palmNormal));

            // A 3-4 finger cartoon hand: let missing ring/middle data drive what exists.
            if (chains[3] == null && chains[4] != null) foreach (var c in m.Chains) if (c.CurlIndex == 4) c.CurlIndex = 34;
            if (chains[2] == null && chains[1] != null) foreach (var c in m.Chains) if (c.CurlIndex == 1) c.CurlIndex = 12;

            TryAlign(m);
            return m;
        }

        private static HandModel BuildFallback(Hand hand)
        {
            var parent = hand == Hand.Left ? VRRig.LeftHand : VRRig.RightHand;
            var m = new HandModel { Hand = hand, IsGameModel = false };
            var pivot = new GameObject($"BendyVR_{hand}FallbackPivot").transform;
            pivot.SetParent(parent, false);
            m.Pivot = pivot;

            var root = new GameObject("FallbackHand");
            root.transform.SetParent(pivot, false);
            m.Model = root;
            float side = hand == Hand.Left ? 1f : -1f; // thumb side (x) in model space; palm faces -y

            Box(root.transform, "Palm", new Vector3(0, 0, 0.045f), new Vector3(0.08f, 0.025f, 0.09f));
            float[] xs = { 0.03f * -side, 0.01f * -side, -0.01f * -side, -0.03f * -side };
            for (int f = 0; f < 4; f++)
            {
                var chain = new List<Transform>();
                Transform p = root.transform;
                var basePos = new Vector3(xs[f], 0, 0.09f);
                for (int s = 0; s < 3; s++)
                {
                    var j = new GameObject($"{FingerKeys[f + 1]}_{s}").transform;
                    j.SetParent(p, false);
                    j.localPosition = s == 0 ? basePos : new Vector3(0, 0, 0.028f);
                    Box(j, "seg", new Vector3(0, 0, 0.013f), new Vector3(0.017f, 0.017f, 0.026f));
                    chain.Add(j); p = j;
                }
                m.Chains.Add(MakeChain(chain, f + 1, Vector3.zero, Vector3.down, Vector3.right * side));
            }
            {
                var chain = new List<Transform>();
                Transform p = root.transform;
                for (int s = 0; s < 3; s++)
                {
                    var j = new GameObject($"thumb_{s}").transform;
                    j.SetParent(p, false);
                    j.localPosition = s == 0 ? new Vector3(0.04f * side, -0.005f, 0.02f) : new Vector3(0, 0, 0.026f);
                    if (s == 0) j.localRotation = Quaternion.Euler(0, 35f * side, 0);
                    Box(j, "seg", new Vector3(0, 0, 0.012f), new Vector3(0.019f, 0.019f, 0.024f));
                    chain.Add(j); p = j;
                }
                m.Chains.Add(MakeChain(chain, 0, Vector3.zero, Vector3.down, Vector3.right * side));
            }

            m.ModelWrist = Vector3.zero;
            m.ModelFinger = Vector3.forward;
            m.ModelThumb = new Vector3(side, 0, 0.4f).normalized;
            TryAlign(m);
            return m;
        }

        private static void Box(Transform parent, string name, Vector3 pos, Vector3 size)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            UnityEngine.Object.Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = size;
            var r = go.GetComponent<MeshRenderer>();
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.material.color = new Color(0.93f, 0.9f, 0.82f);
        }

        private static Vector3 PalmNormal(Hand hand, Vector3 fingerDir, Vector3 thumbDir)
        {
            var n = Vector3.Cross(fingerDir, thumbDir).normalized;
            return hand == Hand.Right ? n : -n;
        }

        private static FingerChain MakeChain(List<Transform> bones, int curlIndex, Vector3 palmNormalWorld,
            Vector3? localBend = null, Vector3? localAxisHint = null)
        {
            var c = new FingerChain
            {
                CurlIndex = curlIndex,
                Bones = bones.ToArray(),
                Bind = new Quaternion[bones.Count],
                Axis = new Vector3[bones.Count],
                MaxAngle = new float[bones.Count],
            };
            var angles = curlIndex == 0 ? ThumbAngles : FingerAngles;
            for (int i = 0; i < bones.Count; i++)
            {
                var b = bones[i];
                c.Bind[i] = b.localRotation;
                c.MaxAngle[i] = angles[Mathf.Min(i, angles.Length - 1)];

                if (localBend.HasValue)
                {
                    // Fallback hand: built with known axes (fingers +z, palm -y), bend around x.
                    c.Axis[i] = Vector3.right;
                    continue;
                }

                Vector3 tip = i + 1 < bones.Count ? bones[i + 1].position
                    : b.position + (b.position - (i > 0 ? bones[i - 1].position : b.parent.position));
                var dir = tip - b.position;
                var axisWorld = Vector3.Cross(dir, palmNormalWorld);
                if (axisWorld.sqrMagnitude < 1e-10f) axisWorld = Vector3.Cross(dir, Vector3.up);
                var axisLocal = b.InverseTransformVector(axisWorld).normalized;

                // Empirical sign test (robust against mirrored scale): the tip must move toward the palm.
                var localTip = b.InverseTransformPoint(tip);
                var before = Vector3.Dot(tip - b.position, palmNormalWorld);
                b.localRotation = c.Bind[i] * Quaternion.AngleAxis(25f, axisLocal);
                var after = Vector3.Dot(b.TransformPoint(localTip) - b.position, palmNormalWorld);
                b.localRotation = c.Bind[i];
                c.Axis[i] = after >= before ? axisLocal : -axisLocal;
            }
            return c;
        }

        private static int Depth(Transform t) { int d = 0; while (t.parent != null) { t = t.parent; d++; } return d; }

        private static Transform CommonAncestor(Transform a, Transform b)
        {
            var set = new HashSet<IntPtr>();
            for (var t = a.parent; t != null; t = t.parent) set.Add(t.Pointer);
            for (var t = b.parent; t != null; t = t.parent) if (set.Contains(t.Pointer)) return t;
            return null;
        }

        /// <summary>Aligns model axes to the SteamVR wrist frame. Needs the skeleton reference pose.</summary>
        private static void TryAlign(HandModel m)
        {
            Vector3 fv, tv;
            bool left = m.Hand == Hand.Left;
            if (left ? VRInput.RefValidL : VRInput.RefValidR)
            {
                var refs = left ? VRInput.RefBonePosL : VRInput.RefBonePosR;
                fv = refs[12].normalized;   // middle proximal
                tv = refs[3].normalized;    // thumb proximal
                m.Aligned = true;
            }
            else
            {
                // Rough guess for controllers without skeletal input (wrist == raw controller pose).
                fv = new Vector3(0, -0.35f, 1f).normalized;
                tv = new Vector3(left ? 0.3f : -0.3f, 1f, 0.4f).normalized;
            }

            var frameV = Frame(fv, tv);
            var frameM = Frame(m.ModelFinger, m.ModelThumb);
            var r = frameV * Quaternion.Inverse(frameM);
            m.Pivot.localRotation = r;
            m.Pivot.localPosition = -(r * m.ModelWrist);
        }

        private static Quaternion Frame(Vector3 f, Vector3 t)
        {
            f.Normalize();
            var up = (t - Vector3.Dot(t, f) * f);
            if (up.sqrMagnitude < 1e-8f) up = Vector3.up;
            return Quaternion.LookRotation(f, up.normalized);
        }

        // ------------------------------------------------------------------ per frame

        public static void UpdateHands()
        {
            bool screen = ScreenHides();
            Drive(_left, VRInput.Left, screen);
            Drive(_right, VRInput.Right, screen);
        }

        private static Component _hiddenFor;

        /// <summary>Both hands stay hidden while this screen is up (the chapter 1 note).</summary>
        public static void HideWhile(Component screen) => _hiddenFor = screen;

        /// <summary>Moves both hand models onto a layer (a screen drawn on its own layer shows them with it).</summary>
        public static void SetLayer(int layer)
        {
            foreach (var h in new[] { _left, _right })
                try { if (h?.Model != null) SetLayer(h.Model.transform, layer); } catch { /* rebuilt with the next hands */ }
        }

        public static void StopHiding(Component screen)
        {
            if (_hiddenFor == null || screen == null || _hiddenFor.Pointer == screen.Pointer) _hiddenFor = null;
        }

        private static bool ScreenHides()
        {
            if (_hiddenFor == null) return false;
            try { if (_hiddenFor.gameObject.activeInHierarchy) return true; } catch { /* destroyed */ }
            _hiddenFor = null; // gone without telling us
            return false;
        }

        private static void Drive(HandModel m, HandState s, bool screen)
        {
            if (m == null || m.Pivot == null) return;
            bool visible = s.PoseValid && !m.Hidden && !VRUI.Loading && !screen;
            if (m.Model.activeSelf != visible) m.Model.SetActive(visible);
            if (!visible) return;

            if (!m.Aligned && (m.Hand == Hand.Left ? VRInput.RefValidL : VRInput.RefValidR)) TryAlign(m);

            var curls = s.Curl;
            for (int i = 0; i < m.Chains.Count; i++)
            {
                var c = m.Chains[i];
                float v = c.CurlIndex switch
                {
                    34 => Mathf.Max(curls[3], curls[4]),
                    12 => Mathf.Max(curls[1], curls[2] * 0.5f),
                    _ => curls[c.CurlIndex],
                };
                if (Mathf.Abs(v - c.Last) < 0.01f) continue; // nothing to do this frame
                c.Last = v;
                for (int b = 0; b < c.Bones.Length; b++)
                    c.Bones[b].localRotation = c.Bind[b] * Quaternion.AngleAxis(v * c.MaxAngle[b], c.Axis[b]);
            }
        }

        /// <summary>World-space pointer ray for the laser and the game's interaction ray.</summary>
        public static void GetPointer(Hand hand, out Vector3 pos, out Quaternion rot)
        {
            var s = VRInput.Get(hand);
            var t = hand == Hand.Left ? VRRig.LeftHand : VRRig.RightHand;
            bool left = hand == Hand.Left;
            if (s.SkeletonValid && (left ? VRInput.RefValidL : VRInput.RefValidR))
            {
                var refs = left ? VRInput.RefBonePosL : VRInput.RefBonePosR;
                pos = t.TransformPoint(refs[7]);                       // index proximal knuckle
                var dir = t.TransformDirection((refs[9] - refs[7]).normalized); // knuckle -> distal
                rot = Quaternion.LookRotation(dir, t.up);
                return;
            }
            pos = VRRig.Origin.TransformPoint(s.Position);
            rot = VRRig.Origin.rotation * s.Rotation;
        }

        /// <summary>Hides the hand model while it is holding something.</summary>
        public static void SetHidden(Hand hand, bool hidden)
        {
            var m = hand == Hand.Left ? _left : _right;
            if (m != null) m.Hidden = hidden;
        }

        /// <summary>Whether the hand already holds something of any kind: a hand holds one thing at a time.</summary>
        public static bool HoldsAnything(Hand hand) =>
            VRValves.IsHolding(hand) || VRHingedLids.IsHolding(hand) || VRRegularInteractables.IsHolding(hand)
            || VRItemDock.IsHolding(hand) || VRLevers.IsHolding(hand) || VRDoors.IsHolding(hand) || VRDarts.IsHolding(hand)
            || VRSlides.IsHolding(hand) || VRSeeingTool.IsHolding(hand) || VRFlashlight.IsHolding(hand)
            || VRGunMag.IsHolding(hand) || VRCarnival.IsHolding(hand);

        /// <summary>Spheres (xyz = centre, w = radius) covering the palm and every finger of the hand.</summary>
        public static void GetContactPoints(Hand hand, List<Vector4> points)
        {
            points.Clear();
            float ws = VRRig.WorldScale;
            var palm = VRHandPhysics.Palm(hand);
            points.Add(new Vector4(palm.x, palm.y, palm.z, 0.045f * ws));
            var wristT = GetHandTransform(hand);
            if (wristT == null) return;
            var wrist = wristT.position;
            points.Add(new Vector4(wrist.x, wrist.y, wrist.z, 0.03f * ws));

            var m = hand == Hand.Left ? _left : _right;
            if (m == null) return;
            foreach (var c in m.Chains)
                foreach (var b in c.Bones)
                {
                    var p = b.position;
                    points.Add(new Vector4(p.x, p.y, p.z, 0.014f * ws));
                }
            // The index fingertip itself, past its last joint: a fingertip alone presses a small button.
            if (GetIndexTip(hand, out var tip)) points.Add(new Vector4(tip.x, tip.y, tip.z, 0.012f * ws));
        }

        /// <summary>World position of the index fingertip on the visible hand.</summary>
        public static bool GetIndexTip(Hand hand, out Vector3 tip)
        {
            tip = default;
            var m = hand == Hand.Left ? _left : _right;
            if (m == null) return false;
            foreach (var c in m.Chains)
            {
                if ((c.CurlIndex != 1 && c.CurlIndex != 12) || c.Bones.Length < 2) continue;
                var last = c.Bones[c.Bones.Length - 1].position;
                var prev = c.Bones[c.Bones.Length - 2].position;
                // The supplied rig has a joint at the very tip; game rigs end at the final knuckle.
                tip = _custom && m.IsGameModel ? last : last + (last - prev) * 0.7f;
                return true;
            }
            return false;
        }

        public static Transform GetHandTransform(Hand hand) => hand == Hand.Left ? VRRig.LeftHand : VRRig.RightHand;
    }
}
