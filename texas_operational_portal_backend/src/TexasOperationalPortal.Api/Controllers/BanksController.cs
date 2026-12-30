using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Application.Common.Interfaces;

namespace TexasOperationalPortal.Api.Controllers;

[ApiController]
[Route("api/banks")]
[Authorize]
public class BanksController : ControllerBase
{
    private readonly ISalesOperationsClient _salesClient;

    public BanksController(ISalesOperationsClient salesClient)
    {
        _salesClient = salesClient;
    }

    [HttpGet("operations")]
    public async Task<IActionResult> GetOperationsBanks(CancellationToken ct)
    {
        var banks = await _salesClient.GetOperationsBanksAsync(ct);
        return Ok(banks);
    }
}
