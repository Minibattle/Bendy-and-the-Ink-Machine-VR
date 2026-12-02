using UnityEditor;
using UnityEngine;

public static class BuildBundle
{
    // Builds Assets/Shaders/BendyVRHandSkin.shader into one bundle for Windows (Direct3D 11), named bendyvr_hands.
    public static void Build()
    {
        var map = new AssetBundleBuild
        {
            assetBundleName = "bendyvr_hands",
            assetNames = new[] { "Assets/Shaders/BendyVRHandSkin.shader" },
        };
        System.IO.Directory.CreateDirectory("Bundles");
        var manifest = BuildPipeline.BuildAssetBundles("Bundles", new[] { map },
            BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode, BuildTarget.StandaloneWindows64);
        Debug.Log(manifest != null ? "BUNDLE BUILT" : "BUNDLE FAILED");
    }
}
