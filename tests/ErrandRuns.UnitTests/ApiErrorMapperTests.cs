using System.Text.Json;
using ErrandRuns.Api;
using ErrandRuns.Domain.Common;
using Microsoft.AspNetCore.Http;

namespace ErrandRuns.UnitTests;

public sealed class ApiErrorMapperTests
{
    [Fact]
    public void Json_enum_error_returns_stable_code_and_field_error()
    {
        var json = new JsonException("The JSON value could not be converted.",
            "$.type", 0, 24);
        var result = ApiErrorMapper.Map(new BadHttpRequestException(
            "Failed to read parameter from the request body as JSON.", json));

        Assert.Equal(400, result.Status);
        Assert.Equal("Invalid request body", result.Title);
        Assert.Equal("invalid_json", result.Code);
        Assert.Contains("type", result.Detail);
        Assert.True(result.Errors?.ContainsKey("type"));
        Assert.DoesNotContain("Failed to read parameter", result.Detail);
    }

    [Fact]
    public void Business_rule_error_has_client_mappable_code()
    {
        var result = ApiErrorMapper.Map(new DomainException(
            "This account already has a vendor profile."));

        Assert.Equal(409, result.Status);
        Assert.Equal("business_rule_violation", result.Code);
        Assert.Equal("This account already has a vendor profile.", result.Detail);
    }
}
