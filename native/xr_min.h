/* The part of the OpenXR 1.0 API (Khronos, Apache-2.0) the mod uses, written out from the specification so the
   build needs no SDK. Layouts and enum values follow openxr.h / openxr_platform.h exactly. */
#pragma once
#include <stdint.h>

#define XRAPI_CALL __stdcall
#define XR_NULL_HANDLE 0
#define XR_MAKE_VERSION(maj, min, pat) ((((uint64_t)(maj) & 0xffffULL) << 48) | (((uint64_t)(min) & 0xffffULL) << 32) | ((uint64_t)(pat) & 0xffffffffULL))
#define XR_MAX_APPLICATION_NAME_SIZE 128
#define XR_MAX_ENGINE_NAME_SIZE 128
#define XR_MAX_RUNTIME_NAME_SIZE 128
#define XR_MAX_SYSTEM_NAME_SIZE 256
#define XR_MAX_EXTENSION_NAME_SIZE 128
#define XR_MAX_ACTION_SET_NAME_SIZE 64
#define XR_MAX_LOCALIZED_ACTION_SET_NAME_SIZE 128
#define XR_MAX_ACTION_NAME_SIZE 64
#define XR_MAX_LOCALIZED_ACTION_NAME_SIZE 128
#define XR_MIN_HAPTIC_DURATION -1
#define XR_FREQUENCY_UNSPECIFIED 0

typedef uint64_t XrVersion;
typedef uint64_t XrFlags64;
typedef uint64_t XrSystemId;
typedef uint64_t XrPath;
typedef uint32_t XrBool32;
typedef int64_t XrTime;
typedef int64_t XrDuration;
typedef int32_t XrResult;
typedef struct XrInstance_T* XrInstance;
typedef struct XrSession_T* XrSession;
typedef struct XrSpace_T* XrSpace;
typedef struct XrSwapchain_T* XrSwapchain;
typedef struct XrActionSet_T* XrActionSet;
typedef struct XrAction_T* XrAction;

#define XR_SUCCESS 0
#define XR_TIMEOUT_EXPIRED 1
#define XR_SESSION_LOSS_PENDING 3
#define XR_EVENT_UNAVAILABLE 4
#define XR_SPACE_BOUNDS_UNAVAILABLE 7
#define XR_SESSION_NOT_FOCUSED 8
#define XR_FRAME_DISCARDED 9
#define XR_SUCCEEDED(r) ((r) >= 0)
#define XR_FAILED(r) ((r) < 0)

