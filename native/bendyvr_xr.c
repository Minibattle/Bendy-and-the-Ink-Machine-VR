/*
 * BendyVR's OpenXR backend, for headsets run without SteamVR (Quest over Link / Air Link, Virtual Desktop's VDXR,
 * Windows Mixed Reality, Pimax, ...). The mod renders each eye into a Unity RenderTexture as it does for SteamVR; this
 * plugin copies those into the runtime's swapchains and runs the frame loop on Unity's render thread (the D3D11
 * immediate context belongs to that thread), and reads the controllers on the main thread.
 *
 * Main thread: bxr_open, bxr_start, bxr_poll, bxr_wait_frame, bxr_locate, bxr_input, bxr_haptic, bxr_store_slot.
 * Render thread: the plugin event (bxr_render_event) - session begin/end, xrBeginFrame, copies, xrEndFrame.
 *
 * Each frame is waited for on the main thread (xrWaitFrame), as an engine's game thread does: its predicted display
 * time is then known before anything is drawn, the head, eyes and hands are located for exactly that time, and the
 * render thread begins and ends that same frame with that same time. (Before, the render thread waited and the main
 * thread guessed the time from whichever frame it had last begun, which raced it: the guess could be a frame out.)
 */
#define WIN32_LEAN_AND_MEAN
#define COBJMACROS
#include <windows.h>
#include <d3d11.h>
#include <stdio.h>
#include <string.h>
#include "xr_min.h"

#define EXPORT __declspec(dllexport)

/* ------------------------------------------------------------------ log (read by the mod after each call) */

static CRITICAL_SECTION g_logLock;
static char g_log[8192];
static int g_logInit;

static void xlog(const char* fmt, ...)
{
    char line[512];
    va_list a; va_start(a, fmt); _vsnprintf_s(line, sizeof line, _TRUNCATE, fmt, a); va_end(a);
    if (!g_logInit) { InitializeCriticalSection(&g_logLock); g_logInit = 1; }
    EnterCriticalSection(&g_logLock);
    size_t used = strlen(g_log), add = strlen(line);
    if (used + add + 2 < sizeof g_log) { memcpy(g_log + used, line, add); g_log[used + add] = '\n'; g_log[used + add + 1] = 0; }
    LeaveCriticalSection(&g_logLock);
}

EXPORT int bxr_take_log(char* out, int len)
{
    if (!g_logInit) { if (len > 0) out[0] = 0; return 0; }
    EnterCriticalSection(&g_logLock);
    int n = (int)strlen(g_log);
    if (n >= len) n = len - 1;
    memcpy(out, g_log, n); out[n] = 0;
    g_log[0] = 0;
    LeaveCriticalSection(&g_logLock);
    return n;
}

/* ------------------------------------------------------------------ OpenXR entry points */

static HMODULE g_loader;
static PFN_xrGetInstanceProcAddr pGetProc;
#define XRFN(ret, name, args) typedef XrResult (XRAPI_CALL *PFN_##name) args; static PFN_##name p_##name;
XRFN(XrResult, xrCreateInstance, (const XrInstanceCreateInfo*, XrInstance*))
XRFN(XrResult, xrDestroyInstance, (XrInstance))
XRFN(XrResult, xrEnumerateInstanceExtensionProperties, (const char*, uint32_t, uint32_t*, XrExtensionProperties*))
XRFN(XrResult, xrGetInstanceProperties, (XrInstance, XrInstanceProperties*))
XRFN(XrResult, xrGetSystem, (XrInstance, const XrSystemGetInfo*, XrSystemId*))
XRFN(XrResult, xrGetSystemProperties, (XrInstance, XrSystemId, XrSystemProperties*))
XRFN(XrResult, xrEnumerateViewConfigurationViews, (XrInstance, XrSystemId, XrViewConfigurationType, uint32_t, uint32_t*, XrViewConfigurationView*))
XRFN(XrResult, xrGetD3D11GraphicsRequirementsKHR, (XrInstance, XrSystemId, XrGraphicsRequirementsD3D11KHR*))
XRFN(XrResult, xrCreateSession, (XrInstance, const XrSessionCreateInfo*, XrSession*))
XRFN(XrResult, xrDestroySession, (XrSession))
XRFN(XrResult, xrBeginSession, (XrSession, const XrSessionBeginInfo*))
XRFN(XrResult, xrEndSession, (XrSession))
XRFN(XrResult, xrRequestExitSession, (XrSession))
XRFN(XrResult, xrEnumerateReferenceSpaces, (XrSession, uint32_t, uint32_t*, XrReferenceSpaceType*))
XRFN(XrResult, xrCreateReferenceSpace, (XrSession, const XrReferenceSpaceCreateInfo*, XrSpace*))
XRFN(XrResult, xrCreateActionSpace, (XrSession, const XrActionSpaceCreateInfo*, XrSpace*))
XRFN(XrResult, xrLocateSpace, (XrSpace, XrSpace, XrTime, XrSpaceLocation*))
XRFN(XrResult, xrLocateViews, (XrSession, const XrViewLocateInfo*, XrViewState*, uint32_t, uint32_t*, XrView*))
XRFN(XrResult, xrEnumerateSwapchainFormats, (XrSession, uint32_t, uint32_t*, int64_t*))
XRFN(XrResult, xrCreateSwapchain, (XrSession, const XrSwapchainCreateInfo*, XrSwapchain*))
XRFN(XrResult, xrEnumerateSwapchainImages, (XrSwapchain, uint32_t, uint32_t*, XrSwapchainImageBaseHeader*))
XRFN(XrResult, xrAcquireSwapchainImage, (XrSwapchain, const XrSwapchainImageAcquireInfo*, uint32_t*))
XRFN(XrResult, xrWaitSwapchainImage, (XrSwapchain, const XrSwapchainImageWaitInfo*))
XRFN(XrResult, xrReleaseSwapchainImage, (XrSwapchain, const XrSwapchainImageReleaseInfo*))
XRFN(XrResult, xrWaitFrame, (XrSession, const XrFrameWaitInfo*, XrFrameState*))
XRFN(XrResult, xrBeginFrame, (XrSession, const XrFrameBeginInfo*))
XRFN(XrResult, xrEndFrame, (XrSession, const XrFrameEndInfo*))
XRFN(XrResult, xrPollEvent, (XrInstance, XrEventDataBuffer*))
XRFN(XrResult, xrStringToPath, (XrInstance, const char*, XrPath*))
XRFN(XrResult, xrCreateActionSet, (XrInstance, const XrActionSetCreateInfo*, XrActionSet*))
XRFN(XrResult, xrCreateAction, (XrActionSet, const XrActionCreateInfo*, XrAction*))
XRFN(XrResult, xrSuggestInteractionProfileBindings, (XrInstance, const XrInteractionProfileSuggestedBinding*))
XRFN(XrResult, xrAttachSessionActionSets, (XrSession, const XrSessionActionSetsAttachInfo*))
XRFN(XrResult, xrSyncActions, (XrSession, const XrActionsSyncInfo*))
XRFN(XrResult, xrGetActionStateBoolean, (XrSession, const XrActionStateGetInfo*, XrActionStateBoolean*))
XRFN(XrResult, xrGetActionStateFloat, (XrSession, const XrActionStateGetInfo*, XrActionStateFloat*))
XRFN(XrResult, xrGetActionStateVector2f, (XrSession, const XrActionStateGetInfo*, XrActionStateVector2f*))
XRFN(XrResult, xrGetActionStatePose, (XrSession, const XrActionStateGetInfo*, XrActionStatePose*))
XRFN(XrResult, xrApplyHapticFeedback, (XrSession, const XrHapticActionInfo*, const XrHapticBaseHeader*))

