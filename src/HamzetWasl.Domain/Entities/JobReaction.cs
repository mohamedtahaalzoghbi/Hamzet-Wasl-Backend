using System;

namespace HamzetWasl.Domain.Entities;

public partial class JobReaction
{
    public Guid JobId { get; set; }

    public Guid UserId { get; set; }

    public string ReactionType { get; set; } = null!;

    public virtual Job Job { get; set; } = null!;

    public virtual UserAccount User { get; set; } = null!;
}
