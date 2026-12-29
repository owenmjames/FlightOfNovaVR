using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;

[BepInPlugin("soymonster.flightofnova.cockpitvr", "Flight of Nova Cockpit VR OpenXR", "0.5.13")]
[DefaultExecutionOrder(-1000)]
public sealed class CockpitVR : BaseUnityPlugin
{
    static CockpitVR instance;
    Camera headsetCamera;
    bool headsetPoseValid;
    public static int RenderingEye { get; private set; } = -1;
    public static bool HeadsetMeteringActive => instance != null && instance.running && instance.headsetPoseValid;
    public static Camera HeadsetCamera => HeadsetMeteringActive ? instance.headsetCamera : null;
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibraryW(string path);
    ConfigEntry<float> resolution, worldScale, nearClip;
    ConfigEntry<bool> flipY, asyncWait;
    ConfigEntry<bool> mirrorDesktop, flipMirror, skipDesktop, hideHull, cacheInterior;
    ConfigEntry<bool> cacheInstruments, halfPanel, saveTelemetry;
    bool repeatPanel, lastPanelFresh, lastPanelFlip;
    int lastPanelSlot=-1, repeatedPanels, instrumentFrames;
    GameObject lastPanelShip;
    MirrorPass mirrorPass;
    bool fastPathFault, fastPathPaused;
    readonly List<Camera> parked=new List<Camera>(4);
    readonly List<Renderer> hullRenderers=new List<Renderer>(128);
    readonly List<Renderer> suppressed=new List<Renderer>(128);
    ConfigEntry<KeyCode> toggleKey, recenterKey, dumpKey;
    ConfigEntry<KeyCode> menuKey;
    ConfigEntry<float> menuWidth, menuDistance;
    ConfigEntry<bool> autoMenus, flipMenu;
    RenderTexture desktop;
    bool menuVisible, placeMenu, inCockpit, showPanel, panelOverCockpit;
    ConfigEntry<bool> cockpitBehindScreen;
    ConfigEntry<float> panelElevation;
    readonly GameObject[] meshRoots=new GameObject[4];
    readonly bool[] meshActive=new bool[4];
    ko menus;
    float nextMenuScan;
    readonly ScreenPolicy screen = new ScreenPolicy();

    // A manual preview expires when the game changes views. An external
    // camera always needs a screen because it has no stereo projection.
    public sealed class ScreenPolicy
    {
        bool preview;
        public bool Preview => preview;
        public void Toggle() { preview = !preview; }
        public void Reset() { preview = false; }
        public bool Select(bool cockpitView, bool gameMenu, bool automatic)
        {
            if (!cockpitView || (automatic && gameMenu)) preview = false;
            return !cockpitView || (automatic && gameMenu) || preview;
        }
    }
    readonly RenderTexture[] eyes = new RenderTexture[2];
    bbt cockpit;
    Vector3 centerPosition;
    Quaternion centerYaw = Quaternion.identity;
    bool running, centered, recenterRequested, submitted;
    bool timingChanged;
    bool nativeLoaded;
    int oldVsync, oldFrameLimit;
    float nextScan;
    string status = "F6: enable cockpit VR | F7: recenter | F10: camera diagnostics";

    void Awake()
    {
        instance = this;
        skipDesktop=Config.Bind("Rendering","SkipMirroredDesktop",false,"Skip the unused desktop scene when mirroring a tracked cockpit. Off preserves the original three passes.");
        hideHull=Config.Bind("Rendering","HideExteriorRenderers",false,"Temporarily hide exterior renderers instead of disabling the exterior object hierarchy during external camera eye draws.");
        cacheInterior=Config.Bind("Rendering","CacheInteriorMeshes",false,"Keep visual-only cockpit mesh groups ready in external views and hide them for desktop rendering. Ctrl+F10 suspends performance options.");
        cacheInstruments=Config.Bind("Rendering","CacheInstrumentCanvas",true,"Keep the ship's instrument display initialized during external cockpit draws. Ctrl+F10 suspends this.");
        halfPanel=Config.Bind("Rendering","HalfRateOrbitPanel",false,"Experimental. Reuse alternate desktop and panel frames in third-person orbit only. Head tracking stays full rate.");
        saveTelemetry=Config.Bind("Diagnostics","SessionCSV",true,"Save local per-session timing and F5 events under BepInEx/FlightOfNovaVR/Telemetry.");
        mirrorPass=gameObject.AddComponent<MirrorPass>();
        mirrorPass.owner=this;
        asyncWait = Config.Bind("Rendering", "AsyncFrameWait", true, "Overlap OpenXR pacing with Unity work. Disable for runtime comparisons. Restart VR after changing.");
        resolution = Config.Bind("Rendering", "ResolutionScale", 0.8f, "Fraction of OpenXR recommended eye dimensions (0.25 to 1.5).");
        worldScale = Config.Bind("Tracking", "MetersToGameUnits", 1f, "Game units per physical meter (0.1 to 10). Scales head translation and eye separation equally.");
        nearClip = Config.Bind("Rendering", "CockpitNearClip", 0.03f, "Upper limit on the primary cockpit near plane. Keep the game near plane if closer (0.005 to 0.2).");
        flipY = Config.Bind("Rendering", "FlipTextureVertically", true, "Flip Unity render textures for OpenXR submission. Disable if the headset image is upside down with this correction enabled.");
        mirrorDesktop = Config.Bind("Rendering", "MirrorHeadsetOnDesktop", true, "Show the left headset eye on the desktop, cropped to fill without stretching. The original desktop is retained while the menu screen is visible.");
        flipMirror = Config.Bind("Rendering", "FlipDesktopMirrorVertically", false, "Additional vertical correction for the Unity desktop blit. Independent of native OpenXR texture orientation.");
        toggleKey = Config.Bind("Keys", "ToggleVR", KeyCode.F6, "Enable or disable VR.");
        recenterKey = Config.Bind("Keys", "Recenter", KeyCode.F7, "Recenter seated position and heading.");
        dumpKey = Config.Bind("Keys", "CameraDiagnostics", KeyCode.F10, "Log active camera composition and cockpit detection.");
        menuKey = Config.Bind("Keys", "DesktopMenu", KeyCode.F5, "Show/hide a virtual desktop screen in the headset. Navigate with the game's existing gamepad controls.");
        menuWidth = Config.Bind("Menu", "ScreenWidthMeters", 1.6f, "Width of the virtual desktop screen.");
        menuDistance = Config.Bind("Menu", "ScreenDistanceMeters", 1.8f, "Distance in front of you when the screen opens or F7 recenters.");
        cockpitBehindScreen = Config.Bind("Menu", "KeepCockpitVisible", true, "Render the tracked cockpit behind the panel in flight menus, third person, fixed views and the docking camera.");
        panelElevation = Config.Bind("Menu", "CockpitScreenElevationDegrees", 10f, "Angle above the seated horizon for the in-flight panel (-30 to 40 degrees).");
        autoMenus = Config.Bind("Menu", "AutoShowGameMenus", true, "Show the flat screen for in-cockpit game menus and panels.");
        flipMenu = Config.Bind("Menu", "FlipTextureVertically", false, "Vertical correction for screenshot capture. The Odyssey+/Oasis screenshot is upright without the cockpit's native-texture flip.");
        Logger.LogInfo("Experimental cockpit VR loaded. Check your active OpenXR runtime, enter cockpit view, press F6. F7 recenters; F10 logs cameras. Direct3D 11.");
        StartCoroutine(RenderLoop());
    }

