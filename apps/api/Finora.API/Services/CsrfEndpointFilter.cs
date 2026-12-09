using Microsoft.AspNetCore.Antiforgery;

namespace Finora.API.Services;

public sealed class CsrfEndpointFilter(IAntiforgery antiforgery) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (!HttpMethods.IsPost(context.HttpContext.Request.Method) &&
            !HttpMethods.IsPut(context.HttpContext.Request.Method) &&
            !HttpMethods.IsPatch(context.HttpContext.Request.Method) &&
            !HttpMethods.IsDelete(context.HttpContext.Request.Method))
            return await next(context);
        try
        {
            await antiforgery.ValidateRequestAsync(context.HttpContext);
            return await next(context);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.Json(new Finora.API.Contracts.ApiResponse<object>(false, "Token CSRF tidak valid.", null,
                new { code = "CSRF_INVALID" }), statusCode: StatusCodes.Status400BadRequest);
        }
    }
}