#define LOAD(inst, name) do { if (XR_FAILED(pGetProc(inst, #name, (PFN_xrVoidFunction*)&p_##name)) || !p_##name) { xlog("missing %s", #name); return -2000; } } while (0)
#define CHK(expr) do { XrResult _r = (expr); if (XR_FAILED(_r)) { xlog("%s failed: %d", #expr, _r); return _r; } } while (0)

/* ------------------------------------------------------------------ state */

static XrInstance g_instance;
static XrSystemId g_system;
static XrSession g_session;
static XrSpace g_base, g_view, g_handSpace[2];
static XrSwapchain g_swap[2];
static ID3D11Texture2D* g_swapTex[2][8];
static uint32_t g_swapCount[2];
static uint32_t g_width, g_height, g_recW, g_recH;
static ID3D11Device* g_device;
static ID3D11DeviceContext* g_context;
static ID3D11Resource* volatile g_src[2];
static int g_hasLocalFloor;
static XrPath g_hand[2];

static volatile LONG g_wantBegin, g_wantEnd, g_running, g_focused, g_visible, g_exit, g_recentered;
static volatile LONG64 g_lastDisplayTime, g_period = 11111111;

/* Per queued frame: the eye poses and lens angles it was rendered with (OpenXR's own axes). */
#define SLOTS 8
typedef struct Slot { XrPosef pose[2]; XrFovf fov[2]; XrTime displayTime; LONG valid, hasFrame, shouldRender; } Slot;
static Slot g_slots[SLOTS];

/* The frame the main thread waited for and has not handed to the render thread yet (xrWaitFrame needs an
   xrBeginFrame before it is called again). */
static volatile LONG g_waited;          /* 1: waited, not yet given to a slot */
static volatile LONG g_inFlight;        /* frames given to slots and not begun yet by the render thread */
static XrFrameState g_waitState;

/* ------------------------------------------------------------------ open: loader, instance, system */

static int has_ext(XrExtensionProperties* p, uint32_t n, const char* name)
{
    for (uint32_t i = 0; i < n; i++) if (strcmp(p[i].extensionName, name) == 0) return 1;
    return 0;
}

EXPORT void bxr_close(void);

/* loaderPath: openxr_loader.dll. runtimeJson: a runtime to use instead of the system's active one, or NULL.
   Returns 0 with a headset found; otherwise an OpenXR error (or -1000 the loader would not load). */
