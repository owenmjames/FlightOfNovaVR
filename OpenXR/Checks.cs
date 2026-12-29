using System;
using System.Reflection;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;

public static class ManagedChecks
{
    static void Check(bool condition, string name) { if (!condition) throw new Exception(name); }
    public static void Main()
    {
        var window=new CockpitVR.GapWindow();
        Check(window.Record(11.1,false) && !window.Record(9,true),"peak tracking");
        Check(window.Record(17,true) && window.Record(23,false) && window.Record(36,true),"gap thresholds");
        Check(window.over16==3 && window.over22==2 && window.over33==1 &&
            window.withCollection==2 && window.peak==36,"gap counts");
        Console.WriteLine("PASS gap accounting and GC coincidence.");
        using (var gate=new System.Threading.ManualResetEvent(false))
        using (var entered=new System.Threading.ManualResetEvent(false))
        using (var worker=new CockpitVR.FrameWaiter(()=>{ entered.Set(); gate.WaitOne(2000); return 0; }))
        {
            worker.Request();
            Check(entered.WaitOne(1000) && !worker.Collect(1), "wait overlaps Unity work");
            bool rejected=false;
            try { worker.Request(); } catch (InvalidOperationException) { rejected=true; }
            Check(rejected,"duplicate wait");
            gate.Set();
            Check(worker.Collect(1000),"completion");
            for (int i=0;i<1000;i++) { worker.Request(); Check(worker.Collect(1000),"worker reuse"); }
        }
        using (var worker=new CockpitVR.FrameWaiter(()=>-2))
        {
            worker.Request();
            bool error=false;
            try { worker.Collect(1000); } catch (InvalidOperationException e) { error=e.Message.Contains("-2"); }
            Check(error,"propagate worker error");
        }
        Console.WriteLine("PASS asynchronous pacing, timeout, duplicate prevention, 1000 cycles, errors and shutdown.");
        Check(Marshal.SizeOf(typeof(CockpitVR.Eye))==44,"eye ABI");
        Check(Marshal.SizeOf(typeof(CockpitVR.Submission))==64,"submission ABI");
        Check((int)Marshal.OffsetOf(typeof(CockpitVR.Submission),"width")==52,"quad width ABI");
        var q = new Quaternion(0.5f,-0.5f,0.5f,0.5f);
        var pose = CockpitVR.Pose.FromUnity(new Vector3(1,2,3),q);
        Check(pose.position.z==-3 && pose.orientation.x==-.5f && pose.orientation.y==.5f && pose.orientation.z==.5f,"OpenXR handedness");
        Check(pose.UnityPosition.z==3 && pose.UnityRotation.y==-.5f,"tracking roundtrip");
        Console.WriteLine("PASS OpenXR managed pose conversion and native frame layouts.");
        var screen = new CockpitVR.ScreenPolicy();
        screen.Toggle();
        Check(screen.Select(false,true,true), "main menu on startup");
        Check(!screen.Select(true,false,true), "F5 startup releases when boarding");
        Check(screen.Select(true,true,true), "pause with cockpit still active");
        Check(screen.Select(false,false,true), "third person");
        screen.Toggle();
        Check(screen.Select(false,false,true), "F5 cannot blank third person");
        Check(!screen.Select(true,false,true), "automatic return");
        screen.Toggle();
        Check(screen.Select(true,false,true), "manual preview");
        screen.Toggle();
        Check(!screen.Select(true,false,true), "manual close");
        Console.WriteLine("PASS automatic main menu, pause, third person, cockpit and F5 transitions.");
        Check(CockpitVR.StereoAllowed(true,false,true,true,true),"menu over cockpit");
        Check(CockpitVR.StereoAllowed(false,true,true,true,true),"third person over cockpit");
        Check(!CockpitVR.StereoAllowed(false,true,true,true,false),"empty ship");
        Check(!CockpitVR.StereoAllowed(false,false,true,true,true),"unsupported external camera");
        Check(!CockpitVR.StereoAllowed(true,false,true,false,true),"flat panel override");
        Check(CockpitVR.StereoAllowed(true,false,false,false,true),"ordinary stereo unaffected");
        Check(CockpitVR.SubmittedCount(440,440,440)==440 && CockpitVR.SubmittedCount(420,100,80)==440,"layer accounting");
        Console.WriteLine("PASS cockpit panel, third person, fallback, opt-out and frame accounting.");
        Check(CockpitVR.ExternalSlot(4) && CockpitVR.ExternalSlot(5), "orbit and still spot");
        Check(CockpitVR.ExternalSlot(7) && CockpitVR.ExternalSlot(12) && CockpitVR.ExternalSlot(16),"fixed hull views");
        Check(!CockpitVR.ExternalSlot(1) && !CockpitVR.ExternalSlot(0) && !CockpitVR.ExternalSlot(6),"keep normal, invalid and crash views separate");
        Check(CockpitVR.LocalEye(true,true,false,.01f) && CockpitVR.LocalEye(false,true,false,.35f),"shared near and mid eye origin");
        Check(!CockpitVR.LocalEye(false,true,false,1499f) && !CockpitVR.LocalEye(false,false,false,.35f)
            && !CockpitVR.LocalEye(false,true,true,.01f),"preserve far and independent cameras");
        Check(CockpitVR.EyeNear(false,.35f,.03f)==.35f && CockpitVR.EyeNear(true,.01f,.03f)==.01f &&
            CockpitVR.EyeNear(true,.01f,.001f)==.005f,"preserve depth split and close range");
        Console.WriteLine("PASS near/mid eye origin and depth split.");
        var forward=CockpitVR.LayerFacing(q,new Quaternion(0,0,0,1));
        Check(forward.x==q.x && forward.y==q.y && forward.z==q.z && forward.w==q.w,"main view follows headset");
        var sideways=CockpitVR.LayerFacing(q,new Quaternion(0,1,0,0));
        Check(sideways.x==-.5f && sideways.y==.5f && sideways.z==.5f && sideways.w==.5f,"preserve layer orientation in headset space");
        Console.WriteLine("PASS fixed camera slots and cockpit-relative layer rotations.");
        for(int mask=0;mask<32;mask++)
        foreach(int slot in new[]{1,4,5,7,10,11,12})
            Check(CockpitVR.RepeatOrbit((mask&1)!=0,(mask&2)!=0,(mask&4)!=0,slot,(mask&8)!=0,(mask&16)!=0)
                == (slot==4 && mask==7),"fresh panel, same vessel and orbit only");
        Console.WriteLine("PASS 224 panel cadence and fallback checks.");
        var docking = new CockpitVR.ScreenPolicy();
        Check(!docking.Select(true,false,true), "seated before approach");
        bool dockSlot=CockpitVR.ExternalSlot(10);
        foreach (bool launcher in new[]{false,true})
        {
            bool panel=docking.Select(false,launcher,true);
            Check(panel && CockpitVR.StereoAllowed(false,dockSlot,panel,true,true),"docking camera and seat");
            Check(!CockpitVR.StereoAllowed(false,dockSlot,panel,false,true),"screen-only docking preference");
            Check(!CockpitVR.StereoAllowed(false,dockSlot,panel,true,false),"no cockpit for empty vessel");
        }
        Check(!docking.Select(true,false,true),"docking panel closes on cockpit return");
        Check(!CockpitVR.ExternalSlot(9) && !CockpitVR.ExternalSlot(11),"landing and FMS remain separate");
        Console.WriteLine("PASS docking approach, launcher, screen-only fallback and return to seat.");
        for (int bits=0;bits<128;bits++)
        {
            bool skip=CockpitVR.CanSkipMirror((bits&1)!=0,(bits&2)!=0,(bits&4)!=0,(bits&8)!=0,
                (bits&16)!=0,(bits&32)!=0,(bits&64)!=0);
            Check(skip==(bits==15),"desktop mirror guard "+bits);
        }
        double[] timing={21,11,13,12,999};
        Check(CockpitVR.Percentile95(timing,4)==21 && CockpitVR.Percentile95(timing,0)==0,"ignore stale telemetry");
        var matrix=Matrix4x4.identity;
        var changed=matrix;
        changed[12]=0.01f;
        Check(CockpitVR.Approximately(matrix,matrix) && !CockpitVR.Approximately(matrix,changed),"matrix comparisons");
        var bytes=GC.GetAllocatedBytesForCurrentThread();
        for (int n=0;n<18000;n++) if (!CockpitVR.Approximately(matrix,matrix)) throw new Exception("matrix equality");
        var used=GC.GetAllocatedBytesForCurrentThread()-bytes;
        Check(used<1024,"unexpected matrix garbage "+used);
        Console.WriteLine("PASS 128 mirror guards, p95 and 18,000 camera matrix checks ("+used+" allocated bytes).");
        Check(CockpitVR.VisualOnly(typeof(Transform)) && CockpitVR.VisualOnly(typeof(MeshFilter)) &&
              CockpitVR.VisualOnly(typeof(MeshRenderer)) && CockpitVR.VisualOnly(typeof(SkinnedMeshRenderer)), "visual groups");
        Check(!CockpitVR.VisualOnly(typeof(Camera)) && !CockpitVR.VisualOnly(typeof(MonoBehaviour)) &&
              !CockpitVR.VisualOnly(typeof(Light)) && !CockpitVR.VisualOnly(null), "reject active logic in cached mesh roots");
        foreach (int slot in new[]{1,4,5,7,9,10,11,12,16}) {
            Check(!CockpitVR.GameWantsInterior(slot,false),"unoccupied vessel");
            Check(CockpitVR.GameWantsInterior(slot,true)==(slot==1 || slot==11),"restore normal interior on camera change");
        }
        Console.WriteLine("PASS visual mesh eligibility, inactive vessel, cockpit and external restoration policy.");
        Check(!CockpitVR.OutsideOrbitFrame(new Vector3(.5f,.5f,30f)), "normal orbit");
        Check(CockpitVR.OutsideOrbitFrame(new Vector3(.5f,.5f,-1f)) &&
              CockpitVR.OutsideOrbitFrame(new Vector3(.5f,2f,3f)) &&
              CockpitVR.OutsideOrbitFrame(new Vector3(float.NaN,.5f,1f)), "orbit diagnostics");
        Console.WriteLine("PASS in-frame, displaced, behind-camera and invalid orbit positions.");
        var skyType = Assembly.LoadFrom(Environment.GetEnvironmentVariable("FON_RADIANCE_DLL")).GetType("Radiance.SkyLighting", true);
        var sky = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(skyType);
        var gameAssembly = Assembly.Load("Assembly-CSharp");
        var sunType = gameAssembly.GetTypes().Single(t => t.GetField("skyBrightnessOverSun01") != null && t.GetField("skyExposureOverSun01") != null);
        var skyField = sunType.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Single(f => f.FieldType.Name == "SgtSky");
        skyType.GetField("_skyField", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(sky, skyField);
        RadianceCompatibility.ResolveSkySetters(sky, sunType);
        var brightness = skyType.GetField("_brightness", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(sky) as FieldInfo;
        var exposure = skyType.GetField("_exposure", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(sky) as FieldInfo;
        Check(brightness != null && exposure != null && brightness != exposure, "current game's sky setter resolution");
        Console.WriteLine("PASS: compatibility adapter resolves the installed game's actual sky setters to " + brightness.Name + " and " + exposure.Name + ".");
        Check(Math.Abs(RadianceCompatibility.SkyBrightnessScale(0.00001f, 0.00001f, true) - 1f) < 0.0001f, "SGT exposure counted once when sunlight is pre-exposed");
        Check(Math.Abs(RadianceCompatibility.SkyBrightnessScale(0.00002f, 0.00001f, true) - 2f) < 0.0001f, "independent sky trim retained");
        Check(RadianceCompatibility.SkyBrightnessScale(0.00001f, 0.00001f, false) == 0.00001f, "unexposed light retains sky pre-exposure");
        FieldInfo brightnessId, exposureId;
        var upload = RadianceCompatibility.FindSkyUpload(skyField.FieldType, brightness, exposure, out brightnessId, out exposureId);
        Check(upload != null && brightnessId != null && exposureId != null && brightnessId != exposureId, "actual SGT shader upload and separate channel IDs");
        Check(upload.GetParameters()[1].ParameterType == typeof(Camera), "SGT per-camera rebuild signature");
        var bindingType = skyType.Assembly.GetType("Radiance.GameBinding", true);
        Check(bindingType.GetField("SunSource", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) != null || bindingType.GetProperty("SunSource") != null, "current Radiance sun binding");
        Console.WriteLine("PASS: installed SGT atmosphere shader upload " + upload.Name + " resolves distinct brightness/exposure IDs and per-camera parameters.");
        var radianceType = skyType.Assembly.GetType("Radiance.RadiancePlugin", true);
        Check(RadianceCompatibility.FindMeterMethod(radianceType).Name == "Meter", "actual installed metering hook");
        Check(radianceType.GetMethod("ResolveCamera", BindingFlags.NonPublic | BindingFlags.Instance) != null, "actual view-direction hook");
        Check(!RadianceCompatibility.ShouldMeter(true, -1, 20, 19), "reject desktop meter in VR");
        Check(RadianceCompatibility.ShouldMeter(true, 0, 20, 19), "accept first left eye meter");
        Check(!RadianceCompatibility.ShouldMeter(true, 0, 20, 20), "reject repeated left eye meter");
        Check(!RadianceCompatibility.ShouldMeter(true, 1, 20, 19), "reject right eye meter");
        Check(RadianceCompatibility.ShouldMeter(false, -1, 20, 19), "restore normal desktop meter outside VR");
        Vector2 wide = CockpitVR.MirrorCrop(1f, 2f), tall = CockpitVR.MirrorCrop(2f, 1f);
        Check(wide.x == 1f && wide.y == 0.5f && tall.x == 0.5f && tall.y == 1f, "mirror crop preserves aspect");
        Console.WriteLine("PASS: correct installed Meter/ResolveCamera hooks; headset-only once-per-frame sampling with desktop fallback; mirror crop preserves aspect.");
    }
}
