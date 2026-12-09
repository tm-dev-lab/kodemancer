using System.Net;
using System.Text;
using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Tests.Providers.Transport;

public class ErrorClassifierTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static AttemptFailure Http(int status, string body, ConnectionKind kind = ConnectionKind.ApiKey, string? retryAfter = null)
    {
        using var response = new HttpResponseMessage((HttpStatusCode)status);
        if (retryAfter is not null)
        {
            response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        }
        return ErrorClassifier.ClassifyHttp(status, response.Headers, Encoding.UTF8.GetBytes(body), kind, Now);
    }

    private static ErrorFields Fields(string json) => ErrorFields.FromBody(Encoding.UTF8.GetBytes(json))!;

    [Fact]
    public void ClassifyHttp_500WithKeyInBody_IsHttpErrorWithoutSecret_PRV007()
    {
        var key = "sk-" + "echoedsecret123456";
        var failure = Http(500, $"{{\"error\":{{\"message\":\"bad key {key}\",\"code\":\"server_error\"}}}}");
        Assert.Equal(new ProviderError.HttpStatus(500, ProviderCode.TryCreate("server_error")), failure.Error);
        Assert.DoesNotContain(key, failure.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"error\":{\"code\":\"Server_Error\"}}", "server_error")]
    [InlineData("{\"error\":{\"code\":\"sk-x/y\"}}", null)]
    [InlineData("{\"error\":{\"type\":\"invalid_request_error\"}}", "invalid_request_error")]
    [InlineData("{\"error\":{\"code\":400,\"status\":\"INVALID_ARGUMENT\"}}", "invalid_argument")]
    [InlineData("{\"error\":{\"code\":400}}", "400")]
    [InlineData("not json at all", null)]
    public void ClassifyHttp_ProviderCode_IsSanitizedOrOmitted_PRV008(string body, string? expected) =>
        Assert.Equal(expected, ((ProviderError.HttpStatus)Http(400, body).Error).Code?.Value);

    [Theory]
    [InlineData(429, FailureClass.Throttle)]
    [InlineData(500, FailureClass.Transient)]
    [InlineData(502, FailureClass.Transient)]
    [InlineData(503, FailureClass.Transient)]
    [InlineData(504, FailureClass.Transient)]
    [InlineData(529, FailureClass.Transient)]
    [InlineData(400, FailureClass.Final)]
    [InlineData(401, FailureClass.Final)]
    [InlineData(403, FailureClass.Final)]
    [InlineData(404, FailureClass.Final)]
    [InlineData(422, FailureClass.Final)]
    [InlineData(501, FailureClass.Final)]
    public void Classify_HttpStatus_FollowsTheTransientSet_PRV013_PRV017(int status, FailureClass expected) =>
        Assert.Equal(expected, RetryPolicy.Classify(Http(status, "").Error));

    [Theory]
    [InlineData(ConnectionKind.ApiKey)]
    [InlineData(ConnectionKind.Anthropic)]
    [InlineData(ConnectionKind.GoogleGemini)]
    public void ClassifyHttp_402_IsBillingForEveryKind_PRV023(ConnectionKind kind) =>
        Assert.Equal(new ProviderError.Limit(LimitKind.Billing), Http(402, "", kind).Error);

    [Theory]
    [InlineData(400, "billing_error")]
    [InlineData(403, "payment_required")]
    [InlineData(429, "insufficient_quota")]
    [InlineData(429, "Credit_Balance_Exhausted")]
    [InlineData(400, "billing_hard_limit_reached")]
    public void ClassifyHttp_BillingCode_PausesAsBilling_PRV023(int status, string code) =>
        Assert.Equal(new ProviderError.Limit(LimitKind.Billing), Http(status, $"{{\"error\":{{\"code\":\"{code}\"}}}}").Error);

    [Theory]
    [InlineData(429, "You have reached your API usage limit")]
    [InlineData(400, "enforced_spend_limit_reached for org")]
    [InlineData(400, "workspace spend limit hit")]
    public void ClassifyHttp_AnthropicSpendLimitMessage_PausesAsSpendLimit_PRV023(int status, string message)
    {
        var body = $"{{\"type\":\"error\",\"error\":{{\"type\":\"invalid_request_error\",\"message\":\"{message}\"}}}}";
        Assert.Equal(new ProviderError.Limit(LimitKind.SpendLimit), Http(status, body, ConnectionKind.Anthropic).Error);
    }

    [Fact]
    public void ClassifyHttp_SpendLimitMessageOnOtherKind_IsNotALimit_PRV023()
    {
        var body = "{\"error\":{\"message\":\"api usage limit\"}}";
        Assert.IsType<ProviderError.HttpStatus>(Http(429, body, ConnectionKind.ApiKey).Error);
    }

    [Fact]
    public void ClassifyHttp_Anthropic400CreditBalance_PausesAsBilling_PRV023()
    {
        var body = "{\"type\":\"error\",\"error\":{\"type\":\"invalid_request_error\",\"message\":\"Your credit balance is too low\"}}";
        Assert.Equal(new ProviderError.Limit(LimitKind.Billing), Http(400, body, ConnectionKind.Anthropic).Error);
    }

    [Fact]
    public void ClassifyHttp_CreditMentionedOutsideTheMessage_IsNotALimit_PRV023_PRV073()
    {
        var body = "{\"error\":{\"type\":\"invalid_request_error\",\"message\":\"bad field\"},\"echo\":\"credit balance spend limit\"}";
        Assert.Equal(new ProviderError.HttpStatus(400, ProviderCode.TryCreate("invalid_request_error")), Http(400, body, ConnectionKind.Anthropic).Error);
    }

    [Fact]
    public void ClassifyHttp_GeminiDailyQuota_PausesAsDailyQuota_PRV023()
    {
        var legacy = "{\"error\":{\"code\":429,\"status\":\"RESOURCE_EXHAUSTED\",\"details\":[{\"violations\":[{\"quotaId\":\"GenerateRequestsPerDayPerProject\"}]}]}}";
        Assert.Equal(new ProviderError.Limit(LimitKind.DailyQuota), Http(429, legacy, ConnectionKind.GoogleGemini).Error);
        var coded = "{\"error\":{\"code\":\"quota_exceeded\"}}";
        Assert.Equal(new ProviderError.Limit(LimitKind.DailyQuota), Http(429, coded, ConnectionKind.GoogleGemini).Error);
    }

    [Fact]
    public void ClassifyHttp_GeminiPerMinuteExhaustion_IsAThrottleWithBodyRetryDelay_PRV024()
    {
        var body = "{\"error\":{\"code\":429,\"status\":\"RESOURCE_EXHAUSTED\",\"details\":[{\"violations\":[{\"quotaId\":\"PerMinute\"}]},{\"retryDelay\":\"1.5s\"}]}}";
        var failure = Http(429, body, ConnectionKind.GoogleGemini);
        Assert.Equal(new ProviderError.HttpStatus(429, ProviderCode.TryCreate("resource_exhausted")), failure.Error);
        Assert.Equal(TimeSpan.FromSeconds(1.5), failure.RetryAfter);
    }

    [Fact]
    public void ClassifyHttp_RetryAfterHeader_WinsOverGeminiBodyDelay_PRV024()
    {
        var failure = Http(429, "{\"error\":{\"retryDelay\":\"30s\"}}", ConnectionKind.GoogleGemini, retryAfter: "7");
        Assert.Equal(TimeSpan.FromSeconds(7), failure.RetryAfter);
    }

    [Fact]
    public void ClassifyHttp_BodyRetryDelayOnOtherKinds_IsIgnored_PRV024() =>
        Assert.Null(Http(429, "{\"error\":{\"retryDelay\":\"30s\"}}", ConnectionKind.ApiKey).RetryAfter);

    [Fact]
    public void ClassifyBodyError_ErrorInside200_IsProviderErrorWithCode_PRV012()
    {
        var error = ErrorClassifier.ClassifyBodyError(Fields("{\"error\":{\"code\":\"invalid_prompt\",\"message\":\"x\"}}"), ConnectionKind.ApiKey);
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.ProviderError, ProviderCode.TryCreate("invalid_prompt")), error);
    }

    [Fact]
    public void FromBody_AnthropicTypeErrorAndStringError_AreErrors_PRV012()
    {
        Assert.Equal("overloaded_error", Fields("{\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\"}}").Type);
        Assert.Equal("boom", Fields("{\"error\":\"boom\"}").Message);
        Assert.Null(ErrorFields.FromBody(Encoding.UTF8.GetBytes("{\"error\":null,\"id\":\"x\"}")));
    }

    [Fact]
    public void ClassifyBodyError_BillingCodeIn200OrStream_IsALimit_PRV012_PRV023()
    {
        var error = ErrorClassifier.ClassifyBodyError(Fields("{\"error\":{\"code\":\"insufficient_quota\"}}"), ConnectionKind.ApiKey);
        Assert.Equal(new ProviderError.Limit(LimitKind.Billing), error);
        using var doc = JsonDocument.Parse("{\"code\":\"quota_exceeded\"}");
        Assert.Equal(new ProviderError.Limit(LimitKind.DailyQuota),
            ErrorClassifier.ClassifyBodyError(ErrorFields.FromErrorObject(doc.RootElement), ConnectionKind.GoogleGemini));
    }

    [Theory]
    [InlineData("no_capacity")]
    [InlineData("rate_limit_exceeded")]
    [InlineData("rate_limited")]
    [InlineData("too_many_requests")]
    [InlineData("overloaded")]
    [InlineData("server_overloaded")]
    [InlineData("capacity_exceeded")]
    [InlineData("engine_overloaded")]
    [InlineData("Model_Overloaded")]
    [InlineData("tokens_per_minute_exceeded")]
    [InlineData("requests_per_minute_exceeded")]
    public void ClassifyBodyError_ThrottleCode_BecomesThrottled_PRV019(string code)
    {
        var error = ErrorClassifier.ClassifyBodyError(Fields($"{{\"error\":{{\"code\":\"{code}\"}}}}"), ConnectionKind.ApiKey);
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.Throttled, ProviderCode.TryCreate(code)), error);
        Assert.Equal(FailureClass.Throttle, RetryPolicy.Classify(error));
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.Throttled, ProviderCode.TryCreate(code)), ErrorClassifier.ClassifyIncomplete(code));
    }

    [Fact]
    public void ThrottleCodes_InsufficientQuota_IsNotAThrottle_PRV019()
    {
        Assert.DoesNotContain("insufficient_quota", ErrorClassifier.ThrottleCodes);
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.Incomplete, ProviderCode.TryCreate("content_filter")),
            ErrorClassifier.ClassifyIncomplete("content_filter"));
    }

    [Fact]
    public void ClassifyHttp_LimitNeverCarriesAWait_PRV023() =>
        Assert.Null(Http(429, "{\"error\":{\"code\":\"insufficient_quota\"}}", retryAfter: "5").RetryAfter);
}