EXPORT int bxr_open(const wchar_t* loaderPath, const wchar_t* runtimeJson, char* runtimeName, int nameLen, char* systemName, int sysLen)
{
    bxr_close();
    /* The loader reads XR_RUNTIME_JSON from the environment when it loads. */
    SetEnvironmentVariableW(L"XR_RUNTIME_JSON", runtimeJson && runtimeJson[0] ? runtimeJson : NULL);
    g_loader = LoadLibraryW(loaderPath);
    if (!g_loader) { xlog("could not load the OpenXR loader (%lu)", GetLastError()); return -1000; }
    pGetProc = (PFN_xrGetInstanceProcAddr)GetProcAddress(g_loader, "xrGetInstanceProcAddr");
    if (!pGetProc) { xlog("loader has no xrGetInstanceProcAddr"); return -1001; }
    LOAD(XR_NULL_HANDLE, xrCreateInstance);
    LOAD(XR_NULL_HANDLE, xrEnumerateInstanceExtensionProperties);

    uint32_t n = 0;
    CHK(p_xrEnumerateInstanceExtensionProperties(NULL, 0, &n, NULL));
    XrExtensionProperties* props = (XrExtensionProperties*)calloc(n ? n : 1, sizeof *props);
    for (uint32_t i = 0; i < n; i++) props[i].type = XR_TYPE_EXTENSION_PROPERTIES;
    XrResult r = p_xrEnumerateInstanceExtensionProperties(NULL, n, &n, props);
    if (XR_FAILED(r)) { free(props); xlog("extensions: %d", r); return r; }
    if (!has_ext(props, n, "XR_KHR_D3D11_enable")) { free(props); xlog("the runtime has no Direct3D 11 support"); return -1002; }
    const char* exts[2] = { "XR_KHR_D3D11_enable", NULL };
    uint32_t extCount = 1;
    g_hasLocalFloor = has_ext(props, n, "XR_EXT_local_floor");
    if (g_hasLocalFloor) exts[extCount++] = "XR_EXT_local_floor";
    free(props);

    XrInstanceCreateInfo ci = { XR_TYPE_INSTANCE_CREATE_INFO };
    strcpy_s(ci.applicationInfo.applicationName, sizeof ci.applicationInfo.applicationName, "Bendy and the Ink Machine VR");
    ci.applicationInfo.applicationVersion = 1;
    strcpy_s(ci.applicationInfo.engineName, sizeof ci.applicationInfo.engineName, "BendyVR");
    ci.applicationInfo.engineVersion = 1;
    ci.applicationInfo.apiVersion = XR_MAKE_VERSION(1, 0, 0);
    ci.enabledExtensionCount = extCount;
    ci.enabledExtensionNames = exts;
    CHK(p_xrCreateInstance(&ci, &g_instance));

    LOAD(g_instance, xrDestroyInstance); LOAD(g_instance, xrGetInstanceProperties); LOAD(g_instance, xrGetSystem);
    LOAD(g_instance, xrGetSystemProperties); LOAD(g_instance, xrEnumerateViewConfigurationViews);
    LOAD(g_instance, xrGetD3D11GraphicsRequirementsKHR); LOAD(g_instance, xrCreateSession); LOAD(g_instance, xrDestroySession);
    LOAD(g_instance, xrBeginSession); LOAD(g_instance, xrEndSession); LOAD(g_instance, xrRequestExitSession);
    LOAD(g_instance, xrEnumerateReferenceSpaces); LOAD(g_instance, xrCreateReferenceSpace); LOAD(g_instance, xrCreateActionSpace);
    LOAD(g_instance, xrLocateSpace); LOAD(g_instance, xrLocateViews); LOAD(g_instance, xrEnumerateSwapchainFormats);
    LOAD(g_instance, xrCreateSwapchain); LOAD(g_instance, xrEnumerateSwapchainImages); LOAD(g_instance, xrAcquireSwapchainImage);
    LOAD(g_instance, xrWaitSwapchainImage); LOAD(g_instance, xrReleaseSwapchainImage); LOAD(g_instance, xrWaitFrame);
    LOAD(g_instance, xrBeginFrame); LOAD(g_instance, xrEndFrame); LOAD(g_instance, xrPollEvent); LOAD(g_instance, xrStringToPath);
    LOAD(g_instance, xrCreateActionSet); LOAD(g_instance, xrCreateAction); LOAD(g_instance, xrSuggestInteractionProfileBindings);
    LOAD(g_instance, xrAttachSessionActionSets); LOAD(g_instance, xrSyncActions); LOAD(g_instance, xrGetActionStateBoolean);
    LOAD(g_instance, xrGetActionStateFloat); LOAD(g_instance, xrGetActionStateVector2f); LOAD(g_instance, xrGetActionStatePose);
    LOAD(g_instance, xrApplyHapticFeedback);

    XrInstanceProperties ip = { XR_TYPE_INSTANCE_PROPERTIES };
    if (XR_SUCCEEDED(p_xrGetInstanceProperties(g_instance, &ip)) && runtimeName && nameLen > 0)
        strncpy_s(runtimeName, nameLen, ip.runtimeName, _TRUNCATE);

    XrSystemGetInfo sg = { XR_TYPE_SYSTEM_GET_INFO, NULL, XR_FORM_FACTOR_HEAD_MOUNTED_DISPLAY };
    r = p_xrGetSystem(g_instance, &sg, &g_system);
    if (XR_FAILED(r)) { xlog("no headset (%d)", r); return r; }
    XrSystemProperties sp = { XR_TYPE_SYSTEM_PROPERTIES };
    if (XR_SUCCEEDED(p_xrGetSystemProperties(g_instance, g_system, &sp)) && systemName && sysLen > 0)
        strncpy_s(systemName, sysLen, sp.systemName, _TRUNCATE);

    XrViewConfigurationView views[2] = { { XR_TYPE_VIEW_CONFIGURATION_VIEW }, { XR_TYPE_VIEW_CONFIGURATION_VIEW } };
    uint32_t vc = 0;
    CHK(p_xrEnumerateViewConfigurationViews(g_instance, g_system, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, 2, &vc, views));
    g_recW = views[0].recommendedImageRectWidth;
    g_recH = views[0].recommendedImageRectHeight;
    return 0;
}

EXPORT void bxr_view_size(uint32_t* w, uint32_t* h) { *w = g_recW; *h = g_recH; }

/* ------------------------------------------------------------------ actions */

enum { A_TRIGGER, A_GRIP, A_PRIMARY, A_SECONDARY, A_MENU, A_STICK, A_STICK_CLICK, A_THUMB_TOUCH, A_TRIGGER_TOUCH, A_POSE, A_HAPTIC, A_COUNT };
static XrActionSet g_set;
static XrAction g_act[A_COUNT];

static XrPath path(const char* s) { XrPath p = 0; p_xrStringToPath(g_instance, s, &p); return p; }

static int make_action(int i, const char* name, const char* label, XrActionType type)
{
    XrActionCreateInfo ci = { XR_TYPE_ACTION_CREATE_INFO };
    strcpy_s(ci.actionName, sizeof ci.actionName, name);
    strcpy_s(ci.localizedActionName, sizeof ci.localizedActionName, label);
    ci.actionType = type;
    ci.countSubactionPaths = 2;
    ci.subactionPaths = g_hand;
    CHK(p_xrCreateAction(g_set, &ci, &g_act[i]));
    return 0;
}

typedef struct Bind { int action; const char* path; } Bind;

static void suggest(const char* profile, const Bind* b, int count)
{
    XrActionSuggestedBinding s[64];
    int n = 0;
    for (int i = 0; i < count && n < 64; i++)
    {
        XrPath p = path(b[i].path);
        if (!p) continue;
        s[n].action = g_act[b[i].action]; s[n].binding = p; n++;
    }
    XrInteractionProfileSuggestedBinding sb = { XR_TYPE_INTERACTION_PROFILE_SUGGESTED_BINDING };
    sb.interactionProfile = path(profile);
    sb.countSuggestedBindings = n;
    sb.suggestedBindings = s;
    XrResult r = p_xrSuggestInteractionProfileBindings(g_instance, &sb);
    if (XR_FAILED(r)) xlog("bindings for %s not taken (%d)", profile, r);
}

#define BOTH(a, sub) { a, "/user/hand/left/input/" sub }, { a, "/user/hand/right/input/" sub }

