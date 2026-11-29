using System;

namespace HamzetWasl.Domain.Entities;

public partial class PostRepost
{
    public Guid PostId { get; set; }

    public Guid UserId { get; set; }

    public string? Comment { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual Post Post { get; set; } = null!;

    public virtual UserAccount User { get; set; } = null!;
}
