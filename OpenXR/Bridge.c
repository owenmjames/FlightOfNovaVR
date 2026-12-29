// Win64 Unity D3D11 OpenXR bridge. Only the render callback touches the
// immediate context. Prediction and metering never modify the frame being submitted.
#include <stdint.h>
#include <stddef.h>
typedef struct { unsigned low; int high; } LUID;
typedef int D3D_FEATURE_LEVEL;
typedef struct Com { void **methods; } Com;
typedef Com ID3D11Device, ID3D11Texture2D;
#define XR_USE_GRAPHICS_API_D3D11
#include <openxr/openxr_platform.h>
#ifdef _WIN32
#define API __declspec(dllexport)
int _fltused;
void *memset(void *dst, int c, size_t n) {
    volatile unsigned char *p = dst;
    while (n--) *p++ = (unsigned char)c;
    return dst;
}
#else
#include <string.h>
#define API
#endif
#ifdef _WIN32
__declspec(dllimport) int QueryPerformanceCounter(int64_t *);
__declspec(dllimport) int QueryPerformanceFrequency(int64_t *);
static double tickMs;
static double now(void) {
    int64_t ticks;
    QueryPerformanceCounter(&ticks);
    return ticks*tickMs;
}
#else
#include <time.h>
static double now(void) {
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC,&t);
    return t.tv_sec*1000.0+t.tv_nsec*1e-6;
}
#endif

// Win64 COM slots from ID3D11DeviceChild, ID3D11Device and ID3D11DeviceContext.
static void release(Com *object) {
    if (object) ((unsigned (*)(Com *))object->methods[2])(object);
}
typedef struct {
    XrSwapchain handle;
    XrSwapchainImageD3D11KHR images[16];
    int width, height;
    Com *lastReleasedSource;
} Chain;
typedef struct { int width, height, format; } Size;
typedef struct { XrPosef pose; XrFovf fov; } Eye;
typedef struct {
    Com *left, *right, *menu;
    XrPosef menuPose;
    float width, height;
} Submission;
static struct {
    XrInstance instance;
    XrSession session;
    XrSpace space;
    Com *device, *context;
    Chain chains[3];
    XrView views[2];
    XrTime time;
    XrFrameState next;
    int waited, stopping, exiting;
    XrDuration period;
    // Worker writes waitMs. The render callback writes the last four timers.
    // The caller reads these only after joining both operations.
    double waitMs, consumedWait, beginMs, locateMs, queuedAt, queueMs, acquireMs, imageMs, endMs;
    int running, begun, format;
    Submission submit;
    int repeatMenu;
    XrInstanceProperties properties;
} xr;
_Static_assert(sizeof(Eye)==44 && sizeof(Submission)==64 && offsetof(Submission,width)==52, "managed layout");
static int pending, result;
static const char *stage = "idle";
#define CHECK(call) do { XrResult status = (call); if (XR_FAILED(status)) { stage = #call; return status; } } while (0)
#define FAIL(msg) do { stage = msg; return XR_ERROR_RUNTIME_FAILURE; } while (0)
API const char *LastStage(void) { return stage; }
API const char *Runtime(void) { return xr.properties.runtimeName; }
API int Busy(void) { return __atomic_load_n(&pending, __ATOMIC_ACQUIRE); }
API int FrameResult(void) { return result; }

