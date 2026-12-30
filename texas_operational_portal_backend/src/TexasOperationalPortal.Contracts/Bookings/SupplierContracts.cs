using System.Collections.Generic;

namespace TexasOperationalPortal.Contracts.Bookings;

public sealed class SupplierResponse
{
    public long Id { get; init; }
    public string Name { get; init; } = null!;
    public string Code { get; init; } = null!;
    public bool IsActive { get; init; } = true;
    public List<string> Categories { get; init; } = new();
}

public sealed class OperationsBankResponse
{
    public long Id { get; init; }
    public string BankName { get; init; } = null!;
    public string AccountNumber { get; init; } = null!;
    public decimal CurrentBalance { get; init; }
}
