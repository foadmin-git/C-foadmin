using DotnetServe.Utils;
using Microsoft.AspNetCore.Mvc;

namespace DotnetServe.Controllers;

[Route("api/front")]
public class FrontController : ControllerBase
{
    // GET /api/front/hello
    [HttpGet("hello")]
    public IActionResult Hello()
    {
        return Api.OkData(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["msg"] = "hello from front",
        });
    }
}
