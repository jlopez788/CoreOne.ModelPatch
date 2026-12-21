namespace CoreOne.ModelPatch.Tenants.Services;

[Obsolete("Use HeaderTenantAccessor instead.")]
public class AuthorizationHeaderTenantAccessor(string headerName) : HeaderTenantAccessor(headerName)
{
}