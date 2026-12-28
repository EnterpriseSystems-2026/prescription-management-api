namespace PrescriptionManagement.Api.Persistence;

public sealed class Customer
{
    public required string CustomerId { get; set; }
    public required string FullName { get; set; }
    public required string Address { get; set; }
    public required DateOnly BirthDate { get; set; }
    public required string Registration { get; set; }
    public DateTime? AllergyReviewedAt { get; set; }
    public DateTime? ConditionReviewedAt { get; set; }
    public DateTime? HistoryReviewedAt { get; set; }
    public long IdentityVersion { get; internal set; } = 1;
}

public sealed class Allergy
{
    public required string AllergyId { get; set; }
    public required string CustomerId { get; set; }
    public required string Substance { get; set; }
}

public sealed class CustomerCondition
{
    public required string ConditionId { get; set; }
    public required string CustomerId { get; set; }
    public required string Description { get; set; }
}

public sealed class PrescriptionRequest
{
    public required string RequestId { get; set; }
    public required string CustomerId { get; set; }
    public required string OpenedBy { get; set; }
    public string State { get; set; } = "draft";
    public int Revision { get; set; } = 1;
    public required DateTime OpenedAt { get; set; }
    public required DateTime UpdatedAt { get; set; }
}

public sealed class Verification
{
    public required string EventId { get; set; }
    public required string RequestId { get; set; }
    public required string CheckedBy { get; set; }
    public required int Revision { get; set; }
    public required string CheckType { get; set; }
    public required string Outcome { get; set; }
    public required DateTime CheckedAt { get; set; }
}

public sealed class SessionEncounter
{
    public required string SessionId { get; set; }
    public long LookupGeneration { get; set; } = 1;
    public required long ContextVersion { get; set; }
    public string? RequestId { get; set; }
    public string? VerificationId { get; set; }
    public string? AssignmentId { get; set; }
    public int? RequestRevision { get; set; }
    public long? IdentityVersion { get; set; }

    internal void Clear()
    {
        LookupGeneration = checked(LookupGeneration + 1);
        AssignmentId = VerificationId = RequestId = null;
        IdentityVersion = RequestRevision = null;
    }
}
