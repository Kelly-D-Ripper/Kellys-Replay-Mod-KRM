using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Cysharp.Threading.Tasks;
using NuclearOption.SceneLoading;
using ReplayMod.Core;
using UnityEngine;

// Records a busy multi-aircraft fight for replay performance comparisons and
// measures the live frame rate of the same scene while it records.
public static class PerfStressProbe
{
    static async UniTask Wait(float seconds){float until=Time.realtimeSinceStartup+seconds;while(Time.realtimeSinceStartup<until)await UniTask.NextFrame();}
    static async UniTask Until(Func<bool> ready,float timeout,string reason){float end=Time.realtimeSinceStartup+timeout;while(!ready()){if(Time.realtimeSinceStartup>end)throw new TimeoutException(reason);await UniTask.NextFrame();}}
    public static async UniTask Record(MapKey key,int count,Action<string> log)
    {
        float oldVolume=AudioListener.volume;AudioListener.volume=0;
        try
        {
            GameManager.OverrideTargetFrameRate=1000;Application.targetFrameRate=1000;QualitySettings.vSyncCount=0;
            await ReplayManager.i.SwitchState(ModStates.Idle);await ReplayMod.Misc.SceneHelper.LoadSceneAsync(key,"Replay stress recording");
            await Until(()=>RollingRecordingController.IsUsableGameplay(),60,"Live scene unavailable");TimeScaleManager.Scale=1;
            var hqs=UnityEngine.Object.FindObjectsOfType<FactionHQ>().ToArray();
            await ReplayManager.i.SwitchState(ModStates.Record);
            await Until(()=>Recorder.Active!=null&&Recorder.Active.IsRecording,15,"Recorder unavailable");
            string partial=Recorder.Active.RecordingPath;
            var names=new[]{"SmallFighter1","Multirole1","Fighter1","CAS1","COIN","AttackHelo1"};
            var spawned=new List<Aircraft>();
            for(int i=0;i<count;i++)
            {
                if(!Encyclopedia.Lookup.TryGetValue(names[i%names.Length],out var value)||!(value is AircraftDefinition definition))continue;
                var loadouts=definition.aircraftParameters?.loadouts;
                var loadout=loadouts!=null&&loadouts.Count>0?loadouts[0]:null;
                int side=i%Math.Max(1,hqs.Length);
                // Two groups facing each other a few kilometres apart so they engage.
                float x=(i/2%10)*350f,y=2500f+(i%5)*250f,z=side==0?-2500f:2500f;
                var rotation=Quaternion.LookRotation(new Vector3(0,0,side==0?1:-1));
                var craft=NetworkSceneSingleton<Spawner>.i.SpawnAircraft(null,definition.unitPrefab,loadout,1f,default(LiveryKey),new GlobalPosition(x,y,z),rotation,rotation*new Vector3(0,0,140),null,hqs.Length>0?hqs[side]:null,null,1f,1f);
                if(craft!=null)spawned.Add(craft);
                await UniTask.NextFrame();
            }
            log("STRESS spawned aircraft="+spawned.Count+" of "+count+" factions="+hqs.Length);
            await Wait(8);
            var frames=new List<float>();float end=Time.realtimeSinceStartup+12;
            while(Time.realtimeSinceStartup<end){await UniTask.NextFrame(PlayerLoopTiming.LastPostLateUpdate);frames.Add(Time.unscaledDeltaTime*1000f);}
            frames.Sort();
            log("STRESS live while recording frames="+frames.Count+" fps="+(frames.Count/frames.Sum()*1000).ToString("F1")+" p95Ms="+frames[(int)(frames.Count*.95)].ToString("F2")+
                " aircraft alive="+spawned.Count(a=>a!=null&&!a.disabled)+" missiles="+UnityEngine.Object.FindObjectsOfType<Missile>().Length);
            await Wait(25);
            await ReplayManager.i.SwitchState(ModStates.Idle);
            string file=partial.EndsWith(".partial",StringComparison.OrdinalIgnoreCase)?partial.Substring(0,partial.Length-8):partial;
            if(!File.Exists(file))throw new Exception("Final recording missing: "+ReplayManager.i.LastRecordingStopStatus);
            log("STRESS recording="+Path.GetFileName(file)+" bytes="+new FileInfo(file).Length);
        }
        finally{AudioListener.volume=oldVolume;}
    }
}