typedef enum XrStructureType {
    XR_TYPE_UNKNOWN = 0,
    XR_TYPE_API_LAYER_PROPERTIES = 1,
    XR_TYPE_EXTENSION_PROPERTIES = 2,
    XR_TYPE_INSTANCE_CREATE_INFO = 3,
    XR_TYPE_SYSTEM_GET_INFO = 4,
    XR_TYPE_SYSTEM_PROPERTIES = 5,
    XR_TYPE_VIEW_LOCATE_INFO = 6,
    XR_TYPE_VIEW = 7,
    XR_TYPE_SESSION_CREATE_INFO = 8,
    XR_TYPE_SWAPCHAIN_CREATE_INFO = 9,
    XR_TYPE_SESSION_BEGIN_INFO = 10,
    XR_TYPE_VIEW_STATE = 11,
    XR_TYPE_FRAME_END_INFO = 12,
    XR_TYPE_HAPTIC_VIBRATION = 13,
    XR_TYPE_EVENT_DATA_BUFFER = 16,
    XR_TYPE_EVENT_DATA_INSTANCE_LOSS_PENDING = 17,
    XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED = 18,
    XR_TYPE_ACTION_STATE_BOOLEAN = 23,
    XR_TYPE_ACTION_STATE_FLOAT = 24,
    XR_TYPE_ACTION_STATE_VECTOR2F = 25,
    XR_TYPE_ACTION_STATE_POSE = 27,
    XR_TYPE_ACTION_SET_CREATE_INFO = 28,
    XR_TYPE_ACTION_CREATE_INFO = 29,
    XR_TYPE_INSTANCE_PROPERTIES = 32,
    XR_TYPE_FRAME_WAIT_INFO = 33,
    XR_TYPE_COMPOSITION_LAYER_PROJECTION = 35,
    XR_TYPE_COMPOSITION_LAYER_QUAD = 36,
    XR_TYPE_REFERENCE_SPACE_CREATE_INFO = 37,
    XR_TYPE_ACTION_SPACE_CREATE_INFO = 38,
    XR_TYPE_EVENT_DATA_REFERENCE_SPACE_CHANGE_PENDING = 40,
    XR_TYPE_VIEW_CONFIGURATION_VIEW = 41,
    XR_TYPE_SPACE_LOCATION = 42,
    XR_TYPE_SPACE_VELOCITY = 43,
    XR_TYPE_FRAME_STATE = 44,
    XR_TYPE_VIEW_CONFIGURATION_PROPERTIES = 45,
    XR_TYPE_FRAME_BEGIN_INFO = 46,
    XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW = 48,
    XR_TYPE_EVENT_DATA_EVENTS_LOST = 49,
    XR_TYPE_INTERACTION_PROFILE_SUGGESTED_BINDING = 51,
    XR_TYPE_EVENT_DATA_INTERACTION_PROFILE_CHANGED = 52,
    XR_TYPE_INTERACTION_PROFILE_STATE = 53,
    XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO = 55,
    XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO = 56,
    XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO = 57,
    XR_TYPE_ACTION_STATE_GET_INFO = 58,
    XR_TYPE_HAPTIC_ACTION_INFO = 59,
    XR_TYPE_SESSION_ACTION_SETS_ATTACH_INFO = 60,
    XR_TYPE_ACTIONS_SYNC_INFO = 61,
    XR_TYPE_GRAPHICS_BINDING_D3D11_KHR = 1000027000,
    XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR = 1000027001,
    XR_TYPE_GRAPHICS_REQUIREMENTS_D3D11_KHR = 1000027002,
    XR_STRUCTURE_TYPE_MAX_ENUM = 0x7FFFFFFF
} XrStructureType;

typedef enum XrFormFactor { XR_FORM_FACTOR_HEAD_MOUNTED_DISPLAY = 1, XR_FORM_FACTOR_MAX_ENUM = 0x7FFFFFFF } XrFormFactor;
typedef enum XrViewConfigurationType { XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO = 2, XR_VIEW_CONFIGURATION_TYPE_MAX_ENUM = 0x7FFFFFFF } XrViewConfigurationType;
typedef enum XrEnvironmentBlendMode { XR_ENVIRONMENT_BLEND_MODE_OPAQUE = 1, XR_ENVIRONMENT_BLEND_MODE_MAX_ENUM = 0x7FFFFFFF } XrEnvironmentBlendMode;
typedef enum XrReferenceSpaceType {
    XR_REFERENCE_SPACE_TYPE_VIEW = 1, XR_REFERENCE_SPACE_TYPE_LOCAL = 2, XR_REFERENCE_SPACE_TYPE_STAGE = 3,
    XR_REFERENCE_SPACE_TYPE_LOCAL_FLOOR_EXT = 1000426000, XR_REFERENCE_SPACE_TYPE_MAX_ENUM = 0x7FFFFFFF
} XrReferenceSpaceType;
typedef enum XrSessionState {
    XR_SESSION_STATE_UNKNOWN = 0, XR_SESSION_STATE_IDLE = 1, XR_SESSION_STATE_READY = 2, XR_SESSION_STATE_SYNCHRONIZED = 3,
    XR_SESSION_STATE_VISIBLE = 4, XR_SESSION_STATE_FOCUSED = 5, XR_SESSION_STATE_STOPPING = 6, XR_SESSION_STATE_LOSS_PENDING = 7,
    XR_SESSION_STATE_EXITING = 8, XR_SESSION_STATE_MAX_ENUM = 0x7FFFFFFF
} XrSessionState;
typedef enum XrActionType {
    XR_ACTION_TYPE_BOOLEAN_INPUT = 1, XR_ACTION_TYPE_FLOAT_INPUT = 2, XR_ACTION_TYPE_VECTOR2F_INPUT = 3,
    XR_ACTION_TYPE_POSE_INPUT = 4, XR_ACTION_TYPE_VIBRATION_OUTPUT = 100, XR_ACTION_TYPE_MAX_ENUM = 0x7FFFFFFF
} XrActionType;

