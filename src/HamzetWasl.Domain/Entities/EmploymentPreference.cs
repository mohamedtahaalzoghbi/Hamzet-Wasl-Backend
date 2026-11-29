using System;
using System.Collections.Generic;

namespace HamzetWasl.Domain.Entities;

/// <summary>What a person with a disability wants from a job. Stored only while a needs consent is active.</summary>
public partial class EmploymentPreference
{
    public Guid UserId { get; set; }

    public string? WorkArrangement { get; set; }

    public string? EmploymentType { get; set; }

    public string? ShiftType { get; set; }

    public string? ExtraAccommodations { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual UserAccount User { get; set; } = null!;

    public virtual ICollection<Accommodation> Accommodations { get; set; } = new List<Accommodation>();
}
