namespace PrescriptionManagement.Domain;

public sealed class StockMovement
{
    public required string ItemId { get; set; }
    public required string BatchId { get; set; }
    public required int Units { get; set; }
}