static int make_actions(void)
{
    g_hand[0] = path("/user/hand/left");
    g_hand[1] = path("/user/hand/right");
    XrActionSetCreateInfo si = { XR_TYPE_ACTION_SET_CREATE_INFO };
    strcpy_s(si.actionSetName, sizeof si.actionSetName, "main");
    strcpy_s(si.localizedActionSetName, sizeof si.localizedActionSetName, "Bendy VR");
    CHK(p_xrCreateActionSet(g_instance, &si, &g_set));
    int r = 0;
    r |= make_action(A_TRIGGER, "trigger", "Trigger", XR_ACTION_TYPE_FLOAT_INPUT);
    r |= make_action(A_GRIP, "grip", "Grip", XR_ACTION_TYPE_FLOAT_INPUT);
    r |= make_action(A_PRIMARY, "primary", "Lower button (jump)", XR_ACTION_TYPE_BOOLEAN_INPUT);
    r |= make_action(A_SECONDARY, "secondary", "Upper button (seeing tool, back)", XR_ACTION_TYPE_BOOLEAN_INPUT);
    r |= make_action(A_MENU, "menu", "Pause", XR_ACTION_TYPE_BOOLEAN_INPUT);
    r |= make_action(A_STICK, "stick", "Move / turn", XR_ACTION_TYPE_VECTOR2F_INPUT);
    r |= make_action(A_STICK_CLICK, "stick_click", "Run / crouch", XR_ACTION_TYPE_BOOLEAN_INPUT);
    r |= make_action(A_THUMB_TOUCH, "thumb_touch", "Thumb resting", XR_ACTION_TYPE_BOOLEAN_INPUT);
    r |= make_action(A_TRIGGER_TOUCH, "trigger_touch", "Finger on trigger", XR_ACTION_TYPE_BOOLEAN_INPUT);
    r |= make_action(A_POSE, "hand_pose", "Hand", XR_ACTION_TYPE_POSE_INPUT);
    r |= make_action(A_HAPTIC, "haptic", "Rumble", XR_ACTION_TYPE_VIBRATION_OUTPUT);
    if (r) return r;

    static const Bind touch[] = {
        BOTH(A_TRIGGER, "trigger/value"), BOTH(A_GRIP, "squeeze/value"),
        { A_PRIMARY, "/user/hand/left/input/x/click" }, { A_PRIMARY, "/user/hand/right/input/a/click" },
        { A_SECONDARY, "/user/hand/left/input/y/click" }, { A_SECONDARY, "/user/hand/right/input/b/click" },
        { A_MENU, "/user/hand/left/input/menu/click" },
        BOTH(A_STICK, "thumbstick"), BOTH(A_STICK_CLICK, "thumbstick/click"),
        BOTH(A_THUMB_TOUCH, "thumbstick/touch"), { A_THUMB_TOUCH, "/user/hand/left/input/x/touch" },
        { A_THUMB_TOUCH, "/user/hand/left/input/y/touch" }, { A_THUMB_TOUCH, "/user/hand/right/input/a/touch" },
        { A_THUMB_TOUCH, "/user/hand/right/input/b/touch" }, BOTH(A_THUMB_TOUCH, "thumbrest/touch"),
        BOTH(A_TRIGGER_TOUCH, "trigger/touch"),
        BOTH(A_POSE, "grip/pose"), { A_HAPTIC, "/user/hand/left/output/haptic" }, { A_HAPTIC, "/user/hand/right/output/haptic" },
    };
    static const Bind index[] = {
        BOTH(A_TRIGGER, "trigger/value"), BOTH(A_GRIP, "squeeze/value"),
        BOTH(A_PRIMARY, "a/click"), BOTH(A_SECONDARY, "b/click"),
        BOTH(A_STICK, "thumbstick"), BOTH(A_STICK_CLICK, "thumbstick/click"),
        BOTH(A_THUMB_TOUCH, "thumbstick/touch"), BOTH(A_THUMB_TOUCH, "a/touch"), BOTH(A_THUMB_TOUCH, "b/touch"),
        BOTH(A_THUMB_TOUCH, "trackpad/touch"), BOTH(A_TRIGGER_TOUCH, "trigger/touch"),
        BOTH(A_POSE, "grip/pose"), { A_HAPTIC, "/user/hand/left/output/haptic" }, { A_HAPTIC, "/user/hand/right/output/haptic" },
    };
    static const Bind wmr[] = {
        BOTH(A_TRIGGER, "trigger/value"), { A_GRIP, "/user/hand/left/input/squeeze/click" }, { A_GRIP, "/user/hand/right/input/squeeze/click" },
        BOTH(A_PRIMARY, "trackpad/click"), { A_SECONDARY, "/user/hand/right/input/menu/click" }, { A_MENU, "/user/hand/left/input/menu/click" },
        BOTH(A_STICK, "thumbstick"), BOTH(A_STICK_CLICK, "thumbstick/click"), BOTH(A_THUMB_TOUCH, "trackpad/touch"),
        BOTH(A_POSE, "grip/pose"), { A_HAPTIC, "/user/hand/left/output/haptic" }, { A_HAPTIC, "/user/hand/right/output/haptic" },
    };
    static const Bind vive[] = {
        BOTH(A_TRIGGER, "trigger/value"), { A_GRIP, "/user/hand/left/input/squeeze/click" }, { A_GRIP, "/user/hand/right/input/squeeze/click" },
        { A_PRIMARY, "/user/hand/right/input/trackpad/click" }, BOTH(A_SECONDARY, "menu/click"),
        { A_STICK, "/user/hand/left/input/trackpad" }, { A_STICK, "/user/hand/right/input/trackpad" },
        { A_STICK_CLICK, "/user/hand/left/input/trackpad/click" }, BOTH(A_THUMB_TOUCH, "trackpad/touch"),
        BOTH(A_POSE, "grip/pose"), { A_HAPTIC, "/user/hand/left/output/haptic" }, { A_HAPTIC, "/user/hand/right/output/haptic" },
    };
    static const Bind simple[] = {
        BOTH(A_TRIGGER, "select/click"), { A_MENU, "/user/hand/left/input/menu/click" }, { A_SECONDARY, "/user/hand/right/input/menu/click" },
        BOTH(A_POSE, "grip/pose"), { A_HAPTIC, "/user/hand/left/output/haptic" }, { A_HAPTIC, "/user/hand/right/output/haptic" },
    };
    suggest("/interaction_profiles/oculus/touch_controller", touch, sizeof touch / sizeof *touch);
    suggest("/interaction_profiles/valve/index_controller", index, sizeof index / sizeof *index);
    suggest("/interaction_profiles/microsoft/motion_controller", wmr, sizeof wmr / sizeof *wmr);
    suggest("/interaction_profiles/htc/vive_controller", vive, sizeof vive / sizeof *vive);
    suggest("/interaction_profiles/khr/simple_controller", simple, sizeof simple / sizeof *simple);
    return 0;
}

