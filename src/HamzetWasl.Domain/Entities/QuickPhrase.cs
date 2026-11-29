namespace HamzetWasl.Domain.Entities;

/// <summary>A saved quick phrase of a disabled user (text-to-speech card).</summary>
public partial class QuickPhrase
{
    public Guid PhraseId { get; set; }

    public Guid OwnerUserId { get; set; }

    public string PhraseText { get; set; } = null!;

    public DateTime CreatedAt { get; set; }

    public virtual UserAccount OwnerUser { get; set; } = null!;
}
