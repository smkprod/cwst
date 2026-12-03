using ClanWarTracker.Application.UseCases;
using Microsoft.AspNetCore.Mvc;

namespace ClanWarTracker.Api.Controllers;

/// <summary>«Clanify Wrapped» - итоги года игрока и клана.</summary>
[ApiController]
[Route("api/wrapped")]
public class WrappedController(WrappedUseCase wrapped) : ControllerBase
{
    private long UserId => (long)HttpContext.Items["TelegramUserId"]!;

    /// <summary>GET /api/wrapped — итоги года: войны, бои за месяц, клан, тип игрока.</summary>
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        await wrapped.ExecuteAsync(UserId, ct) is { } dto ? Ok(dto) : NotFound(new { error = "player_not_linked" });
}