typedef XrFlags64 XrInstanceCreateFlags;
typedef XrFlags64 XrSessionCreateFlags;
typedef XrFlags64 XrSwapchainCreateFlags;
typedef XrFlags64 XrSwapchainUsageFlags;
typedef XrFlags64 XrCompositionLayerFlags;
typedef XrFlags64 XrViewStateFlags;
typedef XrFlags64 XrSpaceLocationFlags;
typedef XrFlags64 XrSpaceVelocityFlags;

#define XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT 0x00000001
#define XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT 0x00000010
#define XR_SWAPCHAIN_USAGE_SAMPLED_BIT 0x00000020
#define XR_SPACE_LOCATION_ORIENTATION_VALID_BIT 0x00000001
#define XR_SPACE_LOCATION_POSITION_VALID_BIT 0x00000002
#define XR_SPACE_LOCATION_ORIENTATION_TRACKED_BIT 0x00000004
#define XR_SPACE_LOCATION_POSITION_TRACKED_BIT 0x00000008
#define XR_SPACE_VELOCITY_LINEAR_VALID_BIT 0x00000001
#define XR_VIEW_STATE_ORIENTATION_VALID_BIT 0x00000001
#define XR_VIEW_STATE_POSITION_VALID_BIT 0x00000002

typedef struct XrVector2f { float x, y; } XrVector2f;
typedef struct XrVector3f { float x, y, z; } XrVector3f;
typedef struct XrQuaternionf { float x, y, z, w; } XrQuaternionf;
typedef struct XrPosef { XrQuaternionf orientation; XrVector3f position; } XrPosef;
typedef struct XrFovf { float angleLeft, angleRight, angleUp, angleDown; } XrFovf;
typedef struct XrOffset2Di { int32_t x, y; } XrOffset2Di;
typedef struct XrExtent2Di { int32_t width, height; } XrExtent2Di;
typedef struct XrRect2Di { XrOffset2Di offset; XrExtent2Di extent; } XrRect2Di;

typedef struct XrApplicationInfo {
    char applicationName[XR_MAX_APPLICATION_NAME_SIZE];
    uint32_t applicationVersion;
    char engineName[XR_MAX_ENGINE_NAME_SIZE];
    uint32_t engineVersion;
    XrVersion apiVersion;
} XrApplicationInfo;

typedef struct XrInstanceCreateInfo {
    XrStructureType type; const void* next;
    XrInstanceCreateFlags createFlags;
    XrApplicationInfo applicationInfo;
    uint32_t enabledApiLayerCount; const char* const* enabledApiLayerNames;
    uint32_t enabledExtensionCount; const char* const* enabledExtensionNames;
} XrInstanceCreateInfo;

typedef struct XrExtensionProperties {
    XrStructureType type; void* next;
    char extensionName[XR_MAX_EXTENSION_NAME_SIZE];
    uint32_t extensionVersion;
} XrExtensionProperties;

typedef struct XrInstanceProperties {
    XrStructureType type; void* next;
    XrVersion runtimeVersion;
    char runtimeName[XR_MAX_RUNTIME_NAME_SIZE];
} XrInstanceProperties;

typedef struct XrSystemGetInfo { XrStructureType type; const void* next; XrFormFactor formFactor; } XrSystemGetInfo;

typedef struct XrSystemGraphicsProperties { uint32_t maxSwapchainImageHeight, maxSwapchainImageWidth, maxLayerCount; } XrSystemGraphicsProperties;
typedef struct XrSystemTrackingProperties { XrBool32 orientationTracking, positionTracking; } XrSystemTrackingProperties;
typedef struct XrSystemProperties {
    XrStructureType type; void* next;
    XrSystemId systemId; uint32_t vendorId;
    char systemName[XR_MAX_SYSTEM_NAME_SIZE];
    XrSystemGraphicsProperties graphicsProperties;
    XrSystemTrackingProperties trackingProperties;
} XrSystemProperties;

typedef struct XrViewConfigurationView {
    XrStructureType type; void* next;
    uint32_t recommendedImageRectWidth, maxImageRectWidth;
    uint32_t recommendedImageRectHeight, maxImageRectHeight;
    uint32_t recommendedSwapchainSampleCount, maxSwapchainSampleCount;
} XrViewConfigurationView;