static int createChain(Chain *chain, int w, int h) {
    XrSwapchainCreateInfo info = { XR_TYPE_SWAPCHAIN_CREATE_INFO };
    info.usageFlags = XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT | XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT;
    info.format = xr.format;
    info.width = w;
    info.height = h;
    info.sampleCount = info.faceCount = info.arraySize = info.mipCount = 1;
    CHECK(xrCreateSwapchain(xr.session, &info, &chain->handle));
    uint32_t count;
    for (int i=0; i<16; ++i) chain->images[i].type = XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR;
    CHECK(xrEnumerateSwapchainImages(chain->handle,16,&count,(XrSwapchainImageBaseHeader*)chain->images));
    chain->width = w;
    chain->height = h;
    return 0;
}
API int StartXR(Com *texture, float scale, Size *size) {
    if (!texture) FAIL("missing Unity D3D11 texture");
    if (Busy()) FAIL("previous render callback pending");
    if (xr.instance) FAIL("OpenXR instance already exists");
    if (!size) FAIL("missing eye size buffer");
    result = 0;
#ifdef _WIN32
    int64_t freq;
    QueryPerformanceFrequency(&freq);
    tickMs=1000.0/freq;
#endif
    const char *extension = XR_KHR_D3D11_ENABLE_EXTENSION_NAME;
    XrInstanceCreateInfo ci = { XR_TYPE_INSTANCE_CREATE_INFO };
    ci.applicationInfo = (XrApplicationInfo){"Flight of Nova VR", 5, "Unity", 6, XR_MAKE_VERSION(1,0,0)};
    ci.enabledExtensionCount = 1;
    ci.enabledExtensionNames = &extension;
    CHECK(xrCreateInstance(&ci,&xr.instance));
    xr.properties.type = XR_TYPE_INSTANCE_PROPERTIES;
    CHECK(xrGetInstanceProperties(xr.instance,&xr.properties));
    XrSystemGetInfo sys = { XR_TYPE_SYSTEM_GET_INFO, NULL, XR_FORM_FACTOR_HEAD_MOUNTED_DISPLAY };
    XrSystemId id;
    CHECK(xrGetSystem(xr.instance,&sys,&id));
    PFN_xrGetD3D11GraphicsRequirementsKHR requirements = NULL;
    CHECK(xrGetInstanceProcAddr(xr.instance,"xrGetD3D11GraphicsRequirementsKHR",(PFN_xrVoidFunction*)&requirements));
    XrGraphicsRequirementsD3D11KHR req = { XR_TYPE_GRAPHICS_REQUIREMENTS_D3D11_KHR };
    CHECK(requirements(xr.instance,id,&req));
    ((void (*)(Com*,Com**))texture->methods[3])(texture,&xr.device);
    if (!xr.device || ((int (*)(Com*))xr.device->methods[37])(xr.device) < req.minFeatureLevel)
        FAIL("D3D11 feature level");
    ((void (*)(Com*,Com**))xr.device->methods[40])(xr.device,&xr.context);
    if (!xr.context) FAIL("D3D11 immediate context");
    XrGraphicsBindingD3D11KHR binding = { XR_TYPE_GRAPHICS_BINDING_D3D11_KHR, NULL, xr.device };
    XrSessionCreateInfo session = { XR_TYPE_SESSION_CREATE_INFO, &binding, 0, id };
    CHECK(xrCreateSession(xr.instance,&session,&xr.session));
    XrReferenceSpaceCreateInfo space = { XR_TYPE_REFERENCE_SPACE_CREATE_INFO, NULL, XR_REFERENCE_SPACE_TYPE_LOCAL };
    space.poseInReferenceSpace.orientation.w = 1;
    CHECK(xrCreateReferenceSpace(xr.session,&space,&xr.space));
    uint32_t count;
    XrViewConfigurationView views[2] = {{XR_TYPE_VIEW_CONFIGURATION_VIEW},{XR_TYPE_VIEW_CONFIGURATION_VIEW}};
    CHECK(xrEnumerateViewConfigurationViews(xr.instance,id,XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO,2,&count,views));
    if (count != 2) FAIL("runtime needs stereo views");
    int64_t formats[128];
    CHECK(xrEnumerateSwapchainFormats(xr.session,128,&count,formats));
    // DXGI_FORMAT_R8G8B8A8_UNORM_SRGB or B8G8R8A8_UNORM_SRGB.
    for (uint32_t i=0;i<count;i++)
        if (formats[i]==29 || formats[i]==91) { xr.format=(int)formats[i]; break; }
    if (!xr.format) FAIL("runtime lacks RGBA8/BGRA8 sRGB swapchains");
    for (int i=0;i<2;i++) {
        int w=(int)(views[i].recommendedImageRectWidth*scale);
        int h=(int)(views[i].recommendedImageRectHeight*scale);
        if (w>(int)views[i].maxImageRectWidth) w=views[i].maxImageRectWidth;
        if (h>(int)views[i].maxImageRectHeight) h=views[i].maxImageRectHeight;
        size[i]=(Size){w,h,xr.format};
        int err=createChain(&xr.chains[i],w,h);
        if (err) return err;
    }
    return 0;
}

// One caller at a time, either the prediction worker or the main thread. The last xrBeginFrame always precedes Prepare, so
// xrWaitFrame may run concurrently with the previous copy and xrEndFrame.
// Keep the prediction separate until the render thread releases pending.
// Do not write stage here, since finish() may be reporting its own error.
API int WaitNextXR(void) {
    if (xr.waited) return 0;
    if (!xr.running) return XR_ERROR_SESSION_NOT_RUNNING;
    XrFrameWaitInfo wait = {XR_TYPE_FRAME_WAIT_INFO};
    xr.next=(XrFrameState){XR_TYPE_FRAME_STATE};
    double start=now();
    XrResult code=xrWaitFrame(xr.session,&wait,&xr.next);
    xr.waitMs=now()-start;
    if (XR_FAILED(code)) return code;
    xr.waited=1;
    return 0;
}

