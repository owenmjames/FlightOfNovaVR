#include "Bridge.c"
#include <assert.h>
#include <stdio.h>
#include <pthread.h>
static pthread_barrier_t together;
static int parallel;
static void *predict(void *unused) {
    assert(!WaitNextXR());
    return NULL;
}
#define HANDLE(t,i) ((t)(uintptr_t)(i))
static int waits, begins;
static int nextState, visible, ready, started, queue, copies, ended, expected, failed;
static Com context,device,texture;
static void getDevice(Com *t,Com **d) { assert(t==&texture); *d=&device; }
static void getContext(Com *d,Com **c) { assert(d==&device); *c=&context; }
static int feature(Com *d){assert(d==&device); return 11;}
static unsigned drop(Com *c){assert(c==&context || c==&device); return 0;}
static void copy(Com *c,Com *dest,Com *src) {
    assert(c==&context && queue==2 && dest==&texture && src==&texture);
    copies++;
}
XrResult xrCreateInstance(const XrInstanceCreateInfo *i,XrInstance *x){
    assert(!strcmp(i->enabledExtensionNames[0],"XR_KHR_D3D11_enable"));
    *x=HANDLE(XrInstance,1); return 0;
}
XrResult xrGetInstanceProperties(XrInstance i,XrInstanceProperties *p){return 0;}
XrResult xrGetSystem(XrInstance i,const XrSystemGetInfo *s,XrSystemId *id){*id=2;return 0;}
static XrResult require(XrInstance i,XrSystemId id,XrGraphicsRequirementsD3D11KHR *req){
    req->minFeatureLevel=11; ready=1;return 0;
}
XrResult xrGetInstanceProcAddr(XrInstance i,const char *n,PFN_xrVoidFunction *fn){
    assert(!strcmp(n,"xrGetD3D11GraphicsRequirementsKHR"));
    *fn=(PFN_xrVoidFunction)require;return 0;
}
XrResult xrCreateSession(XrInstance i,const XrSessionCreateInfo *ci,XrSession *s){
    assert(ready && ((XrGraphicsBindingD3D11KHR*)ci->next)->device==&device);
    *s=HANDLE(XrSession,3); return 0;
}
XrResult xrCreateReferenceSpace(XrSession s,const XrReferenceSpaceCreateInfo *ci,XrSpace *space){
    assert(ci->referenceSpaceType==XR_REFERENCE_SPACE_TYPE_LOCAL);
    *space=HANDLE(XrSpace,4);return 0;
}
XrResult xrEnumerateViewConfigurationViews(XrInstance i,XrSystemId id,XrViewConfigurationType t,uint32_t cap,uint32_t *n,XrViewConfigurationView *v){
    *n=2;
    for(int j=0;j<2;j++){
        v[j].recommendedImageRectWidth=2000;
        v[j].recommendedImageRectHeight=1800;
        v[j].maxImageRectWidth=v[j].maxImageRectHeight=2200;
    }
    return 0;
}
XrResult xrEnumerateSwapchainFormats(XrSession s,uint32_t cap,uint32_t *n,int64_t *f){
    f[0]=10;f[1]=29;*n=2;return 0;
}
XrResult xrCreateSwapchain(XrSession s,const XrSwapchainCreateInfo *ci,XrSwapchain *c){
    static int id=5; assert(ci->format==29);*c=HANDLE(XrSwapchain,id++);return 0;
}
XrResult xrEnumerateSwapchainImages(XrSwapchain s,uint32_t cap,uint32_t *n,XrSwapchainImageBaseHeader *images){
    *n=1; ((XrSwapchainImageD3D11KHR*)images)->texture=&texture; return 0;
}
XrResult xrPollEvent(XrInstance i,XrEventDataBuffer *ev){
    if(!nextState) return XR_EVENT_UNAVAILABLE;
    ev->type=XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED;
    ((XrEventDataSessionStateChanged*)ev)->state=nextState;
    nextState=0; return 0;
}
XrResult xrBeginSession(XrSession s,const XrSessionBeginInfo *bi){started=1;return 0;}
XrResult xrEndSession(XrSession s){started=0;return 0;}
XrResult xrWaitFrame(XrSession s,const XrFrameWaitInfo *wi,XrFrameState *st){
    if (parallel) pthread_barrier_wait(&together);
    assert(started && waits==begins);st->predictedDisplayPeriod=11111111;st->predictedDisplayTime=12345+(++waits);st->shouldRender=visible;return 0;
}
XrResult xrBeginFrame(XrSession s,const XrFrameBeginInfo *bi){assert(!Busy() && ++begins==waits);return 0;}
XrResult xrLocateViews(XrSession s,const XrViewLocateInfo *li,XrViewState *st,uint32_t cap,uint32_t *n,XrView *v){
    int meter=v!=xr.views;
    assert(li->displayTime==12345+begins+meter*11111111);
    *n=2;st->viewStateFlags=3;
    v[0].pose.position.x=meter?1.0f:-0.032f;v[1].pose.position.x=0.032f;
    return 0;
}
XrResult xrAcquireSwapchainImage(XrSwapchain s,const XrSwapchainImageAcquireInfo *a,uint32_t *idx){
    if(failed) return XR_ERROR_RUNTIME_FAILURE;
    assert(queue==0);queue=1;*idx=0;return 0;
}
XrResult xrWaitSwapchainImage(XrSwapchain s,const XrSwapchainImageWaitInfo *wi){
    assert(queue==1);queue=2;return 0;
}
XrResult xrReleaseSwapchainImage(XrSwapchain s,const XrSwapchainImageReleaseInfo *ri){
    assert(queue==2);queue=0;return 0;
}
XrResult xrEndFrame(XrSession s,const XrFrameEndInfo *e){
    if (parallel) pthread_barrier_wait(&together);
    assert(e->displayTime==12345+begins && e->layerCount==(unsigned)expected && !queue);
    if(expected==2){
        const XrCompositionLayerProjection *p=(const void*)e->layers[0];
        assert(p->type==XR_TYPE_COMPOSITION_LAYER_PROJECTION);
        const XrCompositionLayerQuad *q=(const void*)e->layers[1];
        assert(q->space==p->space && q->pose.position.z==-1.8f && q->size.width==1.6f);
        assert(q->subImage.swapchain!=p->views[0].subImage.swapchain);
        assert(q->subImage.imageRect.extent.width==1280 && q->subImage.imageRect.extent.height==720);
        assert(p->viewCount==2 && p->views[0].pose.position.x==-0.032f);
        assert(p->views[0].subImage.swapchain!=p->views[1].subImage.swapchain);
    }
    if(expected) assert(e->layers[expected-1]->type==XR_TYPE_COMPOSITION_LAYER_QUAD);
    ended++;return 0;
}
XrResult xrDestroySwapchain(XrSwapchain s){return 0;}
XrResult xrDestroySpace(XrSpace s){return 0;}
XrResult xrDestroySession(XrSession s){return 0;}
XrResult xrDestroyInstance(XrInstance s){return 0;}
int main(void){
    void *tv[4]={[3]=getDevice}, *dv[41]={[2]=drop,[37]=feature,[40]=getContext}, *cv[48]={[2]=drop,[47]=copy};
    texture.methods=tv;device.methods=dv;context.methods=cv;
    Size size[2];Eye eyes[2];Submission f={0};
    assert(StartXR(NULL,.8f,size)<0 && !xr.instance && !ready);
    assert(!strcmp(LastStage(),"missing Unity D3D11 texture"));
    assert(!StartXR(&texture,.8f,size) && size[0].width==1600 && size[1].height==1440);
    assert(!BeginXR(eyes));
    assert(StartXR(&texture,.8f,size)<0 && !strcmp(LastStage(),"OpenXR instance already exists"));
    nextState=XR_SESSION_STATE_READY;
    assert(BeginXR(eyes)==1 && !Prepare(&f,0,0));
    assert(Busy());render(1,NULL);assert(!Busy() && !copies);
    visible=1;expected=1;f.menu=&texture;
    assert(BeginXR(eyes)==2 && !Prepare(&f,1920,1080));
    assert(Busy() && !WaitNextXR() && !WaitNextXR() && waits==3 && begins==2);
    assert(xr.time==12347 && xr.next.predictedDisplayTime==12348);
    render(1,NULL);assert(copies==1);
    f.menuPose.position.z=-1.8f;f.width=1.6f;f.left=f.right=&texture;expected=2;
    assert(BeginXR(eyes)==2 && eyes[1].pose.position.x==.032f && !PrepareRepeat(&f,1280,720));
    double stats[8];
    assert(!Timing(stats) && MeterXR(eyes) && eyes[0].pose.position.x==1.0f);
    render(1,NULL);assert(copies==4);
    assert(Timing(stats) && stats[7]>11 && stats[7]<11.2);
    for (int i=0;i<7;i++) assert(stats[i]>=0);
    failed=1;expected=0;
    assert(BeginXR(eyes)==2 && !Prepare(&f,1280,720));
    render(1,NULL);assert(FrameResult()<0 && ended==4 && !Busy());
    nextState=XR_SESSION_STATE_STOPPING;
    assert(!BeginXR(eyes) && !started);
    nextState=XR_SESSION_STATE_READY;
    failed=0;visible=0;f=(Submission){0};
    assert(BeginXR(eyes)==1 && !Prepare(&f,0,0) && !WaitNextXR());
    render(1,NULL);
    nextState=XR_SESSION_STATE_STOPPING;
    assert(BeginXR(eyes)==1 && !CanPredict() && !Prepare(&f,0,0));
    render(1,NULL);
    assert(!BeginXR(eyes) && !started && !CanPredict());
    nextState=XR_SESSION_STATE_READY;
    assert(BeginXR(eyes)==1 && CanPredict() && !Prepare(&f,0,0) && !WaitNextXR());
    render(1,NULL);
    StopXR();assert(!xr.instance && waits==8 && begins==8 && ended==8);
    assert(!StartXR(&texture,.8f,size));
    nextState=XR_SESSION_STATE_READY;
    visible=1;expected=2;f.menuPose.position.z=-1.8f;f.width=1.6f;f.left=f.right=f.menu=&texture;
    assert(!pthread_barrier_init(&together,NULL,2));

    for (int i=0;i<250;i++) {
        int before=copies;
        // First submission after restart must populate the new chain even
        // on a repeat request. Fresh content always reuses the same pointer.
        assert(BeginXR(eyes)==2 && !(i%2 ? Prepare(&f,1280,720) : PrepareRepeat(&f,1280,720)));
        parallel=1;
        pthread_t worker;
        assert(!pthread_create(&worker,NULL,predict,NULL));
        assert(MeterXR(eyes));
        render(1,NULL);
        assert(!pthread_join(worker,NULL));
        assert(copies-before==((!i || i%2) ? 3 : 2));
        assert(!Busy() && !FrameResult() && waits==begins+1 && begins==ended);
        assert(Timing(stats) && xr.views[0].pose.position.x==-.032f);
    }
    parallel=0;
    pthread_barrier_destroy(&together);
    expected=0;
    StopXR();
    assert(waits==259 && waits==begins && begins==ended);
    puts("PASS 250 simultaneous xrWaitFrame and xrEndFrame calls with independent metering");
    puts("PASS separate metering views, frame timing, session stop during prediction and restart");
    puts("PASS OpenXR startup, overlapped wait, prediction, hidden frames, menu, resize, stereo, failed acquisition and shutdown");
}
