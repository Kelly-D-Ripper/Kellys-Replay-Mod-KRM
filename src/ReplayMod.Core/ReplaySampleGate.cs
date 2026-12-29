namespace ReplayMod.Core;

public enum ReplaySampleAction{Skip,WriteCurrent,WritePrevious}

// Decides when a regularly sampled value needs recording. Repeated values are
// skipped, which playback shows as holding still. Playback interpolates between
// samples, so when a held value changes its old value is written once more first;
// otherwise it would drift across the whole gap. That sample carries the current
// time because recorded timestamps can never move backwards.
public sealed class ReplaySampleGate
{
    private double last;
    private bool held,written;
    public ReplaySampleGate(double start){last=start;}
    // A held value can be checked more often than it would be recorded, so that
    // movement starts on time.
    public bool Due(double now,double interval,double heldInterval)=>now-last>=(held?heldInterval:interval);
    // Call only when due. The caller compares against the last value it wrote.
    public ReplaySampleAction Next(double now,bool unchanged)
    {
        last=now;
        if(held)
        {
            if(unchanged)return ReplaySampleAction.Skip;
            held=false;return ReplaySampleAction.WritePrevious;
        }
        if(written&&unchanged){held=true;return ReplaySampleAction.Skip;}
        written=true;return ReplaySampleAction.WriteCurrent;
    }
}
