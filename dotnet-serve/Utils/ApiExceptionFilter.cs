using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace DotnetServe.Utils;

public sealed class ApiExceptionFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is ApiException apiEx)
        {
            context.Result = Api.Error(apiEx.StatusCode, apiEx.Message);
            context.ExceptionHandled = true;
        }
    }
}
