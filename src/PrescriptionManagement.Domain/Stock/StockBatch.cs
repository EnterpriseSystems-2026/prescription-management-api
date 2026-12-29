namespace PrescriptionManagement.Domain;

public sealed class StockBatch
{
    public required string BatchId { get; set; }
    public required string StoreId { get; set; }
    public required string MedicineId { get; set; }
    public required string LotCode { get; set; }
    public required DateOnly ExpiresOn { get; set; }
    public required int OnHand { get; set; }
}