/* ------------------------------------------------------------------ start: session, spaces, swapchains */

static int64_t pick_format(DXGI_FORMAT src, const int64_t* have, uint32_t n)
{
    /* Same family as the eye textures (so a copy works), marked sRGB: the game renders in gamma space. */
    int64_t want[2];
    switch (src)
    {
    case DXGI_FORMAT_B8G8R8A8_TYPELESS: case DXGI_FORMAT_B8G8R8A8_UNORM: case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB:
        want[0] = DXGI_FORMAT_B8G8R8A8_UNORM_SRGB; want[1] = DXGI_FORMAT_B8G8R8A8_UNORM; break;
    default:
        want[0] = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB; want[1] = DXGI_FORMAT_R8G8B8A8_UNORM; break;
    }
    for (int w = 0; w < 2; w++) for (uint32_t i = 0; i < n; i++) if (have[i] == want[w]) return want[w];
    return 0;
}

static int make_space(XrReferenceSpaceType type, XrSpace* out)
{
    XrReferenceSpaceCreateInfo ci = { XR_TYPE_REFERENCE_SPACE_CREATE_INFO };
    ci.referenceSpaceType = type;
    ci.poseInReferenceSpace.orientation.w = 1.f;
    return p_xrCreateReferenceSpace(g_session, &ci, out);
}

/* anyTexture: one of Unity's D3D11 textures (its device is Unity's). w, h: each eye's picture. Returns 0 or an error;
   *floorKind: 3 stage (floor), 1000426000 local floor, 2 local (head height: the mod lifts it). */
EXPORT int bxr_start(void* anyTexture, uint32_t w, uint32_t h, int* floorKind)
{
    if (!g_instance || !anyTexture) return -1;
    ID3D11Resource* res = (ID3D11Resource*)anyTexture;
    ID3D11Resource_GetDevice(res, &g_device);
    if (!g_device) { xlog("no D3D11 device behind the texture"); return -3000; }
    ID3D11Device_GetImmediateContext(g_device, &g_context);
    DXGI_FORMAT srcFormat = DXGI_FORMAT_R8G8B8A8_UNORM;
    ID3D11Texture2D* t2 = NULL;
    if (SUCCEEDED(ID3D11Resource_QueryInterface(res, &IID_ID3D11Texture2D, (void**)&t2)) && t2)
    {
        D3D11_TEXTURE2D_DESC d; ID3D11Texture2D_GetDesc(t2, &d); srcFormat = d.Format; ID3D11Texture2D_Release(t2);
    }

    XrGraphicsRequirementsD3D11KHR req = { XR_TYPE_GRAPHICS_REQUIREMENTS_D3D11_KHR };
    CHK(p_xrGetD3D11GraphicsRequirementsKHR(g_instance, g_system, &req)); /* required before the session */
    XrGraphicsBindingD3D11KHR gb = { XR_TYPE_GRAPHICS_BINDING_D3D11_KHR, NULL, g_device };
    XrSessionCreateInfo sci = { XR_TYPE_SESSION_CREATE_INFO, &gb, 0, g_system };
    CHK(p_xrCreateSession(g_instance, &sci, &g_session));

    /* The floor: the play area's (stage), else the runtime's floor-level space, else head level. */
    *floorKind = XR_REFERENCE_SPACE_TYPE_STAGE;
    if (XR_FAILED(make_space(XR_REFERENCE_SPACE_TYPE_STAGE, &g_base)))
    {
        *floorKind = XR_REFERENCE_SPACE_TYPE_LOCAL_FLOOR_EXT;
        if (!g_hasLocalFloor || XR_FAILED(make_space(XR_REFERENCE_SPACE_TYPE_LOCAL_FLOOR_EXT, &g_base)))
        {
            *floorKind = XR_REFERENCE_SPACE_TYPE_LOCAL;
            CHK(make_space(XR_REFERENCE_SPACE_TYPE_LOCAL, &g_base));
        }
    }
    CHK(make_space(XR_REFERENCE_SPACE_TYPE_VIEW, &g_view));

    uint32_t nf = 0;
    CHK(p_xrEnumerateSwapchainFormats(g_session, 0, &nf, NULL));
    int64_t formats[64];
    if (nf > 64) nf = 64;
    CHK(p_xrEnumerateSwapchainFormats(g_session, nf, &nf, formats));
    int64_t fmt = pick_format(srcFormat, formats, nf);
    if (!fmt) { xlog("no swapchain format matches the eye textures (%d)", (int)srcFormat); return -3001; }

    g_width = w; g_height = h;
    for (int e = 0; e < 2; e++)
    {
        XrSwapchainCreateInfo ci = { XR_TYPE_SWAPCHAIN_CREATE_INFO };
        ci.usageFlags = XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT | XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT;
        ci.format = fmt; ci.sampleCount = 1; ci.width = w; ci.height = h; ci.faceCount = 1; ci.arraySize = 1; ci.mipCount = 1;
        CHK(p_xrCreateSwapchain(g_session, &ci, &g_swap[e]));
        uint32_t n = 0;
        CHK(p_xrEnumerateSwapchainImages(g_swap[e], 0, &n, NULL));
        XrSwapchainImageD3D11KHR imgs[8];
        if (n > 8) n = 8;
        for (uint32_t i = 0; i < n; i++) { imgs[i].type = XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR; imgs[i].next = NULL; imgs[i].texture = NULL; }
        CHK(p_xrEnumerateSwapchainImages(g_swap[e], n, &n, (XrSwapchainImageBaseHeader*)imgs));
        for (uint32_t i = 0; i < n; i++) g_swapTex[e][i] = (ID3D11Texture2D*)imgs[i].texture;
        g_swapCount[e] = n;
    }

    int r = make_actions();
    if (r) return r;
    for (int hnd = 0; hnd < 2; hnd++)
    {
        XrActionSpaceCreateInfo ai = { XR_TYPE_ACTION_SPACE_CREATE_INFO };
        ai.action = g_act[A_POSE]; ai.subactionPath = g_hand[hnd]; ai.poseInActionSpace.orientation.w = 1.f;
        CHK(p_xrCreateActionSpace(g_session, &ai, &g_handSpace[hnd]));
    }
    XrSessionActionSetsAttachInfo at = { XR_TYPE_SESSION_ACTION_SETS_ATTACH_INFO, NULL, 1, &g_set };
    CHK(p_xrAttachSessionActionSets(g_session, &at));
    xlog("session made: eyes %ux%u, swapchain format %lld (eye textures %d), %u+%u images", w, h, (long long)fmt, (int)srcFormat, g_swapCount[0], g_swapCount[1]);
    return 0;
}

