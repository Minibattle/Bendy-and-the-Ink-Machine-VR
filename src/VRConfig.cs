using BepInEx.Configuration;

namespace BendyVR
{
    /// <summary>
    /// User-tweakable options, stored in BepInEx/config/BendyVR.cfg under [BendyVR].
    /// Graphics options are NOT stored here - see <see cref="Settings.VRPrefs"/>.
    /// </summary>
    internal static class VRConfig
    {
        private static ConfigFile _file;

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> RenderScale;
        public static ConfigEntry<int> EyeMsaa;
        public static ConfigEntry<bool> FlipSubmitVertical;
        public static ConfigEntry<bool> DesktopMirror;
        public static ConfigEntry<int> UiTextureWidth;
        public static ConfigEntry<int> UiTextureHeight;

        public static ConfigEntry<string> TurnMode;
        public static ConfigEntry<int> SmoothTurnSensitivity;
        public static ConfigEntry<int> SnapTurnSensitivity;
        public static ConfigEntry<float> WorldScale;
        public static ConfigEntry<float> PlayerEyeHeight;
        public static ConfigEntry<bool> SeatedMode;
        public static ConfigEntry<float> SeatedLift;
        public static ConfigEntry<float> PredictionFrames;
        public static ConfigEntry<bool> HandDirectedMovement;
        public static ConfigEntry<bool> RoomScale;
        public static ConfigEntry<bool> LeftHanded;
        public static ConfigEntry<string> ControllerProfile;
        public static ConfigEntry<bool> UseOpenXR;
        public static ConfigEntry<bool> AutoUpdate;

        public static ConfigEntry<float> LaserSmoothing;
        public static ConfigEntry<float> MenuDistance;
        public static ConfigEntry<float> HudDistance;
        public static ConfigEntry<float> HudWidth;

        public static ConfigEntry<bool> PhysicalValves;
        public static ConfigEntry<float> ValveTurnDegrees;
        public static ConfigEntry<float> ValveGrabRadius;
        public static ConfigEntry<float> HandLength;
        public static ConfigEntry<string> WeaponOffset;
        public static ConfigEntry<string> WeaponRotation;

        public static ConfigEntry<float> MenuSpotBack;
        public static ConfigEntry<float> MenuSpotRight;
        public static ConfigEntry<float> MenuPanelWidth;
        public static ConfigEntry<float> MenuSideOffset;
        public static ConfigEntry<bool> SkipIntro;
        public static ConfigEntry<bool> ObjectivesOnHand;
        public static ConfigEntry<bool> ShowConsole;
        public static ConfigEntry<bool> ComfortMode;
        public static ConfigEntry<bool> MovementVignette;
        public static ConfigEntry<bool> VRPerformance;
        public static ConfigEntry<bool> VRExtraOptimized;
        /// <summary>The menu's VR Optimizations row: 0 Off, 1 On, 2 Extra Optimized.</summary>
        public static int OptimizationLevel => !VRPerformance.Value ? 0 : VRExtraOptimized.Value ? 2 : 1;

        public const int SmoothSensMin = 1, SmoothSensMax = 10, SnapSensMin = 1, SnapSensMax = 6;
        /// <summary>Smooth turn speed in degrees per second (sensitivity 1-10 -> 30-300).</summary>
        public static float SmoothTurnSpeed => 30f * UnityEngine.Mathf.Clamp(SmoothTurnSensitivity.Value, SmoothSensMin, SmoothSensMax);
        /// <summary>Snap turn step in degrees (sensitivity 1-6 -> 15-90).</summary>
        public static float SnapTurnAngle => 15f * UnityEngine.Mathf.Clamp(SnapTurnSensitivity.Value, SnapSensMin, SnapSensMax);
        public static string TurnModeValue
        {
            get
            {
                var v = (TurnMode.Value ?? "").Trim();
                if (v.Equals("Snap", System.StringComparison.OrdinalIgnoreCase)) return "Snap";
                if (v.Equals("Off", System.StringComparison.OrdinalIgnoreCase)) return "Off";
                return "Smooth";
            }
        }

