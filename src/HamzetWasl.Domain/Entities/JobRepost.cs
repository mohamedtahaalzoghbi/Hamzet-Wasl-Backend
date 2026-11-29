using System;

namespace HamzetWasl.Domain.Entities;

public partial class JobRepost
{
    public Guid JobId { get; set; }

    public Guid UserId { get; set; }

    public string? Comment { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual Job Job { get; set; } = null!;

    public virtual UserAccount User { get; set; } = null!;
}
