using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ReplayMod.Core;
using UnityEngine;
using UnityEngine.Scripting;

namespace ReplayMod.Diagnostics;

// Watches for the garbage collector stopping. It tries to restart it, records what
// worked in the log and memory CSV, and otherwise ends recording or recovery
// while there is still memory to finish the file.
public sealed class ReplayMemoryWatchdog : MonoBehaviour
{
    private const float IntervalSeconds=1;
    // Unity's Mono keeps an internal disable counter that GCMode does not show.
    private const int MaximumCounterSteps=16;
    private readonly ReplayMemoryGuard guard=new ReplayMemoryGuard();
    private float next;
    private bool stopLogged;

    [DllImport("mono-2.0-bdwgc")] private static extern int mono_unity_gc_is_disabled();
    [DllImport("mono-2.0-bdwgc")] private static extern void mono_unity_gc_enable();
    [DllImport("mono-2.0-bdwgc")] private static extern void mono_unity_gc_disable();

    // "yes", "no", or "unknown" on a runtime without this entry point.
    internal static string CollectorDisabled()
    {
        try{return mono_unity_gc_is_disabled()!=0?"yes":"no";}
        catch(Exception){return "unknown";}
    }
    private static bool Working=>ReplayRecordingRecovery.IsBusy||ReplayMod.Core.Recorder.Active!=null;
    private void Update()
    {
        if(Time.realtimeSinceStartup<next)return;
        next=Time.realtimeSinceStartup+IntervalSeconds;
        try
        {
            switch(guard.Update(GC.GetTotalMemory(false),GC.CollectionCount(0)))
            {
                case ReplayMemoryAction.Restart:Restart();break;
                case ReplayMemoryAction.Recovered:stopLogged=false;Report("Garbage collector is running again.");break;
                case ReplayMemoryAction.Stop:Stop();break;
            }
        }
        catch(Exception error){enabled=false;Plugin.logger.LogError("Memory watchdog stopped: "+error);}
    }
    private void Restart()
    {
        // The game may pause collection on purpose for a short time. Only
        // override that when this mod is adding to the memory in use.
        bool paused=GarbageCollector.GCMode==GarbageCollector.Mode.Disabled;
        Report("Garbage collector has stopped (attempt "+guard.Attempts+"): no collection while memory grew by "+Megabytes(guard.GrownBytes)+". "+State());
        if(paused&&!Working){Report("The game has paused collection itself; leaving it alone.");return;}
        if(paused)GarbageCollector.GCMode=GarbageCollector.Mode.Enabled;
        string counter=ClearDisableCounter();
        int before=GC.CollectionCount(0);long used=GC.GetTotalMemory(false);var clock=Stopwatch.StartNew();
        GC.Collect();
        Report("Restart "+(GC.CollectionCount(0)>before?"worked":"did not work")+" after "+clock.ElapsedMilliseconds+" ms: freed "+Megabytes(used-GC.GetTotalMemory(false))+". Disable counter: "+counter+". "+State());
    }
    // A nonzero counter in either direction turns collection off, and its sign is
    // not visible, so step one way and then the other until it reads zero.
    private static string ClearDisableCounter()
    {
        try
        {
            if(mono_unity_gc_is_disabled()==0)return "already clear";
            for(int n=1;n<=MaximumCounterSteps;n++){mono_unity_gc_enable();if(mono_unity_gc_is_disabled()==0)return "was +"+n+", cleared";}
            for(int n=1;n<=MaximumCounterSteps*2;n++)
            {mono_unity_gc_disable();if(mono_unity_gc_is_disabled()==0)return "was "+(MaximumCounterSteps-n)+", cleared";}
            // Leave the counter where it was found.
            for(int n=0;n<MaximumCounterSteps;n++)mono_unity_gc_enable();
            return "could not be cleared";
        }
        catch(Exception error){return "unavailable ("+error.GetType().Name+")";}
    }
    private void Stop()
    {
        if(!stopLogged)
        {
            stopLogged=true;
            Report("Garbage collector could not be restarted; memory has grown by "+Megabytes(guard.GrownBytes)+". "+(Working?"Ending recording or recovery.":"New recordings are blocked until the game restarts."));
        }
        // Repeated each second, because a state change may be in progress.
        if(ReplayRecordingRecovery.IsBusy)ReplayRecordingRecovery.StopForMemory();
        if(ReplayMod.Core.Recorder.Active!=null)ReplayManager.i?.StopRecordingForMemory();
    }
    private static string State()=>"In use "+Megabytes(GC.GetTotalMemory(false))+", collections "+GC.CollectionCount(0)+", mode "+GarbageCollector.GCMode+
        ", incremental "+GarbageCollector.isIncremental+", internally disabled "+CollectorDisabled()+".";
    private static string Megabytes(long bytes)=>(bytes/(1024*1024))+" MB";
    private static void Report(string message){Plugin.logger.LogWarning("Memory watchdog: "+message);ReplayMemoryLog.Note(message);}
}