static CRITICAL_SECTION g_texLock;
static int g_texLockInit;

/* Held with a reference of the plugin's own: the game can drop its textures (a restart to the menu) while a copy is due. */
EXPORT void bxr_set_textures(void* left, void* right)
{
    if (!g_texLockInit) { InitializeCriticalSection(&g_texLock); g_texLockInit = 1; }
    ID3D11Resource* n[2] = { (ID3D11Resource*)left, (ID3D11Resource*)right };
    for (int e = 0; e < 2; e++) if (n[e]) ID3D11Resource_AddRef(n[e]);
    EnterCriticalSection(&g_texLock);
    ID3D11Resource* old[2] = { g_src[0], g_src[1] };
    g_src[0] = n[0]; g_src[1] = n[1];
    LeaveCriticalSection(&g_texLock);
    for (int e = 0; e < 2; e++) if (old[e]) ID3D11Resource_Release(old[e]);
}

/* ------------------------------------------------------------------ main thread: events, poses, input */

/* Returns flags: 1 running, 2 visible, 4 focused, 8 the play space moved since the last call, 16 the runtime is
   closing the session (headset gone or the runtime quit). */
EXPORT int bxr_poll(void)
{
    if (!g_instance) return 16;
    XrEventDataBuffer ev;
    for (;;)
    {
        ev.type = XR_TYPE_EVENT_DATA_BUFFER; ev.next = NULL;
        XrResult r = p_xrPollEvent(g_instance, &ev);
        if (r != XR_SUCCESS) break;
        if (ev.type == XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED)
        {
            XrEventDataSessionStateChanged* s = (XrEventDataSessionStateChanged*)&ev;
            xlog("session state %d", (int)s->state);
            switch (s->state)
            {
            case XR_SESSION_STATE_READY: InterlockedExchange(&g_wantBegin, 1); break;
            case XR_SESSION_STATE_SYNCHRONIZED: InterlockedExchange(&g_visible, 0); InterlockedExchange(&g_focused, 0); break;
            case XR_SESSION_STATE_VISIBLE: InterlockedExchange(&g_visible, 1); InterlockedExchange(&g_focused, 0); break;
            case XR_SESSION_STATE_FOCUSED: InterlockedExchange(&g_visible, 1); InterlockedExchange(&g_focused, 1); break;
            case XR_SESSION_STATE_STOPPING: InterlockedExchange(&g_wantEnd, 1); break;
            case XR_SESSION_STATE_LOSS_PENDING: case XR_SESSION_STATE_EXITING: InterlockedExchange(&g_exit, 1); InterlockedExchange(&g_wantEnd, 1); break;
            default: break;
            }
        }
        else if (ev.type == XR_TYPE_EVENT_DATA_REFERENCE_SPACE_CHANGE_PENDING) InterlockedExchange(&g_recentered, 1);
        else if (ev.type == XR_TYPE_EVENT_DATA_INSTANCE_LOSS_PENDING) InterlockedExchange(&g_exit, 1);
    }
    int f = 0;
    if (g_running) f |= 1;
    if (g_visible) f |= 2;
    if (g_focused) f |= 4;
    if (InterlockedExchange(&g_recentered, 0)) f |= 8;
    if (g_exit) f |= 16;
    return f;
}

/* Main thread, once a frame before locating: waits for the runtime's next frame (this paces the game). Returns 1
   with a frame to draw for, 0 when there is none (no session running). A frame waited for but never submitted is
   used again rather than waited for twice. */
EXPORT int bxr_wait_frame(void)
{
    if (!g_session || !g_running) return 0;
    if (g_waited) return 1;
    if (g_inFlight > 1) return 0; /* the render thread is behind: never wait twice before it has begun a frame */
    XrFrameWaitInfo wi = { XR_TYPE_FRAME_WAIT_INFO };
    XrFrameState fs = { XR_TYPE_FRAME_STATE };
    XrResult r = p_xrWaitFrame(g_session, &wi, &fs);
    if (XR_FAILED(r)) { xlog("xrWaitFrame %d", r); return 0; }
    g_waitState = fs;
    InterlockedExchange64(&g_lastDisplayTime, fs.predictedDisplayTime);
    if (fs.predictedDisplayPeriod > 0) InterlockedExchange64(&g_period, fs.predictedDisplayPeriod);
    InterlockedExchange(&g_waited, 1);
    return 1;
}

static XrTime predicted(float framesAhead)
{
    LONG64 last = g_lastDisplayTime, period = g_period;
    if (framesAhead < 1.f) framesAhead = 1.f;
    return last + (LONG64)((framesAhead - 1.f) * (float)period);
}

/* out: [0..6] head (qx qy qz qw px py pz), [7] valid; then per eye [8 + e*11]: pose 7 + fov 4; [30] views valid;
   [31] display frequency. Returns the time the poses are for (also used for the hands), or 0 before the first frame. */
