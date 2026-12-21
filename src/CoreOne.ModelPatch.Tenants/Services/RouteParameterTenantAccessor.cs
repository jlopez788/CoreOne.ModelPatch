using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace CoreOne.ModelPatch.Tenants.Services;

public class RouteParameterTenantAccessor(string parameterName) : HttpContextTenantAccessor
{
    public override string ToString() => parameterName;

    protected override object? OnGetTenantKey(HttpContext context)
    {
        if (string.IsNullOrEmpty(parameterName))
            return null;

        if (context.Request.RouteValues.TryGetValue(parameterName, out var routeValue) && routeValue is not null)
            return routeValue;

        return context.GetRouteData()?.Values.TryGetValue(parameterName, out var legacyValue) == true
            ? legacyValue
            : null;
    }
}