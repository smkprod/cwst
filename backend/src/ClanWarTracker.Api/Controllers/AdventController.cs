using ClanWarTracker.Application.UseCases;
using Microsoft.AspNetCore.Mvc;

namespace ClanWarTracker.Api.Controllers;

/// <summary>Новогодний календарь: свои окошки и открытие окошка дня.</summary>
[ApiController]
[Route("api/advent")]
public class AdventController(AdventUseCase advent) : ControllerBase
{
    private long UserId => (long)HttpContext.Items["TelegramUserId"]!;

    /// <summary>GET /api/advent — идёт ли календарь, какое окошко сегодня, что уже открыто.</summary>
    [HttpGet]
    public async Task<IActionResult> Status(CancellationToken ct) => Ok(await advent.StatusAsync(UserId, ct));

    /// <summary>POST /api/advent/{day} — открыть окошко. Только сегодняшнее.</summary>
    [HttpPost("{day:int}")]
    public async Task<IActionResult> Open(int day, CancellationToken ct) =>
        await advent.OpenAsync(UserId, day, ct) is { } r ? Ok(r) : BadRequest(new { error = "not_today" });
}
