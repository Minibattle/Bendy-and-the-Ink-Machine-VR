using BendyVR.Settings;

namespace BendyVR.VR
{
    /// <summary>The desktop window shows both eyes joined for a wider view, instead of the right eye alone.</summary>
    internal static class VRMergeEyes
    {
        private const string Key = "BENDYVR_MERGE_EYES";
        private static bool _loaded, _enabled;

        public static bool Enabled
        {
            get
            {
                if (!_loaded) { _enabled = VRPrefs.GetInt(Key, () => 0) != 0; _loaded = true; }
                return _enabled;
            }
            set
            {
                _enabled = value;
                _loaded = true;
                VRPrefs.Set(Key, value ? 1 : 0);
            }
        }
    }
}