    void Update()
    {
        if (running) updateAt=NowMs();
        // A missed end-of-frame must never leave the game without its cameras.
        if (parked.Count!=0)
        {
            RestoreCameras();
            fastPathFault=true;
            Logger.LogWarning("Desktop frame interrupted. Keeping desktop rendering enabled until VR restarts.");
        }
        if (running && Input.GetKeyDown(dumpKey.Value) && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)))
        {
            WriteWindow("CtrlF10");
            fastPathPaused=!fastPathPaused;
            if (fastPathPaused) ReleaseInterior();
            ResetTiming();
            previousSubmit=0;
            Logger.LogInfo("OpenXR performance paths paused="+fastPathPaused);
            return;
        }
        if (Input.GetKeyDown(toggleKey.Value))
        {
            if (running) StopVR();
            else TryStart();
        }
        if (Input.GetKeyDown(recenterKey.Value)) recenterRequested = true;
        if (Input.GetKeyDown(recenterKey.Value)) placeMenu = true;
        if (Input.GetKeyDown(menuKey.Value))
        {
            if (!running) TryStart();
            if (running)
            {
                WriteWindow("F5");
                Logger.LogInfo("Manual F5 at "+Time.realtimeSinceStartup+"s, previous panel="+menuVisible);
                ResetTiming();
                screen.Toggle();
            }
            placeMenu = true;
        }
        if (Input.GetKeyDown(dumpKey.Value)) DumpCameras();
    }

    void RestoreTiming()
    {
        if (!timingChanged) return;
        QualitySettings.vSyncCount = oldVsync;
        Application.targetFrameRate = oldFrameLimit;
        timingChanged = false;
    }

    void RefreshCockpit()
    {
        if ((menus == null || !menus.isActiveAndEnabled) && Time.unscaledTime >= nextMenuScan)
        {
            nextMenuScan = Time.unscaledTime + 0.5f;
            menus = UnityEngine.Object.FindObjectsByType<ko>(FindObjectsSortMode.None)
                .FirstOrDefault(m => m.isActiveAndEnabled);
        }
        // Do not allocate a scene-wide controller list every second in flight.
        if (HaveRig && cockpit.isActiveAndEnabled && recordedMain.isActiveAndEnabled && cockpit.vesselGameObject.activeInHierarchy &&
            cockpit.camTransform!=null && recordedMain.transform.IsChildOf(cockpit.camTransform)) return;
        if (Time.unscaledTime < nextScan) return;
        nextScan = Time.unscaledTime + 1f;
        var detected = UnityEngine.Object.FindObjectsByType<bbt>(FindObjectsSortMode.None)
            .FirstOrDefault(c => c.isActiveAndEnabled && c.camTransform != null && c.camTransform.GetComponentsInChildren<Camera>().Any(camera => camera.isActiveAndEnabled));
        if (detected != null && detected != cockpit) centered = false;
        cockpit = detected;
    }

    bool GameMenuOpen()
    {
        return menus != null && menus.isActiveAndEnabled &&
            (menus.currentMenu != ko.Menu.None || menus.currentPanel != ko.Panel.None);
    }

    bool HasSeat()
    {
        return cockpit != null && cockpit.isActiveAndEnabled && cockpit.camTransform != null
            && cockpit.camSpots != null && cockpit.camSpots.Length > 0 && cockpit.camSpots[0] != null;
    }

    bool HasCockpit() => HasSeat() && cockpit.currentCam == bbt.CamType.Cockpit && cockpit.camIndex == 1;

    public static bool StereoAllowed(bool normal, bool external, bool panel, bool keep, bool occupied)
    {
        if (!panel) return normal;
        return keep && occupied && (normal || external);
    }

    // bbt selects slot 10 for station docking. Slot 9 is the landing camera.
    // The game's fixed hull slots above 11 report CamType.Undefined.
    public static bool ExternalSlot(int slot)
    {
        return slot==4 || slot==5 || slot==7 || slot==10 || (slot>=12 && slot<=16);
    }

    bool CanRenderSeat(bool panel)
    {
        if (!HasSeat()) return false;
        if (!panel) return HasCockpit();
        if (menus!=null && menus.isActiveAndEnabled && menus.currentMenu==ko.Menu.Main)
            return false;
        var ship=cockpit.vesselGameObject;
        if (ship==null || !ship.activeInHierarchy) return false;
        var vessel=ship.GetComponent<bbx>();
        bool external=ExternalSlot(cockpit.camIndex);
        return StereoAllowed(HasCockpit(),external,panel,cockpitBehindScreen.Value,vessel!=null && !vessel.noPlayerInsideAircraft);
    }

    void CenterHead(Vector3 position, Quaternion rotation)
    {
        if (centered && !recenterRequested) return;
        centerPosition = position;
        Vector3 heading = Vector3.ProjectOnPlane(rotation * Vector3.forward, Vector3.up);
        centerYaw = heading.sqrMagnitude > 0.001f ? Quaternion.LookRotation(heading, Vector3.up) : Quaternion.identity;
        centered = true; recenterRequested = false;
        Logger.LogInfo("Seated position and heading recentered.");
    }

    void UpdateHeadsetCamera(Camera original, Vector3 anchor, Quaternion facing, Vector3 position, Quaternion rotation)
    {
        if (original == null) { headsetPoseValid = false; return; }
        if (headsetCamera == null)
        {
            var holder = new GameObject("FoNVR Headset Metering Camera") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(holder);
            headsetCamera = holder.AddComponent<Camera>();
        }
        headsetCamera.CopyFrom(original);
        headsetCamera.enabled = false;
        headsetCamera.targetTexture = null;
        headsetCamera.transform.SetPositionAndRotation(anchor + facing * position * Mathf.Clamp(worldScale.Value, 0.1f, 10f), facing * rotation);
        float l=0, r=0, t=0, b=0;
        Projection(0, out l, out r, out t, out b);
        headsetCamera.fieldOfView = 2f * Mathf.Atan(Mathf.Max(Mathf.Abs(t), Mathf.Abs(b))) * Mathf.Rad2Deg;
        headsetCamera.aspect = (r-l) / (b-t);
        headsetCamera.ResetWorldToCameraMatrix();
        headsetPoseValid = true;
    }

    public static Vector2 MirrorCrop(float sourceAspect, float displayAspect)
    {
        // Center crop rather than stretch a tall headset eye to a wide monitor.
        return displayAspect >= sourceAspect ? new Vector2(1f, sourceAspect/displayAspect) : new Vector2(displayAspect/sourceAspect, 1f);
    }

    public static bool CanSkipMirror(bool enabled, bool mirror, bool lastStereo, bool seated,
                                     bool panel, bool preview, bool gameMenu)
        => enabled && mirror && lastStereo && seated && !panel && !preview && !gameMenu;

    // LateUpdate after game and exposure scripts. Operate only on the previously
    // observed cockpit cameras. Texture cameras (instruments) continue as usual.
    float nextOrbitCheck;
    int orbitWarnings;
    public static bool OutsideOrbitFrame(Vector3 point)
    {
        return !(point.z>0 && point.x>=0 && point.x<=1 && point.y>=0 && point.y<=1);
    }

    void CheckOrbit()
    {
        if (!running || !HaveRig || cockpit.camIndex!=4 || !recordedMain.isActiveAndEnabled ||
            Time.unscaledTime<nextOrbitCheck) return;
        nextOrbitCheck=Time.unscaledTime+0.5f;
        Vector3 ship=recordedVessel.transform.position;
        var point=recordedMain.WorldToViewportPoint(ship);
        if (OutsideOrbitFrame(point))
        {
            // Do not steer the game camera or overwrite intentional player input.
            if (++orbitWarnings==1 || orbitWarnings%10==0)
                Logger.LogWarning($"Orbit ship outside view viewport={point} local={recordedMain.transform.localPosition} rig={cockpit.camTransform.localPosition} fov={recordedMain.fieldOfView} mask={recordedMain.cullingMask}");
        }
        else orbitWarnings=0;
    }

    public static bool RepeatOrbit(bool enabled, bool fresh, bool sameShip, int slot, bool menu, bool reposition)
        => enabled && fresh && sameShip && slot==4 && !menu && !reposition;

    internal void PrepareMirror()
    {
        if (running) desktopAt=NowMs();
        repeatPanel=false;
        CheckOrbit();
        if (!running || fastPathFault || fastPathPaused || !HaveRig ||
            !submitted ||
            !headsetPoseValid || firstFrame || parked.Count!=0 || Busy()!=0) return;
        try
        {
            bool repeat=RepeatOrbit(halfPanel.Value,lastPanelFresh && lastPanelSlot==4,
                lastPanelShip==recordedVessel,cockpit.camIndex,GameMenuOpen(),placeMenu) &&
                menuVisible && panelOverCockpit && desktop && desktop.IsCreated() && lastPanelFlip==flipMenu.Value &&
                desktop.width==Screen.width && desktop.height==Screen.height && CanRenderSeat(true);
            if (!repeat && !CanSkipMirror(skipDesktop.Value,mirrorDesktop.Value,submitted,HasCockpit(),menuVisible,screen.Preview,GameMenuOpen())) return;
            if (!recordedMain.isActiveAndEnabled || !eyes[0].IsCreated()) return;
            foreach (var layer in cockpitLayers)
            {
                Camera c=layer.camera;
                if (c==null || !c.isActiveAndEnabled || c.targetTexture!=null || c.targetDisplay!=0 ||
                    c.orthographic || c.cameraType!=CameraType.Game || !c.transform.IsChildOf(cockpit.camTransform))
                    return;
            }
            repeatPanel=repeat;
            foreach (var layer in cockpitLayers)
            {
                parked.Add(layer.camera);
                layer.camera.enabled=false;
            }
        }
        catch (Exception ex)
        {
            RestoreCameras();
            fastPathFault=true;
            Logger.LogWarning("Desktop optimization disabled: "+ex.Message);
        }
    }

    internal void RestoreCameras()
    {
        for (int i=parked.Count-1;i>=0;i--)
            if (parked[i]!=null) parked[i].enabled=true;
        parked.Clear();
    }

    void MirrorDesktop()
    {
        if (!mirrorDesktop.Value || !submitted || !inCockpit || menuVisible || eyes[0] == null) return;
        Vector2 scale = MirrorCrop((float)eyes[0].width/eyes[0].height, (float)Mathf.Max(1,Screen.width)/Mathf.Max(1,Screen.height));
        Vector2 offset = (Vector2.one-scale)*0.5f;
        if (flipMirror.Value) { offset.y += scale.y; scale.y = -scale.y; }
        var oldActive = RenderTexture.active;
        try { Graphics.Blit(eyes[0], (RenderTexture)null, scale, offset); }
        finally { RenderTexture.active = oldActive; }
    }

    struct Layer
    {
        public Camera camera;
        public int mask;
        public float near;
        public bool seatSpace;
        public Quaternion relative;
    }
    readonly List<Layer> cockpitLayers=new List<Layer>();
    bbt recordedRig;
    GameObject recordedVessel;
    Camera recordedMain;
    Vector3 seatLocal;
    Quaternion seatLocalRotation;
    int loggedSlot=-1, lastFallback=-1;
    bool HaveRig => cockpit!=null && recordedRig==cockpit && recordedVessel!=null && recordedVessel==cockpit.vesselGameObject
        && recordedMain!=null && cockpitLayers.Count>0;

    void SeatPose(out Vector3 position,out Quaternion rotation)
    {
        if (!HasCockpit() && HaveRig)
        {
            Transform ship=recordedVessel.transform;
            position=ship.TransformPoint(seatLocal);
            rotation=ship.rotation*seatLocalRotation;
            return;
        }
        Transform seat=cockpit.camSpots[0].transform;
        position=seat.position;
        rotation=seat.rotation;
    }

    public static Quaternion LayerFacing(Quaternion eye, Quaternion relative) => eye*relative;

    // The near and mid cameras partition one local scene. Both must
    // start at the tracked eye even if the game offsets its camera rig.
    public static bool LocalEye(bool main,bool sameRig,bool orthographic,float near)
        => !orthographic && (main || (sameRig && near<=10f));

    public static float EyeNear(bool main,float original,float requested)
        => main ? Math.Max(0.005f,Math.Min(original,Math.Min(0.2f,requested))) : original;

    // Frustum slopes are common to Far, Mid and Near. Clip distances are not.
    Vector4 eyeSlopes;
    void RenderCamera(Camera c, RenderTexture target, int eye, Vector3 anchorPosition, Vector3 headOffset, Quaternion delta, bool isCockpit, bool primary, Layer? savedLayer=null)
    {
        Transform transform=c.transform;
        Vector3 localPosition=transform.localPosition;
        Quaternion localRotation=transform.localRotation;
        Vector3 pos=transform.position;
        Quaternion rot=transform.rotation;
        Matrix4x4 projection=c.projectionMatrix, view=c.worldToCameraMatrix, culling=c.cullingMatrix;
        bool defaultView=false, defaultCulling=false, defaultProjection=false;
        float near = c.nearClipPlane;
        int mask=c.cullingMask;
        RenderTexture oldTarget = c.targetTexture;
        Rect rect = c.rect;
        try
        {
            // Compare against Unity's own automatic matrices before changing the
            // camera or its target. Reconstructing the view from a world TRS can
            // misclassify an automatic view as custom after floating origin shifts.
            // Reset culling first so its baseline still includes any custom view.
            c.ResetCullingMatrix();
            defaultCulling=Approximately(culling,c.cullingMatrix);
            c.ResetWorldToCameraMatrix();
            defaultView=Approximately(view,c.worldToCameraMatrix);
            c.ResetProjectionMatrix();
            defaultProjection=Approximately(projection,c.projectionMatrix);
            c.targetTexture = target;
            if (savedLayer.HasValue)
            {
                c.cullingMask=savedLayer.Value.mask;
                c.nearClipPlane=savedLayer.Value.near;
            }
            if (!c.orthographic)
            {
                var rotation = LayerFacing(delta,savedLayer.HasValue ? savedLayer.Value.relative : rot);
                // Distant celestial cameras use their own coordinate scale;
                // rotate them but avoid translating them by cockpit meters.
                bool distant = c.nearClipPlane > 10f;
                transform.SetPositionAndRotation(isCockpit ? anchorPosition + headOffset :
                    pos + (distant ? Vector3.zero : headOffset), rotation);
                if (primary && c.nearClipPlane<0.2f) c.nearClipPlane = EyeNear(true,c.nearClipPlane,nearClip.Value);
                c.ResetWorldToCameraMatrix();
                var slopes=eyeSlopes;
                float n = c.nearClipPlane;
                c.projectionMatrix = Matrix4x4.Frustum(slopes.x * n, slopes.y * n, -slopes.w * n, -slopes.z * n, n, c.farClipPlane);
                c.ResetCullingMatrix();
            }
            c.Render();
        }
        finally
        {
            // A world-space round trip through a moving ship can accumulate
            // local offsets on every pass. Preserve the exact child transform.
            transform.SetLocalPositionAndRotation(localPosition,localRotation);
            if (savedLayer.HasValue) c.cullingMask=mask;
            c.nearClipPlane = near;
            c.targetTexture = oldTarget;
            c.rect = rect;
            if (defaultProjection) c.ResetProjectionMatrix(); else c.projectionMatrix = projection;
            if (defaultView) c.ResetWorldToCameraMatrix(); else c.worldToCameraMatrix = view;
            if (defaultCulling) c.ResetCullingMatrix(); else c.cullingMatrix = culling;
        }
    }

    public static bool Approximately(Matrix4x4 a, Matrix4x4 b)
    {
        for (int i = 0; i < 16; i++)
            if (Mathf.Abs(a[i] - b[i]) > 0.0001f * Mathf.Max(1f, Mathf.Max(Mathf.Abs(a[i]), Mathf.Abs(b[i])))) return false;
        return true;
    }

    void DumpCameras()
    {
        if (menus != null) Logger.LogInfo("Menu=" + menus.currentMenu + " panel=" + menus.currentPanel + " flat=" + menuVisible);
        if (HaveRig) Logger.LogInfo($"Ship viewport={recordedMain.WorldToViewportPoint(recordedVessel.transform.position)} rigLocal={cockpit.camTransform.localPosition} cameraLocal={recordedMain.transform.localPosition} FOV={recordedMain.fieldOfView}");
        Logger.LogInfo("Camera diagnostics; pipeline=" + GraphicsSettings.currentRenderPipeline + "; backend=" + SystemInfo.graphicsDeviceType);
        foreach (var c in Camera.allCameras.OrderBy(c => c.depth))
            Logger.LogInfo("Camera " + c.name + " depth=" + c.depth + " mask=" + c.cullingMask + " near/far=" + c.nearClipPlane + "/" + c.farClipPlane + " ortho=" + c.orthographic + " target=" + c.targetTexture + " parent=" + c.transform.parent);
        foreach (var c in UnityEngine.Object.FindObjectsByType<bbt>(FindObjectsSortMode.None))
            Logger.LogInfo("Cockpit controller " + c.name + " active=" + c.isActiveAndEnabled + " mode=" + c.currentCam + " index=" + c.camIndex + " transform=" + c.camTransform + " spot0=" + (c.camSpots != null && c.camSpots.Length > 0 ? c.camSpots[0] : null));
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Pose
    {
        public Quaternion orientation;
        public Vector3 position;
        public Vector3 UnityPosition => new Vector3(position.x, position.y, -position.z);
        public Quaternion UnityRotation => new Quaternion(-orientation.x, -orientation.y, orientation.z, orientation.w);
        public static Pose FromUnity(Vector3 p, Quaternion q)
        {
            return new Pose { orientation = new Quaternion(-q.x,-q.y,q.z,q.w), position = new Vector3(p.x,p.y,-p.z) };
        }
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct Eye { public Pose pose; public float left, right, up, down; }
    [StructLayout(LayoutKind.Sequential)]
    struct Size { public int width, height, format; }
    [StructLayout(LayoutKind.Sequential)]
    public struct Submission
    {
        public IntPtr left, right, menu;
        public Pose menuPose;
        public float width, height;
    }
    const string Bridge = "FoNOpenXR";
    [DllImport(Bridge)] static extern int StartXR(IntPtr texture, float scale, [Out] Size[] sizes);
    [DllImport(Bridge)] static extern int WaitNextXR();
    [DllImport(Bridge)] static extern int BeginXR([Out] Eye[] eyes);
    [DllImport(Bridge)] static extern int MeterXR([Out] Eye[] eyes);
    [DllImport(Bridge)] static extern int CanPredict();
    [DllImport(Bridge)] static extern int Timing([Out] double[] sample);
    [DllImport(Bridge)] static extern int Prepare(ref Submission frame, int width, int height);
    [DllImport(Bridge)] static extern int PrepareRepeat(ref Submission frame, int width, int height);
    bool repeatSupported=true;
    int QueueFrame(ref Submission s, bool repeat)
    {
        if (repeat && repeatSupported)
        {
            try { return PrepareRepeat(ref s,Screen.width,Screen.height); }
            catch (EntryPointNotFoundException) { repeatSupported=false; }
        }
        return Prepare(ref s,Screen.width,Screen.height);
    }
    [DllImport(Bridge)] static extern IntPtr RenderCallback();
    [DllImport(Bridge)] static extern IntPtr Runtime();
    [DllImport(Bridge)] static extern IntPtr LastStage();
    [DllImport(Bridge)] static extern int Busy();
    [DllImport(Bridge)] static extern int FrameResult();
    [DllImport(Bridge)] static extern void StopXR();
    [DllImport(Bridge)] static extern void CancelUnqueued();
    readonly Eye[] views = new Eye[2];
    readonly Size[] sizes = new Size[2];
    readonly RenderTexture[] output = new RenderTexture[3];
    readonly RenderTexture[] pointerSources=new RenderTexture[3];
    readonly IntPtr[] pointers = new IntPtr[3];
    readonly List<Camera> cameras = new List<Camera>();
    Camera[] cameraBuffer = new Camera[16];
    Quaternion headRotation;
    Vector3 headPosition;
    Pose menuPose;
    int frame;
    int stereoFrames, menuFrames, combinedFrames, skippedFrames, idleFrames;
    // Exactly one outstanding wait. The worker never calls Unity or accesses
    // resources owned by the render thread. StopXR requires both to be idle.
    public sealed class FrameWaiter : IDisposable
    {
        readonly System.Threading.AutoResetEvent request = new System.Threading.AutoResetEvent(false);
        readonly System.Threading.ManualResetEvent ready = new System.Threading.ManualResetEvent(true);
        readonly System.Threading.Thread thread;
        readonly Func<int> wait;
        volatile bool closing;
        Exception failure;
        int result;
        public FrameWaiter(Func<int> wait)
        {
            this.wait=wait;
            thread=new System.Threading.Thread(Run) { IsBackground=true, Name="FoN OpenXR pacing" };
            thread.Start();
        }
        void Run()
        {
            while (true)
            {
                request.WaitOne();
                if (closing) return;
                try { result=wait(); }
                catch (Exception e) { failure=e; }
                finally { ready.Set(); }
            }
        }
        public bool Idle => ready.WaitOne(0);
        public void Request()
        {
            if (!Idle) throw new InvalidOperationException("OpenXR prediction already pending");
            ready.Reset();
            request.Set();
        }
        public bool Collect(int timeout)
        {
            if (!ready.WaitOne(timeout)) return false;
            if (failure!=null) throw failure;
            if (result<0) throw new InvalidOperationException("xrWaitFrame returned XrResult " + result);
            return true;
        }
        public void Dispose()
        {
            closing=true;
            request.Set();
            thread.Join();
            request.Dispose();
            ready.Dispose();
        }
    }

    FrameWaiter waiter;
    double timingStart;
    readonly double[] sample=new double[8], totals=new double[8];
    int samples, waitTimeouts, readyFrames;
    double blockedMs, eyeMs, meterMs, switchMs, captureMs, panelDrawMs, stereoDrawMs;
    int switchFrames, savedFrames, hullFrames, reuseFrames;
    readonly double[] groupTime=new double[4];
    double hullTime;
    double previousSubmit,updateAt,desktopAt;
    readonly double[] gaps=new double[1024];
    int gapCount;

    // One value-type record per window. Native timings describe the prior
    // submission and can overlap this interval. Never add them to CPU time.
    public struct GapWindow
    {
        public int over16, over22, over33, withCollection;
        public double peak;
        public bool Record(double gap, bool collected)
        {
            if (gap>=1000.0/60) { over16++; if (collected) withCollection++; }
            if (gap>=2000.0/90) over22++;
            if (gap>=3000.0/90) over33++;
            if (gap<=peak) return false;
            peak=gap;
            return true;
        }
    }
    GapWindow gapWindow;
    struct PeakSample
    {
        public double time,preXR,startXR,draw,mesh,priorQueue,priorEnd,update,desktop,instruments;
        public int slot,collections;
        public bool panel,repeat;
    }
    PeakSample peak;
    int priorCollections;
    void TrackSubmission(double startXR,double drawStart,double draw,double mesh,double instruments,bool panel,bool reuse)
    {
        double t=NowMs();
        int collections=GC.CollectionCount(0);
        if (previousSubmit>0)
        {
            double gap=t-previousSubmit;
            if (gapCount<gaps.Length) gaps[gapCount++]=gap;
            if (gapWindow.Record(gap, collections!=priorCollections))
                peak=new PeakSample {
                    update=updateAt>=previousSubmit && desktopAt>=updateAt ? desktopAt-updateAt : -1,
                    desktop=desktopAt>=previousSubmit ? startXR-desktopAt : -1,
                    instruments=instruments,time=t-timingStart,preXR=startXR-previousSubmit,startXR=drawStart-startXR,
                    draw=draw,mesh=mesh,priorQueue=sample[3],priorEnd=sample[6],
                    slot=HasSeat()?cockpit.camIndex:-1,collections=collections-priorCollections,
                    panel=panel,repeat=reuse
                };
        }
        previousSubmit=t;
        priorCollections=collections;
    }

    public static double Percentile95(double[] values,int count)
    {
        if (count==0) return 0;
        Array.Sort(values,0,count);
        return values[(count*95+99)/100-1];
    }
    static double NowMs() => System.Diagnostics.Stopwatch.GetTimestamp()*(1000.0/System.Diagnostics.Stopwatch.Frequency);

    void ResetTiming()
    {
        timingStart=NowMs();
        peak=default(PeakSample);
        gapWindow=default(GapWindow);
        repeatedPanels=instrumentFrames=0;
        samples=combinedFrames=stereoFrames=menuFrames=skippedFrames=idleFrames=waitTimeouts=readyFrames=0;
        blockedMs=eyeMs=meterMs=switchMs=captureMs=panelDrawMs=stereoDrawMs=0;
        switchFrames=savedFrames=hullFrames=gapCount=reuseFrames=0;
        Array.Clear(groupTime,0,4);
        hullTime=0;
        Array.Clear(totals,0,totals.Length);
    }

    public static int SubmittedCount(int stereo, int menu, int combined) => stereo+menu-combined;

    // Append local, invariant CSV rows outside the hot draw path. Timing rows
    // summarize an interval. Event rows also flush the interval so toggles
    // cannot silently mix comparison states in one five-second average.
    StreamWriter flightLog;
    const string Columns="utc,event,seconds,slot,focused,paused,stereo,panel,combined,exterior,cachedInstruments,repeatPanel,skippedDesktop,submittedPerSec,p95GapMs,periodMs,cockpitCPU,combinedCPU,meshMs,instrumentMs,captureMs,blockedMs,queueMs,copyReleaseMs,endMs,busy,idle,timeouts,gaps16,gaps22,gaps33,gaps16GC,maxGapMs,peakOffsetMs,peakSlot,peakPanel,peakRepeat,peakGC,peakPreXRMs,peakStartXRMs,peakDrawMs,peakMeshMs,peakPriorQueueMs,peakPriorEndMs,peakUpdateMs,peakDesktopMs,peakInstrumentMs";
    void CloseLog()
    {
        var stream=flightLog;
        flightLog=null;
        try { stream?.Dispose(); } catch(Exception e) { Logger.LogWarning(e.Message); }
    }
    void OpenLog()
    {
        if (!saveTelemetry.Value) return;
        try
        {
            var folder=Path.Combine(Paths.BepInExRootPath,"FlightOfNovaVR","Telemetry");
            Directory.CreateDirectory(folder);
            var file=Path.Combine(folder,"OpenXR-0.5.13-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff",System.Globalization.CultureInfo.InvariantCulture)+".csv");
            flightLog=new StreamWriter(file,true);
            flightLog.WriteLine(Columns);
            Logger.LogInfo("Session timing CSV in BepInEx/FlightOfNovaVR/Telemetry/"+Path.GetFileName(file));
        }
        catch(Exception e) { CloseLog(); Logger.LogWarning("Session CSV unavailable. "+e.Message); }
    }
    void WriteWindow(string reason,double p95=-1)
    {
        if (flightLog==null) return;
        try
        {
            double elapsed=Math.Max(.001,(NowMs()-timingStart)*.001);
            double n=Math.Max(1,samples);
            var values=new object[]{DateTime.UtcNow.ToString("o"),reason,elapsed,HasSeat()?cockpit.camIndex:-1,
                Application.isFocused,fastPathPaused,stereoFrames,menuFrames,combinedFrames,switchFrames,
                instrumentFrames,repeatedPanels,savedFrames,SubmittedCount(stereoFrames,menuFrames,combinedFrames)/elapsed,
                p95<0 ? Percentile95(gaps,gapCount) : p95,totals[7]/n,stereoDrawMs/Math.Max(1,stereoFrames-combinedFrames),
                panelDrawMs/Math.Max(1,combinedFrames),switchMs/Math.Max(1,switchFrames),groupTime[3]/Math.Max(1,switchFrames),
                captureMs/Math.Max(1,menuFrames-repeatedPanels),blockedMs/n,totals[3]/n,totals[5]/n,totals[6]/n,
                skippedFrames,idleFrames,waitTimeouts,gapWindow.over16,gapWindow.over22,gapWindow.over33,
                gapWindow.withCollection,gapWindow.peak,peak.time,peak.slot,peak.panel,peak.repeat,peak.collections,
                peak.preXR,peak.startXR,peak.draw,peak.mesh,peak.priorQueue,peak.priorEnd,peak.update,peak.desktop,peak.instruments};
            flightLog.WriteLine(string.Join(",",Array.ConvertAll(values,v=>Convert.ToString(v,System.Globalization.CultureInfo.InvariantCulture))));
            flightLog.Flush();
        }
        catch(Exception e) { CloseLog(); Logger.LogWarning("Session CSV stopped. "+e.Message); }
    }
    void LogTiming()
    {
        if (Timing(sample)!=0)
        {
            samples++;
            for (int i=0;i<sample.Length;i++) totals[i]+=sample[i];
        }
        double elapsed=(NowMs()-timingStart)*.001;
        if (elapsed<5f) return;
        double n=Math.Max(1,samples);
        double p95=Percentile95(gaps,gapCount);
        WriteWindow("sample",p95);
        Logger.LogInfo($"OpenXR {elapsed:F1}s stereo={stereoFrames} menu={menuFrames} combined={combinedFrames} busy={skippedFrames} idle={idleFrames} submitted/s={SubmittedCount(stereoFrames,menuFrames,combinedFrames)/elapsed:F1} ready={readyFrames} timeout={waitTimeouts} vsync={QualitySettings.vSyncCount} cap={Application.targetFrameRate}");
        Logger.LogInfo($"OpenXR mean ms period={totals[7]/n:F2} wait={totals[0]/n:F2} blocked={blockedMs/n:F2} begin={totals[1]/n:F2} locate={totals[2]/n:F2} meter={meterMs/n:F2} drawCPU={eyeMs/n:F2} queue={totals[3]/n:F2} acquireWait={totals[4]/n:F2} copyRelease={totals[5]/n:F2} end={totals[6]/n:F2}");
        Logger.LogInfo($"OpenXR perf paused={fastPathPaused} skippedDesktop={savedFrames} hiddenHull={hullFrames} p95GapMs={p95:F2} maxGapMs={gapWindow.peak:F2} gaps22={gapWindow.over22} cockpitCPU={stereoDrawMs/Math.Max(1,stereoFrames-combinedFrames):F2} combinedCPU={panelDrawMs/Math.Max(1,combinedFrames):F2} meshMs={switchMs/Math.Max(1,switchFrames):F2} captureMs={captureMs/Math.Max(1,menuFrames-repeatedPanels):F2}");
        if (switchFrames>0)
            Logger.LogInfo($"OpenXR exterior frames={switchFrames} reused={reuseFrames} cachedInstruments={instrumentFrames} repeats={repeatedPanels} mean ms cockpit={groupTime[0]/switchFrames:F3} interior={groupTime[1]/switchFrames:F3} hull={(hullTime+groupTime[2])/switchFrames:F3} instruments={groupTime[3]/switchFrames:F3}");
        ResetTiming();
    }

    bool session, firstFrame;
    IntPtr callback;
    CommandBuffer commands;

    static void Check(int code)
    {
        if (code < 0) throw new InvalidOperationException(Marshal.PtrToStringAnsi(LastStage()) + " returned XrResult " + code);
    }
    void TryStart()
    {
        if (session) return;
        try
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 || GraphicsSettings.currentRenderPipeline != null)
                throw new NotSupportedException("Use -force-d3d11 and the built-in Unity renderer.");
            if (!nativeLoaded)
            {
                foreach (string file in new[] {"openxr_loader.dll", "FoNOpenXR.dll"})
                    if (LoadLibraryW(Path.Combine(Path.GetDirectoryName(Info.Location),file)) == IntPtr.Zero)
                        throw new InvalidOperationException(file + " Windows error " + Marshal.GetLastWin32Error());
                nativeLoaded = true;
            }
            callback = RenderCallback();
            previousSubmit=0;
            ResetTiming();
            fastPathFault=fastPathPaused=submitted=false;
            Logger.LogInfo($"OpenXR performance paths skipDesktop={skipDesktop.Value} hideHull={hideHull.Value} cacheInterior={cacheInterior.Value} cacheInstruments={cacheInstruments.Value} halfPanel={halfPanel.Value} (Ctrl + diagnostics key toggles comparison)");
            firstFrame = true;
            session = true;
            // A pooled render target can have no D3D resource until its first draw.
            // Use Unity's resident texture to get the device before swapchain creation.
            IntPtr resource = Texture2D.whiteTexture.GetNativeTexturePtr();
            if (resource == IntPtr.Zero)
            {
                var probe = new RenderTexture(16, 16, 0, RenderTextureFormat.ARGB32);
                var saved = RenderTexture.active;
                try
                {
                    if (!probe.Create()) throw new InvalidOperationException("DX11 device probe allocation failed");
                    Graphics.Blit(Texture2D.whiteTexture, probe);
                    StartWithTexture(probe.GetNativeTexturePtr());
                }
                finally
                {
                    RenderTexture.active = saved;
                    Release(ref probe);
                }
            }
            else StartWithTexture(resource);
            if (asyncWait.Value) waiter=new FrameWaiter(WaitNextXR);
            Logger.LogInfo("OpenXR background prediction " + (waiter!=null));
            commands = new CommandBuffer { name = "OpenXR submit" };
            for (int i=0;i<2;i++)
            {
                eyes[i] = new RenderTexture(sizes[i].width,sizes[i].height,24,RenderTextureFormat.ARGB32);
                if (!eyes[i].Create()) throw new InvalidOperationException("Eye allocation failed");
                pointers[i]=IntPtr.Zero;
            }
            Logger.LogInfo("OpenXR runtime " + Marshal.PtrToStringAnsi(Runtime()) + " D3D11 " +
                sizes[0].width + "x" + sizes[0].height + " per eye on " + SystemInfo.graphicsDeviceName);
            oldVsync = QualitySettings.vSyncCount;
            oldFrameLimit = Application.targetFrameRate;
            timingChanged = true;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            placeMenu = recenterRequested = running = true;
            OpenLog();
            ResetTiming();
            status = "OpenXR enabled. F5 menu, F6 exit, F7 recenter.";
        }
        catch (Exception e) { Fail(e); }
    }

    void StartWithTexture(IntPtr resource)
    {
        if (resource == IntPtr.Zero)
            throw new InvalidOperationException("Unity returned no DX11 resource for the resident texture or rendered probe");
        Logger.LogInfo("DX11 texture ready. Starting OpenXR on " + SystemInfo.graphicsDeviceName);
        Check(StartXR(resource, Mathf.Clamp(resolution.Value, 0.25f, 1.5f), sizes));
    }

    GraphicsFormat OutputFormat()
    {
        bool srgb = QualitySettings.activeColorSpace == ColorSpace.Linear;
        return sizes[0].format == 29
            ? (srgb ? GraphicsFormat.R8G8B8A8_SRGB : GraphicsFormat.R8G8B8A8_UNorm)
            : (srgb ? GraphicsFormat.B8G8R8A8_SRGB : GraphicsFormat.B8G8R8A8_UNorm);
    }
    void CreateOutput(int index, RenderTexture source)
    {
        Release(ref output[index]);
        var format=OutputFormat();
        var target = new RenderTexture(source.width,source.height,0,format);
        output[index] = target;
        if (!target.Create() || target.graphicsFormat != format)
            throw new InvalidOperationException("OpenXR output format unavailable " + format);
        pointers[index] = IntPtr.Zero;
    }

    void Projection(int i, out float l, out float r, out float t, out float b)
    {
        l=Mathf.Tan(views[i].left);
        r=Mathf.Tan(views[i].right);
        t=-Mathf.Tan(views[i].up);
        b=-Mathf.Tan(views[i].down);
    }

    void LateUpdate()
    {
        headsetPoseValid=false;
        if (!session || !running) return;
        try
        {
            RefreshCockpit();
            CheckInteriorOwner();
            // Keep exposure current without pacing the desktop on xrWaitFrame.
            if (!centered || !CanRenderSeat(!HasCockpit() || (autoMenus.Value && GameMenuOpen()))) return;
            double start=NowMs();
            int valid=MeterXR(views);
            meterMs+=NowMs()-start;
            if (valid==0) return;
            ReadPose();
            Quaternion inverse = Quaternion.Inverse(centerYaw);
            SeatPose(out var seat,out var facing);
            UpdateHeadsetCamera(!HasCockpit() && HaveRig ? recordedMain : cockpit.camTransform.GetComponentInChildren<Camera>(),seat,facing,
                inverse*(headPosition-centerPosition),inverse*headRotation);
        }
        catch (Exception e) { Fail(e); }
    }

    void ReadPose()
    {
        headRotation=Quaternion.Slerp(views[0].pose.UnityRotation,views[1].pose.UnityRotation,0.5f);
        headPosition=(views[0].pose.UnityPosition+views[1].pose.UnityPosition)*0.5f;
    }

    bool StartFrame()
    {
        double start=NowMs();
        if (waiter!=null)
        {
            if (waiter.Collect(0)) readyFrames++;
            else if (!waiter.Collect(50)) { blockedMs+=NowMs()-start; waitTimeouts++; return false; }
        }
        blockedMs+=NowMs()-start;
        if (Busy()!=0) { skippedFrames++; return false; }
        Check(FrameResult());
        LogTiming();
        frame=BeginXR(views);
        Check(frame);
        if (frame<2) idleFrames++;
        if (frame==3) { StopVR(); return false; }
        if (frame==2)
        {
            if (firstFrame)
            {
                Logger.LogInfo("OpenXR stereo tracking active.");
                firstFrame=false;
            }
            ReadPose();
            showPanel=screen.Select(HasCockpit(),GameMenuOpen(),autoMenus.Value);
            inCockpit=CanRenderSeat(showPanel);
            if (inCockpit) CenterHead(headPosition,headRotation);
        }
        return frame!=0;
    }

    // Generic caches accept only dormant visual groups. The instrument
    // canvas has separate ownership and input handling below.
    public static bool VisualOnly(Type type)
    {
        return type==typeof(Transform) || type==typeof(MeshFilter) || type==typeof(MeshRenderer)
            || type==typeof(SkinnedMeshRenderer) || type==typeof(LODGroup);
    }

    public static bool GameWantsInterior(int slot, bool occupied)
        => occupied && (slot==1 || slot==11);

    sealed class InteriorGroup
    {
        public GameObject root;
        public bool borrowed;
        public Canvas canvas;
        public Behaviour raycaster;
        public bool raycasterWasEnabled, hiddenCanvas;
        public bool BorrowDisplay(GameObject candidate)
        {
            if (candidate.name!="UI_instruments") return false;
            var display=candidate.GetComponent<Canvas>();
            if (!display || !display.enabled || display.renderMode!=RenderMode.WorldSpace) return false;
            canvas=display;
            raycaster=candidate.GetComponent<UnityEngine.UI.GraphicRaycaster>();
            raycasterWasEnabled=raycaster && raycaster.enabled;
            if (raycasterWasEnabled) raycaster.enabled=false;
            candidate.GetComponentsInChildren<Renderer>(true,renderers);
            borrowed=true;
            candidate.SetActive(true);
            return true;
        }
        public readonly List<Renderer> renderers=new List<Renderer>();
        public readonly List<Renderer> hidden=new List<Renderer>();

        public void Reveal()
        {
            if (hiddenCanvas && canvas) canvas.enabled=true;
            hiddenCanvas=false;
            foreach (Renderer c in hidden) if (c!=null) c.forceRenderingOff=false;
            hidden.Clear();
        }

        public void Conceal()
        {
            if (canvas && canvas.enabled) { canvas.enabled=false; hiddenCanvas=true; }
            foreach (Renderer c in renderers)
            {
                if (c==null || c.forceRenderingOff) continue;
                hidden.Add(c);
                c.forceRenderingOff=true;
            }
        }

        public void Release(bool leaveVisible)
        {
            Reveal();
            if (borrowed && !leaveVisible && root!=null && root.activeSelf) root.SetActive(false);
            if (raycasterWasEnabled && raycaster) raycaster.enabled=true;
            raycasterWasEnabled=false;
            raycaster=null;
            canvas=null;
            borrowed=false;
            root=null;
            renderers.Clear();
        }
    }

    readonly InteriorGroup[] interior={new InteriorGroup(),new InteriorGroup(),null,new InteriorGroup()};
    readonly List<Component> parts=new List<Component>(256);
    bbt interiorOwner;
    GameObject interiorVessel;
    bool interiorBound;
    int interiorSlot;

    void ReleaseInterior()
    {
        if (!interiorBound) return;
        var vessel=interiorVessel!=null ? interiorVessel.GetComponent<bbx>() : null;
        bool visible=interiorOwner!=null && interiorOwner.isActiveAndEnabled &&
            GameWantsInterior(interiorOwner.camIndex,vessel!=null && !vessel.noPlayerInsideAircraft);
        foreach (var group in interior) if (group!=null) group.Release(visible);
        interiorBound=false;
        interiorOwner=null;
        interiorVessel=null;
        parts.Clear();
    }

    void CheckInteriorOwner()
    {
        if (!interiorBound) return;
        if (!running || fastPathPaused || (!cacheInterior.Value && !cacheInstruments.Value) || cockpit==null ||
            cockpit!=interiorOwner || cockpit.vesselGameObject!=interiorVessel ||
            cockpit.camIndex!=interiorSlot || !CanRenderSeat(true)) ReleaseInterior();
    }

    void BindInterior()
    {
        if (fastPathPaused || (!cacheInterior.Value && !cacheInstruments.Value) || !HaveRig) return;
        if (interiorBound)
        {
            bool same=true;
            for(int i=0;i<4;i++) if (i!=2 && interior[i].root!=meshRoots[i]) same=false;
            if (same) return;
            ReleaseInterior();
        }
        interiorBound=true;
        interiorOwner=cockpit;
        interiorSlot=cockpit.camIndex;
        interiorVessel=cockpit.vesselGameObject;
        for (int i=0;i<4;i++)
        {
            if (i==2) continue;
            var group=interior[i];
            var root=group.root=meshRoots[i];
            if (root==null || root.activeSelf || root.transform.IsChildOf(meshRoots[2].transform)) continue;
            if(i==3)
            {
                // Only the game's known world-space display, never scene menus.
                if(cacheInstruments.Value && group.BorrowDisplay(root))
                    Logger.LogInfo("External instrument canvas retained for slot "+interiorSlot);
                continue;
            }
            if (!cacheInterior.Value) continue;
            root.GetComponentsInChildren<Component>(true,parts);
            string incompatible=null;
            foreach (var part in parts)
            {
                if (part==null || !VisualOnly(part.GetType()))
                {
                    incompatible=part==null ? "missing" : part.GetType().Name;
                    break;
                }
                var renderer=part as Renderer;
                if (renderer!=null) group.renderers.Add(renderer);
            }
            parts.Clear();
            if (incompatible!=null || group.renderers.Count==0)
            {
                group.renderers.Clear();
                continue;
            }
            group.borrowed=true;
            root.SetActive(true);
        }
    }

    void SetMesh(int index,bool active)
    {
        var root=meshRoots[index];
        if (root==null || root.activeSelf==active) return;
        double start=NowMs();
        root.SetActive(active);
        groupTime[index]+=NowMs()-start;
    }

    // The ship has already rendered on the desktop. Leave its exterior scripts,
    // physics and animation state alone while hiding the hull for the two eyes.
    bool HideHullRenderers(GameObject root)
    {
        if (!hideHull.Value || fastPathPaused || !root.activeInHierarchy) return false;
        // Some prefabs share branches. Never suppress the cockpit or instruments.
        for (int i=0;i<4;i++)
            if (i!=2 && meshRoots[i]!=null && meshRoots[i].transform.IsChildOf(root.transform)) return false;
        root.GetComponentsInChildren<Renderer>(false,hullRenderers);
        if (hullRenderers.Count==0) return false;
        foreach (var renderer in hullRenderers)
        {
            if (renderer==null || !renderer.enabled || renderer.forceRenderingOff) continue;
            suppressed.Add(renderer);
            renderer.forceRenderingOff=true;
        }
        hullFrames++;
        return true;
    }

    void RestoreHull()
    {
        for (int i=suppressed.Count-1;i>=0;i--)
            if (suppressed[i]!=null) suppressed[i].forceRenderingOff=false;
        suppressed.Clear();
        hullRenderers.Clear();
    }

    bool RenderEyes()
    {
        if (interiorBound && (cockpit==null || cockpit!=interiorOwner || cockpit.camIndex!=interiorSlot || !inCockpit))
            ReleaseInterior();
        if (!inCockpit || !HasSeat()) return false;
        if (HasCockpit()) return DrawStereo();
        if (!ExternalSlot(cockpit.camIndex)) return false;
        // The external camera has already rendered. Match the four visibility
        // groups in bbt.lnd only for the two eye draws. Never switch camIndex.
        double switchStart=NowMs(), renderCost=0;
        var instruments=cockpit.vesselGameObject.GetComponent<bce>();
        meshRoots[0]=cockpit.cockpitMeshObject;
        meshRoots[1]=cockpit.vesselMeshGroup_Cockpit_View;
        meshRoots[2]=cockpit.vesselMeshGroup_Ext_View;
        meshRoots[3]=instruments!=null ? instruments.gui_instruments_group : null;
        if (meshRoots[0]==null || meshRoots[1]==null || meshRoots[2]==null) return false;
        BindInterior();
        for(int i=0;i<4;i++) meshActive[i]=meshRoots[i]!=null && meshRoots[i].activeSelf;
        try
        {
            double hullStart=NowMs();
            bool hidden=HideHullRenderers(meshRoots[2]);
            hullTime+=NowMs()-hullStart;
            bool reused=false;
            for(int i=0;i<4;i++)
            {
                if (i==2 && hidden) continue;
                if (i!=2 && interior[i].borrowed)
                {
                    double start=NowMs();
                    interior[i].Reveal();
                    if (i==3) instrumentFrames++;
                    groupTime[i]+=NowMs()-start;
                    reused=true;
                }
                SetMesh(i,i!=2);
            }
            if (reused) reuseFrames++;
            if (!meshRoots[0].activeInHierarchy) return false;
            // When we have a cockpit stack, each eye camera already receives an
            // absolute seat pose. Keep the orbit controller in its game pose.
            if (HaveRig)
            {
                double begin=NowMs();
                bool drawn=DrawStereo();
                renderCost=NowMs()-begin;
                return drawn;
            }
            // Without a recorded stack, use the original startup fallback
            // and temporarily place the controller at the seat for the cameras,
            // including scripts that follow its transform during Camera.Render.
            SeatPose(out var seat,out var facing);
            Transform rig=cockpit.camTransform;
            var local=rig.localPosition;
            var orientation=rig.localRotation;
            try
            {
                rig.SetPositionAndRotation(seat,facing);
                double start=NowMs();
                bool ok=DrawStereo();
                renderCost=NowMs()-start;
                return ok;
            }
            finally
            {
                rig.SetLocalPositionAndRotation(local,orientation);
            }
        }
        finally
        {
            double hullStart=NowMs();
            RestoreHull();
            hullTime+=NowMs()-hullStart;
            for(int i=3;i>=0;i--)
            {
                if (i!=2 && interior[i].borrowed)
                {
                    double start=NowMs();
                    interior[i].Conceal();
                    groupTime[i]+=NowMs()-start;
                }
                else SetMesh(i,meshActive[i]);
                meshRoots[i]=null;
            }
            switchMs+=NowMs()-switchStart-renderCost;
            switchFrames++;
        }
    }

    bool CollectCameras()
    {
        int count = Camera.allCamerasCount;
        if (cameraBuffer.Length < count) cameraBuffer = new Camera[count+4];
        count = Camera.GetAllCameras(cameraBuffer);
        cameras.Clear();
        bool scene=false;
        for (int i=0;i<count;i++)
        {
            var c=cameraBuffer[i];
            if (!c.isActiveAndEnabled || c.targetTexture!=null || c.cameraType!=CameraType.Game) continue;
            int j=cameras.Count;
            while (j>0 && cameras[j-1].depth>c.depth) j--;
            cameras.Insert(j,c);
            scene |= !c.orthographic;
        }
        return scene;
    }

    void RememberCockpit(Camera main, Vector3 seat, Quaternion facing)
    {
        recordedRig=cockpit;
        recordedVessel=cockpit.vesselGameObject;
        recordedMain=main;
        Transform vessel=recordedVessel.transform;
        seatLocal=vessel.InverseTransformPoint(seat);
        seatLocalRotation=Quaternion.Inverse(vessel.rotation)*facing;
        cockpitLayers.Clear();
        var inverse=Quaternion.Inverse(main.transform.rotation);
        foreach (var c in cameras)
        {
            // The desktop UI has already been captured on the panel.
            if (c.orthographic) continue;
            cockpitLayers.Add(new Layer {
                camera=c,mask=c.cullingMask,near=c.nearClipPlane,
                relative=inverse*c.transform.rotation,
                seatSpace=LocalEye(c==main,c.transform.IsChildOf(cockpit.camTransform),c.orthographic,c.nearClipPlane)
            });
        }
    }

    bool DrawStereo()
    {
        bool external=!HasCockpit();
        SeatPose(out var seat,out var facing);
        bool cached=external && HaveRig;
        if (!cached && !CollectCameras()) return false;
        Camera original=cached ? recordedMain : cockpit.camTransform.GetComponentInChildren<Camera>();
        if (!cached && showPanel && (original==null || !cameras.Contains(original))) return false;
        if (!external && original!=null && !original.orthographic && cameras.Contains(original) && cockpit.vesselGameObject!=null)
            RememberCockpit(original,seat,facing);
        if (loggedSlot!=cockpit.camIndex)
        {
            loggedSlot=cockpit.camIndex;
            Logger.LogInfo($"Seat render slot={loggedSlot} type={cockpit.currentCam} cached={cached} layers={cockpitLayers.Count} main={original?.name} seatLocal={seatLocal}");

        }
        Quaternion desktopRotation=original!=null ? original.transform.rotation : facing;
        Quaternion tracking=facing*Quaternion.Inverse(centerYaw);
        float units=Mathf.Clamp(worldScale.Value,0.1f,10f);
        for (int i=0;i<2;i++)
        {
            RenderingEye=i;
            Projection(i,out eyeSlopes.x,out eyeSlopes.y,out eyeSlopes.z,out eyeSlopes.w);
            var pose=views[i].pose;
            Vector3 offset=tracking*(pose.UnityPosition-centerPosition)*units;
            Quaternion look=tracking*pose.UnityRotation;
            RenderTexture.active=eyes[i];
            GL.Clear(true,true,Color.black);
            if (cached)
            {
                bool drew=false;
                foreach (var layer in cockpitLayers)
                {
                    Camera c=layer.camera;
                    if (c==null || !c.gameObject.activeInHierarchy || c.targetTexture!=null) continue;
                    RenderCamera(c,eyes[i],i,seat,offset,look,layer.seatSpace,c==recordedMain,layer);
                    drew |= c==original;
                }
                if (!drew) return false;
            }
            else
            {
                Quaternion delta=look*Quaternion.Inverse(desktopRotation);
                foreach (var camera in cameras)
                {
                    if (external && camera.orthographic) continue;
                    bool local=LocalEye(camera==original,camera.transform.IsChildOf(cockpit.camTransform),camera.orthographic,camera.nearClipPlane);
                    RenderCamera(camera,eyes[i],i,seat,offset,external ? look*Quaternion.Inverse(camera.transform.rotation) : delta,local,camera==original);
                }
            }
            CopyOutput(i,eyes[i],flipY.Value);
        }
        return true;
    }

    void CopyOutput(int i, RenderTexture source, bool flip)
    {
        RenderTexture target=source;
        if (flip || source.graphicsFormat!=OutputFormat())
        {
            if (output[i]==null || !output[i].IsCreated()) CreateOutput(i,source);
            target=output[i];
            if (flip) Graphics.Blit(source,target,new Vector2(1,-1),new Vector2(0,1));
            else Graphics.Blit(source,target);
        }
        if (pointers[i] == IntPtr.Zero || pointerSources[i]!=target)
        {
            pointerSources[i]=target;
            pointers[i] = target.GetNativeTexturePtr();
            if (pointers[i] == IntPtr.Zero)
                throw new InvalidOperationException("DX11 output texture unavailable after first draw, target " + i);
        }
    }
    void CapturePanel()
    {
        if (desktop==null || desktop.width!=Screen.width || desktop.height!=Screen.height)
        {
            Release(ref desktop);
            desktop=new RenderTexture(Screen.width,Screen.height,0,OutputFormat());
            if (!desktop.Create()) throw new InvalidOperationException("Menu texture allocation failed");
            Release(ref output[2]);
            pointers[2]=IntPtr.Zero;
        }
        ScreenCapture.CaptureScreenshotIntoRenderTexture(desktop);
        lastPanelFlip=flipMenu.Value;
        CopyOutput(2,desktop,lastPanelFlip);
    }

    void AddMenu(ref Submission submission)
    {
        if (submitted && !showPanel)
        {
            if (menuVisible) Logger.LogInfo("OpenXR resumed cockpit stereo");
            menuVisible=false;
            return;
        }
        if (!menuVisible || placeMenu || panelOverCockpit!=submitted)
        {
            panelOverCockpit=submitted;
            Logger.LogInfo((submitted ? "OpenXR cockpit panel " : "OpenXR flat screen ") +
                (GameMenuOpen() ? menus.currentMenu + "/" + menus.currentPanel : "camera or F5"));
            Vector3 forward = Vector3.ProjectOnPlane(headRotation * Vector3.forward,Vector3.up);
            var yaw = forward.sqrMagnitude > 0.001f ? Quaternion.LookRotation(forward) : centerYaw;
            var rotation=submitted ? centerYaw*Quaternion.Euler(-Mathf.Clamp(panelElevation.Value,-30f,40f),0,0) : yaw;
            var origin=submitted ? centerPosition : headPosition;
            menuPose=Pose.FromUnity(origin+rotation*Vector3.forward*Mathf.Clamp(menuDistance.Value,0.5f,5f),rotation);
            placeMenu=false;
        }
        menuVisible=true;
        submission.menu=pointers[2];
        submission.menuPose=menuPose;
        submission.width=Mathf.Clamp(menuWidth.Value,0.5f,4f);
        submission.height=submission.width*desktop.height/desktop.width;
    }

    IEnumerator RenderLoop()
    {
        var end=new WaitForEndOfFrame();
        while (true)
        {
            yield return end;
            bool skippedDesktop=parked.Count!=0;
            if (skippedDesktop) RestoreCameras();
            bool reuse=skippedDesktop && repeatPanel;
            lastPanelFresh=false;

            if (!session) continue;
            if (!running) { ShutdownIfIdle(); continue; }

            try
            {
                if(reuse && desktop) Graphics.Blit(desktop,(RenderTexture)null);
                double startXR=NowMs();
                if (!StartFrame())
                {
                    if (skippedDesktop && running) MirrorDesktop();
                    continue;
                }
                reuse=reuse && desktop && desktop.IsCreated() && lastPanelFlip==flipMenu.Value &&
                    desktop.width==Screen.width && desktop.height==Screen.height &&
                    frame==2 && showPanel && inCockpit && HaveRig && !GameMenuOpen()
                    && cockpit.camIndex==4 && lastPanelShip==cockpit.vesselGameObject;
                if (skippedDesktop && !reuse && (frame!=2 || showPanel || !inCockpit))
                {
                    // Restore a real desktop if a panel opened between LateUpdate
                    // and the end of frame. Do not capture the previous eye as UI.
                    if (CollectCameras()) foreach (Camera c in cameras) c.Render();
                }
                else if (skippedDesktop) savedFrames++;
                double drawStart=NowMs(),meshBefore=switchMs,instrumentsBefore=groupTime[3];
                var submission=new Submission();
                submitted=false;
                if (frame==2)
                {
                    var saved=RenderTexture.active;
                    // Unity can open a panel after our early LateUpdate. Capture
                    // the completed desktop (including OnGUI) on that same frame.
                    try
                    {
                        if (reuse) repeatedPanels++;
                        else if (showPanel)
                        {
                            double captureStart=NowMs();
                            CapturePanel();
                            lastPanelFresh=true;
                            lastPanelSlot=HasSeat()?cockpit.camIndex:-1;
                            lastPanelShip=HasSeat()?cockpit.vesselGameObject:null;
                            captureMs+=NowMs()-captureStart;
                        }
                        submitted=RenderEyes();
                        if (submitted) lastFallback=-1;
                        else if (HasSeat() && cockpitBehindScreen.Value && lastFallback!=cockpit.camIndex)
                        {
                            lastFallback=cockpit.camIndex;
                            Logger.LogInfo($"Screen only slot={lastFallback} type={cockpit.currentCam} eligible={inCockpit} cached={HaveRig} mesh={cockpit.cockpitMeshObject} ship={cockpit.vesselGameObject}");
                            DumpCameras();
                        }
                        if (!submitted && !showPanel) { RenderTexture.active=saved; CapturePanel(); }
                    }
                    finally { RenderingEye=-1; RenderTexture.active=saved; }
                    if (submitted) { submission.left=pointers[0]; submission.right=pointers[1]; }
                    AddMenu(ref submission);

                }
                double cost=NowMs()-drawStart;
                eyeMs+=cost;
                if (submitted && showPanel) panelDrawMs+=cost;
                else if (submitted) stereoDrawMs+=cost;
                commands.Clear();
                commands.IssuePluginEventAndData(callback,1,IntPtr.Zero);
                Check(QueueFrame(ref submission,reuse));
                try { Graphics.ExecuteCommandBuffer(commands); }
                catch { CancelUnqueued(); throw; }
                if (waiter!=null && CanPredict()!=0) waiter.Request();
                MirrorDesktop();
                if (submitted || submission.menu!=IntPtr.Zero)
                    TrackSubmission(startXR,drawStart,cost,switchMs-meshBefore,groupTime[3]-instrumentsBefore,submission.menu!=IntPtr.Zero,reuse);
                if (submitted) stereoFrames++;
                if (submission.menu != IntPtr.Zero)
                {
                    menuFrames++;
                    if (submitted) combinedFrames++;
                }
                frame=0;
            }
            catch (Exception e) { Fail(e); }
        }
    }

    void Fail(Exception e)
    {
        StopVR();
        status="OpenXR failed " + e.Message;
        Logger.LogError(e);
    }

    void StopVR()
    {
        WriteWindow("stop");
        CloseLog();
        RestoreCameras();
        ReleaseInterior();
        running=centered=headsetPoseValid=menuVisible=false;

        lastPanelFresh=repeatPanel=false;
        lastPanelShip=null;
        screen.Reset();
        cockpitLayers.Clear();
        recordedRig=null;
        recordedVessel=null;
        recordedMain=null;
        loggedSlot=-1;
        frame=0;
        RestoreTiming();
        status="F6 to enable OpenXR.";
        ShutdownIfIdle();
    }

    static void Release(ref RenderTexture texture)
    {
        if (texture!=null) { texture.Release(); Destroy(texture); texture=null; }
    }

    void ShutdownIfIdle()
    {
        if (!session || Busy()!=0 || (waiter!=null && !waiter.Idle)) return;
        waiter?.Dispose();
        waiter=null;
        Array.Clear(pointerSources,0,pointerSources.Length);
        StopXR();
        session=false;
        commands?.Release();
        commands=null;
        for (int i=0;i<2;i++) Release(ref eyes[i]);
        for (int i=0;i<3;i++) Release(ref output[i]);
        Release(ref desktop);
    }

    void OnDisable() { RestoreCameras(); ReleaseInterior(); }

    void OnDestroy()
    {
        StopVR();
        if (mirrorPass!=null) Destroy(mirrorPass);
        if (headsetCamera!=null) Destroy(headsetCamera.gameObject);
        if (instance==this) instance=null;
    }
    void OnGUI() { if (running || status.StartsWith("OpenXR failed")) GUI.Label(new Rect(16,16,1100,40),status); }
}

// Run after the normal LateUpdate camera logic and before Unity renders.
[DefaultExecutionOrder(32000)]
public sealed class MirrorPass : MonoBehaviour
{
    internal CockpitVR owner;
    void LateUpdate() { if (owner!=null && owner.isActiveAndEnabled) owner.PrepareMirror(); }
    void OnDisable() { if (owner!=null) owner.RestoreCameras(); }
}
