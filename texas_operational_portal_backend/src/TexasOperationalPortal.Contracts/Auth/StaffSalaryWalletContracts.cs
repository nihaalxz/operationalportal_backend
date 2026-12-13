using System;
using System.Collections.Generic;

namespace TexasOperationalPortal.Contracts.Auth;

public sealed record StaffSalaryWalletResponse(
    bool HasProfile,
    StaffSalaryProfileSummaryResponse? Profile,
    List<StaffSalaryWalletTransactionResponse> Transactions
);

public sealed record StaffSalaryProfileSummaryResponse(
    long SalaryProfileId,
    string PortalType,
    long PortalUserId,
    string EmployeeName,
    string EmployeeEmail,
    string EmployeeCode,
    decimal BasicSalary,
    decimal DefaultMonthlyIncentive,
    string Currency,
    decimal Wallet,
    string WalletStatus,
    DateTime EffectiveFrom,
    string Status,
    int? LastAccruedMonth,
    int? LastAccruedYear,
    DateTime? LastTransactionAt,
    string? Designation = null
);

public sealed record StaffSalaryWalletTransactionResponse(
    long Id,
    long SalaryProfileId,
    string TransactionType,
    decimal Amount,
    decimal BalanceBefore,
    decimal BalanceAfter,
    int? PayrollMonth,
    int? PayrollYear,
    long? SalaryPaymentId,
    long? FinancialTransactionId,
    string Description,
    string? Remarks,
    long CreatedBy,
    DateTime CreatedAt
);
