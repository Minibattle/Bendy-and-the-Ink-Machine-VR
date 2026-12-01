using UnityEngine;
using UnityEngine.Rendering;

namespace BendyVR.VR
{
    /// <summary>
    /// The ring both vignettes draw: segments all round the view, each with three points going outwards (the clear
    /// edge, where it reaches full strength, and far out past the lens). It is drawn over the world. Each vignette
    /// places the points and colours them itself.
    /// </summary>
    internal static class VignetteRing
    {
        /// <summary>Builds the ring's mesh and renderer on this object, which is left switched off.</summary>
        public static Mesh Build(GameObject go, int segments, Vector3[] vertices, Color[] colors, int renderQueue)
        {
            var triangles = new int[segments * 12];
            int t = 0;
            for (int i = 0; i < segments; i++)
                for (int band = 0; band < 2; band++)
                {
                    int a = i * 3 + band, b = a + 1, c = a + 3, d = a + 4;
                    triangles[t++] = a; triangles[t++] = c; triangles[t++] = b;
                    triangles[t++] = b; triangles[t++] = c; triangles[t++] = d;
                }

            var mesh = new Mesh { name = go.name };
            mesh.MarkDynamic();
            mesh.vertices = vertices;
            mesh.colors = colors;
            mesh.triangles = triangles;
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1000f);
            Object.DontDestroyOnLoad(mesh);

            var material = new Material(Shader.Find("UI/Default")) { renderQueue = renderQueue };
            material.SetInt("unity_GUIZTestMode", (int)CompareFunction.Always);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            go.SetActive(false);
            return mesh;
        }
    }
}
