namespace PrescriptionManagement.Api.Persistence;

public sealed class PriorMedication
{
    public required string PriorId { get; set; }
    public required string CustomerId { get; set; }
    public required string MedicineName { get; set; }
    public required string SourceRef { get; set; }
    public DateOnly? TakenOn { get; set; }
}

public sealed class Medicine
{
    public required string MedicineId { get; set; }
    public required string DisplayName { get; set; }
    public required bool DobCheck { get; set; }
}

public sealed class RequestItem
{
    public required string ItemId { get; set; }
    public required string RequestId { get; set; }
    public required string MedicineId { get; set; }
    public required int Units { get; set; }
    public int? UsableAfter { get; set; }
    public string? MedicineNameSnapshot { get; set; }
}

public sealed class Completion
{
    public required string RequestId { get; set; }
    public required string ReceiptRef { get; set; }
    public required string ConfirmedBy { get; set; }
    public required DateTime CompletedAt { get; set; }
}