typedef struct LUID_ { uint32_t LowPart; int32_t HighPart; } XrLuid_;
typedef struct XrGraphicsRequirementsD3D11KHR {
    XrStructureType type; void* next;
    XrLuid_ adapterLuid;
    int32_t minFeatureLevel; /* D3D_FEATURE_LEVEL */
} XrGraphicsRequirementsD3D11KHR;

typedef struct XrGraphicsBindingD3D11KHR { XrStructureType type; const void* next; void* device; } XrGraphicsBindingD3D11KHR;

typedef struct XrSessionCreateInfo {
    XrStructureType type; const void* next;
    XrSessionCreateFlags createFlags;
    XrSystemId systemId;
} XrSessionCreateInfo;

typedef struct XrSessionBeginInfo { XrStructureType type; const void* next; XrViewConfigurationType primaryViewConfigurationType; } XrSessionBeginInfo;

typedef struct XrReferenceSpaceCreateInfo {
    XrStructureType type; const void* next;
    XrReferenceSpaceType referenceSpaceType;
    XrPosef poseInReferenceSpace;
} XrReferenceSpaceCreateInfo;

typedef struct XrSwapchainCreateInfo {
    XrStructureType type; const void* next;
    XrSwapchainCreateFlags createFlags;
    XrSwapchainUsageFlags usageFlags;
    int64_t format;
    uint32_t sampleCount, width, height, faceCount, arraySize, mipCount;
} XrSwapchainCreateInfo;

typedef struct XrSwapchainImageBaseHeader { XrStructureType type; void* next; } XrSwapchainImageBaseHeader;
typedef struct XrSwapchainImageD3D11KHR { XrStructureType type; void* next; void* texture; } XrSwapchainImageD3D11KHR;
typedef struct XrSwapchainImageAcquireInfo { XrStructureType type; const void* next; } XrSwapchainImageAcquireInfo;
typedef struct XrSwapchainImageWaitInfo { XrStructureType type; const void* next; XrDuration timeout; } XrSwapchainImageWaitInfo;
typedef struct XrSwapchainImageReleaseInfo { XrStructureType type; const void* next; } XrSwapchainImageReleaseInfo;

typedef struct XrFrameWaitInfo { XrStructureType type; const void* next; } XrFrameWaitInfo;
typedef struct XrFrameState {
    XrStructureType type; void* next;
    XrTime predictedDisplayTime;
    XrDuration predictedDisplayPeriod;
    XrBool32 shouldRender;
} XrFrameState;
typedef struct XrFrameBeginInfo { XrStructureType type; const void* next; } XrFrameBeginInfo;

typedef struct XrCompositionLayerBaseHeader { XrStructureType type; const void* next; XrCompositionLayerFlags layerFlags; XrSpace space; } XrCompositionLayerBaseHeader;
typedef struct XrSwapchainSubImage { XrSwapchain swapchain; XrRect2Di imageRect; uint32_t imageArrayIndex; } XrSwapchainSubImage;
typedef struct XrCompositionLayerProjectionView {
    XrStructureType type; const void* next;
    XrPosef pose; XrFovf fov; XrSwapchainSubImage subImage;
} XrCompositionLayerProjectionView;
typedef struct XrCompositionLayerProjection {
    XrStructureType type; const void* next;
    XrCompositionLayerFlags layerFlags; XrSpace space;
    uint32_t viewCount; const XrCompositionLayerProjectionView* views;
} XrCompositionLayerProjection;
typedef struct XrFrameEndInfo {
    XrStructureType type; const void* next;
    XrTime displayTime;
    XrEnvironmentBlendMode environmentBlendMode;
    uint32_t layerCount; const XrCompositionLayerBaseHeader* const* layers;
} XrFrameEndInfo;

typedef struct XrViewLocateInfo {
    XrStructureType type; const void* next;
    XrViewConfigurationType viewConfigurationType;
    XrTime displayTime; XrSpace space;
} XrViewLocateInfo;
typedef struct XrViewState { XrStructureType type; void* next; XrViewStateFlags viewStateFlags; } XrViewState;
typedef struct XrView { XrStructureType type; void* next; XrPosef pose; XrFovf fov; } XrView;