        public static UnityEngine.Vector3 ParseVector(string s, UnityEngine.Vector3 fallback)
        {
            if (string.IsNullOrWhiteSpace(s)) return fallback;
            var p = s.Split(',');
            if (p.Length != 3) return fallback;
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            if (float.TryParse(p[0].Trim(), System.Globalization.NumberStyles.Float, ci, out var x) &&
                float.TryParse(p[1].Trim(), System.Globalization.NumberStyles.Float, ci, out var y) &&
                float.TryParse(p[2].Trim(), System.Globalization.NumberStyles.Float, ci, out var z))
                return new UnityEngine.Vector3(x, y, z);
            return fallback;
        }

        public static void Save() { try { _file?.Save(); } catch { /* saved on exit anyway */ } }

        private static ConfigEntry<T> Entry<T>(string key, T value, string name, string description = null) =>
            _file.Bind("BendyVR", key, value, string.IsNullOrEmpty(description) ? name : name + ". " + description);

        public static void Init(ConfigFile file)
        {
            _file = file.ConfigFilePath.EndsWith("BendyVR.cfg") ? file : new ConfigFile(System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "BendyVR.cfg"), true);

            Enabled = Entry("Enabled", true, "Enable VR", "Set false to play flat without uninstalling.");
            RenderScale = Entry("RenderScale", 1.0f, "Render scale", "Multiplier on SteamVR's recommended eye resolution (0.5 - 2.0). Lower = faster.");
            EyeMsaa = Entry("EyeMSAA", 2, "Eye MSAA", "MSAA samples for eye textures (1, 2, 4). Ignored if the game renders deferred.");
            FlipSubmitVertical = Entry("FlipSubmitVertical", true, "Flip submitted eyes", "Flip eye textures vertically on submit. Toggle if the image is upside-down in the headset.");
            DesktopMirror = Entry("DesktopMirror", true, "Desktop mirror", "Show the left eye on the game window. Costs a little GPU.");
            UiTextureWidth = Entry("UITextureWidth", 1600, "UI texture width");
            UiTextureHeight = Entry("UITextureHeight", 900, "UI texture height");

            TurnMode = Entry("TurnMode", "Smooth", "Turn mode", "Smooth, Snap or Off. Also in the game's Settings > Controls.");
            SmoothTurnSensitivity = Entry("SmoothTurnSensitivity", 4, "Smooth turn sensitivity (1-10)", "x30 degrees per second.");
            SnapTurnSensitivity = Entry("SnapTurnSensitivity", 3, "Snap turn sensitivity (1-6)", "x15 degrees per snap.");
            WorldScale = Entry("WorldScale", 0f, "World scale", "0 = automatic (matches Henry's eye height to PlayerEyeHeight). Higher = you feel bigger.");
            PlayerEyeHeight = Entry("PlayerEyeHeight", 1.65f, "Your eye height (m)", "Used by automatic world scale.");
            SeatedMode = Entry("SeatedMode", false, "Seated mode", "Raises the view to your standing eye height. Toggled by clicking the right stick while sitting.");
            SeatedLift = Entry("SeatedLift", 0.5f, "Seated lift (m)", "How far seated mode raises the view; measured when it is switched on.");
            PredictionFrames = Entry("PredictionFrames", 2f, "Pose prediction (frames)", "How far ahead head and hand poses are predicted. Lower it if the world swims when you turn your head.");
            HandDirectedMovement = Entry("HandDirectedMovement", false, "Hand-directed movement", "Walk where the off-hand points instead of where you look.");
            RoomScale = Entry("RoomScale", true, "Room-scale movement", "Physically walking moves Henry.");
            LeftHanded = Entry("LeftHanded", false, "Left handed", "Swap the dominant hand (laser, interaction, weapon).");

