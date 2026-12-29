using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using ReplayMod.Events;

namespace ReplayMod.Core;

// A length-framed event is decoded independently of every other event. It must
// not share delta-input history or retain a per-reader cache entry. A reader may
// be reused between frames because event codecs only read bytes and numbers,
// which leave no state behind in a BinaryReader.
internal sealed class ReplayFrameReader : BinaryReader
{
    internal ReplayFrameReader(Stream stream):base(stream){}
    internal ReplayFrameReader(Stream stream,Encoding encoding):base(stream,encoding){}
}

// One reusable frame. Long recordings hold over 100 million events, so reading
// them must not allocate a new array, stream and reader for each one.
// Not thread-safe; each thread or file pass owns its own buffer.
internal sealed class ReplayFrameBuffer
{
    internal const int MaximumRetainedBytes=1024*1024;
    private MemoryStream stream;
    private ReplayFrameReader reader;
    private int length;

    // Reads and checks one frame, returning its timestamp. The previous frame is
    // discarded first, so a failed read never leaves an older event to decode.
    internal double Read(BinaryReader input)
    {
        length=0;
        int size=input.ReadInt32();uint expected=input.ReadUInt32();
        if(size<ReplayRecordTransport.MinimumBodyBytes||size>ReplayRecordTransport.MaximumEventBytes)throw new InvalidDataException("Replay event frame size is outside its limit");
        const int header=ReplayRecordTransport.FrameHeaderBytes;
        if(stream==null||stream.Capacity>MaximumRetainedBytes)Reset();
        stream.SetLength(header+size);byte[] bytes=stream.GetBuffer();
        for(int read=0;read<size;)
        {
            int count=input.Read(bytes,header+read,size-read);
            if(count<=0)throw new EndOfStreamException("Replay ends inside an event frame");
            read+=count;
        }
        if(ReplayRecordTransport.Crc32(bytes,header,size)!=expected)throw new InvalidDataException("Replay event checksum mismatch");
        double time=ReplayRecordTransport.ValidateEnvelope(bytes,header,size);
        ReplayRecordTransport.WriteUInt32(bytes,0,(uint)size);ReplayRecordTransport.WriteUInt32(bytes,4,expected);
        length=size;return time;
    }
    internal IReplayEvent Decode(byte? format)
    {
        if(length==0)throw new InvalidOperationException("No replay event frame has been read");
        stream.Position=ReplayRecordTransport.FrameHeaderBytes;
        try{return ReplayRecordTransport.DecodeFrame(stream,reader,format);}
        catch{stream=null;length=0;throw;}
    }
    // Copies the checked frame exactly as it was read, header included.
    internal void CopyTo(BinaryWriter writer)
    {
        if(length==0)throw new InvalidOperationException("No replay event frame has been read");
        writer.Write(stream.GetBuffer(),0,ReplayRecordTransport.FrameHeaderBytes+length);
    }
    private void Reset(){stream=new MemoryStream(512);reader=new ReplayFrameReader(stream,Encoding.UTF8);}
}

// The writing counterpart: one stream and writer reused for each encoded event.
internal sealed class ReplayEncodeBuffer
{
    private readonly Encoding encoding;
    private readonly long limit;
    private LimitedStream stream;
    private BinaryWriter writer;
    internal ReplayEncodeBuffer(Encoding encoding,long limit){this.encoding=encoding;this.limit=limit;}
    internal byte[] Bytes=>stream.GetBuffer();
    internal int Length=>(int)stream.Length;
    // Valid until the next Begin. After a failed encode call Reset instead.
    internal BinaryWriter Begin()
    {
        if(stream==null||stream.Capacity>ReplayFrameBuffer.MaximumRetainedBytes)
        {stream=new LimitedStream(limit);writer=new NumberWriter(stream,encoding);}
        stream.SetLength(0);return writer;
    }
    internal byte[] ToArray(){writer.Flush();return stream.ToArray();}
    internal void Reset(){stream=null;writer=null;}
    // The game's Mono allocates an array for each float or double written. Most
    // recorded values are floats, so write the same bits as integers instead.
    private sealed class NumberWriter:BinaryWriter
    {
        [StructLayout(LayoutKind.Explicit)] private struct FloatBits{[FieldOffset(0)] internal float Value;[FieldOffset(0)] internal uint Bits;}
        internal NumberWriter(Stream stream,Encoding encoding):base(stream,encoding,true){}
        public override void Write(double value)=>Write(BitConverter.DoubleToInt64Bits(value));
        public override void Write(float value)=>Write(new FloatBits{Value=value}.Bits);
    }
    private sealed class LimitedStream:MemoryStream
    {
        private readonly long limit;
        internal LimitedStream(long limit):base(512){this.limit=limit;}
        private void Require(int count){if(count<0||Position+count>limit)throw new InvalidDataException("Replay event exceeds the frame limit");}
        public override void Write(byte[] buffer,int offset,int count){Require(count);base.Write(buffer,offset,count);}
        public override void WriteByte(byte value){Require(1);base.WriteByte(value);}
    }
}