EXPORT int64_t bxr_locate(float framesAhead, float* out)
{
    out[7] = 0.f; out[30] = 0.f;
    if (!g_session || !g_running || !g_lastDisplayTime) return 0;
    XrTime t = g_waited ? g_waitState.predictedDisplayTime : predicted(framesAhead);
    XrSpaceLocation loc = { XR_TYPE_SPACE_LOCATION };
    if (XR_SUCCEEDED(p_xrLocateSpace(g_view, g_base, t, &loc))
        && (loc.locationFlags & XR_SPACE_LOCATION_ORIENTATION_VALID_BIT) && (loc.locationFlags & XR_SPACE_LOCATION_POSITION_VALID_BIT))
    {
        memcpy(out, &loc.pose, sizeof(float) * 7); out[7] = 1.f;
    }
    XrViewLocateInfo vi = { XR_TYPE_VIEW_LOCATE_INFO, NULL, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, t, g_base };
    XrViewState vs = { XR_TYPE_VIEW_STATE };
    XrView v[2] = { { XR_TYPE_VIEW }, { XR_TYPE_VIEW } };
    uint32_t n = 0;
    if (XR_SUCCEEDED(p_xrLocateViews(g_session, &vi, &vs, 2, &n, v)) && n == 2
        && (vs.viewStateFlags & XR_VIEW_STATE_ORIENTATION_VALID_BIT) && (vs.viewStateFlags & XR_VIEW_STATE_POSITION_VALID_BIT))
    {
        for (int e = 0; e < 2; e++) { memcpy(out + 8 + e * 11, &v[e].pose, sizeof(float) * 7); memcpy(out + 15 + e * 11, &v[e].fov, sizeof(float) * 4); }
        out[30] = 1.f;
    }
    out[31] = g_period > 0 ? 1e9f / (float)g_period : 0.f;
    return t;
}

/* The eye poses and lens angles a queued frame was rendered with (same layout as bxr_locate's eyes). */
EXPORT void bxr_store_slot(int slot, const float* eyes)
{
    Slot* s = &g_slots[slot & (SLOTS - 1)];
    for (int e = 0; e < 2; e++) { memcpy(&s->pose[e], eyes + e * 11, sizeof(float) * 7); memcpy(&s->fov[e], eyes + 7 + e * 11, sizeof(float) * 4); }
    /* The waited frame goes with this slot: the render thread begins and ends it when it submits the slot. */
    if (InterlockedExchange(&g_waited, 0))
    {
        s->displayTime = g_waitState.predictedDisplayTime;
        s->shouldRender = g_waitState.shouldRender ? 1 : 0;
        InterlockedIncrement(&g_inFlight);
        InterlockedExchange(&s->hasFrame, 1);
    }
    else InterlockedExchange(&s->hasFrame, 0);
    InterlockedExchange(&s->valid, 1);
}

typedef struct BxrHand
{
    float trigger, grip, stickX, stickY;
    int32_t primary, secondary, menu, stickClick, thumbTouch, triggerTouch, poseValid, velocityValid;
    float pose[7];      /* qx qy qz qw px py pz: the grip pose, OpenXR axes */
    float velocity[3];
} BxrHand;

static float get_float(int a, int h)
{
    XrActionStateGetInfo gi = { XR_TYPE_ACTION_STATE_GET_INFO, NULL, g_act[a], g_hand[h] };
    XrActionStateFloat s = { XR_TYPE_ACTION_STATE_FLOAT };
    return XR_SUCCEEDED(p_xrGetActionStateFloat(g_session, &gi, &s)) && s.isActive ? s.currentState : 0.f;
}

static int get_bool(int a, int h)
{
    XrActionStateGetInfo gi = { XR_TYPE_ACTION_STATE_GET_INFO, NULL, g_act[a], g_hand[h] };
    XrActionStateBoolean s = { XR_TYPE_ACTION_STATE_BOOLEAN };
    return XR_SUCCEEDED(p_xrGetActionStateBoolean(g_session, &gi, &s)) && s.isActive && s.currentState;
}

/* Reads both controllers for time t (from bxr_locate). Returns 0, or 1 when input is not available (not focused). */
EXPORT int bxr_input(int64_t t, BxrHand* hands)
{
    memset(hands, 0, sizeof(BxrHand) * 2);
    if (!g_session || !g_running || !g_focused) return 1;
    XrActiveActionSet as = { g_set, XR_NULL_HANDLE };
    XrActionsSyncInfo si = { XR_TYPE_ACTIONS_SYNC_INFO, NULL, 1, &as };
    if (XR_FAILED(p_xrSyncActions(g_session, &si))) return 1;
    for (int h = 0; h < 2; h++)
    {
        BxrHand* o = &hands[h];
        o->trigger = get_float(A_TRIGGER, h);
        o->grip = get_float(A_GRIP, h);
        o->primary = get_bool(A_PRIMARY, h);
        o->secondary = get_bool(A_SECONDARY, h);
        o->menu = get_bool(A_MENU, h);
        o->stickClick = get_bool(A_STICK_CLICK, h);
        o->thumbTouch = get_bool(A_THUMB_TOUCH, h);
        o->triggerTouch = get_bool(A_TRIGGER_TOUCH, h);
        XrActionStateGetInfo gi = { XR_TYPE_ACTION_STATE_GET_INFO, NULL, g_act[A_STICK], g_hand[h] };
        XrActionStateVector2f v = { XR_TYPE_ACTION_STATE_VECTOR2F };
        if (XR_SUCCEEDED(p_xrGetActionStateVector2f(g_session, &gi, &v)) && v.isActive) { o->stickX = v.currentState.x; o->stickY = v.currentState.y; }

        XrSpaceVelocity vel = { XR_TYPE_SPACE_VELOCITY };
        XrSpaceLocation loc = { XR_TYPE_SPACE_LOCATION, &vel };
        if (t && XR_SUCCEEDED(p_xrLocateSpace(g_handSpace[h], g_base, t, &loc))
            && (loc.locationFlags & XR_SPACE_LOCATION_ORIENTATION_VALID_BIT) && (loc.locationFlags & XR_SPACE_LOCATION_POSITION_VALID_BIT))
        {
            memcpy(o->pose, &loc.pose, sizeof(float) * 7);
            o->poseValid = 1;
            if (vel.velocityFlags & XR_SPACE_VELOCITY_LINEAR_VALID_BIT)
            {
                o->velocity[0] = vel.linearVelocity.x; o->velocity[1] = vel.linearVelocity.y; o->velocity[2] = vel.linearVelocity.z;
                o->velocityValid = 1;
            }
        }
    }
    return 0;
}