typedef struct XrSpaceLocation { XrStructureType type; void* next; XrSpaceLocationFlags locationFlags; XrPosef pose; } XrSpaceLocation;
typedef struct XrSpaceVelocity {
    XrStructureType type; void* next;
    XrSpaceVelocityFlags velocityFlags;
    XrVector3f linearVelocity, angularVelocity;
} XrSpaceVelocity;

typedef struct XrEventDataBuffer { XrStructureType type; const void* next; uint8_t varying[4000]; } XrEventDataBuffer;
typedef struct XrEventDataSessionStateChanged {
    XrStructureType type; const void* next;
    XrSession session; XrSessionState state; XrTime time;
} XrEventDataSessionStateChanged;

typedef struct XrActionSetCreateInfo {
    XrStructureType type; const void* next;
    char actionSetName[XR_MAX_ACTION_SET_NAME_SIZE];
    char localizedActionSetName[XR_MAX_LOCALIZED_ACTION_SET_NAME_SIZE];
    uint32_t priority;
} XrActionSetCreateInfo;
typedef struct XrActionCreateInfo {
    XrStructureType type; const void* next;
    char actionName[XR_MAX_ACTION_NAME_SIZE];
    XrActionType actionType;
    uint32_t countSubactionPaths; const XrPath* subactionPaths;
    char localizedActionName[XR_MAX_LOCALIZED_ACTION_NAME_SIZE];
} XrActionCreateInfo;
typedef struct XrActionSuggestedBinding { XrAction action; XrPath binding; } XrActionSuggestedBinding;
typedef struct XrInteractionProfileSuggestedBinding {
    XrStructureType type; const void* next;
    XrPath interactionProfile;
    uint32_t countSuggestedBindings; const XrActionSuggestedBinding* suggestedBindings;
} XrInteractionProfileSuggestedBinding;
typedef struct XrSessionActionSetsAttachInfo {
    XrStructureType type; const void* next;
    uint32_t countActionSets; const XrActionSet* actionSets;
} XrSessionActionSetsAttachInfo;
typedef struct XrActiveActionSet { XrActionSet actionSet; XrPath subactionPath; } XrActiveActionSet;
typedef struct XrActionsSyncInfo {
    XrStructureType type; const void* next;
    uint32_t countActiveActionSets; const XrActiveActionSet* activeActionSets;
} XrActionsSyncInfo;
typedef struct XrActionStateGetInfo { XrStructureType type; const void* next; XrAction action; XrPath subactionPath; } XrActionStateGetInfo;
typedef struct XrActionStateBoolean {
    XrStructureType type; void* next;
    XrBool32 currentState, changedSinceLastSync; XrTime lastChangeTime; XrBool32 isActive;
} XrActionStateBoolean;
typedef struct XrActionStateFloat {
    XrStructureType type; void* next;
    float currentState; XrBool32 changedSinceLastSync; XrTime lastChangeTime; XrBool32 isActive;
} XrActionStateFloat;
typedef struct XrActionStateVector2f {
    XrStructureType type; void* next;
    XrVector2f currentState; XrBool32 changedSinceLastSync; XrTime lastChangeTime; XrBool32 isActive;
} XrActionStateVector2f;
typedef struct XrActionStatePose { XrStructureType type; void* next; XrBool32 isActive; } XrActionStatePose;
typedef struct XrActionSpaceCreateInfo {
    XrStructureType type; const void* next;
    XrAction action; XrPath subactionPath; XrPosef poseInActionSpace;
} XrActionSpaceCreateInfo;
typedef struct XrHapticActionInfo { XrStructureType type; const void* next; XrAction action; XrPath subactionPath; } XrHapticActionInfo;
typedef struct XrHapticBaseHeader { XrStructureType type; const void* next; } XrHapticBaseHeader;
typedef struct XrHapticVibration {
    XrStructureType type; const void* next;
    XrDuration duration; float frequency; float amplitude;
} XrHapticVibration;

typedef void (XRAPI_CALL *PFN_xrVoidFunction)(void);
typedef XrResult (XRAPI_CALL *PFN_xrGetInstanceProcAddr)(XrInstance, const char*, PFN_xrVoidFunction*);
