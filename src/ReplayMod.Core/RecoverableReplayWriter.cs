using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ReplayMod.Events;

namespace ReplayMod.Core;

public sealed class ReplayWriterResult
{
    public string Path,Failure;
    public long Events;
    public double Duration;
    public bool Completed;
}

// The worker exclusively owns its stream and completion header. A bounded stop
// wait never closes that stream underneath an outstanding disk write.
public sealed class RecoverableReplayWriter
{
    public const long DefaultMaximumQueuedBytes=64L*1024*1024;
    // Encoded frames are packed into reusable blocks, so a busy recording does
    // not allocate a separate array and queue entry for each event.
    private const int BlockBytes=256*1024,MaximumFreeBlocks=4;
    private sealed class Block{internal byte[] Data;internal int Length;}
    private readonly Queue<Block> full=new Queue<Block>();
    private readonly Stack<Block> free=new Stack<Block>();
    private Block current;
    private readonly object gate=new object();
    private readonly AutoResetEvent signal=new AutoResetEvent(false);
    private readonly TaskCompletionSource<bool> ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<ReplayWriterResult> finished=new TaskCompletionSource<ReplayWriterResult>(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly long maximumBytes;
    private readonly Func<string,Stream> open;
    private readonly bool publish;
    private long queuedBytes;
    private string failure;
    private bool stopping,started;
    private bool ended;
    private double duration,lastAccepted=-1;
    public string TargetPath{get;}
    public string PartialPath=>TargetPath+".partial";
    public long QueuedBytes=>Interlocked.Read(ref queuedBytes);
    public string Failure=>Volatile.Read(ref failure);
    public Task Ready=>ready.Task;
    public Task<ReplayWriterResult> Completion=>finished.Task;
    public RecoverableReplayWriter(string targetPath,long maximumQueuedBytes=DefaultMaximumQueuedBytes,Func<string,Stream> streamFactory=null,bool publishCompletedFile=true)
    {
        if(maximumQueuedBytes<1)throw new ArgumentOutOfRangeException(nameof(maximumQueuedBytes));
        TargetPath=System.IO.Path.GetFullPath(targetPath);maximumBytes=maximumQueuedBytes;publish=publishCompletedFile;
        open=streamFactory??(path=>new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read,65536));
    }
    public bool TryEnqueue(IReplayEvent value)
    {
        lock(gate)
        {
            if(stopping||ended||Failure!=null)return false;
            try
            {
                var frame=ReplayRecordTransport.EncodeShared(value);
                if(value.Time<lastAccepted)throw new InvalidDataException("Recording event timestamps moved backwards");
                if(frame.Length>maximumBytes-queuedBytes){failure="Recording disk queue reached its byte limit; capture stopped. Recover the complete prefix from Library.";stopping=true;signal.Set();return false;}
                Append(frame.Bytes,frame.Length);Interlocked.Add(ref queuedBytes,frame.Length);lastAccepted=value.Time;return true;
            }
            catch(Exception error){failure="Recording event could not be encoded: "+error.Message;stopping=true;signal.Set();return false;}
        }
    }
    // The following block methods are only called while holding gate.
    private void Append(byte[] bytes,int length)
    {
        if(current!=null&&length>current.Data.Length-current.Length){full.Enqueue(current);current=null;signal.Set();}
        if(current==null)current=length>BlockBytes?new Block{Data=new byte[length]}:free.Count>0?free.Pop():new Block{Data=new byte[BlockBytes]};
        Buffer.BlockCopy(bytes,0,current.Data,current.Length,length);current.Length+=length;
    }
    private Block TakeBlock()
    {
        if(full.Count>0)return full.Dequeue();
        var result=current;current=null;return result;
    }
    private void DiscardQueued(){full.Clear();free.Clear();current=null;Interlocked.Exchange(ref queuedBytes,0);}
    private Block SwapBlock(Block written)
    {
        lock(gate)
        {
            if(written!=null&&written.Data.Length==BlockBytes&&free.Count<MaximumFreeBlocks){written.Length=0;free.Push(written);}
            return TakeBlock();
        }
    }
    public void Start(ReplayRecordingHeader header)
    {
        lock(gate){if(started||ended)throw new InvalidOperationException("Recording writer already started or stopped");started=true;}
        new Thread(()=>Run(header)){IsBackground=true,Name="ReplayMod recording writer"}.Start();
    }
    public void Complete(double stopTime)
    {
        lock(gate)
        {
            if(ended)return;duration=double.IsNaN(stopTime)||double.IsInfinity(stopTime)?0:Math.Min(ReplayRecordingHeader.MaximumDurationSeconds,Math.Max(0,stopTime));stopping=true;
            if(!started)
            {
                ended=true;DiscardQueued();
                ready.TrySetCanceled();finished.TrySetResult(new ReplayWriterResult{Path=PartialPath,Failure="Recording startup stopped before the file opened"});signal.Dispose();return;
            }
            signal.Set();
        }
    }
    public async Task<bool> WaitForCompletionAsync(int milliseconds=3000)
    {return await Task.WhenAny(Completion,Task.Delay(Math.Max(0,milliseconds)))==Completion;}
    private void Run(ReplayRecordingHeader header)
    {
        long count=0;double lastTime=0;bool complete=false;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(TargetPath));
            if(publish&&File.Exists(TargetPath))throw new IOException("Recording destination already exists");
            using(var stream=open(PartialPath))using(var writer=new BinaryWriter(stream,System.Text.Encoding.UTF8,true))
            {
                header.Write(writer);writer.Flush();ready.TrySetResult(true);var flushClock=Stopwatch.StartNew();
                while(true)
                {
                    // Full blocks wake the worker; the timeout collects partly filled ones.
                    signal.WaitOne(100);
                    for(var block=SwapBlock(null);block!=null;block=SwapBlock(block))
                    {
                        // Frames are still written one at a time, so the event count
                        // stays exact if the disk fails part way through a block.
                        for(int offset=0;offset<block.Length;)
                        {
                            int size=ReplayRecordTransport.FrameHeaderBytes+BitConverter.ToInt32(block.Data,offset);
                            try{writer.Write(block.Data,offset,size);count++;lastTime=BitConverter.ToDouble(block.Data,offset+ReplayRecordTransport.FrameHeaderBytes+1);}
                            finally{Interlocked.Add(ref queuedBytes,-size);}
                            offset+=size;
                            if(flushClock.ElapsedMilliseconds>=1000){writer.Flush();flushClock.Restart();}
                        }
                    }
                    if(flushClock.ElapsedMilliseconds>=1000){writer.Flush();flushClock.Restart();}
                    lock(gate){if(stopping&&full.Count==0&&current==null)break;}
                }
                header.FinalizeHeader(writer,Math.Max(lastTime,duration),count,Failure==null);writer.Flush();
                if(stream is FileStream file)file.Flush(true);else stream.Flush();
            }
            // Verify the closed file before publishing it into the normal
            // library. On failure leave the original partial for recovery.
            if(Failure==null){if(publish){ReplayIntegrityCheck.Check(PartialPath);File.Move(PartialPath,TargetPath);}complete=true;}
        }
        catch(Exception error)
        {Interlocked.CompareExchange(ref failure,"Recording write failed: "+error.Message,null);ready.TrySetException(error);}
        finally
        {
            lock(gate){ended=true;stopping=true;DiscardQueued();signal.Dispose();}
            finished.TrySetResult(new ReplayWriterResult{Path=complete?TargetPath:PartialPath,Failure=Failure,Events=count,Duration=Math.Max(lastTime,duration),Completed=complete});
        }
    }
}
