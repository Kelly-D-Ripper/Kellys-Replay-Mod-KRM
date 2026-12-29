using System;

namespace ReplayMod.Core;

public enum ReplayMemoryAction{None,Restart,Stop,Recovered}

// Mono's garbage collector has been seen to stop part way through a long session
// while still reporting itself as enabled. Every allocation then grows the
// process until the system kills it. This decides, from the collection count and
// the managed memory in use, when to try restarting it and when to give up.
public sealed class ReplayMemoryGuard
{
    // Collections normally happen many times within this much new memory.
    public const long StepBytes=512L*1024*1024;
    public const int MaximumRestarts=2;
    public const string BlockedMessage="The game's memory clean-up has stopped working. Restart the game before recording or recovering";
    private static volatile bool blocked;
    // Set once restarting has failed. New recordings and recoveries are refused
    // until a collection is seen again.
    public static bool Blocked=>blocked;
    private int collections=-1,attempts;
    private long lowest;
    public long GrownBytes{get;private set;}
    public int Attempts=>attempts;
    public ReplayMemoryAction Update(long usedBytes,int collectionCount)
    {
        if(collectionCount!=collections)
        {
            bool recovered=attempts>0;
            collections=collectionCount;lowest=usedBytes;attempts=0;GrownBytes=0;blocked=false;
            return recovered?ReplayMemoryAction.Recovered:ReplayMemoryAction.None;
        }
        // An incremental collection can free memory before it is counted.
        lowest=Math.Min(lowest,usedBytes);GrownBytes=usedBytes-lowest;
        if(blocked)return ReplayMemoryAction.Stop;
        if(GrownBytes<StepBytes*(attempts+1))return ReplayMemoryAction.None;
        if(++attempts<=MaximumRestarts)return ReplayMemoryAction.Restart;
        blocked=true;return ReplayMemoryAction.Stop;
    }
}
