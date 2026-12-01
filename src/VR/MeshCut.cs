using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Cuts a mesh along a flat plane, keeping one side, and closes the cut with a flat face so it never looks hollow.
    /// Done once, when a part is first built.
    /// </summary>
    internal static class MeshCut
    {
        /// <summary>Keeps everything where dot(keep, point) is at least keepFrom (in the mesh's own space).</summary>
        public static Mesh Cut(Mesh src, Vector3 keep, float keepFrom)
        {
            var verts = new List<Vector3>(src.vertices);
            var srcNormals = src.normals;
            var srcUv = src.uv;
            var normals = new List<Vector3>(srcNormals.Length == verts.Count ? srcNormals : new Vector3[verts.Count]);
            var uv = new List<Vector2>(srcUv.Length == verts.Count ? srcUv : new Vector2[verts.Count]);
            int originalCount = verts.Count;
            var side = new float[originalCount];
            for (int i = 0; i < originalCount; i++) side[i] = Vector3.Dot(keep, verts[i]) - keepFrom;

            var cutAt = new Dictionary<long, int>();
            int Cross(int a, int b)
            {
                long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                if (cutAt.TryGetValue(key, out int made)) return made;
                float t = side[a] / (side[a] - side[b]);
                verts.Add(Vector3.Lerp(verts[a], verts[b], t));
                normals.Add(Vector3.Lerp(normals[a], normals[b], t).normalized);
                uv.Add(Vector2.Lerp(uv[a], uv[b], t));
                cutAt[key] = verts.Count - 1;
                return verts.Count - 1;
            }

            var segments = new List<(int a, int b)>();
            var parts = new List<int>[src.subMeshCount];
            for (int s = 0; s < src.subMeshCount; s++)
            {
                var tris = src.GetTriangles(s);
                var kept = new List<int>(tris.Length);
                for (int i = 0; i < tris.Length; i += 3)
                {
                    int a = tris[i], b = tris[i + 1], c = tris[i + 2];
                    bool ia = side[a] >= 0f, ib = side[b] >= 0f, ic = side[c] >= 0f;
                    int inside = (ia ? 1 : 0) + (ib ? 1 : 0) + (ic ? 1 : 0);
                    if (inside == 3) { kept.Add(a); kept.Add(b); kept.Add(c); continue; }
                    if (inside == 0) continue;
                    // Turned (keeping its winding) so that the odd one out comes first.
                    if (inside == 1) { while (side[a] < 0f) (a, b, c) = (b, c, a); }
                    else { while (side[a] >= 0f) (a, b, c) = (b, c, a); }
                    int ab = Cross(a, b), ac = Cross(a, c);
                    if (inside == 1)
                    {
                        kept.Add(a); kept.Add(ab); kept.Add(ac);
                    }
                    else
                    {
                        // a is cut away; b and c stay.
                        kept.Add(ab); kept.Add(b); kept.Add(c);
                        kept.Add(ab); kept.Add(c); kept.Add(ac);
                    }
                    segments.Add((ab, ac));
                }
                parts[s] = kept;
            }

            if (segments.Count > 0 && parts.Length > 0) CloseCut(verts, normals, uv, parts[0], segments, -keep.normalized);

            var mesh = new Mesh();
            if (verts.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.vertices = verts.ToArray();
            mesh.normals = normals.ToArray();
            mesh.uv = uv.ToArray();
            mesh.subMeshCount = parts.Length;
            for (int s = 0; s < parts.Length; s++) mesh.SetTriangles(parts[s].ToArray(), s);
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            return mesh;
        }

        /// <summary>The cut's outline, joined up into loops, each filled in as a flat face looking out of the cut.</summary>
        private static void CloseCut(List<Vector3> verts, List<Vector3> normals, List<Vector2> uv, List<int> tris,
            List<(int a, int b)> segments, Vector3 outward)
        {
            // Points are matched by where they are: neighbouring triangles each made their own copy of a shared point.
            string Key(int v) { var p = verts[v]; return $"{Mathf.RoundToInt(p.x * 2000f)},{Mathf.RoundToInt(p.y * 2000f)},{Mathf.RoundToInt(p.z * 2000f)}"; }
            var ends = new Dictionary<string, List<int>>();
            for (int i = 0; i < segments.Count; i++)
                foreach (var v in new[] { segments[i].a, segments[i].b })
                {
                    string k = Key(v);
                    if (!ends.TryGetValue(k, out var list)) ends[k] = list = new List<int>(2);
                    list.Add(i);
                }

            var used = new bool[segments.Count];
            for (int start = 0; start < segments.Count; start++)
            {
                if (used[start]) continue;
                used[start] = true;
                var loop = new List<int> { segments[start].a, segments[start].b };
                // Walk on from the far end until the loop closes or runs out.
                for (int guard = 0; guard < segments.Count; guard++)
                {
                    int last = loop[loop.Count - 1];
                    int next = -1;
                    foreach (int s in ends[Key(last)]) if (!used[s]) { next = s; break; }
                    if (next < 0) break;
                    used[next] = true;
                    var seg = segments[next];
                    int far = Key(seg.a) == Key(last) ? seg.b : seg.a;
                    if (Key(far) == Key(loop[0])) break;
                    loop.Add(far);
                }
                if (loop.Count < 3) continue;

                var centre = Vector3.zero; var centreUv = Vector2.zero;
                foreach (int v in loop) { centre += verts[v]; centreUv += uv[v]; }
                centre /= loop.Count; centreUv /= loop.Count;
                int first = verts.Count;
                verts.Add(centre); normals.Add(outward); uv.Add(centreUv);
                foreach (int v in loop) { verts.Add(verts[v]); normals.Add(outward); uv.Add(uv[v]); }
                for (int i = 0; i < loop.Count; i++)
                {
                    int p = first + 1 + i, q = first + 1 + (i + 1) % loop.Count;
                    // Facing out of the cut, whichever way round the loop was walked.
                    if (Vector3.Dot(Vector3.Cross(verts[p] - centre, verts[q] - centre), outward) < 0f) (p, q) = (q, p);
                    tris.Add(first); tris.Add(p); tris.Add(q);
                }
            }
        }
    }
}
