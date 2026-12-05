namespace Serve100.Game;

/// <summary>Immediate retransmission evidence, valid only while both complete committed participants still match.</summary>
public sealed record LocalCrossAccountMailReplay(string Request, LocalSocialParticipant Sender,
    LocalSocialParticipant Recipient, ushort RecipientCharacter, long MailId, uint Fee) : IModuleState;