            ControllerProfile = Entry("ControllerProfile", "auto", "Controller bindings", "auto = each controller's own profile (unknown controllers like Steam Frame use Quest Touch). quest = Quest Touch layout on every controller.");
            UseOpenXR = Entry("UseOpenXR", true, "Play without SteamVR (OpenXR)", "When SteamVR is not running, use another VR runtime with a headset ready: Virtual Desktop (VDXR), Meta Quest Link / Air Link, Windows Mixed Reality and others.");

            LaserSmoothing = Entry("LaserSmoothing", 14f, "Laser smoothing", "Higher = snappier, lower = smoother. 6-25 is a sensible range.");
            MenuDistance = Entry("MenuDistance", 1.6f, "Pause menu distance (m)");
            HudDistance = Entry("HudDistance", 1.4f, "HUD distance (m)");
            HudWidth = Entry("HudWidth", 1.5f, "HUD width (m)");

            PhysicalValves = Entry("PhysicalValves", true, "Physical valves", "Valves and wheels must be grabbed (grip) and turned by hand.");
            ValveTurnDegrees = Entry("ValveTurnDegrees", 200f, "Valve turn amount (deg)", "How far a valve must be turned to activate.");
            ValveGrabRadius = Entry("ValveGrabRadius", 0.18f, "Valve grab distance (m)", "Extra reach beyond the valve rim.");
            HandLength = Entry("HandLength", 0.19f, "Hand model length (m)", "Wrist-to-fingertip size the game hand model is scaled to.");

            WeaponOffset = Entry("WeaponOffset", "0, -0.02, 0.05", "Weapon grip offset (m, x,y,z)", "Position of held weapons relative to the wrist.");
            WeaponRotation = Entry("WeaponRotation", "-60, 0, 0", "Weapon grip rotation (deg, x,y,z)");

            MenuSpotBack = Entry("MenuSpotBack", 2.2f, "Main menu: how far back from the projector you stand (m)", "A clear spot near this is searched for automatically.");
            MenuSpotRight = Entry("MenuSpotRight", 0.7f, "Main menu: how far right of the projector you stand (m)");
            MenuPanelWidth = Entry("MenuPanelWidth", 3.8f, "Menu panel width (m)", "Title, options and pause menus.");
            MenuSideOffset = Entry("MenuSideOffset", 0.55f, "Main menu: sideways panel offset (m)", "Keeps the projector visible next to the floating menu.");
            SkipIntro = Entry("SkipIntro", true, "Skip startup logo", "Skips the Joey Drew Studios logo sequence at launch.");
            ObjectivesOnHand = Entry("ObjectivesOnHand", true, "Objectives in VR", "Shows the game's objective card floating in front of you.");
            ComfortMode = Entry("ComfortMode", true, "Comfort Mode", "On: hiding spots fade to black instead of playing their animations.");
            MovementVignette = Entry("MovementVignette", false, "Movement Vignette", "On: a slight vignette while walking.");
            VRPerformance = Entry("VRPerformance", true, "VR Optimizations", "On: ambient occlusion and volumetric light are off, the ink figures standing about (chapters 4 and 5) are drawn in a fixed pose, and in chapter 4's carousel room (Bertrum) only the few lights nearest you cast shadows, the smoke is thinner and bloom is done once instead of twice.");
            VRExtraOptimized = Entry("VRExtraOptimized", false, "VR Optimizations: Extra Optimized", "With VR Optimizations on: the fewer shadows, thinner smoke and single bloom apply in every level, not only the carousel room.");
            AutoUpdate = Entry("AutoUpdate", true, "Mod Auto-Updater", "Checks the mod's GitHub releases at start and installs a newer version for the next launch.");
            ShowConsole = Entry("ShowConsole", false, "Show BepInEx console", "Shows BepInEx's console window from the next launch.");
        }
    }
}
