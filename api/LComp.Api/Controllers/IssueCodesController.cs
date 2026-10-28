using LComp.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace LComp.Api.Controllers;

/// <summary>The issue code registry, so the review screen shows the same wording the validator uses.</summary>
[ApiController]
[Route("api/issue-codes")]
public sealed class IssueCodesController(ContentFiles content) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IssueCodeRegistry>(StatusCodes.Status200OK)]
    public IActionResult Get() => new JsonResult(content.IssueCodes(), FilePassageStorage.PassageJson);
}