EXPORT void bxr_haptic(int hand, float seconds, float frequency, float amplitude)
{
    if (!g_session || !g_running || !g_focused) return;
    XrHapticVibration v = { XR_TYPE_HAPTIC_VIBRATION };
    v.duration = (XrDuration)(seconds * 1e9f);
    v.frequency = frequency;
    v.amplitude = amplitude;
    XrHapticActionInfo hi = { XR_TYPE_HAPTIC_ACTION_INFO, NULL, g_act[A_HAPTIC], g_hand[hand & 1] };
    p_xrApplyHapticFeedback(g_session, &hi, (const XrHapticBaseHeader*)&v);
}

/* ------------------------------------------------------------------ render thread */

static int copy_eye(int e)
{
    uint32_t idx = 0;
    XrSwapchainImageAcquireInfo ai = { XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO };
    if (XR_FAILED(p_xrAcquireSwapchainImage(g_swap[e], &ai, &idx))) return 0;
    XrSwapchainImageWaitInfo wi = { XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO, NULL, 100000000 /* 100 ms */ };
    XrResult r = p_xrWaitSwapchainImage(g_swap[e], &wi);
    if (r == XR_SUCCESS && idx < g_swapCount[e] && g_swapTex[e][idx] && g_src[e])
        ID3D11DeviceContext_CopySubresourceRegion(g_context, (ID3D11Resource*)g_swapTex[e][idx], 0, 0, 0, 0, g_src[e], 0, NULL);
    XrSwapchainImageReleaseInfo ri = { XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO };
    p_xrReleaseSwapchainImage(g_swap[e], &ri);
    return r == XR_SUCCESS;
}

static void end_frame(Slot* s)
{
    XrCompositionLayerProjectionView pv[2];
    XrCompositionLayerProjection layer = { XR_TYPE_COMPOSITION_LAYER_PROJECTION };
    const XrCompositionLayerBaseHeader* layers[1] = { (const XrCompositionLayerBaseHeader*)&layer };
    XrFrameEndInfo ei = { XR_TYPE_FRAME_END_INFO };
    ei.displayTime = s->displayTime;
    ei.environmentBlendMode = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
    int copied = 0;
    if (s->shouldRender && s->valid && g_texLockInit)
    {
        EnterCriticalSection(&g_texLock);
        copied = g_src[0] && g_src[1] && copy_eye(0) && copy_eye(1);
        LeaveCriticalSection(&g_texLock);
    }
    if (copied)
    {
        for (int e = 0; e < 2; e++)
        {
            memset(&pv[e], 0, sizeof pv[e]);
            pv[e].type = XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW;
            pv[e].pose = s->pose[e];
            pv[e].fov = s->fov[e];
            pv[e].subImage.swapchain = g_swap[e];
            pv[e].subImage.imageRect.extent.width = (int32_t)g_width;
            pv[e].subImage.imageRect.extent.height = (int32_t)g_height;
        }
        layer.space = g_base;
        layer.viewCount = 2;
        layer.views = pv;
        ei.layerCount = 1;
        ei.layers = layers;
    }
    XrResult r = p_xrEndFrame(g_session, &ei);
    if (XR_FAILED(r)) xlog("xrEndFrame %d", r);
}

static void __stdcall on_render_event(int eventId)
{
    if (!g_session) return;
    /* Stop before start: a session stopped and made ready again in one go ends, then begins. */
    if (g_wantEnd)
    {
        if (g_running)
        {
            XrResult r = p_xrEndSession(g_session);
            xlog("xrEndSession %d", r);
            InterlockedExchange(&g_running, 0);
            InterlockedExchange64(&g_lastDisplayTime, 0);
            InterlockedExchange(&g_waited, 0);
            InterlockedExchange(&g_inFlight, 0);
            for (int i = 0; i < SLOTS; i++) InterlockedExchange(&g_slots[i].hasFrame, 0);
        }
        InterlockedExchange(&g_wantEnd, 0);
    }
    if (g_wantBegin && !g_running && !g_exit)
    {
        XrSessionBeginInfo bi = { XR_TYPE_SESSION_BEGIN_INFO, NULL, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO };
        XrResult r = p_xrBeginSession(g_session, &bi);
        xlog("xrBeginSession %d", r);
        InterlockedExchange(&g_wantBegin, 0);
        if (XR_SUCCEEDED(r)) InterlockedExchange(&g_running, 1);
    }
    if (!g_running) return;
    Slot* s = &g_slots[eventId & (SLOTS - 1)];
    if (!InterlockedExchange(&s->hasFrame, 0)) return; /* no frame was waited for this one */
    InterlockedDecrement(&g_inFlight);
    XrFrameBeginInfo bi = { XR_TYPE_FRAME_BEGIN_INFO };
    XrResult r = p_xrBeginFrame(g_session, &bi);
    if (XR_FAILED(r)) { xlog("xrBeginFrame %d", r); return; }
    end_frame(s);
}

EXPORT void* bxr_render_event(void) { return (void*)on_render_event; }

/* ------------------------------------------------------------------ teardown */

EXPORT void bxr_close(void)
{
    if (g_instance && p_xrDestroyInstance) p_xrDestroyInstance(g_instance); /* destroys the session, spaces, swapchains */
    g_instance = XR_NULL_HANDLE; g_session = XR_NULL_HANDLE; g_system = 0;
    g_running = g_focused = g_visible = g_exit = g_wantBegin = g_wantEnd = 0;
    g_lastDisplayTime = 0; g_waited = 0; g_inFlight = 0;
    for (int i = 0; i < SLOTS; i++) { g_slots[i].hasFrame = 0; g_slots[i].valid = 0; }
    bxr_set_textures(NULL, NULL);
    if (g_context) { ID3D11DeviceContext_Release(g_context); g_context = NULL; }
    if (g_device) { ID3D11Device_Release(g_device); g_device = NULL; }
    if (g_loader) { FreeLibrary(g_loader); g_loader = NULL; }
    pGetProc = NULL;
}
