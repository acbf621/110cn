using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalBuffRegistrationDto(ushort Skill,byte Part,byte List,ushort Slot);
public sealed record LocalBuffRegistrationWireSlot(byte Part,byte List,ushort Slot);
public static class LocalBuffRegistrationPackets
{
    public static LocalBuffRegistrationDto Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=6)throw new ProtocolException("Buff registration requires exactly six bytes");
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body),body[2],body[3],BinaryPrimitives.ReadUInt16LittleEndian(body[4..]));
    }
    public const byte DefaultNoList=49,Client110NoList=50;
    public static byte[] Accepted()=>[1];
    public static byte[] Rejected()=>[0,0,0];
    // N1360 is an absolute part update; flag0 explicitly clears a missing source.
    public static byte[] Equipment(IReadOnlyList<LocalBuffRegistrationWireSlot> slots,byte noList=DefaultNoList)
    {
        if(slots.Count>38||slots.Any(s=>s.Part>=38||s.List is not (0 or 1 or 2 or 3 or 7)||s.Slot==ushort.MaxValue)
            ||slots.Select(s=>s.Part).Distinct().Count()!=slots.Count)throw new ProtocolException("Invalid buff equipment projection");
        var w=new PacketWriter(191).U8(38);
        for(byte part=0;part<38;part++)
        {
            var slot=slots.SingleOrDefault(s=>s.Part==part);
            w.U8(slot is null?(byte)0:(byte)1).U8(part).U8(slot?.List??noList).U16(slot?.Slot??ushort.MaxValue);
        }
        return w.Bytes();
    }
    // N1361 toggles the supplied skill, then reads the same equipment update.
    // Clear0 is idempotent. Send it before any nonzero saved selection.
    public static byte[] Selection(ushort skill,byte[] equipment)=>new PacketWriter(equipment.Length+2).U16(skill).Raw(equipment).Bytes();
}