static int beginWaited(void) {
    XrFrameBeginInfo begin = {XR_TYPE_FRAME_BEGIN_INFO};
    xr.waited=0;
    double start=now();
    CHECK(xrBeginFrame(xr.session,&begin));
    xr.beginMs=now()-start;
    xr.consumedWait=xr.waitMs;
    xr.period=xr.next.predictedDisplayPeriod;
    xr.begun=1;
    xr.time=xr.next.predictedDisplayTime;
    return 0;
}

API int BeginXR(Eye *eyes) {
    if (Busy() || xr.begun || !xr.session) FAIL("frame order");
    if (xr.exiting) return 3;
    if (xr.stopping) {
        CHECK(xrEndSession(xr.session));
        xr.running=xr.stopping=0;
    }
    // Poll on every frame. A successful pre-wait must be paired with a
    // begin/end before stopping the session, even on a state transition.
    for (;;) {
        static XrEventDataBuffer event;
        event.type = XR_TYPE_EVENT_DATA_BUFFER;
        event.next = NULL;
        XrResult code = xrPollEvent(xr.instance,&event);
        if (code == XR_EVENT_UNAVAILABLE) break;
        CHECK(code);
        if (event.type == XR_TYPE_EVENT_DATA_INSTANCE_LOSS_PENDING) FAIL("runtime lost");
        if (event.type != XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED) continue;
        XrSessionState state = ((XrEventDataSessionStateChanged*)&event)->state;
        if (state == XR_SESSION_STATE_READY && !xr.running) {
            XrSessionBeginInfo start = {XR_TYPE_SESSION_BEGIN_INFO,NULL,XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO};
            CHECK(xrBeginSession(xr.session,&start));
            xr.running=1;
        } else if (state == XR_SESSION_STATE_STOPPING && xr.running) {
            if (xr.waited) { xr.stopping=1; break; }
            CHECK(xrEndSession(xr.session));
            xr.running=0;
        } else if (state==XR_SESSION_STATE_EXITING || state==XR_SESSION_STATE_LOSS_PENDING) {
            if (!xr.waited) return 3;
            xr.exiting=1;
            break;
        }
    }
    if (!xr.running) return 0;
    CHECK(WaitNextXR());
    int error=beginWaited();
    if (error) return error;
    xr.locateMs=0;
    if (xr.stopping || xr.exiting || !xr.next.shouldRender) return 1;
    double start=now();
    XrViewLocateInfo locate = {XR_TYPE_VIEW_LOCATE_INFO,NULL,XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO,xr.time,xr.space};
    XrViewState state={XR_TYPE_VIEW_STATE};
    xr.views[0].type=xr.views[1].type=XR_TYPE_VIEW;
    uint32_t count;
    CHECK(xrLocateViews(xr.session,&locate,&state,2,&count,xr.views));
    xr.locateMs=now()-start;
    const XrViewStateFlags valid=XR_VIEW_STATE_POSITION_VALID_BIT | XR_VIEW_STATE_ORIENTATION_VALID_BIT;
    if (count!=2 || (state.viewStateFlags & valid)!=valid) return 1;
    for (int i=0;i<2;i++) eyes[i]=(Eye){xr.views[i].pose,xr.views[i].fov};
    return 2;
}

API int CanPredict(void) { return xr.running && !xr.stopping && !xr.exiting; }

// Use a private pair of views for Radiance. Never touch the worker-owned
// prediction or overwrite the exact poses passed to xrEndFrame.
API int MeterXR(Eye *eyes) {
    if (!CanPredict() || !xr.time || !xr.period) return 0;
    XrViewLocateInfo info={XR_TYPE_VIEW_LOCATE_INFO,NULL,XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO,xr.time+xr.period,xr.space};
    XrViewState state={XR_TYPE_VIEW_STATE};
    XrView views[2]={{XR_TYPE_VIEW},{XR_TYPE_VIEW}};
    uint32_t count=0;
    if (XR_FAILED(xrLocateViews(xr.session,&info,&state,2,&count,views)) ||
        count!=2 || (state.viewStateFlags & 3)!=3) return 0;
    for (int i=0;i<2;i++) eyes[i]=(Eye){views[i].pose,views[i].fov};
    return 1;
}

API int Timing(double *out) {
    if (Busy() || !xr.time) return 0;
    out[0]=xr.consumedWait; out[1]=xr.beginMs; out[2]=xr.locateMs;
    out[3]=xr.queueMs; out[4]=xr.acquireMs; out[5]=xr.imageMs;
    out[6]=xr.endMs; out[7]=xr.period*1e-6;
    return 1;
}

