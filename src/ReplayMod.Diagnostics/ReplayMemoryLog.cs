using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using ReplayMod.Core;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Scripting;

namespace ReplayMod.Diagnostics;

// Temporary out-of-memory investigation aid. One CSV per launch, committed to disk
// after every sample so it survives an OOM kill or a hard reboot.
public sealed class ReplayMemoryLog : MonoBehaviour
{
    private const float IntervalSeconds=10;
    private const string Header="utc,uptime_s,frames,state,role,mission,recording,recovering,recorded_s,writer_queue_bytes,encoded_events,decoded_events,"+
        "gc_total_bytes,mono_used_bytes,mono_heap_bytes,gc_count,gc_mode,gc_incremental,unity_allocated_bytes,unity_reserved_bytes,gc_disabled,working_set_bytes,private_bytes";
    private readonly object fileGate=new object();
    private static ReplayMemoryLog instance;
    private string path;
    private float next;
    private int writing;
    private bool failed;

    private void Awake()
    {
        instance=this;
        path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Replays","Diagnostics","Memory","memory-"+DateTime.Now.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+".csv");
        Plugin.logger?.LogInfo("Memory log: "+path);
    }
    private void Update()
    {
        if(failed||Time.realtimeSinceStartup<next)return;
        next=Time.realtimeSinceStartup+IntervalSeconds;
        // A stalled disk must not queue up samples or block the game.
        if(Interlocked.CompareExchange(ref writing,1,0)!=0)return;
        try{string sample=Sample();ThreadPool.QueueUserWorkItem(_=>Append(sample));}
        catch(Exception error){Fail(error);Volatile.Write(ref writing,0);}
    }
    // Written on the calling thread and committed at once: the next step may be the
    // one that hangs or gets the game killed. Notes are comment lines in the CSV.
    internal static void Note(string message)
    {
        var log=instance;if(log==null||log.failed)return;
        try{log.WriteLine("# "+DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture)+" "+message);}
        catch(Exception error){log.Fail(error);}
    }
    private static string Sample()
    {
        // Unity and game objects are only read here, on the main thread.
        var recorder=ReplayMod.Core.Recorder.Active;var network=NuclearOption.Networking.NetworkManagerNuclearOption.i;
        string role=network?.Server?.Active==true?"host":network?.Client?.Active==true?"client":"offline";
        return string.Join(",",new object[]
        {
            DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture),Time.realtimeSinceStartup.ToString("F1",CultureInfo.InvariantCulture),Time.frameCount,
            ReplayManager.i==null?"none":ReplayManager.i.GetState().ToString(),role,MissionManager.IsRunning,
            recorder==null?"no":recorder.IsRolling?"rolling":recorder.IsRecording?"file":"no",ReplayRecordingRecovery.IsBusy,
            (recorder==null?0:recorder.RecordedSeconds).ToString("F1",CultureInfo.InvariantCulture),recorder==null?0:recorder.RecordingQueuedBytes,
            ReplayRecordTransport.EncodedEvents,ReplayRecordTransport.DecodedEvents,
            GC.GetTotalMemory(false),Profiler.GetMonoUsedSizeLong(),Profiler.GetMonoHeapSizeLong(),GC.CollectionCount(0),
            GarbageCollector.GCMode,GarbageCollector.isIncremental,Profiler.GetTotalAllocatedMemoryLong(),Profiler.GetTotalReservedMemoryLong(),
            ReplayMemoryWatchdog.CollectorDisabled()
        });
    }
    private void Append(string sample)
    {
        try
        {
            string process=",,";
            try{using(var self=Process.GetCurrentProcess())process=","+self.WorkingSet64+","+self.PrivateMemorySize64;}catch(Exception){}
            WriteLine(sample+process);
        }
        catch(Exception error){Fail(error);}
        finally{Volatile.Write(ref writing,0);}
    }
    private void WriteLine(string line)
    {
        lock(fileGate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using(var file=new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.ReadWrite))
            {
                var bytes=System.Text.Encoding.UTF8.GetBytes((file.Length==0?Header+"\n":"")+line+"\n");file.Write(bytes,0,bytes.Length);file.Flush(true);
            }
        }
    }
    private void Fail(Exception error)
    {failed=true;Plugin.SafeLogWarning("Memory log stopped: "+error.Message);}
}
