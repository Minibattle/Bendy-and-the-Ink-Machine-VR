using System;
using System.Globalization;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Where the hands sit on the controllers when OpenXR is used. SteamVR gives a hand skeleton: the wrist, and the
    /// open hand's bones, which the hand model is fitted to. OpenXR gives only the controller's grip (where the hand
    /// holds it, much the same on every controller). So the hands are placed round the grip as SteamVR's skeleton had
    /// them, from a fit recorded once through SteamVR with the Steam Frame's controllers.
    /// </summary>
    internal static class HandFit
    {
        private sealed class Side
        {
            public bool Valid;
            public Vector3 WristPos;
            public Quaternion WristRot = Quaternion.identity;
            public readonly Vector3[] Ref = new Vector3[31];
        }

        private static readonly Side[] Sides = { new Side(), new Side() };
        private static bool _loaded, _refsGiven0, _refsGiven1;

        /// <summary>Wrist round the grip (metres, Unity axes: position, then rotation x y z w), and the open hand's 31 bones.</summary>
        private static readonly string[] Fit =
        {
            "L wrist -0.03961681 0.04477846 -0.0613512 -0.0821986 -0.90763353 -0.40428678 0.07744108",
            "L ref 0 -0.010622315 0.09436686 -0.14354889",
            "L ref 1 0 0 0",
            "L ref 2 -0.012083234 0.028070237 -0.025049685",
            "L ref 3 -0.009063914 0.06392754 -0.043428447",
            "L ref 4 -0.008564262 0.09122049 -0.061097264",
            "L ref 5 -0.00791328 0.12144162 -0.06487995",
            "L ref 6 0.0006324514 0.026866151 -0.015001945",
            "L ref 7 0.019131988 0.03562029 -0.08650367",
            "L ref 8 0.018994648 0.040582452 -0.13015237",
            "L ref 9 0.02150655 0.043383133 -0.15860015",
            "L ref 10 0.023934266 0.044484057 -0.18126531",
            "L ref 11 0.0021773116 0.0071195387 -0.016318731",
            "L ref 12 0.014465892 0.007870764 -0.08620678",
            "L ref 13 0.015416096 0.0031694248 -0.1290476",
            "L ref 14 0.012641709 0.0016243532 -0.16216174",
            "L ref 15 0.01332434 -0.0019932091 -0.18779105",
            "L ref 16 0.0005134365 -0.00654512 -0.016347699",
            "L ref 17 0.0078930035 -0.013843827 -0.0814289",
            "L ref 18 0.0068118344 -0.025486235 -0.12040976",
            "L ref 19 0.0043467823 -0.03340046 -0.14793567",
            "L ref 20 0.0005543828 -0.03974531 -0.16911292",
            "L ref 21 -0.0024781502 -0.01898137 -0.0152135845",
            "L ref 22 0.0012704465 -0.03544543 -0.07585001",
            "L ref 23 -0.0022636256 -0.049360227 -0.10244173",
            "L ref 24 -0.0078722155 -0.05604139 -0.11839974",
            "L ref 25 -0.011755893 -0.065308794 -0.13335563",
            "L ref 26 -0.008564273 0.0912205 -0.061097283",
            "L ref 27 0.021506585 0.04338311 -0.15860018",
            "L ref 28 0.012641691 0.0016243681 -0.16216174",
            "L ref 29 0.0043467972 -0.033400483 -0.1479357",
            "L ref 30 -0.007872229 -0.056041375 -0.11839974",
            "R wrist 0.03961686 0.04477845 -0.06135121 -0.08219863 0.90763362 0.40428676 0.07744108",
            "R ref 0 0.010622315 0.09436686 -0.14354889",
            "R ref 1 -0 0 0",
            "R ref 2 0.012083234 0.028070237 -0.025049685",
            "R ref 3 0.009063911 0.06392754 -0.043428447",
            "R ref 4 0.008564256 0.09122049 -0.06109726",
            "R ref 5 0.00791328 0.121441625 -0.06487994",
            "R ref 6 -0.0006324514 0.026866151 -0.015001945",
            "R ref 7 -0.019131992 0.035620302 -0.08650368",
            "R ref 8 -0.018994646 0.040582467 -0.13015239",
            "R ref 9 -0.021506542 0.043383144 -0.15860017",
            "R ref 10 -0.02393426 0.04448408 -0.18126532",
            "R ref 11 -0.0021773116 0.0071195387 -0.016318731",
            "R ref 12 -0.014465895 0.007870782 -0.08620678",
            "R ref 13 -0.015416102 0.0031694472 -0.1290476",
            "R ref 14 -0.012641708 0.001624383 -0.16216174",
            "R ref 15 -0.013324335 -0.0019931793 -0.18779105",
            "R ref 16 -0.0005134365 -0.00654512 -0.016347699",
            "R ref 17 -0.007893007 -0.0138438195 -0.0814289",
            "R ref 18 -0.006811837 -0.025486223 -0.12040977",
            "R ref 19 -0.0043467917 -0.03340045 -0.14793569",
            "R ref 20 -0.0005543977 -0.039745316 -0.16911295",
            "R ref 21 0.0024781502 -0.01898137 -0.0152135845",
            "R ref 22 -0.0012704465 -0.03544543 -0.07585001",
            "R ref 23 0.0022636168 -0.04936023 -0.10244174",
            "R ref 24 0.007872203 -0.056041382 -0.118399754",
            "R ref 25 0.011755877 -0.06530878 -0.13335565",
            "R ref 26 0.008564273 0.0912205 -0.061097283",
            "R ref 27 -0.021506585 0.04338311 -0.15860018",
            "R ref 28 -0.012641691 0.0016243681 -0.16216174",
            "R ref 29 -0.0043467972 -0.033400483 -0.1479357",
            "R ref 30 0.007872229 -0.056041375 -0.11839974",
        };

        public static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                foreach (var line in Fit)
                {
                    var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    int h = p[0] == "L" ? 0 : 1;
                    var f = Sides[h];
                    if (p[1] == "wrist")
                    {
                        f.WristPos = new Vector3(F(p[2]), F(p[3]), F(p[4]));
                        f.WristRot = new Quaternion(F(p[5]), F(p[6]), F(p[7]), F(p[8]));
                        f.Valid = true;
                    }
                    else f.Ref[int.Parse(p[2], CultureInfo.InvariantCulture)] = new Vector3(F(p[3]), F(p[4]), F(p[5]));
                }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Hand fit: {e.Message}"); }
        }

        private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

        /// <summary>Under OpenXR: the wrist round this grip as SteamVR's skeleton had it. False without a fit.</summary>
        public static bool Place(Hand hand, Vector3 gripPos, Quaternion gripRot, out Vector3 wristPos, out Quaternion wristRot)
        {
            if (!_loaded) Load();
            var f = Sides[(int)hand];
            if (!f.Valid) { wristPos = gripPos; wristRot = gripRot; return false; }
            wristPos = gripPos + gripRot * f.WristPos;
            wristRot = gripRot * f.WristRot;
            // The open hand's bones, given to the hand model once (it is fitted to them as under SteamVR).
            bool left = hand == Hand.Left;
            if (left ? !_refsGiven0 : !_refsGiven1)
            {
                Array.Copy(f.Ref, left ? VRInput.RefBonePosL : VRInput.RefBonePosR, 31);
                if (left) { VRInput.RefValidL = true; _refsGiven0 = true; } else { VRInput.RefValidR = true; _refsGiven1 = true; }
            }
            return true;
        }

        /// <summary>For tests: where a hand lands on a grip at the origin.</summary>
        internal static string DebugPlace()
        {
            bool ok = Place(Hand.Left, Vector3.zero, Quaternion.identity, out var wp, out var wr);
            bool ok2 = Place(Hand.Right, Vector3.zero, Quaternion.identity, out var wp2, out _);
            return $"placed={ok}/{ok2} left wrist {wp} rot {wr.eulerAngles} right wrist {wp2}; ref12 {VRInput.RefBonePosL[12]}";
        }
    }
}