static int copyImage(Chain *chain, Com *source, XrSwapchainSubImage *image) {
    uint32_t index;
    XrSwapchainImageAcquireInfo acquire={XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO};
    double start=now();
    CHECK(xrAcquireSwapchainImage(chain->handle,&acquire,&index));
    XrSwapchainImageWaitInfo wait={XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO,NULL,XR_INFINITE_DURATION};
    CHECK(xrWaitSwapchainImage(chain->handle,&wait));
    double acquired=now();
    xr.acquireMs+=acquired-start;
    ((void (*)(Com*,Com*,Com*))xr.context->methods[47])(xr.context,chain->images[index].texture,source);
    XrSwapchainImageReleaseInfo done={XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO};
    CHECK(xrReleaseSwapchainImage(chain->handle,&done));
    xr.imageMs+=now()-acquired;
    image->swapchain=chain->handle;
    image->imageRect.extent=(XrExtent2Di){chain->width,chain->height};
    return 0;
}
static int finish(void) {
    XrCompositionLayerProjectionView views[2]={{XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW},{XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW}};
    XrCompositionLayerProjection projection={XR_TYPE_COMPOSITION_LAYER_PROJECTION};
    XrCompositionLayerQuad quad={XR_TYPE_COMPOSITION_LAYER_QUAD};
    const XrCompositionLayerBaseHeader *layers[2];
    XrFrameEndInfo end={XR_TYPE_FRAME_END_INFO,NULL,xr.time,XR_ENVIRONMENT_BLEND_MODE_OPAQUE,0,layers};
    Submission *s=&xr.submit;
    int error=0;
    if (s->left && s->right) {
        projection.space=xr.space;
        projection.viewCount=2;
        projection.views=views;
        for (int i=0;i<2;i++) {
            views[i].pose=xr.views[i].pose;
            views[i].fov=xr.views[i].fov;
            error=copyImage(&xr.chains[i],i?s->right:s->left,&views[i].subImage);
            if (error) break;
        }
        if (!error) layers[end.layerCount++]=(const XrCompositionLayerBaseHeader*)&projection;
    }
    if (s->menu && !error) {
        quad.space=xr.space;
        quad.pose=s->menuPose;
        quad.size=(XrExtent2Df){s->width,s->height};
        Chain *menu=&xr.chains[2];
        // OpenXR composites the most recently released image. Only a confirmed
        // repeat may reuse it. The same Unity pointer normally holds new pixels.
        if (xr.repeatMenu && menu->lastReleasedSource==s->menu) {
            quad.subImage.swapchain=menu->handle;
            quad.subImage.imageRect.extent=(XrExtent2Di){menu->width,menu->height};
        } else {
            error=copyImage(menu,s->menu,&quad.subImage);
            menu->lastReleasedSource=error?NULL:s->menu;
        }
        if (!error) layers[end.layerCount++]=(const XrCompositionLayerBaseHeader*)&quad;
    }
    xr.begun=0;
    double start=now();
    CHECK(xrEndFrame(xr.session,&end));
    xr.endMs=now()-start;
    return error;
}
static void render(int event, void *data) {
    (void)event; (void)data;
    xr.queueMs=now()-xr.queuedAt;
    xr.acquireMs=xr.imageMs=0;
    result=finish();
    __atomic_store_n(&pending,0,__ATOMIC_RELEASE);
}
API void *RenderCallback(void) { return (void*)render; }
static int prepareFrame(Submission *s, int width, int height, int repeatMenu) {
    if (Busy() || !xr.begun) FAIL("submission order");
    Chain *menu=&xr.chains[2];
    if (s->menu && (width!=menu->width || height!=menu->height)) {
        if (menu->handle) {
            CHECK(xrDestroySwapchain(menu->handle));
            *menu=(Chain){0};
        }
        int err=createChain(menu,width,height);
        if (err) return err;
    }
    xr.submit=*s;
    xr.repeatMenu=repeatMenu;
    xr.queuedAt=now();
    __atomic_store_n(&pending,1,__ATOMIC_RELEASE);
    return 0;
}
// Preserve the original entry point and Submission layout for older plugins.
API int Prepare(Submission *s, int width, int height) {
    return prepareFrame(s,width,height,0);
}
API int PrepareRepeat(Submission *s, int width, int height) {
    return prepareFrame(s,width,height,1);
}
API void CancelUnqueued(void) { __atomic_store_n(&pending,0,__ATOMIC_RELEASE); }
API void StopXR(void) {
    if (Busy()) return;
    if (xr.waited) beginWaited();
    if (xr.begun) { xr.submit=(Submission){0}; finish(); }
    for (int i=0;i<3;i++) if (xr.chains[i].handle) xrDestroySwapchain(xr.chains[i].handle);
    if (xr.space) xrDestroySpace(xr.space);
    if (xr.session) xrDestroySession(xr.session);
    if (xr.instance) xrDestroyInstance(xr.instance);
    release(xr.context);
    release(xr.device);
    memset(&xr,0,sizeof xr);
    result=0;
}
