using System;

namespace HamzetWasl.Domain.Entities;

public partial class JobComment
{
    public Guid CommentId { get; set; }

    public Guid JobId { get; set; }

    public Guid AuthorId { get; set; }

    public string Body { get; set; } = null!;

    public string ModerationStatus { get; set; } = null!;

    public DateTime CreatedAt { get; set; }

    public virtual Job Job { get; set; } = null!;

    public virtual UserAccount Author { get; set; } = null!;
}
