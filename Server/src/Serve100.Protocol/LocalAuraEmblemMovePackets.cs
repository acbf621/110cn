namespace Serve100.Protocol;

public readonly record struct LocalAuraEmblemMoveRequest(ushort CouponSlot,uint CouponReference,ushort SourceSlot,uint SourceReference,ushort DestinationSlot,uint DestinationReference);
public static class LocalAuraEmblemMovePackets
{
    // 01333480..01333608 writes exactly three I32 slot/reference pairs, coupon/source/destination.
    public static LocalAuraEmblemMoveRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=24)throw new ProtocolException("Aura transfer request must contain six I32 fields");
        var reader=new PacketReader(body);uint coupon=reader.U32(),couponRef=reader.U32(),source=reader.U32(),sourceRef=reader.U32(),destination=reader.U32(),destinationRef=reader.U32();
        if(coupon>360||source>479||destination>479||couponRef is 0 or uint.MaxValue||sourceRef is 0 or uint.MaxValue||destinationRef is 0 or uint.MaxValue)
            throw new ProtocolException("Aura transfer request exceeds native inventory bounds");
        return new((ushort)coupon,couponRef,(ushort)source,sourceRef,(ushort)destination,destinationRef);
    }
    // The common class1 dispatcher reads success and failure error; UI01332960 reads no success tail.
    // Global033D5380 is the independent class0 N1647 reader, not an ACK tail.
    public static byte[] Accepted()=>[1];
    public static byte[] Rejected()=>[0,1,0];
}
