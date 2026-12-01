using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Some props were modelled to be seen from the front only (chapter 3's gears have no back at all), which VR shows
    /// the moment one is turned over in the hand. A mirror image of the front is laid behind it, so the back looks like
    /// the front. Done once per prop; works on meshes the game never made readable.
    /// </summary>
    internal static class Backfaces
    {
        private const string Name = "BendyVR_Back";

        public static void Add(Transform root)
        {
            if (root == null) return;
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                try
                {
                    if (r.name == Name || r.isPartOfStaticBatch || r.transform.Find(Name) != null) continue;
                    var mf = r.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null) continue;
                    var b = mf.sharedMesh.bounds;
                    // Mirrored through its middle along its thinnest side: the front, turned to face backwards.
                    int axis = b.size.x < b.size.y ? (b.size.x < b.size.z ? 0 : 2) : (b.size.y < b.size.z ? 1 : 2);
                    var scale = Vector3.one; scale[axis] = -1f;
                    var pos = Vector3.zero; pos[axis] = 2f * b.center[axis];

                    var back = new GameObject(Name);
                    back.layer = r.gameObject.layer;
                    back.transform.SetParent(r.transform, false);
                    back.transform.localPosition = pos;
                    back.transform.localScale = scale;
                    back.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
                    var br = back.AddComponent<MeshRenderer>();
                    br.sharedMaterials = r.sharedMaterials;
                    br.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    br.enabled = r.enabled;
                }
                catch (System.Exception e) { ModLog.Warning($"[VR] Back face for {root.name}: {e.Message}"); }
            }
        }
    }
}
